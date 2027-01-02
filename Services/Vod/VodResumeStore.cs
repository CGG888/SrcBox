using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// One remembered watch position. Keyed by the normalized title (not by site) so switching to
    /// another collection site keeps both the episode and the minute the user was at.
    /// </summary>
    public sealed class VodResumeEntry
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string SiteId { get; set; } = "";
        public string SiteName { get; set; } = "";
        public string VodId { get; set; } = "";
        public string DetailApiUrl { get; set; } = "";
        public string PosterUrl { get; set; } = "";
        public string Year { get; set; } = "";
        public string TypeName { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string Remarks { get; set; } = "";
        public string Description { get; set; } = "";
        public int LineIndex { get; set; }
        public int EpisodeIndex { get; set; }
        public double Seconds { get; set; }
        public string UpdatedAt { get; set; } = "";

        public DateTime UpdatedUtc =>
            DateTime.TryParse(UpdatedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var value)
                ? value.ToUniversalTime()
                : DateTime.MinValue;
    }

    /// <summary>
    /// Small JSON sidecar with the last watched position per title. Deliberately separate from
    /// user_settings.json: it changes on every play and must never touch the settings save path.
    /// </summary>
    public sealed class VodResumeStore
    {
        const int MaxEntries = 300;

        static readonly ConcurrentDictionary<string, object> PathGates = new(StringComparer.OrdinalIgnoreCase);
        readonly object _gate;
        readonly string _path;
        List<VodResumeEntry>? _entries;
        DateTime _loadedWriteUtc;
        long _loadedLength = -1;

        /// <summary>Raised after a successful save (title key). Web remotes use it to refresh history.</summary>
        public event Action<string>? Saved;

        public VodResumeStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vod_resume.json"))
        {
        }

        public VodResumeStore(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? "vod_resume.json" : path;
            string full;
            try { full = Path.GetFullPath(_path); } catch { full = _path; }
            _gate = PathGates.GetOrAdd(full, _ => new object());
        }

        /// <summary>Cross-site key: titles are the only field every site agrees on.</summary>
        public static string KeyFor(string title) => VodText.Normalize(title ?? string.Empty);

        public VodResumeEntry? Find(string title)
        {
            var key = KeyFor(title);
            if (key.Length == 0) return null;
            lock (_gate)
            {
                foreach (var entry in Entries())
                {
                    if (string.Equals(entry.Key, key, StringComparison.Ordinal)) return entry;
                }
            }
            return null;
        }

        /// <summary>Newest first; used by the dock's history tab.</summary>
        public IReadOnlyList<VodResumeEntry> All()
        {
            lock (_gate)
            {
                return new List<VodResumeEntry>(Entries());
            }
        }

        public void Save(
            string title,
            string siteId,
            string siteName,
            string vodId,
            string detailApiUrl,
            int lineIndex,
            int episodeIndex,
            double seconds,
            string? posterUrl = null,
            string? year = null,
            string? typeName = null,
            string? remarks = null,
            string? description = null,
            string? categoryName = null)
        {
            var key = KeyFor(title);
            if (key.Length == 0) return;

            string? savedKey = null;
            lock (_gate)
            {
                FileStream? lockStream = null;
                try
                {
                    // Cross-process writer lock: a second SrcBox instance (or a short-lived helper)
                    // must not clobber this write with a stale whole-file snapshot.
                    lockStream = TryAcquireFileLock();
                    var entries = ReloadFromDiskLocked() ?? _entries ?? new List<VodResumeEntry>();
                    entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                    entries.Insert(0, new VodResumeEntry
                    {
                        Key = key,
                        Title = (title ?? string.Empty).Trim(),
                        SiteId = siteId ?? string.Empty,
                        SiteName = siteName ?? string.Empty,
                        VodId = vodId ?? string.Empty,
                        DetailApiUrl = detailApiUrl ?? string.Empty,
                        PosterUrl = posterUrl ?? string.Empty,
                        Year = year ?? string.Empty,
                        TypeName = typeName ?? string.Empty,
                        CategoryName = categoryName ?? string.Empty,
                        Remarks = remarks ?? string.Empty,
                        Description = description ?? string.Empty,
                        LineIndex = Math.Max(0, lineIndex),
                        EpisodeIndex = Math.Max(0, episodeIndex),
                        Seconds = Math.Max(0, seconds),
                        UpdatedAt = DateTime.UtcNow.ToString("O")
                    });
                    if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                    _entries = entries;
                    if (Persist(entries, title))
                    {
                        RememberFileStampLocked();
                        savedKey = key;
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 保存观看进度 title={title} site={siteName} siteId={siteId} line={lineIndex} episode={episodeIndex} seconds={seconds:0.0} path={_path}");
                    }
                }
                finally
                {
                    lockStream?.Dispose();
                }
            }
            if (savedKey != null)
            {
                try { Saved?.Invoke(savedKey); } catch { }
            }
        }

        public void Clear(string title)
        {
            var key = KeyFor(title);
            lock (_gate)
            {
                var entries = Entries();
                if (entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal)) == 0) return;
                if (Persist(entries, title))
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 已删除观看进度 title={title} key={key} path={_path}");
            }
        }

        List<VodResumeEntry> Entries()
        {
            lock (_gate)
            {
                RefreshIfChangedLocked();
                return _entries ??= new List<VodResumeEntry>();
            }
        }

        /// <summary>
        /// Re-reads the sidecar when another process or another store instance changed it, so reads
        /// and subsequent writes never operate on a stale in-memory snapshot.
        /// </summary>
        void RefreshIfChangedLocked()
        {
            try
            {
                if (!File.Exists(_path))
                {
                    if (_entries == null) _entries = new List<VodResumeEntry>();
                    return;
                }
                var info = new FileInfo(_path);
                if (_entries != null && info.LastWriteTimeUtc == _loadedWriteUtc && info.Length == _loadedLength) return;
                var loaded = ReadEntriesFromDiskLocked();
                if (loaded != null)
                {
                    _entries = loaded;
                    _loadedWriteUtc = info.LastWriteTimeUtc;
                    _loadedLength = info.Length;
                }
            }
            catch
            {
                _entries ??= new List<VodResumeEntry>();
            }
        }

        List<VodResumeEntry>? ReloadFromDiskLocked()
        {
            if (!File.Exists(_path))
            {
                // File vanished: keep the in-memory list only if we had one, else start empty.
                return _entries;
            }
            var loaded = ReadEntriesFromDiskLocked();
            if (loaded != null) return loaded;
            return _entries;
        }

        List<VodResumeEntry>? ReadEntriesFromDiskLocked()
        {
            try
            {
                var json = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<List<VodResumeEntry>>(json) ?? new List<VodResumeEntry>();
                Normalize(loaded);
                return loaded;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 观看进度文件读取失败 path={_path} error={ex.Message}");
                return null;
            }
        }

        void RememberFileStampLocked()
        {
            try
            {
                if (!File.Exists(_path)) return;
                var info = new FileInfo(_path);
                _loadedWriteUtc = info.LastWriteTimeUtc;
                _loadedLength = info.Length;
            }
            catch { }
        }

        FileStream? TryAcquireFileLock()
        {
            var lockPath = _path + ".lock";
            try
            {
                var dir = Path.GetDirectoryName(lockPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            }
            catch { }
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    System.Threading.Thread.Sleep(25);
                }
                catch
                {
                    return null;
                }
            }
            // Best effort: continue without the cross-process lock rather than lose the save.
            return null;
        }

        /// <summary>
        /// Re-keys entries written by the old site|vodId scheme and drops duplicates that now collapse
        /// onto the same title, so existing watch history survives the switch to title keys.
        /// </summary>
        static void Normalize(List<VodResumeEntry> entries)
        {
            // Files written by older builds are not guaranteed to be newest-first; sort explicitly so
            // the dock's history tab and the dedupe below always agree on which copy is the latest.
            entries.Sort((x, y) => y.UpdatedUtc.CompareTo(x.UpdatedUtc));

            // Entries are newest-first, so the first occurrence of a title wins and the older copies
            // that collapse onto the same key are dropped.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var key = KeyFor(entry.Title);
                if (key.Length == 0 || !seen.Add(key))
                {
                    entries.RemoveAt(i);
                    i--;
                    continue;
                }

                entry.Key = key;
            }
        }

        bool Persist(List<VodResumeEntry> entries, string? title = null)
        {
            string? temp = null;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = false }));
                // Atomic replace keeps a crash mid-write from truncating the only history file.
                File.Move(temp, _path, overwrite: true);
                temp = null;
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 观看进度保存失败 title={title} path={_path} error={ex.Message}");
                return false;
            }
            finally
            {
                if (temp != null)
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }
            }
        }
    }
}
