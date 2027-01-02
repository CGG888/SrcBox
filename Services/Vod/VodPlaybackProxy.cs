namespace LibmpvIptvClient.Services.Vod;

/// <summary>
/// Validates and resolves the HTTP proxy used exclusively for VOD media playback.
/// libmpv forwards HTTP(S) media requests through an HTTP proxy (including CONNECT tunnels);
/// SOCKS schemes are not supported by the bundled player and are rejected here.
/// </summary>
public static class VodPlaybackProxy
{
    public const string Scheme = "http";

    /// <summary>Normalizes a user-entered proxy address. A missing scheme defaults to http://.</summary>
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = "";
        var raw = (input ?? "").Trim();
        if (raw.Length == 0) return false;
        if (!raw.Contains("://", StringComparison.Ordinal)) raw = Scheme + "://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;
        if (uri.Port <= 0 || uri.Port > 65535) return false;
        // A proxy endpoint is scheme://[userinfo@]host[:port]; do not silently drop a path, query or fragment.
        if (uri.AbsolutePath.Length > 1) return false;
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) && uri.UserInfo.IndexOf('@') >= 0) return false;
        normalized = raw;
        return true;
    }

    /// <summary>Returns the proxy URL when playback proxying is enabled and configured correctly.</summary>
    public static bool TryResolve(VodSettings? settings, out string proxyUrl)
    {
        proxyUrl = "";
        if (settings == null || !settings.PlaybackProxyEnabled) return false;
        var ok = TryNormalize(settings.PlaybackProxyUrl, out proxyUrl);
        if (ok)
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 点播播放代理已启用 proxy={proxyUrl}");
        else
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 点播播放代理配置无效 proxy={settings.PlaybackProxyUrl} reason=invalid-proxy");
        return ok;
    }

    /// <summary>Address for logs: logged verbatim so a failing proxy endpoint can be identified.</summary>
    public static string Describe(string? input)
    {
        if (!TryNormalize(input, out var normalized)) return "";
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) return "";
        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.Host + "]" : uri.Host;
        var credentials = string.IsNullOrEmpty(uri.UserInfo) ? "" : uri.UserInfo + "@";
        return $"{uri.Scheme}://{credentials}{host}:{uri.Port}";
    }
}

/// <summary>
/// Decides when a proxied VOD startup should be retried directly. mpv reports a failed load by
/// going idle; after a short grace period that is the signal to try the same episode without the
/// proxy, because some CDNs reject the proxy egress while the direct source works.
/// </summary>
public static class VodProxyFallbackRules
{
    public const double IdleFallbackSeconds = 1.2;

    public static bool ShouldFallbackToDirect(
        bool proxyAttempted, bool directFallbackDone, bool playbackStarted,
        double elapsedSeconds, bool idleActive)
        => proxyAttempted && !directFallbackDone && !playbackStarted
           && elapsedSeconds >= IdleFallbackSeconds && idleActive;
}
