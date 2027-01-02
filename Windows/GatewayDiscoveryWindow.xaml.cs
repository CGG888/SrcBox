using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Modal discovery session. Probe results and rtp2httpd credentials are kept only in this
    /// window's memory; committing a source is delegated to the standard import and load pipeline.
    /// </summary>
    public partial class GatewayDiscoveryWindow : Window
    {
        private readonly MainShellViewModel _shell;
        private readonly GatewayDiscoveryService _discovery = new GatewayDiscoveryService();
        private readonly GatewaySourceImportService _imports = new GatewaySourceImportService();
        private readonly ObservableCollection<GatewayDiscoveryItem> _items = new ObservableCollection<GatewayDiscoveryItem>();
        private readonly HashSet<string> _ignoredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly DispatcherTimer _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        private IReadOnlyList<GatewayScanRange> _ranges = Array.Empty<GatewayScanRange>();
        private CancellationTokenSource? _scanCts;
        private CancellationTokenSource? _manualCts;
        private string _autoRangeHint = "";
        private int _scanGeneration;
        private int _manualGeneration;
        private int _activeImports;
        private bool _ready;
        private bool _closed;
        private bool _isManualMode;
        private bool _isScanning;
        private bool _scanFinished;
        private bool _scanStopped;
        private bool _scanHadError;
        private bool _isManualProbing;
        private bool _everHadResult;
        private bool _clearingTokenBoxes;
        private string? _manualError;

        public GatewayDiscoveryWindow(MainShellViewModel shell)
        {
            _shell = shell ?? throw new ArgumentNullException(nameof(shell));
            InitializeComponent();
            ResultsList.ItemsSource = _items;
            _pulseTimer.Tick += (_, _) => ScanPulse.Opacity = ScanPulse.Opacity < 0.5 ? 1.0 : 0.25;
        }

        private static string T(string key, string fallback) => ResxLocalizer.Get(key, fallback);
        private static string F(string key, string fallback, params object[] args) => string.Format(T(key, fallback), args);

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _ranges = _discovery.GetAutomaticScanRanges();
            _autoRangeHint = _ranges.Count > 0
                ? F("Gateway_RangeHintFormat", "本机网段：{0} · 优先本机与默认网关及默认端口，再探测常见非默认端口", string.Join(" · ", _ranges.Select(r => r.Network).Distinct()))
                : T("Gateway_RangeNone", "没有可扫描的私有网段，请切换到手动输入。");
            _ready = true;
            Diagnostics.Logger.Info($"[Gateway] 发现窗口已打开 ranges={_ranges.Count} networks={string.Join(",", _ranges.Select(r => r.Network).Distinct())} manualMode={RbManual.IsChecked == true}");
            if (RbManual.IsChecked == true) EnterManualMode();
            else StartAutoScan();
        }

        // ---- Automatic scan ------------------------------------------------------------

        private void StartAutoScan()
        {
            if (!_ready || _closed || _isManualMode) return;
            _scanGeneration++;
            var generation = _scanGeneration;
            try { _scanCts?.Cancel(); } catch { }
            _scanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _isScanning = true;
            _scanFinished = false;
            _scanStopped = false;
            _scanHadError = false;
            _everHadResult = false;
            _ignoredKeys.Clear();
            _items.Clear();
            UpdateScanView();
            Diagnostics.Logger.Info($"[Gateway] 自动扫描开始 ranges={_ranges.Count} generation={generation} concurrency={GatewayDiscoveryService.DefaultScanConcurrency}");
            _ = RunAutoScanAsync(generation, _ranges, _scanCts.Token);
        }

        private async Task RunAutoScanAsync(int generation, IReadOnlyList<GatewayScanRange> ranges, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await _discovery.ScanAsync(ranges, probe => Dispatcher.InvokeAsync(() =>
                {
                    if (_closed || generation != _scanGeneration || !_isScanning || _isManualMode) return;
                    if (!ShouldDisplay(probe, manual: false)) return;
                    AddOrUpdateProbe(probe);
                    UpdateScanView();
                }).Task, cancellationToken);
                if (_closed || generation != _scanGeneration) return;
                _isScanning = false;
                _scanFinished = true;
                _scanStopped = cancellationToken.IsCancellationRequested;
                _scanCts = null;
                UpdateScanView();
                Diagnostics.Logger.Info($"[Gateway] 自动扫描完成 elapsed={clock.ElapsedMilliseconds}ms candidates={_items.Count} stopped={_scanStopped}");
            }
            catch (OperationCanceledException)
            {
                if (_closed || generation != _scanGeneration) return;
                _isScanning = false;
                _scanFinished = true;
                _scanStopped = true;
                _scanCts = null;
                UpdateScanView();
                Diagnostics.Logger.Info($"[Gateway] 自动扫描已停止 elapsed={clock.ElapsedMilliseconds}ms candidates={_items.Count}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Gateway] 自动扫描异常 elapsed={clock.ElapsedMilliseconds}ms error={ex.GetType().Name} message={ex.Message}");
                if (_closed || generation != _scanGeneration) return;
                _isScanning = false;
                _scanFinished = true;
                _scanHadError = true;
                _scanCts = null;
                UpdateScanView();
            }
        }

        private static bool ShouldDisplay(GatewayProbe probe, bool manual)
        {
            if (probe.IsVerified) return true;
            if (probe.Issue == GatewayProbeIssue.AccessDenied && probe.IsReachable) return true;
            if (probe.Type == GatewayType.OmniIptvEngine)
                return probe.IsIdentityConfirmed && probe.Issue != GatewayProbeIssue.NotGateway;
            // A random HTTP file server returning HTML is not a gateway candidate. Only show an
            // rtp2httpd endpoint after it actually served an M3U that was empty or too large.
            return probe.IsIdentityConfirmed &&
                (probe.Issue == GatewayProbeIssue.EmptyPlaylist || probe.Issue == GatewayProbeIssue.ResponseTooLarge);
        }

        private void AddOrUpdateProbe(GatewayProbe probe)
        {
            var key = probe.Type + "|" + probe.Origin.ToLowerInvariant();
            if (_ignoredKeys.Contains(key))
            {
                Diagnostics.Logger.Debug($"[Gateway] 候选已忽略 url={probe.Origin} type={probe.Type} action=skip");
                return;
            }
            var existing = _items.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            _everHadResult = true;
            if (existing != null)
            {
                if (existing.IsImported || existing.IsBusy) return;
                existing.ApplyProbe(probe);
                Diagnostics.Logger.Debug($"[Gateway] 候选更新 type={probe.Type} url={probe.Origin} verified={probe.IsVerified} auth={probe.AuthState} issue={probe.Issue} channels={probe.ChannelCount ?? 0}");
                return;
            }
            _items.Add(new GatewayDiscoveryItem(probe));
            Diagnostics.Logger.Debug($"[Gateway] 候选新增 type={probe.Type} url={probe.Origin} verified={probe.IsVerified} auth={probe.AuthState} issue={probe.Issue} channels={probe.ChannelCount ?? 0}");
        }

        private void BtnStopScan_Click(object sender, RoutedEventArgs e)
        {
            if (!_isScanning) return;
            _scanGeneration++;
            try { _scanCts?.Cancel(); } catch { }
            _scanCts = null;
            _isScanning = false;
            _scanFinished = true;
            _scanStopped = true;
            UpdateScanView();
            Diagnostics.Logger.Info($"[Gateway] 用户停止扫描 candidates={_items.Count}");
        }

        private void BtnRescan_Click(object sender, RoutedEventArgs e)
        {
            if (_isManualMode || _activeImports > 0) return;
            Diagnostics.Logger.Info("[Gateway] 用户请求重新扫描 action=rescan");
            StartAutoScan();
        }

        // ---- Mode switching, credentials and manual probe -----------------------------

        private void RbAuto_Checked(object sender, RoutedEventArgs e)
        {
            if (_ready) EnterAutoMode();
        }

        private void RbManual_Checked(object sender, RoutedEventArgs e)
        {
            if (_ready) EnterManualMode();
        }

        private void CancelManualProbe()
        {
            _manualGeneration++;
            try { _manualCts?.Cancel(); } catch { }
            _manualCts = null;
            _isManualProbing = false;
            if (BtnManualProbe != null) BtnManualProbe.IsEnabled = true;
        }

        private void EnterManualMode()
        {
            if (_closed) return;
            _isManualMode = true;
            Diagnostics.Logger.Info("[Gateway] 切换到手动探测 mode=manual");
            _scanGeneration++;
            try { _scanCts?.Cancel(); } catch { }
            _scanCts = null;
            _isScanning = false;
            _scanFinished = false;
            _scanStopped = false;
            _scanHadError = false;
            CancelManualProbe();
            _items.Clear();
            _ignoredKeys.Clear();
            _everHadResult = false;
            _manualError = null;
            TxtManualError.Text = "";
            ManualErrorPanel.Visibility = Visibility.Collapsed;
            ManualProbePanel.Visibility = Visibility.Visible;
            BtnRescan.Visibility = Visibility.Collapsed;
            TxtScanRangeHint.Text = T("Gateway_ManualRangeHint", "输入 host:port；只探测该地址，不会扫描其他主机。");
            UpdateScanView();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed || !_isManualMode) return;
                TxtManualHost.Focus();
                TxtManualHost.SelectAll();
            }), DispatcherPriority.Input);
        }

        private void EnterAutoMode()
        {
            if (_closed) return;
            _isManualMode = false;
            Diagnostics.Logger.Info("[Gateway] 切换到自动扫描 mode=auto");
            CancelManualProbe();
            _manualError = null;
            TxtManualError.Text = "";
            ManualErrorPanel.Visibility = Visibility.Collapsed;
            ManualProbePanel.Visibility = Visibility.Collapsed;
            BtnRescan.Visibility = Visibility.Visible;
            TxtScanRangeHint.Text = _autoRangeHint;
            StartAutoScan();
        }

        private void TxtManualHost_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtManualPlaceholder.Visibility = string.IsNullOrEmpty(TxtManualHost.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_manualError != null)
            {
                _manualError = null;
                TxtManualError.Text = "";
                ManualErrorPanel.Visibility = Visibility.Collapsed;
                UpdateScanView();
            }
        }

        private void TxtManualHost_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _ = ProbeManualAsync();
        }

        private void BtnManualProbe_Click(object sender, RoutedEventArgs e) => _ = ProbeManualAsync();

        private void BtnManualShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (RbManual.IsChecked != true)
            {
                RbManual.IsChecked = true;
                return;
            }
            TxtManualHost.Focus();
            TxtManualHost.SelectAll();
        }

        private async Task ProbeManualAsync()
        {
            if (!_isManualMode || _isManualProbing || _closed) return;
            var input = TxtManualHost.Text;
            if (!GatewayDiscoveryService.TryParseManualHost(input, out var origin))
            {
                Diagnostics.Logger.Warn($"[Gateway] 手动探测校验失败 reason=invalid-host input='{input}'");
                ShowManualError(T("Gateway_ManualInvalid", "请输入网关地址与端口，例如 192.168.1.10:8080。"));
                return;
            }
            _manualGeneration++;
            var generation = _manualGeneration;
            try { _manualCts?.Cancel(); } catch { }
            _manualCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _isManualProbing = true;
            _manualError = null;
            TxtManualError.Text = "";
            ManualErrorPanel.Visibility = Visibility.Collapsed;
            BtnManualProbe.IsEnabled = false;
            UpdateScanView();
            Diagnostics.Logger.Info($"[Gateway] 手动探测开始 origin={origin.AbsoluteUri}");
            try
            {
                var token = _manualCts.Token;
                var endpoints = GatewayDiscoveryService.BuildDefaultEndpoints(origin.Host, origin.Port, origin.Scheme);
                var probes = await Task.WhenAll(endpoints.Select(ep =>
                    _discovery.ProbeAsync(ep.Type, ep.PlaylistUri, null, token)));
                if (_closed || generation != _manualGeneration || !_isManualMode) return;
                _isManualProbing = false;
                _manualCts = null;
                BtnManualProbe.IsEnabled = true;
                var matched = false;
                var matchedCount = 0;
                foreach (var probe in probes)
                {
                    if (!ShouldDisplay(probe, manual: true)) continue;
                    AddOrUpdateProbe(probe);
                    matched = true;
                    matchedCount++;
                }
                if (!matched)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 手动探测未发现可用网关 origin={origin.Authority} probed={probes.Length}");
                    _manualError = F("Gateway_ManualNotFound", "在 {0} 上未检测到可用的 rtp2httpd 或 OmniIPTV 网关。", origin.Authority);
                }
                else
                {
                    Diagnostics.Logger.Info($"[Gateway] 手动探测完成 origin={origin.Authority} matched={matchedCount} probed={probes.Length}");
                }
                TxtManualError.Text = _manualError ?? "";
                ManualErrorPanel.Visibility = _manualError == null ? Visibility.Collapsed : Visibility.Visible;
                UpdateScanView();
            }
            catch (OperationCanceledException)
            {
                if (_closed || generation != _manualGeneration) return;
                _isManualProbing = false;
                _manualCts = null;
                BtnManualProbe.IsEnabled = true;
                UpdateScanView();
                Diagnostics.Logger.Info($"[Gateway] 手动探测已取消 origin={origin.Authority}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Gateway] 手动探测异常 origin={origin.Authority} error={ex.GetType().Name} message={ex.Message}");
                if (_closed || generation != _manualGeneration) return;
                _isManualProbing = false;
                _manualCts = null;
                BtnManualProbe.IsEnabled = true;
                ShowManualError(T("Gateway_ManualFailed", "无法完成探测，请确认地址格式与本机网络后重试。"));
            }
        }

        private void ShowManualError(string message)
        {
            _manualError = message;
            TxtManualError.Text = message;
            ManualErrorPanel.Visibility = Visibility.Visible;
            UpdateScanView();
        }

        private void ItemTokenBox_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is PasswordBox box && box.Tag is GatewayDiscoveryItem item &&
                !string.Equals(box.Password, item.RtpToken, StringComparison.Ordinal))
            {
                box.Password = item.RtpToken;
            }
        }

        private void ItemTokenBox_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not PasswordBox box || box.Password.Length == 0) return;
            // Clearing the visual control must not look like a user edit and erase the session
            // value. If the same card is loaded again, Loaded restores it from the item.
            _clearingTokenBoxes = true;
            try { box.Password = ""; }
            finally { _clearingTokenBoxes = false; }
        }

        private void ItemToken_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_clearingTokenBoxes) return;
            if (sender is not PasswordBox box || box.Tag is not GatewayDiscoveryItem item) return;
            if (item.IsImported) return;
            if (!string.Equals(item.RtpToken, box.Password, StringComparison.Ordinal))
            {
                item.RtpToken = box.Password;
                item.SetError("");
            }
        }

        private async void BtnRetryItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not GatewayDiscoveryItem item || item.IsImported || item.IsBusy)
                return;
            Diagnostics.Logger.Info($"[Gateway] 重新验证候选开始 type={item.Type} url={item.PlaylistUri.AbsoluteUri} hasToken={!string.IsNullOrEmpty(item.RtpToken)}");
            item.SetBusy(true);
            item.SetError("");
            try
            {
                var token = _lifetime.Token;
                var verifiedToken = item.Type == GatewayType.Rtp2Httpd ? item.RtpToken : null;
                var probe = await _discovery.ProbeAsync(item.Type, item.PlaylistUri,
                    verifiedToken, token);
                if (_closed) return;
                item.SetBusy(false);
                item.ApplyProbe(probe, verifiedToken);
                if (!probe.IsVerified)
                {
                    if (probe.AuthState == GatewayAuthState.TokenInvalid)
                        item.SetError(T("Gateway_Err_CredentialRejected", "网关拒绝了该密钥，请检查后重试。"));
                    else if (probe.Issue != GatewayProbeIssue.AccessDenied)
                        item.SetError(MapProbeIssue(probe.Issue));
                }
                UpdateScanView();
                Diagnostics.Logger.Debug($"[Gateway] 重新验证候选结束 type={item.Type} url={item.PlaylistUri.AbsoluteUri} verified={probe.IsVerified} auth={probe.AuthState} issue={probe.Issue} channels={probe.ChannelCount ?? 0}");
            }
            catch (OperationCanceledException)
            {
                Diagnostics.Logger.Debug($"[Gateway] 重新验证候选已取消 type={item.Type} url={item.PlaylistUri.AbsoluteUri}");
                if (!_closed) item.SetBusy(false);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Gateway] 重新验证候选异常 type={item.Type} url={item.PlaylistUri.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
                if (!_closed)
                {
                    item.SetBusy(false);
                    item.SetError(T("Gateway_Err_Unexpected", "操作未完成，请稍后重试。"));
                }
            }
        }

        private void BtnIgnoreItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not GatewayDiscoveryItem item || item.IsImported || item.IsBusy) return;
            _ignoredKeys.Add(item.Key);
            item.ClearTransientCredential();
            _items.Remove(item);
            UpdateScanView();
            Diagnostics.Logger.Info($"[Gateway] 已忽略候选 type={item.Type} url={item.PlaylistUri.AbsoluteUri}");
        }

        // ---- Import: fresh validation -> save -> standard load -> commit or rollback -----

        private async void BtnImportItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not GatewayDiscoveryItem item || !item.CanImport) return;
            var previousSourceUrl = _shell.CurrentSourceUrl;
            Diagnostics.Logger.Info($"[Gateway] 用户请求导入 type={item.Type} url={item.PlaylistUri.AbsoluteUri} name='{item.EditableName}' hasToken={!string.IsNullOrEmpty(item.RtpToken)}");
            _activeImports++;
            item.SetBusy(true);
            item.SetError("");
            try
            {
                GatewayImportResult result;
                try
                {
                    result = await _imports.ImportAsync(item.Type, item.PlaylistUri, item.EditableName,
                        item.Type == GatewayType.Rtp2Httpd ? item.RtpToken : null, _lifetime.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!_closed) item.SetError(T("Gateway_Err_InvalidRequest", "导入请求未完成，请重试。"));
                    return;
                }
                catch (Exception ex)
                {
                    Diagnostics.Logger.Error($"[Gateway] 导入异常 type={item.Type} url={item.PlaylistUri.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
                    if (!_closed) item.SetError(T("Gateway_Err_Unexpected", "操作未完成，请稍后重试。"));
                    return;
                }
                if (_closed) return;
                if (result.Outcome == GatewayImportOutcome.AlreadyImported)
                {
                    Diagnostics.Logger.Info($"[Gateway] 候选已导入，跳过重复导入 type={item.Type} url={item.PlaylistUri.AbsoluteUri} source='{result.Source?.Name}'");
                    item.MarkImported(existing: true);
                    UpdateScanView();
                    return;
                }
                if (!result.Success || result.Source == null)
                {
                    if (result.Outcome == GatewayImportOutcome.CredentialInvalid ||
                        result.Outcome == GatewayImportOutcome.CredentialRejected ||
                        result.Outcome == GatewayImportOutcome.AccessDenied)
                    {
                        item.InvalidateCredential();
                    }
                    item.SetBusy(false);
                    item.SetError(MapOutcome(result.Outcome));
                    Diagnostics.Logger.Warn($"[Gateway] 导入失败 type={item.Type} url={item.PlaylistUri.AbsoluteUri} outcome={result.Outcome} name='{item.EditableName}'");
                    return;
                }

                var source = result.Source;
                _shell.MenuActions.NotifySourcesChanged();
                bool loaded;
                try
                {
                    await _shell.LoadChannels(source.Url);
                    loaded = _shell.LastChannelLoadSucceeded;
                }
                catch (Exception ex)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 导入后标准加载异常 source='{source.Name}' url={source.Url} error={ex.GetType().Name} message={ex.Message}");
                    loaded = false;
                }
                if (loaded)
                {
                    _imports.CommitImported(source);
                    _shell.SourceLoader.UpdateLastSource("", source);
                    _shell.MenuActions.NotifySourcesChanged();
                    item.MarkImported();
                    UpdateScanView();
                    Diagnostics.Logger.Info($"[Gateway] 导入后频道加载成功 name='{source.Name}' url={source.Url} channels={result.ChannelCount}");
                    return;
                }

                var rolledBack = _imports.Rollback(source);
                if (rolledBack)
                {
                    _shell.CurrentSourceUrl = previousSourceUrl;
                    _shell.MenuActions.NotifySourcesChanged();
                }
                var failure = _shell.ChannelService?.LastGatewayFailure ?? GatewayPlaylistFailure.None;
                if (failure == GatewayPlaylistFailure.CredentialRejected ||
                    failure == GatewayPlaylistFailure.CredentialMissing ||
                    failure == GatewayPlaylistFailure.CredentialInvalid ||
                    failure == GatewayPlaylistFailure.AccessDenied)
                {
                    item.InvalidateCredential();
                }
                item.SetBusy(false);
                item.SetError(rolledBack ? MapStandardLoadFailure(failure) : T("Gateway_Err_RollbackFailed", "频道加载失败，且无法撤销源配置写入。请检查源列表与网络后重试。"));
                UpdateScanView();
                if (rolledBack)
                    Diagnostics.Logger.Warn($"[Gateway] 导入后频道加载失败，已回滚源配置 source='{source.Name}' url={source.Url} failure={failure} rolledBack=true");
                else
                    Diagnostics.Logger.Error($"[Gateway] 导入后频道加载失败且回滚失败 source='{source.Name}' url={source.Url} failure={failure} rolledBack=false");
            }
            finally
            {
                _activeImports--;
                if (!_closed && !item.IsImported) item.SetBusy(false);
            }
        }

        private static string MapProbeIssue(GatewayProbeIssue issue) => issue switch
        {
            GatewayProbeIssue.Timeout => T("Gateway_Err_Timeout", "网关响应超时，请确认网络后重试。"),
            GatewayProbeIssue.Unreachable => T("Gateway_Err_Unreachable", "网关当前不可达，请确认网络后重试。"),
            GatewayProbeIssue.AccessDenied => T("Gateway_Err_AccessDenied", "网关拒绝了请求。"),
            GatewayProbeIssue.EmptyPlaylist => T("Gateway_Err_EmptyPlaylist", "播放列表为空，没有可导入的频道。"),
            GatewayProbeIssue.NotPlaylist or GatewayProbeIssue.InvalidResponse =>
                T("Gateway_Err_InvalidPlaylist", "网关返回的内容不是有效的 M3U 播放列表，无法导入。"),
            GatewayProbeIssue.ResponseTooLarge => T("Gateway_Err_InvalidPlaylist", "网关返回的内容不是有效的 M3U 播放列表，无法导入。"),
            _ => T("Gateway_Err_StandardLoadFailed", "频道加载失败，已撤销源配置写入。请稍后重试。")
        };

        private static string MapOutcome(GatewayImportOutcome outcome) => outcome switch
        {
            GatewayImportOutcome.NameRequired => T("Gateway_Err_NameRequired", "请输入源名称。"),
            GatewayImportOutcome.CredentialInvalid => T("Gateway_Err_CredentialInvalid", "密钥无效或无法安全保存，请重新输入。"),
            GatewayImportOutcome.CredentialRejected => T("Gateway_Err_CredentialRejected", "网关拒绝了该密钥，请检查后重试。"),
            GatewayImportOutcome.AccessDenied => T("Gateway_Err_AccessDenied", "网关拒绝了请求。"),
            GatewayImportOutcome.Timeout => T("Gateway_Err_Timeout", "网关响应超时，请确认网络后重试。"),
            GatewayImportOutcome.Unreachable => T("Gateway_Err_Unreachable", "网关当前不可达，请确认网络后重试。"),
            GatewayImportOutcome.EmptyPlaylist => T("Gateway_Err_EmptyPlaylist", "播放列表为空，没有可导入的频道。"),
            GatewayImportOutcome.InvalidPlaylist => T("Gateway_Err_InvalidPlaylist", "网关返回的内容不是有效的 M3U 播放列表，无法导入。"),
            GatewayImportOutcome.SaveFailed => T("Gateway_Err_SaveFailed", "无法保存 M3U 源配置，请检查文件权限后重试。"),
            _ => T("Gateway_Err_InvalidRequest", "导入请求无效或已过期，请重试。")
        };

        private static string MapStandardLoadFailure(GatewayPlaylistFailure failure) => failure switch
        {
            GatewayPlaylistFailure.CredentialRejected => T("Gateway_Err_CredentialRejected", "网关拒绝了该密钥，请检查后重试。"),
            GatewayPlaylistFailure.CredentialMissing or GatewayPlaylistFailure.CredentialInvalid =>
                T("Gateway_Err_CredentialInvalid", "密钥无效或无法安全保存，请重新输入。"),
            GatewayPlaylistFailure.AccessDenied => T("Gateway_Err_AccessDenied", "网关拒绝了请求。"),
            GatewayPlaylistFailure.Timeout => T("Gateway_Err_Timeout", "网关响应超时，请确认网络后重试。"),
            GatewayPlaylistFailure.Unreachable => T("Gateway_Err_Unreachable", "网关当前不可达，请确认网络后重试。"),
            GatewayPlaylistFailure.EmptyPlaylist => T("Gateway_Err_EmptyPlaylist", "播放列表为空，没有可导入的频道。"),
            _ => T("Gateway_Err_StandardLoadFailed", "频道加载失败，已撤销源配置写入。请稍后重试。")
        };

        // ---- Presentation and lifetime -------------------------------------------------

        private void UpdateScanView()
        {
            if (_closed) return;
            if (_isScanning)
            {
                TxtScanState.Text = T("Gateway_Scanning", "正在扫描…");
                TxtScanSummary.Text = F("Gateway_ScanSummaryFormat", "已发现 {0} 个网关", _items.Count);
                BtnStopScan.Visibility = Visibility.Visible;
                if (!_pulseTimer.IsEnabled) _pulseTimer.Start();
            }
            else
            {
                _pulseTimer.Stop();
                ScanPulse.Opacity = 1.0;
                BtnStopScan.Visibility = Visibility.Collapsed;
                if (_isManualMode)
                {
                    TxtScanState.Text = _isManualProbing
                        ? T("Gateway_ManualProbing", "正在探测…")
                        : T("Gateway_ManualReady", "手动探测");
                    TxtScanSummary.Text = _isManualProbing
                        ? T("Gateway_ManualProbingSummary", "只检查你填写的网关地址")
                        : T("Gateway_ManualReadySummary", "适用于跨网段或自定义端口");
                }
                else if (_scanHadError)
                {
                    TxtScanState.Text = T("Gateway_ScanInterrupted", "扫描中断");
                    TxtScanSummary.Text = F("Gateway_ScanSummaryFormat", "已发现 {0} 个网关", _items.Count);
                }
                else if (_scanStopped)
                {
                    TxtScanState.Text = T("Gateway_ScanStopped", "扫描已停止");
                    TxtScanSummary.Text = F("Gateway_ScanSummaryFormat", "已发现 {0} 个网关", _items.Count);
                }
                else if (_scanFinished)
                {
                    TxtScanState.Text = T("Gateway_ScanDone", "扫描完成");
                    TxtScanSummary.Text = F("Gateway_ScanSummaryFormat", "已发现 {0} 个网关", _items.Count);
                }
                else
                {
                    TxtScanState.Text = T("Gateway_ScanReady", "准备扫描");
                    TxtScanSummary.Text = "";
                }
            }
            TxtResultsCount.Text = _items.Count > 0
                ? F("Gateway_CountFormat", "{0} 个网关", _items.Count)
                : "";
            var showEmpty = !_isScanning && !_isManualProbing && _items.Count == 0 && !_everHadResult &&
                ((_isManualMode && string.IsNullOrEmpty(_manualError)) || (!_isManualMode && _scanFinished));
            EmptyState.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Card_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not UIElement element || element.Opacity >= 1) return;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void BtnOpenChannels_Click(object sender, RoutedEventArgs e)
        {
            if (_activeImports == 0)
            {
                Diagnostics.Logger.Info("[Gateway] 用户打开频道列表并关闭发现窗口 action=open-channels");
                Close();
            }
            else Diagnostics.Logger.Debug($"[Gateway] 忽略关闭请求 reason=import-in-progress imports={_activeImports}");
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (_activeImports == 0)
            {
                Diagnostics.Logger.Info("[Gateway] 用户关闭发现窗口 action=close");
                Close();
            }
            else Diagnostics.Logger.Debug($"[Gateway] 忽略关闭请求 reason=import-in-progress imports={_activeImports}");
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _activeImports == 0)
            {
                e.Handled = true;
                Diagnostics.Logger.Info("[Gateway] 用户按 Esc 关闭发现窗口 action=escape");
                Close();
            }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            // Never tear down the credential owner while the standard loader is still using it.
            if (_activeImports > 0)
            {
                Diagnostics.Logger.Warn($"[Gateway] 关闭被阻止 reason=import-in-progress imports={_activeImports}");
                e.Cancel = true;
            }
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _closed = true;
            Diagnostics.Logger.Info($"[Gateway] 发现窗口已关闭 candidates={_items.Count} scanned={_everHadResult}");
            _scanGeneration++;
            _manualGeneration++;
            _pulseTimer.Stop();
            try { _lifetime.Cancel(); } catch { }
            try { _scanCts?.Cancel(); } catch { }
            try { _manualCts?.Cancel(); } catch { }
            _scanCts = null;
            _manualCts = null;
            foreach (var item in _items) item.ClearTransientCredential();
            _items.Clear();
            _ignoredKeys.Clear();
            try { _discovery.Dispose(); } catch { }
        }
    }
}
