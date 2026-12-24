// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\UdfContracts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 定义只读函数包、冻结依赖及本地函数存储契约.

namespace PbiUtils.Application.Udf;

/// <summary>官方目录中的包摘要, 缓存时间不能代表当前最新.</summary>
public sealed record UdfPackageSummary(string Id, string Version, string Description);
/// <summary>明确声明的精确包依赖.</summary>
public sealed record UdfPackageDependency(string Id, string Version);
/// <summary>保留完整限定名、表达式及原来源注解的函数.</summary>
public sealed record UdfFunction(string Name, string Expression, string Description, IReadOnlyDictionary<string, string> Annotations);
/// <summary>有界验证后的精确包, LicenseFiles 保留逐包许可原文; CommittedAt 为该版本目录最后修改提交的 UTC 提交者时间, 不可证明时为 null.</summary>
public sealed record UdfPackage(string Id, string Version, string Hash, string Description, string Readme,
    IReadOnlyDictionary<string, string> LicenseFiles, IReadOnlyList<UdfPackageDependency> Dependencies,
    IReadOnlyList<UdfFunction> Functions, DateTimeOffset RetrievedAt, bool FromCache = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] UdfPackageMetadata? Metadata = null,
    [property: System.Text.Json.Serialization.JsonRequired]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] DateTimeOffset? CommittedAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? InstallTmdl = null)
{
    /// <summary>仅在展示详情时由已核验的目录来源派生, 不信任包内链接或缓存中的同名字段.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OfficialDocumentationUrl { get; internal init; }

    /// <summary>README 原引用到已验证离线 PNG 的映射. 仅显式请求详情图片时传输.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? ReadmeImages { get; init; }
}
/// <summary>包内已验证的展示元数据; 图标仅为有界 PNG, 不接受远端资源.</summary>
public sealed record UdfPackageMetadata(string Authors, string[] Tags, string ReleaseNotes, string? ProjectUrl, string? RepositoryUrl, string? IconDataUrl = null);
/// <summary>包级模糊查询及逐包精确版本, Offset/Limit 按实际传输页计算.</summary>
public sealed record UdfPackageQuery(string Query, int Offset = 0, int Limit = 50, IReadOnlyDictionary<string, string>? PackageVersions = null);
/// <summary>包是浏览和搜索的最小单位; CommittedAt 仅来自对应版本目录的 Git 历史, 不代表正式发布日期, 未知保持 null.</summary>
public sealed record UdfCatalogPackage(string Id, string Version, string Hash, string Description, string Authors, string[] Tags,
    DateTimeOffset? CommittedAt, string? IconKey, int FunctionCount);
/// <summary>只含包摘要的一页; 字节预算可导致短页, 后续必须使用 NextOffset.</summary>
public sealed record UdfPackagePage(IReadOnlyList<UdfCatalogPackage> Items, int Total, int? NextOffset, UdfCatalogStatus Status);
/// <summary>本地依赖可绑定的函数和精确包身份, 不含表达式、文档或图标.</summary>
public sealed record UdfDependencyOption(string Function, string Version, string PackageId, string Baseline);
/// <summary>按函数版本计数的候选页, 后续页必须沿用同一目录基线.</summary>
public sealed record UdfDependencyPage(IReadOnlyList<UdfDependencyOption> Items, int Total, int? NextOffset, UdfCatalogStatus Status);
/// <summary>已经身份核验的包内图标, 缺失时 DataUrl 为 null.</summary>
public sealed record UdfCatalogIcon(string Key, string? DataUrl);
/// <summary>轻量包浏览与图标读取, 全部使用同一完整本地目录; 完整详情复用精确包读取.</summary>
public interface IUdfCatalogBrowser
{
    /// <summary>按函数名、说明、DAX 正文及包元数据的命中顺序分页; 基线过期、参数非法或单包超预算时失败.</summary>
    Task<UdfPackagePage> QueryPackagesAsync(UdfPackageQuery query, string? expectedBaseline, CancellationToken cancellationToken);
    /// <summary>图标身份必须匹配当前精确包, 不接受网页路径或 URL.</summary>
    Task<UdfCatalogIcon> GetIconAsync(string packageId, string version, string iconKey, string? expectedBaseline, CancellationToken cancellationToken);
}
/// <summary>冻结后的函数及其明确选择或自动补入来源.</summary>
public sealed record ResolvedUdfFunction(UdfFunction Function, string Source, string PackageId, string Version, string Baseline, bool IsDependency, string? SourceBaseline = null);
/// <summary>部分安装锁清单, 不声称整包安装.</summary>
public sealed record UdfPackageLock(string Id, string Version, string Hash, bool Partial, string[] SelectedFunctions,
    string[] DependencyFunctions, IReadOnlyDictionary<string, string> LicenseFiles, UdfPackageDependency[] Dependencies,
    string Source = "daxlib", string? SourceBaseline = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CatalogBaseline = null);
/// <summary>准备阶段冻结结果, 创建阶段不重新解析最新版本.</summary>
public sealed record UdfResolution(IReadOnlyList<ResolvedUdfFunction> Functions, IReadOnlyList<UdfPackageLock> Packages);
/// <summary>本地函数声明依赖, Source 为 local、daxlib 或宿主登记的自定义来源 ID.</summary>
public sealed record LocalUdfDependency(string Source, string PackageId, string Version, string Function, string? Baseline = null, string? SourceBaseline = null);
/// <summary>单函数 TMDL 最多 32 KiB UTF-8; Description 保存独立 Markdown 文档.</summary>
public sealed record LocalUdfDefinition(int SchemaVersion, string Name, string Version, string Tmdl, string Description, LocalUdfDependency[] Dependencies,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] LocalUdfMetadata? Metadata = null)
{
    /// <summary>保存请求携带的图片草稿身份, 仅供提交校验和定位暂存图片.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageDraftId { get; init; }
}
/// <summary>对齐 DAXLib manifest 的展示字段. 本地图标保存为 /icon.png, PNG 数据地址用于本地读写和显示.</summary>
public sealed record LocalUdfMetadata(string Authors, string Description, string Tags, string? ReleaseNotes = null, string? ProjectUrl = null,
    string? RepositoryUrl = null, string? IconDataUrl = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Icon = null)
{
    /// <summary>本地清单固定使用包内图标路径, 不采纳本机文件的源名称.</summary>
    public const string DefaultIcon = "/icon.png";
}
/// <summary>宿主分配稳定 ID, 基线绑定实际存储内容, 展示时间无权改变基线.</summary>
public sealed record LocalUdfEntry(string Id, string Baseline, LocalUdfDefinition Definition)
{
    /// <summary>本地库证明与当前实现相同且仍被调用方持有的指纹. 仅供依赖声明, 不授予编辑或提交权限.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] EquivalentDependencyBaselines { get; init; } = [];

    /// <summary>同一条目和版本下的依赖可接受已证明的元数据编辑, 直接选择和冻结复核仍只用 Baseline.</summary>
    public bool MatchesDependency(string? baseline) =>
        baseline == Baseline || baseline is not null && EquivalentDependencyBaselines.Contains(baseline, StringComparer.Ordinal);

    /// <summary>从原始 TMDL 解析得到的可执行函数, 仅供内部解析依赖、导入和写回.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public UdfFunction? Function { get; init; }

    /// <summary>读取时观察到的定义文件更新时间.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>只在显式读取详情时提供的单函数安装脚本.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? InstallTmdl { get; init; }

    /// <summary>按需读取的 Markdown 相对路径及经核验的 PNG 数据地址.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? ReadmeImages { get; init; }

    /// <summary>当前基线的下一批有效图片偏移量; 省略表示没有其余可读图片.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ReadmeImageNextOffset { get; init; }

    /// <summary>显式编辑读取时, 将已核验图片的相对地址映射到保存使用的规范编号文件名.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? ReadmeImagePaths { get; init; }
}
/// <summary>已暂存的本地说明图片, Path 可直接用于 Markdown 相对链接.</summary>
public sealed record LocalUdfImage(string Path);
/// <summary>图片只能上传到对应新建草稿, 或已声明精确 ID 与基线的编辑草稿.</summary>
public sealed record LocalUdfImageUpload(string DataUrl, string DraftId, string Name, string Version, string? Id = null,
    string? Baseline = null, bool RequireExistingDraft = false);

/// <summary>待丢弃的说明图片草稿及其原始来源身份; 新建草稿没有来源.</summary>
public sealed record LocalUdfImageDraftDiscard(string DraftId, string? Id = null, string? Baseline = null);
/// <summary>已由宿主绑定的单一只读来源, 查询方法不接受外部 URL.</summary>
public interface IUdfPackageProvider
{
    /// <summary>按查询文本搜索全部包, 有稳定版时默认搜索最新稳定版, 否则搜索最新可用版本.</summary>
    /// <param name="query">查询文本, 空串列出全部包.</param>
    /// <param name="cancellationToken">取消本次读取.</param>
    /// <returns>按命中优先级排列的包摘要. 无有效快照或查询无效时返回业务错误.</returns>
    Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken);
    /// <summary>读取可用精确版本.</summary>
    Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken);
    /// <summary>读取并验证本地完整快照中的精确包, 不隐式联网.</summary>
    Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken);
}
/// <summary>仅显式读取详情图片时使用, 不改变目录或安装选择.</summary>
public interface IUdfReadmeImageProvider
{
    /// <summary>按已读取的精确包补齐图片, 不可用图片保留文字, 调用方取消向上传播.</summary>
    Task<IReadOnlyDictionary<string, string>?> ReadImagesAsync(UdfPackage package, CancellationToken token);
}

/// <summary>桌面、CLI 与 MCP 统一生成包详情, 普通目录请求不下载也不传输图片.</summary>
public static class UdfPackageDocumentation
{
    /// <summary>由已核验来源生成官网链接, 仅显式请求时读取包图片. 预留协议和 MCP 双份返回的空间.</summary>
    public static async Task<UdfPackage> WithDocumentationAsync(this IUdfPackageProvider provider, UdfPackage package, string source,
        bool includeReadmeImages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var detail = package with { OfficialDocumentationUrl = UdfValidation.DocumentationUrl(source, package.Id), ReadmeImages = null };
        if (!includeReadmeImages) return detail;
        var images = provider is IUdfReadmeImageProvider reader
            ? await reader.ReadImagesAsync(package, token).ConfigureAwait(false) : package.ReadmeImages;
        token.ThrowIfCancellationRequested();
        if (images is null) return detail;
        var illustrated = detail with { ReadmeImages = images };
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(illustrated, System.Text.Json.JsonSerializerOptions.Web).Length <= 6 * 1024 * 1024
            ? illustrated : detail;
    }
}

/// <summary>已完整发布的目录状态; UsedMirror 记录实际仓库, FellBackToMirror 仅记录本次刷新是否切换了仓库.</summary>
public sealed record UdfCatalogStatus(bool Initialized, string? Baseline, DateTimeOffset? RetrievedAt, int PackageCount, int VersionCount, int FunctionCount,
    bool UsedMirror = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool FellBackToMirror = false);
/// <summary>有界目录更新阶段及已完成数量.</summary>
public sealed record UdfCatalogProgress(string Stage, int Completed, int Total);
/// <summary>目录浏览只读取本地完整快照, 仅显式更新下载仓库. 详情图片由独立能力按需获取.</summary>
public interface IUdfCatalogProvider : IUdfPackageProvider, IUdfCatalogBrowser
{
    /// <summary>读取并验证当前完整快照状态, 缺快照返回未初始化状态.</summary>
    Task<UdfCatalogStatus> GetStatusAsync(CancellationToken cancellationToken);
    /// <summary>完整获取并原子发布; committing 之前可取消, 之后排空并返回实际结果.</summary>
    Task<UdfCatalogStatus> RefreshAsync(IProgress<UdfCatalogProgress>? progress, CancellationToken cancellationToken, Action? committing = null);

}
/// <summary>一次解析固定的完整不可变目录, 调用者必须释放读者以允许旧缓存回收.</summary>
public interface IUdfCatalogSnapshotProvider : IUdfPackageProvider, IUdfCatalogBrowser, IDisposable
{
    /// <summary>与所有读取内容同代的目录状态.</summary>
    UdfCatalogStatus Status { get; }
    /// <summary>按完整函数名的子串分页列出所有可声明的精确版本, 非法分页、取消或已释放时拒绝返回部分结果.</summary>
    UdfDependencyPage QueryDependencies(string query, int offset, int limit, CancellationToken cancellationToken);
}
/// <summary>生产目录支持绑定单代读取, 避免解析期间混合两次刷新结果.</summary>
public interface IUdfCatalogSnapshotSource
{
    /// <summary>完整验证并固定当前目录; 未初始化、损坏或配置漂移时明确失败.</summary>
    Task<IUdfCatalogSnapshotProvider> OpenSnapshotAsync(CancellationToken cancellationToken);
}
/// <summary>来源身份由宿主分配, 基线绑定名称和规范端点; 内置来源不可改写.</summary>
public sealed record UdfSourceEntry(string Id, string Name, string? BaseUrl, string? Baseline, string Kind, string Protocol = "git", string? GitRef = null);
/// <summary>持久来源配置不联网, 所有变更均绑定稳定身份和当前基线.</summary>
public interface IUdfSourceRegistry
{
    /// <summary>读取内置 DAXLib 的下载偏好, 默认只使用 Gitee.</summary>
    Task<bool> GetDaxLibPreferGitHubAsync(CancellationToken cancellationToken);
    /// <summary>保存并返回实际偏好; true 优先 GitHub 并允许镜像回退, false 只使用 Gitee.</summary>
    Task<bool> SaveDaxLibPreferGitHubAsync(bool preferGitHub, CancellationToken cancellationToken, Action? committing = null);

    /// <summary>列出固定来源和用户来源, 损坏或未知版本明确失败.</summary>
    Task<IReadOnlyList<UdfSourceEntry>> ListAsync(CancellationToken cancellationToken);
    /// <summary>按稳定身份获取来源.</summary>
    Task<UdfSourceEntry> GetAsync(string id, CancellationToken cancellationToken);
    /// <summary>原子新增或基线更新; committing 后排空并返回真实提交结果.</summary>
    Task<UdfSourceEntry> SaveAsync(string name, string baseUrl, string? id, string? baseline, CancellationToken cancellationToken, Action? committing = null, string protocol = "git", string? gitRef = null);
    /// <summary>基线删除用户来源, 调用者负责明确确认.</summary>
    Task DeleteAsync(string id, string baseline, CancellationToken cancellationToken, Action? committing = null);
}
/// <summary>只按宿主持久来源身份路由, 自定义来源要求选择时的配置基线.</summary>
public interface IUdfSourceProvider
{
    /// <summary>用于宿主来源管理的共享存储.</summary>
    IUdfSourceRegistry Sources { get; }
    /// <summary>返回精确来源提供者, 不跨源回退.</summary>
    Task<IUdfPackageProvider> GetProviderAsync(string source, string? baseline, CancellationToken cancellationToken);
}
/// <summary>受限本地函数 CRUD, 所有更新与删除均须当前基线.</summary>
public interface ILocalUdfStore
{
    /// <summary>读取本地清单, 损坏文件明确失败.</summary>
    Task<IReadOnlyList<LocalUdfEntry>> ListAsync(CancellationToken cancellationToken);
    /// <summary>按稳定 ID 读取.</summary>
    Task<LocalUdfEntry> GetAsync(string id, CancellationToken cancellationToken);
    /// <summary>按稳定 ID 读取函数和其 Markdown 引用的本地图片.</summary>
    Task<LocalUdfEntry> GetWithReadmeImagesAsync(string id, CancellationToken cancellationToken, int? imageOffset = 0,
        bool includeImagePaths = false) => GetAsync(id, cancellationToken);
    /// <summary>核验 PNG 数据地址, 在提交回调后原子保存, 返回内容寻址的相对路径.</summary>
    Task<LocalUdfImage> SaveImageAsync(LocalUdfImageUpload upload, CancellationToken cancellationToken, Action? committing = null);

    /// <summary>核验并回收指定草稿的暂存 PNG; 草稿已不存在时返回 false.</summary>
    Task<bool> DiscardImageDraftAsync(LocalUdfImageDraftDiscard draft, CancellationToken cancellationToken,
        Action? committing = null) => throw new NotSupportedException();
    /// <summary>分配新 ID 并原子创建; 名称不区分大小写, 同一精确 tag 已存在或无法完整核验本地库时拒绝写入.</summary>
    /// <param name="committing">完整校验后、原子写入前的可靠回执边界, 失败不发布定义.</param>
    Task<LocalUdfEntry> CreateAsync(LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null);
    /// <summary>复核来源基线后原子保存. 普通编辑或改名必须保持精确版本及原 ID, 显式派生保留原记录并创建独立版本. 目标冲突时拒绝写入.</summary>
    /// <param name="id">来源版本的稳定 ID.</param>
    /// <param name="baseline">读取来源版本时取得的内容基线.</param>
    /// <param name="definition">本次要保存的完整定义.</param>
    /// <param name="cancellationToken">提交前取消令牌.</param>
    /// <param name="committing">精确基线复核后、原子写入前的可靠回执边界.</param>
    /// <param name="fork">仅显式指定时派生新版本, 必须提供不同的精确版本号.</param>
    /// <returns>实际保存的版本, 后续操作使用返回的 ID 和基线.</returns>
    Task<LocalUdfEntry> UpdateAsync(string id, string baseline, LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null, bool fork = false);
    /// <summary>复核基线后删除, 调用者负责明确确认.</summary>
    /// <param name="committing">精确基线复核后、真实删除前的可靠回执边界.</param>
    Task DeleteAsync(string id, string baseline, CancellationToken cancellationToken, Action? committing = null);
}
