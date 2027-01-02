using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Input;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    public partial class MainWindowMenuActionsViewModel : ObservableObject
    {
        private readonly MainShellViewModel _shell;

        public event Action<string>? RequestLoadChannels;
        public event Action<string>? RequestLoadSingleStream;
        public event Action<bool>? RequestFccUpdate;
        public event Action<bool>? RequestUdpUpdate;
        public event Action<bool>? RequestEpgToggle;
        public event Action<bool>? RequestMinimalToggle;
        public event Action<bool>? RequestDeinterlaceUpdate;
        public event Action? RequestRefreshM3uList;

        public MainWindowMenuActionsViewModel(MainShellViewModel shell)
        {
            _shell = shell;
        }

        /// <summary>Refreshes the existing saved-source picker after a source is added or rolled back.</summary>
        public void NotifySourcesChanged() => RequestRefreshM3uList?.Invoke();

        public void OpenFile()
        {
            var file = _shell.DialogActions.PromptOpenFile();
            if (!string.IsNullOrWhiteSpace(file))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 打开文件 action=open-file file={file}");
                _shell.SourceLoader.UpdateLastSource(file, null);
                RequestLoadChannels?.Invoke(file!);
            }
            else
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[App] 打开文件已取消 action=open-file");
            }
        }

        public async Task OpenUrlAsync()
        {
            var owner = GetOwnerWindow();
            var url = _shell.DialogActions.PromptOpenUrl(owner);
            if (!string.IsNullOrWhiteSpace(url))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 打开链接 action=open-url url={url}");
                if (AppSettings.Current.SavedSources != null)
                {
                    foreach (var s in AppSettings.Current.SavedSources) s.IsSelected = false;
                    AppSettings.Current.Save();
                }

                // 自动检测 URL 类型：M3U 列表还是单个播放源
                var (isM3U, errorMsg) = await DetectUrlTypeAsync(url!);
                if (!string.IsNullOrEmpty(errorMsg))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playlist] 打开链接类型检测失败 url={url} error={errorMsg}");
                    ShowError(errorMsg);
                    return;
                }

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 链接类型判定 url={url} type={(isM3U ? "m3u" : "stream")}");
                if (isM3U)
                {
                    // M3U 列表：加载频道列表（会自动播放第一个频道）
                    RequestLoadChannels?.Invoke(url!);
                }
                else
                {
                    // 单个播放源
                    RequestLoadSingleStream?.Invoke(url!);
                }
            }
            else
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[App] 打开链接已取消 action=open-url");
            }
        }

        // 同步版本，供菜单命令使用
        public void OpenUrl()
        {
            _ = OpenUrlAsync();
        }

        private async Task<(bool isM3U, string? errorMsg)> DetectUrlTypeAsync(string url)
        {
            // 非 HTTP/HTTPS 的 URL（如 rtp://, udp:// 等组播地址）直接当作单个播放源
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return (false, null);
            }

            // HTTP URL 中包含 /rtp/、/udp/ 等路径的，是组播代理地址，直接当单个播放源
            var urlLower = url.ToLowerInvariant();
            if (urlLower.Contains("/rtp/") || urlLower.Contains("/udp/") ||
                urlLower.Contains("/mpegts/") || urlLower.Contains("/ts/"))
            {
                return (false, null);
            }

            // 检测是否为 TXT 格式（根据 URL 扩展名）
            bool isTxt = IsTxtUrl(url);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 链接扩展名检测 url={url} isTxt={isTxt}");
            if (isTxt)
            {
                return (true, null);
            }

            try
            {
                var client = HttpClientService.Instance.Client;
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new RangeHeaderValue(0, 8192);
                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, null);
                }
                var content = await resp.Content.ReadAsStringAsync();

                // 检测是否为 M3U 格式（必须是标准的 IPTV M3U 列表）
                // HLS 流 (.m3u8) 通常每个 #EXTINF 后面跟的是 .ts 或 .m3u8 分片地址
                // IPTV M3U 列表通常有多个频道条目
                var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                int extInfCount = 0;
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                    {
                        extInfCount++;
                    }
                }

                // 如果有 2 个以上 #EXTINF，认为是 M3U 列表
                if (extInfCount >= 2)
                {
                    return (true, null);
                }

                return (false, null);
            }
            catch (Exception ex)
            {
                // 检测失败，当作单个播放源处理
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playlist] 链接类型检测失败按单流处理 url={url} error={ex.GetType().Name} message={ex.Message}");
                return (false, null);
            }
        }

        private static bool IsTxtUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    var path = uri.AbsolutePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        path = path.ToLowerInvariant();
                        if (path.EndsWith("/txt") || path.EndsWith("/text"))
                        {
                            return true;
                        }
                        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                        var extWithoutDot = ext.TrimStart('.');
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 链接路径扩展名 path={path} ext={ext} extWithoutDot={extWithoutDot}");
                        return extWithoutDot == "txt" || extWithoutDot == "text";
                    }
                    else
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 链接路径为空 url={url}");
                    }
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 链接地址解析失败 url={url}");
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 链接扩展名检测异常 url={url} error={ex.GetType().Name} message={ex.Message}");
            }
            return false;
        }

        private void ShowError(string message)
        {
            try
            {
                var owner = GetOwnerWindow();
                System.Windows.MessageBox.Show(owner, message, "错误",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            catch { }
        }

        public void AddM3uFile()
        {
            var files = _shell.DialogActions.PromptOpenFiles();
            if (files.Count > 0)
            {
                if (AppSettings.Current.SavedSources == null) AppSettings.Current.SavedSources = new List<M3uSource>();
                
                M3uSource? lastSrc = null;
                foreach (var file in files)
                {
                    var src = new M3uSource { Name = System.IO.Path.GetFileNameWithoutExtension(file), Url = file };
                    AppSettings.Current.SavedSources.Add(src);
                    lastSrc = src;
                }
                AppSettings.Current.Save();
                RequestRefreshM3uList?.Invoke();

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 添加本地 M3U 文件 count={files.Count} files={string.Join(";", files)}");
                if (lastSrc != null) LoadM3u(lastSrc);
            }
            else
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Playlist] 添加本地 M3U 文件已取消");
            }
        }

        public void AddM3uUrl()
        {
            var owner = GetOwnerWindow();
            var result = _shell.DialogActions.PromptAddM3u(owner);
            if (result == null) return;
            var src = new M3uSource { Name = result.Name, Url = result.Url, EpgUrl = result.EpgUrl };
            if (AppSettings.Current.SavedSources == null) AppSettings.Current.SavedSources = new List<M3uSource>();
            AppSettings.Current.SavedSources.Add(src);
            AppSettings.Current.Save();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 添加 M3U 链接 name={src.Name} url={src.Url} epgUrl={src.EpgUrl}");
            RequestRefreshM3uList?.Invoke();
            LoadM3u(src);
        }

        public void EditM3u(M3uSource source)
        {
            var owner = GetOwnerWindow();
            var result = _shell.DialogActions.PromptEditM3u(owner, source.Name, source.Url, _shell.WindowStateActions.IsFullscreen, source.EpgUrl);
            
            if (result != null)
            {
                if (result.IsDelete)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 删除 M3U 源 name={source.Name} url={source.Url}");
                    if (AppSettings.Current.SavedSources != null)
                    {
                        var target = AppSettings.Current.SavedSources.FirstOrDefault(s => ReferenceEquals(s, source));
                        if (target != null)
                        {
                            AppSettings.Current.SavedSources.Remove(target);
                            AppSettings.Current.Save();
                        }
                    }
                }
                else
                {
                    var urlChanged = !string.Equals(source.Url, result.Url, StringComparison.Ordinal);
                    source.Name = result.Name;
                    source.Url = result.Url;
                    source.EpgUrl = result.EpgUrl;
                    // A gateway credential belongs to the exact verified URL. Never let an edited
                    // source inherit that binding or its sealed token.
                    if (urlChanged) source.Gateway = null;
                    AppSettings.Current.Save();
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 更新 M3U 源 name={source.Name} url={source.Url} epgUrl={source.EpgUrl} urlChanged={urlChanged}");
                }
            }
            else
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 编辑 M3U 源已取消 name={source.Name}");
            }
        }

        /// <summary>Loads a saved playlist. <paramref name="restoreChannel"/> is false for the startup
        /// auto-load, which must not start playback on its own.</summary>
        public void LoadM3u(M3uSource src, bool restoreChannel = true)
        {
            if (src == null) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 切换 M3U 源 name={src.Name} url={src.Url} restoreChannel={restoreChannel}");
            _shell.SourceLoader.UpdateLastSource("", src);
            if (restoreChannel) _shell.SourceLoader.ArmChannelRestore(src);
            RequestLoadChannels?.Invoke(src.Url);
            RequestRefreshM3uList?.Invoke();
        }

        public void ExitApp()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info("[App] 退出应用 action=exit");
            _shell.CloseWindow();
        }

        public void ToggleFcc(bool on)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 切换 FCC 快速切台 enabled={on} prefetchCount={(on ? 2 : 0)}");
            AppSettings.Current.FccPrefetchCount = on ? 2 : 0;
            AppSettings.Current.Save();
            RequestFccUpdate?.Invoke(on);
        }

        public void ToggleUdp(bool on)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 切换 UDP 组播优化 enabled={on}");
            AppSettings.Current.EnableUdpOptimization = on;
            AppSettings.Current.Save();
            RequestUdpUpdate?.Invoke(on);
        }

        /// <summary>
        /// 切换反交错（右键菜单快速开关）：
        /// - on=true  → "auto"（自动检测，仅对真正隔行的流启用）
        /// - on=false → "no"（关闭）
        /// 立即生效到当前 mpv 实例
        /// </summary>
        public void ToggleDeinterlace(bool on)
        {
            AppSettings.Current.Deinterlace = on ? "auto" : "no";
            AppSettings.Current.Save();
            ApplyDeinterlaceImmediate();
            RequestDeinterlaceUpdate?.Invoke(on);
            try
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Player] 反交错已切换 setting={(on ? "auto" : "no")} enabled={on}");
            }
            catch { }
        }

        /// <summary>
        /// 立即将 PlaybackSettings 中的反交错配置应用到当前 mpv 实例
        /// 供菜单 / 设置页 / 启动初始化共用
        /// </summary>
        public void ApplyDeinterlaceImmediate()
        {
            try
            {
                _shell.PlayerEngine?.SetDeinterlace(
                    AppSettings.Current.Deinterlace,
                    AppSettings.Current.DeinterlaceFieldParity,
                    AppSettings.Current.DeinterlaceAlgorithm);
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Player] 应用反交错失败 setting={AppSettings.Current.Deinterlace} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public void ToggleEpg(bool on)
        {
            // Minimal mode shows the playback area only: the panels cannot be opened there.
            if (on && !LibmpvIptvClient.Helpers.PanelWindowLayout.CanOpenPanels(_shell.IsMinimalMode))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[EPG] 切换节目指南被忽略 reason=minimal_mode requested={on}");
                return;
            }
            RequestEpgToggle?.Invoke(on);
        }

        public void ToggleDrawer(bool on)
        {
            if (on && !LibmpvIptvClient.Helpers.PanelWindowLayout.CanOpenPanels(_shell.IsMinimalMode))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Channel] 切换频道列表被忽略 reason=minimal_mode requested={on}");
                return;
            }
            _shell.IsDrawerCollapsed = !on;
        }

        public void ToggleMinimalMode(bool on)
        {
            RequestMinimalToggle?.Invoke(on);
        }

        private System.Windows.Window? GetOwnerWindow()
        {
            // Fullscreen is applied to the main window itself, so it is always the owner of the menus.
            return LibmpvIptvClient.Helpers.OwnerWindowResolver.MainWindow
                   ?? System.Windows.Application.Current?.MainWindow;
        }

        public List<MenuItemViewModel> BuildSourceMenuItems()
        {
            if (_shell.CurrentChannel == null) return new List<MenuItemViewModel>();
            if (_shell.CurrentSources == null || _shell.CurrentSources.Count == 0)
            {
                _shell.CurrentSources = _shell.SourceLoader.BuildSourcesForChannel(_shell.CurrentChannel, _shell.Channels);
            }

            string currentPlayingUrl = "";
            if (_shell.CurrentChannel.Tag is Source playingSrc)
            {
                currentPlayingUrl = _shell.SourceLoader.SanitizeUrl(playingSrc.Url);
            }

            var list = new List<MenuItemViewModel>();
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Source] 构建播放源菜单 channel={_shell.CurrentChannel.Name} sources={_shell.CurrentSources.Count} current={currentPlayingUrl}");
            foreach (var s in _shell.CurrentSources)
            {
                var isChecked = _shell.SourceLoader.SanitizeUrl(s.Url) == currentPlayingUrl;
                list.Add(new MenuItemViewModel
                {
                    Header = SourceLabel(s),
                    Command = new RelayCommand(() => SwitchSource(s)),
                    IsChecked = isChecked,
                    IsCheckable = true,
                    Tag = s
                });
            }
            return list;
        }

        private void SwitchSource(Source newSrc)
        {
            if (_shell.CurrentChannel == null || newSrc == null) return;
            var u = _shell.SourceLoader.SanitizeUrl(newSrc.Url);
            // Re-issue the credential for the owning channel every time a source variant is
            // selected; a protected gateway origin must never be played raw or with a stale token.
            var resolved = GatewayPlaybackPolicy.ResolveForChannel(_shell.CurrentChannel, u);
            if (resolved.IsBlocked)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] 切换播放源被拦截 reason=protected_gateway_credential channel={_shell.CurrentChannel.Name} url={u}");
                return;
            }
            _shell.CurrentChannel.Tag = newSrc;
            // User picked this variant on purpose: remember it for the next playback / session.
            _shell.RememberChannelSource(_shell.CurrentChannel, newSrc);
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Source] 切换播放源 channel={_shell.CurrentChannel.Name} source={newSrc.Name ?? ""} url={u}");
            _shell.CurrentUrl = u;
            // Route through the normal live-play path instead of calling the engine directly:
            // this resets PlaybackMode to Live, clears the timeshift flag and archive window, and
            // refreshes the EPG progress bar/status exactly like a regular channel switch.
            _shell.ChannelPlaybackActions.PlayChannel(_shell.CurrentChannel);
        }

        public void SwitchSourceViaRemote()
        {
            SwitchSourceCycle(true);
        }

        /// <summary>
        /// Switches the current channel onto one specific variant. Exposed so the web remote and voice
        /// control reuse the exact menu behaviour (remember the pick, sanitize the url, play it) instead of
        /// replaying that logic.
        /// </summary>
        public void SwitchSourceTo(Source? target)
        {
            if (target != null) SwitchSource(target);
        }

        public void SwitchSourceCycle(bool next)
        {
            if (_shell.CurrentChannel == null) return;
            var channels = _shell.Channels?.ToList() ?? new List<Channel>();
            if (_shell.CurrentSources == null || _shell.CurrentSources.Count == 0)
            {
                _shell.CurrentSources = _shell.SourceLoader.BuildSourcesForChannel(_shell.CurrentChannel, channels);
            }
            var sources = _shell.CurrentSources;
            if (sources == null || sources.Count <= 1) return;

            var currentUrl = _shell.SourceLoader.SanitizeUrl(_shell.CurrentUrl ?? "");
            var currentIndex = sources.FindIndex(s => _shell.SourceLoader.SanitizeUrl(s.Url) == currentUrl);

            int nextIndex;
            if (next)
            {
                nextIndex = (currentIndex + 1) % sources.Count;
            }
            else
            {
                nextIndex = (currentIndex - 1 + sources.Count) % sources.Count;
            }
            var nextSource = sources[nextIndex];
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Source] 循环切换播放源 direction={(next ? "next" : "prev")} current={currentIndex + 1} target={nextIndex + 1} total={sources.Count} channel={_shell.CurrentChannel.Name}");
            SwitchSource(nextSource);
        }

        public List<MenuItemViewModel> BuildRatioMenuItems()
        {
            var options = new[] { 
                (LibmpvIptvClient.Helpers.ResxLocalizer.Get("Ratio_Default", "默认"), "default"),
                ("16:9", "16:9"),
                ("4:3", "4:3"),
                (LibmpvIptvClient.Helpers.ResxLocalizer.Get("Ratio_Stretch", "拉伸"), "stretch"),
                (LibmpvIptvClient.Helpers.ResxLocalizer.Get("Ratio_Fill", "填充"), "fill"),
                (LibmpvIptvClient.Helpers.ResxLocalizer.Get("Ratio_Crop", "裁剪"), "crop")
            };

            var list = new List<MenuItemViewModel>();
            foreach (var (label, val) in options)
            {
                var isChecked = string.Equals(_shell.CurrentAspect, val, StringComparison.OrdinalIgnoreCase);
                list.Add(new MenuItemViewModel
                {
                    Header = label,
                    Command = new RelayCommand(() => SwitchRatio(val)),
                    IsChecked = isChecked,
                    IsCheckable = true,
                    Tag = val
                });
            }
            return list;
        }

        private void SwitchRatio(string val)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 切换画面比例 ratio={val} channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode}");
            _shell.CurrentAspect = val;
            _shell.PlayerEngine?.SetAspectRatio(val);
        }

        private string SourceLabel(Source s)
        {
            var parts = new List<string>();
            bool isMulticast = false;
            bool isUnicast = false;

            if (!string.IsNullOrWhiteSpace(s.Name))
            {
                if (s.Name.Contains("组播")) isMulticast = true;
                else if (s.Name.Contains("单播")) isUnicast = true;
            }
            
            if (!isMulticast && !isUnicast)
            {
                isMulticast = _shell.SourceLoader.IsMulticast(s.Url);
            }

            parts.Add(isMulticast ? LibmpvIptvClient.Helpers.ResxLocalizer.Get("Stream_Multicast", "组播") : LibmpvIptvClient.Helpers.ResxLocalizer.Get("Stream_Unicast", "单播"));
            
            if (s.Quality != null)
            {
                if (s.Quality.Height >= 2160) parts.Add("UHD");
                else if (s.Quality.Height >= 1080) parts.Add("FHD");
                else if (s.Quality.Height >= 720) parts.Add("HD");
                else if (s.Quality.Height > 0) parts.Add("SD");
            }
            
            if (s.Quality != null && s.Quality.Fps > 0) parts.Add($"{s.Quality.Fps:0.#}fps");
            
            return string.Join("-", parts);
        }
    }

    public class MenuItemViewModel
    {
        public string Header { get; set; } = "";
        public ICommand? Command { get; set; }
        public bool IsChecked { get; set; }
        public bool IsCheckable { get; set; }
        public object? Tag { get; set; }
    }
}
