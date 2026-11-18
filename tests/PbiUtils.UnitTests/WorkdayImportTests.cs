// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\WorkdayImportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证自定义覆盖导入、规范化输出和最终合并预算.

using PbiUtils.Application.Calendar;
using System.Globalization;
using System.Text;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>导入与最终覆盖统一复用应用层的有界解析器.</summary>
public sealed class WorkdayImportTests
{
    /// <summary>规范化预算按可移植JSON文本计量, 补充平面、行分隔符和反斜杠与前端相同.</summary>
    [Fact]
    public void NormalizedJsonPreservesValidUnicodeScalars()
    {
        var values = new[] { new WorkdayOverride("2024-01-01", "工作日", "😀中\u2028\"\\uD83D") };
        var expected = "[{\"date\":\"2024-01-01\",\"status\":\"工作日\",\"description\":\"😀中\u2028\\\"\\\\uD83D\"}]";
        Assert.Equal(expected, Encoding.UTF8.GetString(WorkdayImport.SerializeNormalized(values)));
    }
    /// <summary>内容导入支持BOM、声明表头、引用逗号及双引号转义, 并按日期规范化.</summary>
    [Fact]
    public void CsvAndTsvNormalizeToSameOverrides()
    {
        const string csv = "\uFEFFdate,status,description\r\n2026-02-18,假期,\"节日,休息\"\r\n2026-02-17,工作日,\"描述\"\"说明\"\r\n";
        var actual = WorkdayImport.Parse(csv, "csv", 2026, 2026);
        Assert.Equal([new("2026-02-17", "工作日", "描述\"说明"), new WorkdayOverride("2026-02-18", "假期", "节日,休息")], actual);
        const string tsv = "日期\t状态\t描述\n2026-02-17\t工作日\t描述\"说明\n";
        Assert.Throws<AppException>(() => WorkdayImport.Parse(tsv, "tsv", 2026, 2026));
        Assert.Equal(actual, WorkdayImport.Parse("日期\t状态\t描述\n2026-02-18\t假期\t节日,休息\n2026-02-17\t工作日\t\"描述\"\"说明\"", "\t", 2026, 2026));
    }

    /// <summary>五种业务状态独立导入, 保留实际选择.</summary>
    [Theory]
    [InlineData("工作日")]
    [InlineData("周末")]
    [InlineData("补班")]
    [InlineData("调休")]
    [InlineData("假期")]
    public void DeclaredStatusesAreExact(string status)
    {
        Assert.Equal(status, Assert.Single(WorkdayImport.Parse($"Date,Status,Description\n2026-01-01,{status},", ",", 2026, 2026)).Status);
    }

    /// <summary>错误整批拒绝并给出原始行号, 不返回可误用的部分结果.</summary>
    [Theory]
    [InlineData("2026-01-01,工作日,a\n2026-01-01,工作日,a")]
    [InlineData("2026-01-01,工作日,a\n2026-01-01,假期,b")]
    [InlineData("2026-1-01,调休,a")]
    [InlineData("2025-01-01,周末,a")]
    [InlineData("2026-02-30,补班,a")]
    [InlineData("2026-01-01,true,a")]
    [InlineData("2026-01-01,休息日,a")]
    [InlineData("2026-01-01,yes,a")]
    [InlineData("2026-01-01,假期,\"a\nb\"")]
    [InlineData("2026-01-01,工作日,\"a\"garbage")]
    [InlineData("2026-01-01,调休,\"unfinished")]
    [InlineData("2026-01-01,补班,a,extra")]
    [InlineData("2026-01-01,周末,a\u0000b")]
    public void InvalidRowsRejectWholeImport(string rows)
    {
        var error = Assert.Throws<AppException>(() => WorkdayImport.Parse("date,status,description\n" + rows, ",", 2026, 2026));
        Assert.Equal("INVALID_WORKDAY_IMPORT", error.Code);
        Assert.Contains("行", error.Message, StringComparison.Ordinal);
    }

    /// <summary>表头、分隔符和UTF8原文预算必须先行校验.</summary>
    [Fact]
    public void HeaderDelimiterAndUtf8BudgetAreBounded()
    {
        Assert.Throws<AppException>(() => WorkdayImport.Parse("date,status,unknown\n2026-01-01,工作日,a", ",", 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.Parse("date,isWorkday,name\n2026-01-01,true,a", ",", 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.Parse("date;status;description", ";", 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.Parse("date,status,description\n2026-01-01,工作日," + new string('中', 700000), ",", 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.Parse("date,status,description\n2026-01-01,工作日,\uD800", ",", 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.Parse("", ",", 2026, 2026));
    }

    /// <summary>最终合并数量、规范化 JSON 字节及描述上限独立受约束.</summary>
    [Fact]
    public void FinalMergedOverrideBudgetUsesNormalizedUtf8Json()
    {
        var first = new DateOnly(1900, 1, 1);
        var shortRows = Enumerable.Range(0, 10000).Select(index => new WorkdayOverride(first.AddDays(index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "假期", "")).ToArray();
        Assert.Equal(9198, WorkdayImport.ValidateFinal(shortRows[..9198], 1900, 2100).Length);
        Assert.Contains("512 KiB", Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal(shortRows[..9199], 1900, 2100)).Message, StringComparison.Ordinal);
        Assert.Contains("10000", Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal([.. shortRows, new("2100-01-01", "调休", "")], 1900, 2100)).Message, StringComparison.Ordinal);
        var chineseRows = Enumerable.Range(0, 1000).Select(index => new WorkdayOverride(first.AddDays(index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "补班", new string('中', 200))).ToArray();
        Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal(chineseRows, 1900, 2100));
        var valid = WorkdayImport.ValidateFinal([new("2026-01-02", "补班", "  公司班  "), new("2026-01-01", "假期", "")], 2026, 2026);
        Assert.Equal("公司班", valid[1].Description);
        Assert.Equal("[{\"date\":\"2026-01-01\",\"status\":\"假期\",\"description\":\"\"},{\"date\":\"2026-01-02\",\"status\":\"补班\",\"description\":\"公司班\"}]", Encoding.UTF8.GetString(WorkdayImport.SerializeNormalized(valid)));
        Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal([new("2026-01-01", "假期", new string('a', 201))], 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal([new("2026-01-01", "假期", "\t")], 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal([new("2026-01-01", "假期", ""), new("2026-01-01", "补班", "")], 2026, 2026));
        Assert.Throws<AppException>(() => WorkdayImport.ValidateFinal([new("2026-01-01", "休息日", "")], 2026, 2026));
    }
}
