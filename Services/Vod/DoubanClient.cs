using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>A small normalized slice of Douban subject data used to enrich VOD cards.</summary>
    public sealed class DoubanSubject
    {
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Year { get; init; } = "";
        public string Type { get; init; } = "";
        public string Poster { get; init; } = "";
        public string Rating { get; init; } = "";
        public string Genres { get; init; } = "";
        public string Area { get; init; } = "";
        public string Directors { get; init; } = "";
        public string Actors { get; init; } = "";
        public string Summary { get; init; } = "";
    }

    public interface IDoubanClient
    {
        Task<DoubanSubject?> LookupAsync(
            VodSettings settings,
            string title,
            string year,
            int timeoutSeconds,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Looks up a title on Douban. Search uses subject_suggest and the detail call fills rating/genres.
    /// Every failure returns null so the source site's data always remains the fallback.
    /// </summary>
    public sealed class DoubanClient : IDoubanClient
    {
        const string SuggestUrl = "https://movie.douban.com/j/subject_suggest?q={0}";
        const string DetailUrl = "https://m.douban.com/rexxar/api/v2/subject/{0}";
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/121.0.0.0 Safari/537.36";
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
        static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.Ordinal);

        public static DoubanClient Instance { get; } = new();

        sealed class CacheEntry
        {
            public DoubanSubject? Subject { get; init; }
            public DateTime ExpiresUtc { get; init; }
        }

        public async Task<DoubanSubject?> LookupAsync(
            VodSettings settings,
            string title,
            string year,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            var normalized = VodText.Normalize(title);
            if (normalized.Length == 0) return null;
            var key = normalized;
            if (Cache.TryGetValue(key, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
                return cached.Subject;

            var timeout = Math.Clamp(timeoutSeconds <= 0 ? 8 : timeoutSeconds, 3, 15);
            try
            {
                var searchUrl = string.Format(CultureInfo.InvariantCulture, SuggestUrl, Uri.EscapeDataString(title.Trim()));
                var json = await GetJsonAsync(settings, searchUrl, timeout, cancellationToken).ConfigureAwait(false);
                if (json == null) return CacheStore(key, null);

                var suggest = ParseSuggestJson(json);
                var best = PickBestSubject(suggest, title, year);
                if (best == null) return CacheStore(key, null);

                var subject = best;
                try
                {
                    var detailUrl = string.Format(CultureInfo.InvariantCulture, DetailUrl, Uri.EscapeDataString(subject.Id));
                    var detailJson = await GetJsonAsync(settings, detailUrl, timeout, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(detailJson))
                        subject = MergeDetailJson(subject, detailJson!);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Suggest data alone is still useful (poster/year/type).
                }

                return CacheStore(key, subject);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        static DoubanSubject? CacheStore(string key, DoubanSubject? subject)
        {
            if (Cache.Count > 500) Cache.Clear();
            Cache[key] = new CacheEntry { Subject = subject, ExpiresUtc = DateTime.UtcNow + CacheTtl };
            return subject;
        }

        static async Task<string?> GetJsonAsync(VodSettings settings, string url, int timeoutSeconds, CancellationToken cancellationToken)
        {
            var primary = DoubanProxyResolver.ResolveDataUrl(url, settings);
            var candidates = primary == url ? new[] { primary } : new[] { primary, url };
            foreach (var candidate in candidates)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, candidate);
                    request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    request.Headers.TryAddWithoutValidation("Referer", "https://movie.douban.com/");
                    request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                    using var response = await HttpClientService.Instance.Client
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    return await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Try the direct URL or next candidate.
                }
            }
            return null;
        }

        public static IReadOnlyList<DoubanSubject> ParseSuggestJson(string json)
        {
            var list = new List<DoubanSubject>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var id = ReadString(item, "id");
                    var title = ReadString(item, "title");
                    var subTitle = ReadString(item, "sub_title");
                    if (id.Length == 0 || (title.Length == 0 && subTitle.Length == 0)) continue;
                    if (subTitle.Length > 0 && !string.Equals(VodText.Normalize(subTitle), VodText.Normalize(title), StringComparison.Ordinal))
                        title = title.Length == 0 ? subTitle : title;
                    list.Add(new DoubanSubject
                    {
                        Id = id,
                        Title = title.Length > 0 ? title : subTitle,
                        Year = ReadString(item, "year"),
                        Type = ReadString(item, "type"),
                        Poster = ReadString(item, "img")
                    });
                }
            }
            catch
            {
            }
            return list;
        }

        public static DoubanSubject? PickBestSubject(IReadOnlyList<DoubanSubject> items, string title, string year)
        {
            var wanted = VodText.Normalize(title);
            if (wanted.Length == 0) return null;
            var wantedYear = (year ?? "").Trim();
            DoubanSubject? best = null;
            var bestScore = int.MinValue;
            foreach (var item in items)
            {
                var candidate = VodText.Normalize(item.Title);
                if (candidate.Length == 0) continue;
                int score;
                if (candidate == wanted) score = 100;
                else if (candidate.StartsWith(wanted, StringComparison.Ordinal) || wanted.StartsWith(candidate, StringComparison.Ordinal)) score = 60;
                else if (candidate.Contains(wanted, StringComparison.Ordinal) || wanted.Contains(candidate, StringComparison.Ordinal)) score = 30;
                else continue;
                if (wantedYear.Length > 0 && item.Year == wantedYear) score += 10;
                else if (wantedYear.Length > 0 && item.Year.Length > 0 && item.Year != wantedYear) score -= 5;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = item;
                }
            }
            return bestScore >= 30 ? best : null;
        }

        public static DoubanSubject MergeDetailJson(DoubanSubject baseSubject, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return baseSubject;
                var root = doc.RootElement;
                var rating = "";
                if (root.TryGetProperty("rating", out var ratingEl) && ratingEl.ValueKind == JsonValueKind.Object)
                {
                    var average = ReadNumber(ratingEl, "average");
                    if (average > 0) rating = average.ToString("0.0", CultureInfo.InvariantCulture);
                }
                var poster = FirstNonEmpty(ReadString(root, "pic"), ReadString(root, "cover_url"), baseSubject.Poster);
                return new DoubanSubject
                {
                    Id = baseSubject.Id,
                    Title = FirstNonEmpty(ReadString(root, "title"), baseSubject.Title),
                    Year = FirstNonEmpty(ReadString(root, "year"), baseSubject.Year),
                    Type = baseSubject.Type,
                    Poster = poster,
                    Rating = rating,
                    Genres = JoinStrings(root, "genres", " / "),
                    Area = JoinStrings(root, "countries", " / "),
                    Directors = JoinObjectNames(root, "directors"),
                    Actors = JoinObjectNames(root, "actors"),
                    Summary = VodText.Clean(ReadString(root, "intro"))
                };
            }
            catch
            {
                return baseSubject;
            }
        }

        static string JoinStrings(JsonElement root, string property, string separator)
        {
            if (!root.TryGetProperty(property, out var el) || el.ValueKind != JsonValueKind.Array) return "";
            var values = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) values.Add(value!.Trim());
                }
            }
            return string.Join(separator, values);
        }

        static string JoinObjectNames(JsonElement root, string property)
        {
            if (!root.TryGetProperty(property, out var el) || el.ValueKind != JsonValueKind.Array) return "";
            var values = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    var name = ReadString(item, "name");
                    if (name.Length > 0) values.Add(name);
                }
            }
            return string.Join(" / ", values);
        }

        static string ReadString(JsonElement root, string property)
        {
            if (!root.TryGetProperty(property, out var el)) return "";
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString()?.Trim() ?? "",
                JsonValueKind.Number => el.GetRawText(),
                _ => ""
            };
        }

        static double ReadNumber(JsonElement root, string property)
        {
            if (!root.TryGetProperty(property, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var number)) return number;
            if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            return 0;
        }

        static string FirstNonEmpty(params string?[] values)
        {
            foreach (var value in values)
                if (!string.IsNullOrWhiteSpace(value)) return value!.Trim();
            return "";
        }
    }
}
