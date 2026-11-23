// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\Model\ScaffoldSampleDiagramLayout.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将样例关系视图的位置和视口绑定到新建工程的实际模型表.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.SampleData.Model;

/// <summary>投影内嵌布局, 每个保留节点引用本轮 TOM 表, 关系与列仍由模型定义.</summary>
internal static class ScaffoldSampleDiagramLayout
{
    /// <summary>在隔离语义模型目录写入七个示例视图, 缺失的表从每个视图中移除.</summary>
    /// <param name="modelDirectory">新工程内已核验绑定的语义模型目录.</param>
    /// <param name="model">完成所有选项组合的模型.</param>
    /// <param name="calendar">样例关系实际绑定的日期表, 可以缺省.</param>
    /// <param name="budget">同一次创建共用的输出预算.</param>
    /// <param name="token">落盘前和写入期间检查的取消令牌.</param>
    /// <exception cref="JsonException">内嵌布局不是有效 JSON.</exception>
    internal static void Write(string modelDirectory, TOM.Model model, TOM.Table? calendar, ScaffoldWriteBudget budget, CancellationToken token)
    {
        var layout = JsonNode.Parse(SampleResources.Read("pbip/demo.SemanticModel/diagramLayout.json"))!;
        foreach (var diagram in layout["diagrams"]!.AsArray())
        {
            var nodes = diagram!["nodes"]!.AsArray();
            for (var index = nodes.Count - 1; index >= 0; index--)
            {
                var node = nodes[index]!.AsObject();
                var name = node["nodeIndex"]!.GetValue<string>();
                var table = name switch
                {
                    "Calendar" => calendar,
                    "02_Unit" when model.Tables.Find("Unit") is { CalculationGroup: not null } unit => unit,
                    _ => model.Tables.Find(name)
                };
                // 日期表允许使用 Hour24 等名称, 只占用其实际业务角色的位置.
                if (table is null || (table == calendar && name != "Calendar"))
                {
                    nodes.RemoveAt(index);
                    continue;
                }
                node["nodeIndex"] = table.Name;
                if (string.IsNullOrEmpty(table.LineageTag)) node.Remove("nodeLineageTag");
                else node["nodeLineageTag"] = table.LineageTag;
            }
        }
        var path = Path.Combine(modelDirectory, "diagramLayout.json");
        ScaffoldModelFiles.WriteModelDocument(path, stream =>
        {
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            layout.WriteTo(writer);
        }, budget, token);
    }
}
