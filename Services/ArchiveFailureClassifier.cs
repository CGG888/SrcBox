using System;
using System.Text.RegularExpressions;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public enum ArchiveFailureKind
    {
        Unknown = 0,
        SourceUnsupported = 1,
        OutOfRangeOrNoArchive = 2,
        GatewayError = 3,
        NotFound = 4
    }

    public readonly record struct ArchiveFailureAssessment(ArchiveFailureKind Kind, string Reason);

    /// <summary>
    /// Classifies the HTTP status chain captured after an archive start exhausted its retries.
    /// It only interprets documented evidence (409 = source does not support catch-up; 502 with
    /// "still redirected after 3 hops" = outside the archive range / no archive); ambiguous
    /// responses stay GatewayError/Unknown and never trigger the specific user wording.
    /// </summary>
    public static class ArchiveFailureClassifier
    {
        public static ArchiveFailureAssessment Classify(string? statusChain)
        {
            var assessment = ClassifyCore(statusChain);
            if (Logger.IsLevelEnabled(LogLevel.Debug))
                Logger.Debug($"[Probe] 归档失败分类 kind={assessment.Kind} reason={assessment.Reason} statusChain={(string.IsNullOrEmpty(statusChain) ? "<empty>" : statusChain)}");
            return assessment;
        }

        static ArchiveFailureAssessment ClassifyCore(string? statusChain)
        {
            var text = statusChain ?? "";
            if (text.Length == 0) return new ArchiveFailureAssessment(ArchiveFailureKind.Unknown, "");

            if (HasStatusCode(text, 409))
                return new ArchiveFailureAssessment(ArchiveFailureKind.SourceUnsupported, "http-409");

            if (HasStatusCode(text, 502))
            {
                if (text.IndexOf("still redirected", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("after 3 hops", StringComparison.OrdinalIgnoreCase) >= 0)
                    return new ArchiveFailureAssessment(ArchiveFailureKind.OutOfRangeOrNoArchive, "http-502-redirect-limit");
                return new ArchiveFailureAssessment(ArchiveFailureKind.GatewayError, "http-502");
            }

            if (HasStatusCode(text, 404) || HasStatusCode(text, 410))
                return new ArchiveFailureAssessment(ArchiveFailureKind.NotFound, "http-404");

            return new ArchiveFailureAssessment(ArchiveFailureKind.Unknown, "");
        }

        static bool HasStatusCode(string text, int code)
            => Regex.IsMatch(text, $@"(^|\D){code}(\D|$)");
    }
}
