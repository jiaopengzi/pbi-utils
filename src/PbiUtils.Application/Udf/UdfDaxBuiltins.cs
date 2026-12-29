// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\UdfDaxBuiltins.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 供 UDF 依赖扫描复用的标准 DAX 内置名称, 按完整名称匹配并保持离线解析.

namespace PbiUtils.Application.Udf;

/// <summary>仅识别已核实的标准名称, 不证明目标引擎的版本支持或函数执行成功.</summary>
internal static class UdfDaxBuiltins
{
    // 微软的分类表和导航目录均会遗漏独立函数页. 按站点地图核对各页的调用语法, 不按 INFO 等命名空间前缀放行.
    // https://learn.microsoft.com/_sitemaps/dax_en-us_1.xml
    // https://learn.microsoft.com/en-us/dax/dax-function-reference
    // https://learn.microsoft.com/en-us/dax/info-functions-dax
    // https://learn.microsoft.com/en-us/dax/new-dax-functions
    // https://learn.microsoft.com/en-us/dax/bitand-function-dax
    // https://learn.microsoft.com/en-us/dax/t-inv-2t-function-dax
    // 视觉计算的层级函数同样是内置调用, 具体执行上下文由引擎核验.
    // https://learn.microsoft.com/en-us/power-bi/transform-model/desktop-visual-calculations-overview#dax-functions-available-in-visual-calculations
    private static readonly HashSet<string> Names = LoadNames();

    /// <summary>读取随程序嵌入的内置函数名单, 供依赖扫描与 TMDL 预览使用同一组名称.</summary>
    /// <returns>按完整名称忽略大小写匹配的集合.</returns>
    /// <exception cref="InvalidOperationException">程序缺少内置函数资源.</exception>
    private static HashSet<string> LoadNames()
    {
        using var resource = typeof(UdfDaxBuiltins).Assembly.GetManifestResourceStream("PbiUtils.Dax.Builtins")
            ?? throw new InvalidOperationException("DAX 内置函数资源缺失");
        using var reader = new StreamReader(resource);
        return new(reader.ReadToEnd().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>按大小写无关的完整名称判断标准内置, 未知名称返回 false 并继续走 UDF 依赖核验.</summary>
    /// <param name="name">已由词法扫描器读出的函数名称, 不接受命名空间通配.</param>
    internal static bool Contains(string name) => Names.Contains(name);
}
