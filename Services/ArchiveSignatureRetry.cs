using System;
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
            => kind == ArchiveFailureKind.OutOfRangeOrNoArchive
               && hasRecentPlayableEvidence
               && !alreadyRetried;

        public static bool HasRecentPlayableEvidence(UserDataStore? store, Channel? channel, DateTime utcNow)
        {
            if (channel == null || store == null) return false;
            if (AppSettings.Current?.Optimizations?.EnableSourceHealthMemory != true) return false;
            var sourceUrl = channel.Tag?.Url;
            if (string.IsNullOrWhiteSpace(sourceUrl))
                sourceUrl = channel.Sources != null && channel.Sources.Count > 0 ? channel.Sources[0]?.Url : null;
            if (string.IsNullOrWhiteSpace(sourceUrl)) return false;
            try
            {
                return PlaybackHealthMemory.HasRecentSuccess(
                    store,
                    UserDataStore.ComputeChannelKey(channel),
                    sourceUrl,
                    utcNow,
                    RecentPlayableWindow);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[SignatureRetry] 读取可播证据失败: {ex.GetType().Name}");
                return false;
            }
        }

        /// <summary>True only when a refreshed playlist produced a usable, different archive URL.</summary>
        public static bool IsUrlChanged(string? oldUrl, string? newUrl)
        {
            if (string.IsNullOrWhiteSpace(newUrl)) return false;
            return !string.Equals((oldUrl ?? "").Trim(), newUrl!.Trim(), StringComparison.Ordinal);
        }
    }
}
