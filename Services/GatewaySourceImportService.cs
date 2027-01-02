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
            if (name.Length == 0)
            {
                Diagnostics.Logger.Warn($"[Gateway] 导入校验失败 reason=name-required type={type} url={canonicalPlaylistUri?.AbsoluteUri}");
                return new GatewayImportResult { Outcome = GatewayImportOutcome.NameRequired };
            }
            if (name.Length > 120) name = name.Substring(0, 120);
            var expectedPath = type == GatewayType.Rtp2Httpd ? "/playlist.m3u" : "/iptv.m3u";
            if (!GatewayUrlPolicy.TryGetHttpUri(canonicalPlaylistUri?.AbsoluteUri, out var canonical) ||
                !string.IsNullOrEmpty(canonical.Query) || !string.IsNullOrEmpty(canonical.Fragment) ||
                !string.Equals(canonical.AbsolutePath, expectedPath, StringComparison.Ordinal))
            {
                Diagnostics.Logger.Warn($"[Gateway] 导入校验失败 reason=invalid-request type={type} url={canonicalPlaylistUri?.AbsoluteUri} expectedPath={expectedPath}");
                return new GatewayImportResult { Outcome = GatewayImportOutcome.InvalidRequest };
            }
            Diagnostics.Logger.Info($"[Gateway] 开始导入 type={type} url={canonical.AbsoluteUri} name='{name}' hasToken={!string.IsNullOrEmpty(transientToken)}");

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var origin = GatewayUrlPolicy.GetOrigin(canonical);
                var key = CanonicalSourceKey(canonical.AbsoluteUri);
                var existing = FindExisting(key);
                if (existing?.Gateway != null)
                {
                    Diagnostics.Logger.Info($"[Gateway] 导入跳过 reason=already-imported type={type} url={canonical.AbsoluteUri} name='{existing.Name}'");
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.AlreadyImported, Source = existing };
                }

                GatewayBinding? binding = null;
                if (type == GatewayType.Rtp2Httpd)
                {
                    string? protectedToken = null;
                    bool requiresCredential = !string.IsNullOrEmpty(transientToken);
                    if (!string.IsNullOrEmpty(transientToken))
                    {
                        try { protectedToken = GatewayCredentialCodec.Protect(transientToken); }
                        catch (Exception ex)
                        {
                            Diagnostics.Logger.Warn($"[Gateway] 导入失败 reason=credential-protect-failed type={type} url={canonical.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
                            return new GatewayImportResult { Outcome = GatewayImportOutcome.CredentialInvalid };
                        }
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
                else
                {
                    Diagnostics.Logger.Warn($"[Gateway] 导入校验失败 reason=unsupported-type type={type} url={canonical.AbsoluteUri}");
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.InvalidRequest };
                }

                var fetch = type == GatewayType.Rtp2Httpd
                    ? await _playlists.FetchAsync(binding, canonical, cancellationToken).ConfigureAwait(false)
                    : await _playlists.FetchOmniAsync(canonical, cancellationToken).ConfigureAwait(false);
                if (!fetch.Success)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 导入失败 reason=playlist-fetch type={type} url={canonical.AbsoluteUri} failure={fetch.Failure}");
                    return new GatewayImportResult { Outcome = MapFailure(fetch.Failure) };
                }

                // Re-check after the network await: another import can only enter the gate after us,
                // but settings may have been edited elsewhere while validation was in flight.
                existing = FindExisting(key);
                if (existing?.Gateway != null)
                {
                    Diagnostics.Logger.Info($"[Gateway] 导入跳过 reason=already-imported-after-fetch type={type} url={canonical.AbsoluteUri} name='{existing.Name}'");
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.AlreadyImported, Source = existing };
                }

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
                    Diagnostics.Logger.Warn($"[Gateway] 导入失败 reason=save-failed type={type} url={canonical.AbsoluteUri} name='{name}' upgradingManual={upgradingManual}");
                    return new GatewayImportResult { Outcome = GatewayImportOutcome.SaveFailed };
                }
                if (backup != null) _upgradeBackups[source.Id] = backup;
                if (privateRtp)
                {
                    M3UCacheService.Instance.RemoveCache(source.Url);
                    Diagnostics.Logger.Debug($"[Gateway] 受保护源已清除旧缓存 url={source.Url}");
                }
                else
                {
                    try
                    {
                        await M3UCacheService.Instance.SaveToCacheAsync(
                            source.Url, fetch.Channels, null, null, fetch.SafeTvgUrl).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // The source is already committed; the standard loader can refetch it.
                        Diagnostics.Logger.Warn($"[Gateway] 导入源缓存写入失败 url={source.Url} error={ex.GetType().Name} message={ex.Message}");
                    }
                }
                Diagnostics.Logger.Info($"[Gateway] 导入成功 type={type} url={source.Url} name='{source.Name}' channels={fetch.Channels.Count} upgradingManual={upgradingManual} credentialProtected={privateRtp} epg={(string.IsNullOrEmpty(source.EpgUrl) ? "none" : source.EpgUrl)}");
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
            Diagnostics.Logger.Info($"[Gateway] 导入回滚 outcome={(savedOk ? "ok" : "save-failed")} name='{source.Name}' url={source.Url} upgraded={wasUpgrade}");
            return savedOk;
        }

        /// <summary>Drop the remembered pre-upgrade manual source after the standard loader succeeds.</summary>
        public void CommitImported(M3uSource? source)
        {
            if (source != null)
            {
                var upgraded = _upgradeBackups.Remove(source.Id);
                Diagnostics.Logger.Debug($"[Gateway] 导入已提交 name='{source.Name}' url={source.Url} upgraded={upgraded}");
            }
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
