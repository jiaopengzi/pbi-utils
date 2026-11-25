// FilePath    : pbi-utils\src\PbiUtils.Windows\Desktop\Discovery\DesktopReportPageCount.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从已发现的 Desktop 窗口只读取得报表导航标签数量, 包括隐藏页.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using PbiUtils.Application.Connections;

namespace PbiUtils.Windows.Desktop.Discovery;

/// <summary>只观察报表导航的无障碍树, 不切换视图、读取页面名称或打开文件.</summary>
internal static class DesktopReportPageCount
{
    /// <summary>在线程池读取本次模型对应窗口的唯一报表标签栏, 排除查询和模型布局标签.</summary>
    /// <param name="endpoint">发现并核验过的本机 Desktop 和子引擎.</param>
    /// <param name="token">在同步 UI Automation 调用边界检查取消.</param>
    /// <returns>当前报表包含隐藏页的标签数. 加载中、窗口不可读或来源不唯一时返回 null.</returns>
    internal static int? Read(PowerBiEndpoint endpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.GetProcessById(endpoint.ProcessId);
            if (endpoint.EngineProcessId is not int engineId || process.ProcessName != "PBIDesktop" || process.MainWindowHandle == IntPtr.Zero) return null;
            using var engine = Process.GetProcessById(engineId);
            if (engine.StartTime.ToUniversalTime().Ticks != endpoint.EngineStarted) return null;
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            if (window.Current.ProcessId != endpoint.ProcessId) return null;
            var strips = window.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tab),
                new PropertyCondition(AutomationElement.ClassNameProperty, "carouselScrollPane")));
            int? count = null;
            foreach (AutomationElement strip in strips)
            {
                token.ThrowIfCancellationRequested();
                var navigation = TreeWalker.RawViewWalker.GetParent(strip);
                if (navigation is null || !navigation.Current.ClassName.Split(' ').Contains("explorationNavigationContent", StringComparer.Ordinal)
                    || TreeWalker.RawViewWalker.GetParent(navigation)?.Current.AutomationId != "desktopExplorationHost") continue;
                if (count.HasValue) return null;
                count = strip.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)).Count;
            }
            return count > 0 && !engine.HasExited && !process.HasExited ? count : null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or Win32Exception or TimeoutException
            or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            // 窗口关闭或辅助功能不可用时仍可展示 TOM 返回的模型计数.
            return null;
        }
    }
}
