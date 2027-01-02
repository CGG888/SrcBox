using System;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public enum ProbeRecoveryAction
    {
        None = 0,
        Stable = 1,
        Safe = 2
    }

    /// <summary>
    /// Opt-in CAP-PROBE recovery. It waits briefly after the first video frame for an audio track
    /// to appear, then asks for at most two one-shot reloads (stable probe, then safe probe).
    /// A real audio track or a third failed check ends the sequence until the URL changes.
    /// </summary>
    public sealed class ProbeRecoveryTracker
    {
        internal const double AudioGraceSeconds = 0.8;
        internal const double RetryIntervalSeconds = 1.5;

        string _url = "";
        int _stage; // 0 fast, 1 stable issued, 2 safe issued, 3 done
        DateTime _videoObservedSinceUtc;
        DateTime _lastActionUtc;

        public void Reset()
        {
            _url = "";
            _stage = 0;
            _videoObservedSinceUtc = default;
            _lastActionUtc = default;
        }

        public void MarkDone()
        {
            _stage = 3;
        }

        /// <summary>True while the first (stable) reload was issued for this URL and audio is still pending.</summary>
        public bool HasIssuedStableRecovery(string? url)
            => !string.IsNullOrWhiteSpace(url)
               && string.Equals(_url, url, StringComparison.Ordinal)
               && _stage == 1;

        /// <summary>True once this URL was handled (audio seen or recovery finished); skip further inspection.</summary>
        public bool IsFinishedFor(string? url)
            => !string.IsNullOrWhiteSpace(url)
               && string.Equals(_url, url, StringComparison.Ordinal)
               && _stage >= 3;

        public ProbeRecoveryAction Observe(string? url, bool hasVideoFrame, bool? hasAudioTrack, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                Reset();
                return ProbeRecoveryAction.None;
            }

            if (!string.Equals(_url, url, StringComparison.Ordinal))
            {
                _url = url!;
                _stage = 0;
                _videoObservedSinceUtc = default;
                _lastActionUtc = default;
            }

            if (!hasVideoFrame) return ProbeRecoveryAction.None;

            if (_videoObservedSinceUtc == default) _videoObservedSinceUtc = utcNow;
            if (hasAudioTrack != false)
            {
                // Audio appeared or the track list is not readable yet: never reload on unknown state.
                if (hasAudioTrack == true)
                {
                    if (_stage != 3)
                    {
                        Logger.Debug($"[Probe] 检测到音轨，无声恢复检查结束 url={url} previousStage={_stage} elapsedSinceVideo={(utcNow - _videoObservedSinceUtc).TotalSeconds:0.#}s");
                    }
                    _stage = 3;
                }
                return ProbeRecoveryAction.None;
            }

            if (_stage >= 3) return ProbeRecoveryAction.None;
            const double epsilon = 0.0001;
            if ((utcNow - _videoObservedSinceUtc).TotalSeconds + epsilon < AudioGraceSeconds)
                return ProbeRecoveryAction.None;
            if (_lastActionUtc != default && (utcNow - _lastActionUtc).TotalSeconds + epsilon < RetryIntervalSeconds)
                return ProbeRecoveryAction.None;

            _lastActionUtc = utcNow;
            if (_stage == 0)
            {
                _stage = 1;
                Logger.Debug($"[Probe] 无声恢复判定 action=Stable url={url} videoObservedSec={(utcNow - _videoObservedSinceUtc).TotalSeconds:0.#} retryIntervalSec={RetryIntervalSeconds:0.#} stage=0");
                return ProbeRecoveryAction.Stable;
            }
            if (_stage == 1)
            {
                _stage = 2;
                Logger.Debug($"[Probe] 无声恢复判定 action=Safe url={url} videoObservedSec={(utcNow - _videoObservedSinceUtc).TotalSeconds:0.#} retryIntervalSec={RetryIntervalSeconds:0.#} stage=1");
                return ProbeRecoveryAction.Safe;
            }

            _stage = 3;
            Logger.Debug($"[Probe] 无声恢复已达重试上限，结束检查 url={url} stage=done videoObservedSec={(utcNow - _videoObservedSinceUtc).TotalSeconds:0.#}");
            return ProbeRecoveryAction.None;
        }
    }

    public static class ProbeRecoveryBudgets
    {
        public const string StableProbeSize = "262144";
        public const string StableAnalyzeDuration = "1.0";
        public const string SafeProbeSize = "5000000";
        public const string SafeAnalyzeDuration = "1000000";
    }

    public static class PlaybackTrackInspection
    {
        /// <summary>
        /// Returns null when the track list cannot be read, true when an audio track exists, false
        /// only when a readable non-empty list contains no audio track. Unknown never triggers a retry.
        /// </summary>
        public static bool? HasAudioTrack(IPlayerEngine? engine)
        {
            if (engine == null) return null;
            try
            {
                var count = engine.GetPropertyLong("track-list/count");
                if (!count.HasValue || count.Value <= 0) return null;
                var total = (int)Math.Min(count.Value, 64);
                for (var i = 0; i < total; i++)
                {
                    var type = engine.GetPropertyString($"track-list/{i}/type");
                    if (string.Equals(type, "audio", StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            catch
            {
                return null;
            }
        }
    }
}
