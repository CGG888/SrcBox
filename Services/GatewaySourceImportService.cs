using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public enum GatewayImportOutcome
    {
        Imported,
        AlreadyImported,
        InvalidRequest,
        NameRequired,
        CredentialInvalid,
        CredentialRejected,
        AccessDenied,
        Timeout,
        Unreachable,
        InvalidPlaylist,
        EmptyPlaylist,
        SaveFailed
    }

    public sealed class GatewayImportResult
    {
        public GatewayImportOutcome Outcome { get; init; }
        public bool Success => Outcome == GatewayImportOutcome.Imported;
        public M3uSource? Source { get; init; }
        public int ChannelCount { get; init; }
    }

    /// <summary>
    /// Transaction boundary for gateway import: validate a fresh playlist, add an ordinary
    /// remote M3U source, persist it, and prime only the regular sanitized M3U cache. Never
    /// injects gateway objects into playback history or shares a separate channel store.
    /// </summary>
    public sealed class GatewaySourceImportService
    {
        private readonly GatewayPlaylistClient _playlists;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, ManualSourceBackup> _upgradeBackups = new(StringComparer.Ordinal);

        private sealed class ManualSourceBackup
        {
            public string Url { get; init; } = "";
            public string EpgUrl { get; init; } = "";
            public GatewayBinding? Gateway { get; init; }
        }

        public GatewaySourceImportService(GatewayPlaylistClient? playlists = null)
        {
            _playlists = playlists ?? new GatewayPlaylistClient();
        }

        public static string CanonicalSourceKey(string? url)
        {
            if (!GatewayUrlPolicy.TryGetHttpUri(url, out var uri)) return (url ?? "").Trim();
            var origin = GatewayUrlPolicy.GetOrigin(uri);
            // Only remove gateway credentials. Path case and every other query parameter identify
            // the actual source (?v=, ?profile=, tokens, signatures) and must stay significant.
            var withoutCredentials = GatewayUrlPolicy.StripGatewayTokens(url, origin, GatewayType.OmniIptvEngine);
            if (!GatewayUrlPolicy.TryGetHttpUri(withoutCredentials, out var clean)) return withoutCredentials.Trim();
            return clean.GetComponents(
                UriComponents.SchemeAndServer | UriComponents.Path | UriComponents.Query,
                UriFormat.UriEscaped);
        }

        public static M3uSource? FindExisting(string? url)
            => AppSettings.Current?.SavedSources?.FirstOrDefault(s =>
                string.Equals(CanonicalSourceKey(s.Url), CanonicalSourceKey(url), StringComparison.Ordinal));

        public async Task<GatewayImportResult> ImportAsync(
            GatewayType type, Uri canonicalPlaylistUri, string? displayName, string? transientToken,
            CancellationToken cancellationToken)
        {
            var name = (displayName ?? "").Trim();
            if (name.Length == 0) return new GatewayImportResult { Outcome = GatewayImportOutcome.NameRequired };
            if (name.Length > 120) name = name.Substring(0, 120);
            var expectedPath = type == GatewayType.Rtp2Httpd ? "/playlist.m3u" : "/iptv.m3u";
            if (!GatewayUrlPolicy.TryGetHttpUri(canonicalPlaylistUri?.AbsoluteUri, out var canonical) ||
                !string.IsNullOrEmpty(canonical.Query) || !string.IsNullOrEmpty(canonical.Fragment) ||
                !string.Equals(canonical.AbsolutePath, expectedPath, StringComparison.Ordinal))
                return new GatewayImportResult { Outcome = GatewayImportOutcome.InvalidRequest };

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var origin = GatewayUrlPolicy.GetOrigin(canonical);
                var key = CanonicalSourceKey(canonical.AbsoluteUri);
                var existing = FindExisting(key);
                if (existing?.Gateway != null)
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.AlreadyImported, Source = existing };

                GatewayBinding? binding = null;
                if (type == GatewayType.Rtp2Httpd)
                {
                    string? protectedToken = null;
                    bool requiresCredential = !string.IsNullOrEmpty(transientToken);
                    if (!string.IsNullOrEmpty(transientToken))
                    {
                        try { protectedToken = GatewayCredentialCodec.Protect(transientToken); }
                        catch { return new GatewayImportResult { Outcome = GatewayImportOutcome.CredentialInvalid }; }
                    }
                    binding = new GatewayBinding
                    {
                        Type = type,
                        Origin = origin,
                        ProtectedToken = protectedToken,
                        RequiresCredential = requiresCredential
                    };
                }
                else if (type == GatewayType.OmniIptvEngine)
                {
                    // Omni credentials are transient discovery hints only; they never enter the
                    // source, its cache, EPG requests or playback URLs.
                    binding = new GatewayBinding { Type = type, Origin = origin };
                }
                else return new GatewayImportResult { Outcome = GatewayImportOutcome.InvalidRequest };

                var fetch = type == GatewayType.Rtp2Httpd
                    ? await _playlists.FetchAsync(binding, canonical, cancellationToken).ConfigureAwait(false)
                    : await _playlists.FetchOmniAsync(canonical, cancellationToken).ConfigureAwait(false);
                if (!fetch.Success)
                    return new GatewayImportResult { Outcome = MapFailure(fetch.Failure) };

                // Re-check after the network await: another import can only enter the gate after us,
                // but settings may have been edited elsewhere while validation was in flight.
                existing = FindExisting(key);
                if (existing?.Gateway != null)
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.AlreadyImported, Source = existing };

                var declaredEpg = ResolveImportedEpgUrl(fetch.SafeTvgUrl);
                var upgradingManual = existing != null;
                var source = existing ?? new M3uSource
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = name,
                    IsSelected = false,
                    LastChannelKey = ""
                };
                ManualSourceBackup? backup = null;
                if (upgradingManual)
                {
                    backup = new ManualSourceBackup { Url = source.Url, EpgUrl = source.EpgUrl, Gateway = source.Gateway };
                }
                source.Url = canonical.AbsoluteUri;
                if (!upgradingManual || !string.IsNullOrEmpty(declaredEpg)) source.EpgUrl = declaredEpg;
                source.Gateway = binding;
                var savedSources = AppSettings.Current.SavedSources;
                // Commit the source first. A failed settings save must not evict or overwrite a
                // cache that belonged to an older source.
                bool privateRtp = binding.RequiresCredential;
                if (!upgradingManual) savedSources.Add(source);
                if (!AppSettings.Current.TrySave())
                {
                    if (upgradingManual && backup != null)
                    {
                        source.Url = backup.Url;
                        source.EpgUrl = backup.EpgUrl;
                        source.Gateway = backup.Gateway;
                    }
                    else savedSources.Remove(source);
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.SaveFailed };
                }
                if (backup != null) _upgradeBackups[source.Id] = backup;
                if (privateRtp)
                {
                    M3UCacheService.Instance.RemoveCache(source.Url);
                }
                else
                {
                    try
                    {
                        await M3UCacheService.Instance.SaveToCacheAsync(
                            source.Url, fetch.Channels, null, null, fetch.SafeTvgUrl).ConfigureAwait(false);
                    }
                    catch
                    {
                        // The source is already committed; the standard loader can refetch it.
                    }
                }
                return new GatewayImportResult
                {
                    Outcome = GatewayImportOutcome.Imported,
                    Source = source,
                    ChannelCount = fetch.Channels.Count
                };
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Undo a committed import if the standard channel pipeline rejects it.</summary>
        public bool Rollback(M3uSource? source)
        {
            if (source == null) return false;
            var saved = AppSettings.Current?.SavedSources;
            ManualSourceBackup? backup = null;
            var wasUpgrade = _upgradeBackups.TryGetValue(source.Id, out backup);
            if (saved != null)
            {
                var current = saved.FirstOrDefault(s => s.Id == source.Id);
                if (current != null)
                {
                    if (wasUpgrade && backup != null)
                    {
                        current.Url = backup.Url;
                        current.EpgUrl = backup.EpgUrl;
                        current.Gateway = backup.Gateway;
                    }
                    else saved.Remove(current);
                }
            }
            M3UCacheService.Instance.RemoveCache(source.Url);
            var savedOk = AppSettings.Current?.TrySave() ?? false;
            if (savedOk) _upgradeBackups.Remove(source.Id);
            return savedOk;
        }

        /// <summary>Drop the remembered pre-upgrade manual source after the standard loader succeeds.</summary>
        public void CommitImported(M3uSource? source)
        {
            if (source != null) _upgradeBackups.Remove(source.Id);
        }

        private static string ResolveImportedEpgUrl(string? declaredSafeEpgUrl)
        {
            // Only a guide actually declared by the playlist is associated. A disabled EPG or a
            // gateway without one must not produce a guessed, always-failing endpoint.
            return !string.IsNullOrWhiteSpace(declaredSafeEpgUrl) &&
                GatewayUrlPolicy.TryGetHttpUri(declaredSafeEpgUrl, out var declared)
                ? declared.AbsoluteUri
                : "";
        }

        private static GatewayImportOutcome MapFailure(GatewayPlaylistFailure failure) => failure switch
        {
            GatewayPlaylistFailure.CredentialMissing => GatewayImportOutcome.CredentialInvalid,
            GatewayPlaylistFailure.CredentialInvalid => GatewayImportOutcome.CredentialInvalid,
            GatewayPlaylistFailure.CredentialRejected => GatewayImportOutcome.CredentialRejected,
            GatewayPlaylistFailure.AccessDenied => GatewayImportOutcome.AccessDenied,
            GatewayPlaylistFailure.Timeout => GatewayImportOutcome.Timeout,
            GatewayPlaylistFailure.Unreachable => GatewayImportOutcome.Unreachable,
            GatewayPlaylistFailure.EmptyPlaylist => GatewayImportOutcome.EmptyPlaylist,
            GatewayPlaylistFailure.Cancelled => GatewayImportOutcome.InvalidRequest,
            GatewayPlaylistFailure.HttpError or GatewayPlaylistFailure.ResponseTooLarge or GatewayPlaylistFailure.InvalidPlaylist
                => GatewayImportOutcome.InvalidPlaylist,
            _ => GatewayImportOutcome.InvalidRequest
        };
    }
}
