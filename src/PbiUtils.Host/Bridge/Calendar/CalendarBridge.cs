// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Calendar\CalendarBridge.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 处理日期预览和自定义覆盖解析; 文档代际和请求排空由宿主管理.

using System.Text.Json;
using PbiUtils.Application.Calendar;
using PbiUtils.Infrastructure;
using static PbiUtils.Host.Bridge.Protocol.BridgeBusinessInput;

namespace PbiUtils.Host.Bridge.Calendar;

/// <summary>无门闩或生命周期状态的日期业务协作者, 原 owner 在进入前完成排队和当前代次核验.</summary>
internal sealed class CalendarBridge(Func<string, string, ScaffoldCalendarOptions, string, CancellationToken, Task<ScaffoldCalendarProgram>>? previewCalendar)
{
    internal sealed record WorkdayParseInput(string Text, string Delimiter, int StartYear, int EndYear);

    /// <summary>执行只读日期业务, 返回前再次核验文档代次.</summary>
    /// <param name="method">已经受理的固定日期方法.</param>
    /// <param name="parameters">经原预算与重复字段校验的参数.</param>
    /// <param name="ensureCurrent">由唯一 owner 提供的原代际复核.</param>
    /// <param name="token">原请求的取消令牌.</param>
    /// <returns>预览或解析结果; 未支持方法、过期文档及业务错误按原路径传播.</returns>
    internal async Task<object> HandleAsync(string method, JsonElement parameters, Action ensureCurrent, CancellationToken token)
    {
        switch (method)
        {
            case "calendar.preview":
                var preview = CalendarPreviewInput.Parse(parameters);
                if (preview.Text("kind") != "template" || previewCalendar is null) throw Unsupported();
                var program = await previewCalendar(preview.Text("templateId"), preview.Text("templateBaseline"), preview.Calendar, preview.Locale, token);
                token.ThrowIfCancellationRequested(); ensureCurrent();
                return CalendarPreviewResult.Create(preview, program);
            case "calendar.parseWorkdays":
                var importing = Read<WorkdayParseInput>(parameters);
                var overrides = await Task.Run(() => WorkdayImport.Parse(importing.Text, importing.Delimiter, importing.StartYear, importing.EndYear), token);
                token.ThrowIfCancellationRequested(); ensureCurrent();
                return new { overrides };
            default: throw Unsupported();
        }
    }
}
