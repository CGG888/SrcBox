using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Architecture.Application.Updates;

public enum UpdateRouteKind
{
    /// <summary>Official URL first, then every configured CDN quick lane, then the official URL without proxy.</summary>
    Auto = 0,
    /// <summary>Only the official GitHub URL through the system proxy.</summary>
    Official = 1,
    /// <summary>One specific custom CDN prefix from the network settings list.</summary>
    QuickLane = 2,
}

/// <summary>One entry of the download route dropdown in the update window.</summary>
public sealed class UpdateRoute
{
    public UpdateRouteKind Kind { get; init; }
    public int LaneNumber { get; init; }
    public string Prefix { get; init; } = "";
    public string Host { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string ToolTip { get; init; } = "";
    public override string ToString() => DisplayName;
}

/// <summary>A concrete URL attempt for the downloader. Direct sources bypass the system proxy.</summary>
public sealed class UpdateDownloadSource
{
    public string Url { get; init; } = "";
    public bool Direct { get; init; }
    public string Label { get; init; } = "";
}

/// <summary>
/// Builds the download route dropdown straight from the CDN list saved in settings (the same list the
/// network page edits). Nothing is cached: reopening the window or extending the dropdown reflects the
/// latest saved list immediately.
/// </summary>
public static class UpdateRouteBuilder
{
    public static IReadOnlyList<UpdateRoute> Build(string? officialUrl, IEnumerable<string>? mirrors)
    {
        var routes = new List<UpdateRoute>
        {
            new()
            {
                Kind = UpdateRouteKind.Auto,
                DisplayName = ResxLocalizer.Get("Update_RouteAuto", "自动选择（推荐）"),
                ToolTip = ResxLocalizer.Get("Update_RouteAutoTip", "官方优先，失败时自动切换自定义 CDN 快速通道"),
            },
            new()
            {
                Kind = UpdateRouteKind.Official,
                DisplayName = ResxLocalizer.Get("Update_RouteOfficial", "官方线路（GitHub）"),
                ToolTip = (officialUrl ?? "").Trim(),
            },
        };

        var lane = 0;
        var seen = 0;
        foreach (var raw in mirrors ?? Enumerable.Empty<string>())
        {
            seen++;
            var prefix = (raw ?? "").Trim().TrimEnd('/');
            if (prefix.Length == 0) continue;
            if (!Uri.TryCreate(prefix, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Logger.Warn($"[Update] 忽略无效的 CDN 快速通道: url={raw} reason=not_http_url outcome=ignored");
                continue;
            }
            lane++;
            routes.Add(new UpdateRoute
            {
                Kind = UpdateRouteKind.QuickLane,
                LaneNumber = lane,
                Prefix = prefix,
                Host = uri.Host,
                DisplayName = string.Format(ResxLocalizer.Get("Update_RouteQuick", "快速通道 {0} · {1}"), lane, uri.Host),
                ToolTip = prefix,
            });
        }

        Logger.Debug($"[Update] 下载线路列表已构建: official_url={officialUrl} mirrors={seen} quick_lanes={lane} routes={routes.Count}");
        return routes;
    }

    /// <summary>
    /// Resolves one selected route into the ordered URL attempts for the downloader. Auto tries the
    /// official URL, every quick lane in list order, and finally the official URL without the system proxy.
    /// </summary>
    public static IReadOnlyList<UpdateDownloadSource> BuildSources(UpdateRoute? selected, string? officialUrl, IReadOnlyList<UpdateRoute>? routes)
    {
        var sources = new List<UpdateDownloadSource>();
        var official = (officialUrl ?? "").Trim();
        if (official.Length == 0)
        {
            Logger.Warn($"[Update] 无法构建下载线路: reason=empty_official_url route={selected?.Kind} outcome=failed");
            return sources;
        }

        selected ??= routes?.FirstOrDefault() ?? new UpdateRoute { Kind = UpdateRouteKind.Auto };

        switch (selected.Kind)
        {
            case UpdateRouteKind.Official:
                sources.Add(new UpdateDownloadSource { Url = official, Label = ResxLocalizer.Get("Update_RouteOfficial", "官方线路（GitHub）") });
                break;

            case UpdateRouteKind.QuickLane:
                if (!string.IsNullOrWhiteSpace(selected.Prefix))
                    sources.Add(new UpdateDownloadSource { Url = selected.Prefix.TrimEnd('/') + "/" + official, Label = selected.DisplayName });
                else
                    Logger.Warn($"[Update] 选中的快速通道缺少前缀: route={selected.DisplayName} outcome=no_source");
                break;

            case UpdateRouteKind.Auto:
            default:
                sources.Add(new UpdateDownloadSource { Url = official, Label = ResxLocalizer.Get("Update_RouteOfficial", "官方线路（GitHub）") });
                if (routes != null)
                {
                    foreach (var lane in routes.Where(r => r.Kind == UpdateRouteKind.QuickLane))
                    {
                        if (string.IsNullOrWhiteSpace(lane.Prefix)) continue;
                        sources.Add(new UpdateDownloadSource
                        {
                            Url = lane.Prefix.TrimEnd('/') + "/" + official,
                            Label = lane.DisplayName,
                        });
                    }
                }
                sources.Add(new UpdateDownloadSource
                {
                    Url = official,
                    Direct = true,
                    Label = ResxLocalizer.Get("Update_RouteOfficialDirect", "官方线路（直连）"),
                });
                break;
        }

        var attempts = string.Join(" | ", sources.Select(s => (s.Direct ? "direct" : "proxy") + ":" + s.Url));
        Logger.Info($"[Update] 下载线路已解析: route={selected.Kind} label={selected.DisplayName} prefix={selected.Prefix} sources={sources.Count} attempts={attempts} outcome=ok");
        return sources;
    }
}

/// <summary>
/// Reads the CDN quick lanes exactly as the network settings page stores them. When the saved list is
/// still empty the shipped defaults are loaded and written back, mirroring the old update dialog behavior.
/// </summary>
public static class UpdateMirrorCatalog
{
    public static IReadOnlyList<string> ReadCurrent()
    {
        try
        {
            var list = AppSettings.Current.UpdateCdnMirrors;
            if (list == null || list.Count == 0)
            {
                list = new List<string>(CdnMirrorList.Load());
                if (list.Count > 0)
                {
                    AppSettings.Current.UpdateCdnMirrors = list;
                    AppSettings.Current.Save();
                }
                Logger.Debug($"[Update] 设置中无 CDN 镜像列表，已加载默认列表: count={list.Count} outcome=loaded");
            }
            return list.ToList();
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Update] 读取 CDN 镜像列表失败: reason={ex.Message} outcome=fallback");
            return Array.Empty<string>();
        }
    }
}
