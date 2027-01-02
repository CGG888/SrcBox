using System;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public enum LiveReconnectPhase
    {
        Idle = 0,
        Waiting = 1,
        Attempting = 2,
        Exhausted = 3
    }

    public enum LiveReconnectAction
    {
        None = 0,
        IssueAttempt = 1,
        Probe = 2,
        Exhausted = 3
    }

    /// <summary>
    /// Bounded reconnect state machine for live playback. While the signal is lost the channel is
    /// kept and the controller schedules fast retries with backoff inside a fixed wait budget. An
    /// upstream probe that turns reachable pulls the next retry forward so a quick backend restart
    /// resumes without waiting out the remaining backoff.
    /// </summary>
    public sealed class LiveReconnectController
    {
        public const int MinWaitSeconds = 5;
        public const int MaxWaitSeconds = 120;
        public const int DefaultWaitSeconds = 30;
        /// <summary>How often the upstream is probed while waiting for recovery.</summary>
        public const double ProbeIntervalSeconds = 2.0;
        /// <summary>How long one reload attempt may take to show a playing stream.</summary>
        public const double AttemptStartupTimeoutSeconds = 5.0;
        /// <summary>Minimum gap between two reload attempts, even when a probe says reachable.</summary>
        public const double MinRetryGapSeconds = 1.0;
        /// <summary>First retry is quick so an EOF from a fast backend restart recovers almost at once.</summary>
        public const double FirstRetryDelaySeconds = 0.5;
        private static readonly double[] RetryBackoffSeconds = { 1.0, 2.0, 4.0, 8.0 };

        public LiveReconnectPhase Phase { get; private set; } = LiveReconnectPhase.Idle;
        public DateTime StartedUtc { get; private set; }
        public DateTime DeadlineUtc { get; private set; }
        public DateTime NextRetryUtc { get; private set; }
        public DateTime AttemptDeadlineUtc { get; private set; }
        public DateTime LastProbeUtc { get; private set; }
        public DateTime LastAttemptUtc { get; private set; }
        public int Attempts { get; private set; }
        public int WaitSeconds { get; private set; } = DefaultWaitSeconds;

        public bool IsActive => Phase == LiveReconnectPhase.Waiting || Phase == LiveReconnectPhase.Attempting;
        public bool IsExhausted => Phase == LiveReconnectPhase.Exhausted;

        /// <summary>Clamps the configured wait into the supported 5-120 second range.</summary>
        public static int ClampWaitSeconds(int seconds)
        {
            if (seconds <= 0)
            {
                Logger.Debug($"[Playback] 直播重连等待时间无效，使用默认值 configured={seconds} effective={DefaultWaitSeconds}");
                return DefaultWaitSeconds;
            }
            var clamped = Math.Clamp(seconds, MinWaitSeconds, MaxWaitSeconds);
            if (clamped != seconds)
            {
                Logger.Debug($"[Playback] 直播重连等待时间越界已钳制 configured={seconds} effective={clamped} range=[{MinWaitSeconds},{MaxWaitSeconds}]");
            }
            return clamped;
        }

        public void Start(DateTime nowUtc, int waitSeconds)
        {
            WaitSeconds = ClampWaitSeconds(waitSeconds);
            StartedUtc = nowUtc;
            DeadlineUtc = nowUtc.AddSeconds(WaitSeconds);
            Phase = LiveReconnectPhase.Waiting;
            Attempts = 0;
            LastAttemptUtc = DateTime.MinValue;
            LastProbeUtc = DateTime.MinValue;
            AttemptDeadlineUtc = DateTime.MinValue;
            NextRetryUtc = nowUtc.AddSeconds(FirstRetryDelaySeconds);
        }

        public void Reset()
        {
            Phase = LiveReconnectPhase.Idle;
            StartedUtc = default;
            DeadlineUtc = default;
            NextRetryUtc = default;
            AttemptDeadlineUtc = default;
            LastProbeUtc = default;
            LastAttemptUtc = default;
            Attempts = 0;
        }

        public int RemainingSeconds(DateTime nowUtc)
        {
            if (!IsActive) return 0;
            return Math.Max(0, (int)Math.Ceiling((DeadlineUtc - nowUtc).TotalSeconds));
        }

        public int ElapsedSeconds(DateTime nowUtc)
        {
            if (Phase == LiveReconnectPhase.Idle) return 0;
            return Math.Max(0, (int)Math.Floor((nowUtc - StartedUtc).TotalSeconds));
        }

        /// <summary>Drives the wait phase and returns at most one action for this tick.</summary>
        public LiveReconnectAction Tick(DateTime nowUtc)
        {
            if (Phase == LiveReconnectPhase.Attempting)
            {
                if (nowUtc >= DeadlineUtc)
                {
                    Phase = LiveReconnectPhase.Exhausted;
                    return LiveReconnectAction.Exhausted;
                }
                if (nowUtc >= AttemptDeadlineUtc)
                {
                    FailAttempt(nowUtc);
                    return Phase == LiveReconnectPhase.Exhausted
                        ? LiveReconnectAction.Exhausted
                        : LiveReconnectAction.None;
                }
                return LiveReconnectAction.None;
            }

            if (Phase == LiveReconnectPhase.Exhausted) return LiveReconnectAction.None;
            if (Phase != LiveReconnectPhase.Waiting) return LiveReconnectAction.None;

            if (nowUtc >= DeadlineUtc)
            {
                Phase = LiveReconnectPhase.Exhausted;
                return LiveReconnectAction.Exhausted;
            }

            if (nowUtc >= NextRetryUtc
                && (LastAttemptUtc == DateTime.MinValue
                    || (nowUtc - LastAttemptUtc).TotalSeconds >= MinRetryGapSeconds))
            {
                return LiveReconnectAction.IssueAttempt;
            }

            if (LastProbeUtc == DateTime.MinValue
                || (nowUtc - LastProbeUtc).TotalSeconds >= ProbeIntervalSeconds)
            {
                return LiveReconnectAction.Probe;
            }

            return LiveReconnectAction.None;
        }

        public void MarkAttemptIssued(DateTime nowUtc)
        {
            Attempts++;
            LastAttemptUtc = nowUtc;
            Phase = LiveReconnectPhase.Attempting;
            AttemptDeadlineUtc = Min(nowUtc.AddSeconds(AttemptStartupTimeoutSeconds), DeadlineUtc);
        }

        public void MarkAttemptFailed(DateTime nowUtc)
        {
            if (Phase != LiveReconnectPhase.Attempting) return;
            FailAttempt(nowUtc);
        }

        public void MarkProbeIssued(DateTime nowUtc) => LastProbeUtc = nowUtc;

        public void MarkExhausted()
        {
            if (IsActive) Phase = LiveReconnectPhase.Exhausted;
        }

        /// <summary>
        /// A reachable probe means the backend may be back: pull the next retry forward to the
        /// earliest allowed instant instead of waiting for the backoff slot.
        /// </summary>
        public void RequestImmediateRetry(DateTime nowUtc)
        {
            if (Phase != LiveReconnectPhase.Waiting) return;
            var earliest = LastAttemptUtc == DateTime.MinValue
                ? nowUtc
                : LastAttemptUtc.AddSeconds(MinRetryGapSeconds);
            var when = nowUtc > earliest ? nowUtc : earliest;
            var advanced = when < NextRetryUtc;
            if (advanced) NextRetryUtc = when;
            Logger.Debug($"[Playback] 直播重连探测可达，提前重试 attempt={Attempts} advanced={advanced} nextRetryInSec={Math.Max(0, (NextRetryUtc - nowUtc).TotalSeconds):0.#} remainingSec={RemainingSeconds(nowUtc)}");
        }

        private void FailAttempt(DateTime nowUtc)
        {
            if (nowUtc >= DeadlineUtc)
            {
                Phase = LiveReconnectPhase.Exhausted;
                return;
            }
            Phase = LiveReconnectPhase.Waiting;
            var index = Math.Clamp(Attempts - 1, 0, RetryBackoffSeconds.Length - 1);
            NextRetryUtc = Min(nowUtc.AddSeconds(RetryBackoffSeconds[index]), DeadlineUtc);
            // Allow a fresh probe soon after the failed attempt.
            LastProbeUtc = nowUtc;
            Logger.Debug($"[Playback] 直播重连退避 attempt={Attempts} backoffSec={RetryBackoffSeconds[index]:0.#} nextRetryInSec={Math.Max(0, (NextRetryUtc - nowUtc).TotalSeconds):0.#} remainingSec={RemainingSeconds(nowUtc)}");
        }

        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    }
}
