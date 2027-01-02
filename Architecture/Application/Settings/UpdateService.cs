using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Settings;

/// <summary>
/// Release metadata shared by the update service, the update window and the settings page.
/// </summary>
public sealed class ReleaseInfo
{
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTimeOffset? PublishedAt { get; set; }
    public string HtmlUrl { get; set; } = "";
    public bool IsPrerelease { get; set; }
    /// <summary>Lower-case hex SHA-256 reported by the release asset digest, empty when absent.</summary>
    public string Sha256 { get; set; } = "";
    /// <summary>Channel tag ("stable" / "preview") this release was offered through.</summary>
    public string Channel { get; set; } = UpdateChannelOptions.StableTag;

    public bool HasDownload => !string.IsNullOrWhiteSpace(DownloadUrl);
}

/// <summary>
/// Result of one check. <see cref="ReleaseInfo"/> carries the newest release of the requested
/// channel even when it is not newer than the running build; it is null when the channel has no
/// release at all (preview track without a pre-release) or when the lookup failed, which
/// <see cref="ErrorMessage"/> distinguishes.
/// </summary>
public sealed record UpdateCheckResult(
    bool IsNewer,
    string CurrentVersion,
    ReleaseInfo? ReleaseInfo,
    string ErrorMessage)
{
    public bool HasCandidate => ReleaseInfo != null;
}

public interface IUpdateService
{
    /// <summary>
    /// Looks for the newest release on <paramref name="channel"/>: Stable checks official releases only,
    /// Preview checks pre-releases only. <paramref name="useMirrors"/> is a test seam; production callers
    /// keep the default so the CDN quick lanes configured in network settings are used as fallback.
    /// </summary>
    Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, bool useMirrors = true, CancellationToken cancellationToken = default);
    string GetCurrentVersion();
}

public class GithubUpdateService : IUpdateService
{
    /// <summary>Official release endpoint (stable track).</summary>
    internal const string LatestReleaseApiUrl = "https://api.github.com/repos/CGG888/SrcBox/releases/latest";

    /// <summary>Release list endpoint (preview track: pre-releases are not part of "latest").</summary>
    internal const string ReleasesListApiUrl = "https://api.github.com/repos/CGG888/SrcBox/releases?per_page=20";

    private readonly HttpClient _httpClient;
    private readonly Func<HttpClient> _directClientFactory;

    public GithubUpdateService(HttpClient httpClient) : this(httpClient, CreateDirectClient)
    {
    }

    /// <summary>Test seam: the client used for the proxy-less retry pass.</summary>
    internal GithubUpdateService(HttpClient httpClient, Func<HttpClient> directClientFactory)
    {
        _httpClient = httpClient;
        _directClientFactory = directClientFactory;
    }

    /// <summary>Plain client without the system proxy, for the retry after every source failed.</summary>
    internal static HttpClient CreateDirectClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SrcBox/UpdateCheck");
        return client;
    }

    public string GetCurrentVersion()
    {
        try
        {
            var v = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;
            if (string.IsNullOrEmpty(v))
                v = Assembly.GetExecutingAssembly().GetName().Version?.ToString();
            if (v != null && v.Contains("+")) v = v.Substring(0, v.IndexOf("+"));
            return v ?? "0.0.0";
        }
        catch
        {
            Logger.Debug("[Update] 读取当前程序版本失败，使用回退版本: version=0.0.0 outcome=fallback");
            return "0.0.0";
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, bool useMirrors = true, CancellationToken cancellationToken = default)
    {
        try
        {
            var currentVersion = GetCurrentVersion();
            var attempts = new List<string>();
            var apiUrl = channel == UpdateChannel.Preview ? ReleasesListApiUrl : LatestReleaseApiUrl;
            var channelName = channel == UpdateChannel.Preview ? "preview" : "stable";
            Logger.Info($"[Update] 开始检查更新: channel={channelName} current={currentVersion} api_url={apiUrl} use_mirrors={useMirrors} outcome=start");

            var outcome = await FetchReleaseAsync(_httpClient, apiUrl, channel, useMirrors, cancellationToken, attempts);

            // The shared client routes through the system (WinINET) proxy, and a local proxy that is down
            // or half configured breaks every source while a plain connection still works. A total failure
            // is therefore retried once without a proxy before the check is called failed.
            if (!outcome.Answered)
            {
                Logger.Debug($"[Update] 代理请求全部失败，改用直连重试: channel={channelName} api_url={apiUrl}");
                using var direct = _directClientFactory();
                outcome = await FetchReleaseAsync(direct, apiUrl, channel, useMirrors, cancellationToken, attempts);
            }

            if (!outcome.Answered)
            {
                Logger.Warn($"[Update] 检查更新失败: channel={channelName} current={currentVersion} attempts={string.Join("; ", attempts)} outcome=failed");
                return new UpdateCheckResult(false, currentVersion, null, "Failed to fetch release info");
            }

            if (attempts.Count > 0)
                Logger.Debug($"[Update] 更新接口已回退到可用线路: channel={channelName} attempts={string.Join("; ", attempts)} outcome=fallback");

            var latest = outcome.Release;
            if (latest == null)
            {
                Logger.Info($"[Update] {channelName} 通道暂无可用的{(channel == UpdateChannel.Preview ? "预览" : "正式")}版本: channel={channelName} current={currentVersion} outcome=no_release");
                return new UpdateCheckResult(false, currentVersion, null, string.Empty);
            }

            latest.Channel = UpdateChannelOptions.ToTag(channel);
            var isNewer = IsNewerVersion(latest.Version, currentVersion);
            Logger.Info(isNewer
                ? $"[Update] 发现新版本: version={latest.Version} current={currentVersion} channel={channelName} download_url={latest.DownloadUrl} html_url={latest.HtmlUrl} is_prerelease={latest.IsPrerelease} sha256={latest.Sha256} outcome=new_version"
                : $"[Update] 已是最新版本: current={currentVersion} latest={latest.Version} channel={channelName} outcome=up_to_date");
            return new UpdateCheckResult(isNewer, currentVersion, latest, string.Empty);
        }
        catch (Exception ex)
        {
            Logger.Error($"[Update] 检查更新异常: channel={UpdateChannelOptions.ToTag(channel)} current={GetCurrentVersion()} reason={ex.Message} outcome=failed");
            return new UpdateCheckResult(false, GetCurrentVersion(), null, ex.Message);
        }
    }

    /// <summary>
    /// True when <paramref name="remote"/> is a strictly newer semantic version than
    /// <paramref name="local"/>. Unparsable values are treated as "not newer".
    /// </summary>
    public static bool IsNewerVersion(string? remote, string? local) => SemanticVersion.IsNewer(remote, local);

    private readonly record struct FetchOutcome(bool Answered, ReleaseInfo? Release);

    private async Task<FetchOutcome> FetchReleaseAsync(HttpClient client, string apiUrl, UpdateChannel channel, bool useMirrors,
        CancellationToken cancellationToken, List<string> attempts)
    {
        var mirrors = useMirrors ? ResolveMirrors() : null;
        var urls = BuildCandidateUrls(apiUrl, mirrors);

        foreach (var url in urls)
        {
            var host = HostOf(url);
            Logger.Debug($"[Update] 请求更新接口: url={url} host={host} channel={UpdateChannelOptions.ToTag(channel)}");
            try
            {
                // Create a separate CTS for each request so a slow mirror cannot hold the whole check.
                using var requestCts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestCts.Token);

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", "SrcBox/UpdateCheck");
                request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                using var resp = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    // A blocked or rate limited source is worth reporting when the whole check fails.
                    attempts.Add($"{host}={(int)resp.StatusCode}");
                    Logger.Debug($"[Update] 更新接口返回异常状态: url={url} host={host} status={(int)resp.StatusCode} outcome=failed");
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(linkedCts.Token);
                using var doc = JsonDocument.Parse(json);
                var release = ParseRelease(doc.RootElement, channel);
                if (release == null)
                {
                    // A preview track answer with an empty list is authoritative: there is simply no
                    // pre-release to offer. A stable answer without a parsable release is a broken source.
                    if (channel == UpdateChannel.Preview && doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        Logger.Debug($"[Update] 更新接口返回空发布列表: url={url} host={host} channel=preview outcome=no_release");
                        return new FetchOutcome(true, null);
                    }
                    attempts.Add($"{host}=no-release");
                    Logger.Debug($"[Update] 更新接口响应无法解析发布信息: url={url} host={host} channel={UpdateChannelOptions.ToTag(channel)} outcome=failed");
                    continue;
                }

                Logger.Debug($"[Update] 更新接口请求成功: url={url} host={host} channel={UpdateChannelOptions.ToTag(channel)} version={release.Version}");
                return new FetchOutcome(true, release);
            }
            catch (Exception ex)
            {
                attempts.Add($"{host}={Shorten(ex)}");
                Logger.Debug($"[Update] 更新接口请求异常: url={url} host={host} reason={Shorten(ex)} outcome=failed");
            }
        }
        return new FetchOutcome(false, null);
    }

    private static List<string> ResolveMirrors()
    {
        try
        {
            var mirrors = AppSettings.Current.UpdateCdnMirrors;
            if (mirrors == null || mirrors.Count == 0)
            {
                mirrors = new List<string>(CdnMirrorList.Load());
                if (mirrors.Count > 0)
                {
                    AppSettings.Current.UpdateCdnMirrors = mirrors;
                    AppSettings.Current.Save();
                }
                Logger.Debug($"[Update] 设置中无 CDN 镜像列表，已加载默认列表: count={mirrors.Count} outcome=loaded");
            }
            return mirrors;
        }
        catch (Exception ex)
        {
            Logger.Debug($"[Update] 读取 CDN 镜像列表失败，本次仅使用官方线路: reason={ex.Message} outcome=fallback");
            return new List<string>();
        }
    }

    /// <summary>Host of a candidate url, used only for the diagnostic line.</summary>
    static string HostOf(string url)
    {
        try { return new Uri(url).Host; } catch { return url; }
    }

    static string Shorten(Exception ex)
    {
        var message = (ex.InnerException ?? ex).Message.Replace("\r", " ").Replace("\n", " ");
        return ex is TaskCanceledException || ex is OperationCanceledException ? "超时" : message;
    }

    /// <summary>
    /// Request order of one release lookup: the API itself first, then every mirror prefix with the API
    /// url appended (gh-proxy style: <c>https://gh-proxy.org/https://api.github.com/...</c>).
    /// </summary>
    internal static List<string> BuildCandidateUrls(string apiUrl, IEnumerable<string>? mirrors)
    {
        var urls = new List<string> { apiUrl };
        if (mirrors == null) return urls;

        foreach (var mirror in mirrors)
        {
            var prefix = (mirror ?? "").Trim().TrimEnd('/');
            if (prefix.Length == 0) continue;
            urls.Add(prefix + "/" + apiUrl);
        }
        return urls;
    }

    /// <summary>
    /// Parses the API document of the requested track. Stable accepts the single "latest" object only
    /// when it is an official release; Preview accepts the release list and returns its highest
    /// non-draft pre-release by semantic version, ignoring every official release in the same list.
    /// </summary>
    internal static ReleaseInfo? ParseRelease(JsonElement root, UpdateChannel channel)
    {
        if (channel == UpdateChannel.Preview)
        {
            if (root.ValueKind != JsonValueKind.Array)
            {
                Logger.Debug("[Update] 预览通道响应不是发布列表，无法解析发布信息: channel=preview outcome=ignored");
                return null;
            }
            ReleaseInfo? best = null;
            SemanticVersion bestVersion = default;
            var hasBest = false;
            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var itemVersion = GetString(item, "tag_name").Trim().TrimStart('v', 'V');
                if (GetBool(item, "draft"))
                {
                    Logger.Debug($"[Update] 忽略草稿发布: channel=preview version={itemVersion} outcome=ignored");
                    continue;
                }
                if (!GetBool(item, "prerelease"))
                {
                    Logger.Debug($"[Update] 忽略正式版本（预览通道只取预发布）: channel=preview version={itemVersion} outcome=ignored");
                    continue;
                }
                var info = ParseReleaseObject(item, isPrerelease: true);
                if (info == null)
                {
                    Logger.Debug($"[Update] 忽略缺少版本号的预发布: channel=preview version={itemVersion} outcome=ignored");
                    continue;
                }
                if (!SemanticVersion.TryParse(info.Version, out var parsed))
                {
                    Logger.Debug($"[Update] 忽略无法比较的版本号: channel=preview version={info.Version} outcome=ignored");
                    continue;
                }
                if (!hasBest || parsed.CompareTo(bestVersion) > 0)
                {
                    best = info;
                    bestVersion = parsed;
                    hasBest = true;
                }
                else
                {
                    Logger.Debug($"[Update] 忽略非最新的预发布: channel=preview version={info.Version} best={bestVersion} outcome=ignored");
                }
            }
            return best;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            Logger.Debug("[Update] 稳定通道响应不是发布对象，无法解析发布信息: channel=stable outcome=ignored");
            return null;
        }
        if (GetBool(root, "draft") || GetBool(root, "prerelease"))
        {
            Logger.Debug($"[Update] 忽略非正式版本: channel=stable version={GetString(root, "tag_name")} draft={GetBool(root, "draft")} prerelease={GetBool(root, "prerelease")} outcome=ignored");
            return null;
        }
        return ParseReleaseObject(root, isPrerelease: false);
    }

    private static ReleaseInfo? ParseReleaseObject(JsonElement root, bool isPrerelease)
    {
        var version = GetString(root, "tag_name").Trim().TrimStart('v', 'V');
        if (version.Length == 0) version = GetString(root, "name").Trim().TrimStart('v', 'V');
        if (version.Length == 0)
        {
            Logger.Debug("[Update] 忽略缺少版本号的发布信息: outcome=ignored");
            return null;
        }

        string assetUrl = "";
        string assetName = "";
        string sha256 = "";
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array && assets.GetArrayLength() > 0)
        {
            JsonElement? chosen = null;
            foreach (var a in assets.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                if ((GetString(a, "name") ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    chosen = a;
                    break;
                }
            }
            if (chosen == null)
            {
                chosen = assets[0];
                Logger.Debug($"[Update] 未找到 .exe 附件，使用首个附件: version={version} name={GetString(chosen.Value, "name")} outcome=fallback");
            }
            assetUrl = GetString(chosen.Value, "browser_download_url");
            assetName = GetString(chosen.Value, "name");
            var digest = GetString(chosen.Value, "digest");
            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha256 = digest.Substring("sha256:".Length).Trim();
            if (sha256.Length != 64)
            {
                if (sha256.Length > 0)
                    Logger.Debug($"[Update] 忽略无效的 SHA-256 摘要长度: version={version} digest={digest} outcome=ignored");
                sha256 = "";
            }
        }
        else
        {
            Logger.Debug($"[Update] 发布信息未包含附件: version={version} outcome=no_asset");
        }

        var info = new ReleaseInfo
        {
            Version = version,
            Notes = GetString(root, "body"),
            DownloadUrl = assetUrl,
            FileName = assetName,
            HtmlUrl = GetString(root, "html_url"),
            IsPrerelease = isPrerelease,
            Sha256 = sha256,
        };

        var published = GetString(root, "published_at");
        if (DateTimeOffset.TryParse(published, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when))
            info.PublishedAt = when;
        else if (!string.IsNullOrWhiteSpace(published))
            Logger.Debug($"[Update] 无法解析发布时间: version={version} published={published} outcome=ignored");

        return info;
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        return obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? "")
            : "";
    }

    private static bool GetBool(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return false;
        return obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;
    }
}
