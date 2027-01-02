using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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
        public int Rank { get; init; }
    }

    public interface IDoubanClient
    {
        Task<DoubanSubject?> LookupAsync(
            VodSettings settings,
            string title,
            string year,
            int timeoutSeconds,
            CancellationToken cancellationToken);

        Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(
            VodSettings settings,
            int start,
            int count,
            int timeoutSeconds,
            CancellationToken cancellationToken);

        /// <summary>Loads one page of any Douban subject collection from <see cref="DoubanRankingCatalog"/>.</summary>
        Task<IReadOnlyList<DoubanSubject>> LoadRankingAsync(
            VodSettings settings,
            string rankingId,
            int start,
            int count,
            int timeoutSeconds,
            CancellationToken cancellationToken)
            => LoadTop250Async(settings, start, count, timeoutSeconds, cancellationToken);
    }

    /// <summary>
    /// Looks up a title on Douban through the mobile rexxar API. Search already carries rating and
    /// poster; the detail call adds genres/credits. Every failure returns null so the source site's
    /// data always remains the fallback.
    /// </summary>
    public sealed class DoubanClient : IDoubanClient
    {
        const string SearchUrl = "https://m.douban.com/rexxar/api/v2/search?q={0}&type={1}";
        const string DetailUrl = "https://m.douban.com/rexxar/api/v2/subject/{0}";
        const string RankingUrl = "https://m.douban.com/rexxar/api/v2/subject_collection/{0}/items?start={1}&count={2}";
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/121.0.0.0 Safari/537.36";
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
        /// <summary>Ranking lists are static for hours; a five-minute page cache removes repeat Douban round trips.</summary>
        static readonly TimeSpan RankingCacheTtl = TimeSpan.FromMinutes(5);
        const int MaxRankingCacheEntries = 64;
        static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.Ordinal);
        static readonly ConcurrentDictionary<string, RankingCacheEntry> RankingCache = new(StringComparer.Ordinal);

        sealed class RankingCacheEntry
        {
            public IReadOnlyList<DoubanSubject> Items { get; init; } = Array.Empty<DoubanSubject>();
            public DateTime ExpiresUtc { get; init; }
        }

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
            var key = BuildCacheKey(settings, normalized, year);
            if (Cache.TryGetValue(key, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣查询命中缓存 title={title} year={year} subjectId={cached.Subject?.Id} hasResult={cached.Subject != null}");
                return cached.Subject;
            }

            var timeout = Math.Clamp(timeoutSeconds <= 0 ? 8 : timeoutSeconds, 3, 15);
            var watch = Stopwatch.StartNew();
            try
            {
                var query = Uri.EscapeDataString(title.Trim());
                var jsonMovie = GetJsonAsync(
                    settings,
                    string.Format(CultureInfo.InvariantCulture, SearchUrl, query, "movie"),
                    timeout,
                    cancellationToken);
                var jsonTv = GetJsonAsync(
                    settings,
                    string.Format(CultureInfo.InvariantCulture, SearchUrl, query, "tv"),
                    timeout,
                    cancellationToken);
                var results = await Task.WhenAll(jsonMovie, jsonTv).ConfigureAwait(false);

                // A network failure must not be cached as "no such title": the site may simply be
                // temporarily unreachable or rate-limited.
                if (results[0] == null && results[1] == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣搜索无响应 title={title} year={year} timeout={timeout}s elapsed={watch.ElapsedMilliseconds}ms");
                    return null;
                }

                var candidates = new List<DoubanSubject>();
                foreach (var json in results)
                {
                    if (string.IsNullOrWhiteSpace(json)) continue;
                    candidates.AddRange(ParseSearchJson(json!));
                }
                var deduped = candidates
                    .GroupBy(item => item.Id, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToList();
                var best = PickBestSubject(deduped, title, year);
                if (best == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣未匹配到条目 title={title} year={year} candidates={deduped.Count} elapsed={watch.ElapsedMilliseconds}ms");
                    return CacheStore(key, null);
                }

                var subject = best;
                try
                {
                    var detailUrl = string.Format(CultureInfo.InvariantCulture, DetailUrl, Uri.EscapeDataString(subject.Id));
                    var detailJson = await GetJsonAsync(settings, detailUrl, timeout, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(detailJson))
                        subject = MergeDetailJson(subject, detailJson!);
                    else
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣详情无响应，保留搜索数据 title={title} subjectId={subject.Id} detailUrl={detailUrl}");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Suggest data alone is still useful (poster/year/type).
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣详情加载失败，保留搜索数据 title={title} subjectId={subject.Id} error={ex.Message}");
                }

                var stored = CacheStore(key, subject);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣查询完成 title={title} year={year} subjectId={stored?.Id} matchedTitle={stored?.Title} rating={stored?.Rating} elapsed={watch.ElapsedMilliseconds}ms");
                return stored;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣查询异常 title={title} year={year} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                return null;
            }
        }

        public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(
            VodSettings settings,
            int start,
            int count,
            int timeoutSeconds,
            CancellationToken cancellationToken)
            => LoadRankingAsync(settings, DoubanRankingCatalog.Top250Key, start, count, timeoutSeconds, cancellationToken);

        public async Task<IReadOnlyList<DoubanSubject>> LoadRankingAsync(
            VodSettings settings,
            string rankingId,
            int start,
            int count,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            var list = new List<DoubanSubject>();
            var ranking = DoubanRankingCatalog.Find(rankingId);
            if (ranking == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣榜单加载跳过 id={rankingId} reason=unknown-ranking");
                return list;
            }
            var timeout = Math.Clamp(timeoutSeconds <= 0 ? 8 : timeoutSeconds, 3, 15);
            var total = Math.Clamp(count, 1, 200);
            var startIndex = Math.Max(0, start);
            var cacheKey = "rank|" + ranking.Key + "|" + startIndex + "|" + total + "|" + ProxySignature(settings);
            if (RankingCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣榜单命中缓存 id={ranking.Key} start={startIndex} count={total} items={cached.Items.Count}");
                return new List<DoubanSubject>(cached.Items);
            }

            var watch = Stopwatch.StartNew();
            try
            {
                // The Douban collection endpoint caps one request at 50 items, so larger configured
                // page sizes are filled with consecutive chunks. Chunks are fetched in parallel
                // instead of sequentially to keep page sizes above 50 responsive.
                var chunks = new List<(int Offset, int Count)>();
                for (var offset = 0; offset < total; offset += 50)
                    chunks.Add((offset, Math.Min(50, total - offset)));
                var tasks = chunks
                    .Select(chunk => FetchRankingChunkAsync(settings, ranking, startIndex + chunk.Offset, chunk.Count, timeout, cancellationToken))
                    .ToList();
                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                foreach (var pageItems in results)
                {
                    if (pageItems == null || pageItems.Count == 0)
                    {
                        if (list.Count == 0) break;
                        continue;
                    }
                    list.AddRange(pageItems);
                    if (list.Count >= total) break;
                }
                if (list.Count > total) list.RemoveRange(total, list.Count - total);
                if (list.Count > 0)
                {
                    if (RankingCache.Count >= MaxRankingCacheEntries)
                    {
                        foreach (var pair in RankingCache)
                            if (pair.Value.ExpiresUtc <= DateTime.UtcNow) RankingCache.TryRemove(pair.Key, out _);
                        if (RankingCache.Count >= MaxRankingCacheEntries)
                            foreach (var pair in RankingCache.OrderBy(p => p.Value.ExpiresUtc).Take(MaxRankingCacheEntries / 4).ToList())
                                RankingCache.TryRemove(pair.Key, out _);
                    }
                    RankingCache[cacheKey] = new RankingCacheEntry
                    {
                        Items = list.ToList(),
                        ExpiresUtc = DateTime.UtcNow + RankingCacheTtl
                    };
                }
                if (list.Count > 0)
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 豆瓣榜单加载完成 id={ranking.Key} name={ranking.FallbackName} start={startIndex} requested={total} items={list.Count} elapsed={watch.ElapsedMilliseconds}ms");
                else
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣榜单加载无结果 id={ranking.Key} start={startIndex} requested={total} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Best effort: the caller shows an empty/error state.
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣榜单加载失败 id={ranking.Key} start={startIndex} requested={total} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            return list;
        }

        async Task<List<DoubanSubject>> FetchRankingChunkAsync(
            VodSettings settings,
            DoubanRankingDefinition ranking,
            int start,
            int count,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            var url = string.Format(
                CultureInfo.InvariantCulture,
                RankingUrl,
                ranking.Slug,
                Math.Max(0, start),
                count);
            var json = await GetJsonAsync(settings, url, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣榜单分片无响应 id={ranking.Key} url={url} start={start} count={count}");
                return new List<DoubanSubject>();
            }
            var parsed = ParseRankingJson(json!).ToList();
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣榜单分片完成 id={ranking.Key} url={url} start={start} count={count} items={parsed.Count}");
            return parsed;
        }

        /// <summary>Drops cached lookups, e.g. after the Douban proxy settings changed or a manual refresh.</summary>
        public static void ClearCache()
        {
            Cache.Clear();
            RankingCache.Clear();
            LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 豆瓣缓存已清空 action=clear-cache");
        }

        static string ProxySignature(VodSettings settings)
        {
            var proxy = (settings?.DoubanDataProxy ?? DoubanDataProxy.Direct).ToString();
            if (settings?.DoubanDataProxy == DoubanDataProxy.Custom)
                proxy += ":" + (settings.DoubanDataProxyUrl ?? string.Empty);
            return proxy;
        }

        static string BuildCacheKey(VodSettings settings, string normalizedTitle, string year)
        {
            var normalizedYear = (year ?? string.Empty).Trim();
            return normalizedTitle + "|" + normalizedYear + "|" + ProxySignature(settings);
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
            var referer = Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && string.Equals(uri.Host, "m.douban.com", StringComparison.OrdinalIgnoreCase)
                    ? "https://m.douban.com/"
                    : "https://movie.douban.com/";
            foreach (var candidate in candidates)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣接口请求 url={candidate} timeout={timeoutSeconds}s referer={referer}");
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, candidate);
                    request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    request.Headers.TryAddWithoutValidation("Referer", referer);
                    request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                    using var response = await VodHttpClient.Instance
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣接口请求失败 url={candidate} status={(int)response.StatusCode}");
                        continue;
                    }
                    var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣接口请求成功 url={candidate} bytes={json.Length}");
                    return json;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Try the direct URL or next candidate.
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣接口请求异常 url={candidate} error={ex.Message}");
                }
            }
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣接口请求全部失败 url={url} candidates={candidates.Length}");
            return null;
        }

        /// <summary>Parses <c>/rexxar/api/v2/search</c>: <c>subjects.items[].target</c>.</summary>
        public static IReadOnlyList<DoubanSubject> ParseSearchJson(string json)
        {
            var list = new List<DoubanSubject>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
                if (!doc.RootElement.TryGetProperty("subjects", out var subjects)
                    || subjects.ValueKind != JsonValueKind.Object
                    || !subjects.TryGetProperty("items", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                    return list;
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var target = item.TryGetProperty("target", out var targetEl) && targetEl.ValueKind == JsonValueKind.Object
                        ? targetEl
                        : item;
                    var id = ReadString(target, "id");
                    var title = ReadString(target, "title");
                    if (id.Length == 0 || title.Length == 0) continue;
                    list.Add(ParseSubjectObject(target, id, title));
                }
            }
            catch
            {
            }
            return list;
        }

        /// <summary>Parses the Douban Top 250 collection response (<c>subject_collection_items</c>).</summary>
        public static IReadOnlyList<DoubanSubject> ParseTop250Json(string json) => ParseRankingJson(json);

        /// <summary>Parses any Douban subject collection response (<c>subject_collection_items</c>).</summary>
        public static IReadOnlyList<DoubanSubject> ParseRankingJson(string json)
        {
            var list = new List<DoubanSubject>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
                if (!doc.RootElement.TryGetProperty("subject_collection_items", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                    return list;
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var id = ReadString(item, "id");
                    var title = ReadString(item, "title");
                    if (id.Length == 0 || title.Length == 0) continue;
                    list.Add(ParseSubjectObject(item, id, title));
                }
            }
            catch
            {
            }
            return list;
        }

        static DoubanSubject ParseSubjectObject(JsonElement element, string id, string title)
        {
            var subtitle = ReadString(element, "card_subtitle");
            var year = ReadString(element, "year");
            if (year.Length == 0) year = ExtractYearFromSubtitle(subtitle);
            var type = ReadString(element, "type");
            if (type.Length == 0)
            {
                // Search results sometimes report the type only in the card subtitle.
                if (subtitle.Contains("电视剧", StringComparison.Ordinal)) type = "tv";
                else if (subtitle.Contains("电影", StringComparison.Ordinal)) type = "movie";
            }
            var genres = ReadGenresFromSubtitle(subtitle);
            return new DoubanSubject
            {
                Id = id,
                Title = title,
                Year = year,
                Type = type,
                Poster = ReadPoster(element),
                Rating = ReadRating(element),
                Genres = genres,
                Area = ReadAreaFromSubtitle(subtitle),
                Rank = ReadInt(element, "rank")
            };
        }

        static string ExtractYearFromSubtitle(string subtitle)
        {
            if (string.IsNullOrWhiteSpace(subtitle)) return "";
            foreach (var part in subtitle.Split('/'))
            {
                var text = part.Trim();
                if (text.Length >= 4
                    && int.TryParse(text.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                    && year >= 1900 && year <= 2100)
                    return year.ToString(CultureInfo.InvariantCulture);
            }
            return "";
        }

        /// <summary>Card subtitle shape: "1994 / 美国 / 剧情 犯罪 / 导演 / 演员".</summary>
        static string ReadAreaFromSubtitle(string subtitle)
        {
            if (string.IsNullOrWhiteSpace(subtitle)) return "";
            var parts = subtitle.Split('/')
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();
            if (parts.Length < 2) return "";
            var index = 0;
            if (parts[index].Length == 4
                && int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                && year >= 1900 && year <= 2100)
            {
                index++;
            }
            if (index >= parts.Length - 1) return "";
            var text = parts[index];
            return text.Any(char.IsDigit) ? "" : text;
        }

        static string ReadGenresFromSubtitle(string subtitle)
        {
            if (string.IsNullOrWhiteSpace(subtitle)) return "";
            var parts = subtitle.Split('/')
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();
            if (parts.Length < 2) return "";
            var index = 0;
            // Some search payloads omit the leading year ("中国大陆 / 剧情 犯罪 / 导演 / 演员"),
            // while Top 250 rows keep it ("1994 / 美国 / 剧情 犯罪 / 导演 / 演员").
            if (parts[index].Length == 4
                && int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                && year >= 1900 && year <= 2100)
            {
                index++;
            }
            // The token after the optional year is the country/region, followed by genres.
            if (index < parts.Length && parts.Length - index >= 3) index++;
            if (index >= parts.Length) return "";
            var text = parts[index];
            if (text.Length == 0 || text.Any(char.IsDigit)) return "";
            return text;
        }

        static string ReadRating(JsonElement element)
        {
            if (!element.TryGetProperty("rating", out var rating)) return "";
            if (rating.ValueKind == JsonValueKind.Object)
            {
                var value = ReadNumber(rating, "value");
                if (value <= 0) value = ReadNumber(rating, "average");
                return value > 0 ? value.ToString("0.0", CultureInfo.InvariantCulture) : "";
            }
            if (rating.ValueKind == JsonValueKind.Number && rating.TryGetDouble(out var direct) && direct > 0)
                return direct.ToString("0.0", CultureInfo.InvariantCulture);
            return "";
        }

        static string ReadPoster(JsonElement element)
        {
            var cover = ReadString(element, "cover_url");
            if (cover.Length > 0) return cover;
            var pic = ReadString(element, "pic");
            if (pic.Length > 0) return pic;
            if (element.TryGetProperty("pic", out var picEl) && picEl.ValueKind == JsonValueKind.Object)
            {
                var large = ReadString(picEl, "large");
                if (large.Length > 0) return large;
                var normal = ReadString(picEl, "normal");
                if (normal.Length > 0) return normal;
            }
            if (element.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object)
            {
                var large = ReadString(images, "large");
                if (large.Length > 0) return large;
            }
            return "";
        }

        static int ReadInt(JsonElement root, string property)
        {
            if (!root.TryGetProperty(property, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var number)) return number;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            return 0;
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
                var rating = ReadRating(root);
                if (rating.Length == 0) rating = baseSubject.Rating;
                var poster = FirstNonEmpty(ReadPoster(root), baseSubject.Poster);
                return new DoubanSubject
                {
                    Id = baseSubject.Id,
                    Title = FirstNonEmpty(ReadString(root, "title"), baseSubject.Title),
                    Year = FirstNonEmpty(ReadString(root, "year"), baseSubject.Year),
                    Type = FirstNonEmpty(baseSubject.Type, ReadString(root, "type")),
                    Poster = poster,
                    Rating = rating,
                    Genres = FirstNonEmpty(JoinStrings(root, "genres", " / "), baseSubject.Genres),
                    Area = FirstNonEmpty(JoinStrings(root, "countries", " / "), baseSubject.Area),
                    Directors = FirstNonEmpty(JoinObjectNames(root, "directors"), baseSubject.Directors),
                    Actors = FirstNonEmpty(JoinObjectNames(root, "actors"), baseSubject.Actors),
                    Summary = FirstNonEmpty(VodText.Clean(ReadString(root, "intro")), baseSubject.Summary),
                    Rank = baseSubject.Rank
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
