using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Xml;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Services
{
    public class EpgService
    {
        private HttpClient _http => HttpClientService.Instance.Client;
        private Dictionary<string, List<EpgProgram>> _programs = new Dictionary<string, List<EpgProgram>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _channelNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // Name -> TvgId
        private Dictionary<string, string> _tvgNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // CleanTvgName -> TvgId (新增)
        private ConcurrentDictionary<string, string?> _smartMatchCache = new ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase); // ChannelName -> TvgId (Cache)
        private readonly Dictionary<string, Dictionary<DateTime, List<EpgProgram>>> _programsByHour = new Dictionary<string, Dictionary<DateTime, List<EpgProgram>>>(StringComparer.OrdinalIgnoreCase); // tvgId -> hourBucket -> programs in that hour

        public EpgService()
        {
        }

        public Task LoadEpgAsync(string url) => LoadEpgAsync(new[] { url });

        /// <summary>
        /// True while a guide is being downloaded/parsed. The UI needs it to tell "the guide has not
        /// arrived yet" from "this channel simply has no guide data".
        /// </summary>
        public bool IsLoading { get; private set; }

        public Task LoadEpgAsync(IEnumerable<string> urls) => LoadEpgAsync(urls, null);

        /// <summary>
        /// Loads and merges one or more EPG sources (issue #38). Programmes are merged per channel
        /// id: the first source wins, later sources only add what is still missing.
        /// </summary>
        /// <param name="onProgress">
        /// Called on the loading thread after every source has been merged, and once more when the whole
        /// load is over. The data merged so far is already queryable at that point, so a caller can paint
        /// the first source's programmes instead of waiting for the last one (and the next refresh tick).
        /// </param>
        public async Task LoadEpgAsync(IEnumerable<string> urls, Action? onProgress)
        {
            var sw = Stopwatch.StartNew();
            var list = urls?
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<string>();
            // EPG downloads are plain unauthenticated HTTP requests without an owner context.
            // Skip any guide URL on a protected gateway origin (fail closed, no request/cache read).
            var skippedProtected = list.RemoveAll(u => GatewayPlaybackPolicy.IsProtectedOriginUrl(u));
            if (skippedProtected > 0)
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 已跳过受保护网关节目单 sources={skippedProtected}");
            if (list.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单加载跳过 reason=no-valid-urls");
                return;
            }
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单加载开始 sources={list.Count}");

            // Clear cache on reload
            _smartMatchCache.Clear();

            var mergedPrograms = new Dictionary<string, List<EpgProgram>>(StringComparer.OrdinalIgnoreCase);
            var mergedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var mergedTvgNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int failedSources = 0;

            IsLoading = true;
            try
            {
                foreach (var url in list)
                {
                    var sourceSw = Stopwatch.StartNew();
                    var stage = "download";
                    try
                    {
                        var data = await DownloadEpgDataAsync(url).ConfigureAwait(false);
                        if (data == null || data.Length == 0)
                        {
                            failedSources++;
                            if (data != null)
                                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单来源跳过 url={url} reason=empty-data");
                            else
                                LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单来源跳过 reason=download-failed");
                            continue;
                        }

                        stage = "parse";
                        var parsed = await Task.Run(() => ParseXmlResult(OpenEpgStream(data)));

                        stage = "merge";
                        foreach (var kv in parsed.Programs)
                        {
                            if (!mergedPrograms.TryGetValue(kv.Key, out var target))
                            {
                                target = new List<EpgProgram>();
                                mergedPrograms[kv.Key] = target;
                            }
                            foreach (var prog in kv.Value)
                            {
                                if (seen.Add($"{kv.Key}|{prog.Start:O}|{prog.End:O}|{prog.Title}")) target.Add(prog);
                            }
                        }
                        foreach (var kv in parsed.ChannelNames) mergedNames.TryAdd(kv.Key, kv.Value);
                        foreach (var kv in parsed.TvgNames) mergedTvgNames.TryAdd(kv.Key, kv.Value);

                        var programCount = parsed.Programs.Values.Sum(v => v.Count);
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单来源已合并 url={url} bytes={data.Length} channels={parsed.Programs.Count} programs={programCount} elapsed={sourceSw.ElapsedMilliseconds}ms" + (programCount == 0 ? " reason=no-programmes" : ""));
                    }
                    catch (Exception ex)
                    {
                        failedSources++;
                        LibmpvIptvClient.Diagnostics.Logger.Error($"[EPG] 节目单来源加载失败 url={url} stage={stage} error={ex.GetType().Name} message={ex.Message}");
                    }

                    // Publish source by source: the first guide is usable while the remaining ones are
                    // still downloading, and the next progress call repaints with the fuller data.
                    PublishMerged(mergedPrograms, mergedNames, mergedTvgNames);
                    onProgress?.Invoke();
                }
            }
            finally
            {
                // Always report completion, even when every source failed: the caller uses this to swap
                // "loading" for the real (or placeholder) list.
                IsLoading = false;
                onProgress?.Invoke();
            }

            var totalPrograms = _programs.Values.Sum(v => v.Count);
            LibmpvIptvClient.Diagnostics.Logger.Info($"[EPG] 节目单加载完成 sources={list.Count} channels={_programs.Count} programs={totalPrograms} failedSources={failedSources} elapsed={sw.ElapsedMilliseconds}ms");
        }

        /// <summary>
        /// Publishes everything merged so far. The lists and maps are copied so the UI thread never reads
        /// a collection the loader is still appending to, and the fuzzy-match cache is dropped because
        /// matches computed against the partial guide must not survive as "no guide for this channel".
        /// </summary>
        private void PublishMerged(
            Dictionary<string, List<EpgProgram>> programs,
            Dictionary<string, string> names,
            Dictionary<string, string> tvgNames)
        {
            var snapshot = new Dictionary<string, List<EpgProgram>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in programs)
            {
                var copy = new List<EpgProgram>(kv.Value);
                copy.Sort((a, b) => a.Start.CompareTo(b.Start));
                snapshot[kv.Key] = copy;
            }

            _programs = snapshot;
            _channelNameMap = new Dictionary<string, string>(names, StringComparer.OrdinalIgnoreCase);
            _tvgNameMap = new Dictionary<string, string>(tvgNames, StringComparer.OrdinalIgnoreCase);
            _programsByHour.Clear();
            _smartMatchCache.Clear();
        }

        /// <summary>Downloads an EPG url, reusing the 12 hour temp-file cache.</summary>
        private async Task<byte[]?> DownloadEpgDataAsync(string url)
        {
            // Defense in depth: never download or reuse the temp cache for a protected gateway URL.
            if (GatewayPlaybackPolicy.IsProtectedOriginUrl(url))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单来源跳过 reason=protected-origin");
                return null;
            }
            // 使用 URL 的 Hash 作为缓存文件名的一部分
            var hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(url)));
            var cachePath = Path.Combine(Path.GetTempPath(), $"iptv_epg_{hash}.dat");

            // 简单的缓存策略：文件存在且小于 12 小时则直接使用
            var cacheExists = File.Exists(cachePath);
            var cacheAgeHours = cacheExists ? (DateTime.Now - File.GetLastWriteTime(cachePath)).TotalHours : 0;
            if (cacheExists && cacheAgeHours < 12)
            {
                var cached = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单缓存命中 size={cached.Length} age={cacheAgeHours:F1}h ttl=12h");
                return cached;
            }
            if (cacheExists)
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单缓存过期 age={cacheAgeHours:F1}h ttl=12h");
            else
                LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单缓存未命中");

            var sw = Stopwatch.StartNew();
            LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单下载开始");
            try
            {
                var data = await _http.GetByteArrayAsyncWithRetry(url).ConfigureAwait(false);
                sw.Stop();
                _ = File.WriteAllBytesAsync(cachePath, data);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目单下载完成 bytes={data.Length} elapsed={sw.ElapsedMilliseconds}ms");
                return data;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[EPG] 节目单下载失败 url={url} stage=download error={ex.GetType().Name} message={ex.Message}");
                return null;
            }
        }

        private static Stream OpenEpgStream(byte[] data)
        {
            var ms = new MemoryStream(data);
            if (data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单格式检测 format=gzip");
                return new GZipStream(ms, CompressionMode.Decompress);
            }

            LibmpvIptvClient.Diagnostics.Logger.Debug("[EPG] 节目单格式检测 format=xml");
            return ms;
        }

        private (Dictionary<string, List<EpgProgram>> Programs, Dictionary<string, string> ChannelNames, Dictionary<string, string> TvgNames) ParseXmlResult(Stream stream)
        {
            var newPrograms = new Dictionary<string, List<EpgProgram>>(StringComparer.OrdinalIgnoreCase);
            var newMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var newTvgNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                // 创建命名空间管理器以处理带前缀的节点
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
                using var reader = XmlReader.Create(stream, settings);

                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        // 忽略命名空间，只匹配 LocalName
                        if (reader.LocalName == "channel")
                        {
                            var id = reader.GetAttribute("id");
                            if (!string.IsNullOrEmpty(id))
                            {
                                // Read display-name
                                using var inner = reader.ReadSubtree();
                                while (inner.Read())
                                {
                                    if (inner.NodeType == XmlNodeType.Element && inner.LocalName == "display-name")
                                    {
                                        var name = inner.ReadElementContentAsString();
                                        if (!string.IsNullOrEmpty(name))
                                        {
                                            newMap[name] = id;
                                            // 同时构建清洗后的 tvg-name 映射
                                            var cleanedName = EpgMatcher.CleanName(name);
                                            if (!string.IsNullOrEmpty(cleanedName))
                                            {
                                                newTvgNameMap[cleanedName] = id;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        else if (reader.LocalName == "programme")
                        {
                            var channelId = reader.GetAttribute("channel");
                            if (string.IsNullOrEmpty(channelId)) continue;

                            var prog = new EpgProgram();
                            if (TryParseTime(reader.GetAttribute("start"), out var start)) prog.Start = start;
                            if (TryParseTime(reader.GetAttribute("stop"), out var end)) prog.End = end;

                            // Read inner elements
                            using var inner = reader.ReadSubtree();
                            while (inner.Read())
                            {
                                if (inner.NodeType == XmlNodeType.Element)
                                {
                                    if (inner.LocalName == "title")
                                    {
                                        prog.Title = inner.ReadElementContentAsString();
                                    }
                                    else if (inner.LocalName == "desc")
                                    {
                                        prog.Description = inner.ReadElementContentAsString();
                                    }
                                }
                            }

                            if (!newPrograms.ContainsKey(channelId))
                            {
                                newPrograms[channelId] = new List<EpgProgram>();
                            }
                            newPrograms[channelId].Add(prog);
                        }
                    }
                }
            }
            catch (Exception ex) 
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[EPG] 节目单XML解析失败 stage=parse error={ex.GetType().Name} message={ex.Message}");
            }

            // Sort
            foreach (var kv in newPrograms)
            {
                kv.Value.Sort((a, b) => a.Start.CompareTo(b.Start));
            }

            return (newPrograms, newMap, newTvgNameMap);
        }
        private bool TryParseTime(string? s, out DateTime dt)
        {
            dt = DateTime.MinValue;
            if (string.IsNullOrEmpty(s)) return false;

            // Clean up string
            s = s.Trim();
            
            // Format: yyyyMMddHHmmss zzz or yyyyMMddHHmmss
            // Handle space before timezone
            // Example: 20240226120000 +0800
            
            if (s.Length >= 14)
            {
                var core = s.Substring(0, 14);
                if (DateTime.TryParseExact(core, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                {
                    // Check for timezone suffix
                    if (s.Length > 14)
                    {
                        var suffix = s.Substring(14).Trim();
                        // +0800, +08:00, +08
                        if (suffix.StartsWith("+") || suffix.StartsWith("-"))
                        {
                            try 
                            {
                                // Parse offset manually to be robust
                                var sign = suffix.StartsWith("+") ? 1 : -1;
                                var valStr = suffix.Substring(1).Replace(":", "");
                                if (valStr.Length >= 2 && int.TryParse(valStr.Substring(0, 2), out var hh))
                                {
                                    int mm = 0;
                                    if (valStr.Length >= 4) int.TryParse(valStr.Substring(2, 2), out mm);
                                    var offset = new TimeSpan(hh, mm, 0);
                                    var dto = new DateTimeOffset(local, sign * offset);
                                    dt = dto.LocalDateTime;
                                    return true;
                                }
                            }
                            catch { }
                        }
                    }
                    
                    // Fallback to local time if no timezone or parse failed
                    dt = local;
                    return true;
                }
            }
            return false;
        }

        public List<EpgProgram> GetPrograms(string tvgId, string? tvgName = null, string? channelName = null)
        {
            // 1. tvg-id 精确匹配
            if (!string.IsNullOrEmpty(tvgId) && _programs.TryGetValue(tvgId, out var list)) return list;

            // 2. tvg-id 清洗后再匹配（去除空格、连字符、转小写）
            if (!string.IsNullOrEmpty(tvgId))
            {
                var cleanedId = CleanTvgId(tvgId);
                if (cleanedId != tvgId && _programs.TryGetValue(cleanedId, out list)) return list;
            }

            // 3. tvg-name 清洗后匹配（新增）
            if (!string.IsNullOrEmpty(tvgName))
            {
                var cleanedTvgName = EpgMatcher.CleanName(tvgName);
                if (_tvgNameMap.TryGetValue(cleanedTvgName, out var id))
                {
                    if (_programs.TryGetValue(id, out list)) return list;
                }
            }

            // 4. channelName 清洗后匹配（现有逻辑）
            if (!string.IsNullOrEmpty(channelName) && _channelNameMap.TryGetValue(channelName, out var nameId))
            {
                if (_programs.TryGetValue(nameId, out list)) return list;
            }

            // 5. 智能模糊匹配（兜底）
            if (LibmpvIptvClient.AppSettings.Current.Epg.EnableSmartMatch && !string.IsNullOrEmpty(channelName))
            {
                string? smartId = null;
                bool foundInCache = false;

                // Try get from concurrent cache (lock-free)
                _smartMatchCache.TryGetValue(channelName, out smartId);
                foundInCache = smartId != null || _smartMatchCache.ContainsKey(channelName);

                if (foundInCache)
                {
                    if (smartId != null && _programs.TryGetValue(smartId, out var listCache)) return listCache;
                }
                else
                {
                    // 先获取所有已知的EPG频道名称
                    var allEpgNames = _channelNameMap.Keys;
                    var matchedName = EpgMatcher.Match(channelName, allEpgNames);

                    if (matchedName != null && _channelNameMap.TryGetValue(matchedName, out var idFromMatch))
                    {
                        smartId = idFromMatch;
                        _smartMatchCache[channelName] = smartId; // Thread-safe AddOrUpdate
                        if (_programs.TryGetValue(smartId, out var list3)) return list3;
                    }
                    else
                    {
                        // Cache failed result to avoid re-calculation
                        _smartMatchCache[channelName] = null;
                    }
                }
            }

            return new List<EpgProgram>();
        }

        private string CleanTvgId(string tvgId)
        {
            // tvg-id 清洗：去除空格、连字符、下划线，转小写
            return tvgId.Trim().ToLowerInvariant()
                .Replace(" ", "").Replace("-", "").Replace("_", "");
        }

        public EpgProgram? GetCurrentProgram(string tvgId, string? tvgName = null, string? channelName = null)
        {
            var list = GetPrograms(tvgId, tvgName, channelName);
            if (list.Count == 0 && !string.IsNullOrEmpty(channelName))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 当前节目未匹配 channelName={channelName} tvgId={tvgId} tvgName={tvgName}");
            }
            var now = DateTime.Now;
            // 优化：节目表可能跨越日期，或者节目时间存在时区偏差
            // 1. 直接查找包含当前时间的节目
            var current = list.FirstOrDefault(p => now >= p.Start && now < p.End);
            if (current != null) return current;

            // 2. 如果当前时间刚好在节目间隙（或者误差几分钟），尝试找最近的一个（例如最近 15 分钟内结束的，或者马上开始的）
            // 这里我们采取一个宽松策略：如果没找到正在播放的，但有一个节目结束时间就在刚才（例如 5 分钟内），可能因为时钟误差，仍然显示它
            var recentPast = list.LastOrDefault(p => p.End <= now && (now - p.End).TotalMinutes < 15);
            if (recentPast != null) return recentPast;

            // 3. 如果还是没有，找到下一个即将开始的节目（最多显示2小时内的）
            var nextProgram = list.FirstOrDefault(p => p.Start > now && (p.Start - now).TotalHours <= 2);
            if (nextProgram != null) return nextProgram;

            return null;
        }
        public EpgProgram? GetProgramAt(string tvgId, DateTime timeLocal, string? channelName = null)
        {
            if (!ValidateTimeRange(timeLocal)) return null;
            var list = GetPrograms(tvgId, null, channelName);
            var hit = list.FirstOrDefault(p => timeLocal >= p.Start && timeLocal < p.End);
            if (hit != null) return hit;
            var recent = list.LastOrDefault(p => p.End <= timeLocal && (timeLocal - p.End).TotalMinutes < 15);
            if (recent != null) return recent;
            return null;
        }

        bool ValidateTimeRange(DateTime local)
        {
            try
            {
                if (local.Year < 1980 || local.Year > 2037) return false;
                return true;
            }
            catch { return false; }
        }

        public List<EpgProgram> GetProgramsByHour(string tvgId, DateTime hourLocal, string? channelName = null)
        {
            hourLocal = new DateTime(hourLocal.Year, hourLocal.Month, hourLocal.Day, hourLocal.Hour, 0, 0, hourLocal.Kind);
            if (!_programsByHour.TryGetValue(tvgId ?? "", out var hours))
            {
                hours = new Dictionary<DateTime, List<EpgProgram>>();
                _programsByHour[tvgId ?? ""] = hours;
            }
            if (hours.TryGetValue(hourLocal, out var cached)) return cached;
            var list = GetPrograms(tvgId, channelName);
            var seg = list.Where(p => !(p.End <= hourLocal || p.Start >= hourLocal.AddHours(1))).OrderBy(p => p.Start).ToList();
            hours[hourLocal] = seg;
            return seg;
        }

        public void SeedPrograms(string tvgId, List<EpgProgram> programs, string? channelName = null)
        {
            _programs[tvgId] = programs.OrderBy(p => p.Start).ToList();
            if (!string.IsNullOrWhiteSpace(channelName)) _channelNameMap[channelName] = tvgId;
            _programsByHour.Remove(tvgId);
        }
    }
}
