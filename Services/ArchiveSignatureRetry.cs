using System;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Opt-in T-07 policy: a 502 redirect-limit archive failure may be an expired signature only
    /// when the same channel + source played live successfully very recently. Only then is the
    /// playlist refreshed, and a retry happens once and only when the rebuilt archive URL changed.
    /// 409 (source unsupported), generic 502 and already-retried attempts never refresh.
    /// </summary>
    public static class ArchiveSignatureRetry
    {
        /// <summary>How recent a confirmed live playback success must be to count as playable evidence.</summary>
        public static readonly TimeSpan RecentPlayableWindow = TimeSpan.FromMinutes(30);

        public static bool ShouldRefreshAndRetry(ArchiveFailureKind kind, bool hasRecentPlayableEvidence, bool alreadyRetried)
        {
            var refresh = kind == ArchiveFailureKind.OutOfRangeOrNoArchive
               && hasRecentPlayableEvidence
               && !alreadyRetried;
            var reason = refresh ? "eligible"
                : kind != ArchiveFailureKind.OutOfRangeOrNoArchive ? "kind_not_out_of_range"
                : alreadyRetried ? "already_retried"
                : "no_recent_playable_evidence";
            Logger.Debug($"[Playback] 签名刷新重试判定 kind={kind} hasRecentPlayableEvidence={hasRecentPlayableEvidence} alreadyRetried={alreadyRetried} refresh={refresh} reason={reason}");
            return refresh;
        }

        public static bool HasRecentPlayableEvidence(UserDataStore? store, Channel? channel, DateTime utcNow)
        {
            if (channel == null || store == null)
            {
                Logger.Debug($"[Playback] 近期可播证据判定 channel={channel?.Name ?? ""} result=False reason={(channel == null ? "no_channel" : "no_store")}");
                return false;
            }
            if (AppSettings.Current?.Optimizations?.EnableSourceHealthMemory != true)
            {
                Logger.Debug($"[Playback] 近期可播证据判定 channel={channel.Name} result=False reason=health_memory_disabled");
                return false;
            }
            var sourceUrl = channel.Tag?.Url;
            if (string.IsNullOrWhiteSpace(sourceUrl))
                sourceUrl = channel.Sources != null && channel.Sources.Count > 0 ? channel.Sources[0]?.Url : null;
            if (string.IsNullOrWhiteSpace(sourceUrl))
            {
                Logger.Debug($"[Playback] 近期可播证据判定 channel={channel.Name} result=False reason=no_source_url");
                return false;
            }
            try
            {
                var evidence = PlaybackHealthMemory.HasRecentSuccess(
                    store,
                    UserDataStore.ComputeChannelKey(channel),
                    sourceUrl,
                    utcNow,
                    RecentPlayableWindow);
                Logger.Debug($"[Playback] 近期可播证据判定 channel={channel.Name} source={sourceUrl} result={evidence} windowSec={(int)RecentPlayableWindow.TotalSeconds}");
                return evidence;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playback] 读取近期可播证据失败 channel={channel.Name} source={sourceUrl}: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        /// <summary>True only when a refreshed playlist produced a usable, different archive URL.</summary>
        public static bool IsUrlChanged(string? oldUrl, string? newUrl)
        {
            if (string.IsNullOrWhiteSpace(newUrl))
            {
                Logger.Debug($"[Playback] 签名重试地址比较 oldUrl={oldUrl ?? ""} newUrl={newUrl ?? ""} changed=False reason=empty_new_url");
                return false;
            }
            var changed = !string.Equals((oldUrl ?? "").Trim(), newUrl!.Trim(), StringComparison.Ordinal);
            Logger.Debug($"[Playback] 签名重试地址比较 oldUrl={oldUrl ?? ""} newUrl={newUrl} changed={changed}");
            return changed;
        }
    }
}
