// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\DesktopCommandsTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 通过正式 CLI 进程核对桌面业务目录、逐次返回、只读授权与首错停止.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Infrastructure.Udf.Catalog;
using PbiUtils.Infrastructure.Udf.Sources;
using Xunit;

namespace PbiUtils.Cli.Tests;

[Collection("CLI User Data")]
public sealed class DesktopCommandsTests
{
    /// <summary>隔离的 CLI 和 Host 只读使用已发布索引, 依赖候选含底层身份, 不返回函数正文.</summary>
    [Fact]
    public async Task UdfDependencyOptionsAreDiscoverableAndReadOnly()
    {
        var (code, output, _) = await CliTests.Run(CliTests.Executable, "desktop", "list", "desktop_udf_catalog", "--json");
        Assert.Equal(0, code);
        using var catalog = JsonDocument.Parse(output);
        var tool = catalog.RootElement.GetProperty("data");
        Assert.True(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.Contains("dependencyOptions", tool.GetProperty("inputSchema").GetProperty("properties").GetProperty("parameters")
            .GetProperty("properties").GetProperty("action").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));

        var registry = new UdfSourceStore(CliProcessProfile.Root);
        var source = await registry.SaveAsync("Dependency test", "https://github.com/example/dependency-test", null, null, default);
        var store = new UdfCatalogSnapshotStore(CliProcessProfile.Root, source);
        var package = new UdfPackage("Lib.One", "1.2.0-beta", new string('a', 64), "", "", new Dictionary<string, string>(), [],
            [new("Lib.One.Calculate", "() => 1", "", new Dictionary<string, string>())], DateTimeOffset.UnixEpoch);
        using (store.LockRefresh())
        {
            var staged = store.Stage([package], new(source.BaseUrl!, null, new string('b', 40)), default);
            using var published = store.Publish(staged, null, null, default);
        }
        var path = Path.Combine(CliProcessProfile.Root, "dependency-request.json");
        var parameters = new { action = "dependencyOptions", source = source.Id, sourceBaseline = source.Baseline, query = "calc" };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { parameters }));
        var (read, result, _) = await CliTests.Run(CliTests.Executable, "desktop", "run", "desktop_udf_catalog", "--request", path, "--json");
        Assert.True(read == 0, result);
        using var response = JsonDocument.Parse(result);
        var item = Assert.Single(response.RootElement.GetProperty("data").GetProperty("dependencyPage").GetProperty("items").EnumerateArray());
        Assert.Equal("Lib.One.Calculate", item.GetProperty("function").GetString());
        Assert.Equal(package.Version, item.GetProperty("version").GetString());
        Assert.Equal(package.Id, item.GetProperty("packageId").GetString());
        Assert.Equal(package.Hash, item.GetProperty("baseline").GetString());
        Assert.False(item.TryGetProperty("expression", out _));
        await registry.DeleteAsync(source.Id, source.Baseline!, default);
    }

    /// <summary>正式 CLI 单项发现须同时说明删表范围、确认字段和写权限.</summary>
    [Fact]
    public async Task ModelEditListsConfirmedTableDeletion()
    {
        var (code, output, _) = await CliTests.Run(CliTests.Executable, "desktop", "list", "desktop_model_edit", "--json");
        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output);
        var tool = document.RootElement.GetProperty("data");
        Assert.Contains("table.deleteBatch", tool.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Contains("desktop_project_inspect", tool.GetProperty("description").GetString(), StringComparison.Ordinal);
        var parameters = tool.GetProperty("inputSchema").GetProperty("properties").GetProperty("parameters");
        var fields = parameters.GetProperty("properties");
        Assert.Equal(["measure.batch", "measure.format", "table.deleteBatch", "table.set", "udf.deleteUnused"],
            fields.GetProperty("operation").GetProperty("enum").EnumerateArray().Select(item => item.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal("boolean", fields.GetProperty("confirm").GetProperty("type").GetString());
        var confirmation = Assert.Single(parameters.GetProperty("allOf").EnumerateArray(), rule =>
            rule.GetProperty("then").TryGetProperty("required", out var required) && required.EnumerateArray().Any(field => field.GetString() == "confirm"));
        Assert.Contains("table.deleteBatch", confirmation.GetProperty("if").GetProperty("properties").GetProperty("operation")
            .GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.True(confirmation.GetProperty("then").GetProperty("properties").GetProperty("confirm").GetProperty("const").GetBoolean());
        Assert.False(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
    }

    /// <summary>CLI 必须发现每项独立机器清单中的桌面和共享业务; MCP 的协议自省保留在 MCP.</summary>
    [Fact]
    public async Task CliDiscoversExactBusinessCatalog()
    {
        var (code, output, _) = await CliTests.Run(CliTests.Executable, "desktop", "list", "--json");
        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output);
        var actual = document.RootElement.GetProperty("data").EnumerateArray().Select(item => item.GetString()).ToArray();
        var expected = McpToolCoverageTests.ReadCases().Select(item => item.GetProperty("name").GetString())
            .Where(name => name is not ("server_info" or "desktop_sessions")).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
        Assert.DoesNotContain("desktop_project_open", actual);
        Assert.DoesNotContain("change_apply", actual);
    }

    /// <summary>输入保持打开时即取得 Unit、期间和主题颜色预览, 写入未授权时保留错误与退出码并停止后续请求.</summary>
    [Fact]
    public async Task SessionReturnsBeforeEofAndStopsAtDeniedWrite()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var start = new ProcessStartInfo(CliTests.Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in new[] { "desktop", "session", "--json" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteLineAsync("""{"name":"configuration_catalog","arguments":{"unitMarker":".amount"}}""");
            var first = await process.StandardOutput.ReadLineAsync(timeout.Token);
            using var preview = JsonDocument.Parse(first!);
            var unit = preview.RootElement.GetProperty("data").GetProperty("templateQueries")
                .EnumerateArray().Single(item => item.GetProperty("id").GetString() == "Unit");
            Assert.Contains(".amount", unit.GetProperty("expression").GetString());
            await process.StandardInput.WriteLineAsync("""{"name":"period_preview","arguments":{"baseMeasure":"Sales.amount","options":{"dateTable":"Calendar","dateColumn":"Dates","measureTable":"Measure","baseMeasures":["Sales.amount"],"templates":["AC"]}}}""");
            using var periods = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
            var generated = Assert.Single(periods.RootElement.GetProperty("data").GetProperty("measures").EnumerateArray());
            Assert.Equal("Sales.amount.00.AC", generated.GetProperty("name").GetString());
            // 使用超过普通 64 KiB 信封的导出主题, 经过真实 CLI、Host 和共享分段限额.
            var json = $$"""{"name":"{{new string('x', 100000)}}","dataColors":["#abcdef"]}""";
            var parameters = new { kind = "json", json, baseTheme = "classic2018", namingLanguage = "en" };
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { name = "desktop_configuration_themeColors", arguments = new { parameters } }));
            using var theme = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
            var colors = theme.RootElement.GetProperty("data").GetProperty("measures");
            Assert.Equal(15, colors.GetArrayLength());
            Assert.Equal("Color.Good", colors[8].GetProperty("name").GetString());
            var alternate = theme.RootElement.GetProperty("data").GetProperty("alternateMeasures");
            Assert.Equal("颜色.较好", alternate[8].GetProperty("name").GetString());
            Assert.Equal(colors[0].GetProperty("value").GetString(), alternate[0].GetProperty("value").GetString());
            Assert.Equal("Theme", colors[8].GetProperty("displayFolder").GetString());
            Assert.Equal("#ABCDEF", colors[0].GetProperty("value").GetString());
            Assert.Equal("#374649", colors[1].GetProperty("value").GetString());
            await process.StandardInput.WriteAsync("""
                {"name":"desktop_project_connectLocal","arguments":{"parameters":{}}}
                {"name":"doctor","arguments":{}}
                """);
            process.StandardInput.Close();
            using var denied = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
            Assert.Equal("MCP_WRITE_DISABLED", denied.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.Null(await process.StandardOutput.ReadLineAsync(timeout.Token));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(3, process.ExitCode);
            Assert.Empty(await errors);
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
