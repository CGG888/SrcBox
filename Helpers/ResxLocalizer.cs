using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Xml;
using System.Xml.Linq;

namespace LibmpvIptvClient.Helpers
{
    public static class ResxLocalizer
    {
        static readonly object _lock = new object();
        static CultureInfo _culture = CultureInfo.CurrentUICulture;
        static Dictionary<string, string> _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static int _version;

        /// <summary>
        /// Bumped whenever the resolved strings may have changed (culture switch, reload). Callers that cache
        /// a localized value - the guide rows do, because they bind it on every scroll frame - compare this
        /// instead of taking this class's lock, so the read must stay lock free.
        /// </summary>
        public static int Version => System.Threading.Volatile.Read(ref _version);

        public static void SetCulture(CultureInfo ci)
        {
            lock (_lock)
            {
                _culture = ci;
                Reload();
            }
        }

        public static void Reload()
        {
            lock (_lock)
            {
                System.Threading.Volatile.Write(ref _version, _version + 1);
                _cache.Clear();
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var folder = Path.Combine(baseDir, "Resources", "Resx");
                var tried = new List<string>();
                if (!Directory.Exists(folder)) return;
                string[] candidates = new[]
                {
                    Path.Combine(folder, "Strings.resx"),
                    Path.Combine(folder, $"Strings.{_culture.TwoLetterISOLanguageName}.resx"),
                    Path.Combine(folder, $"Strings.{_culture.Name}.resx"),
                };
                foreach (var f in candidates)
                {
                    if (File.Exists(f))
                    {
                        tried.Add(f);
                        try { LoadResx(f, _cache); } catch { }
                    }
                }
            }
        }

        public static string Get(string key, string fallback)
        {
            lock (_lock)
            {
                try
                {
                    var app = System.Windows.Application.Current;
                    if (app != null)
                    {
                        var val = app.TryFindResource(key) as string;
                        if (!string.IsNullOrEmpty(val)) return val!;
                    }
                }
                catch { }
                if (_cache.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) return v;
            }
            return fallback;
        }

        static void LoadResx(string path, Dictionary<string, string> map)
        {
            using (var reader = new ResXResourceReader(path))
            {
                foreach (System.Collections.DictionaryEntry d in reader)
                {
                    if (d.Key is string k && d.Value is string s)
                    {
                        map[k] = s;
                    }
                }
            }
        }
    }
}
