// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PeriodVerificationReportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对时间智能验证工程的完整发布与 PBIP 报表和模型绑定.

using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>验证示例生成入口, 期间生成规则和独立预设值由各自的业务测试覆盖.</summary>
public sealed class PeriodVerificationReportTests
{
    /// <summary>按当前内嵌模板逐文件逐字节核对, 从生成入口读取报表视觉对象与绑定模型.</summary>
    [Fact]
    public async Task GeneratedProjectMatchesMaintainedTemplate()
    {
        var directory = Directory.CreateTempSubdirectory("pbi-utils-period-report-");
        try
        {
            var result = await new SampleDataAdapter().VerifyTimeIntelligenceAsync(directory.FullName, null, CancellationToken.None);
            var output = Path.Combine(directory.FullName, "TimeIntelligence");
            Assert.Equal(Path.Combine(output, "TimeIntelligence.pbip"), result.ProjectPath);
            PbipTemplateFiles.AssertMatches("PbiUtils.Sample/pbip/TimeIntelligence/", output);

            var snapshot = await new ProjectReader().ReadAsync(result.ProjectPath, default);
            Assert.Equal("PBIR", snapshot.ReportFormat);
            Assert.Equal("TMDL", snapshot.ModelFormat);
            Assert.NotEmpty(snapshot.Pages.SelectMany(page => page.Visuals));
            Assert.NotEmpty(snapshot.Model.Measures);
        }
        finally { directory.Delete(true); }
    }
}
