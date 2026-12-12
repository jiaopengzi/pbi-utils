// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Scaffolding\ScaffoldBridgeParameters.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 定义脚手架受限请求 DTO 和严格解析, 不持有草稿或宿主目录授权.

using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Host.Bridge.Protocol;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

using PbiUtils.Infrastructure.Gui;

using PbiUtils.Application.TemplateMeasures;

namespace PbiUtils.Host.Bridge.Scaffolding;

/// <summary>解析错误使用原有固定错误码, 未知字段和类型继续拒绝.</summary>
internal static class ScaffoldBridgeParameters
{
    internal sealed record BaseInput(string TemplateId, string TemplateBaseline, string ProjectName, string Locale, bool GitInitialize = false,
        string? UnitMarker = null, DwmqhyMarkers? DwmqhyMarkers = null, DwmqhyDate? DwmqhyDate = null,
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] Dictionary<string, int>? CalculationGroupPrecedences = null);
    internal sealed record DraftInput(string Section, JsonElement Value, string? DraftId = null, int? Revision = null);
    internal sealed record PreviewInput(string DraftId, int Revision, JsonElement ProjectOnlyMeasureIndexes = default)
    {
        /// <summary>按本次完整草稿的零基行号排除仅本项目使用的偏好. 不改写计划, 重复、越界及非整数在偏好写入前拒绝.</summary>
        internal TemplateMeasureDefinition[]? Preferences(TemplateMeasureDefinition[]? measures)
        {
            if (ProjectOnlyMeasureIndexes.ValueKind == JsonValueKind.Undefined) return measures;
            if (ProjectOnlyMeasureIndexes.ValueKind != JsonValueKind.Array || ProjectOnlyMeasureIndexes.GetArrayLength() > 128)
                throw BridgeBusinessInput.Invalid();
            HashSet<int> excluded = [];
            foreach (var value in ProjectOnlyMeasureIndexes.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var index)
                    || index < 0 || index >= (measures?.Length ?? 0) || !excluded.Add(index)) throw BridgeBusinessInput.Invalid();
            }
            return measures?.Where((_, index) => !excluded.Contains(index)).ToArray();
        }
    }
    internal sealed record CreateInput(string DraftId, int Revision, string Digest);
    internal sealed record DigestInput(string Digest);
    internal sealed record TemplateInput(string TemplateId, string TemplateBaseline);
    internal sealed record MeasureInput(int Index, TemplateMeasureDefinition? Item);
    /// <summary>按公历日期修改一条自定义覆盖, 状态和描述由共享日期契约验证.</summary>
    internal sealed record WorkdayInput(string Date, string Status, string Description, bool Remove = false);
    internal sealed record UdfFunctionInput(string Source, string PackageId, string FunctionName, bool Selected, string? Version = null, string? Baseline = null, string? SourceBaseline = null, string? CatalogBaseline = null);

}
