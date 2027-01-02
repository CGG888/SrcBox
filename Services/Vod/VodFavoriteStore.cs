using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// One favourited title, keyed by the normalized title so the same work collected from a search
    /// result, a category card or the watch history shares one star.
    /// </summary>
    public sealed class VodFavoriteEntry
    {
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string VodId { get; set; } = string.Empty;
        public string DetailApiUrl { get; set; } = string.Empty;
        public string PosterUrl { get; set; } = string.Empty;
        public string Year { get; set; } = string.Empty;
        public string TypeName { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public string Remarks { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Area { get; set; } = string.Empty;
        public string Actor { get; set; } = string.Empty;
        public string Director { get; set; } = string.Empty;
        public string AddedAt { get; set; } = string.Empty;
        public List<VodSourceRef> Sources { get; set; } = new();
    }

    /// <summary>
    /// Small JSON sidecar holding the user's favourite VOD titles. Deliberately separate from
    /// user_settings.json and vod_resume.json: it only changes on an explicit star toggle and must
    /// never share the settings save path. Newest additions come first.
    /// </summary>
    public sealed class VodFavoriteStore
    {
        const int MaxEntries = 500;

        readonly object _gate = new object();
        readonly string _path;
        List<VodFavoriteEntry>? _entries;

        public VodFavoriteStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vod_favorites.json"))
        {
        }

        public VodFavoriteStore(string path)
        {
            _path = string.IsNullOrWhiteSpace(path) ? "vod_favorites.json" : path;
        }

        /// <summary>Cross-site key: titles are the only field every site agrees on.</summary>
        public static string KeyFor(string? title) => VodText.Normalize(title ?? string.Empty);

        public bool IsFavorite(string? title)
        {
            var key = KeyFor(title);
            if (key.Length == 0) return false;
            lock (_gate)
            {
                return Entries().Any(e => string.Equals(e.Key, key, StringComparison.Ordinal));
            }
        }

        /// <summary>Newest first; used by the dock's favourites tab.</summary>
        public IReadOnlyList<VodFavoriteEntry> All()
        {
            lock (_gate)
            {
                return new List<VodFavoriteEntry>(Entries());
            }
        }

        /// <summary>Forces the next read to reload the sidecar from disk (explicit refresh).</summary>
        public void ReloadFromDisk()
        {
            lock (_gate)
            {
                _entries = null;
                Entries();
            }
        }

        /// <summary>
        /// Adds (or replaces) the title described by <paramref name="item"/>. Returns false when the
        /// entry is unusable or the sidecar could not be written; in that case memory is unchanged so
        /// the star never claims a favourite that would vanish after a restart.
        /// </summary>
        public bool Add(VodItem item)
        {
            if (item == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Vod] 收藏跳过 reason=null-item");
                return false;
            }
            var key = KeyFor(item.Title);
            if (key.Length == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Vod] 收藏跳过 reason=empty-title");
                return false;
            }

            lock (_gate)
            {
                var next = new List<VodFavoriteEntry>(Entries().Count + 1)
                {
                    CreateEntry(item, key)
                };
                foreach (var existing in Entries())
                {
                    if (string.Equals(existing.Key, key, StringComparison.Ordinal)) continue;
                    next.Add(existing);
                }
                if (next.Count > MaxEntries) next.RemoveRange(MaxEntries, next.Count - MaxEntries);
                if (!Persist(next, "add", item.Title)) return false;
                _entries = next;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 收藏成功 title={item.Title} site={item.SiteName} siteId={item.SiteId} vodId={item.VodId} total={next.Count}");
                return true;
            }
        }

        /// <summary>Removes the title; returns false when it was not a favourite or could not be saved.</summary>
        public bool Remove(string? title)
        {
            var key = KeyFor(title);
            if (key.Length == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Vod] 取消收藏跳过 reason=empty-title");
                return false;
            }
            lock (_gate)
            {
                var current = Entries();
                if (!current.Any(e => string.Equals(e.Key, key, StringComparison.Ordinal)))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 取消收藏跳过 title={title} reason=not-favorite");
                    return false;
                }
                var next = current.Where(e => !string.Equals(e.Key, key, StringComparison.Ordinal)).ToList();
                if (!Persist(next, "remove", title)) return false;
                _entries = next;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 取消收藏成功 title={title} total={next.Count}");
                return true;
            }
        }

        /// <summary>Rebuilds a detail-ready item from a stored favourite (all fields are optional).</summary>
        public static VodItem ToItem(VodFavoriteEntry entry)
        {
            if (entry == null) return new VodItem();
            var sources = new List<VodSourceRef>();
            if (entry.Sources != null)
            {
                foreach (var source in entry.Sources)
                {
                    if (source == null) continue;
                    if (string.IsNullOrWhiteSpace(source.SiteId) && string.IsNullOrWhiteSpace(source.DetailApiUrl)) continue;
                    sources.Add(source);
                }
            }
            if (sources.Count == 0 && (!string.IsNullOrWhiteSpace(entry.SiteId) || !string.IsNullOrWhiteSpace(entry.DetailApiUrl)))
            {
                sources.Add(new VodSourceRef
                {
                    SiteId = entry.SiteId ?? string.Empty,
                    SiteName = entry.SiteName ?? string.Empty,
                    VodId = entry.VodId ?? string.Empty,
                    DetailApiUrl = entry.DetailApiUrl ?? string.Empty,
                    IsPrimarySite = true
                });
            }

            return new VodItem
            {
                SiteId = entry.SiteId ?? string.Empty,
                SiteName = entry.SiteName ?? string.Empty,
                VodId = entry.VodId ?? string.Empty,
                Title = entry.Title ?? string.Empty,
                Year = entry.Year ?? string.Empty,
                TypeName = entry.TypeName ?? string.Empty,
                CategoryName = entry.CategoryName ?? string.Empty,
                Remarks = entry.Remarks ?? string.Empty,
                Description = entry.Description ?? string.Empty,
                Area = entry.Area ?? string.Empty,
                Actor = entry.Actor ?? string.Empty,
                Director = entry.Director ?? string.Empty,
                Pic = entry.PosterUrl ?? string.Empty,
                DetailApiUrl = entry.DetailApiUrl ?? string.Empty,
                SourceCount = sources.Count,
                Sources = sources,
                IsPrimarySite = sources.Count > 0 && sources[0].IsPrimarySite
            };
        }

        static VodFavoriteEntry CreateEntry(VodItem item, string key)
        {
            var sources = item.Sources != null
                ? item.Sources.Where(s => s != null).Select(s => new VodSourceRef
                {
                    SiteId = s.SiteId ?? string.Empty,
                    SiteName = s.SiteName ?? string.Empty,
                    VodId = s.VodId ?? string.Empty,
                    DetailApiUrl = s.DetailApiUrl ?? string.Empty,
                    SiteOrder = s.SiteOrder,
                    IsPrimarySite = s.IsPrimarySite
                }).ToList()
                : new List<VodSourceRef>();

            // Keep the fields of the played site even when the aggregator has not filled Sources yet.
            if (sources.Count == 0 && (!string.IsNullOrWhiteSpace(item.SiteId) || !string.IsNullOrWhiteSpace(item.DetailApiUrl)))
            {
                sources.Add(new VodSourceRef
                {
                    SiteId = item.SiteId ?? string.Empty,
                    SiteName = item.SiteName ?? string.Empty,
                    VodId = item.VodId ?? string.Empty,
                    DetailApiUrl = item.DetailApiUrl ?? string.Empty,
                    SiteOrder = item.SiteOrder,
                    IsPrimarySite = item.IsPrimarySite
                });
            }

            return new VodFavoriteEntry
            {
                Key = key,
                Title = (item.Title ?? string.Empty).Trim(),
                SiteId = item.SiteId ?? string.Empty,
                SiteName = item.SiteName ?? string.Empty,
                VodId = item.VodId ?? string.Empty,
                DetailApiUrl = item.DetailApiUrl ?? string.Empty,
                PosterUrl = item.Pic ?? string.Empty,
                Year = item.Year ?? string.Empty,
                TypeName = item.TypeName ?? string.Empty,
                CategoryName = item.CategoryName ?? string.Empty,
                Remarks = item.Remarks ?? string.Empty,
                Description = item.Description ?? string.Empty,
                Area = item.Area ?? string.Empty,
                Actor = item.Actor ?? string.Empty,
                Director = item.Director ?? string.Empty,
                AddedAt = DateTime.UtcNow.ToString("O"),
                Sources = sources
            };
        }

        List<VodFavoriteEntry> Entries()
        {
            if (_entries != null) return _entries;
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    _entries = JsonSerializer.Deserialize<List<VodFavoriteEntry>>(json) ?? new List<VodFavoriteEntry>();
                    Normalize(_entries);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 收藏文件已加载 path={_path} count={_entries.Count}");
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 收藏文件读取失败 path={_path} error={ex.Message}");
            }
            _entries ??= new List<VodFavoriteEntry>();
            return _entries;
        }

        /// <summary>Drops blank or duplicate titles left by hand edits or older builds.</summary>
        static void Normalize(List<VodFavoriteEntry> entries)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry == null)
                {
                    entries.RemoveAt(i--);
                    continue;
                }
                var key = KeyFor(entry.Title);
                if (key.Length == 0 || !seen.Add(key))
                {
                    entries.RemoveAt(i--);
                    continue;
                }
                entry.Key = key;
            }
        }

        bool Persist(List<VodFavoriteEntry> entries, string action = "save", string? title = null)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_path, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = false }));
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 收藏保存失败 action={action} title={title} path={_path} error={ex.Message}");
                return false;
            }
        }
    }
}
