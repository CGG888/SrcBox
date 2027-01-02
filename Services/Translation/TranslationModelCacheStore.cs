using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Persistent cache of fetched model ids per provider configuration. Model lists are written
    /// after a successful fetch and loaded on startup so the settings page can show them without
    /// hitting the network again. Only an explicit refresh overwrites an existing entry.
    /// </summary>
    public sealed class TranslationModelCacheStore
    {
        public const string FileName = "translation_model_cache.json";
        private readonly object _gate = new();
        private readonly string _path;

        public TranslationModelCacheStore(string? path = null)
        {
            _path = string.IsNullOrWhiteSpace(path)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName)
                : path!;
        }

        public string FilePath => _path;

        /// <summary>Stable cache key for one provider: id, endpoint, wire format and kind.</summary>
        public static string BuildKey(string? providerId, string? baseUrl, AiApiFormat format, TranslationProviderKind kind)
            => (providerId ?? "").Trim() + "\u001f" + (baseUrl ?? "").Trim().TrimEnd('/') + "\u001f" + (int)AiApiFormatAdapter.Normalize(format) + "\u001f" + (int)kind;

        public IReadOnlyList<string> Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return Array.Empty<string>();
            lock (_gate)
            {
                var map = LoadUnsafe();
                if (map.TryGetValue(key, out var list))
                {
                    var models = list.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Diagnostics.Logger.Debug($"[Translation] 模型缓存命中 count={models.Count}");
                    return models;
                }
                return (IReadOnlyList<string>)Array.Empty<string>();
            }
        }

        /// <summary>Stores a non-empty model list; an empty result never clears an existing cache.</summary>
        public void Set(string key, IReadOnlyList<string>? models)
        {
            if (string.IsNullOrEmpty(key) || models == null) return;
            var clean = models.Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (clean.Count == 0) return;
            lock (_gate)
            {
                var map = LoadUnsafe();
                map[key] = clean;
                SaveUnsafe(map);
                Diagnostics.Logger.Debug($"[Translation] 模型缓存已写入 count={clean.Count}");
            }
        }

        private Dictionary<string, List<string>> LoadUnsafe()
        {
            try
            {
                if (!File.Exists(_path)) return new Dictionary<string, List<string>>(StringComparer.Ordinal);
                var json = File.ReadAllText(_path, Encoding.UTF8);
                var map = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json);
                return map ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                // A damaged cache must never block the settings page; it is rebuilt on next fetch.
                Diagnostics.Logger.Warn($"[Translation] 模型缓存加载失败，将在下次拉取后重建 path={_path} error={ex.GetType().Name}: {ex.Message}");
                return new Dictionary<string, List<string>>(StringComparer.Ordinal);
            }
        }

        private void SaveUnsafe(Dictionary<string, List<string>> map)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(tmp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                // Cache persistence is best-effort; a read-only directory must not break fetching.
                Diagnostics.Logger.Warn($"[Translation] 模型缓存保存失败 path={_path} error={ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
