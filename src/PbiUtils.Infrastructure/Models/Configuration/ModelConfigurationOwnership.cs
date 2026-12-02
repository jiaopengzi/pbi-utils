// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\Configuration\ModelConfigurationOwnership.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 版本化生成归属和流式资产指纹, 模板显式覆盖使用独立的最小恢复入口.

using PbiUtils.Infrastructure.Storage;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Core;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.Udf;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.TemplateMeasures;

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Models.Configuration;

namespace PbiUtils.Infrastructure.Models.Configuration;

internal sealed record ConfigurationOwnership(int SchemaVersion, Dictionary<string, string> Roles, bool Retail, Dictionary<string, string> Assets);

internal static partial class ModelConfigurationOwnership
{
    internal const string Version = "PbiUtils.Version";
    private const string UdfSha256 = "PbiUtils.UDF.SHA-256";

    /// <summary>排除 SDK 明确标识的推导对象、属性和时间, 保留显式类型、推导策略、lineage 和业务注解.</summary>
    /// <param name="item">宿主持有的完整模型或归属核验对象, 本方法不修改其状态.</param>
    /// <returns>仅包含可写定义并固定键序与换行的 JSON, 供完整基线和生成归属共用.</returns>
    internal static JsonNode Definition(TOM.MetadataObject item)
    {
        var definition = JsonNode.Parse(TOM.JsonSerializer.SerializeObject(item,
            new TOM.SerializeOptions { IgnoreInferredProperties = true, IgnoreInferredObjects = true, IgnoreTimestamps = true }))!;
        NormalizeInferredColumnTypes(item, definition);
        return Canonical(definition)!;
    }

    /// <summary>按实际 TOM 列标志规范化推导类型, 不递归改写扩展属性等业务 JSON.</summary>
    /// <param name="item">与定义节点对应的实际 SDK 对象, 其推导策略是唯一判断来源.</param>
    /// <param name="definition">SDK 已排除推导对象后的定义, 不为 RowNumber 等对象补建节点.</param>
    private static void NormalizeInferredColumnTypes(TOM.MetadataObject item, JsonNode definition)
    {
        switch (item)
        {
            case TOM.Model model when definition["tables"] is JsonArray tables:
                foreach (var table in tables)
                    NormalizeInferredColumnTypes(model.Tables[table!["name"]!.GetValue<string>()], table);
                break;
            case TOM.Table table when definition["columns"] is JsonArray columns:
                foreach (var column in columns)
                    NormalizeInferredColumnTypes(table.Columns[column!["name"]!.GetValue<string>()], column);
                break;
            case TOM.Column { IsDataTypeInferred: true }:
                // SDK 排除推导属性的序列化仍可能保留列类型, 引擎运行时推导值不属于可写定义.
                // 保留 true 策略以区分显式类型; 类型尚未推导为 Unknown 时也不能省略其推导策略.
                definition.AsObject().Remove("dataType");
                definition["isDataTypeInferred"] = true;
                break;
        }
    }

    internal static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject([.. obj.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Canonical(pair.Value)))]),
        JsonArray array when array.All(item => item is JsonObject obj && obj["name"] is JsonValue value && value.TryGetValue<string>(out _))
            => new JsonArray([.. array.OrderBy(item => item!["name"]!.GetValue<string>(), StringComparer.Ordinal).Select(Canonical)]),
        JsonArray array => new JsonArray([.. array.Select(Canonical)]),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')),
        _ => node?.DeepClone()
    };

    /// <summary>以规范化 TOM 定义的 UTF-8 JSON 字节计算 SHA-256. 保留血缘、业务注解及版本记录中的业务字段.</summary>
    /// <param name="item">需要比较的完整可写对象.</param>
    /// <returns>64 个小写十六进制字符. UDF 继续使用原 v2: 前缀之后的摘要算法.</returns>
    internal static string Fingerprint(TOM.MetadataObject item)
    {
        var node = Definition(item);
        static void Strip(JsonNode? current, bool udf)
        {
            if (current is JsonObject obj)
            {
                if (obj["annotations"] is JsonArray annotations)
                {
                    var canonicalOrderChanged = false;
                    foreach (var annotation in annotations.OfType<JsonObject>().ToArray())
                    {
                        var name = annotation["name"]?.GetValue<string>();
                        if (udf ? IsUdfMetadata(name) : IsVersion(name) && RemoveProvenance(annotation))
                            annotations.Remove(annotation);
                        else if (name != annotation["name"]?.GetValue<string>())
                            canonicalOrderChanged = true;
                    }
                    if (annotations.Count == 0) obj.Remove("annotations");
                    else if (canonicalOrderChanged) obj["annotations"] = Canonical(annotations);
                }
                foreach (var child in obj.ToArray()) Strip(child.Value, udf);
            }
            else if (current is JsonArray array) foreach (var child in array) Strip(child, udf);
        }
        Strip(node, item is TOM.Function);
        return Hash(Encoding.UTF8.GetBytes(node.ToJsonString()));
    }

    /// <summary>识别函数生成元数据. 函数来源中的旧合并标记也排除, 保持同一定义的 UDF 指纹.</summary>
    /// <param name="name">TOM 注解名称.</param>
    /// <returns>应在计算定义摘要前移除时为 true.</returns>
    private static bool IsUdfMetadata(string? name) => IsVersion(name)
        || string.Equals(name, UdfSha256, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "PbiUtils.Configuration.v2", StringComparison.OrdinalIgnoreCase);

    /// <summary>检查当前对象类型的归属注解是否与完整可写定义一致.</summary>
    /// <param name="item">准备核验的完整 TOM 对象.</param>
    /// <param name="annotations">同一对象的注解集合.</param>
    /// <returns>当前注解中的摘要与定义匹配时为 true. 发布版本仅供追溯.</returns>
    internal static bool IsOwned(TOM.MetadataObject item, ICollection<TOM.Annotation> annotations)
    {
        if (item is TOM.Function)
        {
            var digest = annotations.SingleOrDefault(annotation => annotation.Name == UdfSha256)?.Value;
            return digest is not null && digest == Fingerprint(item);
        }
        try
        {
            return ReadSection(annotations, "SHA256") is JsonValue value && value.TryGetValue<string>(out var digest)
                && digest == Fingerprint(item);
        }
        catch (JsonException) { return false; }
    }

    internal static void Require(TOM.MetadataObject item, ICollection<TOM.Annotation> annotations)
    {
        if (!IsOwned(item, annotations))
            throw new AppException("CONFIGURATION_OBJECT_CONFLICT", "已有对象没有可验证的生成归属或已被人工修改, 未覆盖", 3);
    }

    /// <summary>在新建模板度量加入父表前分配稳定身份, 用户改名后仍占用旧身份时逐个尝试同模型可重现的候选.</summary>
    /// <param name="measure">本轮新建且尚未加入集合的度量, 已有身份原样保留.</param>
    /// <param name="table">用于核对同表度量值身份占用的目标父表.</param>
    internal static void AssignNewMeasureLineage(TOM.Measure measure, TOM.Table table)
    {
        if (table.Model?.Database is { CompatibilityLevel: < 1540 } || !string.IsNullOrEmpty(measure.LineageTag)) return;
        var original = Lineage(null, "measure", measure.Name, table.Name);
        var candidate = original;
        for (var suffix = 1; table.Measures.FindByLineageTag(candidate) is not null; suffix++)
            candidate = Lineage(null, "measure-collision", suffix.ToString(CultureInfo.InvariantCulture), original);
        measure.LineageTag = candidate;
    }

    /// <summary>保留实际身份或根据模型对象类型、父级与名称生成确定的身份, 供生成、预览和提交共用.</summary>
    /// <param name="value">已有身份, 空值表示须生成.</param>
    /// <param name="kind">工具定义的对象类型或碰撞候选类型.</param>
    /// <param name="name">对象名或碰撞候选的稳定序号.</param>
    /// <param name="parent">父级绑定, 独立对象可省略.</param>
    /// <returns>已有身份或确定性的 GUID 文本.</returns>
    private static string Lineage(string? value, string kind, string name, string? parent = null) => !string.IsNullOrEmpty(value) ? value
        : new Guid(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { "PbiUtils.Configuration.Lineage.v2", kind, parent, name })).AsSpan(0, 16)).ToString();

    /// <summary>记录当前完整定义; 模板父表仅更新自身身份, 不为无关用户子项补写 lineage.</summary>
    /// <param name="item">本轮明确生成或更新的对象.</param>
    /// <param name="annotations">该对象的注解集合.</param>
    /// <param name="includeChildren">是否为表的全部子项补齐确定性 lineage, 默认用于完整生成表.</param>
    internal static void Mark(TOM.MetadataObject item, ICollection<TOM.Annotation> annotations, bool includeChildren = true)
    {
        // 提前固定工具生成身份, 让Desktop无需在首次打开后补lineage而改变可写定义.
        switch (item.Model?.Database is { CompatibilityLevel: < 1540 } ? null : item)
        {
            case TOM.Table table:
                table.LineageTag = Lineage(table.LineageTag, "table", table.Name);
                if (includeChildren)
                {
                    foreach (var column in table.Columns.Where(column => column is not TOM.RowNumberColumn)) column.LineageTag = Lineage(column.LineageTag, "column", column.Name, table.Name);
                    foreach (var measure in table.Measures) measure.LineageTag = Lineage(measure.LineageTag, "measure", measure.Name, table.Name);
                }
                break;
            case TOM.Measure measure: measure.LineageTag = Lineage(measure.LineageTag, "measure", measure.Name, measure.Table?.Name); break;
            case TOM.Function function: function.LineageTag = Lineage(function.LineageTag, "function", function.Name); break;
            case TOM.NamedExpression expression: expression.LineageTag = Lineage(expression.LineageTag, "expression", expression.Name); break;
        }
        if (item is TOM.Function)
        {
            // 此处已取得生成权限, 按 TOM 名称比较规则清除旧标记和源定义中的同名元数据.
            foreach (var annotation in annotations.Where(value => IsUdfMetadata(value.Name)).ToArray())
                annotations.Remove(annotation);
            var fingerprint = Fingerprint(item);
            // 构建从仓库根 version 把完整发布标签注入程序集, 通过 Product.ReleaseTag 记录本次生成版本.
            annotations.Add(new TOM.Annotation { Name = Version, Value = Product.ReleaseTag });
            annotations.Add(new TOM.Annotation { Name = UdfSha256, Value = fingerprint });
            return;
        }
        SetSection(annotations, "SHA256", JsonValue.Create(Fingerprint(item)));
    }

    /// <summary>判断模型是否带角色状态; 损坏的共享注解保留待核验状态.</summary>
    /// <param name="model">宿主持有的模型, 仅读取其注解.</param>
    /// <returns>存在角色状态或无法核验注解形状时为 true.</returns>
    internal static bool HasRoles(TOM.Model model) => HasSection(model.Annotations, "Roles");

    /// <summary>从完整模型读取角色和资产归属; 损坏、重复键、未知字段或越界资产路径均拒绝使用.</summary>
    /// <param name="model">宿主持有的完整权威模型或私有候选.</param>
    /// <returns>当前角色、模板类型与受保护文件的精确内容摘要, 无注解时不认领任何资产.</returns>
    /// <exception cref="AppException">生成归属格式或内容无效.</exception>
    internal static ConfigurationOwnership ReadRoles(TOM.Model model)
    {
        try
        {
            var payload = ReadSection(model.Annotations, "Roles");
            if (payload is null) return new(1, new(StringComparer.Ordinal), false, new(StringComparer.Ordinal));
            if (payload is not JsonObject roles || roles.Count != 4
                || roles.Any(property => property.Key is not ("SchemaVersion" or "Roles" or "Retail" or "Assets"))
                || Encoding.UTF8.GetByteCount(roles.ToJsonString()) > 4 * 1024 * 1024) throw new JsonException();
            var value = roles.Deserialize<ConfigurationOwnership>();
            if (value is null || value.SchemaVersion != 1 || value.Roles is null || value.Assets is null || value.Assets.Count > 10000
                || value.Roles.Any(pair => string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value))
                || value.Assets.Any(pair => !IsAssetPath(pair.Key) || pair.Value is null || pair.Value.Length != 64
                    || pair.Value.Any(character => !char.IsAsciiHexDigitLower(character)))) throw new JsonException();
            return value;
        }
        catch (JsonException) { throw new AppException("CONFIGURATION_OWNERSHIP_INVALID", "生成归属版本或内容不受支持, 未修改模型", 3); }
    }

    /// <summary>纯模板显式覆盖不依赖旧角色清单; 损坏时不信任任何旧角色或资产, 仅重建本轮模板状态.</summary>
    /// <param name="model">已通过目标身份和完整基线核实的模型.</param>
    /// <returns>有效旧映射或空映射, 空映射不授予日期、样例、UDF 或文件覆盖权限.</returns>
    internal static ConfigurationOwnership ReadForTemplate(TOM.Model model)
    {
        try { return ReadRoles(model); }
        catch (AppException error) when (error.Code == "CONFIGURATION_OWNERSHIP_INVALID")
        { return new(1, new(StringComparer.Ordinal), false, new(StringComparer.Ordinal)); }
    }

    /// <summary>整表覆写成功后撤销失效的旧表角色. 结果仍为加载的标准辅助表时保留 sample-helper.</summary>
    /// <param name="model">已由模板写入器应用所选同名对象的本轮模型.</param>
    /// <param name="priorTables">写入前真实存在且本次已确认整表覆写的表名, 忽略大小写.</param>
    internal static void RemoveReplacedAuxiliaryRoles(TOM.Model model, IReadOnlySet<string> priorTables)
    {
        if (priorTables.Count == 0 || !HasRoles(model)) return;
        // 损坏的旧映射不授予权限, 也不阻止本次明确覆写; 空映射不触发重写, 未选中记录保持原样.
        var ownership = ReadForTemplate(model);
        var obsolete = ownership.Roles.Where(pair => priorTables.Contains(pair.Key)
            && !(pair.Value == "sample-helper" && model.Tables.Find(pair.Key) is { CalculationGroup: null }))
            .Select(pair => pair.Key).ToArray();
        if (obsolete.Length == 0) return;
        foreach (var name in obsolete) ownership.Roles.Remove(name);
        SetRoles(model, ownership);
    }

    /// <summary>模板恢复例外只用于明确单独提交该段的请求, 不减弱同批其他功能的归属核验.</summary>
    internal static bool IsTemplateOnly(ModelConfigurationRequest request) => request.Measures is not null && request.Sample is null
        && request.Calendar is null && request.Periods is null && request.Udfs is not { Length: > 0 };

    /// <summary>将角色和完整资产摘要写入同一模型候选, 不产生附加配置文件.</summary>
    /// <param name="model">调用方独占的模型候选.</param>
    /// <param name="ownership">已由受信生成流程核验的角色和资产摘要.</param>
    /// <exception cref="AppException">共享注解无法解析时保留其中可能存在的其他配置.</exception>
    internal static void SetRoles(TOM.Model model, ConfigurationOwnership ownership)
    {
        try { SetSection(model.Annotations, "Roles", JsonSerializer.SerializeToNode(ownership)); }
        catch (JsonException) { throw new AppException("CONFIGURATION_OWNERSHIP_INVALID", "模型版本注解损坏, 未覆盖其他业务字段", 3); }
    }

    /// <summary>只登记本轮明确生成的对象, 重用模板时未选表保留原归属而不追认人工变化.</summary>
    /// <param name="database">本轮自有 staging 模型.</param>
    /// <param name="roles">最终业务角色映射.</param>
    /// <param name="retail">是否使用零售业务映射.</param>
    /// <param name="builtin">受信内置模板是否由本轮完整生成.</param>
    /// <param name="request">本轮明确选择的配置.</param>
    /// <param name="resolution">已经冻结的 UDF 解析结果.</param>
    /// <param name="preservedTables">纯模板重用时保留原归属的未选父表, 不因同名选中度量追认失效父表.</param>
    internal static void StampCreated(TOM.Database database, Dictionary<string, string> roles, bool retail, bool builtin, ScaffoldRequest request, UdfResolution resolution,
        IReadOnlySet<string>? preservedTables = null)
    {
        var model = database.Model;
        foreach (var table in model.Tables)
        {
            foreach (var measure in table.Measures)
            {
                var requested = request.Measures?.Any(value => value.Enabled && value.Name.Equals(measure.Name, StringComparison.OrdinalIgnoreCase)) == true;
                var period = request.Periods is { } options && table.Name == options.MeasureTable
                    && options.BaseMeasures.SelectMany(name => ScaffoldTimeIntelligence.Generate(name, options)).Any(value => value.Name == measure.Name);
                if (builtin || requested || period) Mark(measure, measure.Annotations);
            }
            if ((builtin || roles.ContainsKey(table.Name)) && preservedTables?.Contains(table.Name) != true)
                Mark(table, table.Annotations, includeChildren: preservedTables is null);
        }
        foreach (var function in model.Functions)
            if (builtin || resolution.Functions.Any(value => value.Function.Name == function.Name)) Mark(function, function.Annotations);
        if (model.Expressions.Find("PbiUtilsProjectRoot") is { } parameter) Mark(parameter, parameter.Annotations);
        SetRoles(model, new(1, roles, retail, new(StringComparer.Ordinal)));
    }

    internal static string FileHash(string file, CancellationToken token = default)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int count;
        while ((count = stream.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer.AsSpan(0, count)); }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>仅认领本轮新建明确生成的文件, 将流式内容摘要留在待序列化模型中, 不写入旁文件.</summary>
    /// <param name="root">本轮拥有的完整项目 staging 根, 包含并列 data/config/pbip.</param>
    /// <param name="model">尚未序列化的私有模型, 已持有本轮对象角色.</param>
    /// <param name="originalFiles">仍属于原模板的路径, 不因复制或同名被自动认领.</param>
    /// <param name="token">枚举和逐块读取前生效的取消令牌.</param>
    /// <exception cref="AppException">文件路径不安全或模型归属无效.</exception>
    internal static void CaptureCreatedAssets(string root, TOM.Model model, IEnumerable<string> originalFiles, CancellationToken token)
    {
        var roles = ReadRoles(model);
        var assets = new Dictionary<string, string>(roles.Assets, StringComparer.Ordinal);
        var originals = originalFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { "data", "config" })
        {
            var path = Path.Combine(root, folder);
            UserDataStore.Check(path);
            if (!Directory.Exists(path)) continue;
            var pending = new Stack<string>(); pending.Push(path);
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested(); UserDataStore.Check(directory);
                foreach (var file in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested(); UserDataStore.Check(file);
                    if (Directory.Exists(file)) { pending.Push(file); continue; }
                    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (!originals.Contains(relative)) assets[relative] = FileHash(file, token);
                }
            }
        }
        var configuration = Path.Combine(root, TemplateMeasureConfigurationFile.RelativePath);
        UserDataStore.Check(configuration);
        if (File.Exists(configuration) && !originals.Contains(TemplateMeasureConfigurationFile.RelativePath))
            assets[TemplateMeasureConfigurationFile.RelativePath] = FileHash(configuration, token);
        SetRoles(model, roles with { Assets = assets });
    }

    /// <summary>资产仅允许工程根下规范的 data/config 相对路径, 不接受反斜线、父级片段或驱动器语法.</summary>
    /// <param name="relative">使用正斜线分隔的工程内资产路径.</param>
    /// <returns>路径可由宿主在真实链接检查后解析时返回 true.</returns>
    internal static bool IsAssetPath(string relative) => !string.IsNullOrWhiteSpace(relative) && relative.Length <= 2048
        && !Path.IsPathRooted(relative) && !relative.Contains(':') && !relative.Contains('\\') && !relative.Any(char.IsControl)
        && !relative.Split('/').Any(part => part is "" or "." or "..")
        && (relative.StartsWith("data/", StringComparison.Ordinal) || relative.StartsWith("config/", StringComparison.Ordinal)
            || relative == TemplateMeasureConfigurationFile.RelativePath);
}
