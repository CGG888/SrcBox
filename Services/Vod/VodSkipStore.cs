using System;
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
    /// </summary>
    public sealed class VodSkipStore
    {
        const int MaxEntries = 300;

        readonly object _gate = new object();
        readonly string _path;
        List<VodSkipEntry>? _entries;

        public VodSkipStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vod_skip.json"))
        {
        }

        public VodSkipStore(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? "vod_skip.json" : path;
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
            if (string.IsNullOrWhiteSpace(key)) return;
            lock (_gate)
            {
                var entries = Entries();
                entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                var intro = Math.Max(0, introSeconds);
                var outro = Math.Max(0, outroSeconds);
                if (outro > 0 && intro >= outro) outro = 0;
                if (intro == 0 && outro == 0)
                {
                    Persist(entries);
                    return;
                }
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
                Persist(entries);
            }
        }

        List<VodSkipEntry> Entries()
        {
            if (_entries != null) return _entries;
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    _entries = JsonSerializer.Deserialize<List<VodSkipEntry>>(json) ?? new List<VodSkipEntry>();
                    foreach (var e in _entries)
                    {
                        if (string.IsNullOrEmpty(e.Key)) e.Key = KeyFor(e.Title);
                        if (e.IntroSeconds < 0) e.IntroSeconds = 0;
                        if (e.OutroSeconds < 0) e.OutroSeconds = 0;
                        if (e.OutroSeconds > 0 && e.IntroSeconds >= e.OutroSeconds) e.OutroSeconds = 0;
                        if (e.IntroSeconds == 0 && e.OutroSeconds == 0) e.Enabled = false;
                    }
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] skip store unreadable: {ex.Message}");
            }
            _entries ??= new List<VodSkipEntry>();
            return _entries;
        }

        void Persist(List<VodSkipEntry> entries)
        {
            try
            {
                var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_path, json);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] skip store save failed: {ex.Message}");
            }
        }
    }
}
