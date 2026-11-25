// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PrototypeAdjustmentTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证原地直接写入、历史文件保留、冲突拒绝边界.

using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using Xunit;
namespace PbiUtils.UnitTests;

public sealed class PrototypeAdjustmentTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-adjustment-" + Guid.NewGuid().ToString("N"));

    /// <summary>文件夹具经过真实原地文件事务, 连续修改不创建历史备份, 旧基线拒绝外部修改且现有历史文件原样保留.</summary>
    [Fact]
    public async Task InPlaceUpdatesWithoutHistoryAndRejectsStaleSource()
    {
        Directory.CreateDirectory(root);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        var fixture = PbipFixture.Create(Path.Combine(root, "project"));
        var projects = new ProjectService(new ProjectReader());
        var original = await projects.InspectAsync(fixture, default);
        var measure = Assert.Single(original.Model.Measures);
        var request = new ModelEditRequest("measure.set", measure.Name, "description", "第一版", measure.Table);
        async Task<string> Prepare(string value) => await workspace.PrepareAsync(await projects.InspectAsync(fixture, default), [request with { Value = value }], default);
        var plan = await Prepare("第一版");
        Assert.Equal(original.BaselineId, (await projects.InspectAsync(fixture, default)).BaselineId);
        var result = await workspace.PublishAsync(plan, default);
        Assert.Equal(fixture, result.ProjectPath);
        Assert.Equal("第一版", Assert.Single((await projects.InspectAsync(fixture, default)).Model.Measures).Description);
        Assert.False(Directory.Exists(Path.Combine(root, "user", "backup")));
        var second = await Prepare("第二版");
        await workspace.PublishAsync(second, default);
        Assert.Equal("第二版", Assert.Single((await projects.InspectAsync(fixture, default)).Model.Measures).Description);
        Assert.False(Directory.Exists(Path.Combine(root, "user", "backup")));
        var stale = await Prepare("不能覆盖");
        var external = Path.Combine(root, "project", "config", "external.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(external)!);
        File.WriteAllText(external, "另一进程");
        Assert.Equal("STALE_BASELINE", (await Assert.ThrowsAsync<AppException>(() => workspace.PublishAsync(stale, default))).Code);
        Assert.Equal("第二版", Assert.Single((await projects.InspectAsync(fixture, default)).Model.Measures).Description);
        var cancelled = await Prepare("第一版");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.PublishAsync(cancelled, new(true)));
        Assert.Equal("第二版", Assert.Single((await projects.InspectAsync(fixture, default)).Model.Measures).Description);
        var historical = Path.Combine(root, "user", "backup", "unreadable-history.json");
        Directory.CreateDirectory(Path.GetDirectoryName(historical)!);
        File.WriteAllText(historical, "not a valid historical manifest");
        var direct = await Prepare("第三版");
        await workspace.PublishAsync(direct, default);
        Assert.Equal("第三版", Assert.Single((await projects.InspectAsync(fixture, default)).Model.Measures).Description);
        Assert.Equal("另一进程", File.ReadAllText(external));
        Assert.Equal("not a valid historical manifest", File.ReadAllText(historical));
        Assert.Equal([historical], Directory.GetFiles(Path.Combine(root, "user", "backup"), "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(root, ".pbi-utils-stage-*"));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
