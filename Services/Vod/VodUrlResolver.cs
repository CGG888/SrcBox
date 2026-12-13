using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.Vod
{
    public sealed class VodEpisode
    {
        public string Name { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
    }

    public sealed class VodEpisodeGroup
    {
        public int Index { get; init; }
        public IReadOnlyList<VodEpisode> Episodes { get; init; } = Array.Empty<VodEpisode>();
    }

    /// <summary>
    /// Parses the raw <c>vod_play_url</c> field: episodes are separated by <c>#</c>, each entry is
    /// <c>name$url</c>, and alternative lines are separated by <c>$$$</c>.
    /// </summary>
    public static class VodPlayUrlParser
    {
        public static IReadOnlyList<VodEpisodeGroup> Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<VodEpisodeGroup>();

            var groups = new List<VodEpisodeGroup>();
            var lines = raw.Split(new[] { "$$$" }, StringSplitOptions.RemoveEmptyEntries);
            for (var groupIndex = 0; groupIndex < lines.Length; groupIndex++)
            {
                var episodes = new List<VodEpisode>();
                foreach (var entry in lines[groupIndex].Split(new[] { '#' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var separator = entry.IndexOf('$');
                    var name = separator > 0 ? entry.Substring(0, separator).Trim() : string.Empty;
                    var url = (separator >= 0 ? entry.Substring(separator + 1) : entry).Trim();
                    if (url.Length == 0) continue;
                    episodes.Add(new VodEpisode { Name = name, Url = url });
                }
                if (episodes.Count == 0) continue;
                groups.Add(new VodEpisodeGroup { Index = groups.Count, Episodes = episodes });
            }
            return groups;
        }
    }

    public enum VodPlayKind
    {
        /// <summary>No usable address (missing episode or unsupported scheme).</summary>
        Empty = 0,

        /// <summary>Direct media URL (m3u8/mp4/...): the built-in player can take it.</summary>
        Direct = 1,

        /// <summary>Site player page (usually wraps the stream in JS): open in the browser.</summary>
        PlayerPage = 2
    }

    public sealed class VodPlayTarget
    {
        public VodPlayTarget(VodPlayKind kind, string url)
        {
            Kind = kind;
            Url = url ?? string.Empty;
        }

        public VodPlayKind Kind { get; }
        public string Url { get; }
    }

    /// <summary>
    /// Decides whether an episode address can be handed to mpv directly or must be opened as a page
    /// in the browser. AppleCMS mixes both in the same <c>vod_play_url</c> field.
    /// </summary>
    public static class VodUrlResolver
    {
        static readonly string[] DirectExtensions =
            { ".m3u8", ".mp4", ".flv", ".mkv", ".ts", ".mov", ".m4v", ".webm", ".mp3", ".m4a" };

        public static VodPlayTarget Resolve(string? url)
        {
            var value = (url ?? string.Empty).Trim();
            if (value.Length == 0) return new VodPlayTarget(VodPlayKind.Empty, string.Empty);
            if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return new VodPlayTarget(VodPlayKind.Empty, string.Empty);

            var withoutQuery = value;
            var queryStart = withoutQuery.IndexOf('?');
            if (queryStart >= 0) withoutQuery = withoutQuery.Substring(0, queryStart);

            foreach (var extension in DirectExtensions)
            {
                if (withoutQuery.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    return new VodPlayTarget(VodPlayKind.Direct, value);
            }

            // Player-page URLs hide the stream behind a parameter, e.g. /player/?url=https://cdn/x.m3u8
            // or /vodplay/123-1-1.html; anything else is also treated as a page to be safe, because
            // handing a HTML page to mpv only produces a decode error.
            return new VodPlayTarget(VodPlayKind.PlayerPage, value);
        }
    }
}
