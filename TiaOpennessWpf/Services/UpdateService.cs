using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 在线更新检查：调用 Gitee API 查询最新 Release，与当前版本比对。
/// Gitee API: GET https://gitee.com/api/v5/repos/{owner}/{repo}/releases/latest
/// 半自动模式：只提示有新版本，用户点"去下载"跳转 Gitee Release 页（不自动下载安装）。
/// </summary>
public sealed class UpdateService
{
    // Gitee 仓库标识（从 README/关于页主页 URL 提取）
    private const string Owner = "zmx371525";
    private const string Repo = "shutu";
    private const string LatestReleaseApi =
        $"https://gitee.com/api/v5/repos/{Owner}/{Repo}/releases/latest";
    // 浏览器打开的 Release 页（用户在这里下载 setup.exe）
    public const string ReleasesPageUrl =
        $"https://gitee.com/{Owner}/{Repo}/releases";

    private static readonly HttpClient _http = new(new HttpClientHandler
    {
        // 禁用系统代理，避免本机代理劫持导致检查失败卡顿。
        UseProxy = false
    })
    {
        // 检查更新不应卡住启动/操作，5 秒超时足够（Gitee API 正常 < 1 秒）。
        Timeout = System.TimeSpan.FromSeconds(5)
    };

    /// <summary>查询最新发布信息。返回 null 表示查询失败（网络/解析/无 Release）。</summary>
    public static async Task<UpdateInfo?> CheckLatestAsync()
    {
        try
        {
            using var resp = await _http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync();
            var release = JsonSerializer.Deserialize<GiteeRelease>(json);
            if (release == null) return null;

            // 解析 tag_name（如 "v1.0.1" 或 "1.0.1" 或 "v1.0.0-rc"）成可比较的 Version
            // 预发布后缀（-rc/-beta/-alpha）会被剥掉参与 Version 比较，并在 IsPreRelease 标记
            var tag = (release.TagName ?? "").TrimStart('v', 'V');
            if (!TryParseVersion(tag, out var latestVersion, out var isPreRelease))
                return null;

            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version;
            return new UpdateInfo
            {
                LatestVersion = latestVersion,
                CurrentVersion = currentVersion,
                // 同号版本 + 远端是预发布 → 不报"有新版本"（rc 用户不被提醒升级到同号 rc）
                HasUpdate = latestVersion > currentVersion,
                IsPreRelease = isPreRelease,
                ReleaseNotes = release.Body ?? "",
                TagName = release.TagName ?? tag,
                ReleaseUrl = $"{ReleasesPageUrl}/tag/{release.TagName}",
                // 第一个 asset（setup.exe）的浏览器下载 URL；为空则用 Releases 页
                DownloadUrl = release.Assets != null && release.Assets.Length > 0
                    ? (release.Assets[0].BrowserDownloadUrl ?? ReleasesPageUrl)
                    : ReleasesPageUrl,
            };
        }
        catch
        {
            // 网络/超时/解析任何异常都视为"查询失败"，调用方按 null 处理。
            return null;
        }
    }

    /// <summary>
    /// 宽松解析版本号：支持 "1.0.1" / "1.0.1.0" / "1.0" / "1.0.0-rc" / "1.0.0-beta.1"。
    /// 预发布后缀（-rc/-beta/-alpha/-pre）会被剥掉参与 Version 比较，<paramref name="isPreRelease"/>
    /// 标记是否含后缀（调用方可在 UI 显示"预发布"徽章）。
    /// </summary>
    private static bool TryParseVersion(string s, out Version v, out bool isPreRelease)
    {
        isPreRelease = false;
        v = new Version(0, 0);
        if (string.IsNullOrEmpty(s)) return false;

        // 剥预发布后缀：取 '-' 前的主版本部分
        var mainPart = s;
        var dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            mainPart = s.Substring(0, dashIdx);
            isPreRelease = true;
        }

        // Version.Parse 要求至少 2 段，且每段是整数。这里先尝试直接解析，失败补 .0。
        if (Version.TryParse(mainPart, out v)) return true;
        // 单段或格式不规范时，补到至少 major.minor
        if (mainPart.Contains('.'))
        {
            var parts = mainPart.Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[0], out _) && int.TryParse(parts[1], out _))
                return Version.TryParse(parts[0] + "." + parts[1], out v);
        }
        return false;
    }

    /// <summary>
    /// 把 Release body 的 Markdown 粗转为纯文本供弹窗展示：
    /// 去掉标题 #、加粗 **、行内代码反引号，列表符号换成实心圆点。
    /// 只做轻量清洗，不追求完整 Markdown 解析。
    /// </summary>
    public static string MarkdownToPlainText(string md)
    {
        if (string.IsNullOrWhiteSpace(md)) return "";
        var text = md.Replace("\r\n", "\n");
        // 标题：行首 1~6 个 # 去掉，标题文字保留
        text = System.Text.RegularExpressions.Regex.Replace(text, @"^\s{0,3}#{1,6}\s*", "", System.Text.RegularExpressions.RegexOptions.Multiline);
        // 无序列表：- / * / + 换成圆点
        text = System.Text.RegularExpressions.Regex.Replace(text, @"^\s*[-*+]\s+", "• ", System.Text.RegularExpressions.RegexOptions.Multiline);
        // 加粗与行内代码标记
        text = text.Replace("**", "").Replace("`", "");
        // 链接 [文字](url) → 文字
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");
        // 压缩 3 个以上连续换行
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }
}

/// <summary>更新检查结果。</summary>
public sealed class UpdateInfo
{
    /// <summary>最新版本（来自 Gitee Release tag）。</summary>
    public Version LatestVersion { get; set; } = new(0, 0);
    /// <summary>当前程序集版本。</summary>
    public Version CurrentVersion { get; set; } = new(0, 0);
    /// <summary>是否有新版本（最新 > 当前）。</summary>
    public bool HasUpdate { get; set; }
    /// <summary>远端 Release 是否是预发布版本（-rc/-beta/-alpha 等）。</summary>
    public bool IsPreRelease { get; set; }
    /// <summary>更新日志（Release body，Markdown）。</summary>
    public string ReleaseNotes { get; set; } = "";
    /// <summary>Gitee Release 的 tag（如 "v1.0.1"）。</summary>
    public string TagName { get; set; } = "";
    /// <summary>该 Release 的页面 URL。</summary>
    public string ReleaseUrl { get; set; } = "";
    /// <summary>安装包下载 URL（首个 asset；无则 Release 页）。</summary>
    public string DownloadUrl { get; set; } = "";
}

// ── Gitee API 响应模型（只取关心的字段）──
internal sealed class GiteeRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    [JsonPropertyName("body")] public string? Body { get; set; }
    [JsonPropertyName("assets")] public GiteeAsset[]? Assets { get; set; }
}

internal sealed class GiteeAsset
{
    [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
}
