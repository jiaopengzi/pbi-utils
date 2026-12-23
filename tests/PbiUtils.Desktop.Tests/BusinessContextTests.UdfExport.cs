// FilePath    : pbi-utils\tests\PbiUtils.Desktop.Tests\BusinessContextTests.UdfExport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 经真实 GUI 管道和后台组合验证本地 UDF 导出选择、预览授权与跨文档撤销.

using System.Text.Json;
using System.Threading.Channels;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Hosting;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.Desktop.Tests;

public sealed partial class BusinessContextTests
{
    /// <summary>用真实本地库和模板文件运行完整预览、拒绝覆盖和提交. 仅系统目录选择由测试回应.</summary>
    [Fact]
    public async Task UdfExportRequiresAnExplicitOverwriteAndConsumesTheBoundPreview()
    {
        var directory = await CreateUdfExportTargetAsync();
        var readme = Path.Combine(directory, "src", "README.md");
        var tmdl = Path.Combine(directory, "src", "lib", "functions.tmdl");
        var gui = await ConnectExportGuiAsync(() => directory);
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { directory })));
        Assert.Empty(gui.Selections);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.Equal("zh-cn", Assert.Single(gui.Selections).Parameters.GetProperty("locale").GetString());
        Assert.Equal(directory, preview.GetProperty("directory").GetString());
        var package = Assert.Single(preview.GetProperty("packages").EnumerateArray());
        Assert.Equal("Test.Lib", package.GetProperty("packageId").GetString());
        Assert.Equal("Test.Lib.X", Assert.Single(package.GetProperty("functions").EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(package.GetProperty("prerequisites").EnumerateArray());
        Assert.Equal("src/README.md", Assert.Single(preview.GetProperty("overwriteFiles").EnumerateArray()).GetString());
        var digest = preview.GetProperty("digest").GetString();
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExport", new { digest })));
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExport", new { digest, directory, allowOverwrite = true, allowRemoval = false })));
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", ErrorCode(await gui.CallAsync("udf.localExport", new { digest, allowOverwrite = false, allowRemoval = false })));
        Assert.Equal("original", await File.ReadAllTextAsync(readme));
        Assert.False(File.Exists(tmdl));
        Assert.Empty(gui.Commits);

        await gui.CallAsync("ui.saveSettings", new { locale = "en-us" });
        var approved = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.Equal("en-us", gui.Selections.Last().Parameters.GetProperty("locale").GetString());
        var first = approved.GetProperty("digest").GetString();
        var options = new { indexPosition = "prepend", choices = new[] { new { packageId = "Test.Lib", name = "Test.Lib.X", version = "1.0.0" } } };
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { digest = new string('0', 64), options })));
        approved = (await gui.CallAsync("udf.localExportPreview", new { digest = first, options })).GetProperty("result");
        Assert.Equal(2, gui.Selections.Count);
        Assert.Equal("prepend", approved.GetProperty("packages")[0].GetProperty("indexMode").GetString());
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", new { digest = first, allowOverwrite = true, allowRemoval = false })));
        var input = new { digest = approved.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        var written = await gui.CallAsync("udf.localExport", input);
        Assert.True(written.TryGetProperty("result", out var result), written.GetRawText());
        Assert.True(JsonElement.DeepEquals(approved, result));
        Assert.Contains("Test.Lib.X", await File.ReadAllTextAsync(tmdl));
        Assert.EndsWith("original", await File.ReadAllTextAsync(readme));
        Assert.Contains("Test.Lib.X", await File.ReadAllTextAsync(Path.Combine(directory, "functions.lock.json")));
        Assert.Equal("Test.Lib.X\n", await File.ReadAllTextAsync(Path.Combine(directory, "docs/functions/Test.Lib.X.md")));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));
    }

    /// <summary>预览只属于选择目录的 GUI 文档. 新选择取消、导航或其他客户端都不能复用原目录.</summary>
    [Fact]
    public async Task UdfExportRejectsAnotherClientCancelledSelectionAndPreviousDocument()
    {
        var directory = await CreateUdfExportTargetAsync();
        string? selection = directory;
        var gui = await ConnectExportGuiAsync(() => selection);
        var other = await ConnectExportGuiAsync(() => directory);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var input = new { digest = preview.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await other.CallAsync("udf.localExport", input)));
        Assert.Empty(other.Selections);
        selection = null;
        Assert.Equal("CANCELLED", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { })));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));

        selection = directory;
        var current = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var fresh = new { digest = current.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        await gui.Client.Peer.InvokeAsync("gui.invalidate", Json(new { documentEpoch = 1 }));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", fresh, 1)));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(directory, "src", "README.md")));
        Assert.Empty(gui.Commits);
    }

    /// <summary>在隔离用户根创建单函数和已存在说明文件的 DAX Lib 包, 返回选取目录.</summary>
    private async Task<string> CreateUdfExportTargetAsync()
    {
        var directory = Path.Combine(root, "repository");
        Directory.CreateDirectory(Path.Combine(directory, "src", "lib"));
        await File.WriteAllTextAsync(Path.Combine(directory, "src", "manifest.daxlib"),
            """{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"test"}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "src", "README.md"), "original");
        await new LocalUdfStore(root).CreateAsync(new(1, "Test.Lib.X", "1.0.0", "function 'Test.Lib.X' = () => 1", "Test.Lib.X", []), default);
        return directory;
    }

    /// <summary>建立独立 GUI 上下文, 仅向预览的受限目录回调提供本测试的路径或取消.</summary>
    private async Task<ExportGui> ConnectExportGuiAsync(Func<string?> choose)
    {
        var messages = Channel.CreateUnbounded<GuiHostMessage>();
        var selections = new List<GuiHostCallback>();
        var gui = await BusinessHostClient.ConnectAsync(settings, new("gui", true, "test"), (method, value, _) =>
        {
            Assert.Equal("gui.callback", method);
            var callback = value.Deserialize<GuiHostCallback>(GuiHostJson.Options)!;
            Assert.Equal("selectUdfDirectory", callback.Kind);
            selections.Add(callback);
            return Task.FromResult(Json(new GuiPathSelection(choose())));
        }, (method, value, token) => method == "bridge.message"
            ? messages.Writer.WriteAsync(value.Deserialize<GuiHostMessage>(GuiHostJson.Options)!, token).AsTask()
            : Task.CompletedTask, default);
        clients.Add(gui);
        return new(gui, messages.Reader, selections);
    }

    /// <summary>从业务错误信封中读取稳定错误码. 成功信封不应进入此分支.</summary>
    private static string? ErrorCode(JsonElement response) => response.GetProperty("error").GetProperty("code").GetString();

    /// <summary>只在单个 GUI 内顺序发起请求, 核验真实回复的文档、提交阶段和请求归属.</summary>
    private sealed record ExportGui(BusinessHostClient Client, ChannelReader<GuiHostMessage> Messages, List<GuiHostCallback> Selections)
    {
        public List<string> Commits { get; } = [];

        /// <summary>等待指定请求的终态, 提交事件单独记录. 错发、超时或协议形状无效时失败.</summary>
        public async Task<JsonElement> CallAsync(string method, object input, long epoch = 0)
        {
            var id = Guid.NewGuid().ToString("N");
            var request = new GuiHostRequest(epoch, Json(new { protocolVersion = 1, id, method, @params = input }));
            await Client.Peer.InvokeAsync("gui.invoke", Json(request));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var response = await Messages.ReadAsync(timeout.Token);
                Assert.Equal(epoch, response.DocumentEpoch);
                if (response.Message.TryGetProperty("requestPhase", out var phase))
                {
                    Assert.Equal(id, phase.GetProperty("requestId").GetString());
                    if (phase.GetProperty("phase").GetString() == "committing") Commits.Add(id);
                    continue;
                }
                Assert.Equal(id, response.Message.GetProperty("id").GetString());
                return response.Message;
            }
        }
    }
}
