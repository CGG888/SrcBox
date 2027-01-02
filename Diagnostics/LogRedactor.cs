using System;
using System.Text;
using System.Text.RegularExpressions;

namespace LibmpvIptvClient.Diagnostics
{
    /// <summary>
    /// Log text post-processing. Addresses are deliberately NOT redacted: the debug log is a local
    /// troubleshooting aid, and masked hosts / IPs / query strings made it impossible to tell which
    /// server or source actually failed. URLs, IPs, user info and query parameters are logged verbatim.
    /// Only standalone credential fields outside addresses (password=..., pwd: ...) are still masked.
    /// </summary>
    public static class LogRedactor
    {
        // URL spans are kept exactly as logged. The same shape the old URL rule used, now only to find
        // which parts of a line must NOT be touched by the standalone-secret rule.
        private static readonly Regex UrlRegex = new Regex(
            @"(https?|ftp|rtmp|rtsp|udp|mms)://[^\s""<>]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Standalone key/value secrets outside addresses, e.g. "password: hunter2" or "token=abc".
        private static readonly Regex SecretValueRegex = new Regex(
            @"(?i)\b(password|passwd|pwd|secret|token|r2h[_-]?token|admin[_-]?token|apikey|api_key|access_token)""?\s*[:=]\s*""?([^\s"";,}]+)""?",
            RegexOptions.Compiled);

        // User-Agent credential carrier supported by rtp2httpd (not an address).
        private static readonly Regex UserAgentTokenRegex = new Regex(
            @"(?i)\bR2HTOKEN/[^\s"";,]+", RegexOptions.Compiled);

        public static string Redact(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            try
            {
                var matches = UrlRegex.Matches(input);
                if (matches.Count == 0) return MaskStandaloneSecrets(input);

                var sb = new StringBuilder(input.Length);
                var cursor = 0;
                foreach (Match match in matches)
                {
                    if (match.Index > cursor)
                        sb.Append(MaskStandaloneSecrets(input.Substring(cursor, match.Index - cursor)));
                    sb.Append(match.Value);
                    cursor = match.Index + match.Length;
                }
                if (cursor < input.Length)
                    sb.Append(MaskStandaloneSecrets(input.Substring(cursor)));
                return sb.ToString();
            }
            catch
            {
                return input;
            }
        }

        private static string MaskStandaloneSecrets(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var processed = SecretValueRegex.Replace(text, m => m.Groups[1].Value + "=***");
            return UserAgentTokenRegex.Replace(processed, "R2HTOKEN/***");
        }
    }
}
