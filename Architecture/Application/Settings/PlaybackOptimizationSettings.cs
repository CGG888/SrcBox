using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Opt-in playback optimizations. Every switch defaults to false so an existing installation
    /// keeps the exact v1.1.29 behaviour until the user explicitly enables it.
    /// </summary>
    public class PlaybackOptimizationSettings
    {
        public bool EnableCachePhaseOverlay { get; set; }
        public bool EnableProbeRecovery { get; set; }
        public bool EnableTieredTimeouts { get; set; }
        public bool EnableArchiveWindowGuard { get; set; }
        public bool EnableWarmPoolTable { get; set; }
        public bool EnableSourceHealthMemory { get; set; }
        public bool EnableAudioLimiterChain { get; set; }
        public string AppliedRecommendationUtc { get; set; } = "";

        [JsonIgnore]
        public bool IsAnyEnabled =>
            EnableCachePhaseOverlay || EnableProbeRecovery || EnableTieredTimeouts ||
            EnableArchiveWindowGuard || EnableWarmPoolTable || EnableSourceHealthMemory || EnableAudioLimiterChain;

        [JsonIgnore]
        public bool AllEnabled =>
            EnableCachePhaseOverlay && EnableProbeRecovery && EnableTieredTimeouts &&
            EnableArchiveWindowGuard && EnableWarmPoolTable && EnableSourceHealthMemory && EnableAudioLimiterChain;

        public void CopyFrom(PlaybackOptimizationSettings? other)
        {
            other ??= new PlaybackOptimizationSettings();
            EnableCachePhaseOverlay = other.EnableCachePhaseOverlay;
            EnableProbeRecovery = other.EnableProbeRecovery;
            EnableTieredTimeouts = other.EnableTieredTimeouts;
            EnableArchiveWindowGuard = other.EnableArchiveWindowGuard;
            EnableWarmPoolTable = other.EnableWarmPoolTable;
            EnableSourceHealthMemory = other.EnableSourceHealthMemory;
            EnableAudioLimiterChain = other.EnableAudioLimiterChain;
            AppliedRecommendationUtc = other.AppliedRecommendationUtc ?? "";
        }

        public void SetAll(bool enabled)
        {
            EnableCachePhaseOverlay = enabled;
            EnableProbeRecovery = enabled;
            EnableTieredTimeouts = enabled;
            EnableArchiveWindowGuard = enabled;
            EnableWarmPoolTable = enabled;
            EnableSourceHealthMemory = enabled;
            EnableAudioLimiterChain = enabled;
            if (!enabled) AppliedRecommendationUtc = "";
        }

        public void ApplyRecommended(DateTime utcNow)
        {
            SetAll(true);
            AppliedRecommendationUtc = utcNow.ToString("O");
        }
    }

    /// <summary>
    /// Stores only the optimization switches before "apply recommended" so "restore previous
    /// settings" cannot roll back unrelated user preferences.
    /// </summary>
    public static class PlaybackOptimizationBackup
    {
        public const string FileName = "playback_optimizations.bak.json";
        static readonly object Gate = new object();

        public static string DefaultPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        public static bool TrySave(PlaybackOptimizationSettings settings, string? path, out string error)
        {
            error = "";
            if (settings == null) { error = "settings missing"; return false; }
            var target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;
            lock (Gate)
            {
                var temp = target + ".tmp";
                try
                {
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    File.Move(temp, target, overwrite: true);
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    return false;
                }
            }
        }

        public static PlaybackOptimizationSettings? TryLoad(string? path, out string error)
        {
            error = "";
            var source = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(source)) return null;
                    var loaded = JsonSerializer.Deserialize<PlaybackOptimizationSettings>(File.ReadAllText(source));
                    if (loaded == null) { error = "empty backup"; return null; }
                    return loaded;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return null;
                }
            }
        }
    }
}
