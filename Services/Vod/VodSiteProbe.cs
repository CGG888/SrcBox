using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod;

public sealed record VodProbeResult(bool Ok, int ItemCount, string Message);

/// <summary>
/// Connectivity probe used by the settings "test" button. Deliberately shallow: it only proves that
/// the site answers an AppleCMS list request and that the payload looks parseable, so a user can tell
/// a mistyped URL from a dead site before searching. The full parsing lives in the providers (P1).
/// </summary>
public static class VodSiteProbe
{
    public static string BuildListUrl(VodSite site)
    {
        var api = (site.Api ?? "").Trim();
        if (api.Length == 0) throw new InvalidOperationException("API URL is empty");
        return api + (api.Contains('?') ? "&" : "?") + "ac=list&pg=1";
    }

    public static async Task<VodProbeResult> TestAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken = default)
    {
        string url;
        try
        {
            url = BuildListUrl(site);
        }
        catch (Exception ex)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点探测跳过 site={site?.Name} siteId={site?.Id} api={site?.Api} reason=invalid-api error={ex.Message}");
            return new VodProbeResult(false, 0, ex.Message);
        }

        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, VodSettings.MinTimeoutSeconds, VodSettings.MaxTimeoutSeconds)));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await LibmpvIptvClient.Services.Vod.VodHttpClient.Instance
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点探测失败 site={site.Name} siteId={site.Id} url={url} status={(int)response.StatusCode} reason=http-error elapsed={watch.ElapsedMilliseconds}ms");
                return new VodProbeResult(false, 0, $"HTTP {(int)response.StatusCode}");
            }

            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var trimmed = text.TrimStart();
            int count = 0;
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("list", out var list) &&
                        list.ValueKind == JsonValueKind.Array)
                    {
                        count = list.GetArrayLength();
                    }
                }
                catch (JsonException)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点探测失败 site={site.Name} siteId={site.Id} url={url} reason=json-parse elapsed={watch.ElapsedMilliseconds}ms");
                    return new VodProbeResult(false, 0, "JSON parse failed");
                }
            }
            else if (trimmed.StartsWith('<'))
            {
                count = CountOccurrences(text, "<vod>") + CountOccurrences(text, "<video>");
            }
            else if (string.IsNullOrWhiteSpace(text))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点探测失败 site={site.Name} siteId={site.Id} url={url} reason=empty-response elapsed={watch.ElapsedMilliseconds}ms");
                return new VodProbeResult(false, 0, "empty response");
            }

            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 站点探测成功 site={site.Name} siteId={site.Id} url={url} count={count} elapsed={watch.ElapsedMilliseconds}ms");
            return new VodProbeResult(true, count, "ok");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点探测失败 site={site.Name} siteId={site.Id} url={url} reason=timeout elapsed={watch.ElapsedMilliseconds}ms");
            return new VodProbeResult(false, 0, "timeout");
        }
        catch (Exception ex)
        {
            LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 站点探测异常 site={site?.Name} siteId={site?.Id} url={url} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            return new VodProbeResult(false, 0, ex.Message);
        }
    }

    private static int CountOccurrences(string text, string token)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += token.Length;
        }
        return count;
    }
}
