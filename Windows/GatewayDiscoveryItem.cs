using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Ephemeral view state for one gateway card. Tokens entered here live only in memory
    /// until the import service seals an rtp2httpd credential into the saved source.
    /// </summary>
    public sealed class GatewayDiscoveryItem : INotifyPropertyChanged
    {
        private GatewayProbe _probe;
        private string _editableName;
        private string _rtpToken = "";
        private string _errorMessage = "";
        private bool _isBusy;
        private bool _isImported;
        private bool _isExistingImport;
        private bool _requiresReverification;
        private string? _verifiedToken;

        public GatewayDiscoveryItem(GatewayProbe probe)
        {
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
            _editableName = probe.DisplayName;
            _isExistingImport = GatewaySourceImportService.FindExisting(probe.PlaylistUri.AbsoluteUri)?.Gateway != null;
            if (_isExistingImport) _isImported = true;
            if (_isExistingImport)
                Diagnostics.Logger.Debug($"[Gateway] 候选已存在导入 type={probe.Type} url={probe.PlaylistUri.AbsoluteUri}");
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public GatewayProbe Probe => _probe;
        public GatewayType Type => _probe.Type;
        public Uri PlaylistUri => _probe.PlaylistUri;
        public string Key => Type + "|" + PlaylistUri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        public bool IsExistingImport => _isExistingImport;
        public bool IsImported => _isImported;
        public bool IsBusy => _isBusy;
        public bool CanEditToken => !_isBusy && !_isImported;
        public string RtpToken
        {
            get => _rtpToken;
            set
            {
                var next = value ?? "";
                if (string.Equals(_rtpToken, next, StringComparison.Ordinal)) return;
                _rtpToken = next;
                // A verified credential is bound to the exact value that was accepted. Once the
                // user edits it, importing must wait for a fresh probe of the new value.
                if (!_requiresReverification && Type == GatewayType.Rtp2Httpd &&
                    _probe.AuthState == GatewayAuthState.Authenticated)
                {
                    _requiresReverification = true;
                    Diagnostics.Logger.Debug($"[Gateway] 凭据已修改，需要重新验证 url={_probe.PlaylistUri?.AbsoluteUri ?? ""}");
                    RefreshAll();
                    return;
                }
                OnPropertyChanged(nameof(ImportTooltip));
            }
        }
        public string ErrorMessage => _errorMessage;
        public bool HasError => !string.IsNullOrEmpty(_errorMessage);

        public string EditableName
        {
            get => _editableName;
            set
            {
                var next = value ?? "";
                if (string.Equals(_editableName, next, StringComparison.Ordinal)) return;
                _editableName = next;
                OnPropertyChanged();
                NotifyActionState();
            }
        }

        public bool IsVerified => _probe.IsVerified && !_requiresReverification &&
            (Type != GatewayType.Rtp2Httpd ||
             _probe.AuthState != GatewayAuthState.Authenticated ||
             (!string.IsNullOrEmpty(_verifiedToken) &&
              string.Equals(_verifiedToken, _rtpToken, StringComparison.Ordinal)));
        /// <summary>
        /// Whether this card shows its r2h-token editor. A successfully authenticated key stays
        /// editable until import; changing it marks the card as awaiting re-verification.
        /// </summary>
        public bool RequiresRtpCredential => Type == GatewayType.Rtp2Httpd && !_isImported &&
            (_requiresReverification ||
             _probe.AuthState == GatewayAuthState.Authenticated ||
             _probe.AuthState == GatewayAuthState.TokenInvalid ||
             _probe.Issue == GatewayProbeIssue.AccessDenied);
        public bool ShowStandaloneRetry => !IsImported && !IsBusy && !RequiresRtpCredential;
        public bool OmniNeedsAdminAccess => Type == GatewayType.OmniIptvEngine &&
            _probe.IsIdentityConfirmed && _probe.Issue == GatewayProbeIssue.AccessDenied && !IsVerified;
        public bool CanImport => IsVerified && !IsImported && !IsBusy && !string.IsNullOrWhiteSpace(EditableName);
        public bool ShowNameEditor => IsVerified && !IsImported;
        public bool CanIgnore => !IsImported;
        public bool CanRetry => !IsImported && !IsBusy;
        public bool HasNote => !string.IsNullOrEmpty(NoteText);

        public string TypeDisplay => Type == GatewayType.Rtp2Httpd ? "rtp2httpd" : "OmniIPTV";
        public string HostPort => _probe.PlaylistUri.Authority;
        public string StatusGlyph => IsImported || IsVerified ? "✓" : RequiresRtpCredential ? "?" : "!";
        public string ImportButtonText => IsImported
            ? L("Gateway_Button_Imported", "已导入")
            : IsBusy ? L("Gateway_Button_Importing", "导入中…") : L("Gateway_Button_Import", "导入");

        public string StatusText
        {
            get
            {
                if (IsImported) return L("Gateway_Status_Imported", "已导入");
                if (IsBusy) return L("Gateway_Status_Busy", "正在处理…");
                if (IsVerified) return L("Gateway_Status_Verified", "已验证");
                if (_requiresReverification) return L("Gateway_Status_Reverify", "需要重新验证");
                if (OmniNeedsAdminAccess) return L("Gateway_Status_AdminRequired", "需要管理员鉴权");
                if (_probe.AuthState == GatewayAuthState.TokenInvalid) return L("Gateway_Status_TokenInvalid", "密钥无效");
                switch (_probe.Issue)
                {
                    case GatewayProbeIssue.AccessDenied:
                        return Type == GatewayType.Rtp2Httpd
                            ? L("Gateway_Status_NeedsToken", "需要 r2h-token")
                            : L("Gateway_Status_AdminRequired", "需要管理员鉴权");
                    case GatewayProbeIssue.EmptyPlaylist:
                        return L("Gateway_Status_NoChannels", "没有可导入频道");
                    case GatewayProbeIssue.NotPlaylist:
                        return L("Gateway_Status_NotPlaylist", "不是可用播放列表");
                    case GatewayProbeIssue.NotGateway:
                        return L("Gateway_Status_NotGateway", "不是可用网关");
                    case GatewayProbeIssue.Timeout:
                    case GatewayProbeIssue.Unreachable:
                        return L("Gateway_Status_Unreachable", "当前不可达");
                    case GatewayProbeIssue.ResponseTooLarge:
                        return L("Gateway_Status_ResponseTooLarge", "响应过大");
                    case GatewayProbeIssue.None:
                        return IsVerified ? L("Gateway_Status_Verified", "已验证") : L("Gateway_Status_Unverified", "尚未验证");
                    default:
                        return L("Gateway_Status_CheckFailed", "检查未通过");
                }
            }
        }

        public string InfoLine
        {
            get
            {
                if (IsVerified)
                {
                    var channels = _probe.ChannelCount.HasValue
                        ? string.Format(L("Gateway_Info_Channels", "{0} 个频道"), _probe.ChannelCount.Value)
                        : L("Gateway_Info_PlaylistValid", "播放列表有效");
                    if (_probe.EpgUri != null)
                        return string.Format(L("Gateway_Info_ChannelsEpg", "{0} · EPG 地址已声明"), channels);
                    return channels;
                }
                if (_probe.AuthState == GatewayAuthState.TokenInvalid)
                    return L("Gateway_Info_TokenInvalid", "网关拒绝了当前的 r2h-token，请修改后重试。");
                if (_requiresReverification)
                    return L("Gateway_Info_Reverify", "密钥已修改，请点击“重试”验证后再导入。");
                switch (_probe.Issue)
                {
                    case GatewayProbeIssue.AccessDenied when Type == GatewayType.Rtp2Httpd:
                        return L("Gateway_Info_WaitingToken", "输入此网关的 r2h-token 后点击“重试”，不会自动发送。");
                    case GatewayProbeIssue.AccessDenied when Type == GatewayType.OmniIptvEngine:
                        return L("Gateway_Info_AdminDenied", "网关当前不允许匿名读取播放列表。SrcBox 不索取或保存 Omni 管理员令牌。");
                    case GatewayProbeIssue.Timeout:
                        return L("Gateway_Info_Timeout", "响应超时，请确认网关与网络后重试。");
                    case GatewayProbeIssue.Unreachable:
                        return L("Gateway_Info_Unreachable", "当前不可达，请确认网关与网络后重试。");
                    case GatewayProbeIssue.EmptyPlaylist:
                        return L("Gateway_Info_NoChannels", "播放列表为空，没有可导入频道。");
                    case GatewayProbeIssue.NotPlaylist:
                    case GatewayProbeIssue.InvalidResponse:
                        return L("Gateway_Info_InvalidPlaylist", "该地址返回的内容不是有效的 M3U 播放列表。");
                    case GatewayProbeIssue.ResponseTooLarge:
                        return L("Gateway_Info_ResponseTooLarge", "播放列表响应过大，无法安全导入。");
                    case GatewayProbeIssue.HttpError:
                        return L("Gateway_Info_HttpError", "网关返回了错误响应，暂时无法读取播放列表，请稍后重试。");
                    default:
                        return L("Gateway_Info_Unverified", "尚未完成验证，可重试或忽略。");
                }
            }
        }

        public string NoteText
        {
            get
            {
                if (IsImported)
                    return _isExistingImport
                        ? L("Gateway_Note_Existing", "此网关已在 M3U 源列表中，无需重复添加。")
                        : L("Gateway_Note_Imported", "已加入 M3U 源列表，已切换到该源并按标准流程加载频道。");
                if (!IsVerified) return "";
                if (Type == GatewayType.Rtp2Httpd && _probe.AuthState == GatewayAuthState.Authenticated)
                    return L("Gateway_Note_RtpProtected", "播放、回看与刷新时会自动携带此密钥。密钥只在导入后通过 Windows DPAPI 加密保存在本机，不会写入发现缓存。");
                if (Type == GatewayType.OmniIptvEngine)
                    return L("Gateway_Note_Omni", "无需输入凭据。播放列表与 EPG 将按普通远程源加载，不携带任何管理令牌。");
                return L("Gateway_Note_RtpPublic", "匿名验证成功，无需密钥。将按普通远程 M3U 源加载，不保存任何凭据。");
            }
        }

        public string ImportTooltip
        {
            get
            {
                if (IsImported) return L("Gateway_Tip_Imported", "该网关已导入");
                if (IsBusy) return L("Gateway_Tip_Busy", "正在处理…");
                if (!IsVerified)
                {
                    if (OmniNeedsAdminAccess) return L("Gateway_Tip_AdminDenied", "网关当前拒绝匿名访问，无法自动导入");
                    if (RequiresRtpCredential)
                        return string.IsNullOrEmpty(RtpToken)
                            ? L("Gateway_Tip_TokenMissing", "请输入 r2h-token 并点击“重试”")
                            : L("Gateway_Tip_Verify", "请先验证密钥");
                    return L("Gateway_Tip_NotReady", "当前探测未通过，暂时无法导入");
                }
                if (string.IsNullOrWhiteSpace(EditableName)) return L("Gateway_Tip_NameRequired", "请输入源名称");
                return L("Gateway_Tip_Import", "注册为普通 M3U 源并加载频道");
            }
        }

        public Brush StatusForeground => GetBrush("StatusText");
        public Brush StatusBackground => GetBrush("StatusBackground");

        /// <param name="verifiedToken">The exact rtp credential snapshot used for this probe.</param>
        public void ApplyProbe(GatewayProbe probe, string? verifiedToken = null)
        {
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
            var authenticatedRtp = Type == GatewayType.Rtp2Httpd &&
                _probe.IsVerified && _probe.AuthState == GatewayAuthState.Authenticated;
            _verifiedToken = authenticatedRtp ? verifiedToken : null;
            _requiresReverification = authenticatedRtp &&
                !string.Equals(verifiedToken, _rtpToken, StringComparison.Ordinal);
            _errorMessage = "";
            if (!_isExistingImport) _isImported = false;
            RefreshAll();
        }

        public void SetBusy(bool busy)
        {
            _isBusy = busy;
            RefreshAll();
        }

        public void SetError(string message)
        {
            _errorMessage = message ?? "";
            OnPropertyChanged(nameof(ErrorMessage));
            OnPropertyChanged(nameof(HasError));
        }

        public void MarkImported(bool existing = false)
        {
            _isImported = true;
            _isExistingImport = _isExistingImport || existing;
            _rtpToken = "";
            _verifiedToken = null;
            _requiresReverification = false;
            _errorMessage = "";
            _isBusy = false;
            RefreshAll();
            Diagnostics.Logger.Debug($"[Gateway] 候选已标记导入 type={_probe.Type} url={_probe.PlaylistUri?.AbsoluteUri ?? ""} existing={existing}");
        }

        public void ClearTransientCredential()
        {
            _rtpToken = "";
            _verifiedToken = null;
            _requiresReverification = false;
        }

        /// <summary>After a rejected import, require the user to re-verify the editable key.</summary>
        public void InvalidateCredential()
        {
            if (Type != GatewayType.Rtp2Httpd || _isImported) return;
            _requiresReverification = true;
            Diagnostics.Logger.Warn($"[Gateway] 凭据失效，需要重新验证 type={_probe.Type} url={_probe.PlaylistUri?.AbsoluteUri ?? ""}");
            RefreshAll();
        }

        private void RefreshAll() => OnPropertyChanged(string.Empty);

        private void NotifyActionState()
        {
            OnPropertyChanged(nameof(CanImport));
            OnPropertyChanged(nameof(ShowNameEditor));
            OnPropertyChanged(nameof(ImportButtonText));
            OnPropertyChanged(nameof(ImportTooltip));
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private static string L(string key, string fallback) => ResxLocalizer.Get(key, fallback);

        private Brush GetBrush(string role)
        {
            var dark = false;
            if (Application.Current?.TryFindResource("AppBackgroundBrush") is SolidColorBrush bg)
                dark = (0.2126 * bg.Color.R + 0.7152 * bg.Color.G + 0.0722 * bg.Color.B) < 100;

            Color fg, background;
            if (IsImported || IsVerified)
            {
                fg = dark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(11, 122, 62);
                background = dark ? Color.FromArgb(52, 53, 199, 89) : Color.FromArgb(32, 53, 199, 89);
            }
            else if (RequiresRtpCredential && _probe.AuthState != GatewayAuthState.TokenInvalid)
            {
                // A protected candidate is a normal state, not an error: use amber until verified.
                fg = dark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(146, 83, 5);
                background = dark ? Color.FromArgb(52, 251, 191, 36) : Color.FromArgb(28, 245, 158, 11);
            }
            else
            {
                fg = dark ? Color.FromRgb(255, 138, 138) : Color.FromRgb(185, 28, 28);
                background = dark ? Color.FromArgb(54, 255, 107, 107) : Color.FromArgb(28, 215, 0, 0);
            }
            var brush = new SolidColorBrush(fg);
            brush.Freeze();
            var bgBrush = new SolidColorBrush(background);
            bgBrush.Freeze();
            return role == "StatusText" ? brush : bgBrush;
        }
    }
}
