using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Translation
{
    public sealed class TranslationUsageCounter
    {
        public int Requests { get; set; }
        public long Chars { get; set; }
    }

    /// <summary>
    /// Local-only usage ledger used for quota display and client-side RPD enforcement. Only request
    /// counts and character counts are persisted; translated text is never written to disk.
    /// </summary>
    public sealed class TranslationUsageStore
    {
        private sealed class UsageFile
        {
            public Dictionary<string, Dictionary<string, TranslationUsageCounter>> Providers { get; set; } = new();
        }

        private readonly object _gate = new();
        private readonly string _path;
        private readonly bool _persist;
        private UsageFile _data = new();

        public string FilePath => _path;

        public TranslationUsageStore(string? path = null, bool persist = true)
        {
            _persist = persist;
            _path = path ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "translation_usage.json");
            Load();
        }

        private void Load()
        {
            if (!_persist) return;
            try
            {
                if (!File.Exists(_path)) return;
                var json = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<UsageFile>(json);
                if (loaded != null)
                {
                    loaded.Providers ??= new Dictionary<string, Dictionary<string, TranslationUsageCounter>>();
                    _data = loaded;
                    Diagnostics.Logger.Debug($"[Translation] 翻译用量已加载 path={_path} providers={_data.Providers.Count}");
                }
            }
            catch (Exception ex)
            {
                _data = new UsageFile();
                Diagnostics.Logger.Warn($"[Translation] 翻译用量加载失败，使用空记录 path={_path} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private void SaveLocked()
        {
            if (!_persist) return;
            try
            {
                PruneLocked();
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = false });
                File.WriteAllText(_path, json);
            }
            catch (Exception ex)
            {
                // Usage stats are advisory; a read-only install directory must not break translation.
                Diagnostics.Logger.Warn($"[Translation] 翻译用量保存失败，统计仅供本地参考 path={_path} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private void PruneLocked()
        {
            var cutoff = DateTime.Today.AddDays(-62);
            var emptyProviders = new List<string>();
            foreach (var provider in _data.Providers)
            {
                var emptyDays = new List<string>();
                foreach (var day in provider.Value)
                {
                    if (!DateTime.TryParseExact(day.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var parsed) || parsed < cutoff)
                        emptyDays.Add(day.Key);
                }
                foreach (var d in emptyDays) provider.Value.Remove(d);
                if (provider.Value.Count == 0) emptyProviders.Add(provider.Key);
            }
            foreach (var p in emptyProviders) _data.Providers.Remove(p);
        }

        public void RecordRequest(string providerId, int chars, bool success)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_gate)
            {
                if (!_data.Providers.TryGetValue(providerId, out var days))
                {
                    days = new Dictionary<string, TranslationUsageCounter>();
                    _data.Providers[providerId] = days;
                }
                var key = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!days.TryGetValue(key, out var counter))
                {
                    counter = new TranslationUsageCounter();
                    days[key] = counter;
                }
                counter.Requests++;
                if (success) counter.Chars += Math.Max(0, chars);
                SaveLocked();
            }
        }

        public int GetTodayRequests(string providerId)
        {
            lock (_gate)
            {
                return TryGetDayLocked(providerId, DateTime.Today, out var counter) ? counter.Requests : 0;
            }
        }

        public long GetTodayChars(string providerId)
        {
            lock (_gate)
            {
                return TryGetDayLocked(providerId, DateTime.Today, out var counter) ? counter.Chars : 0;
            }
        }

        public long GetMonthChars(string providerId)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(providerId) || !_data.Providers.TryGetValue(providerId, out var days))
                    return 0;
                long total = 0;
                var prefix = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                foreach (var day in days)
                {
                    if (day.Key.StartsWith(prefix, StringComparison.Ordinal))
                        total += day.Value.Chars;
                }
                return total;
            }
        }

        public long GetMonthRequests(string providerId)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(providerId) || !_data.Providers.TryGetValue(providerId, out var days))
                    return 0;
                long total = 0;
                var prefix = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                foreach (var day in days)
                {
                    if (day.Key.StartsWith(prefix, StringComparison.Ordinal))
                        total += day.Value.Requests;
                }
                return total;
            }
        }

        public void ResetProvider(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_gate)
            {
                _data.Providers.Remove(providerId);
                SaveLocked();
                Diagnostics.Logger.Debug($"[Translation] 翻译用量已重置 providerId={providerId}");
            }
        }

        public void ResetAll()
        {
            lock (_gate)
            {
                _data = new UsageFile();
                SaveLocked();
                Diagnostics.Logger.Debug("[Translation] 翻译用量已全部重置");
            }
        }

        private bool TryGetDayLocked(string providerId, DateTime date, out TranslationUsageCounter counter)
        {
            counter = null!;
            if (string.IsNullOrWhiteSpace(providerId)) return false;
            if (!_data.Providers.TryGetValue(providerId, out var days)) return false;
            var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!days.TryGetValue(key, out var found)) return false;
            counter = found;
            return true;
        }
    }
}
