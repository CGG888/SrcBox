using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Services.WebRemote.Voice;
using LibmpvIptvClient.Services.WebRemote.VodWeb;

namespace LibmpvIptvClient.Services.WebRemote
{
    public class WebRemoteServer : IDisposable
    {
        public VodWebController? VodHandler { get; set; }
        static readonly Lazy<byte[]> VodHtml = new(() => ReadVodAsset("SrcBox.VodWeb.vod.html"));
        static readonly Lazy<byte[]> VodCss = new(() => ReadVodAsset("SrcBox.VodWeb.vod.css"));
        static readonly Lazy<byte[]> VodJs = new(() => ReadVodAsset("SrcBox.VodWeb.vod.js"));
        static readonly Lazy<byte[]> VodPlayerHtml = new(() => ReadVodAsset("SrcBox.VodWeb.vodplayer.html"));
        static readonly Lazy<byte[]> VodHlsJs = new(() => ReadVodAsset("SrcBox.VodWeb.hls.min.js"));
        static readonly Lazy<byte[]> VodMpegtsJs = new(() => ReadVodAsset("SrcBox.VodWeb.mpegts.min.js"));
        static readonly Lazy<byte[]> VodPlayerCss = new(() => ReadVodAsset("SrcBox.VodWeb.vodplayer.css"));
        static readonly Lazy<byte[]> VodPlayerJs = new(() => ReadVodAsset("SrcBox.VodWeb.vodplayer.js"));

        static byte[] ReadVodAsset(string name)
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return Encoding.UTF8.GetBytes("/* SrcBox web asset unavailable */");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        private TcpListener? _tcpListener;
        private CancellationTokenSource? _cts;
        private readonly List<WebSocket> _clients = new();
        private readonly object _clientsLock = new();

        /// <summary>
        /// One send gate per connection. The receive loop dispatches every message without awaiting it,
        /// so a voice reply racing the one second status poll reached SendAsync twice at once; the managed
        /// websocket refuses the second call and that reply never went out. Sends are serialised per
        /// connection instead of holding up the read loop.
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, SemaphoreSlim> _sendGates = new();

        /// <summary>Timestamp of the last https handshake failure written to the log, throttled below.</summary>
        private DateTime _lastTlsFailureLoggedUtc = DateTime.MinValue;

        public bool IsRunning { get; private set; }
        public int Port { get; private set; }

        /// <summary>
        /// True when this process can really answer https on the shared port, which is what the settings
        /// panel turns into the QR code address. It is set by the startup self-check (and by any handshake
        /// that succeeds later), never merely because a certificate object exists: a certificate whose
        /// private key never reached the user key store is refused by SChannel on every connection, and an
        /// https address that cannot answer is worse than the plain http one it hides.
        /// </summary>
        public bool IsTlsAvailable { get; private set; }

        /// <summary>
        /// First byte of a TLS record (a handshake). Plain http always starts with an ASCII verb, so a
        /// single byte is enough to tell the two protocols apart on one shared port.
        /// </summary>
        internal const byte TlsHandshakePrefix = 0x16;

        internal static bool LooksLikeTlsHandshake(byte firstByte) => firstByte == TlsHandshakePrefix;

        /// <summary>
        /// Largest single text websocket message accepted. One 15 s voice upload is roughly 640 KB of
        /// base64, so this leaves room for a longer clip at a higher device rate while still refusing to
        /// buffer an unbounded frame. A message above the cap closes the connection; the page reconnects
        /// on its own and its reply watchdog reports the failure instead of waiting forever.
        /// </summary>
        internal const int MaxTextMessageBytes = 4 * 1024 * 1024;

        /// <summary>
        /// Largest accepted http request head. A client that opens a connection and never sends the blank
        /// line used to grow the head buffer without bound; anything above this is answered with 431.
        /// </summary>
        internal const int MaxRequestHeadBytes = 64 * 1024;

        /// <summary>
        /// How long the startup https self-check waits for its loopback round trip before the remote is
        /// advertised as plain http. A certificate SChannel refuses fails within milliseconds; the cap only
        /// exists so a wedged handshake cannot hold up startup.
        /// </summary>
        private static readonly TimeSpan TlsSelfCheckTimeout = TimeSpan.FromSeconds(2);

        /// <summary>Path prefix of the channel logo endpoint.</summary>
        internal const string LogoPathPrefix = "/logo/";

        /// <summary>Request line prefix the logo route is recognised by.</summary>
        private const string LogoRequestPrefix = "GET " + LogoPathPrefix;

        // 密码保护
        private bool _requirePassword;
        private string _password = "";
        // NEW-13: ConcurrentDictionary instead of HashSet + lock, eliminating data race.
        // Keyed by the connection itself: the old string key came from ws.SubProtocol, which is always
        // empty here, so one authenticated device silently unlocked every other client on the LAN.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, bool> _authenticatedClients = new();

        public Func<WebRemoteStatus>? GetStatusCallback { get; set; }
        public Func<List<WebRemoteChannelGroup>>? GetChannelsCallback { get; set; }
        public Func<string, DateTime?, bool, List<WebRemoteProgram>>? GetEpgCallback { get; set; }
        public Action? PlayCallback { get; set; }
        public Action? PauseCallback { get; set; }
        public Action? StopCallback { get; set; }
        public Action<double>? SetVolumeCallback { get; set; }
        public Action<string>? ChangeChannelCallback { get; set; }
        public Action? ExitCallback { get; set; }
        public Action? FullscreenCallback { get; set; }
        public Action? SwitchSourceCallback { get; set; }
        public Func<List<WebRemoteSource>>? GetSourcesCallback { get; set; }
        public Action<string>? SelectSourceCallback { get; set; }
        public Action<string, string>? AddSourceCallback { get; set; }
        public Action<string>? RemoveSourceCallback { get; set; }
        public Action<double>? SeekCallback { get; set; }
        public Action<double>? SeekReplayCallback { get; set; }
        public Func<WebRemoteReplay?>? GetReplayCallback { get; set; }
        public Action<double>? SetSpeedCallback { get; set; }
        public Action<bool>? SetTimeshiftCallback { get; set; }
        public Action<double>? SeekTimeshiftCallback { get; set; }
        public Func<WebRemoteTimeshift?>? GetTimeshiftCallback { get; set; }
        public Action<string, string, string, string>? ReplayProgramCallback { get; set; }
        public Func<List<WebRemoteReminder>>? GetRemindersCallback { get; set; }
        public Func<string, string, string, string, string, int, int?, string>? AddReminderCallback { get; set; }
        public Action<string>? CancelReminderCallback { get; set; }
        public Func<List<WebRemoteRecording>>? GetRecordingsCallback { get; set; }
        public Action<string>? StopRecordingCallback { get; set; }
        public Action<string>? DeleteRecordingCallback { get; set; }

        /// <summary>
        /// Voice pipeline entry point. The router itself lives in VoiceCommandRouter and is shared by the
        /// websocket action and the /api/voice endpoint, so both paths understand exactly the same
        /// sentences and the same user rules. A non-empty action runs that action directly.
        /// </summary>
        public Func<VoiceCommandContext, string, string, VoiceCommandReply>? VoiceCommandCallback { get; set; }

        /// <summary>
        /// Offline speech-to-text seam: audio in, recognised text out (null = recognition failed/unavailable).
        /// The page uploads one recorded utterance over the same websocket, so the phone needs no online
        /// speech service and the recognition engine stays outside the server. Wired by WebRemoteManager;
        /// when it is null the "voiceAudio" action answers with a readable message instead of silence.
        /// </summary>
        public Func<VoiceAudioClip, System.Threading.Tasks.Task<string?>>? VoiceAudioCallback { get; set; }

        /// <summary>Shared secret for /api/voice; empty disables the endpoint's token check (LAN only).</summary>
        private string _voiceToken = "";

        /// <summary>The token a phone-side shortcut has to pass as ?token=; empty when unset.</summary>
        public string VoiceToken => _voiceToken;

        public void SetVoiceToken(string? token) => _voiceToken = token ?? "";

        /// <summary>
        /// Starts the remote on a single port that speaks both plain http and https: the first byte of
        /// every connection decides which protocol the client uses. Android Chrome needs the https side
        /// before it treats the page as a secure context and offers to install it as an app, while the
        /// plain http side stays reachable on the very same address for the first visit.
        /// </summary>
        public void Start(int port, bool requirePassword = false, string password = "")
        {
            if (IsRunning) return;

            Port = port;
            _requirePassword = requirePassword;
            _password = password ?? "";
            _authenticatedClients.Clear();
            _cts = new CancellationTokenSource();

            var certificate = EnsureTlsCertificate();
            if (certificate == null)
            {
                Logger.Warn("[WebRemote] No certificate available, the remote will answer plain http only");
            }

            try
            {
                _tcpListener = new TcpListener(IPAddress.Any, port);

                // An instance that is killed or crashes leaves the connections it was serving on this port in
                // TIME_WAIT for a few minutes, and then a plain TcpListener refuses to bind (WSAEADDRINUSE):
                // the app keeps running with the phone locked out and a single error line in the log. Reusing
                // the address is what a server that has to survive a restart does.
                _tcpListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

                _tcpListener.Start();
                IsRunning = true;
                _ = Task.Run(() => AcceptClientsAsync(_tcpListener, _cts.Token));

                // Advertise https only after our own listener proved it can serve it: the access URL and
                // the QR code come from this flag, and a phone cannot open an address the process refuses.
                if (certificate != null) IsTlsAvailable = VerifyTlsServing();

                Logger.Info($"[WebRemote] WebRemote 服务已启动 port={port} tls={IsTlsAvailable}");
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] WebRemote 服务启动失败 port={port} error={ex.GetType().Name}: {ex.Message}");
                Stop();
            }
        }

        public void Stop()
        {
            if (!IsRunning && !IsTlsAvailable) return;

            _cts?.Cancel();
            lock (_clientsLock)
            {
                foreach (var ws in _clients.ToList())
                {
                    try { ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(); } catch { }
                }
                _clients.Clear();
            }
            _tcpListener?.Stop();
            _tcpListener = null;
            _sendGates.Clear();
            IsRunning = false;
            IsTlsAvailable = false;
            Logger.Info("[WebRemote] WebRemote 服务已停止");
        }

        /// <summary>
        /// The https certificate for new connections, asked from the certificate service on every
        /// handshake: that service reissues the material when the machine addresses change, which a cached
        /// certificate here would hide until the app restarted. The service caches the work, so the common
        /// case is a fingerprint comparison.
        /// </summary>
        private X509Certificate2? EnsureTlsCertificate()
        {
            if (!WebRemoteCertificateService.TryGetServerCertificate(out var certificate)) return null;

            return certificate;
        }

        /// <summary>
        /// Runs one real https round trip against our own listener before the access URL is built. The
        /// handshake goes through the same accept path a phone uses, so a certificate SChannel refuses (an
        /// ephemeral key in a process without a user key store, which is what a sandboxed or locked-down
        /// account ends up with) is detected here rather than on the phone, and the panel keeps offering the
        /// http address that does work.
        /// </summary>
        private bool VerifyTlsServing()
        {
            try
            {
                var probe = Task.Run(() =>
                {
                    try
                    {
                        using var client = new TcpClient();
                        client.Connect(IPAddress.Loopback, Port);
                        using var ssl = new SslStream(client.GetStream(), false, (_, _, _, _) => true)
                        {
                            ReadTimeout = (int)TlsSelfCheckTimeout.TotalMilliseconds
                        };
                        ssl.AuthenticateAsClient(new SslClientAuthenticationOptions
                        {
                            TargetHost = "localhost",
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                        });

                        // The smallest real answer the server has: it proves the request path runs on the
                        // TLS stream too, and reading it to the end lets the server close the connection
                        // instead of noticing a client that went away mid reply.
                        ssl.Write(Encoding.ASCII.GetBytes("GET /cert HTTP/1.0\r\nHost: localhost\r\n\r\n"));
                        ssl.Flush();

                        using var response = new MemoryStream();
                        var buffer = new byte[4096];
                        int read;
                        while (response.Length < MaxRequestHeadBytes && (read = ssl.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            response.Write(buffer, 0, read);
                        }

                        var bytes = response.ToArray();
                        return ssl.IsAuthenticated
                               && bytes.Length >= 5
                               && Encoding.ASCII.GetString(bytes, 0, 5) == "HTTP/";
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"[WebRemote] https self-check failed, advertising http only: {ex.GetBaseException().Message}");
                        return false;
                    }
                });

                if (probe.Wait(TlsSelfCheckTimeout)) return probe.Result;

                Logger.Warn($"[WebRemote] https self-check timed out after {TlsSelfCheckTimeout.TotalSeconds:F0}s, advertising http only");
                return false;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[WebRemote] https self-check could not run, advertising http only: {ex.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>
        /// Writes a failed https handshake at most once a minute. A certificate that SChannel refuses (an
        /// ephemeral key, which is what a process without access to the user key store ends up with) fails
        /// on every connection, and one line per phone visit buried the rest of the log.
        /// </summary>
        private void LogTlsHandshakeFailure(Exception ex)
        {
            var now = DateTime.UtcNow;
            if (now - _lastTlsFailureLoggedUtc < TimeSpan.FromMinutes(1)) return;

            _lastTlsFailureLoggedUtc = now;
            Logger.Warn($"[WebRemote] https handshake failed, the remote stays http only: {ex.Message}");
        }

        /// <summary>Pushes one typed event to every connected client (fire-and-forget, per-client timeout).</summary>
        public void BroadcastEvent(string type, object? data)
        {
            string payload;
            try
            {
                payload = JsonSerializer.Serialize(new { type, data }, new JsonSerializerOptions
                {
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
            }
            catch { return; }
            _ = Task.Run(async () =>
            {
                List<WebSocket> clients;
                lock (_clientsLock) clients = _clients.ToList();
                foreach (var ws in clients)
                {
                    if (ws.State != WebSocketState.Open) continue;
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await SendTextAsync(ws, payload, timeout.Token).ConfigureAwait(false);
                    }
                    catch { }
                }
            });
        }

        /// <summary>Sends one text frame, serialised with every other send on the same connection.</summary>
        private async Task SendTextAsync(WebSocket ws, string payload, CancellationToken ct)
        {
            var gate = _sendGates.GetOrAdd(ws, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(payload)), WebSocketMessageType.Text, true, ct);
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task AcceptClientsAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => HandleClientAsync(client, ct), ct);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex) { Logger.Error($"[WebRemote] Accept error: {ex.Message}"); }
            }
        }

        private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken ct)
        {
            using (tcpClient)
            {
                try
                {
                    var networkStream = tcpClient.GetStream();
                    networkStream.ReadTimeout = 5000;
                    tcpClient.ReceiveTimeout = 5000;

                    // Port unification: look at the first byte without consuming it, since a TLS client
                    // needs that byte to stay in the stream for the handshake.
                    var head = new byte[1];
                    bool useTls;
                    try
                    {
                        useTls = tcpClient.Client.Receive(head, 0, 1, SocketFlags.Peek) == 1
                                 && LooksLikeTlsHandshake(head[0]);
                    }
                    catch (SocketException)
                    {
                        return;
                    }

                    Logger.Debug($"[WebRemote] 客户端已连接 remote={tcpClient.Client.RemoteEndPoint} tls={useTls}");

                    Stream stream = networkStream;
                    if (useTls)
                    {
                        var certificate = EnsureTlsCertificate();
                        if (certificate == null)
                        {
                            Logger.Warn("[WebRemote] TLS client rejected: no certificate available");
                            return;
                        }

                        var ssl = new SslStream(networkStream, false);
                        try
                        {
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                            {
                                ServerCertificate = certificate,
                                ClientCertificateRequired = false,
                                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                            }, ct);
                        }
                        catch (Exception ex) when (ex is AuthenticationException || ex is IOException)
                        {
                            // A certificate whose key could not be stored in the user key store (security
                            // software or a sandboxed process) is refused by SChannel on every connection.
                            // One line a minute says so instead of one error per phone visit.
                            LogTlsHandshakeFailure(ex);
                            return;
                        }

                        // A handshake that completed proves the certificate is servable in this process
                        // after all, whatever the startup self-check raced with.
                        IsTlsAvailable = true;
                        stream = ssl;
                    }

                    // Read all HTTP headers first
                    var sb = new StringBuilder();
                    var buf = new byte[8192];
                    int read;

                    while ((read = await stream.ReadAsync(buf, 0, buf.Length)) > 0)
                    {
                        sb.Append(Encoding.UTF8.GetString(buf, 0, read));
                        if (sb.Length > MaxRequestHeadBytes)
                        {
                            Logger.Warn($"[WebRemote] Request head above {MaxRequestHeadBytes} bytes, connection closed");
                            await SendErrorAsync(stream, "431 Request Header Fields Too Large", ct);
                            return;
                        }
                        if (sb.ToString().Contains("\r\n\r\n")) break;
                    }

                    var request = sb.ToString();
                    Logger.Debug($"[WebRemote] Request length: {request.Length}, starts with: {request.Substring(0, Math.Min(20, request.Length)).Replace("\r\n", "\\r\\n")}");

                    // Check if it's a WebSocket upgrade request
                    bool isWebSocket = request.Contains("Upgrade:") && request.Contains("websocket");
                    Logger.Debug($"[WebRemote] Is WebSocket upgrade: {isWebSocket}");

                    if (isWebSocket)
                    {
                        await HandleWebSocketAsync(tcpClient, stream, request, ct);
                    }
                    else
                    {
                        await ServeHttpPageAsync(tcpClient, stream, request, ct);
                    }
                }
                catch (Exception ex) { Logger.Error($"[WebRemote] HandleClient error: {ex.Message}"); }
            }
        }

        private async Task ServeHttpPageAsync(TcpClient tcpClient, Stream stream, string request, CancellationToken ct)
        {
            try
            {
                // Check if it's a logo request
                var lines = request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                var firstLine = lines.Length > 0 ? lines[0] : "";
                if (firstLine.StartsWith(LogoRequestPrefix, StringComparison.Ordinal))
                {
                    await ServeLogoAsync(tcpClient, stream, firstLine, ct);
                    return;
                }

                // PWA: CA certificate download, used before the phone can open the https address.
                // Served in DER, PEM and Apple profile flavour because the three phone installers want
                // different files.
                var requestPath = RequestPath(firstLine);
                if (requestPath == "/vod" || requestPath == "/vod/" || requestPath.StartsWith("/vod/", StringComparison.Ordinal))
                {
                    await ServeVodWebAsync(tcpClient, stream, request, firstLine, requestPath, ct);
                    return;
                }
                // Keep old bookmarks usable after the public VOD route was renamed.
                if (requestPath == "/oil-ui" || requestPath.StartsWith("/oil-ui/", StringComparison.Ordinal))
                {
                    var location = "/vod" + requestPath.Substring("/oil-ui".Length);
                    var redirect = Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {location}\r\nCache-Control: no-store\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(redirect, ct);
                    await stream.FlushAsync(ct);
                    return;
                }
                if (requestPath is "/cert" or "/cert.crt" or "/cert.der")
                {
                    await ServeCertificateAsync(tcpClient, stream, ct);
                    return;
                }

                if (requestPath == "/cert.pem")
                {
                    await ServeCertificatePemAsync(tcpClient, stream, ct);
                    return;
                }

                if (requestPath is "/cert.mobileconfig" or "/profile.mobileconfig")
                {
                    await ServeCertificateProfileAsync(tcpClient, stream, ct);
                    return;
                }

                // PWA: manifest.json
                if (firstLine.TrimStart().StartsWith("GET /manifest.json"))
                {
                    await ServeManifestAsync(tcpClient, stream, ct);
                    return;
                }

                // PWA: service worker
                if (firstLine.TrimStart().StartsWith("GET /sw.js"))
                {
                    await ServeServiceWorkerAsync(tcpClient, stream, ct);
                    return;
                }

                // PWA: favicon.ico
                if (firstLine.TrimStart().StartsWith("GET /favicon.ico"))
                {
                    await ServeFaviconAsync(tcpClient, stream, ct);
                    return;
                }

                // PWA: app icons
                if (firstLine.TrimStart().StartsWith("GET /icons/"))
                {
                    await ServeIconAsync(tcpClient, stream, firstLine, ct);
                    return;
                }

                // Voice endpoint: a phone-side assistant (ColorOS shortcut, Tasker, an Apple shortcut)
                // can drive the player without opening the page at all. Read-only GET, LAN clients only.
                if (requestPath == "/api/voice")
                {
                    await ServeVoiceApiAsync(tcpClient, stream, firstLine, ct);
                    return;
                }

                Logger.Debug("[WebRemote] Sending HTML page");
                var lang = ParseAcceptLanguage(request);
                var html = GetRemoteHtml(lang, IsTlsAvailable ? Port : 0);
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n";
                var headerBuf = Encoding.UTF8.GetBytes(header);
                var bodyBuf = Encoding.UTF8.GetBytes(html);
                await stream.WriteAsync(headerBuf, ct);
                await stream.WriteAsync(bodyBuf, ct);
                Logger.Debug("[WebRemote] HTML page sent");
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] ServeHttpPage error: {ex.Message}");
            }
            finally { tcpClient.Close(); }
        }

        /// <summary>
        /// True when a /logo/ request may be served: the target must be an image inside the logo cache
        /// directory or the application directory. Without this the endpoint handed out any readable file
        /// on the machine to anyone on the LAN.
        /// </summary>
        public static bool IsAllowedLogoPath(string? filePath)
            => IsServableLogoImage(filePath) && IsInsideAllowedLogoRoot(filePath);

        /// <summary>True when the path is an image type the page can render.</summary>
        public static bool IsServableLogoImage(string? filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath)) return false;
                var ext = Path.GetExtension(Path.GetFullPath(filePath)).ToLowerInvariant();
                return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";
            }
            catch { return false; }
        }

        /// <summary>True when the path lives inside the logo cache or the application directory.</summary>
        public static bool IsInsideAllowedLogoRoot(string? filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath)) return false;

                var full = Path.GetFullPath(filePath);
                foreach (var root in AllowedLogoRoots())
                {
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                 + Path.DirectorySeparatorChar;
                    if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            catch { return false; }
        }

        static string[] AllowedLogoRoots()
        {
            string cache = "", baseDir = "", exeDir = "";
            try { cache = LibmpvIptvClient.Services.LogoCacheService.Instance.CacheDirectory; } catch { }
            try { baseDir = AppContext.BaseDirectory; } catch { }
            try { exeDir = Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "") ?? ""; } catch { }
            return new[] { cache, baseDir, exeDir };
        }

        /// <summary>
        /// The file a /logo/ request asks for, or null when the request line carries no path. The query
        /// string is dropped: a cache busting suffix used to turn every logo request into a 404 that the
        /// browser then cached for an hour.
        /// </summary>
        internal static string? LogoFilePathFromRequest(string request)
        {
            var path = RequestPath(request);
            if (!path.StartsWith(LogoPathPrefix, StringComparison.Ordinal)) return null;

            var file = Uri.UnescapeDataString(path.Substring(LogoPathPrefix.Length));
            return file.Length == 0 ? null : file;
        }

        /// <summary>
        /// Content type of a logo file. Both bmp and ico pass <see cref="IsServableLogoImage"/>, so they
        /// need a real image type: browsers no longer sniff images sent as application/octet-stream.
        /// </summary>
        internal static string LogoContentType(string filePath)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                ".ico" => "image/x-icon",
                _ => "application/octet-stream"
            };
        }

        private async Task ServeLogoAsync(TcpClient? tcpClient, Stream stream, string request, CancellationToken ct)
        {
            try
            {
                // Parse: GET /logo/<encoded_path>
                var filePath = LogoFilePathFromRequest(request);
                if (string.IsNullOrEmpty(filePath))
                {
                    await SendErrorAsync(stream, "400 Bad Request", ct);
                    return;
                }

                Logger.Debug($"[WebRemote] Logo request: {filePath}");

                // The endpoint used to serve whatever path the client asked for, so anyone on the LAN could
                // read arbitrary files (settings, credentials, ...). Only images from the logo cache or the
                // application directory are served now.
                if (!IsInsideAllowedLogoRoot(filePath))
                {
                    Logger.Warn($"[WebRemote] 拒绝非台标缓存目录的 /logo/ 请求: {filePath}");
                    await SendErrorAsync(stream, "403 Forbidden", ct);
                    return;
                }

                // Inside the cache the <sha1>.neg marker records a logo that could not be downloaded; it is
                // not an image, so it answers "no logo" instead of filling the log with refusals.
                if (!IsServableLogoImage(filePath))
                {
                    Logger.Debug($"[WebRemote] 无台标可服务: {filePath}");
                    await SendLogoMissingAsync(stream, ct);
                    return;
                }

                if (!File.Exists(filePath))
                {
                    Logger.Warn($"[WebRemote] Logo file not found: {filePath}");
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var contentType = LogoContentType(filePath);

                var fileBytes = await File.ReadAllBytesAsync(filePath, ct);
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {fileBytes.Length}\r\nCache-Control: max-age=86400\r\nConnection: close\r\n\r\n";
                var headerBuf = Encoding.UTF8.GetBytes(header);
                await stream.WriteAsync(headerBuf, ct);
                await stream.WriteAsync(fileBytes, ct);
                Logger.Debug($"[WebRemote] Logo served: {filePath} ({fileBytes.Length} bytes)");
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] ServeLogo error: {ex.Message}");
            }
            finally { if (tcpClient != null) tcpClient.Close(); }
        }

        /// <summary>True when the page reported this voice stage.</summary>
        internal static bool HasVoiceStage(string message, string stage)
            => message.Contains($"\"stage\":\"{stage}\"", StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the page attached this detail to its voice report.</summary>
        internal static bool HasVoiceDetail(string message, string detail)
            => message.Contains($"\"detail\":\"{detail}\"", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// True when a browser voice report describes a failure rather than routine progress. The mic
        /// stage is reported both when the permission prompt was granted and when the user refused it, and
        /// the record stage carries "max" when the 15 second cap truncated the clip.
        /// </summary>
        internal static bool IsVoiceProblem(string? message)
        {
            if (string.IsNullOrEmpty(message)) return false;

            if (HasVoiceStage(message, "mic")) return !HasVoiceDetail(message, "granted");
            if (HasVoiceStage(message, "record")) return HasVoiceDetail(message, "max");

            return HasVoiceStage(message, "stall")
                || HasVoiceStage(message, "start-error")
                || HasVoiceStage(message, "error");
        }

        /// <summary>Answers "this logo does not exist" without a body, and lets the browser cache the
        /// failure so a page full of failed logos does not retry them on every refresh.</summary>
        private async Task SendLogoMissingAsync(Stream stream, CancellationToken ct)
        {
            var header = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nCache-Control: max-age=3600\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
        }

        private async Task SendErrorAsync(Stream stream, string message, CancellationToken ct)
        {
            var body = $"<html><body><h1>{message}</h1></body></html>";
            var header = $"HTTP/1.1 {message}\r\nContent-Type: text/html\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n";
            var headerBuf = Encoding.UTF8.GetBytes(header);
            var bodyBuf = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(headerBuf, ct);
            await stream.WriteAsync(bodyBuf, ct);
        }

        /// <summary>
        /// LAN-only check for /api/voice. The endpoint has no websocket handshake to carry the session, so
        /// it relies on the token plus this address filter: a peer that is not on a private/loopback range
        /// is refused outright.
        /// </summary>
        internal static bool IsPrivateAddress(string? remoteAddress)
            => !IPAddress.TryParse(remoteAddress, out var ip) || IPAddress.IsLoopback(ip) || IsPrivateRange(ip);

        private static bool IsPrivateRange(IPAddress ip)
        {
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                // APIPA and CGNAT join the three RFC1918 blocks the address helper already knows.
                if (bytes[0] == 169 && bytes[1] == 254) return true;
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true;
                return WebRemoteAddressHelper.IsPrivateRange(ip.ToString());
            }

            // IPv6: unique local (fc00::/7) and link local (fe80::/10) are the LAN equivalents.
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
                var b = ip.GetAddressBytes();
                return (b[0] & 0xFE) == 0xFC;
            }

            return false;
        }

        /// <summary>
        /// GET /api/voice?text=换到1台&amp;token=... runs one spoken sentence, and
        /// GET /api/voice?action=channel&amp;target=1 does the same without natural language, which is how a
        /// phone assistant maps a fixed phrase onto a fixed channel. ?dry=1 returns the candidates instead
        /// of acting, so a shortcut can show a menu.
        /// </summary>
        private async Task ServeVoiceApiAsync(TcpClient tcpClient, Stream stream, string requestLine, CancellationToken ct)
        {
            try
            {
                var remote = tcpClient.Client.RemoteEndPoint as IPEndPoint;
                if (!IsPrivateAddress(remote?.Address.ToString()))
                {
                    Logger.Warn($"[WebRemote] 拒绝语音 API 请求 reason=non_private_address remote={remote?.Address}");
                    await WriteVoiceJsonAsync(stream, 403, "Forbidden", new { success = false, error = "forbidden" }, ct);
                    return;
                }

                var query = QueryValues(requestLine);
                var token = query.TryGetValue("token", out var tokenValue) ? tokenValue : "";
                var requireToken = !string.IsNullOrEmpty(_voiceToken);
                if (requireToken && !string.Equals(token, _voiceToken, StringComparison.Ordinal))
                {
                    Logger.Warn("[WebRemote] 拒绝语音 API 请求 reason=token_mismatch");
                    await WriteVoiceJsonAsync(stream, 401, "Unauthorized", new { success = false, error = "unauthorized" }, ct);
                    return;
                }

                if (VoiceCommandCallback == null)
                {
                    Logger.Warn("[WebRemote] 语音 API 请求失败 reason=not_ready");
                    await WriteVoiceJsonAsync(stream, 503, "Service Unavailable", new { success = false, error = "not_ready" }, ct);
                    return;
                }

                var text = query.TryGetValue("text", out var textValue) ? textValue : "";
                var action = query.TryGetValue("action", out var actionValue) ? actionValue : "";
                var target = query.TryGetValue("target", out var targetValue) ? targetValue : "";
                if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(action))
                {
                    Logger.Debug("[WebRemote] 语音 API 请求失败 reason=missing_text");
                    await WriteVoiceJsonAsync(stream, 400, "Bad Request", new { success = false, error = "missing_text" }, ct);
                    return;
                }

                var dry = query.TryGetValue("dry", out var dryValue)
                          && (dryValue == "1" || dryValue.Equals("true", StringComparison.OrdinalIgnoreCase));
                var context = new VoiceCommandContext
                {
                    Text = string.IsNullOrWhiteSpace(text) ? target : text,
                    Lang = query.TryGetValue("lang", out var langValue) && !string.IsNullOrWhiteSpace(langValue)
                        ? langValue
                        : ParseAcceptLanguage(query.TryGetValue("accept", out var acceptValue) ? acceptValue : ""),
                    DryRun = dry
                };

                Logger.Debug($"[WebRemote] 语音 API 请求 action={action} textChars={text.Length} targetChars={target.Length} lang={context.Lang} dryRun={dry}");
                var reply = VoiceCommandCallback(context, action, target);
                Logger.Debug($"[WebRemote] 语音 API 返回 action={action} verb={reply.Verb} success={reply.Success} executed={reply.Executed} options={reply.Options?.Count ?? 0}");
                await WriteVoiceJsonAsync(stream, 200, "OK", reply, ct);
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] /api/voice error: {ex.Message}");
            }
            finally { tcpClient.Close(); }
        }

        private static async Task WriteVoiceJsonAsync(Stream stream, int status, string reason, object payload, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(json), ct);
        }

        /// <summary>Parses the query string of a request line into decoded key/value pairs.</summary>
        internal static Dictionary<string, string> QueryValues(string requestLine)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var line = requestLine ?? "";
            var mark = line.IndexOf('?');
            if (mark < 0) return result;
            var query = line[(mark + 1)..];
            var space = query.IndexOf(' ');
            if (space >= 0) query = query[..space];
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
                var value = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                if (key.Length > 0) result[key] = value;
            }
            return result;
        }

        private async Task ServeManifestAsync(TcpClient? tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var manifest = @"{
  ""id"": ""/"",
  ""name"": ""SrcBox Remote"",
  ""short_name"": ""SrcBox"",
  ""description"": ""SrcBox IPTV Remote Control"",
  ""start_url"": ""/"",
  ""scope"": ""/"",
  ""display"": ""standalone"",
  ""display_override"": [""standalone"", ""minimal-ui""],
   ""background_color"": ""#f5eee4"",
   ""theme_color"": ""#f5eee4"",
  ""orientation"": ""portrait"",
  ""icons"": [
    { ""src"": ""/icons/icon-192.png"", ""sizes"": ""192x192"", ""type"": ""image/png"", ""purpose"": ""any"" },
    { ""src"": ""/icons/icon-512.png"", ""sizes"": ""512x512"", ""type"": ""image/png"", ""purpose"": ""any"" },
    { ""src"": ""/icons/maskable-512.png"", ""sizes"": ""512x512"", ""type"": ""image/png"", ""purpose"": ""maskable"" }
  ],
  ""categories"": [""entertainment"", ""utilities""],
  ""lang"": ""en"",
  ""prefer_related_applications"": false
}";
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/manifest+json; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(manifest)}\r\nCache-Control: max-age=86400\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(manifest), ct);
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeManifest error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        private async Task ServeVodWebAsync(TcpClient? tcpClient, Stream stream, string request, string firstLine, string requestPath, CancellationToken ct)
        {
            try
            {
                var parts = firstLine.Split(' ');
                var method = parts.Length > 0 ? parts[0] : "";
                var isGet = method.Equals("GET", StringComparison.OrdinalIgnoreCase);
                var isHead = method.Equals("HEAD", StringComparison.OrdinalIgnoreCase);
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && requestPath == "/vod/progress")
                {
                    await ServeVodProgressAsync(stream, request, ct).ConfigureAwait(false);
                    return;
                }
                if (isGet && requestPath == "/vod/player/state")
                {
                    var stateToken = RequestQueryValue(firstLine, "token");
                    if (!string.IsNullOrWhiteSpace(stateToken))
                    {
                        try { stateToken = Uri.UnescapeDataString(stateToken!); } catch { stateToken = null; }
                    }
                    var reply = VodHandler?.GetPlayerState(stateToken) ?? new VodWebReply(false, Code: "vod_disabled");
                    await WriteVodReplyAsync(stream, reply, ct).ConfigureAwait(false);
                    return;
                }
                if (isGet && requestPath == "/vod/player/skip")
                {
                    var skipToken = RequestQueryValue(firstLine, "token");
                    if (!string.IsNullOrWhiteSpace(skipToken))
                    {
                        try { skipToken = Uri.UnescapeDataString(skipToken!); } catch { skipToken = null; }
                    }
                    var skipReply = VodHandler?.GetPlayerSkip(skipToken) ?? new VodWebReply(false, Code: "vod_disabled");
                    await WriteVodReplyAsync(stream, skipReply, ct).ConfigureAwait(false);
                    return;
                }
                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                    && (requestPath == "/vod/player/switch" || requestPath == "/vod/player/skip"))
                {
                    await ServeVodPlayerActionAsync(stream, request, requestPath, ct).ConfigureAwait(false);
                    return;
                }
                if (!isGet && !isHead)
                {
                    var bad = Encoding.ASCII.GetBytes("HTTP/1.1 405 Method Not Allowed\r\nAllow: GET, HEAD\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(bad, ct);
                    await stream.FlushAsync(ct);
                    return;
                }

                const string posterPrefix = "/vod/poster/";
                if (requestPath.StartsWith(posterPrefix, StringComparison.Ordinal))
                {
                    if (VodHandler == null) return;
                    var ticket = requestPath.Substring(posterPrefix.Length).TrimEnd('/');
                    await VodHandler.Poster.ServeAsync(stream, ticket, isHead, ct).ConfigureAwait(false);
                    return;
                }

                const string streamPrefix = "/vod/hls/";
                if (requestPath.StartsWith(streamPrefix, StringComparison.Ordinal))
                {
                    if (VodHandler == null) return;
                    var ticket = requestPath.Substring(streamPrefix.Length).TrimEnd('/');
                    var target = RequestQueryValue(firstLine, "u");
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        try { target = Uri.UnescapeDataString(target!); } catch { target = null; }
                    }
                    var range = RequestHeaderValue(request, "Range");
                    await VodHandler.Stream.ServeAsync(stream, ticket, target, range, isHead, ct).ConfigureAwait(false);
                    return;
                }

                byte[] body;
                string contentType;
                string cacheControl;
                switch (requestPath)
                {
                    case "/vod":
                    case "/vod/":
                        body = VodHtml.Value; contentType = "text/html; charset=utf-8"; cacheControl = "no-store"; break;
                    case "/vod/vod.css":
                        body = VodCss.Value; contentType = "text/css; charset=utf-8"; cacheControl = "no-cache"; break;
                    case "/vod/vod.js":
                        body = VodJs.Value; contentType = "text/javascript; charset=utf-8"; cacheControl = "no-cache"; break;
                    case "/vod/player":
                    case "/vod/player/":
                        body = VodPlayerHtml.Value; contentType = "text/html; charset=utf-8"; cacheControl = "no-store"; break;
                    case "/vod/hls.js":
                        body = VodHlsJs.Value; contentType = "application/javascript; charset=utf-8"; cacheControl = "public, max-age=86400"; break;
                    case "/vod/mpegts.js":
                        body = VodMpegtsJs.Value; contentType = "application/javascript; charset=utf-8"; cacheControl = "public, max-age=86400"; break;
                    case "/vod/player.css":
                        body = VodPlayerCss.Value; contentType = "text/css; charset=utf-8"; cacheControl = "no-cache"; break;
                    case "/vod/player.js":
                        body = VodPlayerJs.Value; contentType = "application/javascript; charset=utf-8"; cacheControl = "no-cache"; break;
                    default:
                        body = Encoding.UTF8.GetBytes("Not found");
                        var notFound = $"HTTP/1.1 404 Not Found\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(notFound), ct);
                        if (isGet) await stream.WriteAsync(body, ct);
                        await stream.FlushAsync(ct);
                        return;
                }

                var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: {cacheControl}\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
                if (isGet) await stream.WriteAsync(body, ct);
                await stream.FlushAsync(ct);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] VodWeb page error: {ex.Message}");
            }
            finally
            {
                tcpClient?.Close();
            }
        }

        private async Task ServeServiceWorkerAsync(TcpClient? tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var sw = @"
// SrcBox Web Remote Service Worker
var CACHE_NAME = 'srcbox-remote-v12';
var STATIC_ASSETS = [
  '/',
  '/manifest.json'
];

self.addEventListener('install', function(event) {
  event.waitUntil(
    caches.open(CACHE_NAME).then(function(cache) {
      return cache.addAll(STATIC_ASSETS);
    })
  );
  self.skipWaiting();
});

self.addEventListener('activate', function(event) {
  event.waitUntil(
    caches.keys().then(function(cacheNames) {
      return Promise.all(
        cacheNames.filter(function(name) {
          return name !== CACHE_NAME;
        }).map(function(name) {
          return caches.delete(name);
        })
      );
    })
  );
  self.clients.claim();
});

self.addEventListener('fetch', function(event) {
  // Skip non-GET requests
  if (event.request.method !== 'GET') return;

  // Skip WebSocket and logo requests
  var url = event.request.url;
  if (url.includes('/ws') || url.includes('/logo/') || url.includes('/icons/')) return;
  var pathname = new URL(url).pathname;
  if (pathname === '/vod' || pathname.indexOf('/vod/') === 0) return;

  // The page itself is served network-first: a rebuilt remote UI has to reach the phone on the
  // next refresh, and the cached copy is only the offline fallback. Everything else stays
  // cache-first so a PWA launch keeps working without the app running.
  if (event.request.mode === 'navigate') {
    event.respondWith(
      fetch(event.request).then(function(networkResponse) {
        if (networkResponse && networkResponse.status === 200) {
          var responseClone = networkResponse.clone();
          caches.open(CACHE_NAME).then(function(cache) {
            cache.put('/', responseClone);
          });
        }
        return networkResponse;
      }).catch(function() {
        return caches.match('/').then(function(cached) {
          return cached || caches.match(event.request);
        });
      })
    );
    return;
  }

  event.respondWith(
    caches.match(event.request).then(function(response) {
      if (response) return response;
      return fetch(event.request).then(function(networkResponse) {
        // Cache successful responses
        if (networkResponse && networkResponse.status === 200) {
          var responseClone = networkResponse.clone();
          caches.open(CACHE_NAME).then(function(cache) {
            cache.put(event.request, responseClone);
          });
        }
        return networkResponse;
      }).catch(function() {
        return new Response('Offline', { status: 503 });
      });
    })
  );
});
";
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/javascript; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(sw)}\r\nCache-Control: max-age=0\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(sw), ct);
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeServiceWorker error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        private async Task ServeIconAsync(TcpClient? tcpClient, Stream stream, string request, CancellationToken ct)
        {
            try
            {
                var parts = request.Split(' ');
                if (parts.Length < 2)
                {
                    await SendErrorAsync(stream, "400 Bad Request", ct);
                    return;
                }

                var name = parts[1].TrimStart('/');
                var query = name.IndexOf('?');
                if (query >= 0) name = name.Substring(0, query);
                if (name.StartsWith("icons/", StringComparison.OrdinalIgnoreCase)) name = name.Substring("icons/".Length);

                var pngData = WebRemoteIconProvider.GetIcon(name);
                if (pngData == null)
                {
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var header = $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {pngData.Length}\r\nCache-Control: max-age=86400\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(pngData, ct);
                Logger.Debug($"[WebRemote] Icon served: {name} ({pngData.Length} bytes)");
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeIcon error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        private async Task ServeFaviconAsync(TcpClient? tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var icoData = WebRemoteIconProvider.ReadAsset("srcbox.ico")
                              ?? WebRemoteIconProvider.ReadAsset("docs", "public", "srcbox.ico");
                if (icoData == null)
                {
                    Logger.Warn("[WebRemote] Favicon not found");
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var header = $"HTTP/1.1 200 OK\r\nContent-Type: image/x-icon\r\nContent-Length: {icoData.Length}\r\nCache-Control: max-age=86400\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(icoData, ct);
                Logger.Debug($"[WebRemote] Favicon served ({icoData.Length} bytes)");
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeFavicon error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        /// <summary>
        /// Hands out the CA certificate. Phones install it once (over http, which needs no trust yet),
        /// after which the https address counts as a secure context and the app can be installed.
        /// </summary>
        private async Task ServeCertificateAsync(TcpClient tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var der = WebRemoteCertificateService.GetRootCertificateDer();
                if (der == null || der.Length == 0)
                {
                    Logger.Warn("[WebRemote] CA certificate requested but not available");
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/x-x509-ca-cert\r\nContent-Length: {der.Length}\r\nContent-Disposition: attachment; filename=\"srcbox-ca.crt\"\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(der, ct);
                Logger.Debug($"[WebRemote] CA certificate served ({der.Length} bytes)");
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeCertificate error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        /// <summary>
        /// Accepts one browser-player progress report. Authentication is the scoped progress token
        /// issued by vodPlay, so the standalone player page does not need the WebSocket password.
        /// </summary>
        private async Task ServeVodProgressAsync(Stream stream, string request, CancellationToken ct)
        {
            var ok = false;
            string? code = null;
            try
            {
                if (VodHandler == null) code = "vod_disabled";
                else
                {
                    var body = await ReadRequestBodyAsync(stream, request, 8192, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    var root = doc.RootElement;
                    var token = root.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    double seconds = 0;
                    var hasSeconds = root.TryGetProperty("seconds", out var sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetDouble(out seconds);
                    double? duration = root.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number && dEl.TryGetDouble(out var dVal) && double.IsFinite(dVal) ? dVal : null;
                    var ended = root.TryGetProperty("ended", out var eEl) && eEl.ValueKind == JsonValueKind.True;
                    int? episode = root.TryGetProperty("episodeIndex", out var epEl) && epEl.ValueKind == JsonValueKind.Number && epEl.TryGetInt32(out var epVal) ? epVal : null;
                    int? line = root.TryGetProperty("lineIndex", out var lnEl) && lnEl.ValueKind == JsonValueKind.Number && lnEl.TryGetInt32(out var lnVal) ? lnVal : null;
                    int? generation = root.TryGetProperty("generation", out var gnEl) && gnEl.ValueKind == JsonValueKind.Number && gnEl.TryGetInt32(out var gnVal) ? gnVal : null;
                    if (!hasSeconds) code = "bad_position";
                    else
                    {
                        var reply = VodHandler.SaveProgress(token, seconds, duration, ended, episode, line, generation);
                        ok = reply.Ok;
                        code = reply.Code;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] vod progress failed: {ex.GetType().Name}: {ex.Message}");
                code = "bad_request";
            }
            var json = JsonSerializer.Serialize(new { ok, code }, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch { }
        }

        private async Task ServeVodPlayerActionAsync(Stream stream, string request, string requestPath, CancellationToken ct)
        {
            VodWebReply reply;
            try
            {
                if (VodHandler == null) reply = new VodWebReply(false, Code: "vod_disabled");
                else
                {
                    var body = await ReadRequestBodyAsync(stream, request, 16384, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    var root = doc.RootElement;
                    var token = root.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    if (requestPath == "/vod/player/skip")
                    {
                        var enabled = root.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
                        var intro = root.TryGetProperty("introSeconds", out var iEl) && iEl.ValueKind == JsonValueKind.Number && iEl.TryGetInt32(out var iVal) ? iVal : 0;
                        var outro = root.TryGetProperty("outroSeconds", out var oEl) && oEl.ValueKind == JsonValueKind.Number && oEl.TryGetInt32(out var oVal) ? oVal : 0;
                        reply = VodHandler.SavePlayerSkip(token, enabled, intro, outro);
                    }
                    else
                    {
                        var siteId = root.TryGetProperty("siteId", out var sEl) && sEl.ValueKind == JsonValueKind.String ? sEl.GetString() : null;
                        int? line = root.TryGetProperty("lineIndex", out var lEl) && lEl.ValueKind == JsonValueKind.Number && lEl.TryGetInt32(out var lVal) ? lVal : null;
                        int? episode = root.TryGetProperty("episodeIndex", out var eEl) && eEl.ValueKind == JsonValueKind.Number && eEl.TryGetInt32(out var eVal) ? eVal : null;
                        reply = await VodHandler.SwitchPlayerAsync(token, siteId, line, episode, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] player action failed: {ex.GetType().Name}: {ex.Message}");
                reply = new VodWebReply(false, Code: "bad_request");
            }
            await WriteVodReplyAsync(stream, reply, ct).ConfigureAwait(false);
        }

        private static async Task WriteVodReplyAsync(Stream stream, VodWebReply reply, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(new { ok = reply.Ok, code = reply.Code, data = reply.Data }, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch { }
        }

        private static async Task<string> ReadRequestBodyAsync(Stream stream, string request, int maxBytes, CancellationToken ct)
        {
            var headerEnd = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var body = headerEnd >= 0 ? request[(headerEnd + 4)..] : "";
            if (!int.TryParse(RequestHeaderValue(request, "Content-Length"), out var contentLength) || contentLength <= 0)
                return body;
            contentLength = Math.Min(contentLength, maxBytes);
            var have = Encoding.UTF8.GetByteCount(body);
            if (have >= contentLength) return body;
            var remaining = contentLength - have;
            var buffer = new byte[remaining];
            var offset = 0;
            while (offset < remaining)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, remaining - offset), ct).ConfigureAwait(false);
                if (read <= 0) break;
                offset += read;
            }
            return body + Encoding.UTF8.GetString(buffer, 0, offset);
        }

        internal static string? RequestQueryValue(string requestLine, string key)
        {
            if (string.IsNullOrEmpty(requestLine)) return null;
            var firstSpace = requestLine.IndexOf(' ');
            if (firstSpace < 0) return null;
            var rest = requestLine[(firstSpace + 1)..].Trim();
            var secondSpace = rest.IndexOf(' ');
            if (secondSpace >= 0) rest = rest[..secondSpace];
            var query = rest.IndexOf('?');
            if (query < 0 || query + 1 >= rest.Length) return null;
            foreach (var pair in rest[(query + 1)..].Split('&'))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(pair[..eq], key, StringComparison.OrdinalIgnoreCase)) return pair[(eq + 1)..];
            }
            return null;
        }

        internal static string? RequestHeaderValue(string request, string name)
        {
            if (string.IsNullOrEmpty(request)) return null;
            foreach (var line in request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (string.Equals(line[..colon].Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return line[(colon + 1)..].Trim();
            }
            return null;
        }

        /// <summary>
        /// Path of the request line without the query string, used to route the certificate downloads.
        /// </summary>
        internal static string RequestPath(string requestLine)
        {
            if (string.IsNullOrEmpty(requestLine)) return "";
            var firstSpace = requestLine.IndexOf(' ');
            if (firstSpace < 0) return "";
            var rest = requestLine[(firstSpace + 1)..].Trim();
            var secondSpace = rest.IndexOf(' ');
            if (secondSpace >= 0) rest = rest[..secondSpace];
            var query = rest.IndexOf('?');
            if (query >= 0) rest = rest[..query];
            return rest;
        }

        /// <summary>
        /// Hands out the CA certificate as PEM text: a few phone installers refuse the DER file.
        /// </summary>
        private async Task ServeCertificatePemAsync(TcpClient tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var pem = WebRemoteCertificateService.GetRootCertificatePem();
                if (string.IsNullOrEmpty(pem))
                {
                    Logger.Warn("[WebRemote] CA certificate requested but not available");
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var body = Encoding.UTF8.GetBytes(pem);
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/x-pem-file\r\nContent-Length: {body.Length}\r\nContent-Disposition: attachment; filename=\"srcbox-ca.pem\"\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(body, ct);
                Logger.Debug($"[WebRemote] CA certificate (pem) served ({body.Length} bytes)");
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeCertificatePem error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        /// <summary>
        /// Hands out an Apple configuration profile that installs the CA. On iOS this is the reliable
        /// way in: a bare .crt download often ends up in the Files app with nothing able to install it.
        /// </summary>
        private async Task ServeCertificateProfileAsync(TcpClient tcpClient, Stream stream, CancellationToken ct)
        {
            try
            {
                var profile = WebRemoteCertificateService.BuildRootCaProfile();
                if (string.IsNullOrEmpty(profile))
                {
                    Logger.Warn("[WebRemote] CA profile requested but not available");
                    await SendErrorAsync(stream, "404 Not Found", ct);
                    return;
                }

                var body = Encoding.UTF8.GetBytes(profile);
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/x-apple-aspen-config\r\nContent-Length: {body.Length}\r\nContent-Disposition: attachment; filename=\"srcbox-ca.mobileconfig\"\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
                await stream.WriteAsync(body, ct);
                Logger.Debug($"[WebRemote] CA profile served ({body.Length} bytes)");
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] ServeCertificateProfile error: {ex.Message}"); }
            finally { tcpClient.Close(); }
        }

        private async Task HandleWebSocketAsync(TcpClient tcpClient, Stream stream, string request, CancellationToken ct)
        {
            WebSocket? ws = null;
            try
            {
                // Parse WebSocket key for handshake
                var key = "";
                foreach (var line in request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                {
                    if (line.StartsWith("Sec-WebSocket-Key:"))
                    {
                        key = line.Substring(line.IndexOf(":") + 1).Trim();
                        break;
                    }
                }

                Logger.Debug($"[WebRemote] WebSocket key: {(string.IsNullOrEmpty(key) ? "NOT FOUND" : "found")}");

                if (string.IsNullOrEmpty(key))
                {
                    tcpClient.Close();
                    return;
                }

                // WebSocket handshake response
                var acceptKey = Convert.ToBase64String(System.Security.Cryptography.SHA1.Create()
                    .ComputeHash(Encoding.UTF8.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var handshake = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {acceptKey}\r\nSec-WebSocket-Version: 13\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(handshake), ct);

                // Create WebSocket from raw connection
                ws = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromMinutes(30));

                lock (_clientsLock) { _clients.Add(ws); }
                Logger.Info($"[WebRemote] WebSocket 客户端已连接 state={ws.State}");

                // Receive messages. One ReceiveAsync call is not one message: an 8 KB buffer only holds a
                // fragment, and the page uploads about 640 KB of base64 for a 15 s voice recording, so a
                // text frame has to be reassembled until the transport says EndOfMessage.
                var receiveBuf = new byte[8192];
                var messageBuffer = new MemoryStream();
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    try
                    {
                        var result = await ws.ReceiveAsync(new ArraySegment<byte>(receiveBuf), ct);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                            break;
                        }
                        if (result.MessageType != WebSocketMessageType.Text)
                        {
                            // The protocol has no binary frames: drop whatever was collected so a stray
                            // frame can never be glued onto the next text message.
                            messageBuffer.SetLength(0);
                            continue;
                        }

                        messageBuffer.Write(receiveBuf, 0, result.Count);
                        if (messageBuffer.Length > MaxTextMessageBytes)
                        {
                            Logger.Warn($"[WebRemote] WebSocket message above {MaxTextMessageBytes} bytes, closing the connection");
                            break;
                        }
                        if (!result.EndOfMessage) continue;

                        var msg = Encoding.UTF8.GetString(messageBuffer.GetBuffer(), 0, (int)messageBuffer.Length);
                        messageBuffer.SetLength(0);
                        HandleMessage(ws, msg, ct);
                    }
                    catch (WebSocketException) { break; }
                    catch (OperationCanceledException) { break; }
                }
            }
            catch (Exception ex) { Logger.Error($"[WebRemote] WebSocket error: {ex.Message}"); }
            finally
            {
                if (ws != null)
                {
                    lock (_clientsLock) { _clients.Remove(ws); }
                    // Force a fresh password prompt on reconnect instead of trusting a stale entry.
                    _authenticatedClients.TryRemove(ws, out _);
                    _sendGates.TryRemove(ws, out _);
                }
                try { tcpClient.Close(); } catch { }
            }
        }

        private async void HandleMessage(WebSocket ws, string message, CancellationToken ct)
        {
            try
            {
                Logger.Debug($"[WebRemote] Received message: {message}");
                var json = JsonSerializer.Deserialize<JsonElement>(message);
                if (!json.TryGetProperty("action", out var actionElem)) return;
                var action = actionElem.GetString() ?? "";
                Logger.Debug($"[WebRemote] Action: {action}");

                // 密码验证：除了 auth 动作外都需要验证
                if (_requirePassword && action != "auth")
                {
                    bool isAuth = _authenticatedClients.ContainsKey(ws); // NEW-13: lock-free, per connection
                    if (!isAuth)
                    {
                        Logger.Warn($"[WebRemote] Unauthorized access attempt: {action}");
                        var unauthorizedResp = JsonSerializer.Serialize(new { error = "Unauthorized", requireAuth = true });
                        await SendTextAsync(ws, unauthorizedResp, ct);
                        return;
                    }
                }

                object? result = null;

                switch (action)
                {
                    case "auth":
                    {
                        string? pwd = null;
                        if (json.TryGetProperty("password", out var pwdElem))
                            pwd = pwdElem.GetString();
                        bool ok = !string.IsNullOrEmpty(_password) && pwd == _password;
                        if (ok)
                        {
                            _authenticatedClients.TryAdd(ws, true); // NEW-13: lock-free, per connection
                            Logger.Info("[WebRemote] 客户端认证成功");
                        }
                        else
                        {
                            // Never log the value itself: the redactor only masks url style secrets and this
                            // line used to write the password in clear text into the log file.
                            Logger.Warn("[WebRemote] 客户端认证失败 reason=password_mismatch");
                        }
                        result = new { success = ok, requireAuth = _requirePassword };
                        break;
                    }

                    case "getStatus":
                        result = GetStatusCallback?.Invoke() ?? new WebRemoteStatus();
                        break;

                    // The phone reports why its microphone never opened (plain http origin, no recogniser,
                    // start() error). Without it a silent microphone and an ignored tap look identical from
                    // the desktop, and the log is the only place this can be read. Routine progress goes to
                    // Info instead: a phone that works fine produced ~180 of these lines a day at Warn.
                    case "voiceDiag":
                        if (IsVoiceProblem(message)) Logger.Warn($"[WebRemote] voiceDiag {message}");
                        else Logger.Info($"[WebRemote] voiceDiag {message}");
                        result = new { success = true };
                        break;

                    case "getChannels":
                        var groups = GetChannelsCallback?.Invoke() ?? new List<WebRemoteChannelGroup>();
                        Logger.Debug($"[WebRemote] getChannels returned {groups.Count} groups");
                        if (groups.Count > 0)
                        {
                            Logger.Debug($"[WebRemote] First group: {groups[0].Name}, channels: {groups[0].Channels.Count}");
                        }
                        result = new { groups, favorites = groups.FirstOrDefault(g => g.IsFavorites)?.Channels ?? new List<WebRemoteChannel>() };
                        break;

                    case "getEpg":
                        var channelId = "";
                        DateTime? filterDate = null;
                        var fullSchedule = false;
                        if (json.TryGetProperty("channelId", out var idElem))
                            channelId = idElem.GetString() ?? "";
                        if (json.TryGetProperty("date", out var dateElem) && dateElem.ValueKind == JsonValueKind.String)
                        {
                            var dateStr = dateElem.GetString();
                            if (!string.IsNullOrEmpty(dateStr) && DateTime.TryParse(dateStr, out var parsed))
                                filterDate = parsed;
                        }
                        // The timeshift strip asks for the whole schedule instead of one day, so the
                        // answer is echoed back with the flag and the page keeps it apart from the list.
                        if (json.TryGetProperty("full", out var fullElem) && fullElem.ValueKind == JsonValueKind.True)
                            fullSchedule = true;
                        result = new { channelId, full = fullSchedule, programs = GetEpgCallback?.Invoke(channelId, filterDate, fullSchedule) ?? new List<WebRemoteProgram>() };
                        break;

                    case "play":
                        PlayCallback?.Invoke();
                        result = new { success = true };
                        break;

                    case "pause":
                        PauseCallback?.Invoke();
                        result = new { success = true };
                        break;

                    case "stop":
                        StopCallback?.Invoke();
                        result = new { success = true };
                        break;

                    case "volume":
                        if (json.TryGetProperty("volume", out var volElem))
                            SetVolumeCallback?.Invoke(volElem.GetDouble());
                        result = new { success = true };
                        break;

                    case "channel":
                        if (json.TryGetProperty("channelId", out var chIdElem))
                            ChangeChannelCallback?.Invoke(chIdElem.GetString() ?? "");
                        result = new { success = true };
                        break;

                    case "fullscreen":
                        result = new { success = true };
                        FullscreenCallback?.Invoke();
                        break;

                    case "switchSource":
                        result = new { success = true };
                        SwitchSourceCallback?.Invoke();
                        break;

                    case "exit":
                        result = new { success = true };
                        ExitCallback?.Invoke();
                        break;

                    case "getSources":
                        {
                            var sources = GetSourcesCallback?.Invoke() ?? new List<WebRemoteSource>();
                            result = new { sources };
                        }
                        break;

                    case "selectSource":
                        {
                            string? selName = null, selUrl = null;
                            if (json.TryGetProperty("name", out var sn)) selName = sn.GetString();
                            if (json.TryGetProperty("url", out var su)) selUrl = su.GetString();
                            SelectSourceCallback?.Invoke(selName ?? selUrl ?? "");
                            result = new { success = true };
                        }
                        break;

                    case "addSource":
                        {
                            string? aName = null, aUrl = null;
                            if (json.TryGetProperty("name", out var an)) aName = an.GetString();
                            if (json.TryGetProperty("url", out var au)) aUrl = au.GetString();
                            if (!string.IsNullOrEmpty(aName) && !string.IsNullOrEmpty(aUrl))
                                AddSourceCallback?.Invoke(aName, aUrl);
                            result = new { success = true };
                        }
                        break;

                    case "removeSource":
                        {
                            string? rKey = null;
                            if (json.TryGetProperty("name", out var rn)) rKey = rn.GetString();
                            if (json.TryGetProperty("url", out var ru)) rKey = rKey ?? ru.GetString();
                            RemoveSourceCallback?.Invoke(rKey ?? "");
                            result = new { success = true };
                        }
                        break;

                    case "prevSource":
                        SelectSourceCallback?.Invoke("__prev__");
                        result = new { success = true };
                        break;

                    case "nextSource":
                        SelectSourceCallback?.Invoke("__next__");
                        result = new { success = true };
                        break;

                    case "seek":
                        if (json.TryGetProperty("seconds", out var seekSec))
                            SeekCallback?.Invoke(seekSec.GetDouble());
                        result = new { success = true };
                        break;

                    case "setSpeed":
                        if (json.TryGetProperty("speed", out var speedVal))
                            SetSpeedCallback?.Invoke(speedVal.GetDouble());
                        result = new { success = true };
                        break;

                    case "setTimeshift":
                        if (json.TryGetProperty("enabled", out var tsEnabled))
                            SetTimeshiftCallback?.Invoke(tsEnabled.GetBoolean());
                        result = new { success = true };
                        break;

                    // Absolute scrub from the page: "seconds" is the offset from the start of the
                    // timeshift window. The window travels in getTimeshift so an open scrubber can
                    // follow the playback position without re-reading the whole status (and its EPG)
                    // on every tick.
                    case "seekTimeshift":
                        if (json.TryGetProperty("seconds", out var tsSeek))
                            SeekTimeshiftCallback?.Invoke(tsSeek.GetDouble());
                        result = new { success = true };
                        break;

                    case "getTimeshift":
                        result = new { timeshift = GetTimeshiftCallback?.Invoke() ?? new WebRemoteTimeshift() };
                        break;

                    case "seekReplay":
                        if (json.TryGetProperty("seconds", out var replaySeek))
                            SeekReplayCallback?.Invoke(replaySeek.GetDouble());
                        result = new { success = true };
                        break;

                    case "getReplay":
                        result = new { replay = GetReplayCallback?.Invoke() };
                        break;

                    case "replayProgram":
                        {
                            string? rpChannelId = null, rpTitle = null, rpStart = null, rpEnd = null;
                            if (json.TryGetProperty("channelId", out var rpcid)) rpChannelId = rpcid.GetString();
                            if (json.TryGetProperty("programTitle", out var rpt)) rpTitle = rpt.GetString();
                            if (json.TryGetProperty("start", out var rpstart)) rpStart = rpstart.GetString();
                            if (json.TryGetProperty("end", out var rpend)) rpEnd = rpend.GetString();
                            ReplayProgramCallback?.Invoke(rpChannelId ?? "", rpTitle ?? "", rpStart ?? "", rpEnd ?? "");
                            result = new { success = true };
                        }
                        break;

                    case "voiceCommand":
                        {
                            var voiceText = json.TryGetProperty("text", out var voiceTextElem)
                                ? voiceTextElem.GetString() ?? ""
                                : "";
                            var voiceLang = json.TryGetProperty("lang", out var voiceLangElem)
                                ? voiceLangElem.GetString() ?? ""
                                : "";
                            var voiceAction = json.TryGetProperty("command", out var voiceActionElem)
                                ? voiceActionElem.GetString() ?? ""
                                : "";
                            var voiceTarget = json.TryGetProperty("target", out var voiceTargetElem)
                                ? voiceTargetElem.GetString() ?? ""
                                : "";
                            if (string.IsNullOrWhiteSpace(voiceLang)) voiceLang = ParseAcceptLanguage("");
                            Logger.Debug($"[WebRemote] 语音指令请求 text=\"{voiceText}\" lang={voiceLang} action={voiceAction} targetChars={voiceTarget.Length}");

                            if (VoiceCommandCallback == null)
                            {
                                Logger.Warn($"[WebRemote] 语音指令失败 reason=not_ready lang={voiceLang} textChars={voiceText.Length}");
                                result = new VoiceCommandReply
                                {
                                    Success = false,
                                    Verb = "unknown",
                                    Text = voiceText,
                                    Spoken = WebRemoteStrings.Get(voiceLang) is { } vs
                                             && vs.TryGetValue("voice_unsupported", out var unsupported)
                                        ? unsupported
                                        : "Voice control is not available"
                                };
                                break;
                            }

                            var voiceContext = new VoiceCommandContext
                            {
                                Text = string.IsNullOrWhiteSpace(voiceText) ? voiceTarget : voiceText,
                                Lang = voiceLang
                            };
                            result = VoiceCommandCallback(voiceContext, voiceAction, voiceTarget);
                        }
                        break;

                    case "voiceAudio":
                        {
                            var audioLang = json.TryGetProperty("lang", out var audioLangElem)
                                ? audioLangElem.GetString() ?? ""
                                : "";
                            if (string.IsNullOrWhiteSpace(audioLang)) audioLang = ParseAcceptLanguage("");
                            var audioBase64 = json.TryGetProperty("audio", out var audioElem)
                                ? audioElem.GetString() ?? ""
                                : "";
                            var audioRate = json.TryGetProperty("sampleRate", out var audioRateElem)
                                            && audioRateElem.ValueKind == JsonValueKind.Number
                                ? audioRateElem.GetInt32()
                                : VoiceAudioProtocol.DefaultSampleRateHz;

                            var clip = VoiceAudioProtocol.TryDecode(audioBase64, audioRate, audioLang, out var audioError);
                            if (clip == null)
                            {
                                Logger.Warn($"[WebRemote] 语音音频请求被拒绝 reason={audioError} lang={audioLang}");
                                result = VoiceAudioFailure(audioLang, VoicePageString(audioLang, "voice_error",
                                    "The recording could not be read, please try again"));
                                break;
                            }

                            if (VoiceAudioCallback == null)
                            {
                                Logger.Warn($"[WebRemote] 语音音频请求失败 reason=recognizer_missing lang={audioLang}");
                                result = VoiceAudioFailure(audioLang, VoicePageString(audioLang, "voice_offline_hint",
                                    "Offline speech is not enabled"));
                                break;
                            }

                            Logger.Debug($"[WebRemote] 语音音频请求 seconds={clip.Seconds:0.0} sampleRate={clip.SampleRateHz}Hz lang={clip.Lang}");
                            string? recognised = null;
                            try
                            {
                                recognised = await VoiceAudioCallback(clip);
                            }
                            catch (Exception ex)
                            {
                                Logger.Error($"[WebRemote] 语音音频识别异常 error={ex.GetType().Name}: {ex.Message}");
                            }

                            if (string.IsNullOrWhiteSpace(recognised))
                            {
                                Logger.Warn($"[WebRemote] 语音音频识别无结果 lang={clip.Lang}");
                                result = VoiceAudioFailure(audioLang, VoicePageString(audioLang, "voice_not_understood",
                                    "I did not catch that."));
                                break;
                            }

                            // From here the sentence takes exactly the path a typed one takes, so the grammar,
                            // the user rules and the candidate menu keep a single implementation.
                            Logger.Debug($"[WebRemote] 语音音频识别结果 text=\"{recognised}\"");
                            if (VoiceCommandCallback == null)
                            {
                                Logger.Warn($"[WebRemote] 语音音频指令执行失败 reason=not_ready textChars={recognised.Length}");
                                result = VoiceAudioFailure(audioLang, VoicePageString(audioLang, "voice_unsupported",
                                    "Voice control is not available"), recognised);
                                break;
                            }

                            var audioContext = new VoiceCommandContext { Text = recognised, Lang = clip.Lang };
                            // The callback's target parameter is declared non-nullable while the router
                            // itself accepts null, and a recognised sentence has no target: the '!' keeps
                            // the frozen null call without adding a warning to the build.
                            result = VoiceCommandCallback(audioContext, "", null!);
                        }
                        break;

                    case "getReminders":
                        {
                            var reminders = GetRemindersCallback?.Invoke() ?? new List<WebRemoteReminder>();
                            result = new { reminders };
                        }
                        break;

                    case "addReminder":
                        {
                            string remId = "", remChannelId = "", remStartAt = "", remEndTime = "", remAction = "", remTitle = "";
                            int remPreAlert = 0; int? remDur = null;
                            if (json.TryGetProperty("channelId", out var rcid)) remChannelId = rcid.GetString() ?? "";
                            if (json.TryGetProperty("startAt", out var rsa)) remStartAt = rsa.GetString() ?? "";
                            if (json.TryGetProperty("endTime", out var ret)) remEndTime = ret.GetString() ?? "";
                            if (json.TryGetProperty("action", out var rac)) remAction = rac.GetString() ?? "play";
                            if (json.TryGetProperty("programTitle", out var rpt2)) remTitle = rpt2.GetString() ?? "";
                            if (json.TryGetProperty("preAlertSeconds", out var rpa)) remPreAlert = rpa.GetInt32();
                            if (json.TryGetProperty("recordDurationMin", out var rdm) && rdm.ValueKind != JsonValueKind.Null) remDur = rdm.GetInt32();
                            remId = AddReminderCallback?.Invoke(remChannelId, remStartAt, remEndTime, remAction, remTitle, remPreAlert, remDur) ?? "";
                            result = new { success = !string.IsNullOrEmpty(remId), reminderId = remId };
                        }
                        break;

                    case "cancelReminder":
                        {
                            string? cancelId = null;
                            if (json.TryGetProperty("id", out var cid)) cancelId = cid.GetString();
                            CancelReminderCallback?.Invoke(cancelId ?? "");
                            result = new { success = true };
                        }
                        break;

                    case "getRecordings":
                        {
                            var recordings = GetRecordingsCallback?.Invoke() ?? new List<WebRemoteRecording>();
                            result = new { recordings };
                        }
                        break;

                    case "stopRecording":
                        {
                            string? stopId = null;
                            if (json.TryGetProperty("id", out var sid)) stopId = sid.GetString();
                            StopRecordingCallback?.Invoke(stopId ?? "");
                            result = new { success = true };
                        }
                        break;

                    case "deleteRecording":
                        {
                            string? delId = null;
                            if (json.TryGetProperty("id", out var did)) delId = did.GetString();
                            DeleteRecordingCallback?.Invoke(delId ?? "");
                            result = new { success = true };
                        }
                        break;

                    case string vodAction when vodAction.StartsWith("vod", StringComparison.Ordinal):
                        result = VodHandler != null
                            ? await VodHandler.HandleAsync(json, ct)
                            : new VodWebReply(false, null, "vod_unavailable");
                        break;

                    default:
                        result = new { error = "Unknown action" };
                        break;
                }

                var response = JsonSerializer.Serialize(result, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                // Request correlation is opt-in: older remotes never send _rid and keep the exact response shape.
                if (json.TryGetProperty("_rid", out var requestId)
                    && (requestId.ValueKind == JsonValueKind.String || requestId.ValueKind == JsonValueKind.Number)
                    && JsonNode.Parse(response) is JsonObject responseObject)
                {
                    responseObject["_rid"] = JsonNode.Parse(requestId.GetRawText());
                    response = responseObject.ToJsonString();
                }
                await SendTextAsync(ws, response, ct);
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] HandleMessage error: {ex.Message}");
            }
        }

        public void Dispose()
        {
            Stop();
            VodHandler?.Poster.Dispose();
        }

        /// <summary>Voice settings baked into the page when the caller passes no override.</summary>
        private static string DefaultVoiceJson => BuildVoiceJson(AppSettings.Current?.WebRemote?.Voice);

        /// <summary>
        /// Serializes the voice settings the page needs. Only these fields cross to the client; the
        /// custom rules and the endpoint token stay on the server.
        /// </summary>
        internal static string BuildVoiceJson(VoiceConfig? voice)
        {
            var payload = new Dictionary<string, object?>
            {
                ["enabled"] = voice?.Enabled ?? true,
                ["speak"] = voice?.SpeakBack ?? true,
                ["handsFree"] = voice?.HandsFree ?? false,
                ["lang"] = voice?.Lang ?? "",
                ["wake"] = voice?.WakeWords ?? new List<string>()
            };
            return JsonSerializer.Serialize(payload);
        }

        internal static string GetRemoteHtml(string lang = "zh-CN", int httpsPort = 0, bool? showChannelList = null, bool? showEpgList = null, string? voiceJson = null)
        {
            var strings = WebRemoteStrings.Get(lang);
            // The section switches come from the Web Remote settings; the parameters let tests override them.
            var webRemote = AppSettings.Current?.WebRemote;
            var showChannels = showChannelList ?? webRemote?.ShowChannelList ?? true;
            var showEpg = showEpgList ?? webRemote?.ShowEpgList ?? true;
            var stringsJson = System.Text.Json.JsonSerializer.Serialize(strings);
            // The html lang attribute has to follow the page language, Traditional Chinese included: the string
            // tables pick zh-TW from the same Accept-Language tag, so hard-coding zh-CN mislabelled that page.
            var langTag = (lang ?? "zh-CN").ToLowerInvariant();
            var langAttr = langTag.StartsWith("en") ? "en"
                : langTag.StartsWith("ru") ? "ru"
                : langTag.Contains("tw") || langTag.Contains("hk") || langTag.Contains("hant") ? "zh-Hant"
                : "zh-CN";
            var tpl = BuildHtmlTemplate()
                .Replace("__T_JSON__", stringsJson)
                .Replace("__LANG__", langAttr)
                .Replace("__TITLE__", strings.TryGetValue("title", out var t1) ? t1 : "SrcBox")
                .Replace("__PWD_TITLE__", strings.TryGetValue("pwd_title", out var t2) ? t2 : "Password")
                .Replace("__PWD_PH__", strings.TryGetValue("pwd_placeholder", out var t3) ? t3 : "")
                .Replace("__PWD_OK__", strings.TryGetValue("pwd_ok", out var t4) ? t4 : "OK")
                .Replace("__PWD_ERR__", strings.TryGetValue("pwd_error", out var t5) ? t5 : "")
                .Replace("__TITLE_BAR__", strings.TryGetValue("title", out var t6) ? t6 : "SrcBox")
                .Replace("__THEME__", strings.TryGetValue("theme_dark", out var t8) ? t8 : "")
                .Replace("__STATUS_STOPPED__", strings.TryGetValue("status_stopped", out var t9) ? t9 : "")
                .Replace("__BTN_FULLSCREEN__", strings.TryGetValue("btn_fullscreen", out var t10) ? t10 : "")
                .Replace("__BTN_PLAY__", strings.TryGetValue("btn_play", out var t11) ? t11 : "")
                .Replace("__BTN_PAUSE__", strings.TryGetValue("btn_pause", out var t12) ? t12 : "")
                .Replace("__BTN_STOP__", strings.TryGetValue("btn_stop", out var t13) ? t13 : "")
                .Replace("__BTN_MUTE__", strings.TryGetValue("btn_mute", out var t14) ? t14 : "")
                .Replace("__BTN_PREV__", strings.TryGetValue("btn_prev", out var t15) ? t15 : "")
                .Replace("__BTN_NEXT__", strings.TryGetValue("btn_next", out var t16) ? t16 : "")
                .Replace("__BTN_SWITCH__", strings.TryGetValue("btn_switch", out var t17) ? t17 : "")
                .Replace("__BTN_EXIT__", strings.TryGetValue("btn_exit", out var t18) ? t18 : "")
                .Replace("__BTN_REFRESH__", strings.TryGetValue("btn_refresh", out var t19) ? t19 : "")
                .Replace("__VOD_ENTRY__", strings.TryGetValue("vod_entry", out var tVodEntry) ? tVodEntry : "On demand")
                .Replace("__VIEW_STANDARD__", strings.TryGetValue("view_standard", out var tv1) ? tv1 : "Remote")
                .Replace("__VIEW_FULL__", strings.TryGetValue("view_full", out var tv2) ? tv2 : "Full")
                .Replace("__SEC_CHANNELS__", strings.TryGetValue("section_channels", out var t20) ? t20 : "")
                .Replace("__LOADING__", strings.TryGetValue("loading", out var t21) ? t21 : "")
                .Replace("__SEC_EPG__", strings.TryGetValue("section_epg", out var t22) ? t22 : "")
                .Replace("__EPG_SELECT__", strings.TryGetValue("epg_select", out var t23) ? t23 : "")
                .Replace("__FAV_STAR__", strings.TryGetValue("fav_star", out var t27) ? t27 : "*")
                .Replace("__FAV_GROUP__", strings.TryGetValue("fav_group", out var t28) ? t28 : "Favorites")
                .Replace("__SEC_SOURCES__", strings.TryGetValue("sec_sources", out var t29) ? t29 : "")
                .Replace("__SEC_REMINDERS__", strings.TryGetValue("sec_reminders", out var t30) ? t30 : "")
                .Replace("__SEC_RECORDINGS__", strings.TryGetValue("sec_recordings", out var t31) ? t31 : "")
                .Replace("__BTN_ADD_SOURCE__", strings.TryGetValue("btn_add_source", out var t32) ? t32 : "")
                .Replace("__MODAL_ADD_SOURCE__", strings.TryGetValue("modal_add_source", out var t33) ? t33 : "")
                .Replace("__LABEL_SOURCE_NAME__", strings.TryGetValue("label_source_name", out var t34) ? t34 : "")
                .Replace("__LABEL_SOURCE_URL__", strings.TryGetValue("label_source_url", out var t35) ? t35 : "")
                .Replace("__MODAL_ADD_REMINDER__", strings.TryGetValue("modal_add_reminder", out var t46) ? t46 : "")
                .Replace("__LABEL_REMINDER_ACTION__", strings.TryGetValue("label_reminder_action", out var t47) ? t47 : "")
                .Replace("__ACTION_PLAY__", strings.TryGetValue("action_play", out var t48) ? t48 : "")
                .Replace("__ACTION_RECORD_FRONT__", strings.TryGetValue("action_record_front", out var t49) ? t49 : "")
                .Replace("__ACTION_RECORD_BACK__", strings.TryGetValue("action_record_back", out var t50) ? t50 : "")
                .Replace("__LABEL_PRE_ALERT__", strings.TryGetValue("label_pre_alert", out var t52) ? t52 : "")
                .Replace("__BTN_CANCEL__", strings.TryGetValue("btn_cancel", out var t53) ? t53 : "")
                .Replace("__BTN_CONFIRM__", strings.TryGetValue("btn_confirm", out var t54) ? t54 : "")
                .Replace("__BTN_TIMESHIFT__", strings.TryGetValue("btn_timeshift", out var t56) ? t56 : "")
                // HTTPS port offered to the page for the "open over https" install step (0 = HTTPS disabled)
                .Replace("__HTTPS_PORT__", httpsPort.ToString())
                // Section switches are baked in so a section hidden in the settings is never shown
                .Replace("__SHOW_CHANNELS__", showChannels ? "true" : "false")
                .Replace("__SHOW_EPG__", showEpg ? "true" : "false")
                // Voice settings for the page; the tests and any caller that does not care get the defaults
                .Replace("__VOICE_JSON__", string.IsNullOrWhiteSpace(voiceJson) ? DefaultVoiceJson : voiceJson);
            return tpl;
        }

        private static string ParseAcceptLanguage(string request)
        {
            try
            {
                foreach (var line in request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                {
                    if (line.StartsWith("Accept-Language:", StringComparison.OrdinalIgnoreCase))
                    {
                        var v = line.Substring(line.IndexOf(":") + 1).Trim();
                        var first = v.Split(',')[0].Trim();
                        return first;
                    }
                }
            }
            catch { }
            return "zh-CN";
        }

        /// <summary>
        /// One string from the web remote's own table, with an English sentence as the fallback so an
        /// unknown language still explains the failure instead of showing an empty status line.
        /// </summary>
        private static string VoicePageString(string lang, string key, string fallback)
        {
            return WebRemoteStrings.Get(lang) is { } table
                   && table.TryGetValue(key, out var value)
                   && !string.IsNullOrWhiteSpace(value)
                ? value
                : fallback;
        }

        /// <summary>
        /// A failed voice reply. The page renders it exactly like the answer to a spoken command, so a
        /// rejected upload leaves the panel on a readable message instead of staying on 'working...'.
        /// </summary>
        private static VoiceCommandReply VoiceAudioFailure(string lang, string spoken, string? text = null)
        {
            return new VoiceCommandReply
            {
                Success = false,
                Verb = "unknown",
                Text = text ?? "",
                Spoken = spoken
            };
        }

        private static string BuildHtmlTemplate()
        {
            return @"<!DOCTYPE html>
<html lang=""__LANG__"">
<head>
<meta charset=""UTF-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no, viewport-fit=cover"">
<!-- PWA Meta Tags -->
<meta name=""description"" content=""SrcBox IPTV Remote Control"">
<link rel=""manifest"" href=""/manifest.json"">
<meta name=""theme-color"" content=""#f5eee4"">
<meta name=""apple-mobile-web-app-capable"" content=""yes"">
<meta name=""apple-mobile-web-app-status-bar-style"" content=""black-translucent"">
<meta name=""apple-mobile-web-app-title"" content=""SrcBox"">
<link rel=""apple-touch-icon"" sizes=""180x180"" href=""/icons/apple-touch-icon-180.png"">
<link rel=""apple-touch-icon-precomposed"" sizes=""180x180"" href=""/icons/apple-touch-icon-180.png"">
<link rel=""icon"" type=""image/x-icon"" href=""/favicon.ico"">
<title>__TITLE__</title>
<style>
:root {
--neu-bg: hsl(215 24% 90%);
--neu-surface: hsl(215 24% 90%);
--neu-surface2: hsl(217 30% 86%);
--neu-text: hsl(216 31% 17%);
--neu-text-muted: hsl(215 16% 40%);
--neu-border: hsl(215 24% 78%);
--neu-primary: hsl(246 96% 68%);
--neu-primary-fg: #fff;
--neu-danger: hsl(0 72% 51%);
--neu-radius: 0.75rem;
--neu-well: var(--neu-surface);
--neu-shadow-out: 9px 9px 18px rgba(163,177,198,0.75), -9px -9px 18px rgba(255,255,255,0.95);
--neu-shadow-in: inset 5px 5px 10px rgba(163,177,198,0.75), inset -5px -5px 10px rgba(255,255,255,0.95);
--neu-shadow-out-sm: 5px 5px 10px rgba(163,177,198,0.7), -5px -5px 10px rgba(255,255,255,0.92);
--neu-shadow-in-sm: inset 3px 3px 6px rgba(163,177,198,0.7), inset -3px -3px 6px rgba(255,255,255,0.92);
--neu-hi: inset 1px 1px 1px rgba(255,255,255,0.9), inset -1px -1px 1px rgba(163,177,198,0.45);
--neu-grad: linear-gradient(145deg, rgba(255,255,255,0.55), rgba(163,177,198,0.12));
--neu-grad-well: linear-gradient(145deg, rgba(163,177,198,0.35), rgba(255,255,255,0.55));
}
body.dark-theme {
--neu-bg: hsl(0 0% 4%);
--neu-surface: hsl(0 0% 11%);
--neu-surface2: hsl(0 0% 19%);
--neu-well: hsl(0 0% 6%);
--neu-text: hsl(0 0% 98%);
--neu-text-muted: hsl(0 0% 68%);
--neu-border: hsl(0 0% 26%);
--neu-primary: hsl(246 96% 68%);
--neu-primary-fg: #fff;
--neu-danger: hsl(0 72% 51%);
--neu-shadow-out: 9px 9px 18px rgba(0,0,0,0.95), -9px -9px 18px rgba(255,255,255,0.24);
--neu-shadow-in: inset 5px 5px 10px rgba(0,0,0,0.95), inset -5px -5px 10px rgba(255,255,255,0.16);
--neu-shadow-out-sm: 5px 5px 10px rgba(0,0,0,0.95), -5px -5px 10px rgba(255,255,255,0.24);
--neu-shadow-in-sm: inset 3px 3px 6px rgba(0,0,0,0.95), inset -3px -3px 6px rgba(255,255,255,0.16);
--neu-hi: inset 1px 1px 1px rgba(255,255,255,0.16), inset -1px -1px 1px rgba(0,0,0,0.7);
--neu-grad: linear-gradient(145deg, rgba(255,255,255,0.18), rgba(0,0,0,0.35));
--neu-grad-well: linear-gradient(145deg, rgba(0,0,0,0.5), rgba(255,255,255,0.07));
}
/* Dark theme polish: on a near-black page same-tone surfaces make every button
   vanish, so raised controls get a lighter fill than the card holding them, active
   states keep that fill and only flip their shadow, and recessed wells sit between
   the page and the card tone. Primary/danger buttons keep their own colours.
   Only background-color is set here so the depth gradients below still layer on. */
body.dark-theme .btn, body.dark-theme .theme-toggle, body.dark-theme .view-toggle,
body.dark-theme .channel-item, body.dark-theme .epg-item, body.dark-theme .epg-nav-btn,
body.dark-theme .source-item, body.dark-theme .source-item .sbtns button,
body.dark-theme .modal-box .mbtns button,
body.dark-theme .rp-btn, body.dark-theme .rp-vol-btn, body.dark-theme .rp-text-btn,
body.dark-theme .rp-num-btn { background-color: var(--neu-surface2); }
body.dark-theme .channel-item.active, body.dark-theme .source-item.active,
body.dark-theme .epg-item.current { background-color: var(--neu-surface2); }
body.dark-theme .rp-ok { background-color: var(--neu-primary); }
body.dark-theme .rp-num-btn.rp-num-ok { background-color: var(--neu-primary); }
body.dark-theme .modal-box .mbtns .mok { background-color: var(--neu-primary); }
body.dark-theme .volume-bar, body.dark-theme .rp-vol-track, body.dark-theme .rp-num-display,
body.dark-theme .epg-date-display, body.dark-theme .modal-box input, body.dark-theme .modal-box select,
body.dark-theme #passwordOverlay input { background-color: var(--neu-well); }
* { box-sizing: border-box; margin: 0; padding: 0; -webkit-tap-highlight-color: transparent; }
html { background: var(--neu-bg); }
body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; background: var(--neu-bg); color: var(--neu-text); min-height: 100vh; overflow-x: hidden; }
body.dark-theme, body.theme-dark { color: var(--neu-text); }
/* Safe-area insets: with viewport-fit=cover the page paints under the iPhone notch and the home
   indicator, so every edge that holds content adds the matching env() inset. Browsers without env()
   keep the plain padding declared first. */
.container { max-width: 100%; margin: 0 auto; padding: 12px; padding-top: calc(12px + env(safe-area-inset-top, 0px)); padding-right: calc(12px + env(safe-area-inset-right, 0px)); padding-bottom: calc(12px + env(safe-area-inset-bottom, 0px)); padding-left: calc(12px + env(safe-area-inset-left, 0px)); }
/* Header: title on the left, one tidy row of controls on the right. The title is the only
   flexible part, so a long name ellipsizes instead of squeezing the buttons. */
.header { display: flex; align-items: center; justify-content: space-between; gap: 10px; margin-bottom: 12px; padding: 8px 12px; background: var(--neu-surface); color: var(--neu-text); border: none; border-radius: var(--neu-radius); box-shadow: var(--neu-shadow-out); }
.header h1 { flex: 1 1 auto; min-width: 0; font-size: 16px; margin: 0; display: flex; align-items: center; gap: 8px; color: var(--neu-text); }
.header-title { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
@keyframes pulse { 0%,100% { opacity: 1; } 50% { opacity: 0.6; } }
.theme-toggle { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 8px 12px; cursor: pointer; font-size: 14px; color: var(--neu-text); transition: all 0.2s; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.theme-toggle:hover { box-shadow: var(--neu-shadow-out); }
.theme-toggle:active { box-shadow: var(--neu-shadow-in-sm); }
.now-playing { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 16px; margin-bottom: 12px; position: relative; overflow: hidden; box-shadow: var(--neu-shadow-out); }
.now-playing-info { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
.now-playing-left { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
.now-playing-channel-row { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.now-playing-channel { font-size: 20px; font-weight: bold; color: var(--neu-text); }
.now-playing-sep { color: var(--neu-text-muted); font-size: 16px; }
.now-playing-program { font-size: 14px; color: var(--neu-text-muted); }
.now-playing-program-time { font-size: 12px; color: var(--neu-text-muted); margin-left: 4px; }
.now-playing-time { font-size: 12px; color: var(--neu-text-muted); }
.now-playing-mode { display: inline-block; padding: 2px 8px; border-radius: 10px; font-size: 10px; font-weight: bold; flex-shrink: 0; color: var(--neu-primary-fg); }
.mode-live { background: var(--neu-danger); }
.mode-replay { background: #ffa502; }
.mode-timeshift { background: #1e90ff; }
.mode-recording { background: #ff6b6b; }
.mode-local { background: #57606f; }
.mode-stopped { background: #57606f; }
.controls-wrapper { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; margin-bottom: 12px; box-shadow: var(--neu-shadow-out); }
.controls { display: grid; grid-template-columns: repeat(5, 1fr); gap: 8px; }
.controls + .controls { margin-top: 10px; }
.btn { min-height: 52px; padding: 12px 6px; border: none; border-radius: var(--neu-radius); cursor: pointer; transition: all 0.15s; background: var(--neu-surface); color: var(--neu-text); display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.btn:active { transform: scale(0.98); background: var(--neu-surface); box-shadow: var(--neu-shadow-in); }
/* A latched mode (timeshift) keeps the plain face: the pressed-in shadow marks it as on and turning
   it off restores the raised face, without repainting the button in the accent colour. */
.btn.active { background: var(--neu-surface); color: var(--neu-text); box-shadow: var(--neu-shadow-in); }
.btn span { font-size: 10px; color: var(--neu-text); }
.btn.active span { color: var(--neu-text); }
/* Timeshift scrubber: the selected programme's progress on a track the user can drag, with the
   programme strip below acting as the selector. It only shows up while timeshift runs, and the
   remote pad view hides it with the rest of the controls. */
.ts-scrubber { margin-top: 12px; }
.ts-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 11px; color: var(--neu-text-muted); margin-bottom: 6px; }
.ts-head-left { display: flex; align-items: center; gap: 6px; min-width: 0; }
.ts-clock { font-size: 12px; font-weight: 600; color: var(--neu-text); font-variant-numeric: tabular-nums; }
/* The meter and the strip both run the full width of the card, because the strip is the selector and
   the bar is the fine control: nothing else shares their columns. The bar is only as tall as the
   volume bar, and the row padding around it is what the finger aims at when dragging. */
.ts-meter { display: flex; align-items: center; padding: 9px 0; cursor: pointer; touch-action: none; -webkit-user-select: none; user-select: none; }
.ts-icon { flex: 0 0 auto; width: 14px; height: 14px; fill: var(--neu-text-muted); }
.ts-track { position: relative; flex: 1 1 auto; width: 100%; min-width: 0; height: 12px; border: none; border-radius: 8px; background: var(--neu-surface); box-shadow: var(--neu-shadow-in-sm); cursor: pointer; overflow: hidden; touch-action: none; }
.ts-track:focus-visible { outline: 2px solid var(--neu-primary); outline-offset: 2px; }
.ts-fill { position: absolute; left: 0; top: 0; bottom: 0; width: 0; background: var(--neu-primary); opacity: 0.3; }
.ts-knob { position: absolute; top: 0; bottom: 0; left: 0; width: 3px; margin-left: -1px; background: var(--neu-primary); }
/* Tick labels span the bar itself, so the first and last label line up with the ends of the bar. */
.ts-scale { display: flex; justify-content: space-between; gap: 4px; margin-top: 4px; font-size: 10px; color: var(--neu-text-muted); font-variant-numeric: tabular-nums; white-space: nowrap; overflow: hidden; }
/* The strip under the meter is the range the archive still offers: every programme the server sent for
   this channel, laid out left to right as tappable cards. A card's width follows its length but is
   clamped at both ends, so a half-hour item stays wide enough to read its name and a four-hour film
   does not push its neighbours off the screen; the card holding the cursor is highlighted, a playhead
   marks the exact position inside it, and a rose line marks the live edge. Tapping a card seeks to its
   start - so the phone gets both coarse (tap a programme) and fine (drag the meter) control. */
.ts-band { position: relative; margin: 10px 0 0; overflow-x: auto; overflow-y: hidden; -webkit-overflow-scrolling: touch; scrollbar-width: none; touch-action: pan-x; }
.ts-band::-webkit-scrollbar { display: none; }
.ts-band-inner { position: relative; height: 76px; border-radius: 12px; background: var(--neu-grad-well); box-shadow: var(--neu-shadow-in); }
.ts-block { position: absolute; top: 6px; bottom: 6px; padding: 4px 8px 6px; border: none; border-radius: 10px; background: var(--neu-surface); color: var(--neu-text); box-shadow: var(--neu-shadow-out-sm); text-align: left; cursor: pointer; touch-action: manipulation; overflow: hidden; display: flex; flex-direction: column; gap: 1px; }
.ts-block.current { background: linear-gradient(180deg, rgba(99, 102, 241, 0.24), rgba(99, 102, 241, 0.08)); box-shadow: inset 0 0 0 1.5px var(--neu-primary); }
.ts-block.current { cursor: grab; touch-action: none; }
.ts-block.current:active { cursor: grabbing; }
.ts-block-time { font-size: 10px; color: var(--neu-text-muted); font-variant-numeric: tabular-nums; }
.ts-block-name { font-size: 12px; font-weight: 600; line-height: 1.2; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
.ts-block.current .ts-block-name { color: var(--neu-primary); }
/* The programme that is on air right now: the same accent as the timeshift cursor, tinted. */
.ts-block.live { background: linear-gradient(180deg, rgba(56, 189, 248, 0.28), rgba(56, 189, 248, 0.08)); box-shadow: inset 0 0 0 1px rgba(56, 189, 248, 0.55); }
/* A slot that has not aired yet, or that the operator no longer keeps: still part of the schedule,
   drawn dashed because a seek into it would only stop again a few seconds later. */
.ts-block.out { opacity: 0.55; border: 1px dashed var(--neu-text-muted); background: none; box-shadow: none; }
.ts-playhead { position: absolute; top: 4px; bottom: 4px; width: 2px; margin-left: -1px; background: var(--neu-primary); box-shadow: 0 0 6px var(--neu-primary); pointer-events: none; }
.ts-playhead::before { content: """"; position: absolute; top: -3px; left: -5px; width: 12px; height: 12px; border-radius: 50%; background: var(--neu-surface); border: 2px solid var(--neu-primary); }
/* The live edge: where the archive ends. Blocks to its right have not aired yet. */
.ts-live { position: absolute; top: 4px; bottom: 4px; width: 2px; margin-left: -1px; background: #f43f5e; pointer-events: none; }
.ts-detail { display: flex; flex-wrap: wrap; align-items: baseline; gap: 2px 8px; margin-top: 6px; }
.ts-detail-main { font-size: 13px; font-weight: 600; color: var(--neu-text); }
.ts-detail-sub { font-size: 11px; color: var(--neu-text-muted); font-variant-numeric: tabular-nums; }
.icon { width: 20px; height: 20px; fill: currentColor; }
.volume-icon { width: 20px; height: 20px; font-size: 20px; fill: currentColor; color: var(--neu-text-muted); flex-shrink: 0; }
.volume-control { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; margin-bottom: 12px; display: flex; align-items: center; gap: 10px; box-shadow: var(--neu-shadow-out); }
.volume-bar { flex: 1; height: 12px; background: var(--neu-surface); border: none; border-radius: 8px; cursor: pointer; position: relative; overflow: hidden; box-shadow: var(--neu-shadow-in-sm); touch-action: none; }
.volume-fill { height: 100%; background: var(--neu-primary); border-radius: 8px; transition: width 0.3s; box-shadow: var(--neu-shadow-out-sm); }
.volume-value { min-width: 44px; text-align: right; font-size: 12px; color: var(--neu-text); font-weight: 600; }
.channel-section { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; margin-bottom: 12px; box-shadow: var(--neu-shadow-out); }
.section-title { font-size: 12px; color: var(--neu-text-muted); margin-bottom: 10px; text-transform: uppercase; letter-spacing: 1px; }
.channel-grid { display: grid; grid-template-columns: minmax(0, 1fr); gap: 10px; max-height: 320px; overflow-y: auto; }
.channel-item { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 10px 12px; text-align: left; cursor: pointer; transition: all 0.2s; display: flex; align-items: center; gap: 10px; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; min-width: 0; }
.channel-item:hover { box-shadow: var(--neu-shadow-out); }
.channel-item.active { background: var(--neu-surface); border: none; box-shadow: var(--neu-shadow-in); }
.channel-item .logo { font-size: 26px; flex-shrink: 0; height: 56px; width: 80px; display: flex; align-items: center; justify-content: center; border-radius: 10px; color: var(--neu-text-muted); }
.channel-item .logo img { height: 56px; width: auto; max-width: 80px; object-fit: contain; }
.channel-item .info { flex: 1; min-width: 0; }
.channel-item .name { font-size: 13px; color: var(--neu-text); font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.channel-item .program { font-size: 11px; color: var(--neu-primary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; margin-top: 2px; }
.channel-item .time { font-size: 10px; color: var(--neu-text-muted); margin-left: auto; flex-shrink: 0; white-space: nowrap; }
.epg-section { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; box-shadow: var(--neu-shadow-out); }
.epg-header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 10px; flex-wrap: wrap; gap: 8px; }
.epg-header-title { font-size: 12px; color: var(--neu-text-muted); text-transform: uppercase; letter-spacing: 1px; }
.epg-channel-name { font-size: 14px; color: var(--neu-text); font-weight: bold; }
.epg-date-nav { display: flex; align-items: center; gap: 6px; }
.epg-nav-btn { background: var(--neu-surface); border: none; color: var(--neu-text); padding: 4px 10px; cursor: pointer; border-radius: 8px; font-size: 12px; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-nav-btn:hover { box-shadow: var(--neu-shadow-out); }
.epg-nav-btn:active { box-shadow: var(--neu-shadow-in-sm); }
.epg-date-display { font-size: 13px; color: var(--neu-text); cursor: pointer; padding: 4px 10px; min-width: 50px; text-align: center; border-radius: 8px; box-shadow: var(--neu-shadow-in-sm); }
.epg-timeline { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; font-size: 11px; color: var(--neu-text-muted); }
.epg-current-time { color: var(--neu-danger); font-weight: bold; }
.epg-list { max-height: 250px; overflow-y: auto; }
.epg-item { display: flex; align-items: center; background: var(--neu-surface); border: none; border-radius: 10px; margin-bottom: 8px; overflow: hidden; cursor: pointer; transition: all 0.2s; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-item:hover { box-shadow: var(--neu-shadow-out); }
.epg-item.current { background: var(--neu-surface); border-left: 3px solid var(--neu-primary); box-shadow: var(--neu-shadow-in); }
.epg-item.past { opacity: 0.5; }
.epg-item-live { border-bottom: 3px solid var(--neu-danger); }
.epg-item-replay { border-bottom: 3px solid var(--neu-primary); }
.epg-item-reminder { border-bottom: 3px solid #1e90ff; }
.epg-time { width: 80px; min-width: 70px; flex-shrink: 0; padding: 10px; font-size: 11px; color: var(--neu-text-muted); display: flex; flex-direction: column; justify-content: center; }
.epg-time-end { color: var(--neu-text-muted); font-size: 10px; margin-top: 2px; }
.epg-content { flex: 1; padding: 10px; font-size: 13px; color: var(--neu-text); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.epg-item .epg-time { min-width: 70px; }
.epg-item .epg-content { flex: 1; }
.epg-right-col { width: 80px; flex-shrink: 0; display: flex; align-items: center; justify-content: flex-end; gap: 4px; padding: 10px; }
.epg-right-area { display: flex; align-items: center; justify-content: flex-end; }
.epg-actions-row { display: flex; gap: 4px; align-items: center; margin-right: 4px; }
.epg-name { font-size: 13px; color: var(--neu-text); font-weight: 500; }
.epg-desc { font-size: 10px; color: var(--neu-text-muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.epg-badge { display: inline-block; padding: 2px 6px; border-radius: 4px; font-size: 10px; font-weight: bold; margin-left: 4px; color: var(--neu-primary-fg); }
.epg-badge-live { background: var(--neu-danger); color: var(--neu-primary-fg); }
.epg-badge-replay { background: var(--neu-primary); color: var(--neu-primary-fg); }
.epg-badge-reminder { background: #1e90ff; color: var(--neu-primary-fg); }
.epg-badge-next { box-shadow: var(--neu-shadow-in-sm); }
.epg-btn-live { background: var(--neu-danger); border: none; border-radius: 8px; padding: 4px 8px; font-size: 10px; color: var(--neu-primary-fg); cursor: pointer; font-weight: bold; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-btn-replay { background: var(--neu-primary); border: none; border-radius: 8px; padding: 4px 8px; font-size: 10px; color: var(--neu-primary-fg); cursor: pointer; font-weight: bold; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-btn-timeshift { background: #1e90ff; border: none; border-radius: 8px; padding: 4px 8px; font-size: 9px; color: var(--neu-primary-fg); cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-btn-remind { background: #1e90ff; border: none; border-radius: 8px; padding: 4px 8px; font-size: 10px; color: var(--neu-primary-fg); cursor: pointer; font-weight: bold; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-btn-rec { background: #ffa502; border: none; border-radius: 8px; padding: 4px 8px; font-size: 9px; color: var(--neu-primary-fg); cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.epg-btn-live:active, .epg-btn-replay:active, .epg-btn-timeshift:active, .epg-btn-remind:active, .epg-btn-rec:active { box-shadow: var(--neu-shadow-in-sm); }
.loading { text-align: center; padding: 30px; color: var(--neu-text-muted); font-size: 12px; }
.loading::after { content: '...'; animation: dots 1.5s infinite; }
@keyframes dots { 0%,20% { content: '.'; } 40% { content: '..'; } 60%,100% { content: '...'; } }
#passwordOverlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: var(--neu-bg); display: flex; align-items: center; justify-content: center; z-index: 9999; flex-direction: column; gap: 16px; padding: 16px; padding-top: calc(16px + env(safe-area-inset-top, 0px)); padding-bottom: calc(16px + env(safe-area-inset-bottom, 0px)); box-sizing: border-box; }
#passwordOverlay h2 { color: var(--neu-text); font-size: 18px; margin: 0; }
#passwordOverlay input { padding: 12px 16px; font-size: 14px; border: none; border-radius: var(--neu-radius); width: 200px; text-align: center; background: var(--neu-surface); color: var(--neu-text); box-shadow: var(--neu-shadow-in); }
#passwordOverlay button { padding: 10px 24px; font-size: 14px; border: none; border-radius: var(--neu-radius); background: var(--neu-primary); color: var(--neu-primary-fg); cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
#passwordOverlay button:hover { box-shadow: var(--neu-shadow-out); }
#passwordOverlay button:active { box-shadow: var(--neu-shadow-in-sm); }
#passwordOverlay .error { color: var(--neu-danger); font-size: 12px; display: none; }
.source-section { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; margin-bottom: 12px; box-shadow: var(--neu-shadow-out); }
.source-item { display: flex; align-items: center; justify-content: space-between; background: var(--neu-surface); border-radius: var(--neu-radius); padding: 10px 12px; margin-bottom: 8px; cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.source-item:hover { box-shadow: var(--neu-shadow-out); }
.source-item.active { background: var(--neu-surface); border: none; box-shadow: var(--neu-shadow-in); }
.source-item .sname { font-size: 12px; color: var(--neu-text); }
.source-item .surl { font-size: 10px; color: var(--neu-text-muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; max-width: 200px; }
.source-item .sactive { color: var(--neu-primary); font-size: 10px; }
.source-item .sbtns { display: flex; gap: 6px; }
.source-item .sbtns button { padding: 6px 10px; font-size: 10px; background: var(--neu-surface); border: none; border-radius: 8px; color: var(--neu-text); cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.source-item .sbtns button:hover { box-shadow: var(--neu-shadow-out); }
.source-item .sbtns button:active { box-shadow: var(--neu-shadow-in-sm); }
.reminder-section, .recording-section { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 12px; margin-bottom: 12px; box-shadow: var(--neu-shadow-out); }
.reminder-item, .recording-item { display: flex; align-items: center; justify-content: space-between; background: var(--neu-surface); border-radius: var(--neu-radius); padding: 10px 12px; margin-bottom: 8px; box-shadow: var(--neu-shadow-out-sm); }
.reminder-item .rtime { font-size: 11px; color: var(--neu-text-muted); min-width: 120px; }
.reminder-item .rprogram { font-size: 12px; color: var(--neu-text); flex: 1; }
.reminder-item .raction { font-size: 10px; padding: 2px 6px; border-radius: 6px; color: var(--neu-primary-fg); }
.reminder-item .raction.play { background: var(--neu-primary); }
.reminder-item .raction.record_front { background: #ffa502; }
.reminder-item .raction.record_back { background: var(--neu-danger); }
.reminder-item .raction.notify { background: #57606f; }
.recording-item .rcstatus { font-size: 11px; color: var(--neu-text-muted); }
.recording-item .rcsize { font-size: 11px; color: var(--neu-primary); }
.modal-overlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: var(--neu-bg); opacity: 0.98; display: none; align-items: center; justify-content: center; z-index: 10000; padding: 16px; padding-top: calc(16px + env(safe-area-inset-top, 0px)); padding-bottom: calc(16px + env(safe-area-inset-bottom, 0px)); box-sizing: border-box; }
.modal-overlay.show { display: flex; }
.modal-box { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 20px; min-width: 300px; max-width: 400px; box-shadow: var(--neu-shadow-out); max-height: calc(100vh - 32px); max-height: calc(100dvh - 32px); max-height: calc(100dvh - 32px - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px)); overflow-y: auto; -webkit-overflow-scrolling: touch; }
.modal-box h3 { margin: 0 0 16px 0; font-size: 16px; color: var(--neu-text); }
.modal-box label { display: block; font-size: 12px; color: var(--neu-text-muted); margin-bottom: 6px; }
.modal-box input, .modal-box select { width: 100%; padding: 10px 12px; border: none; border-radius: 10px; background: var(--neu-surface); color: var(--neu-text); font-size: 13px; margin-bottom: 12px; box-sizing: border-box; box-shadow: var(--neu-shadow-in-sm); appearance: none; -webkit-appearance: none; }
.modal-box .mbtns { display: flex; gap: 8px; justify-content: flex-end; margin-top: 16px; }
.modal-box .mbtns button { padding: 10px 16px; border: none; border-radius: 10px; cursor: pointer; font-size: 13px; background: var(--neu-surface); color: var(--neu-text); box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.modal-box .mbtns button:active { box-shadow: var(--neu-shadow-in-sm); }
.modal-box .mbtns .mcancel { background: var(--neu-surface2); color: var(--neu-text); }
.modal-box .mbtns .mok { background: var(--neu-primary); color: var(--neu-primary-fg); }
.modal-box .rem-info { font-size: 13px; color: var(--neu-text); margin-bottom: 8px; }
/* Voice control overlay: reuses the neumorphic tokens so it matches both themes */
.voice-overlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: var(--neu-bg); opacity: 0.98; display: none; align-items: center; justify-content: center; z-index: 10050; padding: 16px; padding-top: calc(16px + env(safe-area-inset-top, 0px)); padding-bottom: calc(16px + env(safe-area-inset-bottom, 0px)); box-sizing: border-box; }
.voice-overlay.show { display: flex; }
.voice-box { background: var(--neu-surface); border-radius: var(--neu-radius); padding: 18px; width: 100%; max-width: 420px; box-shadow: var(--neu-shadow-out); max-height: calc(100dvh - 32px - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px)); overflow-y: auto; -webkit-overflow-scrolling: touch; box-sizing: border-box; }
.voice-head { display: flex; align-items: center; justify-content: space-between; font-size: 15px; color: var(--neu-text); margin-bottom: 12px; }
.voice-x { border: none; background: var(--neu-surface2); color: var(--neu-text); border-radius: 50%; width: 30px; height: 30px; font-size: 14px; cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.voice-mic { display: block; margin: 4px auto 12px auto; width: 96px; height: 96px; border-radius: 50%; border: none; font-size: 40px; line-height: 1; background: var(--neu-surface); color: var(--neu-text); box-shadow: var(--neu-shadow-out); cursor: pointer; touch-action: none; user-select: none; -webkit-user-select: none; }
.voice-mic:active, .voice-mic.listening { box-shadow: var(--neu-shadow-in); }
.voice-mic.listening { background: var(--neu-primary); color: var(--neu-primary-fg); animation: voicePulse 1.4s ease-in-out infinite; }
@keyframes voicePulse { 0%, 100% { transform: scale(1); } 50% { transform: scale(1.06); } }
.voice-status { text-align: center; font-size: 13px; color: var(--neu-text); margin-bottom: 10px; min-height: 18px; }
.voice-heard { text-align: center; font-size: 12px; color: var(--neu-text-muted); margin-bottom: 10px; word-break: break-word; }
.voice-options { display: flex; flex-direction: column; gap: 8px; margin-bottom: 10px; }
.voice-option { text-align: left; border: none; border-radius: 10px; padding: 10px 12px; background: var(--neu-surface); color: var(--neu-text); font-size: 13px; cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.voice-option:active { box-shadow: var(--neu-shadow-in-sm); }
.voice-option .vo-sub { display: block; font-size: 11px; color: var(--neu-text-muted); margin-top: 2px; }
.voice-row { display: flex; gap: 8px; margin-bottom: 10px; }
.voice-row input { flex: 1; min-width: 0; padding: 10px 12px; border: none; border-radius: 10px; background: var(--neu-surface); color: var(--neu-text); font-size: 13px; box-shadow: var(--neu-shadow-in-sm); box-sizing: border-box; -webkit-appearance: none; appearance: none; }
.voice-row button { padding: 10px 14px; border: none; border-radius: 10px; background: var(--neu-primary); color: var(--neu-primary-fg); font-size: 13px; cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.voice-foot { display: flex; align-items: center; gap: 8px; font-size: 11px; color: var(--neu-text-muted); }
.voice-foot button { padding: 6px 10px; border: none; border-radius: 8px; background: var(--neu-surface2); color: var(--neu-text-muted); font-size: 11px; cursor: pointer; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; white-space: nowrap; }
.voice-foot button.on { background: var(--neu-primary); color: var(--neu-primary-fg); }
::-webkit-scrollbar { width: 6px; }
::-webkit-scrollbar-track { background: transparent; }
::-webkit-scrollbar-thumb { background: var(--neu-border); border-radius: 3px; }
.remote-pad { display: none; }
body.remote-mode .remote-pad { display: block; }
body.remote-mode .now-playing, body.remote-mode .controls-wrapper, body.remote-mode .volume-control, body.remote-mode .channel-section, body.remote-mode .epg-section, body.remote-mode #reminderSection, body.remote-mode #recordingSection { display: none; }
.header-actions { flex: 0 0 auto; display: flex; align-items: center; gap: 6px; }
/* Every control in the header shares one height; icon-only controls (theme / fullscreen /
   voice) are square so the row keeps a single rhythm next to the wider text buttons. */
.header-actions > button { min-height: 36px; padding: 0 12px; display: inline-flex; align-items: center; justify-content: center; font-size: 14px; line-height: 1; white-space: nowrap; }
.header-actions > button.icon-toggle { width: 36px; min-width: 36px; padding: 0; font-size: 16px; }
.header-actions .view-toggle { padding: 0 14px; font-weight: 600; }
.header-actions .install-toggle { padding: 0 10px; font-size: 13px; }
.view-toggle { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 8px 12px; cursor: pointer; font-size: 14px; color: var(--neu-text); transition: all 0.2s; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.ch-number { display: inline-block; min-width: 22px; margin-right: 6px; padding: 1px 6px; border-radius: 8px; background: var(--neu-surface2); color: var(--neu-text-muted); font-size: 11px; font-weight: 700; text-align: center; box-shadow: var(--neu-shadow-in-sm); }
.channel-item.active .ch-number { background: var(--neu-primary); color: var(--neu-primary-fg); }
.view-toggle:hover { box-shadow: var(--neu-shadow-out); }
.view-toggle:active { box-shadow: var(--neu-shadow-in-sm); }
/* VOD entry lives below the existing header so the original controls keep their full width. */
.vod-entry-link { display: flex; align-items: center; justify-content: center; gap: 7px; width: max-content; min-height: 44px; margin: -2px 0 12px auto; padding: 0 18px; border-radius: 999px; background: var(--neu-surface); color: var(--neu-primary); font-size: 14px; font-weight: 700; line-height: 1; text-decoration: none; box-shadow: var(--neu-shadow-out-sm); touch-action: manipulation; }
.vod-entry-link::before { content: '▶'; font-size: 10px; }
.vod-entry-link:hover { box-shadow: var(--neu-shadow-out); }
.vod-entry-link:active { box-shadow: var(--neu-shadow-in-sm); }
.rp-status { background: var(--neu-surface); border: none; border-radius: var(--neu-radius); padding: 16px; margin-bottom: 16px; text-align: center; box-shadow: var(--neu-shadow-in); }
.rp-channel { font-size: 20px; font-weight: 700; color: var(--neu-text); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.rp-program { font-size: 13px; color: var(--neu-text-muted); margin-top: 4px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.rp-mode { display: inline-block; margin-top: 8px; padding: 2px 10px; border-radius: 10px; font-size: 10px; font-weight: bold; letter-spacing: 1px; color: var(--neu-primary-fg); background: var(--neu-primary); }
.rp-dpad { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; margin-bottom: 16px; }
.rp-btn { min-height: 64px; min-width: 64px; border: none; border-radius: var(--neu-radius); background: var(--neu-surface); color: var(--neu-text); font-size: 20px; display: flex; align-items: center; justify-content: center; cursor: pointer; transition: all 0.15s; box-shadow: var(--neu-shadow-out); touch-action: manipulation; -webkit-user-select: none; user-select: none; }
.rp-btn:active { box-shadow: var(--neu-shadow-in); }
.rp-up { grid-area: 1/2; }
.rp-left { grid-area: 2/1; }
.rp-ok { grid-area: 2/2; background: var(--neu-primary); color: var(--neu-primary-fg); font-weight: 700; font-size: 18px; box-shadow: var(--neu-shadow-out); }
.rp-ok:active { box-shadow: var(--neu-shadow-in-sm); }
.rp-right { grid-area: 2/3; }
.rp-down { grid-area: 3/2; }
.rp-vol { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.rp-vol-btn { width: 64px; min-width: 64px; min-height: 64px; border: none; border-radius: var(--neu-radius); background: var(--neu-surface); color: var(--neu-text); font-size: 24px; display: flex; align-items: center; justify-content: center; cursor: pointer; transition: all 0.15s; box-shadow: var(--neu-shadow-out); touch-action: manipulation; }
.rp-vol-btn:active { box-shadow: var(--neu-shadow-in); }
.rp-vol-track { flex: 1; height: 14px; border-radius: 10px; background: var(--neu-surface); overflow: hidden; box-shadow: var(--neu-shadow-in-sm); touch-action: none; cursor: pointer; }
.rp-vol-fill { height: 100%; background: var(--neu-primary); border-radius: 10px; transition: width 0.3s; }
.rp-footer { display: flex; gap: 8px; }
.rp-text-btn { flex: 1; min-height: 64px; border: none; border-radius: var(--neu-radius); background: var(--neu-surface); color: var(--neu-text); font-size: 14px; font-weight: 600; display: flex; align-items: center; justify-content: center; cursor: pointer; transition: all 0.15s; box-shadow: var(--neu-shadow-out); touch-action: manipulation; }
.rp-text-btn:active { box-shadow: var(--neu-shadow-in); }
.rp-numpad { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; margin-bottom: 12px; }
.rp-num-btn { min-height: 56px; border: none; border-radius: var(--neu-radius); background: var(--neu-surface); color: var(--neu-text); font-size: 22px; font-weight: 600; display: flex; align-items: center; justify-content: center; cursor: pointer; transition: all 0.15s; box-shadow: var(--neu-shadow-out); touch-action: manipulation; -webkit-user-select: none; user-select: none; }
.rp-num-btn:active { box-shadow: var(--neu-shadow-in); }
.rp-num-btn.rp-num-ok { background: var(--neu-primary); color: var(--neu-primary-fg); }
.rp-num-display { min-height: 38px; display: flex; align-items: center; justify-content: center; margin-bottom: 12px; border-radius: var(--neu-radius); background: var(--neu-surface); color: var(--neu-text); font-size: 22px; font-weight: 700; letter-spacing: 6px; box-shadow: var(--neu-shadow-in); }
.rp-num-display.rp-num-empty { color: var(--neu-text-muted); font-size: 12px; font-weight: 400; letter-spacing: 0; }
.rp-num-hint { min-height: 18px; margin-bottom: 16px; text-align: center; font-size: 12px; color: var(--neu-text-muted); }
@media (max-width: 400px) {
.controls { grid-template-columns: repeat(5, 1fr); gap: 4px; }
.btn { padding: 10px 4px; font-size: 16px; }
}
@media (max-width: 380px) {
.controls { gap: 4px; }
.btn { min-height: 48px; padding: 8px 2px; }
.epg-right-col { width: 62px; padding: 6px; }
.epg-time { width: 62px; min-width: 62px; padding: 8px 6px; }
.modal-box { min-width: 0; padding: 16px; }
.remote-pad { padding: 8px 10px; }
.rp-dpad { gap: 8px; }
.rp-btn { min-height: 56px; min-width: 56px; font-size: 18px; }
.rp-vol-btn { width: 56px; min-width: 56px; min-height: 56px; font-size: 20px; }
.rp-text-btn { min-height: 56px; font-size: 13px; }
.rp-channel { font-size: 17px; }
.rp-status { padding: 12px; margin-bottom: 12px; }
.rp-numpad { gap: 8px; }
.rp-num-btn { min-height: 48px; font-size: 19px; }
.rp-num-display { min-height: 34px; font-size: 19px; }
}
@media (min-width: 480px) {
.remote-pad { max-width: 420px; margin: 0 auto; }
}
/* Depth: translucent face gradients plus a bright top-left rim make the neumorphic
   relief read on phone screens; recessed wells take the inverse gradient. Accent
   buttons keep their own fill because the gradient overlay is translucent. */
.rp-footer .rp-text-btn.rp-exit { background-color: var(--neu-danger); color: var(--neu-primary-fg); }
.header, .now-playing, .controls-wrapper, .volume-control, .channel-section, .epg-section,
.source-section, .reminder-section, .recording-section, .modal-box,
.btn, .theme-toggle, .view-toggle, .rp-btn, .rp-vol-btn, .rp-text-btn,
.modal-box .mbtns button, #passwordOverlay button { background-image: var(--neu-grad); box-shadow: var(--neu-shadow-out), var(--neu-hi); }
.channel-item, .epg-item, .epg-nav-btn, .source-item, .source-item .sbtns button, .rp-num-btn,
.epg-btn-live, .epg-btn-replay, .epg-btn-timeshift, .epg-btn-remind, .epg-btn-rec { background-image: var(--neu-grad); box-shadow: var(--neu-shadow-out-sm), var(--neu-hi); }
.volume-bar, .rp-vol-track, .rp-num-display, .epg-date-display, .rp-status, .modal-box input,
.modal-box select, #passwordOverlay input { background-image: var(--neu-grad-well); }
/* Phone sized standard remote: the pad must fit one viewport without scrolling. Blocks scale
   with vh clamps so the layout adapts from a 360x640 phone up to a tablet. */
.install-toggle { font-size: 13px; padding: 8px 10px; }
.install-body { line-height: 1.5; word-break: break-word; }
.install-body a { color: var(--neu-primary); text-decoration: underline; }
body.remote-mode { height: 100vh; height: 100dvh; overflow-x: hidden; overflow-y: auto; display: flex; flex-direction: column; --safe-vh: calc((100vh - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px)) / 100); }
/* --safe-vh is 1% of the height the pad can really use: the viewport minus the safe-area insets the
   container reserves, so the whole pad still fits on a notched phone instead of pushing the footer out. */
@supports (height: 100dvh) { body.remote-mode { --safe-vh: calc((100dvh - env(safe-area-inset-top, 0px) - env(safe-area-inset-bottom, 0px)) / 100); } }
/* The pad keeps the full view's horizontal footprint - the same 12px gutter the header sits in - so
   the standard remote lines up with the header above it; only the vertical padding shrinks with the
   screen so the whole pad still fits without scrolling. */
body.remote-mode .container { flex: 1; min-height: 0; display: flex; flex-direction: column; padding-top: max(clamp(6px, calc(var(--safe-vh) * 1.2), 12px), env(safe-area-inset-top, 0px)); padding-right: calc(12px + env(safe-area-inset-right, 0px)); padding-bottom: max(clamp(6px, calc(var(--safe-vh) * 1.2), 12px), env(safe-area-inset-bottom, 0px)); padding-left: calc(12px + env(safe-area-inset-left, 0px)); }
body.remote-mode .header { flex: 0 0 auto; margin-bottom: clamp(6px, calc(var(--safe-vh) * 1.2), 12px); }
body.remote-mode .remote-pad { flex: 1; min-height: 0; display: flex; flex-direction: column; justify-content: space-between; gap: clamp(4px, calc(var(--safe-vh) * 0.9), 12px); max-width: none; }
body.remote-mode .rp-status { padding: clamp(8px, calc(var(--safe-vh) * 1.4), 16px); margin-bottom: 0; }
body.remote-mode .rp-channel { font-size: clamp(15px, calc(var(--safe-vh) * 2.6), 20px); }
body.remote-mode .rp-program { font-size: clamp(11px, calc(var(--safe-vh) * 1.7), 13px); }
body.remote-mode .rp-dpad { gap: clamp(6px, calc(var(--safe-vh) * 1.2), 12px); margin-bottom: 0; }
body.remote-mode .rp-btn { min-height: clamp(36px, calc(var(--safe-vh) * 6.6), 64px); min-width: 0; font-size: clamp(15px, calc(var(--safe-vh) * 2.4), 20px); }
body.remote-mode .rp-vol { gap: clamp(6px, calc(var(--safe-vh) * 1.2), 12px); margin-bottom: 0; }
body.remote-mode .rp-vol-btn { min-height: clamp(36px, calc(var(--safe-vh) * 6.6), 64px); min-width: clamp(36px, calc(var(--safe-vh) * 6.6), 64px); }
body.remote-mode .rp-numpad { gap: clamp(6px, calc(var(--safe-vh) * 1.2), 12px); margin-bottom: 0; }
body.remote-mode .rp-num-btn { min-height: clamp(30px, calc(var(--safe-vh) * 5.2), 56px); font-size: clamp(15px, calc(var(--safe-vh) * 2.4), 22px); }
body.remote-mode .rp-num-display { min-height: clamp(26px, calc(var(--safe-vh) * 4.2), 38px); margin-bottom: clamp(4px, calc(var(--safe-vh) * 0.8), 12px); }
body.remote-mode .rp-num-hint { min-height: clamp(12px, calc(var(--safe-vh) * 2), 18px); margin-bottom: 0; }
body.remote-mode .rp-footer { gap: clamp(6px, calc(var(--safe-vh) * 1.2), 8px); }
body.remote-mode .rp-text-btn { min-height: clamp(36px, calc(var(--safe-vh) * 6.6), 64px); font-size: clamp(11px, calc(var(--safe-vh) * 1.7), 14px); }
@media (min-width: 480px) { body.remote-mode .remote-pad { max-width: 420px; margin: 0 auto; width: 100%; } }
/* ===== Oil UI: warm paper remote =====================================
   The web remote borrows the VOD shelf's warm palette, but keeps its own
   character: tactile keys on soft paper. Orange is reserved for the primary
   action, current selection, and live progress. This block intentionally
   sits last so the legacy rules above remain intact for older clients. */
:root {
color-scheme: light;
--oil-canvas: #f5eee4;
--oil-surface: #fffaf3;
--oil-surface-2: #f8eee2;
--oil-surface-3: #f1e4d3;
--oil-glass: rgba(255, 250, 243, .88);
--oil-well: #f1e5d6;
--oil-line: rgba(94, 63, 38, .11);
--oil-line-strong: rgba(94, 63, 38, .2);
--oil-ink: #2a211a;
--oil-ink-2: #5c4a3b;
--oil-muted: #87715e;
--oil-accent: #d65324;
--oil-accent-strong: #ad3d18;
--oil-accent-soft: #ffe1cc;
--oil-accent-ink: #783015;
--oil-on-accent: #2b1408;
--oil-primary-from: #ffb488;
--oil-primary-to: #ff8f5c;
--oil-mint: #176e57;
--oil-mint-soft: #dcf2e8;
--oil-danger: #b8453f;
--oil-danger-soft: #fbe2dd;
--oil-amber-soft: #f8ebc9;
--oil-amber-ink: #765113;
--oil-focus-ring: rgba(214, 83, 36, .32);
--oil-inset: rgba(86, 54, 26, .07);
--oil-scrollbar: rgba(104, 78, 55, .25);
--oil-glow-one: rgba(255, 177, 109, .32);
--oil-glow-two: rgba(135, 185, 158, .17);
--oil-hero: linear-gradient(122deg, #fffaf0 0%, #ffeddd 56%, #ffdfcb 100%);
--oil-hero-border: rgba(202, 115, 69, .18);
--oil-hero-glow: rgba(255, 190, 139, .42);
--oil-shadow-card: 0 1px 2px rgba(71, 45, 22, .035), 0 14px 30px -22px rgba(89, 52, 24, .25);
--oil-shadow-header: 0 1px 2px rgba(71, 45, 22, .04), 0 18px 36px -25px rgba(89, 52, 24, .28);
--oil-key-shadow: 0 1px 0 rgba(255, 255, 255, .9) inset, 0 2px 4px rgba(86, 54, 26, .055);
--oil-key-shadow-hover: 0 1px 0 rgba(255, 255, 255, .95) inset, 0 7px 14px -7px rgba(97, 55, 24, .24);
--oil-accent-shadow: 0 8px 18px -7px rgba(205, 79, 31, .5), 0 1px 0 rgba(255, 255, 255, .36) inset;
--neu-bg: #f5eee4;
--neu-surface: #fffaf3;
--neu-surface2: #f8eee2;
--neu-well: #f1e5d6;
--neu-text: #2a211a;
--neu-text-muted: #87715e;
--neu-border: rgba(94, 63, 38, .18);
--neu-primary: #d65324;
--neu-primary-fg: #2b1408;
--neu-danger: #b8453f;
--neu-radius: 16px;
--neu-shadow-out: none;
--neu-shadow-out-sm: none;
--neu-shadow-in: none;
--neu-shadow-in-sm: none;
--neu-hi: none;
--neu-grad: none;
--neu-grad-well: none;
}
body.dark-theme {
color-scheme: dark;
--oil-canvas: #16110d;
--oil-surface: #211a15;
--oil-surface-2: #2a221c;
--oil-surface-3: #33281f;
--oil-glass: rgba(28, 22, 17, .88);
--oil-well: #17110e;
--oil-line: rgba(255, 223, 192, .075);
--oil-line-strong: rgba(255, 223, 192, .15);
--oil-ink: #f7ecdf;
--oil-ink-2: #d6c3b0;
--oil-muted: #9e8976;
--oil-accent: #ff9a69;
--oil-accent-strong: #ffb992;
--oil-accent-soft: #3b2519;
--oil-accent-ink: #ffc5a2;
--oil-on-accent: #2a1409;
--oil-primary-from: #ffb083;
--oil-primary-to: #ff8f5c;
--oil-mint: #7ed4b4;
--oil-mint-soft: #1a352c;
--oil-danger: #ff958a;
--oil-danger-soft: #3e211d;
--oil-amber-soft: #3a2d16;
--oil-amber-ink: #f1c777;
--oil-focus-ring: rgba(255, 154, 105, .38);
--oil-inset: rgba(0, 0, 0, .26);
--oil-scrollbar: rgba(255, 222, 185, .22);
--oil-glow-one: rgba(194, 98, 48, .17);
--oil-glow-two: rgba(94, 137, 115, .09);
--oil-hero: linear-gradient(122deg, #2b1e15 0%, #281a13 55%, #201711 100%);
--oil-hero-border: rgba(255, 176, 131, .16);
--oil-hero-glow: rgba(218, 112, 61, .2);
--oil-shadow-card: 0 1px 0 rgba(255, 255, 255, .025) inset, 0 16px 34px -24px rgba(0, 0, 0, .92);
--oil-shadow-header: 0 1px 0 rgba(255, 255, 255, .03) inset, 0 18px 38px -25px rgba(0, 0, 0, .9);
--oil-key-shadow: 0 1px 0 rgba(255, 255, 255, .04) inset, 0 2px 4px rgba(0, 0, 0, .22);
--oil-key-shadow-hover: 0 1px 0 rgba(255, 255, 255, .06) inset, 0 8px 16px -8px rgba(0, 0, 0, .7);
--oil-accent-shadow: 0 8px 18px -7px rgba(0, 0, 0, .55), 0 1px 0 rgba(255, 255, 255, .34) inset;
--neu-bg: #16110d;
--neu-surface: #211a15;
--neu-surface2: #2a221c;
--neu-well: #17110e;
--neu-text: #f7ecdf;
--neu-text-muted: #9e8976;
--neu-border: rgba(255, 223, 192, .15);
--neu-primary: #ff9a69;
--neu-primary-fg: #2a1409;
--neu-danger: #ff958a;
--neu-shadow-out: none;
--neu-shadow-out-sm: none;
--neu-shadow-in: none;
--neu-shadow-in-sm: none;
--neu-hi: none;
--neu-grad: none;
--neu-grad-well: none;
}
html { background: var(--oil-canvas); }
body { font-family: Inter, 'Segoe UI', 'PingFang SC', 'Microsoft YaHei', Roboto, sans-serif; color: var(--oil-ink); background-color: var(--oil-canvas); background-image: radial-gradient(1100px 540px at 8% -8%, var(--oil-glow-one), transparent 64%), radial-gradient(900px 520px at 98% 8%, var(--oil-glow-two), transparent 68%); background-repeat: no-repeat; -webkit-font-smoothing: antialiased; transition: background-color .18s ease, color .18s ease; }
body.dark-theme, body.theme-dark { color: var(--oil-ink); }
button, a { -webkit-tap-highlight-color: transparent; }
button:focus-visible, a:focus-visible, [role='slider']:focus-visible { outline: 2px solid var(--oil-accent); outline-offset: 2px; }
.container { max-width: 1240px; padding: calc(18px + env(safe-area-inset-top, 0px)) calc(20px + env(safe-area-inset-right, 0px)) calc(28px + env(safe-area-inset-bottom, 0px)) calc(20px + env(safe-area-inset-left, 0px)); }
.header { min-height: 62px; padding: 10px 12px 10px 14px; gap: 10px; margin-bottom: 14px; color: var(--oil-ink); background: var(--oil-glass); border: 1px solid var(--oil-line); border-radius: 24px; box-shadow: var(--oil-shadow-header); -webkit-backdrop-filter: blur(18px); backdrop-filter: blur(18px); }
.header h1 { gap: 10px; font-size: 20px; font-weight: 800; letter-spacing: -.04em; line-height: 1.1; color: var(--oil-ink); }
.remote-brand-mark { flex: 0 0 auto; display: inline-flex; align-items: center; justify-content: center; width: 34px; height: 34px; padding-left: 2px; border-radius: 12px; color: var(--oil-on-accent); background: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); box-shadow: var(--oil-accent-shadow); font-size: 12px; line-height: 1; }
.header-actions { gap: 6px; }
.header-actions > button { height: 38px; min-height: 38px; padding: 0 14px; border: 1px solid var(--oil-line); border-radius: 999px; color: var(--oil-ink-2); background: var(--oil-surface); font-size: 13px; font-weight: 700; line-height: 1; box-shadow: none; transition: background-color .15s ease, color .15s ease, border-color .15s ease, transform .15s ease; }
.header-actions > button.icon-toggle { width: 38px; min-width: 38px; height: 38px; padding: 0; font-size: 17px; }
.header-actions .view-toggle { padding: 0 14px; color: var(--oil-accent-ink); background: var(--oil-accent-soft); border-color: rgba(214, 83, 36, .2); font-weight: 750; }
.header-actions .install-toggle { padding: 0 12px; font-size: 12.5px; }
.header-actions #voiceFab { filter: grayscale(1); opacity: .78; font-size: 15px; }
.header-actions .vod-entry-link { display: inline-flex; align-items: center; justify-content: center; gap: 7px; flex: 0 0 auto; width: auto; height: 38px; min-height: 38px; margin: 0 3px 0 0; padding: 0 17px; border: 1px solid rgba(255, 255, 255, .28); border-radius: 999px; color: var(--oil-on-accent); background: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); box-shadow: var(--oil-accent-shadow); font-size: 13.5px; font-weight: 800; line-height: 1; text-decoration: none; transition: transform .15s ease, filter .15s ease; }
.header-actions .vod-entry-link::before { content: '▶'; font-size: 9px; }
.header-actions .vod-entry-link:hover { filter: saturate(1.06) brightness(1.03); transform: translateY(-1px); }
.header-actions .vod-entry-link:active { filter: brightness(.97); transform: translateY(0) scale(.98); }
body.dark-theme .header-actions > button { background-color: var(--oil-surface-2); }
body.dark-theme .header-actions .view-toggle { color: var(--oil-accent-ink); background-color: var(--oil-accent-soft); border-color: rgba(255, 154, 105, .18); }
body.dark-theme .header-actions .vod-entry-link { color: var(--oil-on-accent); background-color: var(--oil-accent); }
.now-playing { padding: 22px 24px; margin-bottom: 12px; color: var(--oil-ink); background: var(--oil-hero); border: 1px solid var(--oil-hero-border); border-radius: 26px; box-shadow: var(--oil-shadow-card); }
.now-playing::after { content: ''; position: absolute; top: -110px; right: -58px; width: 310px; height: 310px; border-radius: 50%; background: radial-gradient(circle, var(--oil-hero-glow), transparent 68%); pointer-events: none; }
.now-playing-info { position: relative; z-index: 1; align-items: flex-start; gap: 14px; }
.now-playing-left { gap: 5px; }
.now-playing-channel-row { gap: 5px 10px; }
.now-playing-channel { color: var(--oil-ink); font-size: clamp(26px, 3vw, 38px); font-weight: 800; letter-spacing: -.045em; line-height: 1.12; }
.now-playing-sep { display: none; }
.now-playing-program { color: var(--oil-ink-2); font-size: 15px; font-weight: 650; line-height: 1.45; }
.now-playing-program-time { display: inline-block; margin-left: 0; color: var(--oil-muted); font-size: 12px; font-weight: 550; font-variant-numeric: tabular-nums; line-height: 1.5; }
.now-playing-mode, .rp-mode { display: inline-flex; align-items: center; gap: 6px; flex-shrink: 0; padding: 6px 11px; border-radius: 999px; color: var(--oil-ink-2); background: var(--oil-surface-3); font-size: 11px; font-weight: 800; letter-spacing: .04em; line-height: 1.1; white-space: nowrap; }
.now-playing-mode.mode-live, .rp-mode.mode-live { color: var(--oil-on-accent); background: linear-gradient(135deg, var(--oil-primary-from), var(--oil-primary-to)); box-shadow: 0 4px 12px -6px rgba(196, 75, 29, .55); }
.now-playing-mode.mode-live::before { content: ''; width: 6px; height: 6px; border-radius: 50%; background: currentColor; animation: oilBreathe 1.9s ease-in-out infinite; }
.now-playing-mode.mode-replay, .rp-mode.mode-replay, .now-playing-mode.mode-recording, .rp-mode.mode-recording { color: var(--oil-danger); background: var(--oil-danger-soft); }
.now-playing-mode.mode-timeshift, .rp-mode.mode-timeshift { color: var(--oil-mint); background: var(--oil-mint-soft); }
.now-playing-mode.mode-local, .rp-mode.mode-local { color: var(--oil-ink-2); background: var(--oil-surface-3); }
@keyframes oilBreathe { 0%, 100% { opacity: 1; transform: scale(1); } 50% { opacity: .45; transform: scale(.82); } }
.controls-wrapper { position: relative; padding: 14px; margin-bottom: 12px; color: var(--oil-ink); background: var(--oil-surface); border: 1px solid var(--oil-line); border-radius: 26px; box-shadow: var(--oil-shadow-card); }
.controls { gap: 8px; }
.controls + .controls { margin-top: 8px; }
.btn { min-height: 66px; gap: 5px; padding: 10px 4px; color: var(--oil-ink-2); background: var(--oil-surface-2); border: 1px solid var(--oil-line); border-radius: 17px; box-shadow: var(--oil-key-shadow); transition: transform .14s ease, background-color .14s ease, border-color .14s ease, box-shadow .14s ease, color .14s ease; }
.btn .icon { width: 21px; height: 21px; color: var(--oil-ink-2); transition: color .14s ease, transform .14s ease; }
.btn span { color: var(--oil-ink-2); font-size: 12px; font-weight: 650; line-height: 1.2; }
.btn:hover { background: var(--oil-surface); border-color: var(--oil-line-strong); box-shadow: var(--oil-key-shadow-hover); transform: translateY(-1px); }
.btn:hover .icon { color: var(--oil-accent-strong); }
.btn:active { background: var(--oil-surface-3); box-shadow: inset 0 2px 4px var(--oil-inset); transform: translateY(1px) scale(.985); }
.btn.active { color: var(--oil-accent-ink); background: var(--oil-accent-soft); border-color: rgba(214, 83, 36, .32); box-shadow: inset 0 1px 2px rgba(134, 56, 24, .12); }
.btn.active span, .btn.active .icon { color: var(--oil-accent-ink); }
.btn.btn-play { color: var(--oil-on-accent); background: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); border-color: rgba(255, 255, 255, .22); box-shadow: var(--oil-accent-shadow); }
.btn.btn-play .icon, .btn.btn-play span { color: var(--oil-on-accent); }
.btn.btn-play:hover { background: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); filter: brightness(1.035); box-shadow: var(--oil-accent-shadow), 0 0 0 3px var(--oil-focus-ring); }
.btn.btn-play .icon { transform: translateX(1px); }
.btn.btn-stop, .btn.btn-exit { color: var(--oil-ink-2); }
body.dark-theme .btn, body.dark-theme .theme-toggle, body.dark-theme .view-toggle { color: var(--oil-ink-2); background-color: var(--oil-surface-2); }
body.dark-theme .btn:hover { background-color: var(--oil-surface-3); }
body.dark-theme .btn.btn-play { background-color: var(--oil-accent); }
body.dark-theme .header .view-toggle { background-color: var(--oil-accent-soft); }
body.dark-theme .header .vod-entry-link { background-color: var(--oil-accent); color: var(--oil-on-accent); }
.ts-scrubber { margin-top: 14px; padding-top: 12px; border-top: 1px solid var(--oil-line); }
/* Replay stays useful on the compact phone remote: keep its programme scrubber visible as its own card. */
body.remote-mode.replay-mode .container { flex: 0 0 auto; min-height: 100%; }
body.remote-mode.replay-mode .remote-pad { order: 2; flex: 0 0 auto; }
body.remote-mode.replay-mode .controls-wrapper { order: 1; flex: 0 0 auto; display: block; margin: 2px 0 12px; padding: 0; color: var(--oil-ink); background: transparent; border: 0; border-radius: 0; box-shadow: none; }
body.remote-mode.replay-mode .controls-wrapper > .controls, body.remote-mode.replay-mode .controls-wrapper > #tsScrubber { display: none; }
body.remote-mode.replay-mode .controls-wrapper > .replay-scrubber { display: block !important; margin-top: 0; padding: 16px; background: var(--oil-surface); border: 1px solid var(--oil-line); border-radius: 24px; box-shadow: var(--oil-shadow-card); }
.ts-head { color: var(--oil-muted); margin-bottom: 4px; }
.ts-clock { color: var(--oil-ink); font-weight: 700; }
.ts-icon { fill: var(--oil-muted); }
.ts-track { height: 8px; border-radius: 999px; background: var(--oil-well); box-shadow: inset 0 1px 2px var(--oil-inset); }
.ts-fill { background: var(--oil-accent); opacity: .28; }
.ts-knob { width: 16px; height: 16px; top: 50%; margin: -8px 0 0 -8px; border-radius: 50%; background: var(--oil-surface); border: 3px solid var(--oil-accent); box-shadow: 0 2px 6px rgba(71, 37, 15, .25); }
.ts-scale, .ts-detail-sub { color: var(--oil-muted); }
.ts-detail-main { color: var(--oil-ink); }
.ts-band { margin-top: 10px; padding-bottom: 3px; }
.ts-band-inner { height: 78px; border-radius: 17px; background: var(--oil-well); box-shadow: inset 0 1px 3px var(--oil-inset); }
.ts-block { top: 7px; bottom: 7px; border-radius: 11px; color: var(--oil-ink); background: var(--oil-surface-2); border: 1px solid var(--oil-line); box-shadow: none; }
.ts-block-time { color: var(--oil-muted); }
.ts-block.current { background: var(--oil-accent-soft); box-shadow: inset 0 0 0 1px var(--oil-accent); }
.ts-block.current .ts-block-name { color: var(--oil-accent-ink); }
.ts-block.live { background: var(--oil-mint-soft); box-shadow: inset 0 0 0 1px var(--oil-mint); }
.ts-block.live .ts-block-name { color: var(--oil-mint); }
.ts-block.out { opacity: .45; background: transparent; border: 1px dashed var(--oil-line-strong); box-shadow: none; }
.ts-playhead { background: var(--oil-accent); box-shadow: 0 0 0 1px var(--oil-accent); }
.ts-playhead::before { background: var(--oil-surface); border-color: var(--oil-accent); }
.ts-live { background: var(--oil-mint); }
.volume-control { gap: 12px; padding: 13px 17px; margin-bottom: 12px; color: var(--oil-ink); background: var(--oil-surface); border: 1px solid var(--oil-line); border-radius: 22px; box-shadow: var(--oil-shadow-card); }
.volume-icon { width: 19px; height: 19px; color: var(--oil-muted); }
.volume-bar { height: 10px; border-radius: 999px; background: var(--oil-well); box-shadow: inset 0 1px 2px var(--oil-inset); }
.volume-fill { border-radius: 999px; background: linear-gradient(90deg, var(--oil-primary-from), var(--oil-primary-to)); box-shadow: none; transition: width .2s ease; }
.volume-value { min-width: 42px; color: var(--oil-ink); font-size: 13px; font-weight: 800; font-variant-numeric: tabular-nums; }
.volume-step { flex: 0 0 44px; width: 44px; height: 44px; padding: 0; display: inline-flex; align-items: center; justify-content: center; color: var(--oil-ink-2); background: var(--oil-surface-2); border: 1px solid var(--oil-line); border-radius: 50%; box-shadow: var(--oil-key-shadow); font-size: 21px; font-weight: 600; line-height: 1; cursor: pointer; touch-action: manipulation; transition: transform .14s ease, background-color .14s ease, border-color .14s ease; }
.volume-step:hover { color: var(--oil-accent-strong); background: var(--oil-surface); border-color: var(--oil-line-strong); transform: translateY(-1px); }
.volume-step:active { background: var(--oil-surface-3); box-shadow: inset 0 2px 4px var(--oil-inset); transform: translateY(1px) scale(.97); }
.volume-step:focus-visible, .volume-bar:focus-visible, .rp-vol-track:focus-visible { outline: 2px solid var(--oil-accent); outline-offset: 3px; }
.replay-scrubber .ts-detail { margin-top: 7px; }
.channel-section, .epg-section, .reminder-section, .recording-section { padding: 17px; margin-bottom: 14px; color: var(--oil-ink); background: var(--oil-surface); border: 1px solid var(--oil-line); border-radius: 24px; box-shadow: var(--oil-shadow-card); }
.section-title, .epg-header-title { margin-bottom: 12px; color: var(--oil-muted); font-size: 11px; font-weight: 800; letter-spacing: .12em; text-transform: none; }
.channel-section > div:first-child { margin-bottom: 12px !important; gap: 10px; }
.channel-section .section-title { display: flex; align-items: center; flex-wrap: wrap; gap: 5px; margin: 0; }
.channel-section .section-title span { color: var(--oil-muted) !important; font-size: 11px !important; font-weight: 600 !important; }
.channel-section > div:first-child > .btn { flex: 0 0 auto; flex-direction: row; min-height: 32px !important; padding: 0 13px !important; color: var(--oil-accent-ink) !important; background: var(--oil-accent-soft); border: 1px solid rgba(214, 83, 36, .17); border-radius: 999px; box-shadow: none; font-size: 12px !important; font-weight: 700; transition: background-color .15s ease, transform .15s ease; }
.channel-section > div:first-child > .btn:hover { box-shadow: none; transform: translateY(-1px); background: var(--oil-accent-soft); }
.channel-grid { gap: 8px; max-height: 356px; padding: 2px 4px 6px 2px; scroll-padding: 10px 0; scrollbar-gutter: stable; }
.channel-item { gap: 11px; padding: 10px 13px; color: var(--oil-ink); background: var(--oil-surface-2); border: 1px solid transparent; border-radius: 17px; box-shadow: none; transition: background-color .15s ease, border-color .15s ease, transform .15s ease; }
.channel-item:hover { background: var(--oil-surface-3); border-color: var(--oil-line); box-shadow: none; }
.channel-item.active { background: var(--oil-accent-soft); border-color: rgba(214, 83, 36, .34); box-shadow: inset 0 0 0 1px rgba(255, 255, 255, .28); }
.channel-item .logo { width: 72px; height: 52px; flex: 0 0 72px; border-radius: 11px; background: var(--oil-surface); color: var(--oil-muted); overflow: hidden; }
.channel-item .logo img { max-height: 52px; }
.channel-item .name { color: var(--oil-ink); font-size: 13px; font-weight: 750; line-height: 1.5; }
.channel-item .program { margin-top: 1px; color: var(--oil-accent-strong); font-size: 11.5px; font-weight: 600; line-height: 1.45; }
.channel-item.active .program { color: var(--oil-accent-ink); }
.channel-item .time { margin-left: 0; margin-top: 1px; color: var(--oil-muted); font-size: 10.5px; font-weight: 550; font-variant-numeric: tabular-nums; line-height: 1.4; }
.ch-number { min-width: 22px; margin-right: 6px; padding: 1px 6px; border-radius: 6px; color: var(--oil-muted); background: var(--oil-well); box-shadow: none; font-size: 10.5px; font-weight: 750; line-height: 1.5; }
.channel-item.active .ch-number { color: var(--oil-on-accent); background: var(--oil-accent); }
body.dark-theme .channel-item { color: var(--oil-ink); background-color: var(--oil-surface-2); }
body.dark-theme .channel-item:hover { background-color: var(--oil-surface-3); }
body.dark-theme .channel-item.active { background-color: var(--oil-accent-soft); }
.epg-header { gap: 8px; margin-bottom: 10px; }
.epg-channel-name { color: var(--oil-ink); font-size: 14px; font-weight: 800; letter-spacing: -.01em; }
.epg-date-nav { gap: 5px; }
.epg-nav-btn { min-width: 30px; min-height: 30px; padding: 0 9px; border: 1px solid var(--oil-line); border-radius: 10px; color: var(--oil-ink-2); background: var(--oil-surface-2); box-shadow: none; font-size: 11px; font-weight: 700; transition: background-color .15s ease, border-color .15s ease; }
.epg-nav-btn:hover { background: var(--oil-surface-3); border-color: var(--oil-line-strong); box-shadow: none; }
.epg-date-display { min-width: 58px; min-height: 30px; display: inline-flex; align-items: center; justify-content: center; padding: 0 9px; border: 1px solid var(--oil-line); border-radius: 10px; color: var(--oil-ink); background: var(--oil-well); box-shadow: none; font-size: 12px; font-weight: 700; }
.epg-timeline { margin-bottom: 8px; color: var(--oil-muted); font-weight: 600; }
.epg-current-time { color: var(--oil-accent-strong); }
.epg-list { max-height: 272px; padding-right: 3px; }
.epg-item { margin-bottom: 7px; border: 1px solid transparent; border-radius: 15px; color: var(--oil-ink); background: var(--oil-surface-2); box-shadow: none; transition: background-color .15s ease, border-color .15s ease; }
.epg-item:hover { background: var(--oil-surface-3); border-color: var(--oil-line); box-shadow: none; }
.epg-item.current { border: 1px solid rgba(214, 83, 36, .28); border-left: 3px solid var(--oil-accent); background: var(--oil-accent-soft); box-shadow: none; }
.epg-item.past { opacity: .48; }
.epg-item-live, .epg-item-replay, .epg-item-reminder { border-bottom: none; }
.epg-time { width: 92px; min-width: 88px; padding: 11px 12px; color: var(--oil-muted); font-size: 11px; font-weight: 650; font-variant-numeric: tabular-nums; line-height: 1.45; }
.epg-time-end { margin-top: 0; color: var(--oil-muted); font-size: 10px; }
.epg-content { padding: 11px 10px; color: var(--oil-ink); }
.epg-name { color: var(--oil-ink); font-weight: 650; }
.epg-desc { color: var(--oil-muted); }
.epg-badge, .epg-btn-live, .epg-btn-replay, .epg-btn-timeshift, .epg-btn-remind, .epg-btn-rec { border: none; border-radius: 999px; padding: 6px 10px; font-size: 10px; font-weight: 750; box-shadow: none; }
.epg-badge-live, .epg-btn-live { color: var(--oil-accent-ink); background: var(--oil-accent-soft); }
.epg-badge-replay, .epg-badge-next, .epg-btn-replay { color: var(--oil-mint); background: var(--oil-mint-soft); }
.epg-badge-reminder, .epg-btn-remind, .epg-btn-timeshift { color: var(--oil-mint); background: var(--oil-mint-soft); }
.epg-btn-rec { color: var(--oil-amber-ink); background: var(--oil-amber-soft); }
.epg-right-col { width: 86px; padding: 9px; }
body.dark-theme .epg-item, body.dark-theme .epg-nav-btn { background-color: var(--oil-surface-2); }
body.dark-theme .epg-item:hover, body.dark-theme .epg-nav-btn:hover { background-color: var(--oil-surface-3); }
body.dark-theme .epg-item.current { background-color: var(--oil-accent-soft); }
.source-section { padding: 16px; border: 1px solid var(--oil-line); border-radius: 22px; background: var(--oil-surface); box-shadow: var(--oil-shadow-card); }
.source-item { border: 1px solid var(--oil-line); border-radius: 15px; background: var(--oil-surface-2); box-shadow: none; }
.source-item.active { border-color: rgba(214, 83, 36, .28); background: var(--oil-accent-soft); box-shadow: none; }
.source-item .sname { color: var(--oil-ink); }
.source-item .surl, .source-item .sactive { color: var(--oil-muted); }
.source-item .sactive { color: var(--oil-accent-strong); }
.source-item .sbtns button { border: 1px solid var(--oil-line); border-radius: 9px; color: var(--oil-ink-2); background: var(--oil-surface); box-shadow: none; }
.source-item .sbtns button:hover { border-color: var(--oil-line-strong); box-shadow: none; }
.reminder-item, .recording-item { border-radius: 13px; background: var(--oil-surface-2); box-shadow: none; }
.reminder-item .rprogram { color: var(--oil-ink); }
.reminder-item .rtime, .recording-item .rcstatus { color: var(--oil-muted); }
.loading { color: var(--oil-muted); }
.modal-box { border: 1px solid var(--oil-line); border-radius: 24px; color: var(--oil-ink); background: var(--oil-surface); box-shadow: 0 28px 70px -24px rgba(40, 22, 9, .48); }
.modal-box h3 { color: var(--oil-ink); }
.modal-box label, .modal-box .rem-info { color: var(--oil-ink-2); }
.modal-box input, .modal-box select { border: 1px solid var(--oil-line); border-radius: 12px; color: var(--oil-ink); background: var(--oil-well); box-shadow: none; }
.modal-box .mbtns button { border: 1px solid var(--oil-line); border-radius: 999px; color: var(--oil-ink-2); background: var(--oil-surface-2); box-shadow: none; }
.modal-box .mbtns .mok { border-color: transparent; color: var(--oil-on-accent); background: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); }
.modal-box .mbtns .mcancel { background: var(--oil-surface-2); }
.modal-overlay, .voice-overlay { background: var(--oil-canvas); }
.voice-box { border: 1px solid var(--oil-line); border-radius: 24px; background: var(--oil-surface); box-shadow: var(--oil-shadow-card); }
.voice-mic { border: 1px solid var(--oil-line); border-radius: 50%; color: var(--oil-accent-ink); background: var(--oil-accent-soft); box-shadow: none; }
.voice-mic.listening { color: var(--oil-on-accent); background: var(--oil-accent); }
.voice-row input { border: 1px solid var(--oil-line); background: var(--oil-well); color: var(--oil-ink); box-shadow: none; }
.voice-row button, .voice-foot button.on { color: var(--oil-on-accent); background: var(--oil-accent); box-shadow: none; }
.voice-option { border: 1px solid var(--oil-line); color: var(--oil-ink); background: var(--oil-surface-2); box-shadow: none; }
.voice-foot button { color: var(--oil-ink-2); background: var(--oil-surface-2); box-shadow: none; }
#passwordOverlay { background: var(--oil-canvas); }
#passwordOverlay input { border: 1px solid var(--oil-line); background: var(--oil-surface); color: var(--oil-ink); box-shadow: none; }
#passwordOverlay button { color: var(--oil-on-accent); background: var(--oil-accent); box-shadow: none; }
::-webkit-scrollbar { width: 6px; height: 6px; }
::-webkit-scrollbar-thumb { background: var(--oil-scrollbar); border-radius: 999px; }
/* Standard remote: big, rounded keycaps with one clear command centre. */
body.remote-mode .rp-status { padding: 16px 18px; margin-bottom: 0; text-align: left; border: 1px solid var(--oil-hero-border); border-radius: 24px; background: var(--oil-hero); box-shadow: var(--oil-shadow-card); }
body.remote-mode .rp-channel { color: var(--oil-ink); font-weight: 800; letter-spacing: -.035em; line-height: 1.2; }
body.remote-mode .rp-program { color: var(--oil-ink-2); font-weight: 550; }
body.remote-mode .rp-mode { margin-top: 8px; padding: 4px 10px; border-radius: 999px; font-size: 10.5px; font-weight: 800; letter-spacing: .04em; background: var(--oil-surface-3); }
body.remote-mode .rp-mode.mode-live { color: var(--oil-on-accent); background: linear-gradient(135deg, var(--oil-primary-from), var(--oil-primary-to)); }
body.remote-mode .rp-mode.mode-replay, body.remote-mode .rp-mode.mode-recording { color: var(--oil-danger); background: var(--oil-danger-soft); }
body.remote-mode .rp-mode.mode-timeshift { color: var(--oil-mint); background: var(--oil-mint-soft); }
body.remote-mode .rp-btn, body.remote-mode .rp-vol-btn, body.remote-mode .rp-num-btn, body.remote-mode .rp-text-btn { color: var(--oil-ink-2); background-color: var(--oil-surface); background-image: none; border: 1px solid var(--oil-line); box-shadow: var(--oil-key-shadow); transition: transform .13s ease, background-color .13s ease, border-color .13s ease, box-shadow .13s ease; -webkit-user-select: none; user-select: none; }
body.remote-mode .rp-btn:hover, body.remote-mode .rp-vol-btn:hover, body.remote-mode .rp-text-btn:hover { background-color: var(--oil-surface-2); border-color: var(--oil-line-strong); }
body.remote-mode .rp-num-btn:hover { background-color: var(--oil-surface-2); border-color: var(--oil-line-strong); }
body.remote-mode .rp-btn:active, body.remote-mode .rp-vol-btn:active, body.remote-mode .rp-num-btn:active, body.remote-mode .rp-text-btn:active { background-color: var(--oil-surface-3); box-shadow: inset 0 2px 4px var(--oil-inset); transform: translateY(1px) scale(.985); }
body.remote-mode .rp-btn { border-radius: 23px; font-weight: 700; }
body.remote-mode .rp-dpad .rp-btn { color: var(--oil-ink-2); }
body.remote-mode .rp-dpad .rp-ok { color: var(--oil-on-accent); background-color: var(--oil-accent); background-image: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); border-color: rgba(255, 255, 255, .22); box-shadow: var(--oil-accent-shadow); font-size: clamp(16px, calc(var(--safe-vh) * 2.25), 20px); letter-spacing: .04em; }
body.remote-mode .rp-dpad .rp-ok:hover { background-color: var(--oil-accent); filter: brightness(1.035); }
body.remote-mode .rp-dpad .rp-ok:active { background-image: none; background-color: var(--oil-accent); box-shadow: inset 0 2px 4px rgba(107, 39, 12, .28); }
body.remote-mode .rp-vol-btn { border-radius: 21px; color: var(--oil-ink-2); }
body.remote-mode .rp-vol-track { height: 10px; border: none; border-radius: 999px; background-color: var(--oil-well); background-image: none; box-shadow: inset 0 1px 2px var(--oil-inset); }
body.remote-mode .rp-vol-fill { background: linear-gradient(90deg, var(--oil-primary-from), var(--oil-primary-to)); border-radius: 999px; box-shadow: none; }
body.remote-mode .rp-num-display { justify-content: flex-start; padding: 0 16px; border: 1px solid var(--oil-line); border-radius: 15px; color: var(--oil-ink); background-color: var(--oil-well); background-image: none; box-shadow: inset 0 1px 2px var(--oil-inset); font-weight: 800; font-variant-numeric: tabular-nums; }
body.remote-mode .rp-num-display.rp-num-empty { color: var(--oil-muted); font-weight: 500; letter-spacing: .01em; }
body.remote-mode .rp-num-hint { color: var(--oil-muted); font-weight: 550; }
body.remote-mode .rp-num-btn { border-radius: 19px; color: var(--oil-ink); font-weight: 700; font-variant-numeric: tabular-nums; }
body.remote-mode .rp-num-btn.rp-num-ok { color: var(--oil-on-accent); background-color: var(--oil-accent); background-image: linear-gradient(145deg, var(--oil-primary-from), var(--oil-primary-to)); border-color: rgba(255, 255, 255, .22); box-shadow: var(--oil-accent-shadow); }
body.remote-mode .rp-num-btn.rp-num-ok:active { background-image: none; background-color: var(--oil-accent); box-shadow: inset 0 2px 4px rgba(107, 39, 12, .28); }
body.remote-mode .rp-footer { gap: 7px; }
body.remote-mode .rp-text-btn { border-radius: 17px; font-weight: 650; }
body.remote-mode .rp-footer .rp-text-btn.rp-exit { color: var(--oil-danger); background-color: var(--oil-danger-soft); border-color: rgba(184, 69, 63, .18); box-shadow: none; }
body.remote-mode .rp-footer .rp-text-btn.rp-exit:hover { background-color: var(--oil-danger-soft); border-color: rgba(184, 69, 63, .35); }
body.remote-mode .rp-footer .rp-text-btn.rp-exit:active { background-color: var(--oil-danger-soft); box-shadow: inset 0 2px 4px rgba(117, 40, 36, .14); }
body.dark-theme.remote-mode .rp-btn, body.dark-theme.remote-mode .rp-vol-btn, body.dark-theme.remote-mode .rp-num-btn, body.dark-theme.remote-mode .rp-text-btn { color: var(--oil-ink-2); background-color: var(--oil-surface); }
body.dark-theme.remote-mode .rp-dpad .rp-ok, body.dark-theme.remote-mode .rp-num-btn.rp-num-ok { color: var(--oil-on-accent); background-color: var(--oil-accent); }
body.dark-theme.remote-mode .rp-footer .rp-text-btn.rp-exit { color: var(--oil-danger); background-color: var(--oil-danger-soft); }
body.dark-theme.remote-mode .rp-vol-track, body.dark-theme.remote-mode .rp-num-display { background-color: var(--oil-well); }
@media (hover: hover) {
body.remote-mode .rp-btn:hover, body.remote-mode .rp-vol-btn:hover, body.remote-mode .rp-text-btn:hover { transform: translateY(-1px); box-shadow: var(--oil-key-shadow-hover); }
body.remote-mode .rp-dpad .rp-ok:hover, body.remote-mode .rp-num-btn.rp-num-ok:hover { box-shadow: var(--oil-accent-shadow); }
}
/* Desktop: the full remote becomes a calm editing-desk layout instead of a phone column. */
@media (min-width: 760px) {
.now-playing { padding: 25px 28px; }
.controls-wrapper { padding: 17px; }
.controls-wrapper { display: flex; flex-wrap: wrap; gap: 8px; align-items: stretch; }
.controls-wrapper > .controls { display: contents; }
.controls-wrapper .ts-scrubber { flex: 1 0 100%; width: 100%; }
.controls-wrapper .btn { flex: 1 1 96px; min-width: 94px; min-height: 70px; }
.controls-wrapper .btn.btn-play { flex: 1.25 1 126px; }
.controls-wrapper .btn.btn-fullscreen { order: 1; }
.controls-wrapper .btn.btn-play { order: 2; }
.controls-wrapper .btn.btn-pause { order: 3; }
.controls-wrapper .btn.btn-stop { order: 4; }
.controls-wrapper .btn.btn-mute { order: 5; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(1) { order: 6; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(2) { order: 7; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(3) { order: 8; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(4) { order: 9; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(5) { order: 10; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(6) { order: 11; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(7) { order: 12; }
.controls-wrapper .controls:nth-of-type(2) .btn:nth-child(8) { order: 13; }
.controls-wrapper .ts-scrubber { order: 20; }
.channel-grid { grid-template-columns: repeat(auto-fill, minmax(288px, 1fr)); max-height: 348px; }
.volume-control { padding: 14px 19px; }
}
@media (max-width: 600px) {
.container { padding-top: calc(10px + env(safe-area-inset-top, 0px)); padding-right: calc(10px + env(safe-area-inset-right, 0px)); padding-bottom: calc(22px + env(safe-area-inset-bottom, 0px)); padding-left: calc(10px + env(safe-area-inset-left, 0px)); }
.header { flex-wrap: wrap; row-gap: 8px; min-height: 0; padding: 10px; margin-bottom: 10px; border-radius: 23px; }
.header h1 { flex: 1 1 100%; gap: 9px; padding: 0 2px; font-size: 19px; }
.remote-brand-mark { width: 32px; height: 32px; border-radius: 11px; font-size: 11px; }
.header-actions { flex: 1 1 100%; flex-wrap: wrap; gap: 4px; min-width: 0; }
.header-actions > button { flex: 0 0 auto; height: 36px; min-height: 36px; padding: 0 12px; font-size: 12.5px; }
.header-actions > button.icon-toggle { width: 34px; min-width: 34px; height: 36px; font-size: 16px; }
.header-actions .view-toggle { padding: 0 12px; }
.header-actions .install-toggle { padding: 0 11px; font-size: 12px; }
.header-actions .vod-entry-link { height: 36px; min-height: 36px; margin-right: auto; padding: 0 15px; font-size: 13px; }
.now-playing { padding: 18px 18px 19px; border-radius: 23px; margin-bottom: 9px; }
.now-playing-channel { font-size: 26px; }
.now-playing-program { font-size: 13.5px; }
.now-playing-program-time { font-size: 11px; }
.now-playing-mode { padding: 5px 9px; font-size: 10.5px; }
.controls-wrapper { padding: 10px; border-radius: 23px; margin-bottom: 9px; }
.controls { gap: 6px; }
.controls + .controls { margin-top: 6px; }
.btn { min-height: 61px; padding: 8px 3px; border-radius: 16px; }
.btn .icon { width: 19px; height: 19px; }
.btn span { font-size: 11.5px; }
.volume-control { padding: 12px 14px; border-radius: 20px; margin-bottom: 10px; }
.channel-section, .epg-section { padding: 14px; border-radius: 22px; margin-bottom: 11px; }
.channel-item { padding: 9px 11px; border-radius: 16px; }
.epg-item { border-radius: 14px; }
}
@media (max-width: 365px) {
.header-actions > button { padding: 0 9px; font-size: 12px; }
.header-actions > button.icon-toggle { width: 32px; min-width: 32px; }
.header-actions .view-toggle { padding: 0 9px; font-size: 12px; }
.header-actions .install-toggle { padding: 0 8px; font-size: 11.5px; }
.header-actions .vod-entry-link { padding: 0 12px; font-size: 12.5px; }
.btn { min-height: 56px; }
}
@media (prefers-reduced-motion: reduce) {
body, .btn, .theme-toggle, .view-toggle, .vod-entry-link, .rp-btn, .rp-vol-btn, .rp-vol-fill, .rp-num-btn, .rp-text-btn, .volume-fill, .channel-item, .epg-item { transition: none !important; }
.now-playing-mode.mode-live::before, .loading::after { animation: none !important; }
}
</style>
</head>
<body>
<div id=""passwordOverlay"" style=""display:none;"">
<h2>__PWD_TITLE__</h2>
<input type=""password"" id=""pwdInput"" placeholder=""__PWD_PH__"" onkeydown=""if(event.key==='Enter')doAuth()""/>
<button onclick=""doAuth()"">__PWD_OK__</button>
<div class=""error"" id=""authError"">__PWD_ERR__</div>
</div>
<div class=""container"">
<div class=""header"">
<h1><span class=""remote-brand-mark"" aria-hidden=""true"">▶</span><span class=""header-title"">__TITLE_BAR__</span></h1>
<div class=""header-actions"">
<a class=""vod-entry-link"" href=""/vod"">__VOD_ENTRY__</a>
<button class=""view-toggle"" id=""viewToggle"" onclick=""toggleRemoteView()"" data-standard=""__VIEW_STANDARD__"" data-full=""__VIEW_FULL__"">__VIEW_STANDARD__</button>
<button class=""theme-toggle install-toggle"" id=""installFab"" onclick=""showInstallModal()"" style=""display:none;""></button>
<button class=""theme-toggle icon-toggle"" id=""fsFab"" onclick=""toggleBrowserFullscreen()"" style=""display:none;"">⛶</button>
<button class=""theme-toggle icon-toggle"" id=""themeToggle"" onclick=""toggleTheme()"" title=""__THEME__"" aria-label=""__THEME__"">🌙</button>
<button class=""theme-toggle icon-toggle"" id=""voiceFab"" onclick=""toggleVoice()"" style=""display:none;"">🎙</button>
</div>
</div>

<!-- Standard remote view (D-pad / volume / number keys) -->
<div class=""remote-pad"" id=""remotePad"">
<div class=""rp-status"">
<div class=""rp-channel"" id=""rpChannel"">-</div>
<div class=""rp-program"" id=""rpProgram""></div>
<span class=""rp-mode mode-stopped"" id=""rpMode"">__STATUS_STOPPED__</span>
</div>
<div class=""rp-dpad"">
<button class=""rp-btn rp-up"" onclick=""prevChannel()"" title=""__BTN_PREV__"">▲</button>
<button class=""rp-btn rp-left"" onclick=""prevSource()"" title=""__BTN_SWITCH__"">◀</button>
<button class=""rp-btn rp-ok"" onclick=""togglePlayPause()"" title=""__BTN_PLAY__"">OK</button>
<button class=""rp-btn rp-right"" onclick=""nextSource()"" title=""__BTN_SWITCH__"">▶</button>
<button class=""rp-btn rp-down"" onclick=""nextChannel()"" title=""__BTN_NEXT__"">▼</button>
</div>
<div class=""rp-vol"">
<button class=""rp-vol-btn"" id=""rpVolDown"" onclick=""volumeStep(-5)"">−</button>
<div class=""rp-vol-track"" id=""rpVolTrack"" role=""slider"" tabindex=""0"" aria-valuemin=""0"" aria-valuemax=""100"" aria-valuenow=""70""><div class=""rp-vol-fill"" id=""rpVolFill"" style=""width:70%""></div></div>
<button class=""rp-vol-btn"" id=""rpVolUp"" onclick=""volumeStep(5)"">+</button>
</div>
<div class=""rp-num-display rp-num-empty"" id=""rpNumDisplay""></div>
<div class=""rp-num-hint"" id=""rpNumHint""></div>
<div class=""rp-numpad"" id=""rpNumpad"">
<button class=""rp-num-btn"" onclick=""numpadPress(1)"">1</button>
<button class=""rp-num-btn"" onclick=""numpadPress(2)"">2</button>
<button class=""rp-num-btn"" onclick=""numpadPress(3)"">3</button>
<button class=""rp-num-btn"" onclick=""numpadPress(4)"">4</button>
<button class=""rp-num-btn"" onclick=""numpadPress(5)"">5</button>
<button class=""rp-num-btn"" onclick=""numpadPress(6)"">6</button>
<button class=""rp-num-btn"" onclick=""numpadPress(7)"">7</button>
<button class=""rp-num-btn"" onclick=""numpadPress(8)"">8</button>
<button class=""rp-num-btn"" onclick=""numpadPress(9)"">9</button>
<button class=""rp-num-btn"" onclick=""numpadClear()"">⌫</button>
<button class=""rp-num-btn"" onclick=""numpadPress(0)"">0</button>
<button class=""rp-num-btn rp-num-ok"" onclick=""numpadCommit()"" title=""__BTN_CONFIRM__"">✓</button>
</div>
<div class=""rp-footer"">
<button class=""rp-text-btn"" onclick=""switchSource()"">__BTN_SWITCH__</button>
<button class=""rp-text-btn"" onclick=""toggleMute()"">__BTN_MUTE__</button>
<button class=""rp-text-btn"" onclick=""fullscreen()"">__BTN_FULLSCREEN__</button>
<button class=""rp-text-btn rp-exit"" onclick=""exitApp()"">__BTN_EXIT__</button>
</div>
</div>

<div class=""now-playing"">
<div class=""now-playing-info"">
<div class=""now-playing-left"">
<div class=""now-playing-channel-row"">
<span class=""now-playing-channel"" id=""channelName"">-</span>
<span class=""now-playing-sep"">|</span>
<span class=""now-playing-program"" id=""programName"">-</span>
<span class=""now-playing-program-time"" id=""programTime""></span>
</div>
</div>
<span class=""now-playing-mode mode-stopped"" id=""statusMode"">__STATUS_STOPPED__</span>
</div>
</div>

<div class=""controls-wrapper"">
<div class=""controls"">
<button class=""btn btn-fullscreen"" onclick=""fullscreen()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z""/></svg><span>__BTN_FULLSCREEN__</span></button>
<button class=""btn btn-play"" onclick=""play()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M8 5v14l11-7z""/></svg><span>__BTN_PLAY__</span></button>
<button class=""btn btn-pause"" onclick=""pause()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M6 19h4V5H6v14zm8-14v14h4V5h-4z""/></svg><span>__BTN_PAUSE__</span></button>
<button class=""btn btn-stop"" onclick=""stop()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M6 6h12v12H6z""/></svg><span>__BTN_STOP__</span></button>
<button class=""btn btn-mute"" onclick=""toggleMute()""><svg class=""icon"" id=""muteIcon"" viewBox=""0 0 24 24""><path d=""M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z""/></svg><span>__BTN_MUTE__</span></button>
</div>
<div class=""controls"">
<button class=""btn btn-nav"" onclick=""prevChannel()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M6 6h2v12H6zm3.5 6l8.5 6V6z""/></svg><span>__BTN_PREV__</span></button>
<button class=""btn btn-nav"" onclick=""nextChannel()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M6 18l8.5-6L6 6v12zM16 6v12h2V6h-2z""/></svg><span>__BTN_NEXT__</span></button>
<button class=""btn btn-switch"" onclick=""switchSource()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M12 4V1L8 5l4 4V6c3.31 0 6 2.69 6 6 0 1.01-.25 1.97-.7 2.8l1.46 1.46C19.54 15.03 20 13.57 20 12c0-4.42-3.58-8-8-8zm0 14c-3.31 0-6-2.69-6-6 0-1.01.25-1.97.7-2.8L5.24 7.74C4.46 8.97 4 10.43 4 12c0 4.42 3.58 8 8 8v3l4-4-4-4v3z""/></svg><span>__BTN_SWITCH__</span></button>
<button class=""btn btn-exit"" onclick=""exitApp()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z""/></svg><span>__BTN_EXIT__</span></button>
<button class=""btn"" onclick=""refreshData()""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M17.65 6.35C16.2 4.9 14.21 4 12 4c-4.42 0-7.99 3.58-7.99 8s3.57 8 7.99 8c3.73 0 6.84-2.55 7.73-6h-2.08c-.82 2.33-3.04 4-5.65 4-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z""/></svg><span>__BTN_REFRESH__</span></button>
<button class=""btn"" onclick=""seek(-10)""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M11 18V6l-8.5 6 8.5 6zm.5-6l8.5 6V6l-8.5 6z""/></svg><span>-10s</span></button>
<button class=""btn"" onclick=""seek(10)""><svg class=""icon"" viewBox=""0 0 24 24""><path d=""M4 18l8.5-6L4 6v12zm9-12v12l8.5-6L13 6z""/></svg><span>+10s</span></button>
<button class=""btn"" id=""btnTimeshift"" onclick=""toggleTimeshift()""><svg class=""icon"" viewBox=""0 0 24 24""><path id=""timeshiftPath"" d=""M8 5v14l11-7z""/></svg><span id=""btnTimeshiftText"">__BTN_TIMESHIFT__</span></button>
</div>
<div class=""ts-scrubber"" id=""tsScrubber"" style=""display:none;"">
<div class=""ts-head""><span class=""ts-head-left""><svg class=""icon ts-icon"" viewBox=""0 0 24 24""><path d=""M13 3c-4.97 0-9 4.03-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42C8.27 19.99 10.51 21 13 21c4.97 0 9-4.03 9-9s-4.03-9-9-9zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z""/></svg><span id=""tsLabel""></span></span><span class=""ts-clock"" id=""tsClock""></span></div>
<div class=""ts-meter"" id=""tsMeter"">
<div class=""ts-track"" id=""tsTrack"" role=""slider"" tabindex=""0"" aria-valuemin=""0"" aria-valuemax=""100"" aria-valuenow=""0"">
<div class=""ts-fill"" id=""tsFill""></div>
<div class=""ts-knob"" id=""tsKnob""></div>
</div>
</div>
<div class=""ts-scale"" id=""tsScale""></div>
<div class=""ts-band"" id=""tsBand""><div class=""ts-band-inner"" id=""tsBandInner""></div></div>
<div class=""ts-detail""><span class=""ts-detail-main"" id=""tsDetailMain""></span><span class=""ts-detail-sub"" id=""tsDetailSub""></span></div>
</div>
<div class=""ts-scrubber replay-scrubber"" id=""replayScrubber"" style=""display:none;"">
<div class=""ts-head""><span class=""ts-head-left""><svg class=""icon ts-icon"" viewBox=""0 0 24 24""><path d=""M13 3c-4.97 0-9 4.03-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42C8.27 19.99 10.51 21 13 21c4.97 0 9-4.03 9-9s-4.03-9-9-9zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z""/></svg><span id=""replayLabel""></span></span><span class=""ts-clock"" id=""replayClock""></span></div>
<div class=""ts-meter"" id=""replayMeter"">
<div class=""ts-track"" id=""replayTrack"" role=""slider"" tabindex=""0"" aria-valuemin=""0"" aria-valuemax=""100"" aria-valuenow=""0"">
<div class=""ts-fill"" id=""replayFill""></div>
<div class=""ts-knob"" id=""replayKnob""></div>
</div>
</div>
<div class=""ts-detail""><span class=""ts-detail-main"" id=""replayTitle""></span></div>
</div>
</div>

<!-- Reminder Modal -->
<div class=""modal-overlay"" id=""reminderModal"">
<div class=""modal-box"">
<h3 id=""remModalTitle"">__MODAL_ADD_REMINDER__</h3>
<div class=""rem-info""><span id=""remChannel""></span> - <span id=""remProgram""></span></div>
<div class=""rem-info""><span id=""remStart""></span> ~ <span id=""remEnd""></span></div>
<input type=""hidden"" id=""remChannelId"" />
<input type=""hidden"" id=""remStartUtc"" />
<input type=""hidden"" id=""remEndUtc"" />
<input type=""hidden"" id=""remProgramTitle"" />
<label>__LABEL_REMINDER_ACTION__</label>
<select id=""remAction"">
<option value=""play"">__ACTION_PLAY__</option>
<option value=""record_front"">__ACTION_RECORD_FRONT__</option>
<option value=""record_back"">__ACTION_RECORD_BACK__</option>
</select>
<label>__LABEL_PRE_ALERT__</label>
<input type=""number"" id=""remPreAlert"" value=""60"" min=""0"" step=""30"" />
<div class=""mbtns"">
<button class=""mcancel"" onclick=""closeReminderModal()"">__BTN_CANCEL__</button>
<button class=""mok"" onclick=""doAddReminder()"">__BTN_CONFIRM__</button>
</div>
</div>
</div>

<!-- Install to home screen Modal -->
<div class=""modal-overlay"" id=""installModal"">
<div class=""modal-box"">
<h3 id=""installTitle""></h3>
<div class=""rem-info install-body"" id=""installBody""></div>
<div class=""mbtns"">
<button class=""mcancel"" id=""installLater"" onclick=""dismissInstall()""></button>
<button class=""mok"" id=""installGo"" onclick=""doInstall()"" style=""display:none;""></button>
</div>
</div>
</div>

<div class=""volume-control"">
<svg class=""icon volume-icon"" id=""volIcon"" viewBox=""0 0 24 24""><path d=""M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z""/></svg>
<button class=""volume-step"" id=""volDown"" type=""button"" onclick=""volumeStep(-5)"">−</button>
<div class=""volume-bar"" id=""volBar"" role=""slider"" tabindex=""0"" aria-valuemin=""0"" aria-valuemax=""100"" aria-valuenow=""70""><div class=""volume-fill"" id=""volFill"" style=""width:70%""></div></div>
<button class=""volume-step"" id=""volUp"" type=""button"" onclick=""volumeStep(5)"">+</button>
<span class=""volume-value"" id=""volValue"">70%</span>
</div>

<div class=""channel-section"">
<div style=""display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;"">
<div class=""section-title"" style=""margin:0;"">__SEC_CHANNELS__ <span id=""currentSourceName"" style=""font-weight:normal;color:#888;font-size:10px;""></span></div>
<button class=""btn"" style=""padding:2px 8px;font-size:10px;"" onclick=""openSourceModal()"">__SEC_SOURCES__</button>
</div>
<div class=""channel-grid"" id=""channelGrid""><div class=""loading"">__LOADING__</div></div>
</div>

<div class=""epg-section"">
<div class=""epg-header"">
<span class=""epg-header-title"">__SEC_EPG__</span>
<div class=""epg-date-nav"">
<button class=""epg-nav-btn"" id=""epgPrevDay"" onclick=""epgPrevDay()"">&#9664;</button>
<span class=""epg-date-display"" id=""epgDateDisplay"" onclick=""showEpgDatePicker()"">--</span>
<button class=""epg-nav-btn"" id=""epgNextDay"" onclick=""epgNextDay()"">&#9654;</button>
<input type=""date"" id=""epgDatePicker"" style=""display:none"" onchange=""loadEpgForDate(this.value)"">
</div>
<span class=""epg-channel-name"" id=""epgChannelName"">-</span>
</div>
<div class=""epg-timeline"">
<span class=""epg-current-time"" id=""currentTime""></span>
</div>
<div class=""epg-list"" id=""epgList""><div class=""loading"">__EPG_SELECT__</div></div>
</div>
</div>

<!-- Source Management Modal -->
<div class=""modal-overlay"" id=""sourceModal"">
<div class=""modal-box"" style=""max-width:420px;"">
<h3 id=""sourceModalTitle"">__SEC_SOURCES__</h3>
<div id=""sourceList""><div class=""loading"">__LOADING__</div></div>
<button class=""btn"" style=""margin-top:8px;width:100%"" onclick=""showAddSourceModal()"">__BTN_ADD_SOURCE__</button>
<div class=""mbtns"" style=""margin-top:12px;"">
<button class=""mcancel"" onclick=""closeSourceModal()"">__BTN_CANCEL__</button>
</div>
</div>
</div>

<!-- Reminder Management -->
<div class=""reminder-section"" id=""reminderSection"" style=""display:none;"">
<div class=""section-title"">__SEC_REMINDERS__</div>
<div id=""reminderList""><div class=""loading"">__LOADING__</div></div>
</div>

<!-- Recording Management -->
<div class=""recording-section"" id=""recordingSection"" style=""display:none;"">
<div class=""section-title"">__SEC_RECORDINGS__</div>
<div id=""recordingList""><div class=""loading"">__LOADING__</div></div>
</div>

<!-- Add Source Modal -->
<div class=""modal-overlay"" id=""addSourceModal"">
<div class=""modal-box"">
<h3>__MODAL_ADD_SOURCE__</h3>
<label>__LABEL_SOURCE_NAME__</label>
<input type=""text"" id=""srcNameInput"" />
<label>__LABEL_SOURCE_URL__</label>
<input type=""text"" id=""srcUrlInput"" />
<div class=""mbtns"">
<button class=""mcancel"" onclick=""closeAddSourceModal()"">__BTN_CANCEL__</button>
<button class=""mok"" onclick=""doAddSource()"">__BTN_CONFIRM__</button>
</div>
</div>
</div>

<!-- Voice control: push-to-talk, hands-free wake word and a typed fallback -->
<div class=""voice-overlay"" id=""voiceOverlay"">
<div class=""voice-box"">
<div class=""voice-head"">
<span id=""voiceTitle""></span>
<button class=""voice-x"" onclick=""closeVoice()"">✕</button>
</div>
<button class=""voice-mic"" id=""voiceMicBtn"" onpointerdown=""voiceHoldStart(event)"" onpointerup=""voiceHoldEnd(event)"" onpointercancel=""voiceHoldEnd(event)"" onlostpointercapture=""voiceHoldEnd(event)"" onkeydown=""if(event.key===' '||event.key==='Enter')voiceHoldStart(event)"" onkeyup=""if(event.key===' '||event.key==='Enter')voiceHoldEnd(event)"" oncontextmenu=""return false"">🎙</button>
<div class=""voice-status"" id=""voiceStatus""></div>
<div class=""voice-heard"" id=""voiceHeard""></div>
<div class=""voice-hint"" id=""voiceHint"" style=""display:none;margin-bottom:10px;""><div id=""voiceHintText"" style=""font-size:12px;color:var(--neu-text-muted);margin-bottom:6px;line-height:1.5;""></div><button type=""button"" class=""voice-option"" id=""voiceHttpsBtn"" style=""display:none;width:100%;text-align:center;"" onclick=""openSecureRemote()""></button></div>
<div class=""voice-options"" id=""voiceOptions""></div>
<div class=""voice-row"">
<input type=""text"" id=""voiceInput"" onkeydown=""if(event.key==='Enter')submitVoiceInput()"" />
<button id=""voiceSendBtn"" onclick=""submitVoiceInput()""></button>
</div>
<div class=""voice-foot"">
<button id=""voiceHandsFree"" onclick=""toggleHandsFree()""></button>
<span class=""voice-examples"" id=""voiceExamples""></span>
</div>
<div class=""voice-help"" id=""voiceHelp"" style=""font-size:12px;color:var(--neu-text-muted);line-height:1.6;margin-top:8px;""></div>
</div>
</div>

<script>
const T = __T_JSON__;
const HTTPS_PORT = __HTTPS_PORT__;
const SHOW_CHANNELS = __SHOW_CHANNELS__;
const SHOW_EPG = __SHOW_EPG__;
const FAV_GROUP = '__FAV_GROUP__';
const FAV_STAR = '__FAV_STAR__';
// Voice settings are baked in by the server so the page never has to ask for them
const VOICE = __VOICE_JSON__;
let ws; let currentChannelId = ''; let currentVolume = 70; let previousVolume = 70;
let isMuted = false; let channelList = []; let isDarkTheme = true; let isAuthenticated = false;
// Programmes of the channel the EPG section shows: the timeshift scrubber draws its axis from them
let epgPrograms = [];
// The timeshift strip scrolls the whole schedule rather than the day the cursor is in, so it keeps
// its own copy of the EPG: this one holds every programme the server has for the channel, and the
// flag stops the scrubber from asking again every second while the answer is on its way.
let tsEpgPrograms = [];
let tsEpgRequested = false;

function applyStaticText() {
document.getElementById('statusMode').textContent = T.status_stopped;
renderThemeToggle();
document.title = T.title;
var rpMode = document.getElementById('rpMode'); if (rpMode) rpMode.textContent = T.status_stopped;
var rpNumHint = document.getElementById('rpNumHint'); if (rpNumHint) rpNumHint.textContent = T.num_hint || '';
renderNumDisplay();
// The scrubber labels come from the string table, so the track needs no placeholder of its own
var tsTrack = document.getElementById('tsTrack');
if (tsTrack) { tsTrack.title = T.ts_drag_hint; tsTrack.setAttribute('aria-label', T.ts_drag_hint); }
var tsLabel = document.getElementById('tsLabel'); if (tsLabel) tsLabel.textContent = T.ts_scrub;
var replayTrack = document.getElementById('replayTrack');
if (replayTrack) { replayTrack.title = T.replay_drag_hint; replayTrack.setAttribute('aria-label', T.replay_drag_hint); }
var replayLabel = document.getElementById('replayLabel'); if (replayLabel) replayLabel.textContent = T.replay_scrub;
['volDown', 'rpVolDown'].forEach(function(id) { var b = document.getElementById(id); if (b) { b.title = T.vol_down; b.setAttribute('aria-label', T.vol_down); } });
['volUp', 'rpVolUp'].forEach(function(id) { var b = document.getElementById(id); if (b) { b.title = T.vol_up; b.setAttribute('aria-label', T.vol_up); } });
applyRemoteView();
// Sections switched off in the settings stay hidden; their data keeps loading in the background
var chSection = document.querySelector('.channel-section');
if (chSection && !SHOW_CHANNELS) chSection.style.display = 'none';
var epgSection = document.querySelector('.epg-section');
if (epgSection && !SHOW_EPG) epgSection.style.display = 'none';
applyVoiceText();
}

// Language the recogniser should listen in: the configured override, else what the page speaks.
function voiceLang() {
if (VOICE.lang) return VOICE.lang;
var l = (navigator.language || 'zh-CN').toLowerCase();
if (l.indexOf('zh-tw') === 0 || l.indexOf('zh-hk') === 0 || l.indexOf('zh-hant') === 0) return 'zh-TW';
if (l.indexOf('zh') === 0) return 'zh-CN';
if (l.indexOf('ru') === 0) return 'ru-RU';
if (l.indexOf('en') === 0) return 'en-US';
return 'zh-CN';
}

function applyVoiceText() {
var t = function(id, text) { var el = document.getElementById(id); if (el) el.textContent = text; };
t('voiceTitle', T.voice_title);
t('voiceSendBtn', T.voice_send);
var fab = document.getElementById('voiceFab');
if (fab) { fab.title = T.voice_title; fab.style.display = VOICE.enabled ? '' : 'none'; }
var input = document.getElementById('voiceInput');
if (input) input.placeholder = T.voice_input_placeholder;
// Only the lead-in (试试：) stays a sentence; the phrases are rendered as tappable preset buttons.
var examples = T.voice_examples || '';
var examplesColon = examples.indexOf('：') >= 0 ? examples.indexOf('：') : examples.indexOf(':');
t('voiceExamples', examplesColon >= 0 ? examples.substring(0, examplesColon + 1) : examples);
// The panel explains itself: which phrasings the router understands, so the user does not have to guess.
t('voiceHelp', T.voice_help);
t('voiceHandsFree', T.voice_handsfree);
var hf = document.getElementById('voiceHandsFree');
// Hands-free wake-word listening ran through the browser speech service, which this network cannot
// reach: the button is hidden rather than offering a mode that can never start.
if (hf) { hf.className = ''; hf.style.display = 'none'; }
var status = document.getElementById('voiceStatus');
if (status && !voiceBusy && !voicePending) status.textContent = T.voice_hold;
}

function connect() {
const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
ws = new WebSocket(protocol + '//' + location.host);
ws.onopen = function() { loadTheme(); loadRemoteView(); applyStaticText(); loadStatus(); loadChannels(); };
ws.onclose = function() { isAuthenticated = false; setTimeout(connect, 3000); };
ws.onerror = function() { document.getElementById('channelName').textContent = T.connecting; };
ws.onmessage = function(e) {
try {
const data = JSON.parse(e.data);
if (data.type === 'voice') { handleVoiceReply(data); return; }
if (data.requireAuth !== undefined && !data.success && !isAuthenticated) {
document.getElementById('passwordOverlay').style.display = 'flex';
} else if (data.success !== undefined && data.requireAuth !== undefined) {
if (data.success) { isAuthenticated = true; document.getElementById('passwordOverlay').style.display = 'none'; }
else { document.getElementById('authError').style.display = 'block'; }
return;
}
if (data.groups !== undefined) renderChannels(data);
else if (data.programs !== undefined) {
                    // The whole schedule feeds the timeshift strip only; the guide keeps its own day.
                    if (data.full === true) {
                        tsEpgPrograms = data.programs || [];
                        tsBandSignature = null;
                        if (tsWindow.active) renderTimeshiftBand();
                        return;
                    }
                    // Debug: check badgeHtml in received data
                    if (data.programs && data.programs.length > 0) {
                        console.log('EPG received, first prog badgeHtml:', JSON.stringify(data.programs[0].badgeHtml), 'isCurrent:', data.programs[0].isCurrent);
                        // Find current/live program
                        for (var i = 0; i < data.programs.length; i++) {
                            if (data.programs[i].isCurrent) {
                                console.log('Current program at index', i, ':', data.programs[i].name, 'badgeHtml:', JSON.stringify(data.programs[i].badgeHtml));
                                break;
                            }
                        }
                    }
                    renderEpg(data);
                }
else if (data.channel !== undefined || data.mode !== undefined) updateStatus(data);
else if (data.sources !== undefined) renderSources(data);
else if (data.reminders !== undefined) renderReminders(data);
else if (data.recordings !== undefined) renderRecordings(data);
else if (data.timeshift !== undefined) updateTimeshift(data.timeshift);
else if (data.replay !== undefined) updateReplay(data.replay);
} catch (err) { console.error(err); }
};
}

// Returns whether the frame actually reached an open socket: the voice panel has to tell a dropped
// connection apart from a player that simply did not answer, and a silent drop looks like both.
function send(action, data) { if (!data) data = {}; if (ws && ws.readyState === WebSocket.OPEN) { ws.send(JSON.stringify({ action, ...data })); return true; } return false; }
function loadStatus() { send('getStatus'); }
function doAuth() { const pwd = document.getElementById('pwdInput').value; if (!pwd) return; send('auth', { password: pwd }); }
function loadChannels() { send('getChannels'); }
let currentEpgDate = null; // null means default (today)
function loadEpg(channelId, dateStr) { send('getEpg', { channelId: channelId, date: dateStr || null }); }
// Whole schedule for the timeshift strip: no day window, so the user can scroll and pick any
// programme the EPG holds, not only the ones of the day the cursor happens to be in.
function loadTimeshiftEpg() {
  if (!currentChannelId || tsEpgRequested) return;
  tsEpgRequested = true;
  send('getEpg', { channelId: currentChannelId, date: null, full: true });
}
// The strip and the cursor lookups run over the full schedule when it has arrived, and fall back to
// the day list of the guide until then.
function tsProgrammeList() { return tsEpgPrograms.length ? tsEpgPrograms : epgPrograms; }
function loadEpgForDate(dateStr) {
    currentEpgDate = dateStr;
    var today = new Date();
    today.setHours(0,0,0,0);
    var selected = new Date(dateStr);
    selected.setHours(0,0,0,0);
    var diffDays = Math.round((selected - today) / 86400000);
    var label = diffDays === 0 ? '今天' : (diffDays === -1 ? '昨天' : (diffDays === 1 ? '明天' : new Date(dateStr).toLocaleDateString('zh-CN', { month: '2-digit', day: '2-digit' })));
    document.getElementById('epgDateDisplay').textContent = label;
    document.getElementById('epgDatePicker').style.display = 'none';
    if (currentChannelId) loadEpg(currentChannelId, dateStr);
}
function epgPrevDay() {
    var d = currentEpgDate ? new Date(currentEpgDate) : new Date();
    d.setDate(d.getDate() - 1);
    loadEpgForDate(d.toISOString().split('T')[0]);
}
function epgNextDay() {
    var d = currentEpgDate ? new Date(currentEpgDate) : new Date();
    d.setDate(d.getDate() + 1);
    loadEpgForDate(d.toISOString().split('T')[0]);
}
function showEpgDatePicker() {
    var picker = document.getElementById('epgDatePicker');
    picker.style.display = 'inline';
    picker.value = currentEpgDate || new Date().toISOString().split('T')[0];
    picker.focus();
}
function refreshData() { if (!isAuthenticated) return; loadStatus(); loadChannels(); if (currentChannelId) loadEpg(currentChannelId, currentEpgDate); loadSources(); loadReminders(); loadRecordings(); }

// Source Management
function openSourceModal() { loadSources(); document.getElementById('sourceModal').classList.add('show'); }
function closeSourceModal() { document.getElementById('sourceModal').classList.remove('show'); }
function loadSources() { send('getSources'); }
function renderSources(data) {
  var list = document.getElementById('sourceList');
  if (!list) return;
  list.innerHTML = '';
  if (!data.sources || !data.sources.length) { list.innerHTML = '<div class=""loading"">' + T.source_empty + '</div>'; return; }
  data.sources.forEach(function(s) {
    var div = document.createElement('div');
    div.className = 'source-item' + (s.isSelected ? ' active' : '');
    div.innerHTML = '<div><div class=""sname"">' + s.name + '</div><div class=""surl"">' + s.url + '</div></div>' +
      '<div class=""sbtns"">' +
      (s.isSelected ? '<span class=""sactive"">'+T.source_active+'</span>' : '<button onclick=""doSelectSource(\''+s.name+'\')"">'+T.source_select+'</button>') +
      '<button onclick=""doRemoveSource(\''+s.name+'\')"">'+T.source_remove+'</button></div>';
    list.appendChild(div);
    if (s.isSelected) document.getElementById('currentSourceName').textContent = '(' + s.name + ')';
  });
}
function doSelectSource(name) { send('selectSource', { name }); closeSourceModal(); setTimeout(refreshData, 500); }
function doRemoveSource(name) { if (!confirm(T.confirm_remove_source)) return; send('removeSource', { name }); setTimeout(loadSources, 300); }
function showAddSourceModal() { document.getElementById('addSourceModal').classList.add('show'); }
function closeAddSourceModal() { document.getElementById('addSourceModal').classList.remove('show'); }
function doAddSource() { var n = document.getElementById('srcNameInput').value; var u = document.getElementById('srcUrlInput').value; if (!n || !u) return; send('addSource', { name: n, url: u }); closeAddSourceModal(); setTimeout(loadSources, 500); }

// Reminder Management
function loadReminders() { send('getReminders'); }
function renderReminders(data) {
  var list = document.getElementById('reminderList');
  if (!list) return;
  list.innerHTML = '';
  if (!data.reminders || !data.reminders.length) { list.innerHTML = '<div class=""loading"">' + T.reminder_empty + '</div>'; document.getElementById('reminderSection').style.display = 'block'; return; }
  data.reminders.forEach(function(r) {
    var badge = r.action === 'play' ? 'play' : r.action.includes('record') ? r.action : 'notify';
    var d = new Date(r.startAt);
    var timeStr = d.toLocaleString(document.documentElement.lang, { month:'2-digit', day:'2-digit', hour:'2-digit', minute:'2-digit' });
    var div = document.createElement('div');
    div.className = 'reminder-item';
    div.innerHTML = '<div><div class=""rprogram"">' + r.channelName + ' - ' + r.programTitle + '</div></div>' +
      '<div><span class=""raction ' + badge + '"">' + T['action_' + r.action] + '</span> ' +
      '<span class=""rtime"">' + timeStr + '</span> ' +
      (r.completed ? '<span style=""color:#666"">'+T.status_cancelled+'</span>' : '<button onclick=""doCancelReminder(\''+r.id+'\')"" style=""padding:2px 6px;font-size:10px;background:#ff4757;border:none;border-radius:4px;color:#fff;cursor:pointer"">'+T.reminder_cancel+'</button>') +
      '</div>';
    list.appendChild(div);
  });
  document.getElementById('reminderSection').style.display = 'block';
}
function doCancelReminder(id) { send('cancelReminder', { id }); setTimeout(loadReminders, 300); }

// Recording Management
function loadRecordings() { send('getRecordings'); }
function renderRecordings(data) {
  var list = document.getElementById('recordingList');
  if (!list) return;
  list.innerHTML = '';
  if (!data.recordings || !data.recordings.length) { list.innerHTML = '<div class=""loading"">' + T.recording_empty + '</div>'; document.getElementById('recordingSection').style.display = 'block'; return; }
  data.recordings.forEach(function(r) {
    var div = document.createElement('div');
    div.className = 'recording-item';
    div.innerHTML = '<div><div class=""rprogram"">' + r.channelName + ' - ' + r.programTitle + '</div><div class=""rcstatus"">' + r.type + ' | ' + r.statusLabel + '</div></div>' +
      '<div><span class=""rcsize"">' + r.sizeLabel + '</span> ' +
      (r.status === 'Recording' || r.status === 'Waiting' ? '<button onclick=""doStopRecording(\''+r.id+'\')"" style=""padding:2px 6px;font-size:10px;background:#ff4757;border:none;border-radius:4px;color:#fff;cursor:pointer"">'+T.recording_stop+'</button>' : '') +
      (r.status === 'Completed' || r.status === 'Failed' || r.status === 'Cancelled' || r.status === 'Stopped' ? '<button onclick=""doDeleteRecording(\''+r.id+'\')"" style=""padding:2px 6px;font-size:10px;background:#57606f;border:none;border-radius:4px;color:#fff;cursor:pointer"">'+T.recording_delete+'</button>' : '') +
      '</div>';
    list.appendChild(div);
  });
  document.getElementById('recordingSection').style.display = 'block';
}
function doStopRecording(id) { send('stopRecording', { id }); setTimeout(loadRecordings, 300); }
function doDeleteRecording(id) { send('deleteRecording', { id }); setTimeout(loadRecordings, 300); }

// Speed & Seek
async function seek(seconds) { send('seek', { seconds }); await loadStatus(); }
async function setSpeed(speed) { send('setSpeed', { speed }); await loadStatus(); }

// Timeshift toggle
var isTimeshiftEnabled = false;
function toggleTimeshift() { send('setTimeshift', { enabled: !isTimeshiftEnabled }); setTimeout(loadStatus, 400); }
function updateTimeshiftBtn() {
  var btn = document.getElementById('btnTimeshift');
  var path = document.getElementById('timeshiftPath');
  if (btn) { btn.className = 'btn' + (isTimeshiftEnabled ? ' active' : ''); }
  if (path) {
    // Play icon (triangle) when off, Pause icon (two bars) when on
    path.setAttribute('d', isTimeshiftEnabled ? 'M6 19h4V5H6v14zm8-14v14h4V5h-4z' : 'M8 5v14l11-7z');
  }
  // One label for both states: the pressed-in face plus the pause glyph already mark the latched
  // state, so the text must not grow a second glyph and the button keeps its plain colour.
  var text = document.getElementById('btnTimeshiftText');
  if (text) text.textContent = T.btn_timeshift;
  if (btn) btn.title = isTimeshiftEnabled ? T.btn_timeshift_on : T.btn_timeshift_off;
}

// --- Timeshift scrubber -----------------------------------------------------
// The window is whatever the server last reported: the full status after any action and, while the
// scrubber is open, the small getTimeshift reply every second. A drag only repaints the track; the
// seek is sent once on release as the offset from the window start, so dragging cannot hammer the
// player with one load per pixel. The server clamps that offset into the live window.
let tsWindow = { active: false, from: 0, to: 0, position: 0 };
let tsDragging = false, tsDragSeconds = 0, tsTicker = null;
let replayWindow = { active: false, position: 0, duration: 0, title: '' };
let replayDragging = false, replayDragSeconds = 0, replayTicker = null;

function tsTotalSeconds() { return Math.max(0, (tsWindow.to - tsWindow.from) / 1000); }
function tsDateText(ms) { var d = new Date(ms); return (d.getMonth() + 1) + '-' + (d.getDate() < 10 ? '0' : '') + d.getDate(); }
function tsClockText(ms, withDate) {
  var d = new Date(ms), h = d.getHours(), m = d.getMinutes();
  var hm = (h < 10 ? '0' : '') + h + ':' + (m < 10 ? '0' : '') + m;
  if (!withDate) return hm;
  return tsDateText(ms) + ' ' + hm;
}
// Five ticks across the bar. The bar spans the programme the cursor is watching, so the labels describe
// that programme's run time; a slot reaching past twelve hours or across midnight is dated, otherwise
// the clock alone is enough.
var tsScaleKey = null;
function renderTimeshiftScale(start, end) {
  var scale = document.getElementById('tsScale');
  if (!scale) return;
  var usable = tsWindow.active && end > start;
  var key = usable ? start + '|' + end : '';
  if (key === tsScaleKey) return;
  tsScaleKey = key;
  scale.innerHTML = '';
  if (!usable) return;
  // A long range, or one that crosses midnight, carries the date so the labels never read backwards.
  var byDate = (end - start) >= 12 * 3600 * 1000 || new Date(start).toDateString() !== new Date(end).toDateString();
  for (var i = 0; i < 5; i++) {
    var at = start + (end - start) * i / 4;
    var tick = document.createElement('span');
    // The two ends name the archive's floor and its live edge - the newest date in the window - and
    // they carry the clock as well, so the range reads unambiguously even when it is only a few
    // hours long; the three inner ticks only need the day while the range spans days.
    tick.textContent = (i === 0 || i === 4) ? tsClockText(at, true) : (byDate ? tsDateText(at) : tsClockText(at, false));
    scale.appendChild(tick);
  }
}
function tsProgramAt(ms) {
  var found = null;
  tsProgrammeList().forEach(function(p) {
    var s = p.startISO ? new Date(p.startISO).getTime() : 0;
    var e = p.endISO ? new Date(p.endISO).getTime() : 0;
    if (!s || !e) return;
    if (ms >= s && ms < e) found = p;
  });
  return found;
}
// The programme the cursor sits in, or the whole configured window when the EPG has nothing there.
// The axis highlight and the strip's centring both go through this, so the bar, its scale and the
// band agree on which programme is selected.
function tsSlotFor(atMs) {
  var prog = tsProgramAt(atMs);
  var s = prog && prog.startISO ? new Date(prog.startISO).getTime() : 0;
  var e = prog && prog.endISO ? new Date(prog.endISO).getTime() : 0;
  if (s && e && e > s) return { from: s, to: e };
  return { from: tsWindow.from, to: tsWindow.to };
}
// The timeline under the meter: one card per programme the server sent, i.e. the range the archive
// still offers for this channel. The cards are laid out left to right and a card's width follows its
// length between two clamps - a half-hour item is padded up to the readable minimum, a four-hour film
// is cut back to the maximum - so names stay legible without one programme swallowing the strip. The
// card holding the cursor is highlighted, a playhead marks the exact position inside it and a rose line
// marks the live edge; a card that has not aired yet, or that the operator no longer keeps, is dashed
// and read-only. Rebuilt only when the programme list changes: the live edge moves every second, so
// everything that follows it is repositioned by renderTimeshiftLive() instead of rebuilding the strip.
var TS_PX_PER_MIN = 2, TS_MIN_BLOCK_PX = 84, TS_MAX_BLOCK_PX = 220, TS_BLOCK_GAP_PX = 2;
var tsBandSignature = null, tsBlockSpans = [], tsCentredBlock = null, tsOutKey = null;
// Horizontal position of an instant, interpolated inside the card that carries it. The cards are not a
// linear ruler - their widths are clamped - so a timestamp can only be placed through its own card.
function tsBandPx(ms) {
  if (!tsBlockSpans.length) return 0;
  if (ms <= tsBlockSpans[0].start) return 0;
  var last = tsBlockSpans[tsBlockSpans.length - 1];
  if (ms >= last.end) return last.left + last.width;
  for (var i = 0; i < tsBlockSpans.length; i++) {
    var span = tsBlockSpans[i];
    if (ms < span.start || ms > span.end) continue;
    var f = span.end > span.start ? (ms - span.start) / (span.end - span.start) : 0;
    return span.left + f * span.width;
  }
  return last.left + last.width;
}
// The live edge moves every second, so its line is repositioned rather than the strip being rebuilt.
function renderTimeshiftLive() {
  var live = document.getElementById('tsLive');
  if (live && tsWindow.active && tsBlockSpans.length) live.style.left = tsBandPx(tsWindow.to) + 'px';
}
function renderTimeshiftBand() {
  var inner = document.getElementById('tsBandInner');
  if (!inner) return;
  if (!tsWindow.active || tsWindow.to <= tsWindow.from) { inner.innerHTML = ''; inner.style.width = ''; tsBandSignature = null; tsBlockSpans = []; tsCentredBlock = null; return; }
  // The strip is the selector over the whole EPG the server sent - every programme for the channel,
  // not just the day the cursor is in - so the user can scroll to any of them and tap it. The
  // signature leaves the window out, because the window end moves every second and the strip must not
  // be rebuilt (and pulled back to the cursor) while the user is browsing it.
  var list = tsProgrammeList().filter(function(p) {
    var s = p.startISO ? new Date(p.startISO).getTime() : 0;
    var e = p.endISO ? new Date(p.endISO).getTime() : 0;
    return !!s && !!e;
  });
  var signature = (tsEpgPrograms.length ? 'full|' : 'day|') + list.map(function(p) { return p.startISO; }).join(',');
  if (signature === tsBandSignature) return;
  tsBandSignature = signature;
  tsCentredBlock = null;
  tsOutKey = null;
  tsBlockSpans = [];
  inner.innerHTML = '';
  if (!list.length) {
    inner.style.width = '';
    var empty = document.createElement('div');
    empty.className = 'ts-block';
    var emptyName = document.createElement('div');
    emptyName.className = 'ts-block-name';
    emptyName.textContent = T.ts_program_unknown || '';
    empty.appendChild(emptyName);
    inner.appendChild(empty);
    return;
  }
  var prevDay = null, cursorPx = 0;
  list.forEach(function(p) {
    var s = new Date(p.startISO).getTime(), e = new Date(p.endISO).getTime();
    var minutes = (e - s) / 60000;
    if (!(minutes > 0)) return;
    // Width follows the run time between the readable minimum and the maximum, so a short item still
    // shows its name and a long one cannot dwarf the strip.
    var width = Math.max(TS_MIN_BLOCK_PX, Math.min(TS_MAX_BLOCK_PX, minutes * TS_PX_PER_MIN));
    // A card carries the date when its day differs from the one before it (and on the first card),
    // exactly like a TV EPG bar.
    var day = new Date(s).toDateString();
    var showDate = prevDay === null || day !== prevDay;
    prevDay = day;
    var block = document.createElement('button');
    block.type = 'button';
    block.className = 'ts-block';
    block.style.left = cursorPx + 'px';
    block.style.width = width + 'px';
    block.setAttribute('data-start', String(s));
    block.setAttribute('data-end', String(e));
    var time = document.createElement('div');
    time.className = 'ts-block-time';
    time.textContent = tsClockText(s, showDate);
    var name = document.createElement('div');
    name.className = 'ts-block-name';
    name.textContent = p.name || '';
    block.appendChild(time);
    block.appendChild(name);
    // The strip carries the whole schedule, but only the archive range can be seeked into: a card is
    // read-only when it has not aired yet or when the operator no longer keeps it.
    if (s > tsWindow.to || e < tsWindow.from) block.classList.add('out');
    else if (tsWindow.to >= s && tsWindow.to < e) block.classList.add('live');
    inner.appendChild(block);
    tsBlockSpans.push({ el: block, start: s, end: e, left: cursorPx, width: width });
    cursorPx += width + TS_BLOCK_GAP_PX;
  });
  inner.style.width = Math.max(1, cursorPx - TS_BLOCK_GAP_PX) + 'px';
  var live = document.createElement('div');
  live.className = 'ts-live';
  live.id = 'tsLive';
  inner.appendChild(live);
  var playhead = document.createElement('div');
  playhead.className = 'ts-playhead';
  playhead.id = 'tsPlayhead';
  inner.appendChild(playhead);
  renderTimeshiftLive();
  // A rebuild rewinds the strip to the archive floor, so pull it straight back to the cursor instead
  // of making the user find their place again after every refresh.
  positionPlayhead(tsWindow.from + tsWindow.position * 1000);
}
// Swiping the band is the user browsing the timeline, so the automatic centring stays off for five
// seconds after the last touch and then snaps back to the slot the timeshift cursor is sitting in.
var tsHoldUntil = 0, tsRecentreTimer = null;
function tsHoldBand() {
  tsHoldUntil = Date.now() + 5000;
  if (tsRecentreTimer) clearTimeout(tsRecentreTimer);
  tsRecentreTimer = setTimeout(function() {
    tsRecentreTimer = null;
    tsHoldUntil = 0;
    tsCentredBlock = null;
    if (tsWindow.active) positionPlayhead(tsWindow.from + (tsDragging ? tsDragSeconds : tsWindow.position) * 1000);
  }, 5100);
}
function tsReleaseBand() {
  tsHoldUntil = 0;
  if (tsRecentreTimer) { clearTimeout(tsRecentreTimer); tsRecentreTimer = null; }
}
// Keeps the read-only marking in step with the live edge: a slot becomes selectable once it has
// aired, and drops out again when the archive window has moved past it, so the classes are
// refreshed whenever either end of the window moves past a minute.
function refreshTimeshiftAvailability() {
  var key = Math.floor(tsWindow.to / 60000) + '|' + Math.floor(tsWindow.from / 60000);
  if (key === tsOutKey) return;
  tsOutKey = key;
  tsBlockSpans.forEach(function(span) {
    var out = span.start > tsWindow.to || span.end < tsWindow.from;
    span.el.classList.toggle('out', out);
    // The programme on air now - the one the live edge sits in - wears the accent tint.
    span.el.classList.toggle('live', !out && tsWindow.to >= span.start && tsWindow.to < span.end);
  });
}
// Move the playhead to the cursor and mark the slot it falls in, centring that slot in the band.
function positionPlayhead(ms) {
  var head = document.getElementById('tsPlayhead');
  if (!head || !tsBlockSpans.length) return;
  var inner = document.getElementById('tsBandInner');
  var innerRect = inner.getBoundingClientRect();
  var x = null, current = null;
  for (var i = 0; i < tsBlockSpans.length; i++) {
    var span = tsBlockSpans[i];
    var hit = ms >= span.start && ms < span.end;
    span.el.classList.toggle('current', hit);
    if (!hit) continue;
    var rect = span.el.getBoundingClientRect();
    x = (rect.left - innerRect.left) + (ms - span.start) / (span.end - span.start) * rect.width;
    current = { span: span, rect: rect };
  }
  if (x === null || !current) return;
  head.style.left = x + 'px';
  var band = document.getElementById('tsBand');
  if (!band || band.clientWidth === 0 || band.scrollWidth <= band.clientWidth) return;
  if (Date.now() < tsHoldUntil) return;
  var key = String(current.span.start);
  if (key === tsCentredBlock) return;
  tsCentredBlock = key;
  var bandRect = band.getBoundingClientRect();
  var target = band.scrollLeft + (current.rect.left - bandRect.left) - (band.clientWidth - current.rect.width) / 2;
  band.scrollLeft = Math.max(0, Math.min(target, band.scrollWidth - band.clientWidth));
}
function paintTimeshift(seconds) {
  var atMs = tsWindow.from + seconds * 1000;
  // The bar describes the programme the cursor is playing, not the whole archive: the fill, the knob and
  // the five ticks all measure how far into that programme playback has come, while the strip below is
  // what sets the seekable range.
  var slot = tsSlotFor(atMs);
  var span = slot.to - slot.from;
  var pct = span > 0 ? Math.max(0, Math.min(100, (atMs - slot.from) / span * 100)) : 0;
  var fill = document.getElementById('tsFill'); if (fill) fill.style.width = pct + '%';
  var knob = document.getElementById('tsKnob'); if (knob) knob.style.left = pct + '%';
  var track = document.getElementById('tsTrack'); if (track) track.setAttribute('aria-valuenow', String(Math.round(pct)));
  var clock = document.getElementById('tsClock');
  if (clock) clock.textContent = tsClockText(atMs, true);
  renderTimeshiftScale(slot.from, slot.to);
  // Tie the position to the EPG: name and slot of the programme that runs at the cursor. The card
  // under the header repeats it, because while timeshift runs the live programme is not what the
  // user is watching any more.
  var prog = tsProgramAt(atMs);
  var s = prog && prog.startISO ? new Date(prog.startISO).getTime() : 0;
  var e = prog && prog.endISO ? new Date(prog.endISO).getTime() : 0;
  var name = (prog && prog.name) ? prog.name : (T.ts_program_unknown || '');
  var main = document.getElementById('tsDetailMain'); if (main) main.textContent = name;
  var sub = document.getElementById('tsDetailSub');
  if (sub) sub.textContent = (s && e) ? tsClockText(s, true) + ' - ' + tsClockText(e, true) : tsClockText(atMs, true);
  var cardName = document.getElementById('programName'); if (cardName) cardName.textContent = name;
  var cardTime = document.getElementById('programTime');
  if (cardTime) cardTime.textContent = (s && e) ? tsClockText(s, false) + '-' + tsClockText(e, false) : '';
  positionPlayhead(atMs);
  renderTimeshiftLive();
  refreshTimeshiftAvailability();
}
function updateTimeshift(t) {
  var box = document.getElementById('tsScrubber');
  var usable = !!(t && t.active && t.fromMs && t.toMs && t.toMs > t.fromMs);
  tsWindow.active = usable;
  if (!usable) {
    tsWindow.from = 0; tsWindow.to = 0; tsWindow.position = 0;
    if (box) box.style.display = 'none';
    stopTimeshiftTicker();
    return;
  }
  tsWindow.from = t.fromMs; tsWindow.to = t.toMs;
  tsWindow.position = Math.max(0, Math.min(tsTotalSeconds(), t.positionSec || 0));
  if (box) box.style.display = 'block';
  // The strip scrolls the whole schedule, which the guide's day list does not carry.
  loadTimeshiftEpg();
  renderTimeshiftBand();
  paintTimeshift(tsDragging ? tsDragSeconds : tsWindow.position);
  startTimeshiftTicker();
}
function startTimeshiftTicker() {
  if (tsTicker) return;
  tsTicker = setInterval(function() {
    if (tsDragging || document.hidden) return;
    send('getTimeshift');
  }, 1000);
}
function stopTimeshiftTicker() { if (tsTicker) { clearInterval(tsTicker); tsTicker = null; } }
function tsSecondsFromEvent(ev) {
  var track = document.getElementById('tsTrack');
  if (!track) return 0;
  var rect = track.getBoundingClientRect();
  var clientX = (ev.clientX === undefined && ev.touches && ev.touches.length) ? ev.touches[0].clientX : ev.clientX;
  var ratio = rect.width > 0 ? (clientX - rect.left) / rect.width : 0;
  ratio = Math.max(0, Math.min(1, ratio));
  // The bar spans the programme at the cursor, so a drag resolves to a position inside that programme;
  // the strip below is what moves across the archive, and the -10s / +10s buttons do the finer work.
  var slot = tsSlotFor(tsWindow.from + tsWindow.position * 1000);
  var atMs = slot.from + ratio * (slot.to - slot.from);
  // Keep the last pixel inside the selected programme and inside the aired window: landing exactly on
  // an exclusive end would look up the next programme and make the knob jump as the finger reaches the edge.
  var lower = Math.max(slot.from, tsWindow.from), upper = Math.min(slot.to, tsWindow.to);
  atMs = Math.max(lower, Math.min(atMs, Math.max(lower, upper - 1)));
  return Math.max(0, Math.min(tsTotalSeconds(), (atMs - tsWindow.from) / 1000));
}
(function bindTimeshiftScrubber() {
  var track = document.getElementById('tsTrack');
  if (!track) return;
  // The pointer handlers hang off the whole row, because the bar itself is only as tall as the volume
  // bar; the maths still measures the bar, so a grab just above or below it lands on the right spot.
  var meter = document.getElementById('tsMeter') || track;
  var ignoreBandClickUntil = 0;
  var bandDrag = null;
  function finishMeterDrag(commit) {
    if (!tsDragging) return;
    tsDragging = false;
    if (commit) {
      send('seekTimeshift', { seconds: Math.floor(tsDragSeconds) });
      setTimeout(loadStatus, 400);
    } else {
      paintTimeshift(tsWindow.position);
    }
  }
  meter.addEventListener('pointerdown', function(ev) {
    if (!tsWindow.active) return;
    if (typeof ev.button === 'number' && ev.button !== 0) return;
    tsDragging = true;
    tsDragSeconds = tsSecondsFromEvent(ev);
    paintTimeshift(tsDragSeconds);
    if (meter.setPointerCapture) { try { meter.setPointerCapture(ev.pointerId); } catch (err) { } }
    if (ev.cancelable) ev.preventDefault();
  }, { passive: false });
  meter.addEventListener('pointermove', function(ev) {
    if (!tsDragging) return;
    tsDragSeconds = tsSecondsFromEvent(ev);
    paintTimeshift(tsDragSeconds);
    if (ev.cancelable) ev.preventDefault();
  }, { passive: false });
  meter.addEventListener('pointerup', function() { finishMeterDrag(true); });
  meter.addEventListener('pointercancel', function() { finishMeterDrag(false); });
  meter.addEventListener('lostpointercapture', function() { if (tsDragging) finishMeterDrag(false); });
  // Arrow keys step ten seconds, matching the -10s / +10s buttons beside the track
  meter.addEventListener('keydown', function(ev) {
    if (!tsWindow.active) return;
    var base = tsWindow.position;
    if (ev.key === 'ArrowLeft') { tsDragSeconds = Math.max(0, base - 10); tsDragging = true; finishMeterDrag(true); }
    else if (ev.key === 'ArrowRight') { tsDragSeconds = Math.min(tsTotalSeconds(), base + 10); tsDragging = true; finishMeterDrag(true); }
    else return;
    ev.preventDefault();
  });
  function secondsInsideCard(ev, card) {
    var rect = card.getBoundingClientRect();
    var clientX = (ev.clientX === undefined && ev.touches && ev.touches.length) ? ev.touches[0].clientX : ev.clientX;
    var ratio = rect.width > 0 ? Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)) : 0;
    var s = Number(card.getAttribute('data-start')), e = Number(card.getAttribute('data-end'));
    var atMs = s + ratio * (e - s);
    var lower = Math.max(s, tsWindow.from), upper = Math.min(e, tsWindow.to);
    atMs = Math.max(lower, Math.min(atMs, Math.max(lower, upper - 1)));
    return Math.max(0, Math.min(tsTotalSeconds(), (atMs - tsWindow.from) / 1000));
  }
  function finishBandDrag(ev, commit) {
    if (!bandDrag || (ev && ev.pointerId !== undefined && ev.pointerId !== bandDrag.id)) return;
    var wasDragging = tsDragging;
    bandDrag = null;
    tsDragging = false;
    ignoreBandClickUntil = Date.now() + 450;
    if (!wasDragging) return;
    if (commit) {
      send('seekTimeshift', { seconds: Math.floor(tsDragSeconds) });
      setTimeout(loadStatus, 400);
    } else {
      paintTimeshift(tsWindow.position);
    }
  }
  // Tapping a programme card seeks to that programme's start, which is the EPG link the user asked
  // for: the card names the slot, so picking it jumps the timeshift cursor straight there instead of
  // hunting for the right spot on the track.
  var strip = document.getElementById('tsBand');
  if (strip) {
    // Any touch on the band counts as the user browsing it, which pauses the automatic centring.
    strip.addEventListener('pointerdown', tsHoldBand, { passive: true });
    strip.addEventListener('touchstart', tsHoldBand, { passive: true });
    strip.addEventListener('wheel', tsHoldBand, { passive: true });
    // The highlighted card is also the finger-sized version of the fine meter: press or drag inside
    // it to move within the selected programme. Other cards keep scrolling the band and tapping one
    // selects that programme's start.
    strip.addEventListener('pointerdown', function(ev) {
      if (!tsWindow.active) return;
      if (typeof ev.button === 'number' && ev.button !== 0) return;
      var card = ev.target && ev.target.closest ? ev.target.closest('.ts-block.current[data-start]') : null;
      if (!card) return;
      bandDrag = { card: card, id: ev.pointerId };
      tsDragging = true;
      tsDragSeconds = secondsInsideCard(ev, card);
      paintTimeshift(tsDragSeconds);
      if (card.setPointerCapture) { try { card.setPointerCapture(ev.pointerId); } catch (err) { } }
      if (ev.cancelable) ev.preventDefault();
    }, { passive: false });
    strip.addEventListener('pointermove', function(ev) {
      if (!tsDragging || !bandDrag || ev.pointerId !== bandDrag.id) return;
      tsDragSeconds = secondsInsideCard(ev, bandDrag.card);
      paintTimeshift(tsDragSeconds);
      if (ev.cancelable) ev.preventDefault();
    }, { passive: false });
    strip.addEventListener('pointerup', function(ev) { finishBandDrag(ev, true); });
    strip.addEventListener('pointercancel', function(ev) { finishBandDrag(ev, false); });
    strip.addEventListener('lostpointercapture', function(ev) { finishBandDrag(ev, false); });
    strip.addEventListener('click', function(ev) {
      if (!tsWindow.active) return;
      if (Date.now() < ignoreBandClickUntil) { ignoreBandClickUntil = 0; return; }
      var card = ev.target && ev.target.closest ? ev.target.closest('.ts-block[data-start]') : null;
      if (!card) return;
      var startMs = Number(card.getAttribute('data-start'));
      // The window ends at the live edge and starts at the archive floor: the operator keeps neither
      // the future nor anything older than the configured span, and a request for it would stop
      // playback a few seconds after the seek.
      if (startMs > tsWindow.to || Number(card.getAttribute('data-end')) < tsWindow.from) return;
      // A block that straddles the floor is seekable from the earliest instant still archived.
      startMs = Math.max(startMs, tsWindow.from);
      var seconds = Math.max(0, Math.min(tsTotalSeconds(), (startMs - tsWindow.from) / 1000));
      send('seekTimeshift', { seconds: Math.round(seconds) });
      tsDragSeconds = seconds;
      // Picking a slot is an explicit choice, so the band follows it straight away.
      tsReleaseBand();
      tsCentredBlock = null;
      paintTimeshift(seconds);
      setTimeout(loadStatus, 400);
    });
  }
})();

// --- Replay programme scrubber ----------------------------------------------
// Replay starts at an archive instant, so its position is the wall clock inside the chosen programme,
// not mpv's file duration. The server folds the anchor and current time into a 0..duration offset.
function replayClockText(seconds, withHours) {
  var total = Math.max(0, Math.floor(seconds || 0));
  var h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60;
  var mm = (m < 10 ? '0' : '') + m, ss = (s < 10 ? '0' : '') + s;
  return (withHours || h > 0) ? h + ':' + mm + ':' + ss : mm + ':' + ss;
}
function replayTimeText(seconds) {
  return replayClockText(seconds, replayWindow.duration >= 3600);
}
function paintReplay(seconds) {
  var position = Math.max(0, Math.min(seconds || 0, replayWindow.duration));
  var pct = replayWindow.duration > 0 ? position / replayWindow.duration * 100 : 0;
  var fill = document.getElementById('replayFill'); if (fill) fill.style.width = pct + '%';
  var knob = document.getElementById('replayKnob'); if (knob) knob.style.left = pct + '%';
  var meter = document.getElementById('replayTrack');
  if (meter) {
    meter.setAttribute('aria-valuenow', String(Math.round(pct)));
    meter.setAttribute('aria-valuetext', replayTimeText(position) + ' / ' + replayTimeText(replayWindow.duration));
  }
  var clock = document.getElementById('replayClock');
  if (clock) clock.textContent = replayTimeText(position) + ' / ' + replayTimeText(replayWindow.duration);
  var title = document.getElementById('replayTitle');
  if (title) title.textContent = replayWindow.title || '';
}
function updateReplay(r) {
  var box = document.getElementById('replayScrubber');
  var usable = !!(r && r.active && r.durationSec > 0);
  replayWindow.active = usable;
  document.body.classList.toggle('replay-mode', usable);
  if (!usable) {
    replayDragging = false;
    replayWindow.position = 0; replayWindow.duration = 0; replayWindow.title = '';
    if (box) box.style.display = 'none';
    stopReplayTicker();
    return;
  }
  replayWindow.duration = r.durationSec;
  replayWindow.position = Math.max(0, Math.min(r.durationSec, r.positionSec || 0));
  replayWindow.title = r.programName || '';
  if (box) box.style.display = 'block';
  paintReplay(replayDragging ? replayDragSeconds : replayWindow.position);
  startReplayTicker();
}
function startReplayTicker() {
  if (replayTicker) return;
  replayTicker = setInterval(function() {
    if (replayDragging || document.hidden) return;
    send('getReplay');
  }, 1000);
}
function stopReplayTicker() { if (replayTicker) { clearInterval(replayTicker); replayTicker = null; } }
function replaySecondsFromEvent(ev) {
  var track = document.getElementById('replayTrack');
  if (!track || replayWindow.duration <= 0) return 0;
  var rect = track.getBoundingClientRect();
  var clientX = (ev.clientX === undefined && ev.touches && ev.touches.length) ? ev.touches[0].clientX : ev.clientX;
  var ratio = rect.width > 0 ? Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)) : 0;
  return ratio * replayWindow.duration;
}
(function bindReplayScrubber() {
  var track = document.getElementById('replayTrack');
  if (!track) return;
  var meter = document.getElementById('replayMeter') || track;
  function finishReplayDrag(commit) {
    if (!replayDragging) return;
    replayDragging = false;
    if (commit) {
      replayWindow.position = replayDragSeconds;
      paintReplay(replayDragSeconds);
      send('seekReplay', { seconds: Math.floor(replayDragSeconds) });
      setTimeout(loadStatus, 400);
    } else {
      paintReplay(replayWindow.position);
    }
  }
  meter.addEventListener('pointerdown', function(ev) {
    if (!replayWindow.active) return;
    if (typeof ev.button === 'number' && ev.button !== 0) return;
    replayDragging = true;
    replayDragSeconds = replaySecondsFromEvent(ev);
    paintReplay(replayDragSeconds);
    if (meter.setPointerCapture) { try { meter.setPointerCapture(ev.pointerId); } catch (err) { } }
    if (ev.cancelable) ev.preventDefault();
  }, { passive: false });
  meter.addEventListener('pointermove', function(ev) {
    if (!replayDragging) return;
    replayDragSeconds = replaySecondsFromEvent(ev);
    paintReplay(replayDragSeconds);
    if (ev.cancelable) ev.preventDefault();
  }, { passive: false });
  meter.addEventListener('pointerup', function() { finishReplayDrag(true); });
  meter.addEventListener('pointercancel', function() { finishReplayDrag(false); });
  meter.addEventListener('lostpointercapture', function() { if (replayDragging) finishReplayDrag(false); });
  meter.addEventListener('keydown', function(ev) {
    if (!replayWindow.active) return;
    var base = replayWindow.position;
    if (ev.key === 'ArrowLeft') replayDragSeconds = Math.max(0, base - 10);
    else if (ev.key === 'ArrowRight') replayDragSeconds = Math.min(replayWindow.duration, base + 10);
    else return;
    replayDragging = true;
    finishReplayDrag(true);
    ev.preventDefault();
  });
})();

// EPG replay/timeshift/remind
async function doReplayProgram(channelId, programTitle, start, end) { send('replayProgram', { channelId: channelId, programTitle: programTitle, start: start, end: end }); await loadStatus(); }
function showAddReminderModal(channelId, channelName, programTitle, start, end, action) {
  var modal = document.getElementById('reminderModal');
  if (!modal) return;
  document.getElementById('remChannel').textContent = channelName;
  document.getElementById('remProgram').textContent = programTitle;
  document.getElementById('remStart').textContent = new Date(start).toLocaleString();
  document.getElementById('remEnd').textContent = new Date(end).toLocaleString();
  document.getElementById('remChannelId').value = channelId;
  document.getElementById('remStartUtc').value = start;
  document.getElementById('remEndUtc').value = end;
  document.getElementById('remProgramTitle').value = programTitle;
  document.getElementById('remAction').value = action || 'play';
  modal.classList.add('show');
}
function closeReminderModal() { var modal = document.getElementById('reminderModal'); if (modal) modal.classList.remove('show'); }
async function doAddReminder() {
  var channelId = document.getElementById('remChannelId').value;
  var startAt = document.getElementById('remStartUtc').value;
  var endTime = document.getElementById('remEndUtc').value;
  var programTitle = document.getElementById('remProgramTitle').value;
  var action = document.getElementById('remAction').value;
  var preAlert = parseInt(document.getElementById('remPreAlert').value) || 60;
  if (!channelId || !startAt) return;
  send('addReminder', { channelId: channelId, startAt: startAt, endTime: endTime, action: action, programTitle: programTitle, preAlertSeconds: preAlert });
  closeReminderModal();
}

// The theme button is icon-only in the header: the glyph carries the state and the full
// label stays on title/aria for screen readers.
function renderThemeToggle() {
var btn = document.getElementById('themeToggle'); if (!btn) return;
var label = isDarkTheme ? (T.theme_dark || '') : (T.theme_light || '');
btn.textContent = isDarkTheme ? '☾' : '☀';
btn.title = label; btn.setAttribute('aria-label', label);
}
function toggleTheme() {
isDarkTheme = !isDarkTheme;
document.body.classList.toggle('dark-theme', isDarkTheme);
renderThemeToggle();
try { localStorage.setItem('remote-theme', isDarkTheme ? 'dark' : 'light'); } catch (e) { }
updateThemeColorMeta();
}
function loadTheme() {
var saved = null; try { saved = localStorage.getItem('remote-theme'); } catch (e) { }
isDarkTheme = saved === 'dark';
document.body.classList.toggle('dark-theme', isDarkTheme);
renderThemeToggle();
updateThemeColorMeta();
}
function updateThemeColorMeta() {
var meta = document.querySelector('meta[name=""theme-color""]');
if (meta) meta.setAttribute('content', isDarkTheme ? '#16110d' : '#f5eee4');
}

function updateVolumeUI() {
var visibleVolume = isMuted ? 0 : currentVolume;
document.getElementById('volFill').style.width = visibleVolume + '%';
document.getElementById('volValue').textContent = isMuted ? 'x' : currentVolume + '%';
var rpVolFill = document.getElementById('rpVolFill'); if (rpVolFill) rpVolFill.style.width = visibleVolume + '%';
['volBar', 'rpVolTrack'].forEach(function(id) {
var slider = document.getElementById(id); if (!slider) return;
slider.setAttribute('aria-valuenow', String(Math.round(visibleVolume)));
slider.setAttribute('aria-valuetext', isMuted ? (T.btn_mute || 'Mute') : Math.round(currentVolume) + '%');
});
var volPath = isMuted
? 'M16.5 12c0-1.77-1.02-3.29-2.5-4.03v2.21l2.45 2.45c.03-.2.05-.41.05-.63zm2.5 0c0 .94-.2 1.82-.54 2.64l1.51 1.51C20.63 14.91 21 13.5 21 12c0-4.28-2.99-7.86-7-8.77v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77zM4.27 3L3 4.27 7.73 9H3v6h4l5 5v-6.73l4.25 4.25c-.67.52-1.42.93-2.25 1.18v2.06c1.38-.31 2.63-.95 3.69-1.81L19.73 21 21 19.73l-9-9L4.27 3zM12 4L9.91 6.09 12 8.18V4z'
: 'M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z';
var volIconEl = document.getElementById('volIcon'); var muteIconEl = document.getElementById('muteIcon');
if (volIconEl && volIconEl.querySelector('path')) volIconEl.querySelector('path').setAttribute('d', volPath);
if (muteIconEl && muteIconEl.querySelector('path')) muteIconEl.querySelector('path').setAttribute('d', volPath);
}

function updateStatus(s) {
var modeMap = { Live: T.mode_live, Replay: T.mode_replay, Timeshift: T.mode_timeshift, Recording: T.mode_recording, LocalFile: T.mode_local, Stopped: T.mode_default };
var modeClass = { Live:'mode-live', Replay:'mode-replay', Timeshift:'mode-timeshift', Recording:'mode-recording', LocalFile:'mode-local', Stopped:'mode-stopped' };
var el = document.getElementById('statusMode');
el.textContent = modeMap[s.mode] || s.mode || T.mode_default;
el.className = 'now-playing-mode ' + (modeClass[s.mode] || 'mode-stopped');
document.getElementById('channelName').textContent = (s.channel && s.channel.name) || T.status_stopped;
document.getElementById('programName').textContent = (s.currentProgram && s.currentProgram.name) || '';
document.getElementById('programTime').textContent = s.currentProgram ? (s.currentProgram.date + ' ' + s.currentProgram.start + ' - ' + s.currentProgram.end) : '';
var rpChannel = document.getElementById('rpChannel'); if (rpChannel) rpChannel.textContent = (s.channel && s.channel.name) || T.status_stopped;
var rpProgram = document.getElementById('rpProgram'); if (rpProgram) rpProgram.textContent = (s.currentProgram && s.currentProgram.name) || '';
var rpModeEl = document.getElementById('rpMode');
if (rpModeEl) { rpModeEl.textContent = modeMap[s.mode] || s.mode || T.mode_default; rpModeEl.className = 'rp-mode ' + (modeClass[s.mode] || 'mode-stopped'); }
isPlayingState = s.mode !== 'Stopped' && !!s.mode;
var previousChannelId = currentChannelId;
currentChannelId = (s.channel && s.channel.id) || '';
// A new channel means a new schedule: drop the strip's copy so it is fetched again.
if (currentChannelId !== previousChannelId) { tsEpgPrograms = []; tsEpgRequested = false; tsBandSignature = null; }
if (!s.muted && s.volume > 0) previousVolume = s.volume;
currentVolume = s.muted ? previousVolume : (s.volume || 0);
isMuted = s.muted || false;
isTimeshiftEnabled = s.timeshiftEnabled || false;
updateTimeshiftBtn();
// The scrubber belongs to the full view: it appears as soon as the status reports a window
updateTimeshift(s.timeshift);
updateReplay(s.replay);
updateVolumeUI(); updateChannelActive();
if (currentChannelId) loadEpg(currentChannelId, currentEpgDate);
// Update date display to today if no date selected
if (!currentEpgDate) {
    document.getElementById('epgDateDisplay').textContent = '今天';
}
document.getElementById('currentTime').textContent = new Date().toLocaleTimeString(document.documentElement.lang, { hour: '2-digit', minute: '2-digit' });
}

function renderChannels(data) {
var grid = document.getElementById('channelGrid'); grid.innerHTML = ''; channelList = [];
channelNumbers = {}; numberToId = {};
// The server numbers every channel in playlist group order: the numbers ignore group
// boundaries and are not shifted by the favourites section, so a channel keeps the
// same number wherever it is listed (the favourites section reuses it). Reading that
// number keeps the page and the player overlay showing the same value.
function assignNumber(c) {
if (!c || !c.id) return;
var n = c.number || 0;
if (n > 0) { channelNumbers[c.id] = n; numberToId[n] = c.id; }
}
function isFavGroup(g) { return !!(g && (g.isFavorites || g.name === FAV_GROUP)); }
if (data.groups && data.groups.length) { data.groups.forEach(function(g) { if (isFavGroup(g)) return; if (g.channels) g.channels.forEach(assignNumber); }); }
if (data.favorites && data.favorites.length) { data.favorites.forEach(assignNumber); }
if (data.favorites && data.favorites.length) { data.favorites.forEach(function(c) { channelList.push(c); addChannelItem(grid, c, true); }); }
if (data.groups && data.groups.length) { data.groups.forEach(function(g) { if (isFavGroup(g)) return; if (g.channels) g.channels.forEach(function(c) { channelList.push(c); addChannelItem(grid, c); }); }); }
updateChannelActive();
}
function addChannelItem(grid, c, isFavorite) {
var div = document.createElement('div'); div.className = 'channel-item'; div.dataset.id = c.id;
var logoContainer = document.createElement('div'); logoContainer.className = 'logo';
if (c.logo && c.logo.length > 0) {
var imgStyle = 'height:56px;width:auto;max-width:80px;object-fit:contain';
var fallbackIcon = '<span style=font-size:22px;display:none;align-items:center;justify-content:center;width:80px;height:56px>' + (isFavorite ? FAV_STAR : 'TV') + '</span>';
if (c.logo.indexOf('http') === 0) {
// External HTTP URL - use directly
var img = document.createElement('img'); img.src = c.logo; img.style = imgStyle; img.crossOrigin = 'anonymous';
img.onerror = function() { img.style.display = 'none'; img.nextSibling.style.display = 'flex'; };
logoContainer.innerHTML = fallbackIcon; logoContainer.insertBefore(img, logoContainer.firstChild);
} else {
// Local file path - convert to /logo/ endpoint
var localPath = c.logo.replace('file:///', '').replace(/\//g, '\\\\');
var encodedPath = encodeURIComponent(localPath).replace(/%5C/g, '/');
var img = document.createElement('img'); img.src = '/logo/' + encodedPath; img.style = imgStyle;
img.onerror = function() { img.style.display = 'none'; img.nextSibling.style.display = 'flex'; };
logoContainer.innerHTML = fallbackIcon; logoContainer.insertBefore(img, logoContainer.firstChild);
}
} else {
logoContainer.innerHTML = '<span style=font-size:22px;display:flex;align-items:center;justify-content:center;width:80px;height:56px>' + (isFavorite ? FAV_STAR : 'TV') + '</span>';
}
var chNumber = channelNumbers[c.id];
var numHtml = chNumber ? '<span class=ch-number>' + chNumber + '</span>' : '';
var nameHtml = '<div class=name>' + numHtml + (c.name || '') + '</div>';
var progHtml = '<div class=program>' + (c.currentProgram || '') + '</div>';
var timeHtml = '<div class=time>' + (c.currentTime || '') + '</div>';
var infoDiv = document.createElement('div'); infoDiv.className = 'info'; infoDiv.innerHTML = nameHtml + progHtml + timeHtml;
div.appendChild(logoContainer); div.appendChild(infoDiv);
div.onclick = function() { changeChannel(c.id); };
grid.appendChild(div);
}
function renderEpg(data) {
var list = document.getElementById('epgList'); var channelName = document.getElementById('epgChannelName');
epgPrograms = data.programs || [];
renderTimeshiftBand();
if (!data.programs || !data.programs.length) { list.innerHTML = '<div class=""loading"">' + T.epg_empty + '</div>'; return; }
var channel = channelList.find(function(c) { return c.id === data.channelId; });
channelName.textContent = channel ? channel.name : T.status_stopped;
list.innerHTML = '';
var now = new Date();
data.programs.forEach(function(p, i) {
var div = document.createElement('div');
div.className = 'epg-item' + (p.isCurrent ? ' current' : '');
// Use ISO UTC timestamps for accurate time comparison
var pStart = p.startISO ? new Date(p.startISO) : null;
var pEnd = p.endISO ? new Date(p.endISO) : null;
var isPast = pEnd && pEnd < now;
var isFuture = pStart && pStart > now;
if (isPast) div.classList.add('past');
// Add badge-based class for colored bottom border (LIVE=red, replay=green, reminder=blue)
if (p.badge === 'live') div.classList.add('epg-item-live');
else if (p.badge === 'replay') div.classList.add('epg-item-replay');
else if (p.badge === 'reminder') div.classList.add('epg-item-reminder');
var actionHtml = '';
if (p.isCurrent) {
actionHtml += '<button class=""epg-btn-live"" onclick=""event.stopPropagation();changeChannel(\'' + data.channelId + '\')"">' + T.btn_watch + '</button>';
}
else if (isPast && p.canReplay) {
actionHtml += '<button class=""epg-btn-replay"" onclick=""event.stopPropagation();doReplayProgram(\'' + data.channelId + '\', \'' + p.name + '\', \'' + p.startISO + '\', \'' + p.endISO + '\')"">' + T.btn_replay + '</button>';
}
else if (isFuture) {
actionHtml += '<button class=""epg-btn-remind"" onclick=""event.stopPropagation();showAddReminderModal(\'' + data.channelId + '\', \'' + (channel ? channel.name : '') + '\', \'' + p.name + '\', \'' + p.startISO + '\', \'' + p.endISO + '\', \'play\')"">' + T.btn_remind + '</button>';
}
div.innerHTML = '<div class=""epg-time""><span>' + (p.date ? p.date + ' ' : '') + p.start + '</span><span class=""epg-time-end"">' + p.end + '</span></div>' +
'<div class=""epg-content"">' + p.name + '</div>' +
'<div class=""epg-right-col"">' + actionHtml + '</div>';
div.onclick = function() { div.scrollIntoView({ behavior: 'smooth', block: 'nearest' }); changeChannel(data.channelId); };
list.appendChild(div);
});
locateInList(list, list.querySelector('.epg-item.current'));
}
// Scroll a list so the given item sits inside its own scrollbar. The page scrollbar must stay where
// it is: opening or refreshing the page may not jump the whole page around.
function locateInList(list, item) {
if (!list || !item || list.scrollHeight <= list.clientHeight) return;
var listRect = list.getBoundingClientRect(); var itemRect = item.getBoundingClientRect();
var target = list.scrollTop + (itemRect.top - listRect.top) - (list.clientHeight - itemRect.height) / 2;
list.scrollTop = Math.max(0, Math.min(target, list.scrollHeight - list.clientHeight));
}
function updateChannelActive() {
var items = document.querySelectorAll('.channel-item');
var active = null;
for (var i = 0; i < items.length; i++) {
var el = items[i];
if (el.dataset.id === currentChannelId) { el.classList.add('active'); active = el; } else el.classList.remove('active');
}
locateInList(document.getElementById('channelGrid'), active);
}
async function play() { send('play'); await loadStatus(); }
async function pause() { send('pause'); await loadStatus(); }
async function stop() { send('stop'); await loadStatus(); }
async function toggleMute() { send('volume', { volume: isMuted ? previousVolume : 0 }); await loadStatus(); }
function bindVolumeSlider(id) {
var bar = document.getElementById(id); if (!bar) return;
var dragging = false;
function pctFromEvent(ev) {
var rect = bar.getBoundingClientRect();
var clientX = (ev.clientX === undefined && ev.touches && ev.touches.length) ? ev.touches[0].clientX : ev.clientX;
return rect.width > 0 ? Math.round(Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)) * 100) : 0;
}
function preview(pct) {
currentVolume = pct;
if (pct > 0) { previousVolume = pct; isMuted = false; } else { isMuted = true; }
updateVolumeUI();
}
function finish(commit) {
if (!dragging) return;
dragging = false;
if (commit) send('volume', { volume: Math.round(currentVolume) });
loadStatus();
}
bar.addEventListener('pointerdown', function(ev) {
if (typeof ev.button === 'number' && ev.button !== 0) return;
dragging = true;
preview(pctFromEvent(ev));
if (bar.setPointerCapture) { try { bar.setPointerCapture(ev.pointerId); } catch (err) { } }
if (ev.cancelable) ev.preventDefault();
}, { passive: false });
bar.addEventListener('pointermove', function(ev) {
if (!dragging) return;
preview(pctFromEvent(ev));
if (ev.cancelable) ev.preventDefault();
}, { passive: false });
bar.addEventListener('pointerup', function() { finish(true); });
bar.addEventListener('pointercancel', function() { finish(false); });
bar.addEventListener('lostpointercapture', function() { finish(false); });
bar.addEventListener('keydown', function(ev) {
var step = (ev.key === 'ArrowRight' || ev.key === 'ArrowUp') ? 5 : ((ev.key === 'ArrowLeft' || ev.key === 'ArrowDown') ? -5 : 0);
if (!step) return;
preview(Math.max(0, Math.min(100, Math.round(currentVolume) + step)));
send('volume', { volume: Math.round(currentVolume) });
loadStatus();
ev.preventDefault();
});
}
bindVolumeSlider('volBar');
bindVolumeSlider('rpVolTrack');
async function changeChannel(id) { send('channel', { channelId: id }); await loadStatus(); }
async function prevChannel() { var idx = channelList.findIndex(function(c) { return c.id === currentChannelId; }); if (idx > 0) await changeChannel(channelList[idx - 1].id); }
async function nextChannel() { var idx = channelList.findIndex(function(c) { return c.id === currentChannelId; }); if (idx >= 0 && idx < channelList.length - 1) await changeChannel(channelList[idx + 1].id); }
function fullscreen() { send('fullscreen'); }
function switchSource() { send('switchSource'); }
// ---- Standard remote view (D-pad / volume / number keys) ----
let remoteMode = false;
let isPlayingState = false;
let channelNumbers = {};
let numberToId = {};
let numBuffer = '';
let numTimer = null;

function loadRemoteView() {
try { remoteMode = localStorage.getItem('srcbox_remote_view') === 'remote'; } catch (e) { remoteMode = false; }
applyRemoteView();
}
function toggleRemoteView() {
remoteMode = !remoteMode;
try { localStorage.setItem('srcbox_remote_view', remoteMode ? 'remote' : 'full'); } catch (e) { }
applyRemoteView();
}
function applyRemoteView() {
document.body.classList.toggle('remote-mode', remoteMode);
var btn = document.getElementById('viewToggle');
if (btn) btn.textContent = remoteMode ? (btn.dataset.full || 'Full') : (btn.dataset.standard || 'Remote');
var rpVolFill = document.getElementById('rpVolFill');
if (rpVolFill) rpVolFill.style.width = (isMuted ? 0 : currentVolume) + '%';
// The lists may have been filled while the section was hidden: locate the current entries now that
// they are visible again. Reading the layout after the class toggle already reflects the new view.
locateInList(document.getElementById('channelGrid'), document.querySelector('.channel-item.active'));
locateInList(document.getElementById('epgList'), document.querySelector('.epg-item.current'));
// Same for the timeshift strip: it may have been rendered while the full view was hidden, when the
// strip had no measurable width and therefore could not be centred on the cursor's programme.
if (tsWindow.active) { tsCentredBlock = null; renderTimeshiftBand(); paintTimeshift(tsDragging ? tsDragSeconds : tsWindow.position); }
}
async function togglePlayPause() { if (isPlayingState) { await pause(); } else { await play(); } }
async function volumeStep(delta) {
var next = Math.round(currentVolume) + delta;
if (next < 0) next = 0;
if (next > 100) next = 100;
if (next > 0) previousVolume = next;
send('volume', { volume: next }); await loadStatus();
}
function prevSource() { send('prevSource'); }
function nextSource() { send('nextSource'); }
function renderNumDisplay() {
var el = document.getElementById('rpNumDisplay'); if (!el) return;
if (numBuffer) { el.textContent = numBuffer; el.classList.remove('rp-num-empty'); }
else { el.textContent = T.num_placeholder || ''; el.classList.add('rp-num-empty'); }
}
function showNumHint(msg) {
var el = document.getElementById('rpNumHint'); if (!el) return;
el.textContent = msg;
setTimeout(function () { if (el.textContent === msg) el.textContent = ''; }, 2000);
}
function numpadPress(d) {
numBuffer += String(d);
if (numBuffer.length > 3) numBuffer = numBuffer.slice(-3);
renderNumDisplay();
if (numTimer) clearTimeout(numTimer);
numTimer = setTimeout(numpadCommit, 1200);
}
function numpadClear() {
numBuffer = '';
if (numTimer) { clearTimeout(numTimer); numTimer = null; }
renderNumDisplay();
}
function numpadCommit() {
if (numTimer) { clearTimeout(numTimer); numTimer = null; }
if (!numBuffer) return;
var target = parseInt(numBuffer, 10);
numBuffer = '';
renderNumDisplay();
var id = numberToId[target];
if (id) { changeChannel(id); } else { showNumHint(T.channel_not_found || 'Not found'); }
}
async function exitApp() { if (confirm(T.exit_confirm)) send('exit'); }

// Install to home screen: native prompt when the browser offers one, Safari instructions for iOS,
// and a certificate hint when the page is served over plain http (no service worker = no install).
let installMode = '';
let deferredInstallPrompt = null;
function isStandaloneDisplay() {
  try { if (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) return true; } catch (e) { }
  return window.navigator.standalone === true;
}
function installWasDismissed() {
  try { return localStorage.getItem('srcbox_install_dismissed') === '1'; } catch (e) { return false; }
}
function initInstall() {
  var fab = document.getElementById('installFab');
  var fs = document.getElementById('fsFab');
  // Fullscreen works on plain http too (the Fullscreen API needs no secure context), so the button stays
  // available for phones that open the remote as a plain home screen shortcut.
  if (fs) {
    if (browserFullscreenSupported()) { fs.title = T.btn_fullscreen || ''; fs.style.display = ''; }
    else fs.style.display = 'none';
  }
  if (!fab) return;
  if (isStandaloneDisplay() || installWasDismissed()) { fab.style.display = 'none'; return; }
  if (!window.isSecureContext) installMode = 'insecure';
  else if (/iphone|ipad|ipod/i.test(navigator.userAgent)) installMode = 'ios';
  else installMode = 'native';
  fab.textContent = T.install_short || '';
  fab.style.display = '';
}
function browserFullscreenSupported() {
  var el = document.documentElement;
  return !!(el.requestFullscreen || el.webkitRequestFullscreen);
}
function toggleBrowserFullscreen() {
  try {
    var el = document.documentElement;
    if (document.fullscreenElement || document.webkitFullscreenElement) {
      var exit = document.exitFullscreen || document.webkitExitFullscreen;
      if (exit) exit.call(document);
    } else {
      var enter = el.requestFullscreen || el.webkitRequestFullscreen;
      if (enter) enter.call(el);
    }
  } catch (e) { }
}
window.addEventListener('beforeinstallprompt', function (e) { e.preventDefault(); deferredInstallPrompt = e; });
window.addEventListener('appinstalled', function () {
  var fab = document.getElementById('installFab'); if (fab) fab.style.display = 'none';
});
function noCertHint() {
  var ios = /iphone|ipad|ipod/i.test(navigator.userAgent);
  return ios ? (T.install_nocert_ios || '') : (T.install_nocert_android || '');
}
function certLinks() {
  return '<br/><br/><a href=""/cert"">' + (T.install_cert || '') + '</a>'
       + ' · <a href=""/cert.pem"">' + (T.install_cert_pem || '') + '</a>'
       + ' · <a href=""/cert.mobileconfig"">' + (T.install_cert_ios || '') + '</a>';
}
function showInstallModal() {
  var modal = document.getElementById('installModal'); if (!modal) return;
  var title = document.getElementById('installTitle');
  var bodyEl = document.getElementById('installBody');
  var later = document.getElementById('installLater');
  var go = document.getElementById('installGo');
  if (title) title.textContent = T.install_title || '';
  if (later) { later.textContent = T.install_later || ''; later.style.display = ''; }
  if (go) go.style.display = 'none';
  if (installMode === 'ios') {
    if (bodyEl) bodyEl.textContent = T.install_ios || '';
    if (go) { go.textContent = T.btn_confirm || 'OK'; go.style.display = ''; }
  } else if (installMode === 'insecure') {
    if (bodyEl) bodyEl.innerHTML = (T.install_insecure || '') + '<br/><br/>' + (T.install_cert_steps || '')
      + certLinks() + '<br/><br/>' + noCertHint();
    if (go && HTTPS_PORT > 0) { go.textContent = T.install_https_open || ''; go.style.display = ''; }
  } else if (deferredInstallPrompt) {
    if (bodyEl) bodyEl.textContent = T.install_android || '';
    if (go) { go.textContent = T.install_go || ''; go.style.display = ''; }
  } else {
    // No captured beforeinstallprompt: Chrome only fires it once the page is installable, so point the
    // user at the browser menu entry instead of offering a button that could never do anything.
    if (bodyEl) bodyEl.innerHTML = (T.install_manual || '') + '<br/><br/>' + noCertHint() + certLinks();
    if (go) { go.textContent = T.btn_confirm || 'OK'; go.style.display = ''; }
  }
  modal.classList.add('show');
}
function closeInstallModal() {
  var modal = document.getElementById('installModal'); if (modal) modal.classList.remove('show');
}
function dismissInstall() {
  try { localStorage.setItem('srcbox_install_dismissed', '1'); } catch (e) { }
  var fab = document.getElementById('installFab'); if (fab) fab.style.display = 'none';
  closeInstallModal();
}
function openSecureRemote() {
  if (!HTTPS_PORT) { closeInstallModal(); return; }
  window.location.href = 'https://' + window.location.hostname + ':' + HTTPS_PORT + '/';
}
function doInstall() {
  if (installMode === 'native' && deferredInstallPrompt) {
    var prompt = deferredInstallPrompt;
    deferredInstallPrompt = null;
    prompt.prompt();
    if (prompt.userChoice && prompt.userChoice.then) prompt.userChoice.then(function () { closeInstallModal(); });
    return;
  }
  if (installMode === 'insecure') { openSecureRemote(); return; }
  closeInstallModal();
}

// ---------------------------------------------------------------- voice control
// The phone records one utterance and uploads it; the server resolves the meaning, so the grammar, the
// channel names and the custom rules keep exactly one implementation. Recognition itself runs on the
// desktop, because the online speech service the browser engine below needs is unreachable on this
// network. That engine is kept only as dead code to read the old behaviour against: nothing starts it.
var VoiceSR = window.SpeechRecognition || window.webkitSpeechRecognition;
var voiceRec = null;
var voiceListening = false;
var voiceBusy = false;
var voicePending = false;
var voiceReplyTimeout = null;
var voiceStallTimeout = null;
var voiceLastError = '';
var voiceHandsFree = false;
var voiceLastOptions = [];

// The browser is the authority on whether recognition can run. Refusing here on the secure-context flag
// used to leave the microphone button dead on a plain http phone with no way forward, so we always ask the
// browser and report what it answers (voiceDiag + the https hint in the panel).
// This answers for the dormant Web Speech engine only; the recording path asks voiceRecordingSupported().
function voiceSupported() { return !!VoiceSR; }

// Whether this phone can record at all: microphone access plus the two Web Audio contexts the capture
// graph and the resampler need. Asked instead of assumed, because a missing microphone and a denied
// one look exactly alike from the panel.
function voiceRecordingSupported() {
var md = navigator.mediaDevices;
return !!(md && md.getUserMedia && (window.AudioContext || window.webkitAudioContext)
&& (window.OfflineAudioContext || window.webkitOfflineAudioContext));
}

// ---------------------------------------------------------------- voice recording (offline upload)
var VOICE_RATE = 16000;    // rate the recording is resampled to; the server decodes the same number
var VOICE_MAX_MS = 15000;  // hard cap on one utterance; a longer hold is cut off, not refused
// Opening the microphone costs a third of a second: the graph stays open for a short while after a
// command and keeps the audio of the last moment, so a sentence started the instant the button goes
// down still reaches the recogniser whole. The tail is the same idea at the other end.
var VOICE_PREROLL_MS = 800;
var VOICE_TAIL_MS = 200;
var VOICE_WARM_MS = 30000;

// The capture worklet is inlined as a Blob URL so the remote stays a single page with no extra asset.
var VOICE_WORKLET_SRC =
'class SrcBoxVoiceCapture extends AudioWorkletProcessor {' +
'constructor() { super(); this.buf = new Float32Array(2048); this.n = 0; }' +
'process(inputs) {' +
'var ch = inputs[0] && inputs[0][0];' +
'if (ch && ch.length) {' +
'if (this.n + ch.length > this.buf.length) { this.port.postMessage(this.buf.slice(0, this.n)); this.n = 0; }' +
'this.buf.set(ch, this.n); this.n += ch.length;' +
'}' +
'return true;' +
'}' +
'}' +
'registerProcessor(""srcbox-voice-capture"", SrcBoxVoiceCapture);';

var voiceCap = {
active: false, starting: false, releaseRequested: false, mode: '', warm: false,
stream: null, ctx: null, source: null, node: null, sink: null, chunks: [], ring: [],
capTimer: null, warmTimer: null, tailTimer: null
};

// Pressing the button records, releasing uploads. The first tap on a phone shows the browser's
// permission prompt; afterwards the graph stays warm between commands, so a press only marks where the
// sentence begins inside the audio that has already been captured (see voiceKeepWarm and voicePrewarm).
function voiceHoldStart(ev) {
if (ev && ev.preventDefault) ev.preventDefault();
if (voicePending) { setVoiceStatus(T.voice_thinking); return; }
if (voiceCap.active || voiceCap.starting) return;
var btn = document.getElementById('voiceMicBtn');
// Capturing the pointer keeps the release on this button even when the finger slides off it, which a
// long recording on a phone makes very likely.
try { if (btn && btn.setPointerCapture && ev && ev.pointerId !== undefined) btn.setPointerCapture(ev.pointerId); } catch (e) { }
voiceStartCapture();
}

function voiceHoldEnd(ev) {
if (ev && ev.preventDefault) ev.preventDefault();
// A release during the permission prompt has to be remembered: the graph only exists afterwards.
if (voiceCap.starting) { voiceCap.releaseRequested = true; return; }
if (!voiceCap.active) return;
voiceStopCapture();
}

function voiceStartCapture() {
if (!voiceRecordingSupported()) {
if (window.isSecureContext === false) { setVoiceStatus(T.voice_secure_needed); voiceRefreshHint(); }
else { setVoiceStatus(T.voice_unsupported); voiceShowFallbackHint(); }
return;
}
// Warm graph: the recording starts with the audio captured just before the press, so a sentence
// begun the moment the button goes down does not lose its first word to the microphone spin-up.
if (voiceCap.warm && voiceCap.mode && voiceCap.ctx && voiceCap.stream) {
clearTimeout(voiceCap.warmTimer); voiceCap.warmTimer = null;
voiceCap.warm = false; voiceCap.active = true; voiceCap.releaseRequested = false;
voiceCap.chunks = voiceCap.ring; voiceCap.ring = [];
voiceMicClass(true);
voiceDiag('record', 'start-warm');
setVoiceStatus(T.voice_listening);
voiceArmCap();
return;
}
voiceCap.starting = true; voiceCap.releaseRequested = false; voiceCap.chunks = []; voiceCap.ring = []; voiceCap.mode = '';
voiceMicClass(true);
voiceDiag('record', 'start');
navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true } })
.then(function (stream) { return voiceOpenGraph(stream); })
.then(function () { voiceArmAfterOpen(); })
.catch(function (err) { voiceCap.starting = false; voiceCaptureFailed(err); });
}

// What the press path does once the graph is live; the warm path reaches the same state without a
// microphone prompt, which is why it is not folded into voiceOpenGraph.
function voiceArmAfterOpen() {
if (!voiceCap.mode) { voiceCap.starting = false; voiceCaptureFailed({ name: 'no-audio-node' }); return; }
voiceCap.starting = false; voiceCap.active = true;
setVoiceStatus(T.voice_listening);
voiceArmCap();
if (voiceCap.releaseRequested) voiceStopCapture();
}

// Builds the capture graph. The node reaches the destination through a muted gain node: a Web Audio
// node with no path to the destination is never rendered, and the mute is what keeps the microphone out
// of the phone's own speaker.
function voiceOpenGraph(stream) {
voiceCap.stream = stream;
var AC = window.AudioContext || window.webkitAudioContext;
var ctx = new AC();
voiceCap.ctx = ctx;
voiceCap.source = ctx.createMediaStreamSource(stream);
voiceCap.sink = ctx.createGain();
voiceCap.sink.gain.value = 0;
voiceCap.sink.connect(ctx.destination);
var ready = (ctx.state === 'suspended' && ctx.resume) ? ctx.resume() : Promise.resolve();
return ready.then(function () {
if (ctx.audioWorklet && ctx.audioWorklet.addModule) {
var url = URL.createObjectURL(new Blob([VOICE_WORKLET_SRC], { type: 'application/javascript' }));
return ctx.audioWorklet.addModule(url).then(function () {
try { URL.revokeObjectURL(url); } catch (e) { }
var node = new AudioWorkletNode(ctx, 'srcbox-voice-capture');
node.port.onmessage = function (ev) { voicePushChunk(ev.data); };
voiceCap.node = node; voiceCap.mode = 'worklet';
voiceCap.source.connect(node);
node.connect(voiceCap.sink);
}).catch(function (err) {
voiceDiag('worklet', err && err.name ? err.name : 'error');
voiceAttachScriptProcessor();
return null;
});
}
voiceAttachScriptProcessor();
return null;
});
}

// Fallback for a browser without AudioWorklet (older iOS Safari): the deprecated ScriptProcessorNode
// delivers the same mono samples, just on the main thread.
function voiceAttachScriptProcessor() {
var ctx = voiceCap.ctx;
if (!ctx || !ctx.createScriptProcessor || voiceCap.mode) return;
var node = ctx.createScriptProcessor(2048, 1, 1);
node.onaudioprocess = function (ev) { voicePushChunk(ev.inputBuffer.getChannelData(0)); };
voiceCap.node = node; voiceCap.mode = 'script';
voiceCap.source.connect(node);
node.connect(voiceCap.sink);
}

function voicePushChunk(buf) {
if (!buf || !buf.length) return;
if (voiceCap.active) {
// A stuck pointer must not grow the recording without bound; the server enforces the same 15 s.
if (voiceCap.chunks.length > 900) return;
voiceCap.chunks.push(new Float32Array(buf));
return;
}
// A warm graph keeps running: only the last slice is held, which is the pre-roll a press starts from.
if (!voiceCap.warm) return;
voiceCap.ring.push(new Float32Array(buf));
voiceTrimRing();
}

function voiceTrimRing() {
var rate = (voiceCap.ctx && voiceCap.ctx.sampleRate) ? voiceCap.ctx.sampleRate : 48000;
var max = rate * VOICE_PREROLL_MS / 1000, total = 0, i;
for (i = voiceCap.ring.length - 1; i >= 0; i--) {
total += voiceCap.ring[i].length;
if (total > max) break;
}
if (i > 0) voiceCap.ring = voiceCap.ring.slice(i + 1);
}

function voiceArmCap() {
clearTimeout(voiceCap.capTimer);
voiceCap.capTimer = setTimeout(function () {
if (!voiceCap.active) return;
// Reaching the cap uploads what was recorded instead of reporting an error.
voiceDiag('record', 'max');
voiceStopCapture();
}, VOICE_MAX_MS);
}

function voiceStopCapture() {
if (!voiceCap.active || voiceCap.tailTimer) return;
// The last syllable is often still in flight when the finger lifts; a short tail costs 200 ms and
// keeps it in the recording instead of cutting it off.
voiceDiag('record', 'stop');
voiceCap.tailTimer = setTimeout(function () {
voiceCap.tailTimer = null;
voiceFinishCapture();
}, VOICE_TAIL_MS);
}

function voiceFinishCapture() {
if (!voiceCap.active) return;
var chunks = voiceCap.chunks;
var rate = (voiceCap.ctx && voiceCap.ctx.sampleRate) ? voiceCap.ctx.sampleRate : 48000;
clearTimeout(voiceCap.capTimer); voiceCap.capTimer = null;
voiceCap.active = false; voiceCap.chunks = [];
if (!chunks.length) { setVoiceStatus(T.voice_error); voiceKeepWarm(); return; }
setVoiceStatus(T.voice_thinking);
voiceResample(chunks, rate).then(function (samples) {
voiceSendAudio(samples);
voiceKeepWarm();
}).catch(function (err) {
voiceDiag('resample', err && err.name ? err.name : 'error');
setVoiceStatus(T.voice_error);
voiceKeepWarm();
});
}

// Holds the microphone and the graph for the next command, then lets go of both after a quiet spell:
// a phone shows when its microphone is live, and it should not stay live for nobody.
function voiceKeepWarm() {
voiceMicClass(false);
if (!voiceRecordingSupported() || voiceCap.starting || document.hidden) { voiceTearDown(); return; }
voiceCap.warm = true; voiceCap.ring = [];
setVoiceStatus(T.voice_hold);
clearTimeout(voiceCap.warmTimer);
voiceCap.warmTimer = setTimeout(function () { voiceCap.warmTimer = null; voiceTearDown(); }, VOICE_WARM_MS);
}

// When this page already holds the microphone permission the graph is opened before the first press,
// so the first command is not the one paying for the spin-up. Without that permission nothing is
// asked for here: a press keeps showing the browser's own prompt.
function voicePrewarm() {
if (!voiceRecordingSupported() || voiceCap.warm || voiceCap.active || voiceCap.starting) return;
if (!navigator.permissions || !navigator.permissions.query) return;
navigator.permissions.query({ name: 'microphone' }).then(function (status) {
if (!status || status.state !== 'granted') return;
voiceCap.starting = true;
navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true } })
.then(function (stream) { return voiceOpenGraph(stream); })
.then(function () {
voiceCap.starting = false;
if (!voiceCap.mode) { voiceTearDown(); return; }
voiceKeepWarm();
})
.catch(function () { voiceCap.starting = false; voiceTearDown(); });
}).catch(function () { });
}

function voiceCancelCapture() {
voiceCap.releaseRequested = false;
if (!voiceCap.active && !voiceCap.starting && !voiceCap.warm) return;
voiceCap.chunks = [];
voiceTearDown();
}

function voiceTearDown() {
clearTimeout(voiceCap.capTimer); voiceCap.capTimer = null;
clearTimeout(voiceCap.warmTimer); voiceCap.warmTimer = null;
clearTimeout(voiceCap.tailTimer); voiceCap.tailTimer = null;
voiceCap.active = false; voiceCap.starting = false; voiceCap.warm = false; voiceCap.mode = '';
voiceCap.ring = [];
try { if (voiceCap.node) voiceCap.node.disconnect(); } catch (e) { }
try { if (voiceCap.source) voiceCap.source.disconnect(); } catch (e) { }
try { if (voiceCap.sink) voiceCap.sink.disconnect(); } catch (e) { }
try { if (voiceCap.ctx && voiceCap.ctx.state !== 'closed') voiceCap.ctx.close(); } catch (e) { }
try { if (voiceCap.stream) voiceCap.stream.getTracks().forEach(function (t) { t.stop(); }); } catch (e) { }
voiceCap.node = null; voiceCap.source = null; voiceCap.sink = null; voiceCap.ctx = null; voiceCap.stream = null;
voiceMicClass(false);
}

// The phone captures at 44.1 or 48 kHz; the recogniser wants 16 kHz mono, so the whole recording is
// resampled in one offline pass and converted to the 16 bit PCM the websocket carries.
function voiceResample(chunks, rate) {
var total = 0, i;
for (i = 0; i < chunks.length; i++) total += chunks[i].length;
if (!total) return Promise.reject(new Error('empty'));
var flat = new Float32Array(total), at = 0;
for (i = 0; i < chunks.length; i++) { flat.set(chunks[i], at); at += chunks[i].length; }
var OAC = window.OfflineAudioContext || window.webkitOfflineAudioContext;
var frames = Math.max(1, Math.min(Math.round(total / rate * VOICE_RATE), VOICE_RATE * VOICE_MAX_MS / 1000));
var octx = new OAC(1, frames, VOICE_RATE);
var buf = octx.createBuffer(1, total, rate);
buf.getChannelData(0).set(flat);
var src = octx.createBufferSource();
src.buffer = buf;
src.connect(octx.destination);
src.start(0);
return octx.startRendering().then(function (rendered) {
var data = rendered.getChannelData(0);
var out = new Int16Array(data.length);
for (var j = 0; j < data.length; j++) {
var v = data[j];
if (v > 1) v = 1; else if (v < -1) v = -1;
out[j] = v < 0 ? v * 0x8000 : v * 0x7fff;
}
return out;
});
}

// One 15 s utterance is roughly 640 KB of base64, which is why the server reassembles the text frame;
// the log line carries only the size for the same reason.
function voiceSendAudio(samples) {
var bytes = new Uint8Array(samples.buffer, samples.byteOffset, samples.byteLength);
var binary = '';
for (var i = 0; i < bytes.length; i += 8192) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
voiceDiag('upload', (samples.length / VOICE_RATE).toFixed(1) + 's ' + bytes.length + ' bytes');
if (!send('voiceAudio', { audio: btoa(binary), sampleRate: VOICE_RATE, lang: voiceLang() })) {
// The socket reconnects on its own every three seconds; say so instead of swallowing the recording.
setVoiceStatus(T.connecting);
return;
}
voicePending = true;
setVoiceStatus(T.voice_thinking);
clearTimeout(voiceReplyTimeout);
// Recognition on the desktop may take a few seconds; without this the panel would wait forever.
voiceReplyTimeout = setTimeout(function () {
if (!voicePending) return;
voicePending = false;
setVoiceStatus(T.voice_no_reply);
}, 20000);
}

function voiceCaptureFailed(err) {
voiceTearDown();
voiceCap.chunks = [];
var name = (err && err.name) ? err.name : 'error';
voiceDiag('mic', name);
if (window.isSecureContext === false) { setVoiceStatus(T.voice_secure_needed); voiceRefreshHint(); return; }
// The raw name is what tells a denied microphone apart from a busy one, and it is what the user has to
// read out when the recording keeps failing on their phone.
setVoiceStatus(T.voice_error + ' (' + name + ')');
voiceShowFallbackHint();
}

function voiceWakeWords() {
var list = (VOICE.wake && VOICE.wake.length) ? VOICE.wake : ['遥控器', '小箱', 'srcbox', 'remote', 'пульт'];
return list;
}

function voiceNormalize(s) {
return (s || '').toLowerCase().replace(/[\s,，。.、!！?？:：;；\u0027\u0022\u201c\u201d\u2018\u2019()（）·-]/g, '');
}

// Returns the sentence without the wake word, or null when the wake word was not spoken.
function voiceStripWake(text) {
var n = voiceNormalize(text);
var words = voiceWakeWords();
for (var i = 0; i < words.length; i++) {
var w = voiceNormalize(words[i]);
if (!w) continue;
var idx = n.indexOf(w);
if (idx >= 0) return n.substring(0, idx) + n.substring(idx + w.length);
}
return null;
}

function voiceSet(id, text) { var el = document.getElementById(id); if (el) el.textContent = text || ''; }
function setVoiceStatus(text) { voiceSet('voiceStatus', text); }
function setVoiceHeard(text) { voiceSet('voiceHeard', text ? ((T.voice_heard || '') + ': ' + text) : ''); }
function voiceMicClass(on) {
var el = document.getElementById('voiceMicBtn');
if (el) el.className = on ? 'voice-mic listening' : 'voice-mic';
}

function voiceMakeRecognition() {
if (voiceRec || !VoiceSR) return voiceRec;
var rec = new VoiceSR();
rec.interimResults = false;
rec.maxAlternatives = 1;
rec.onresult = function(e) {
var text = '';
for (var i = e.resultIndex; i < e.results.length; i++) {
if (e.results[i].isFinal) text += e.results[i][0].transcript;
}
if (!text) return;
// A transcript proves the phone's speech service answered, so the stall watchdog must not fire afterwards.
clearTimeout(voiceStallTimeout); voiceStallTimeout = null;
voiceDiag('result', text.slice(0, 40));
if (!voiceHandsFree) { sendVoice(text); return; }
var stripped = voiceStripWake(text);
if (stripped === null) return; // ambient speech: hands-free only reacts to the wake word
setVoiceHeard(stripped || text);
if (stripped) sendVoice(stripped); else setVoiceStatus(T.voice_listening);
};
rec.onerror = function(ev) {
voiceListening = false; voiceMicClass(false);
var code = ev && ev.error ? ev.error : '';
voiceLastError = code;
voiceBusy = false; clearTimeout(voiceReplyTimeout);
clearTimeout(voiceStallTimeout); voiceStallTimeout = null;
var msg = T.voice_error;
if (code === 'not-allowed' || code === 'service-not-allowed') {
voiceHandsFree = false; voiceRefreshHandsFree();
msg = T.voice_secure_needed;
} else if (code === 'no-speech' || code === 'aborted') {
msg = voiceHandsFree ? T.voice_listening : T.voice_hold;
} else if (code === 'network' || code === 'language-not-supported') {
msg = T.voice_offline_hint;
}
// The raw code is the only thing that tells 'no microphone' apart from 'no speech service', and it is
// what the user has to read out when the recognition keeps failing on their phone.
setVoiceStatus(code ? (msg + ' (' + code + ')') : msg);
voiceDiag('error', code);
if (code === 'not-allowed' || code === 'service-not-allowed') voiceRefreshHint();
};
rec.onstart = function() {
// Proof for the log that the phone actually handed the microphone to the page.
voiceDiag('started', '');
};
rec.onend = function() {
voiceListening = false; voiceMicClass(false);
clearTimeout(voiceStallTimeout); voiceStallTimeout = null;
voiceDiag('end', voiceLastError);
if (voiceHandsFree) { setTimeout(function() { if (voiceHandsFree && !voiceListening) startVoiceListening(); }, 400); return; }
if (!voiceBusy) setVoiceStatus(T.voice_hold);
};
voiceRec = rec;
return rec;
}

function startVoiceListening() {
voiceDiag('start', voiceHandsFree ? 'hands-free' : 'tap');
if (!voiceSupported()) { setVoiceStatus(T.voice_unsupported); voiceRefreshHint(); return; }
var rec = voiceMakeRecognition();
if (!rec) { setVoiceStatus(T.voice_unsupported); voiceRefreshHint(); return; }
rec.lang = voiceLang();
// Continuous mode only for hands-free: one-shot recognition is what iOS and Android both do reliably.
rec.continuous = voiceHandsFree;
voiceLastError = '';
try { rec.start(); } catch (err) {
var name = err && err.name ? err.name : 'error';
voiceDiag('start-error', name);
// A session that never ended - the phone's speech service stopped answering after 'started' - leaves the
// recogniser in the started state, so every later tap throws InvalidStateError. Drop that object, build a
// fresh one and try once: that is what turns a permanently dead button back into a working one.
if (name === 'InvalidStateError') {
voiceDetachRecognition(rec);
try { rec.abort(); } catch (e1) { }
voiceRec = null; voiceListening = false; voiceMicClass(false);
var fresh = voiceMakeRecognition();
if (fresh) {
fresh.lang = voiceLang(); fresh.continuous = voiceHandsFree;
try {
fresh.start();
voiceListening = true; voiceMicClass(true); setVoiceStatus(T.voice_listening);
armVoiceStall('retry');
return;
} catch (err2) { voiceDiag('start-error', err2 && err2.name ? err2.name : 'error'); }
}
}
setVoiceStatus(T.voice_error + (name ? ' (' + name + ')' : ''));
voiceShowHintForFailure();
return;
}
voiceListening = true; voiceMicClass(true);
setVoiceStatus(T.voice_listening);
armVoiceStall('tap');
}

function stopVoiceListening() {
voiceHandsFree = false; voiceRefreshHandsFree();
clearTimeout(voiceStallTimeout); voiceStallTimeout = null;
if (voiceRec && voiceListening) { try { voiceRec.stop(); } catch (err) { } }
voiceListening = false; voiceMicClass(false);
setVoiceStatus(T.voice_hold);
}

function voiceRefreshHandsFree() {
var b = document.getElementById('voiceHandsFree');
if (b) b.className = voiceHandsFree ? 'on' : '';
}

function toggleHandsFree() {
// Wake-word listening ran through the browser speech service; there is nothing here to start it with.
voiceHandsFree = false; voiceRefreshHandsFree();
setVoiceStatus(window.isSecureContext === false ? T.voice_secure_needed : T.voice_offline_hint);
}

function toggleVoice() {
var ov = document.getElementById('voiceOverlay');
if (!ov) return;
if (ov.classList.contains('show')) { closeVoice(); return; }
openVoice();
}

function openVoice() {
var ov = document.getElementById('voiceOverlay');
if (ov) ov.classList.add('show');
rememberVoiceOpen(true);
voiceBusy = false;
voicePending = false;
setVoiceStatus((VOICE.enabled === false || !voiceRecordingSupported()) ? T.voice_unsupported : T.voice_hold);
setVoiceHeard('');
renderVoiceOptions([]);
applyVoiceText();
voiceRefreshHint();
// No microphone is opened here even when the settings ask for hands-free: a recording only ever
// starts from the press on the microphone button (voiceHoldStart), which is also the user gesture
// the browser requires before it hands over the microphone.
}

function closeVoice() {
var ov = document.getElementById('voiceOverlay');
if (ov) ov.classList.remove('show');
rememberVoiceOpen(false);
stopVoiceListening();
voiceCancelCapture();
if (window.speechSynthesis) { try { window.speechSynthesis.cancel(); } catch (err) { } }
}

// The panel is a page-side overlay, so its open state is remembered like the theme: a refresh while the
// user is standing in front of the TV must not make them hunt for the microphone button again.
function rememberVoiceOpen(open) {
try { localStorage.setItem('srcbox_voice_open', open ? '1' : '0'); } catch (e) { }
}

function loadVoiceOpen() {
var open = false;
try { open = localStorage.getItem('srcbox_voice_open') === '1'; } catch (e) { open = false; }
if (open) openVoice();
}

function submitVoiceInput() {
var input = document.getElementById('voiceInput');
var text = input ? input.value.replace(/^\s+|\s+$/g, '') : '';
if (!text) return;
if (input) input.value = '';
sendVoice(text);
}

function sendVoice(text) {
if (!text) return;
setVoiceHeard(text);
renderVoiceOptions([]);
if (!send('voiceCommand', { text: text, lang: voiceLang() })) {
// The socket reconnects on its own every three seconds; say so instead of swallowing the command.
voiceBusy = false;
setVoiceStatus(T.connecting);
return;
}
voiceBusy = true;
setVoiceStatus(T.voice_thinking);
// Without this the panel would wait for a reply that may never come and stay on 'working' forever,
// which is exactly what a command that never reached the router looks like.
clearTimeout(voiceReplyTimeout);
voiceReplyTimeout = setTimeout(function() {
if (!voiceBusy) return;
voiceBusy = false;
setVoiceStatus(T.voice_no_reply);
}, 8000);
}

function handleVoiceReply(reply) {
clearTimeout(voiceReplyTimeout);
voicePending = false;
voiceBusy = false;
// The upload path never went through sendVoice, so the sentence the desktop recognised is only in the
// reply; showing it is what makes a misheard command visible instead of mysterious.
if (reply.text) setVoiceHeard(reply.text);
if (reply.spoken) { setVoiceStatus(reply.spoken); speakVoice(reply.spoken); }
else setVoiceStatus(reply.success ? T.voice_hold : T.voice_not_understood);
renderVoiceOptions(reply.options || []);
if (reply.executed) loadStatus();
}

// Reports the phone's real environment (secure origin? recogniser present? which error?) to the server log.
// A microphone that never opened and a tap the page ignored look identical from the desktop without it.
function voiceDiag(stage, detail) {
try {
send('voiceDiag', {
stage: stage, detail: detail || '',
protocol: location.protocol, secure: window.isSecureContext === true,
sr: typeof VoiceSR, srName: VoiceSR ? (VoiceSR.name || 'anonymous') : '',
media: !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia),
httpsPort: HTTPS_PORT,
ua: (navigator.userAgent || '').slice(0, 160),
brands: (navigator.userAgentData && navigator.userAgentData.brands
? navigator.userAgentData.brands.map(function(b) { return b.brand + '/' + b.version; }).join(',')
: '')
});
} catch (e) { }
}

// A plain http page can never open the microphone in Chrome. Saying so and offering the https switch in the
// panel is the only route from 'nothing happens' to a working voice button.
function voiceShowHint(text, withHttpsButton) {
var box = document.getElementById('voiceHint');
if (!box) return;
var txt = document.getElementById('voiceHintText');
if (txt) txt.textContent = text || '';
var go = document.getElementById('voiceHttpsBtn');
if (go) {
if (withHttpsButton && HTTPS_PORT > 0) { go.textContent = T.install_https_open || 'https'; go.style.display = ''; }
else go.style.display = 'none';
}
box.style.display = '';
}

function voiceHideHint() {
var box = document.getElementById('voiceHint');
if (box) box.style.display = 'none';
}

function voiceRefreshHint() {
if (window.isSecureContext === false) { voiceShowHint(T.voice_secure_needed || '', true); return; }
voiceHideHint();
}

// A secure page whose speech service never answers looks exactly like a dead button. Say what is wrong and
// point at the two paths that still work: a tapped preset and the keyboard dictation field below.
function voiceShowFallbackHint() { voiceShowHint(T.voice_offline_hint || '', false); }

function voiceShowHintForFailure() {
if (window.isSecureContext === false) { voiceRefreshHint(); return; }
voiceShowFallbackHint();
}

// A recogniser that is thrown away must not report back: its late onend would overwrite the explanation the
// user is reading with the idle label.
function voiceDetachRecognition(rec) {
if (!rec) return;
try { rec.onresult = null; rec.onerror = null; rec.onend = null; rec.onstart = null; } catch (e) { }
}

// A recogniser that starts but never delivers a result and never fires onend is what a phone without a
// reachable speech service produces. Give up after a while, release the object so the next tap can start a
// fresh session, and tell the user instead of leaving the panel on listening forever.
function armVoiceStall(detail) {
clearTimeout(voiceStallTimeout);
voiceStallTimeout = setTimeout(function() {
if (!voiceListening) return;
voiceDiag('stall', detail || '');
var dying = voiceRec;
voiceRec = null; voiceDetachRecognition(dying);
try { if (dying) dying.abort(); } catch (e) { }
voiceListening = false; voiceMicClass(false);
setVoiceStatus(T.voice_offline_hint);
voiceShowFallbackHint();
voiceProbeMicrophone();
}, 12000);
}

// Opens the microphone once. It proves in the log - and in the phone status bar the user is watching -
// whether permission and hardware are fine, which is the difference between no microphone and no service.
function voiceProbeMicrophone() {
var md = navigator.mediaDevices;
if (!md || !md.getUserMedia) { voiceDiag('mic', 'no-mediadevices'); return; }
md.getUserMedia({ audio: true }).then(function(stream) {
voiceDiag('mic', 'granted');
setTimeout(function() { try { stream.getTracks().forEach(function(t) { t.stop(); }); } catch (e) { } }, 1200);
}, function(err) {
voiceDiag('mic', err && err.name ? err.name : 'error');
});
}

// The presets the settings advertise, split out of the examples sentence. A tapped preset runs exactly
// the same path as a spoken sentence, so the four commands stay usable on a phone whose browser has no
// speech service (or no recogniser at all) - the failure the panel keeps reporting.
function voicePresetPhrases() {
var s = T.voice_examples || '';
var colon = s.indexOf('：') >= 0 ? s.indexOf('：') : s.indexOf(':');
if (colon >= 0) s = s.substring(colon + 1);
return s.split(/、|,|;|；/).map(function(p) { return p.replace(/^\s+|\s+$/g, ''); }).filter(function(p) { return !!p; });
}

function renderVoicePresets() {
var box = document.getElementById('voiceOptions');
if (!box) return;
box.innerHTML = '';
var list = voicePresetPhrases();
for (var i = 0; i < list.length; i++) {
(function(phrase) {
var b = document.createElement('button');
b.className = 'voice-option';
b.textContent = phrase;
b.onclick = function() { sendVoice(phrase); };
box.appendChild(b);
})(list[i]);
}
}

function renderVoiceOptions(options) {
voiceLastOptions = options || [];
var box = document.getElementById('voiceOptions');
if (!box) return;
// Nothing to choose from means the panel shows the presets again, never an empty box.
if (!voiceLastOptions.length) { renderVoicePresets(); return; }
box.innerHTML = '';
for (var i = 0; i < voiceLastOptions.length; i++) {
(function(idx) {
var o = voiceLastOptions[idx];
var b = document.createElement('button');
b.className = 'voice-option';
b.textContent = o.title || o.id || '';
if (o.subtitle) {
var sub = document.createElement('span');
sub.className = 'vo-sub';
sub.textContent = o.subtitle;
b.appendChild(sub);
}
b.onclick = function() { pickVoiceOption(idx); };
box.appendChild(b);
})(i);
}
}

// A tapped candidate replays an action the page already implements, so nothing new can execute here.
// The panel stays open: one command is rarely the only one the user has, and the presets come back.
function pickVoiceOption(idx) {
var o = voiceLastOptions[idx];
if (!o) return;
if (o.action) send(o.action, o.payload || {});
setVoiceHeard(o.title || o.id || '');
renderVoiceOptions([]);
setTimeout(function() { loadStatus(); }, 400);
}

function speakVoice(text) {
if (!VOICE.speak || !text || !window.speechSynthesis) return;
try {
window.speechSynthesis.cancel();
var u = new SpeechSynthesisUtterance(text);
u.lang = voiceLang();
window.speechSynthesis.speak(u);
} catch (err) { }
}

// Opening or refreshing the page must not move the page scrollbar; the channel and EPG lists
// locate the current entry inside their own scroll area instead (see locateInList).
if ('scrollRestoration' in history) history.scrollRestoration = 'manual';
window.addEventListener('load', function () {
window.scrollTo(0, 0);
// The graph keeps the microphone for the next command, so the first press is not the one paying for
// the spin-up; a hidden page lets go of it at once (the phone's recording indicator should go out).
voicePrewarm();
});
document.addEventListener('visibilitychange', function () {
if (document.hidden) voiceTearDown();
});

// Restore the theme and the remote/full view before connecting: the saved choice must survive a
// refresh even when the WebSocket is slow or never opens, otherwise the page flashes the default.
loadTheme();
loadRemoteView();
applyStaticText();

// Initialize the install entry before connecting: a failed WebSocket connect must not hide it.
applyVoiceText();
// The voice panel restores itself before the socket exists: it only reads page-side state.
loadVoiceOpen();
initInstall();
connect();

// Register Service Worker for PWA install support
if ('serviceWorker' in navigator) {
  navigator.serviceWorker.register('/sw.js').then(function(reg) {
    console.log('Service Worker registered:', reg.scope);
  }).catch(function(err) {
    console.log('Service Worker registration failed:', err);
  });
}
</script>
</body>
</html>";
        }
    }

    public class WebRemoteStatus
    {
        public bool Playing { get; set; }
        public string Mode { get; set; } = "Stopped";
        public string ModeText { get; set; } = "已停止";
        public WebRemoteChannel? Channel { get; set; }
        public double Volume { get; set; }
        public bool Muted { get; set; }
        public double Speed { get; set; } = 1.0;
        public WebRemoteProgram? CurrentProgram { get; set; }
        public WebRemoteTimeshift? Timeshift { get; set; }
        public WebRemoteReplay? Replay { get; set; }
        public bool TimeshiftEnabled { get; set; }
    }

    public class WebRemoteChannel
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>1-based channel number, assigned by the server so the page and the local
        /// channel-number overlay always agree.</summary>
        public int Number { get; set; }
        public string? Logo { get; set; }
        public string? CurrentProgram { get; set; }
        public string? CurrentTime { get; set; }
    }

    public class WebRemoteProgram
    {
        public string Name { get; set; } = "";
        public string Start { get; set; } = "";      // HH:mm
        public string End { get; set; } = "";        // HH:mm
        public string StartISO { get; set; } = "";   // yyyy-MM-ddTHH:mm:ss
        public string EndISO { get; set; } = "";     // yyyy-MM-ddTHH:mm:ss
        public string Date { get; set; } = "";       // MM-dd (显示日期)
        public bool IsCurrent { get; set; }
        /// <summary>True when this channel can replay the programme (catch-up source or timeshift url),
        /// so the page only offers the replay button where it can actually work.</summary>
        public bool CanReplay { get; set; }
        // 微标类型: "live"=正在播出 "replay"=回看 "reminder"=预约 "next"=下一节目
        public string? Badge { get; set; }
        public string? BadgeHtml { get; set; }
    }

    public class WebRemoteTimeshift
    {
        public bool Active { get; set; }
        public string? Cursor { get; set; }
        public string? Range { get; set; }
        // The seekable window in epoch milliseconds plus the play position as an offset from the window
        // start: the page draws its scrubber timeline from these numbers instead of parsing the labels.
        public long? FromMs { get; set; }
        public long? ToMs { get; set; }
        public double? PositionSec { get; set; }
    }

    public class WebRemoteReplay
    {
        public bool Active { get; set; }
        public double PositionSec { get; set; }
        public double DurationSec { get; set; }
        public string ProgramName { get; set; } = "";
    }

    public class WebRemoteChannelGroup
    {
        public string Name { get; set; } = "";
        public List<WebRemoteChannel> Channels { get; set; } = new();
        // Marks the synthetic favourites group so clients never match it by its localized name
        public bool IsFavorites { get; set; }
    }

    public class WebRemoteSource
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public bool IsSelected { get; set; }
    }

    public class WebRemoteReminder
    {
        public string Id { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public string ChannelName { get; set; } = "";
        public string ProgramTitle { get; set; } = "";
        public string StartAt { get; set; } = "";
        public string EndTime { get; set; } = "";
        public string Action { get; set; } = "";
        public bool Enabled { get; set; }
        public bool Completed { get; set; }
        public int? RecordDurationMin { get; set; }
    }

    public class WebRemoteRecording
    {
        public string Id { get; set; } = "";
        public string ChannelName { get; set; } = "";
        public string ProgramTitle { get; set; } = "";
        public string Type { get; set; } = "";
        public string Status { get; set; } = "";
        public string StatusLabel { get; set; } = "";
        public string ScheduledStart { get; set; } = "";
        public string ScheduledEnd { get; set; } = "";
        public string SizeLabel { get; set; } = "";
        public string? FilePath { get; set; }
    }
}
