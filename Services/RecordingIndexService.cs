using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Text.Json;
using System.Runtime.InteropServices;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class RecordingEntry : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        public string Title { get; set; } = "";
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public string Source { get; set; } = "Local"; // Local / Remote
        public string PathOrUrl { get; set; } = "";
        public long SizeBytes { get; set; }
        public string SourceLabel { get; set; } = "";
        public string SizeLabel { get; set; } = "";
        public string FormatLabel { get; set; } = "";
        public string EndLabel { get; set; } = "";
        bool _isPlaying;
        public bool IsPlaying { get => _isPlaying; set { if (_isPlaying != value) { _isPlaying = value; OnPropertyChanged(); } } }
    }
    public class RecordingGroup
    {
        public string Channel { get; set; } = "";
        public List<RecordingEntry> Items { get; set; } = new List<RecordingEntry>();
        public int Count => Items?.Count ?? 0;
    }

    public class RecordingIndexService
    {
        private readonly string? _baseDirectory;
        private readonly string? _directoryTemplate;

        public RecordingIndexService(string? baseDirectory = null, string? directoryTemplate = null)
        {
            _baseDirectory = baseDirectory;
            _directoryTemplate = directoryTemplate;
        }

        public static bool IsSupportedVideoExtension(string? ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return false;
            var e = ext.Trim().TrimStart('.').ToUpperInvariant();
            return e == "TS" || e == "MP4" || e == "MKV" || e == "MOV" || e == "M4V";
        }

        /// <summary>
        /// Recorder partials can end in a playable suffix (for example ".part.ts") because mpv
        /// chooses its muxer from the extension. They are never completed recordings.
        /// </summary>
        public static bool IsPartialRecordingPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var leaf = Path.GetFileName(path!.Trim());
                return leaf.EndsWith(".part.ts", StringComparison.OrdinalIgnoreCase) ||
                       leaf.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool IsSupportedVideoPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var target = path!;
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    target = uri.AbsolutePath;
                return !IsPartialRecordingPath(target) &&
                       IsSupportedVideoExtension(Path.GetExtension(target));
            }
            catch { return false; }
        }

        public static string ChannelKeyFromPath(string? fullPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(fullPath)) return "";
                var p = fullPath!.Trim();
                if (Uri.TryCreate(p, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    p = uri.AbsolutePath;
                p = p.Replace('\\', '/').TrimEnd('/');
                var end = p.LastIndexOf('/');
                if (end <= 0) return "";
                var start = p.LastIndexOf('/', end - 1);
                var leaf = Uri.UnescapeDataString(p.Substring(start + 1, end - start - 1)).Trim();
                if (string.IsNullOrWhiteSpace(leaf)) return "";
                return leaf;
            }
            catch { }
            return "";
        }

        public static string ResolveLocalScanRoot(string? baseDirectory = null, string? directoryTemplate = null)
        {
            var root = string.IsNullOrWhiteSpace(baseDirectory)
                ? System.AppDomain.CurrentDomain.BaseDirectory
                : baseDirectory!;
            var cfg = directoryTemplate ?? LibmpvIptvClient.AppSettings.Current?.RecordingLocalDir ?? "recordings/{channel}";
            // Placeholders are variable path segments. Everything before the first one is the
            // common scan root; taking the separator (not the prefix) also handles names like
            // recordings/prefix_{channel} and layouts with literal folders after {channel}.
            var placeholder = cfg.IndexOf('{');
            string scanBase;
            if (placeholder >= 0)
            {
                var separator = placeholder > 0 ? cfg.LastIndexOfAny(new[] { '\\', '/' }, placeholder - 1) : -1;
                scanBase = separator >= 0 ? cfg.Substring(0, separator) : ".";
            }
            else
            {
                scanBase = cfg.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            if (string.IsNullOrWhiteSpace(scanBase)) scanBase = ".";
            return Path.GetFullPath(Path.IsPathRooted(scanBase) ? scanBase : Path.Combine(root, scanBase));
        }

        private string LocalScanRoot() => ResolveLocalScanRoot(_baseDirectory, _directoryTemplate);

        private List<RecordingGroup> ScanLocalGroups()
        {
            var groups = new Dictionary<string, RecordingGroup>(StringComparer.OrdinalIgnoreCase);
            var recRoot = LocalScanRoot();
            if (!Directory.Exists(recRoot))
            {
                try { Logger.Debug($"[Recording] 本地录制扫描根不存在 root={recRoot}"); } catch { }
                return new List<RecordingGroup>();
            }
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(recRoot, "*.*", SearchOption.AllDirectories); }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 枚举本地录制目录失败 root={recRoot} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return new List<RecordingGroup>();
            }
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f).Trim('.');
                if (!IsSupportedVideoExtension(ext)) continue;
                if (IsPartialRecordingPath(f)) continue;
                var parent = Path.GetDirectoryName(f);
                var channel = string.IsNullOrWhiteSpace(parent) ? "" : Path.GetFileName(parent);
                if (string.IsNullOrWhiteSpace(channel)) channel = "unknown";
                if (!groups.TryGetValue(channel, out var group))
                {
                    group = new RecordingGroup { Channel = channel };
                    groups[channel] = group;
                }
                FileInfo fi;
                try { fi = new FileInfo(f); } catch { continue; }
                var name = Path.GetFileNameWithoutExtension(f);
                var start = ParseStart(name);
                var item = new RecordingEntry
                {
                    Title = "",
                    StartTime = start,
                    Source = "Local",
                    PathOrUrl = f,
                    SizeBytes = fi.Length
                };
                try { item.SourceLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Access_Local", "本地存取"); } catch { item.SourceLabel = "本地存取"; }
                TryLoadMeta(f, item);
                if (string.IsNullOrWhiteSpace(item.Title)) item.Title = name;
                FillLabels(item, ext.ToUpperInvariant());
                group.Items.Add(item);
            }
            foreach (var g in groups.Values)
                g.Items = g.Items.OrderByDescending(x => x.StartTime ?? DateTime.MinValue).ToList();
            try { Logger.Debug($"[Recording] 本地录制扫描完成 root={recRoot} groups={groups.Count} entries={groups.Values.Sum(g => g.Items.Count)}"); } catch { }
            return groups.Values.OrderBy(x => x.Channel, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public async Task<List<RecordingEntry>> GetForChannelAsync(string channelIdOrName, Func<DateTime?, (string? title, TimeSpan?)>? resolver = null)
        {
            var list = new List<RecordingEntry>();
            try
            {
                // Use the same configurable, recursive scan as the grouped view so channel refreshes
                // cannot silently drop recordings stored outside ./recordings/{channel}.
                var safeChannel = San(channelIdOrName);
                var localGroup = ScanLocalGroups().FirstOrDefault(g =>
                    string.Equals(g.Channel, channelIdOrName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.Channel, safeChannel, StringComparison.OrdinalIgnoreCase));
                if (localGroup != null)
                {
                    foreach (var item in localGroup.Items)
                    {
                        if (resolver != null && string.Equals(item.Title, Path.GetFileNameWithoutExtension(item.PathOrUrl), StringComparison.Ordinal))
                        {
                            try
                            {
                                var tup = resolver(item.StartTime);
                                if (!string.IsNullOrWhiteSpace(tup.Item1)) item.Title = tup.Item1!;
                            }
                            catch { }
                        }
                        list.Add(item);
                    }
                }
                try { Logger.Debug($"[Recording] 本地录制列表 channel={channelIdOrName} count={localGroup?.Items.Count ?? 0}"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 读取本地录制列表失败 channel={channelIdOrName} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            try
            {
                // Remote: WebDAV /recordings/{channel}/ depth=1 PROPFIND; fallback to /recordings/ depth=2
                var wd = LibmpvIptvClient.AppSettings.Current?.WebDav;
                if (wd != null && wd.Enabled && !string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    var cli = new LibmpvIptvClient.Services.WebDavClient(wd);
                    var recBase = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/');
                    var chanSan = San(channelIdOrName);
                    // 1st try: /recordings/{channel}/ depth=1
                    var url1 = cli.Combine(recBase + "/" + chanSan + "/");
                    try { Logger.Debug($"[Recording] 开始查询远程录制 channel={channelIdOrName} url={url1} depth=1"); } catch { }
                    var props1 = await cli.ListWithPropsAsync(url1, 1);
                    var hrefs = new List<string>();
                    int remoteCount = 0, videoCount = 0, withMetaCount = 0;
                    if (props1 != null && props1.Count > 0)
                    {
                        hrefs = props1.Select(p => p.href).ToList();
                    }
                    // 不再做根目录 depth=2 的全量回退，以减少无谓扫描
                    foreach (var href in hrefs)
                    {
                        var finalHref = href;
                        try { if (!href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) finalHref = cli.Combine(href); } catch { }
                        var baseName = "";
                        try
                        {
                            baseName = Path.GetFileName(new Uri(finalHref, UriKind.RelativeOrAbsolute).IsAbsoluteUri ? new Uri(finalHref).AbsolutePath : finalHref);
                        }
                        catch
                        {
                            baseName = Path.GetFileName(finalHref);
                        }
                        var titleNoExt = Path.GetFileNameWithoutExtension(baseName);
                        var r = new RecordingEntry
                        {
                            Title = titleNoExt,
                            Source = "Remote",
                            PathOrUrl = finalHref,
                            SizeBytes = 0
                        };
                        var ext = Path.GetExtension(baseName).Trim('.').ToUpperInvariant();
                        // 尝试从文件名解析开始时间，便于与本地条目按文件名/时间一致聚合
                        try { r.StartTime = ParseStart(titleNoExt); } catch { }
                        if (!IsSupportedVideoExtension(ext) || IsPartialRecordingPath(baseName)) continue;
                        videoCount++;
                        try
                        {
                            var head = await cli.HeadAsync(finalHref); // 利用缓存避免重复请求
                            if (head.ok && head.size > 0) r.SizeBytes = head.size;
                            if (head.ok && head.lastmod.HasValue) r.EndTime = head.lastmod.Value.ToLocalTime();
                            if (r.SizeBytes > 0 || r.EndTime.HasValue) withMetaCount++;
                        }
                        catch { }
                             try { r.SourceLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Access_Remote", "网络存取"); } catch { r.SourceLabel = "网络存取"; }
                        if (resolver != null)
                        {
                            try
                            {
                                var tup = resolver(r.StartTime);
                                if (!string.IsNullOrWhiteSpace(tup.Item1)) r.Title = tup.Item1!;
                            }
                            catch { }
                        }
                        FillLabels(r, ext);
                        list.Add(r);
                    }
                    try
                    {
                        Logger.Debug($"[Recording] 远程录制列表 channel={channelIdOrName} url={url1} total={hrefs.Count} video={videoCount} withMeta={withMetaCount} merged={list.Count}");
                    }
                    catch { }
                    if (props1 == null || props1.Count == 0)
                        try { Logger.Debug($"[Recording] 远程录制列表为空 channel={channelIdOrName} url={url1}"); } catch { }
                }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 读取远程录制列表失败 channel={channelIdOrName} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            try
            {
                var merged = new List<RecordingEntry>();
                var grouped = list.GroupBy(e => KeyOf(e));
                foreach (var g in grouped)
                {
                    var local = g.FirstOrDefault(e => string.Equals(e.Source, "Local", StringComparison.OrdinalIgnoreCase));
                    var remote = g.FirstOrDefault(e => string.Equals(e.Source, "Remote", StringComparison.OrdinalIgnoreCase));
                    if (local != null && remote != null)
                    {
                        try { local.SourceLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Access_Mixed", "网络/本地"); } catch { local.SourceLabel = "网络/本地"; }
                        if (local.EndTime == null && remote.EndTime != null) local.EndTime = remote.EndTime;
                        if (local.SizeBytes == 0 && remote.SizeBytes > 0) local.SizeBytes = remote.SizeBytes;
                        merged.Add(local);
                    }
                    else if (local != null)
                    {
                        try { local.SourceLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Access_Local", "本地存取"); } catch { local.SourceLabel = "本地存取"; }
                        merged.Add(local);
                    }
                    else if (remote != null)
                    {
                        try { remote.SourceLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Access_Remote", "网络存取"); } catch { remote.SourceLabel = "网络存取"; }
                        merged.Add(remote);
                    }
                }
                list = merged;
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 合并本地与远程录制失败 channel={channelIdOrName} count={list.Count} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            return list.OrderByDescending(e => e.StartTime ?? DateTime.MinValue).ThenByDescending(e => e.SizeBytes).ToList();
        }
        public Task<List<RecordingGroup>> GetAllLocalGroupedAsync(Func<string, DateTime?, string?>? titleResolver = null, Func<string, DateTime?, TimeSpan?>? durationResolver = null)
        {
            try
            {
                var groups = ScanLocalGroups();
                foreach (var group in groups)
                {
                    foreach (var item in group.Items)
                    {
                        // Resolver titles fill only entries that did not carry a recorded title.
                        if (titleResolver != null && string.Equals(item.Title, Path.GetFileNameWithoutExtension(item.PathOrUrl), StringComparison.Ordinal))
                        {
                            try
                            {
                                var title = titleResolver(group.Channel, item.StartTime);
                                if (!string.IsNullOrWhiteSpace(title)) item.Title = title!;
                            }
                            catch { }
                        }
                    }
                }
                return Task.FromResult(groups);
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 读取本地录制分组失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return Task.FromResult(new List<RecordingGroup>());
            }
        }
        DateTime? ParseStart(string name)
        {
            // Expect yyyyMMdd_HHmmss in filename
            try
            {
                var m = Regex.Match(name, @"(?<d>\d{8})_(?<t>\d{6})");
                if (m.Success)
                {
                    var ds = m.Groups["d"].Value;
                    var ts = m.Groups["t"].Value;
                    return DateTime.ParseExact(ds + ts, "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }
        bool TryLoadMeta(string filePath, RecordingEntry item)
        {
            try
            {
                // 优先从 NTFS ADS 读取；不支持时回退旁路 .json
                string? json = null;
                try
                {
                    var adsPath = filePath + ":srcbox-meta";
                    using var ads = new FileStream(adsPath, FileMode.Open, FileAccess.Read);
                    using var sr = new StreamReader(ads);
                    json = sr.ReadToEnd();
                }
                catch
                {
                    var jf = Path.ChangeExtension(filePath, ".json");
                    if (File.Exists(jf)) json = File.ReadAllText(jf);
                }
                if (string.IsNullOrWhiteSpace(json)) return false;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var hasMetaTitle = false;
                if (root.TryGetProperty("start_utc", out var st) && st.ValueKind == JsonValueKind.String)
                {
                    if (DateTime.TryParse(st.GetString(), out var dt)) item.StartTime = dt.ToLocalTime();
                }
                if (root.TryGetProperty("end_utc", out var et) && et.ValueKind == JsonValueKind.String)
                {
                    if (DateTime.TryParse(et.GetString(), out var edt)) item.EndTime = edt.ToLocalTime();
                }
                if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    var s = t.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        item.Title = s!;
                        hasMetaTitle = true;
                    }
                }
                return hasMetaTitle;
            }
            catch (Exception ex)
            {
                try { Logger.Debug($"[Recording] 读取录制元数据失败，回退文件名标题 file={filePath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            return false;
        }

        void FillLabels(RecordingEntry item, string ext)
        {
            item.SizeLabel = HumanSize(item.SizeBytes);
            item.FormatLabel = string.IsNullOrWhiteSpace(ext) ? "" : ext;
            if (item.EndTime.HasValue) item.EndLabel = item.EndTime.Value.ToString("yyyy-MM-dd HH:mm");
        }
        string KeyOf(RecordingEntry e)
        {
            try
            {
                if (string.Equals(e.Source, "Remote", StringComparison.OrdinalIgnoreCase))
                {
                    var nm = Path.GetFileName(new Uri(e.PathOrUrl, UriKind.RelativeOrAbsolute).IsAbsoluteUri ? new Uri(e.PathOrUrl).AbsolutePath : e.PathOrUrl);
                    return Path.GetFileNameWithoutExtension(nm).ToLowerInvariant();
                }
                else
                {
                    return Path.GetFileNameWithoutExtension(e.PathOrUrl).ToLowerInvariant();
                }
            }
            catch
            {
                return (e.Title ?? "").ToLowerInvariant();
            }
        }
        string HumanSize(long bytes)
        {
            try
            {
                string[] units = { "B", "KB", "MB", "GB" };
                double v = bytes;
                int i = 0;
                while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
                return $"{v:0.##} {units[i]}";
            }
            catch { return $"{bytes} B"; }
        }
        // ListRemoteAsync no longer used; replaced by WebDavClient.ListAsync

        string San(string s)
        {
            return (s ?? "").Replace(":", "_").Replace("/", "_").Replace("\\", "_");
        }
    }
}
