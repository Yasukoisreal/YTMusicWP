using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace YTMusicWP.Services.ListenTogether
{
    public class ListenTogetherClient : IDisposable
    {
        public const string DefaultServerUrl = "wss://metroserverx.meowery.eu/ws";

        private MessageWebSocket _webSocket;
        private readonly ServerClock _serverClock = new ServerClock();
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _cts;

        private TaskCompletionSource<ServerCapabilities> _handshakeTcs;
        private string _sessionToken;
        private long _pingSequence;
        private int _reconnectAttempts;
        private int _reconnectDelayMs = 1000;
        private bool _isDisposed;
        private bool _isExplicitDisconnect;

        public ServerClock Clock => _serverClock;

        public bool IsConnected => _webSocket != null && _handshakeTcs != null && _handshakeTcs.Task.IsCompleted && !_handshakeTcs.Task.IsFaulted;

        public string ServerUrl { get; set; } = DefaultServerUrl;

        public event Action<ServerCapabilities> Connected;
        public event Action<string, bool> Disconnected; // reason, willRetry
        public event Action ClockReady;
        public event Action<string, byte[]> MessageReceived;

        public long? ServerNow() => _serverClock.Now();

        public long PositionAt(long position, long effectiveAtServerTime, bool isPlaying)
        {
            return _serverClock.PositionAt(position, effectiveAtServerTime, isPlaying);
        }

        public async Task ConnectAsync()
        {
            _isExplicitDisconnect = false;
            _reconnectAttempts = 0;
            _reconnectDelayMs = 1000;
            await StartConnectionAsync();
        }

        private async Task StartConnectionAsync()
        {
            CleanUpSocket();
            _cts = new CancellationTokenSource();
            _handshakeTcs = new TaskCompletionSource<ServerCapabilities>();

            try
            {
                _webSocket = new MessageWebSocket();
                _webSocket.Control.MessageType = SocketMessageType.Binary;
                _webSocket.SetRequestHeader("User-Agent", "com.metrolist.music");
                _webSocket.MessageReceived += OnWebSocketMessageReceived;
                _webSocket.Closed += OnWebSocketClosed;

                string url = string.IsNullOrWhiteSpace(ServerUrl) ? DefaultServerUrl : ServerUrl.Trim();
                Debug.WriteLine("[ListenTogetherClient] Connecting to " + url);

                await _webSocket.ConnectAsync(new Uri(url));
                _serverClock.Reset();

                // 1. Send client capabilities handshake immediately
                var clientCaps = new ClientCapabilities
                {
                    SupportsProtobuf = true,
                    SupportsCompression = true,
                    ClientVersion = "13.7.0"
                };
                byte[] capsPayload = ProtobufCodec.EncodeClientCapabilities(clientCaps);
                await SendRawAsync(MessageTypes.ClientCapabilities, capsPayload);

                // 2. Await server capabilities with 5-second timeout (fallback if server does not respond)
                var timeoutTask = Task.Delay(5000, _cts.Token);
                var completedTask = await Task.WhenAny(_handshakeTcs.Task, timeoutTask);
                ServerCapabilities serverCaps;
                if (completedTask == _handshakeTcs.Task)
                {
                    serverCaps = await _handshakeTcs.Task;
                    Debug.WriteLine("[ListenTogetherClient] Handshake complete! Server version: " + serverCaps.ServerVersion);
                }
                else
                {
                    Debug.WriteLine("[ListenTogetherClient] ServerCapabilities timeout or not sent, proceeding anyway");
                    serverCaps = new ServerCapabilities { SupportsProtobuf = true, ServerVersion = "unknown" };
                    _handshakeTcs.TrySetResult(serverCaps);
                }

                // 3. If resuming a session, send reconnect
                if (!string.IsNullOrEmpty(_sessionToken))
                {
                    Debug.WriteLine("[ListenTogetherClient] Resuming room with session token...");
                    await SendRawAsync(MessageTypes.Reconnect, ProtobufCodec.EncodeReconnect(_sessionToken));
                }

                _reconnectAttempts = 0;
                _reconnectDelayMs = 1000;
                Connected?.Invoke(serverCaps);

                // 4. Start Ping loop in background
                var ignored = RunPingLoopAsync(_cts.Token);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ListenTogetherClient] Connection error: " + ex.Message);
                ScheduleReconnect("Connection failed: " + ex.Message);
            }
        }

        private async Task RunPingLoopAsync(CancellationToken token)
        {
            int pingsSent = 0;
            try
            {
                while (!token.IsCancellationRequested && IsConnected)
                {
                    long seq = ++_pingSequence;
                    byte[] pingBytes = ProtobufCodec.EncodePing(_serverClock.ElapsedRealtime, seq);
                    bool ok = await SendRawAsync(MessageTypes.Ping, pingBytes);
                    if (!ok) break;

                    pingsSent++;
                    int delayMs = (pingsSent < 3) ? 1000 : 15000;
                    await Task.Delay(delayMs, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine("[ListenTogetherClient] Ping loop error: " + ex.Message);
            }
        }

        public async Task<bool> SendRawAsync(string msgType, byte[] payload)
        {
            if (_isDisposed || _webSocket == null) return false;
            bool acquired = false;
            try
            {
                await _sendLock.WaitAsync();
                acquired = true;
                if (_isDisposed || _webSocket == null) return false;
                byte[] envelopeBytes = ProtobufCodec.EncodeEnvelope(msgType, payload, false);
                using (var writer = new DataWriter(_webSocket.OutputStream))
                {
                    writer.WriteBytes(envelopeBytes);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ListenTogetherClient] SendRawAsync failed for " + msgType + ": " + ex.Message);
                return false;
            }
            finally
            {
                if (acquired && !_isDisposed)
                {
                    try { _sendLock.Release(); } catch (ObjectDisposedException) { }
                }
            }
        }

        private void OnWebSocketMessageReceived(MessageWebSocket sender, MessageWebSocketMessageReceivedEventArgs args)
        {
            try
            {
                using (var reader = args.GetDataReader())
                {
                    byte[] data = new byte[reader.UnconsumedBufferLength];
                    reader.ReadBytes(data);

                    var env = ProtobufCodec.DecodeEnvelope(data);
                    HandleEnvelope(env);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ListenTogetherClient] Frame decode error: " + ex.Message);
            }
        }

        private void HandleEnvelope(Envelope env)
        {
            if (env == null || string.IsNullOrEmpty(env.Type)) return;

            switch (env.Type)
            {
                case MessageTypes.ServerCapabilities:
                    var caps = ProtobufCodec.DecodeServerCapabilities(env.Payload);
                    _handshakeTcs?.TrySetResult(caps);
                    return;

                case MessageTypes.Pong:
                    var pong = ProtobufCodec.DecodePong(env.Payload);
                    bool isFirst = _serverClock.RecordPong(pong.ClientTime, pong.ServerReceiveTime, pong.ServerSendTime);
                    if (isFirst)
                    {
                        Debug.WriteLine("[ListenTogetherClient] Server clock calibrated");
                        ClockReady?.Invoke();
                    }
                    return;

                case MessageTypes.RoomCreated:
                    var rc = ProtobufCodec.DecodeRoomCreated(env.Payload);
                    _sessionToken = rc.SessionToken;
                    break;

                case MessageTypes.JoinApproved:
                    var ja = ProtobufCodec.DecodeJoinApproved(env.Payload);
                    _sessionToken = ja.SessionToken;
                    break;

                case MessageTypes.Kicked:
                    _sessionToken = null;
                    break;

                case MessageTypes.Error:
                    var err = ProtobufCodec.DecodeError(env.Payload);
                    Debug.WriteLine("[ListenTogetherClient] Server error: " + err.Code + " - " + err.Message);
                    if (err.Code == "unsupported_client")
                    {
                        _isExplicitDisconnect = true; // Non-recoverable
                    }
                    break;
            }

            MessageReceived?.Invoke(env.Type, env.Payload);
        }

        private void OnWebSocketClosed(IWebSocket sender, WebSocketClosedEventArgs args)
        {
            Debug.WriteLine("[ListenTogetherClient] WebSocket closed: " + args.Reason);
            if (!_isExplicitDisconnect)
            {
                ScheduleReconnect(args.Reason);
            }
            else
            {
                Disconnected?.Invoke(args.Reason, false);
            }
        }

        private CancellationTokenSource _reconnectCts;

        private void ScheduleReconnect(string reason)
        {
            if (_isExplicitDisconnect || _isDisposed)
            {
                Disconnected?.Invoke(reason, false);
                return;
            }

            if (_reconnectAttempts >= 5)
            {
                Debug.WriteLine("[ListenTogetherClient] Reconnection attempts exhausted");
                _sessionToken = null;
                Disconnected?.Invoke("Could not reconnect after 5 attempts", false);
                return;
            }

            _reconnectAttempts++;
            Disconnected?.Invoke(reason, true);

            CancelReconnectTimer();
            var reconnectCts = new CancellationTokenSource();
            _reconnectCts = reconnectCts;
            int delayMs = _reconnectDelayMs;
            _reconnectDelayMs = Math.Min(_reconnectDelayMs * 2, 30000);

            var ignored = RunReconnectAfterDelayAsync(delayMs, _reconnectAttempts, reconnectCts.Token);
        }

        private async Task RunReconnectAfterDelayAsync(int delayMs, int attempt, CancellationToken token)
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _isExplicitDisconnect || _isDisposed) return;
                Debug.WriteLine("[ListenTogetherClient] Reconnecting attempt " + attempt + "...");
                await StartConnectionAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine("[ListenTogetherClient] Reconnect attempt error: " + ex.Message);
            }
        }

        private void CancelReconnectTimer()
        {
            var oldReconnectCts = _reconnectCts;
            _reconnectCts = null;
            if (oldReconnectCts != null)
            {
                try { oldReconnectCts.Cancel(); } catch { }
                try { oldReconnectCts.Dispose(); } catch { }
            }
        }

        public void Disconnect()
        {
            _isExplicitDisconnect = true;
            _sessionToken = null;
            _reconnectAttempts = 0;
            CancelReconnectTimer();
            CleanUpSocket();
            Disconnected?.Invoke("Disconnected by user", false);
        }

        private void CleanUpSocket()
        {
            var oldCts = _cts;
            _cts = null;
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }
            var ws = _webSocket;
            _webSocket = null;
            if (ws != null)
            {
                try
                {
                    ws.MessageReceived -= OnWebSocketMessageReceived;
                    ws.Closed -= OnWebSocketClosed;
                    ws.Close(1000, "Closed");
                }
                catch { }
                try { ws.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Disconnect();
            try { _sendLock.Dispose(); } catch { }
        }
    }
}
