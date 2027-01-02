using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Per-series intro/outro markers. Marker values are absolute positions in seconds.</summary>
    public sealed class VodSkipEntry
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public int IntroSeconds { get; set; }
        public int OutroSeconds { get; set; }
        public bool Enabled { get; set; }
        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// Small JSON sidecar storing skip markers per normalized drama title. Separate from
    /// user_settings.json, matching VodResumeStore so frequent marker edits never touch settings.
    /// Writes reload and merge under a cross-process file lock so the desktop player and the web
    /// player always see each other's changes.
    /// </summary>
    public sealed class VodSkipStore
    {
        const int MaxEntries = 300;
        static readonly ConcurrentDictionary<string, object> PathGates = new(StringComparer.OrdinalIgnoreCase);

        readonly object _gate;
        readonly string _path;
        List<VodSkipEntry>? _entries;
        DateTime _loadedWriteUtc;
        long _loadedLength = -1;

        /// <summary>Raised after a successful save with the normalized title key.</summary>
        public event Action<string>? Saved;

        public VodSkipStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vod_skip.json"))
        {
        }

        public VodSkipStore(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? "vod_skip.json" : path;
            string full;
            try { full = Path.GetFullPath(_path); } catch { full = _path; }
            _gate = PathGates.GetOrAdd(full, _ => new object());
        }

        public static string KeyFor(string title) => VodText.Normalize(title ?? string.Empty);

        public VodSkipEntry? Find(string title)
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

        public void Save(string key, string title, int introSeconds, int outroSeconds, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 片头片尾设置跳过 title={title} reason=empty-key");
                return;
            }
            string? savedKey = null;
            lock (_gate)
            {
                FileStream? lockStream = null;
                try
                {
                    lockStream = TryAcquireFileLock();
                    var entries = ReloadFromDiskLocked() ?? _entries ?? new List<VodSkipEntry>();
                    entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                    var intro = Math.Max(0, introSeconds);
                    var outro = Math.Max(0, outroSeconds);
                    if (outro > 0 && intro >= outro) outro = 0;
                    if (intro == 0 && outro == 0)
                    {
                        _entries = entries;
                        if (Persist(entries, title)) { RememberFileStampLocked(); savedKey = key; }
                    }
                    else
                    {
                        entries.Insert(0, new VodSkipEntry
                        {
                            Key = key,
                            Title = (title ?? string.Empty).Trim(),
                            IntroSeconds = intro,
                            OutroSeconds = outro,
                            Enabled = enabled && (intro > 0 || outro > 0),
                            UpdatedAt = DateTime.UtcNow.ToString("O"),
                        });
                        if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                        _entries = entries;
                        if (Persist(entries, title)) { RememberFileStampLocked(); savedKey = key; }
                    }
                }
                finally
                {
                    lockStream?.Dispose();
                }
            }
            if (savedKey != null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 片头片尾设置已保存 title={title} key={key} intro={introSeconds}s outro={outroSeconds}s enabled={enabled} action={(introSeconds <= 0 && outroSeconds <= 0 ? "clear" : "save")}");
                try { Saved?.Invoke(savedKey); } catch { }
            }
        }

        List<VodSkipEntry> Entries()
        {
            RefreshIfChangedLocked();
            return _entries ??= new List<VodSkipEntry>();
        }

        void RefreshIfChangedLocked()
        {
            try
            {
                if (!File.Exists(_path))
                {
                    _entries ??= new List<VodSkipEntry>();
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
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 片头片尾文件已加载 path={_path} count={loaded.Count}");
                }
            }
            catch
            {
                _entries ??= new List<VodSkipEntry>();
            }
        }

        List<VodSkipEntry>? ReloadFromDiskLocked()
        {
            if (!File.Exists(_path)) return _entries;
            var loaded = ReadEntriesFromDiskLocked();
            return loaded ?? _entries;
        }

        List<VodSkipEntry>? ReadEntriesFromDiskLocked()
        {
            try
            {
                var json = File.ReadAllText(_path);
                var entries = JsonSerializer.Deserialize<List<VodSkipEntry>>(json) ?? new List<VodSkipEntry>();
                foreach (var e in entries)
                {
                    if (string.IsNullOrEmpty(e.Key)) e.Key = KeyFor(e.Title);
                    if (e.IntroSeconds < 0) e.IntroSeconds = 0;
                    if (e.OutroSeconds < 0) e.OutroSeconds = 0;
                    if (e.OutroSeconds > 0 && e.IntroSeconds >= e.OutroSeconds) e.OutroSeconds = 0;
                    if (e.IntroSeconds == 0 && e.OutroSeconds == 0) e.Enabled = false;
                }
                return entries;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 片头片尾文件读取失败 path={_path} error={ex.Message}");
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
                try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { System.Threading.Thread.Sleep(25); }
                catch { return null; }
            }
            return null;
        }

        bool Persist(List<VodSkipEntry> entries, string? title = null)
        {
            string? temp = null;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, _path, overwrite: true);
                temp = null;
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 片头片尾设置保存失败 title={title} path={_path} error={ex.Message}");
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
