using System;
using System.Collections.Generic;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Removes transient gateway credentials from parsed M3U data before it enters a cache
    /// or a playback path. Only URLs on the gateway's exact origin are modified.
    /// </summary>
    public static class GatewayPlaylistNormalizer
    {
        public static string NormalizeEpgUrl(string? rawUrl, Uri playlistUri, GatewayType type)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return "";
            if (GatewayUrlPolicy.TryResolveSameOriginHttpUri(rawUrl, playlistUri, out var resolved))
            {
                var origin = GatewayUrlPolicy.GetOrigin(playlistUri);
                var safe = GatewayUrlPolicy.StripGatewayTokens(resolved.AbsoluteUri, origin, type);
                return GatewayUrlPolicy.TryGetHttpUri(safe, out var uri) ? uri.AbsoluteUri : resolved.AbsoluteUri;
            }
            // Keep declarations that cannot be rewritten safely unchanged; the gateway token
            // is only ever stripped on its own origin.
            return rawUrl.Trim();
        }

        public static void SanitizeChannels(
            IEnumerable<Channel> channels,
            Uri playlistUri,
            GatewayType type)
        {
            if (channels == null || playlistUri == null) return;
            var origin = GatewayUrlPolicy.GetOrigin(playlistUri);
            var seen = new HashSet<Source>();
            foreach (var channel in channels)
            {
                if (channel == null) continue;
                if (!string.IsNullOrEmpty(channel.CatchupSource))
                {
                    channel.CatchupSource = GatewayUrlPolicy.StripGatewayTokensFromTemplate(
                        channel.CatchupSource, playlistUri, type);
                }
                if (channel.Tag != null && seen.Add(channel.Tag))
                {
                    channel.Tag.Url = GatewayUrlPolicy.StripGatewayTokens(channel.Tag.Url, origin, type);
                }
                foreach (var source in channel.Sources)
                {
                    if (source == null) continue;
                    if (!string.IsNullOrEmpty(source.CatchupSource))
                    {
                        source.CatchupSource = GatewayUrlPolicy.StripGatewayTokensFromTemplate(
                            source.CatchupSource, playlistUri, type);
                    }
                    if (!seen.Add(source)) continue;
                    source.Url = GatewayUrlPolicy.StripGatewayTokens(source.Url, origin, type);
                }
            }
        }
    }
}
