// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ReportThemeFixture.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 构造临时 PBIR 清单, 独立覆盖随报表保存与仅引用安装资源的主题.

namespace PbiUtils.UnitTests;

/// <summary>只构造读取主题所需的绑定和资源, 不依赖用户工程或随包示例.</summary>
internal static class ReportThemeFixture
{
    /// <summary>在临时报表中写入活动清单. basis 为空时只引用共享主题, overlay 为空时不声明自定义主题.
    /// 返回用于异常绑定测试的清单路径, 写入失败直接传播.</summary>
    internal static string Write(DirectoryInfo report, string baseName, string? basis, string? overlay)
    {
        File.WriteAllText(Path.Combine(report.FullName, "definition.pbir"), "{}");
        var definition = Path.Combine(report.CreateSubdirectory("definition").FullName, "report.json");
        if (basis is not null)
            File.WriteAllText(Path.Combine(report.CreateSubdirectory("StaticResources/SharedResources/BaseThemes").FullName, baseName + ".json"), basis);
        var custom = "";
        if (overlay is not null)
        {
            custom = ""","customTheme":{"type":"RegisteredResources","name":"chosen"}""";
            File.WriteAllText(Path.Combine(report.CreateSubdirectory("StaticResources/RegisteredResources").FullName, "chosen.json"), overlay);
        }
        File.WriteAllText(definition, $$"""
            {
              "themeCollection":{
                "baseTheme":{"type":"SharedResources","name":"{{baseName}}"}{{custom}}
              },
              "resourcePackages":[
                {"name":"SharedResources","type":"SharedResources","items":[
                  {"type":"BaseTheme","name":"unused","path":"BaseThemes/unused.json"},
                  {"type":"BaseTheme","name":"{{baseName}}","path":"BaseThemes/{{baseName}}.json"}
                ]},
                {"name":"RegisteredResources","type":"RegisteredResources","items":[
                  {"type":"CustomTheme","name":"unused","path":"other.json"},
                  {"type":"CustomTheme","name":"chosen","path":"chosen.json"}
                ]}
              ]
            }
            """);
        return definition;
    }
}
