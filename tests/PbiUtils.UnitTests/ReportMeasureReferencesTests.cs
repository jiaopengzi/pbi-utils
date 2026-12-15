// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ReportMeasureReferencesTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 PBIR 结构绑定、查询别名、字节保留和报表引用删除保护.

using System.Text;
using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Projects;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>验证真实报表样本及常见绑定边界, 不连接 Power BI Desktop.</summary>
public sealed class ReportMeasureReferencesTests
{
    /// <summary>内嵌示例同时包含投影、筛选、格式、排序和通过嵌套 From 引用度量的 TopN.</summary>
    [Fact]
    public void RetailExampleUpdatesAllBoundUsesAndPreservesCustomQueryAlias()
    {
        var assembly = typeof(ReportMeasureReferences).Assembly;
        var changes = new ReportMeasureChanges(true, new Dictionary<MeasureBinding, MeasureBinding>(MeasureBinding.Comparer)
        {
            [new("Measure", "销售金额.单位")] = new("Measure", "销售金额.单位.D"),
            [new("Measure", "产品数量.单位")] = new("Measure", "产品数量.单位.D")
        }, new HashSet<MeasureBinding>(MeasureBinding.Comparer));
        var found = new List<string>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var path = name.Replace('\\', '/');
            if (!path.StartsWith("PbiUtils.Sample/pbip/demo/demo.Report/definition/pages/", StringComparison.Ordinal)
                || !path.EndsWith("/visual.json", StringComparison.Ordinal)) continue;
            using var input = assembly.GetManifestResourceStream(name)!;
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            var original = bytes.ToArray();
            var result = ReportMeasureReferences.Rewrite(original, changes, default);
            var text = Encoding.UTF8.GetString(result);
            Assert.DoesNotContain("销售金额.单位\"", text);
            Assert.DoesNotContain("产品数量.单位\"", text);
            if (original != result) found.Add(text);
        }
        Assert.Contains(found, text => text.Contains("\"metadata\": \"Measure.销售金额.单位.D\"", StringComparison.Ordinal));
        Assert.Contains(found, text => text.Contains("Measure.010产品数量", StringComparison.Ordinal)
            && text.Contains("\"Property\": \"产品数量.单位.D\"", StringComparison.Ordinal));
        Assert.Contains(found, text => text.Contains("\"Subquery\"", StringComparison.Ordinal)
            && text.Contains("\"Property\": \"销售金额.单位.D\"", StringComparison.Ordinal));
    }

    /// <summary>只允许确认的投影与字段变化, 保留混合拼写、转义、同名列、其他表、文本和自定义别名.</summary>
    [Fact]
    public void OnlyBoundTokensChangeEvenWhenNamesContainDotsOrEscapes()
    {
        const string template = """
            {
              "title":"T.a.b", "number":1.00, "literal":"\u0041", "metadata":"T.a.b",
              "selector":{"metadata":"#ref#"},
              "query": {"queryState":{"Values":{"projections":[
                {"field":{"Measure":{"Property":"#value#","Expression":{"SourceRef":{"Entity":"T"}}}},
                 "queryRef":"#ref#","nativeQueryRef":"#value#","displayName":"a.b"},
                {"field":{"Measure":{"Property":"#value#","Expression":{"SourceRef":{"Entity":"T"}}}},
                 "queryRef":"custom","nativeQueryRef":"caption"},
                {"field":{"Column":{"Property":"a.b","Expression":{"SourceRef":{"Entity":"T"}}}}},
                {"field":{"Measure":{"Property":"a.b","Expression":{"SourceRef":{"Entity":"other"}}}}}
              ]}}},
              "expr":{"Measure":{"Expression":{"SourceRef":{"Entity":"T"}},"Property":"#value#"}}
            }
            """;
        var source = Encoding.UTF8.GetBytes("\uFEFF" + template.ReplaceLineEndings("\r\n").Replace("#ref#", "T.a.b").Replace("#value#", "a.b"));
        var expected = Encoding.UTF8.GetBytes("\uFEFF" + template.ReplaceLineEndings("\r\n").Replace("#ref#", "T.b\\\"\\\\c").Replace("#value#", "b\\\"\\\\c"));
        var changes = Rename(new("t", "A.B"), new("T", "b\"\\c"));
        var rewritten = ReportMeasureReferences.Rewrite(source, changes, default);
        Assert.Equal(expected, rewritten);
        Assert.Same(rewritten, ReportMeasureReferences.Rewrite(rewritten, changes, default));
    }

    /// <summary>其他投影占用了新默认名称时保留原查询别名和格式选择器, 只更新真实引用.</summary>
    [Fact]
    public void ExistingAliasDoesNotBecomeAmbiguousAfterRename()
    {
        const string json = """
            {"query":{"projections":[
              {"field":{"Measure":{"Expression":{"SourceRef":{"Entity":"T"}},"Property":"Old"}},"queryRef":"T.Old","nativeQueryRef":"OLD"},
              {"field":{"Column":{"Expression":{"SourceRef":{"Entity":"T"}},"Property":"Other"}},"queryRef":"T.New"}
            ]},"selector":{"metadata":"T.Old"}}
            """;
        var changes = Rename(new("T", "Old"), new("T", "New"));
        var rewritten = ReportMeasureReferences.Rewrite(Encoding.UTF8.GetBytes(json), changes, default);
        Assert.Equal(json.Replace("\"Old\"", "\"New\""), Encoding.UTF8.GetString(rewritten));
    }

    /// <summary>跨表移动添加本级独立别名, 共享旧别名的列和嵌套查询中同名的来源保持不变.</summary>
    [Fact]
    public void MoveUsesOwnSourceAndKeepsOtherUsesOfOriginalAlias()
    {
        var source = """
            {
              "Select": [
                {"Measure":{"Expression":{"SourceRef":{"Source":"m"}},"Property":"X"},"Name":"Old.X"},
                {"Column":{"Expression":{"SourceRef":{"Source":"m"}},"Property":"X"}},
                {"Measure":{"Expression":{"SourceRef":{"Source":"m"}},"Property":"X"},"Name":"alias"}
              ],
              "From":[{"Name":"m","Entity":"Old","Type":0}],
              "OrderBy":[{"Expression":{"SelectRef":{"ExpressionName":"Old.X"}}}],
              "Subquery":{"Query":{"From":[{"Name":"m","Entity":"Other","Type":0}],
                "Select":[{"Measure":{"Expression":{"SourceRef":{"Source":"m"}},"Property":"X"}}]}}
            }
            """u8.ToArray();
        var changes = Rename(new("Old", "X"), new("New", "Y"));
        using var document = JsonDocument.Parse(ReportMeasureReferences.Rewrite(source, changes, default));
        var root = document.RootElement;
        var from = root.GetProperty("From");
        var select = root.GetProperty("Select");
        Assert.Equal(2, from.GetArrayLength());
        Assert.Equal("Old", from[0].GetProperty("Entity").GetString());
        Assert.Equal("New", from[1].GetProperty("Entity").GetString());
        var alias = from[1].GetProperty("Name").GetString();
        Assert.Equal(alias, Source(select[0].GetProperty("Measure")));
        Assert.Equal(alias, Source(select[2].GetProperty("Measure")));
        Assert.Equal("alias", select[2].GetProperty("Name").GetString());
        Assert.Equal("m", Source(select[1].GetProperty("Column")));
        Assert.Equal("New.Y", root.GetProperty("OrderBy")[0].GetProperty("Expression").GetProperty("SelectRef").GetProperty("ExpressionName").GetString());
        Assert.Equal("X", root.GetProperty("Subquery").GetProperty("Query").GetProperty("Select")[0].GetProperty("Measure").GetProperty("Property").GetString());

        static string? Source(JsonElement field) => field.GetProperty("Expression").GetProperty("SourceRef").GetProperty("Source").GetString();
    }

    /// <summary>更改正文时跳过解析. 对受影响的歧义别名、重复键和取消不能返回成功.</summary>
    [Fact]
    public void NoBindingChangeSkipsReportAndAmbiguousBindingsFailClosed()
    {
        var source = """{"Measure":{"Expression":{"SourceRef":{"Source":"missing"}},"Property":"X"}}"""u8.ToArray();
        var changes = Rename(new("T", "X"), new("T", "Y"));
        Assert.Same(source, ReportMeasureReferences.Rewrite(source, changes with { Renames = new Dictionary<MeasureBinding, MeasureBinding>() }, default));
        Assert.Equal("INVALID_REPORT_REFERENCE", Assert.Throws<AppException>(() => ReportMeasureReferences.Rewrite(source, changes, default)).Code);
        var duplicate = """{"selector":{},"selector":{}}"""u8.ToArray();
        Assert.Equal("INVALID_REPORT_REFERENCE", Assert.Throws<AppException>(() => ReportMeasureReferences.Rewrite(duplicate, changes, default)).Code);
        Assert.Throws<OperationCanceledException>(() => ReportMeasureReferences.Rewrite(source, changes, new CancellationToken(true)));
    }

    /// <summary>使用与真实模型变更一致的表名及度量名比较器构造单项改名.</summary>
    private static ReportMeasureChanges Rename(MeasureBinding from, MeasureBinding to) => new(true,
        new Dictionary<MeasureBinding, MeasureBinding>(MeasureBinding.Comparer) { [from] = to }, new HashSet<MeasureBinding>(MeasureBinding.Comparer));
}
