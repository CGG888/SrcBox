using System;
using System.Globalization;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Read-only observation sample for archive/timeshift continuation review (NG-01..NG-04).
    /// Capturing and formatting a sample never changes URL construction, retry or continuation logic.
    /// </summary>
    public readonly record struct ArchiveObservationSample(
        string Kind,
        double EofPositionSec,
        DateTime WindowEnd,
        DateTime Reached,
        double LagSec,
        DateTime? NextStart,
        double WindowLengthSec,
        string Reason);

    public static class ArchiveContinuationObservation
    {
        public const string TimeshiftChainKind = "timeshift_chain";
        public const string TimeshiftReturnLiveKind = "timeshift_return_live";
        public const string ReplayEofKind = "replay_eof";

        public static ArchiveObservationSample CaptureTimeshift(
            DateTime windowStart,
            DateTime windowEnd,
            DateTime reached,
            double lagSeconds,
            double eofPositionSec,
            bool returnToLive)
        {
            var safeLag = double.IsNaN(lagSeconds) || double.IsInfinity(lagSeconds) ? 0 : lagSeconds;
            return new ArchiveObservationSample(
                returnToLive ? TimeshiftReturnLiveKind : TimeshiftChainKind,
                SanitizePosition(eofPositionSec),
                windowEnd,
                reached,
                safeLag,
                returnToLive ? null : reached,
                Math.Max(0, (windowEnd - windowStart).TotalSeconds),
                returnToLive ? "lag_within_live_margin" : "chain_next_window");
        }

        public static ArchiveObservationSample CaptureReplayEof(
            DateTime anchor,
            DateTime requestedEnd,
            double eofPositionSec,
            DateTime eofWallClock)
        {
            var lag = (eofWallClock - requestedEnd).TotalSeconds;
            return new ArchiveObservationSample(
                ReplayEofKind,
                SanitizePosition(eofPositionSec),
                requestedEnd,
                eofWallClock,
                lag,
                null,
                Math.Max(0, (requestedEnd - anchor).TotalSeconds),
                eofWallClock < requestedEnd ? "ended_before_requested_end" : "ended_at_or_after_requested_end");
        }

        static double SanitizePosition(double positionSec)
            => double.IsNaN(positionSec) || double.IsInfinity(positionSec) || positionSec < 0 ? 0 : positionSec;

        public static string Format(ArchiveObservationSample sample)
        {
            static string Stamp(DateTime value)
                => value == default ? "" : value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            return string.Format(
                CultureInfo.InvariantCulture,
                "[ArchiveObs] kind={0} eofPos={1:0.###} windowEnd=\"{2}\" reached=\"{3}\" lagSec={4:0.###} nextStart=\"{5}\" windowSec={6:0.###} reason={7}",
                sample.Kind ?? "",
                sample.EofPositionSec,
                Stamp(sample.WindowEnd),
                Stamp(sample.Reached),
                sample.LagSec,
                sample.NextStart.HasValue ? Stamp(sample.NextStart.Value) : "",
                sample.WindowLengthSec,
                sample.Reason ?? "");
        }
    }
}
