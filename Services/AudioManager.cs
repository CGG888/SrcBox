using System;
using System.Collections.Concurrent;
using System.IO;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Media;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class AudioManager : IDisposable
    {
        public static AudioManager Instance { get; } = new AudioManager();
        readonly ConcurrentDictionary<string, MediaPlayer> _players = new ConcurrentDictionary<string, MediaPlayer>(StringComparer.OrdinalIgnoreCase);
        double _volume = 0.8;
        public double Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Max(0, Math.Min(1.0, value));
                foreach (var kv in _players) { try { kv.Value.Volume = _volume; } catch { } }
                Logger.Debug($"[Player] 通知音量更新 volume={_volume:0.##} players={_players.Count}");
            }
        }
        string ResolveWindowsMedia(string name)
        {
            try
            {
                var media = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var path = Path.Combine(media, "Media", name);
                if (File.Exists(path)) return path;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Player] Windows 通知音源目录解析失败 name={name}: {ex.GetType().Name}: {ex.Message}");
            }
            return "";
        }
        public void PreloadDefaults()
        {
            // Map logical keys to Windows default sounds if available
            RegisterIfMissing("appointment", ResolveWindowsMedia("Windows Notify Calendar.wav"));
            RegisterIfMissing("program_start", ResolveWindowsMedia("Windows Notify System Generic.wav"));
            RegisterIfMissing("record_start", ResolveWindowsMedia("Windows Print complete.wav"));
            RegisterIfMissing("record_stop", ResolveWindowsMedia("Windows Hardware Remove.wav"));
            RegisterIfMissing("upload_done", ResolveWindowsMedia("Windows User Account Control.wav"));
            RegisterIfMissing("download_done", ResolveWindowsMedia("Windows Notify Email.wav"));
            RegisterIfMissing("upload_queued", ResolveWindowsMedia("Windows Notify Messaging.wav"));
            Logger.Info($"[Player] 通知音源预加载完成 registered={_players.Count}");
        }
        void RegisterIfMissing(string key, string file)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                Logger.Debug($"[Player] 通知音源注册跳过 key={key} path=<empty> reason=file_missing");
                return;
            }
            if (!File.Exists(file))
            {
                Logger.Debug($"[Player] 通知音源注册跳过 key={key} path={file} reason=file_missing");
                return;
            }
            if (_players.ContainsKey(key))
            {
                Logger.Debug($"[Player] 通知音源注册跳过 key={key} path={file} reason=already_registered");
                return;
            }
            try
            {
                var p = new MediaPlayer();
                p.Open(new Uri(file));
                p.Volume = _volume;
                _players[key] = p;
                Logger.Debug($"[Player] 通知音源注册成功 key={key} path={file} players={_players.Count}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 通知音源注册失败 key={key} path={file}: {ex.GetType().Name}: {ex.Message}");
            }
        }
        public void Register(string key, string file)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(file))
            {
                Logger.Debug($"[Player] 通知音源注册跳过 key={key ?? ""} path={file ?? ""} reason=invalid_key_or_file");
                return;
            }
            if (!File.Exists(file))
            {
                Logger.Debug($"[Player] 通知音源注册跳过 key={key} path={file} reason=file_missing");
                return;
            }
            try
            {
                var p = new MediaPlayer();
                p.Open(new Uri(file));
                p.Volume = _volume;
                _players[key] = p;
                Logger.Debug($"[Player] 通知音源注册成功 key={key} path={file} players={_players.Count}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 通知音源注册失败 key={key} path={file}: {ex.GetType().Name}: {ex.Message}");
            }
        }
        public void Play(string key)
        {
            try
            {
                if (_players.TryGetValue(key, out var p))
                {
                    p.Position = TimeSpan.Zero;
                    p.Volume = _volume;
                    p.Play();
                    Logger.Debug($"[Player] 通知音播放 key={key} volume={_volume:0.##}");
                }
                else
                {
                    // Fallback
                    Logger.Warn($"[Player] 通知音源未注册，回退系统提示音 key={key}");
                    SystemSounds.Asterisk.Play();
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 通知音播放失败，回退系统提示音 key={key}: {ex.GetType().Name}: {ex.Message}");
                try { SystemSounds.Asterisk.Play(); } catch { }
            }
        }
        public void Stop(string key)
        {
            try
            {
                if (_players.TryGetValue(key, out var p))
                {
                    p.Stop();
                    Logger.Debug($"[Player] 通知音停止 key={key}");
                }
                else
                {
                    Logger.Debug($"[Player] 通知音停止跳过 key={key} reason=not_registered");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 通知音停止失败 key={key}: {ex.GetType().Name}: {ex.Message}");
            }
        }
        public void Dispose()
        {
            var count = _players.Count;
            foreach (var kv in _players)
            {
                try { kv.Value.Close(); } catch { }
            }
            _players.Clear();
            Logger.Debug($"[Player] 通知音频已释放 players={count}");
        }
    }
}
