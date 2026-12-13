using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>One remembered "watched until episode N" entry, keyed by site + title id.</summary>
    public sealed class VodResumeEntry
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public int LineIndex { get; set; }
        public int EpisodeIndex { get; set; }
        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// Small JSON sidecar with the last watched episode per title. Deliberately separate from
    /// user_settings.json: it changes on every play and must never touch the settings save path.
    /// </summary>
    public sealed class VodResumeStore
    {
        const int MaxEntries = 300;

        readonly object _gate = new object();
        readonly string _path;
        List<VodResumeEntry>? _entries;

        public VodResumeStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vod_resume.json"))
        {
        }

        public VodResumeStore(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? "vod_resume.json" : path;
        }

        public static string KeyFor(string siteId, string vodId) => (siteId ?? "") + "|" + (vodId ?? "");

        public VodResumeEntry? Find(string siteId, string vodId)
        {
            var key = KeyFor(siteId, vodId);
            lock (_gate)
            {
                foreach (var entry in Entries())
                {
                    if (string.Equals(entry.Key, key, StringComparison.Ordinal)) return entry;
                }
            }
            return null;
        }

        public void Save(string siteId, string vodId, string title, int lineIndex, int episodeIndex)
        {
            if (string.IsNullOrWhiteSpace(vodId)) return;
            var key = KeyFor(siteId, vodId);
            lock (_gate)
            {
                var entries = Entries();
                entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                entries.Insert(0, new VodResumeEntry
                {
                    Key = key,
                    Title = title ?? "",
                    LineIndex = Math.Max(0, lineIndex),
                    EpisodeIndex = Math.Max(0, episodeIndex),
                    UpdatedAt = DateTime.UtcNow.ToString("O")
                });
                if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                Persist(entries);
            }
        }

        public void Clear(string siteId, string vodId)
        {
            var key = KeyFor(siteId, vodId);
            lock (_gate)
            {
                var entries = Entries();
                if (entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal)) == 0) return;
                Persist(entries);
            }
        }

        List<VodResumeEntry> Entries()
        {
            if (_entries != null) return _entries;
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    _entries = JsonSerializer.Deserialize<List<VodResumeEntry>>(json) ?? new List<VodResumeEntry>();
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] resume store unreadable: {ex.Message}");
            }
            _entries ??= new List<VodResumeEntry>();
            return _entries;
        }

        void Persist(List<VodResumeEntry> entries)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_path, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = false }));
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] resume store not writable: {ex.Message}");
            }
        }
    }
}
