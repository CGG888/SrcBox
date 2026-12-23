using System;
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

            lock (_gate)
            {
                var entries = Entries();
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
                Persist(entries);
            }
        }

        public void Clear(string title)
        {
            var key = KeyFor(title);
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
                    Normalize(_entries);
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] resume store unreadable: {ex.Message}");
            }
            _entries ??= new List<VodResumeEntry>();
            return _entries;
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
