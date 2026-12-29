// FilePath    : pbi-utils\scripts\DocumentationReview\Program.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 联网生成目录差异, 并离线准备和合并已审阅的 DAX/M 简介.

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Documentation;

namespace PbiUtils.Tools.DocumentationReview;

internal static class Program
{
    private const string Catalog = "src/PbiUtils.Infrastructure/Documentation/catalog.json";

    /// <summary>执行检查、离线准备或离线合并; 参数错误返回 2, 操作失败返回 3, 取消返回 130.</summary>
    public static async Task<int> Main(string[] args)
    {
        var showProgress = args is [.., "--progress"];
        if (showProgress) args = args[..^1];
        if (args is not ["--check", not "--progress"] and not ["--prepare" or "--merge", not "--progress", not "--progress"])
        {
            Console.Error.WriteLine("Usage: DocumentationReview (--check <diff> | --prepare <diff> <review-output> | --merge <diff> <review>) [--progress]");
            return 2;
        }
        var elapsed = showProgress ? Stopwatch.StartNew() : null;
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += Cancel;
        try
        {
            var token = cancellation.Token;
            var catalogPath = Path.GetFullPath(Catalog);
            var diffPath = Path.GetFullPath(args[1]);
            var reviewPath = args.Length == 3 ? Path.GetFullPath(args[2]) : null;
            EnsureSeparatePaths(catalogPath, diffPath, reviewPath);
            if (args[0] == "--check") CatalogReviewFiles.ValidateOutput(diffPath);
            if (args[0] == "--prepare") CatalogReviewFiles.ValidateOutput(reviewPath!);

            ReportProgress("正在读取随包目录");
            var (baseline, baselineHash) = await CatalogReviewFiles.ReadAsync<DocSnapshot>(catalogPath, token);
            DocumentationService.Validate(baseline);
            if (baseline.ReviewedVersion != baseline.Version) throw new IOException("随包目录的版本与审阅版本不一致.");

            if (args[0] == "--check")
            {
                var existingDiff = await CatalogReviewFiles.ExistingDiffHashAsync(diffPath, token);
                var current = await CollectAsync(baseline, showProgress ? ReportProgress : null, token);
                ReportProgress("正在比对随包目录");
                var changes = CatalogReviewWorkflow.Compare(baseline, baselineHash, current);
                ReportProgress("正在写入差异文件");
                using var lease = CatalogReviewFiles.Lock(catalogPath);
                await CatalogReviewFiles.WriteAsync(diffPath, changes, overwrite: existingDiff is not null,
                    [(catalogPath, baselineHash), (diffPath, existingDiff)], token);
                Console.WriteLine($"核对完成，共 {current.Entries.Length} 条分类成员，{changes.Changes.Length} 项差异。差异文件已写入 {diffPath}。");
                return 0;
            }

            ReportProgress("正在读取本地差异");
            var (diff, diffHash) = await CatalogReviewFiles.ReadAsync<CatalogDiff>(diffPath, token);
            using var writeLease = CatalogReviewFiles.Lock(catalogPath);
            if (args[0] == "--prepare")
            {
                var existingReview = await CatalogReviewFiles.FingerprintAsync(reviewPath!, token);
                var review = CatalogReviewWorkflow.Prepare(baseline, baselineHash, diff, diffHash);
                ReportProgress("正在写入差异审阅文件");
                await CatalogReviewFiles.WriteAsync(reviewPath!, review, overwrite: existingReview is not null,
                    [(catalogPath, baselineHash), (diffPath, diffHash), (reviewPath!, existingReview)], token);
                Console.WriteLine($"已写入 {reviewPath}，包含 {review.Changes.Length} 项差异和 {review.Summaries.Length} 个待补简介的函数。请人工审阅差异，并填写 summaries 中的 summaryEn 和 summaryZh。");
                return 0;
            }

            ReportProgress("正在验证本地审阅文件");
            var (approved, reviewHash) = await CatalogReviewFiles.ReadAsync<CatalogReview>(reviewPath!, token);
            var merged = CatalogReviewWorkflow.Merge(baseline, baselineHash, diff, diffHash, approved);
            if (diff.Changes.Length == 0)
            {
                Console.WriteLine("审阅文件验证通过，当前差异为空。");
                return 0;
            }
            ReportProgress("正在合并到随包目录");
            await CatalogReviewFiles.WriteAsync(catalogPath, merged, overwrite: true,
                [(catalogPath, baselineHash), (diffPath, diffHash), (reviewPath!, reviewHash)], token);
            Console.WriteLine($"合并完成，已将 {diff.Changes.Length} 项差异写入 {catalogPath}。");
            return 0;
        }
        catch (OperationCanceledException) { return 130; }
        catch (Exception error) when (error is AppException or IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(error.Message);
            return 3;
        }
        finally { Console.CancelKeyPress -= Cancel; }

        // 统一为启用进度的采集与处理阶段输出累计耗时.
        void ReportProgress(string message)
        {
            if (elapsed is not null)
                Console.WriteLine($"{message} · 已耗时 {elapsed.Elapsed:hh\\:mm\\:ss}");
        }

        // 用户取消时先停止当前在线读取, 保留已审阅目录.
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; cancellation.Cancel(); }
    }

    /// <summary>限制正式目录、差异文件和审阅文件为三个独立路径, 避免覆盖工作输入.</summary>
    private static void EnsureSeparatePaths(string catalog, string diff, string? review)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(catalog, diff) ||
            StringComparer.OrdinalIgnoreCase.Equals(catalog, review) ||
            StringComparer.OrdinalIgnoreCase.Equals(diff, review))
            throw new IOException("随包目录、差异文件和审阅文件必须使用不同路径.");
    }

    /// <summary>只有检查命令调用官方采集器; 来源失败或取消时传播异常, 附加链接不可用则沿用上次链接.</summary>
    private static async Task<DocSnapshot> CollectAsync(DocSnapshot baseline, Action<string>? progress, CancellationToken token)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        });
        var collector = new DocumentationCollector(client);
        var current = await collector.CollectForReviewAsync(
            progress is null ? null : CreateCollectionProgress(progress),
            token,
            progress is null ? null : delay => progress($"Microsoft Learn 返回 HTTP 429，将等待至少 {Math.Ceiling(delay.TotalSeconds):0} 秒再重试"));
        if (!current.GuideVerified) Console.Error.WriteLine("DAX Guide 暂时无法核验, 沿用已核实的链接. Microsoft Learn 目录核验继续.");
        return DocumentationCollector.PreserveGuideLinks(current, baseline);
    }

    /// <summary>通过 reportProgress 转发实际采集阶段, 每 5 个百分点区间最多报告一次.</summary>
    private static Action<int, int> CreateCollectionProgress(Action<string> reportProgress)
    {
        var lastInterval = -1;
        return (completed, total) =>
        {
            var percent = 100 * completed / total;
            var interval = percent / 5;
            if (interval <= lastInterval) return;
            lastInterval = interval;
            var phase = percent switch
            {
                < 10 => "读取 Microsoft Learn 目录与 DAX Guide 链接",
                < 20 => "读取 DAX 与 M 函数分类",
                < 25 => "核对 Microsoft Learn 站点地图中的 DAX 与 M 函数页",
                < 100 => "读取双语函数详情并计算指纹",
                _ => "官方资料采集完成"
            };
            reportProgress($"采集进度 {percent}% · {phase}");
        };
    }
}
