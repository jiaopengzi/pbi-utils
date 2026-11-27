// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PeriodVerificationBaselineTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从可人工复核的日期区间和算式重算固定时间智能样例的全部预设.

using System.Globalization;
using System.Text.Json;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>不执行产品 DAX, 从固定事实和书面口径独立计算矩阵的正确值.</summary>
public sealed class PeriodVerificationBaselineTests
{
    /// <summary>逐日重算累计, 逐项重算差额与分母, 同时核对模板覆盖和矩阵用数值.</summary>
    [Fact]
    public void AllPresetsAgreeWithTheirDocumentedIntervalsAndArithmetic()
    {
        using var stream = typeof(SampleDataAdapter).Assembly.GetManifestResourceStream("PbiUtils.PeriodVerification.Expected.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var amounts = new Dictionary<string, int>();
        var epoch = new DateOnly(2025, 1, 1);
        var rows = document.RootElement.EnumerateArray().ToArray();
        Assert.Equal(ScaffoldTimeIntelligence.Templates.Select(t => t.Id), rows.Select(r => r.GetProperty("id").GetString()));
        foreach (var row in rows)
        {
            var id = row.GetProperty("id").GetString()!;
            var basis = row.GetProperty("basis").GetString()!;
            int numerator, denominator = 1;
            if (char.IsAsciiDigit(basis[0]))
            {
                var dates = basis.Split(" 至 ").Select(value => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray();
                Assert.InRange(dates[0], epoch, dates[^1]);
                Assert.InRange(dates[^1], epoch, new DateOnly(2026, 12, 31));
                numerator = Enumerable.Range(dates[0].DayNumber - epoch.DayNumber + 1, dates[^1].DayNumber - dates[0].DayNumber + 1).Sum();
            }
            else
            {
                var fraction = basis.Split(" / ");
                var terms = fraction[0].Trim('(', ')').Split(" - ");
                Assert.Equal(2, terms.Length);
                numerator = amounts[terms[0]] - amounts[terms[1]];
                if (id.EndsWith('%'))
                {
                    Assert.Equal(2, fraction.Length);
                    Assert.Equal(terms[1], fraction[1]);
                    denominator = amounts[fraction[1]];
                }
                else Assert.Single(fraction);
            }
            Assert.Equal(numerator, row.GetProperty("numerator").GetInt32());
            Assert.Equal(denominator, row.GetProperty("denominator").GetInt32());
            Assert.Equal((double)numerator / denominator, row.GetProperty("expected").GetDouble(), 12);
            if (!id.EndsWith('%')) amounts.Add(id, numerator);
        }
    }
}
