// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\MeasureFormattingTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证模型度量值批量格式化的容量、身份、进度及原子保存.

using System.Text.Json;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class MeasureFormattingTests
{
    private static readonly string LongExpression = "1+2\n//" + new string('x', 420);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>模型正文跨越原 128 项及字符上限, 空表达式跳过, 计数在批次之间递增.</summary>
    [Fact]
    public void PreviewFormatsLargeModelAndReportsProgressWithoutChangingSnapshot()
    {
        var measures = Enumerable.Range(0, 130).Select(index => Measure($"Total {index}", LongExpression))
            .Append(Measure("Empty", " \t\n")).ToArray();
        var snapshot = Snapshot(measures);
        var progress = new List<(int Completed, int Total)>();

        var result = MeasureFormatting.Preview(snapshot, new("p", "b", "long", null), default, (done, count) => progress.Add((done, count)));

        Assert.Equal(1, result.SkippedCount);
        Assert.Equal(measures[..130].Select(measure => measure.Name), result.Items.Select(item => item.Name));
        Assert.All(result.Items, item => Assert.Equal(LongExpression.Replace("1+2", "\n1 + 2", StringComparison.Ordinal), item.Expression));
        Assert.Equal((0, 131), progress[0]);
        Assert.Equal((131, 131), progress[^1]);
        Assert.True(progress.Count > 2);
        Assert.All(progress.Zip(progress.Skip(1)), pair =>
        {
            Assert.True(pair.First.Completed < pair.Second.Completed);
            Assert.Equal(131, pair.Second.Total);
        });
        Assert.Equal(LongExpression, snapshot.Model.Measures[0].Expression);
    }

    /// <summary>精确选择保留权威对象名和调用顺序, 其他度量值完全不读取为格式化候选.</summary>
    [Fact]
    public void PreviewBindsExactTargetsAndRetainsCommonMetadata()
    {
        var snapshot = Snapshot(Measure("A", "1+2"), Measure("B", "3+4"), Measure("Unselected", "SUM("));
        var request = new MeasureFormatRequest("p", "b", "short", [new("t", "b"), new("T", "A")], Description: "", IsHidden: false);

        var result = MeasureFormatting.Preview(snapshot, request, default);

        Assert.Equal(new MeasureChange[]
        {
            new("update", "T", "B", "\n3 + 4", Description: "", IsHidden: false),
            new("update", "T", "A", "\n1 + 2", Description: "", IsHidden: false),
        }, result.Items);
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => MeasureFormatting.Preview(snapshot, request with { BaselineId = "stale" }, default)).Code);
        Assert.Equal("OBJECT_NOT_FOUND", Assert.Throws<AppException>(() => MeasureFormatting.Preview(snapshot, request with { Targets = [new("T", "Missing")] }, default)).Code);
    }

    /// <summary>权威模型顺序改变时掩码仍按精确名称绑定, 并拒绝非规范编码及超过模型范围的位.</summary>
    [Fact]
    public void TargetMaskBindsOrdinalIdentitiesAcrossBytes()
    {
        var snapshot = Snapshot(Measure("A", "1", "中"), Measure("立", "2"), Measure("É", "3", "A"),
            Measure("U", "4", "A"), Measure("A", "5", "K"), Measure("A", "6", "B"),
            Measure("B", "7"), Measure("a", "8"), Measure("A", "9", "Á"));
        var request = MeasureFormatRequest.Parse("""{"projectId":"p","baselineId":"b","style":"long","targets":null,"targetMask":"AgE="}""");

        var result = MeasureFormatting.Preview(snapshot, request, default);

        Assert.Equal(new[] { ("A", "É"), ("中", "A") }, result.Items.Select(item => (item.Table, item.Name)));
        foreach (var invalidMask in new[] { "AgF=", "AgE", "AgM=", "AAAA", "Ag==" })
            Assert.Equal("VALIDATION_ERROR", Assert.Throws<AppException>(() => MeasureFormatting.Preview(snapshot, request with { TargetMask = invalidMask }, default)).Code);
        Assert.Equal("VALIDATION_ERROR", Assert.Throws<AppException>(() => MeasureFormatting.Preview(snapshot, request with { Targets = [new("A", "É")] }, default)).Code);
    }

    /// <summary>在首个中间批次请求取消时不返回已经完成的部分结果.</summary>
    [Fact]
    public void PreviewHonorsCancellationBetweenBatches()
    {
        using var cancellation = new CancellationTokenSource();
        var snapshot = Snapshot([.. Enumerable.Range(0, 130).Select(index => Measure($"Total {index}", "1+2"))]);
        Assert.ThrowsAny<OperationCanceledException>(() => MeasureFormatting.Preview(snapshot, new("p", "b", "long", null), cancellation.Token,
            (done, _) => { if (done > 0) cancellation.Cancel(); }));
    }

    /// <summary>必须显式提供选择, 拒绝空列表、命名重复、错误样式与未知字段.</summary>
    [Theory]
    [InlineData("""{"projectId":"p","baselineId":"b","style":"long"}""")]
    [InlineData("""{"projectId":"p","baselineId":"b","style":"long","targets":[]}""")]
    [InlineData("""{"projectId":"p","baselineId":"b","style":"short","targets":[{"table":"T","name":"A"},{"table":"t","name":"a"}]}""")]
    [InlineData("""{"projectId":"p","baselineId":"b","style":"invalid","targets":null}""")]
    [InlineData("""{"projectId":"p","baselineId":"b","style":"long","targets":null,"path":"x"}""")]
    public void ParseRejectsInvalidSelections(string value) => Assert.Throws<AppException>(() => MeasureFormatRequest.Parse(value));

    /// <summary>真实 PBIP/BIM 上整批仅提交一次并回读, 旧预览不能重复保存, 无变化不打开写入事务.</summary>
    [Fact]
    public async Task LargeSelectionSavesAtomicallyAndRequiresItsOriginalBaseline()
    {
        var root = Path.Combine(Path.GetTempPath(), "pbi-utils-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var entry = Path.Combine(root, "source", "sample.pbip");
            Write(root, "source/sample.pbip", """{"version":"1.0","artifacts":[{"report":{"path":"report"}}]}""");
            Write(root, "source/report/definition.pbir", """{"version":"4.0","datasetReference":{"byPath":{"path":"../model"}}}""");
            Write(root, "source/report/definition/report.json", "{}");
            Write(root, "source/report/definition/pages/pages.json", """{"pageOrder":[]}""");
            Write(root, "source/model/definition.pbism", """{"version":"1.0"}""");
            var measures = Enumerable.Range(0, 130).Select(index => new { name = $"Total {index}", expression = LongExpression }).ToArray();
            Write(root, "source/model/model.bim", JsonSerializer.Serialize(new
            {
                name = "sample",
                compatibilityLevel = 1600,
                model = new { culture = "en-US", tables = new[] { new { name = "T", measures } } },
            }));
            var reader = new ProjectReader();
            using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
            await using var edits = new ModelEditService(reader, workspace);
            var initial = await reader.ReadAsync(entry, default);
            edits.Select(initial);
            var selection = new MeasureFormatRequest(initial.ProjectId, initial.BaselineId, "long", null, IsHidden: true);
            var commits = 0;

            var saved = await edits.EditAndSaveAsync(Request(selection), default, () => commits++);

            Assert.Equal(1, commits);
            Assert.False(saved.HasPendingChanges);
            var actual = await reader.ReadAsync(entry, default);
            Assert.Equal(saved.BaselineId, actual.BaselineId);
            Assert.Equal(130, actual.Model.Measures.Count);
            Assert.All(actual.Model.Measures, measure =>
            {
                Assert.Equal(LongExpression.Replace("1+2", "\n1 + 2", StringComparison.Ordinal), measure.Expression);
                Assert.True(measure.IsHidden);
            });
            Assert.Equal("STALE_BASELINE", (await Assert.ThrowsAsync<AppException>(() => edits.EditAndSaveAsync(Request(selection), default, () => commits++))).Code);
            Assert.Equal("MODEL_NO_CHANGES", (await Assert.ThrowsAsync<AppException>(() => edits.EditAndSaveAsync(Request(selection with { BaselineId = actual.BaselineId }), default, () => commits++))).Code);
            Assert.Equal(1, commits);
            Assert.False(edits.HasPendingChanges);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>构造只读格式化快照, 不依赖当前真实模型.</summary>
    private static ProjectSnapshot Snapshot(params MeasureInfo[] measures) =>
        new("file", "p", "b", "BIM", "", "", null, new("Test", 1600, "en-US", [], measures, [], 0, 0), [], [], []);

    /// <summary>创建具有不同精确身份的源度量值.</summary>
    private static MeasureInfo Measure(string name, string expression, string table = "T") => new(table, name, expression, null, null, null, false);

    /// <summary>创建与外部入口相同的包含精确选择的保存请求.</summary>
    private static ModelEditRequest Request(MeasureFormatRequest selection) => new("measure.format", "度量值批量格式化", "items", JsonSerializer.Serialize(selection, Json));

    /// <summary>仅写入本测试拥有的临时工程文件.</summary>
    private static void Write(string root, string relative, string value)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
    }
}
