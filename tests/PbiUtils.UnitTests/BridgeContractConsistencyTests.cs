// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\BridgeContractConsistencyTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 自动检测方法注册、C# 分发、TypeScript 映射与机器 schema 漂移.

using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Host.Bridge.Protocol;
using PbiUtils.Host.Bridge.Session;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Infrastructure.Gui;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class BridgeContractConsistencyTests
{
    /// <summary>新增或删除任意实际 handler 时, 其他三处契约必须同步且不能有重复注册.</summary>
    [Fact]
    public void RegistryDispatcherTypesAndSchemaAgree()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "pbi-utils.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "contracts/bridge.schema.json")));
        // 可提交的机器契约独立于业务实现和测试夹具.
        var declared = BridgeMethods.All.Order().ToArray();
        Assert.Equal(declared.Length, declared.Distinct().Count());
        // GUI 写回执由独立的业务元数据决定, 注册方法缺少分类会跳过写入协调.
        Assert.All(declared, method => Assert.True(BusinessOperationCatalog.TryGet(method, out _), method));
        Assert.Equal(declared, schema.RootElement.GetProperty("properties").GetProperty("method").GetProperty("enum").EnumerateArray().Select(v => v.GetString()!).Order().ToArray());
        var bridge = Path.Combine(root.FullName, "src/PbiUtils.Host/Bridge/Session");
        // 只核对各领域的真实实现, 防止处理器遗留未注册方法. 实际路由通过请求入口单独验证.
        var handlers = Directory.EnumerateFiles(bridge, "BridgeSession.*.cs")
            .SelectMany(path => DispatcherCases().Matches(File.ReadAllText(path)).Select(match => match.Groups[1].Value))
            .Append("request.cancel"); // 取消的真正实现仅在中央控制通道中.
        AssertMethods(declared, handlers);
        var types = File.ReadAllText(Path.Combine(root.FullName, "web/src/bridge/methods.ts"));
        var mapping = Interface(types, "Methods");
        Assert.Contains("extends ScaffoldMethods", mapping);
        // 新建类型化子契约仍逐项纳入, 不读取 re-export 或 DTO 中的其他字段.
        var scaffold = File.ReadAllText(Path.Combine(root.FullName, "web/src/features/scaffold/contracts.ts"));
        mapping += Interface(scaffold, "ScaffoldMethods");
        AssertMethods(declared, TypeScriptMethods().Matches(mapping).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
        var rules = schema.RootElement.GetProperty("allOf").EnumerateArray().ToArray();
        Assert.Equal(declared, rules.Select(r => r.GetProperty("if").GetProperty("properties").GetProperty("method").GetProperty("const").GetString()!).Order().ToArray());
        Assert.All(rules, r => Assert.False(r.GetProperty("then").GetProperty("properties").GetProperty("params").GetProperty("additionalProperties").GetBoolean()));
    }

    /// <summary>每个注册名都通过真实请求入口找到自己的处理器; 只有取消入口能接受独立 requestId 的探测参数.</summary>
    [Fact]
    public async Task EveryRegisteredMethodReachesItsHandler()
    {
        JsonElement response = default;
        using var session = new BridgeSession(new(false, null), new(new RuntimeEnvironment()),
            message => response = JsonSerializer.Deserialize<JsonElement>(message), "test");
        foreach (var method in BridgeMethods.All)
        {
            var request = JsonSerializer.Serialize(new { protocolVersion = 1, id = method, method, @params = new { requestId = "idle" } });
            await session.ReceiveAsync(OriginPolicy.Production, request);
            Assert.Equal(method, response.GetProperty("id").GetString());
            if (method == "request.cancel")
            {
                var cancellation = response.GetProperty("result");
                Assert.False(cancellation.GetProperty("accepted").GetBoolean());
                Assert.Equal("NOT_IN_FLIGHT", cancellation.GetProperty("reason").GetString());
            }
            else
            {
                // 独立会话没有真实目标或写适配. 对探测字段应返回业务/参数拒绝, 错路由则返回 UNKNOWN_METHOD.
                Assert.True(response.TryGetProperty("error", out var error), method);
                var code = error.GetProperty("code").GetString();
                Assert.True(code is not ("UNKNOWN_METHOD" or "EXECUTION_FAILED"), $"{method}: {code}");
            }
        }
    }

    /// <summary>每一层实际声明必须完整且唯一, 不使用去重隐藏重复或缺失.</summary>
    /// <param name="declared">已排序的白名单全集.</param>
    /// <param name="methods">当前路由、业务分发或类型映射的实际声明.</param>
    private static void AssertMethods(string[] declared, IEnumerable<string> methods)
    {
        var actual = methods.Order().ToArray();
        Assert.Equal(actual.Length, actual.Distinct().Count());
        Assert.Equal(declared, actual);
    }

    /// <summary>只读取顶层接口本体, 不依赖下一个 DTO 名称或兼容导出的文件位置.</summary>
    /// <param name="source">使用仓库统一缩进的 TypeScript 源码.</param>
    /// <param name="name">固定接口名称.</param>
    /// <returns>包含声明和本体的接口文本; 声明或边界缺失即验收失败.</returns>
    private static string Interface(string source, string name)
    {
        var start = source.IndexOf("export interface " + name, StringComparison.Ordinal);
        Assert.True(start >= 0, $"缺少接口 {name}");
        var end = source.IndexOf("\n}", start, StringComparison.Ordinal);
        Assert.True(end > start, $"接口 {name} 没有完整本体");
        return source[start..(end + 2)];
    }
    /// <summary>提取实际 switch 的固定 handler 名称.</summary>
    [GeneratedRegex("case \"([^\"]+)\":")]
    private static partial Regex DispatcherCases();
    /// <summary>从顶层方法映射中提取带引号的名称或普通标识符, 不匹配嵌套的类型字段.</summary>
    [GeneratedRegex("^    (?:\"([^\"]+)\"|([a-zA-Z_][a-zA-Z_0-9]*)): ", RegexOptions.Multiline)]
    private static partial Regex TypeScriptMethods();
}
