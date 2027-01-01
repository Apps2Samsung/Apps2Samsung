using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.Remote
{
    /// <summary>
    /// Drives a Samsung TV's remote-control channel (<c>samsung.remote.control</c>) — the same
    /// WebSocket API Samsung's own apps use, and a different channel from the SDB link the installer
    /// runs on: it needs no Developer Mode, only that the TV is on the network and awake (#544).
    /// <para>
    /// Pairing: the first connection makes the TV show an "allow this device?" prompt, and the accept
    /// hands back a token. Reconnecting with that token is silent, so the token must be persisted per
    /// TV — without it every launch prompts again. <see cref="TokenIssued"/> fires when the TV grants
    /// or renews one; the caller stores it and passes it to the next constructor.
    /// </para>
    /// <para>
    /// Transport: 2016-and-later sets take <c>wss://…:8002</c> (self-signed certificate, accepted for
    /// this host only) and are the ones that use tokens; older sets take plain <c>ws://…:8001</c>.
    /// <see cref="ProbeAsync"/> reads <c>/api/v2/</c> to tell which, so the caller doesn't guess.
    /// </para>
    /// One client owns one connection; it is not thread-safe by itself, so key presses are serialized
    /// through a gate. Any send failure drops the connection, and the next call reconnects.
    /// </summary>
    public sealed class SamsungRemoteClient : IAsyncDisposable
    {
        private const int SecurePort = 8002;
        private const int InsecurePort = 8001;

        private readonly string _ip;
        private readonly string _clientName;
        private readonly bool _secure;
        private readonly SemaphoreSlim _gate = new(1, 1);

        // Requests waiting for the TV to answer, keyed by the event name it will answer with (the
        // channel has no correlation id, so the event name is the correlation). One request per event
        // at a time: a second supersedes the first, which then completes with null.
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new();

        private ClientWebSocket? _socket;
        private CancellationTokenSource? _receiveCts;
        private TaskCompletionSource<bool>? _handshake;

        public SamsungRemoteClient(string tvIpAddress, string clientName = "Apps2Samsung", string? token = null, bool secure = true)
        {
            _ip = tvIpAddress;
            _clientName = clientName;
            _secure = secure;
            Token = token;
        }

        /// <summary>The pairing token, if the TV has granted one. Persist it and feed it back in.</summary>
        public string? Token { get; private set; }

        /// <summary>Raised when the TV grants or renews a token — persist the value.</summary>
        public event Action<string>? TokenIssued;

        /// <summary>
        /// Raised when the TV opens its own keyboard for a text field (<c>ms.remote.imeStart</c>). Comes
        /// in on the receive loop, not on the UI thread. Apps that draw their own keyboard (YouTube,
        /// Netflix) send no such event, so this is never the only way to know a field is open.
        /// </summary>
        public event Action? TextFieldOpened;

        /// <summary>
        /// Raised when the TV closes its own keyboard (<c>ms.remote.imeEnd</c>): the field that was being
        /// typed into is gone. Comes in on the receive loop, not on the UI thread.
        /// </summary>
        public event Action? TextFieldClosed;

        /// <summary>
        /// Raised with the text the TV says its field holds (<c>ms.remote.imeUpdate</c>). The TV's remote
        /// server has this event next to imeStart and imeEnd (read in the 2020 firmware); that its data
        /// is the text in base64 is how other clients of this channel read it, not something the
        /// firmware strings show, so a message that does not decode is ignored. Also comes back as the
        /// echo of text this client sent. Comes in on the receive loop, not on the UI thread.
        /// </summary>
        public event Action<string>? TextFieldChanged;

        /// <summary>True while a connection is open.</summary>
        public bool IsConnected => _socket?.State == WebSocketState.Open;

        /// <summary>
        /// Reads <c>/api/v2/</c> to see whether the host is a Samsung TV that speaks the remote channel,
        /// and on which transport. Never throws — an unreachable or non-Samsung host comes back
        /// <see cref="SamsungRemoteCapability.Supported"/> = false.
        /// </summary>
        public static async Task<SamsungRemoteCapability> ProbeAsync(string tvIpAddress, CancellationToken cancellationToken = default)
        {
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var json = await http.GetStringAsync($"http://{tvIpAddress}:{InsecurePort}/api/v2/", cancellationToken);

                // A router/NAS admin UI also answers on 8001 with markup — don't parse that as JSON.
                var trimmed = json.TrimStart();
                if (trimmed.Length == 0 || trimmed[0] != '{')
                    return SamsungRemoteCapability.Unsupported;

                var device = JsonNode.Parse(json)?["device"];
                if (device is null)
                    return SamsungRemoteCapability.Unsupported;

                // TokenAuthSupport ("true"/"false") marks the sets that want wss + a pairing token.
                var tokenAuth = device["TokenAuthSupport"]?.ToString();
                var powerState = device["PowerState"]?.ToString();
                var support = ParseIsSupport(device["isSupport"]);

                return new SamsungRemoteCapability
                {
                    Supported = true,
                    UsesToken = string.Equals(tokenAuth, "true", StringComparison.OrdinalIgnoreCase),
                    Name = device["name"]?.ToString() ?? string.Empty,
                    Model = device["modelName"]?.ToString() ?? string.Empty,
                    // "uuid:…", fixed for the life of the set. What the pairing token is filed
                    // under, so a new DHCP lease doesn't cost the user another prompt.
                    DeviceId = device["id"]?.ToString() ?? string.Empty,
                    // Absent on older sets; only "standby" is a definite "asleep".
                    IsAwake = !string.Equals(powerState, "standby", StringComparison.OrdinalIgnoreCase),
                    // Reported for wired sets too, despite the name. Worth caching: it is what a
                    // later Wake-on-LAN needs, and a sleeping TV won't tell us any more (#544).
                    MacAddress = device["wifiMac"]?.ToString() ?? string.Empty,
                    // EDEN is Smart Hub, launcher and store in one, and the one isSupport flag that
                    // has held up across sets: false on a hospitality HG43U800F, true on a consumer
                    // UE55RU7020 (#639). Nothing else in isSupport is read, deliberately —
                    // DMP_DRM_PLAYREADY and DMP_DRM_WIDEVINE both read false on a set that plays
                    // Netflix, so they say nothing about DRM.
                    HasAppStore = SupportFlag(support, "EDEN_available"),
                };
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[remote] probe of {tvIpAddress} failed: {ex.Message}");
                return SamsungRemoteCapability.Unsupported;
            }
        }

        /// <summary>
        /// Pulls the <c>isSupport</c> object out of the probe payload. It arrives as a JSON
        /// <i>string</i> whose content is itself a JSON object, so it takes two passes to read — and a
        /// set that gets it wrong (or omits it) simply reports nothing rather than failing the probe.
        /// </summary>
        private static JsonObject? ParseIsSupport(JsonNode? node)
        {
            if (node is null)
                return null;

            // Already an object on firmware that doesn't double-encode it.
            if (node is JsonObject direct)
                return direct;

            try
            {
                var inner = node.ToString();
                return string.IsNullOrWhiteSpace(inner) ? null : JsonNode.Parse(inner) as JsonObject;
            }
            catch (JsonException ex)
            {
                Trace.WriteLine($"[remote] isSupport did not parse: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reads one <c>isSupport</c> flag. The values are quoted ("true"/"false") on every set seen so
        /// far, so a straight bool read isn't enough. Null means the set didn't report the flag, which
        /// is not the same as the feature being off — only an explicit false is that.
        /// </summary>
        private static bool? SupportFlag(JsonObject? support, string name)
        {
            if (support is null || !support.TryGetPropertyValue(name, out var value) || value is null)
                return null;

            var text = value.ToString();
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                return false;

            return null;
        }

        /// <summary>
        /// Opens the channel, waiting for the TV's accept. On a first (unpaired) connection this is
        /// where the TV shows its prompt, so allow for the user walking to the TV — the caller decides
        /// how long via <paramref name="cancellationToken"/>. Returns false if the TV refused or never
        /// answered; the reason is traced.
        /// </summary>
        public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsConnected)
                    return true;

                await DropAsync().ConfigureAwait(false);

                var socket = new ClientWebSocket();
                // The TV serves a self-signed certificate on 8002. Accept it for this connection only:
                // the endpoint is a fixed LAN address the user picked, and the alternative is no remote
                // at all on every set built since 2016.
                socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;

                _handshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _socket = socket;

                await socket.ConnectAsync(BuildUri(), cancellationToken).ConfigureAwait(false);

                _receiveCts = new CancellationTokenSource();
                _ = ReceiveLoopAsync(socket, _receiveCts.Token);

                using var registration = cancellationToken.Register(() => _handshake?.TrySetResult(false));
                var accepted = await _handshake.Task.ConfigureAwait(false);
                if (!accepted)
                {
                    Trace.WriteLine($"[remote] {_ip} did not accept the connection (prompt declined, timed out, or unsupported).");
                    await DropAsync().ConfigureAwait(false);
                }

                return accepted;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[remote] connect to {_ip} failed: {ex.Message}");
                await DropAsync().ConfigureAwait(false);
                return false;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Wakes a TV that answers <c>/api/v2/</c> but reports standby, by pressing power on the remote
        /// channel. Such a set keeps 8002 open yet never sends the accept message
        /// <see cref="ConnectAsync"/> waits for, so the key goes out on a bare connection (silently, so
        /// only with a stored token) and the socket stays open while the set comes up. Returns true once
        /// the set reports awake; false if it didn't within <paramref name="timeout"/>.
        /// </summary>
        public async Task<bool> PowerOnFromStandbyAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);

            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                // A set in standby answers the key with "No Authorized" unless the handshake says
                // "Connection: Upgrade,Keep-Alive" (what .NET Framework sends); a bare "Upgrade" is refused.
                socket.Options.SetRequestHeader("Connection", "Upgrade,Keep-Alive");
                await socket.ConnectAsync(BuildUri(), cts.Token).ConfigureAwait(false);

                var key = new JsonObject
                {
                    ["method"] = "ms.remote.control",
                    ["params"] = new JsonObject
                    {
                        ["Cmd"] = "Click",
                        ["DataOfCmd"] = SamsungRemoteKeys.Power,
                        ["Option"] = "false",
                        ["TypeOfRemote"] = "SendRemoteKey",
                    },
                };
                await socket.SendAsync(Encoding.UTF8.GetBytes(key.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, cts.Token)
                    .ConfigureAwait(false);

                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cts.Token).ConfigureAwait(false);
                    var capability = await ProbeAsync(_ip, cts.Token).ConfigureAwait(false);
                    if (capability.Supported && capability.IsAwake)
                        return true;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Trace.WriteLine($"[remote] {_ip} did not wake from the power key within {timeout.TotalSeconds:0}s.");
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Trace.WriteLine($"[remote] power key to {_ip} failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Sends one key press (see <see cref="SamsungRemoteKeys"/>). Reconnects first if the channel
        /// has dropped. Returns false when the press could not be delivered.
        /// </summary>
        public Task<bool> SendKeyAsync(string key, CancellationToken cancellationToken = default) =>
            SendRemoteKeyAsync(key, "Click", cancellationToken);

        /// <summary>
        /// Holds a key down without releasing it — the press half of a Click. Paired with
        /// <see cref="SendKeyReleaseAsync"/> it reproduces a held button, which is what a service-menu
        /// combo needs when a set only reacts to a key being held rather than tapped. A set that is
        /// left holding a key keeps repeating it, so every press must get its release.
        /// </summary>
        public Task<bool> SendKeyPressAsync(string key, CancellationToken cancellationToken = default) =>
            SendRemoteKeyAsync(key, "Press", cancellationToken);

        /// <summary>Releases a key held by <see cref="SendKeyPressAsync"/>.</summary>
        public Task<bool> SendKeyReleaseAsync(string key, CancellationToken cancellationToken = default) =>
            SendRemoteKeyAsync(key, "Release", cancellationToken);

        private Task<bool> SendRemoteKeyAsync(string key, string command, CancellationToken cancellationToken) =>
            SendAsync(new JsonObject
            {
                ["method"] = "ms.remote.control",
                ["params"] = new JsonObject
                {
                    ["Cmd"] = command,
                    ["DataOfCmd"] = key,
                    ["Option"] = "false",
                    ["TypeOfRemote"] = "SendRemoteKey",
                },
            }, $"key {key} ({command})", cancellationToken);

        /// <summary>
        /// Sends one of the channel's <c>ms.channel.emit</c> messages to the TV's host process — the
        /// second half of the channel, next to the key presses: app launches and the installed-app
        /// query travel this way (see <see cref="SamsungRemoteApps"/>). Reports delivery only; use
        /// <see cref="RequestAsync"/> when the TV answers with an event worth reading.
        /// </summary>
        public Task<bool> EmitAsync(string eventName, JsonObject? data = null, CancellationToken cancellationToken = default)
        {
            var parameters = new JsonObject
            {
                ["event"] = eventName,
                ["to"] = "host",
            };
            if (data is not null)
                parameters["data"] = data;

            return SendAsync(new JsonObject
            {
                ["method"] = "ms.channel.emit",
                ["params"] = parameters,
            }, $"emit {eventName}", cancellationToken);
        }

        /// <summary>
        /// Emits <paramref name="eventName"/> and waits for the TV to answer with an event of the same
        /// name, returning the whole message. Null when the send failed, the wait ran out, or the
        /// connection dropped — sets differ in what they implement, and a set that doesn't know an
        /// event simply never answers rather than saying so.
        /// </summary>
        public async Task<JsonNode?> RequestAsync(string eventName, JsonObject? data, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            // Connect before registering: a reconnect from inside the send would tear the socket down
            // first, and tearing it down is what fails every request waiting on it.
            if (!IsConnected && !await ConnectAsync(cancellationToken).ConfigureAwait(false))
                return null;

            var pending = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            // A second request for the same event supersedes the first rather than both waiting on one
            // answer, which only one of them could ever receive.
            if (_pending.TryRemove(eventName, out var superseded))
                superseded.TrySetResult(null);
            _pending[eventName] = pending;

            try
            {
                if (!await EmitAsync(eventName, data, cancellationToken).ConfigureAwait(false))
                    return null;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);
                using var registration = timeoutCts.Token.Register(() => pending.TrySetResult(null));
                return await pending.Task.ConfigureAwait(false);
            }
            finally
            {
                // Only remove our own registration: a superseding request may already own the slot.
                if (_pending.TryGetValue(eventName, out var current) && ReferenceEquals(current, pending))
                    _pending.TryRemove(eventName, out _);
            }
        }

        /// <summary>
        /// Types text into whatever field the TV has focused — the phone keyboard standing in for the
        /// on-screen one. Not every set implements it; a set that doesn't simply ignores the message,
        /// which is why this reports delivery, not that the text arrived.
        /// </summary>
        public Task<bool> SendTextAsync(string text, CancellationToken cancellationToken = default) =>
            SendAsync(new JsonObject
            {
                ["method"] = "ms.remote.control",
                ["params"] = new JsonObject
                {
                    ["Cmd"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
                    ["DataOfCmd"] = "base64",
                    ["TypeOfRemote"] = "SendInputString",
                },
            }, "text input", cancellationToken);

        /// <summary>
        /// Sends a prepared run of key codes in order, on the one connection, spaced by
        /// <paramref name="gap"/>. This is the transport behind <see cref="SamsungRemoteKeyboard"/>:
        /// app keyboards are navigated with dozens of quick arrow presses, and a TV that is sent them
        /// back to back drops some, so a small gap is part of the protocol rather than politeness.
        /// Stops at the first press that could not be delivered. Returns whether every press went out.
        /// </summary>
        public async Task<bool> SendKeysAsync(
            IReadOnlyList<string> keys,
            TimeSpan? gap = null,
            CancellationToken cancellationToken = default)
        {
            var pace = gap ?? TimeSpan.FromMilliseconds(120);
            foreach (var key in keys)
            {
                if (!await SendKeyAsync(key, cancellationToken).ConfigureAwait(false))
                    return false;

                if (pace > TimeSpan.Zero)
                    await Task.Delay(pace, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        private async Task<bool> SendAsync(JsonObject payload, string what, CancellationToken cancellationToken)
        {
            if (!IsConnected && !await ConnectAsync(cancellationToken).ConfigureAwait(false))
                return false;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var socket = _socket;
                if (socket is null || socket.State != WebSocketState.Open)
                    return false;

                var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                // A TV that went to standby, or a Wi-Fi blip: drop the socket so the next press
                // reconnects (silently, since we hold the token) instead of failing forever.
                Trace.WriteLine($"[remote] {_ip} send of {what} failed: {ex.Message}");
                await DropAsync().ConfigureAwait(false);
                return false;
            }
            finally
            {
                _gate.Release();
            }
        }

        // Reads the channel: the accept/deny reply that completes the handshake, the token that comes
        // with it, and anything else the TV volunteers (traced, so a rejection is visible in the log).
        private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            var buffer = new byte[8192];
            try
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    var received = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                        break;

                    var message = Encoding.UTF8.GetString(buffer, 0, received.Count);
                    HandleMessage(message);
                }
            }
            catch (OperationCanceledException) { /* disconnecting */ }
            catch (Exception ex)
            {
                Trace.WriteLine($"[remote] {_ip} receive loop ended: {ex.Message}");
            }
            finally
            {
                // Never leave a caller waiting on a handshake that can no longer arrive.
                _handshake?.TrySetResult(false);
            }
        }

        internal void HandleMessage(string message)
        {
            try
            {
                var node = JsonNode.Parse(message);
                var eventName = node?["event"]?.ToString();

                // An answer someone is waiting on (installed-app list, app status). Still traced below,
                // so the raw reply stays visible in the log.
                if (eventName is not null && _pending.TryRemove(eventName, out var pending))
                    pending.TrySetResult(node);

                switch (eventName)
                {
                    case "ms.channel.connect":
                        // The token is only present on token-auth sets, and is renewed from time to time.
                        var token = node?["data"]?["token"]?.ToString();
                        if (!string.IsNullOrEmpty(token) && token != Token)
                        {
                            Token = token;
                            TokenIssued?.Invoke(token);
                        }
                        _handshake?.TrySetResult(true);
                        break;

                    case "ms.channel.unauthorized":
                        Trace.WriteLine($"[remote] {_ip} refused this device (prompt denied).");
                        _handshake?.TrySetResult(false);
                        break;

                    case "ms.channel.timeOut":
                        Trace.WriteLine($"[remote] {_ip} timed out waiting for the on-screen prompt.");
                        _handshake?.TrySetResult(false);
                        break;

                    // The TV's own keyboard opening and closing. Only the event name is read: what else
                    // these messages carry is not relied on, and it is not traced, since it may hold the
                    // text of the field.
                    case "ms.remote.imeStart":
                        Trace.WriteLine($"[remote] {_ip} opened its keyboard.");
                        Raise(TextFieldOpened);
                        break;

                    case "ms.remote.imeEnd":
                        Trace.WriteLine($"[remote] {_ip} closed its keyboard.");
                        Raise(TextFieldClosed);
                        break;

                    // The text of the TV's field. Its length is traced, never the text.
                    case "ms.remote.imeUpdate":
                        if (TryReadFieldText(node?["data"], out var fieldText))
                        {
                            Trace.WriteLine($"[remote] {_ip} says its field holds {fieldText.Length} characters.");
                            var changed = TextFieldChanged;
                            Raise(changed is null ? null : () => changed(fieldText));
                        }
                        else
                        {
                            Trace.WriteLine($"[remote] {_ip} sent a field update that is not base64 text.");
                        }
                        break;

                    default:
                        Trace.WriteLine($"[remote] {_ip} → {message}");
                        break;
                }
            }
            catch (JsonException)
            {
                Trace.WriteLine($"[remote] {_ip} sent a non-JSON message: {message}");
            }
        }

        // The data of ms.remote.imeUpdate: the field's text as base64 of UTF-8. Anything else (no string,
        // not base64, bytes that are not UTF-8) is no text.
        internal static bool TryReadFieldText(JsonNode? data, out string text)
        {
            text = string.Empty;
            if (data is not JsonValue value || !value.TryGetValue<string>(out var encoded))
                return false;

            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Convert.FromBase64String(encoded));
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // A listener that throws must not end the receive loop, which is what would happen if its
        // exception left HandleMessage.
        private void Raise(Action? handler)
        {
            try
            {
                handler?.Invoke();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[remote] {_ip} keyboard event listener failed: {ex.Message}");
            }
        }

        private Uri BuildUri()
        {
            // The name shows up in the TV's device list and on the pairing prompt, base64 as the API
            // requires. The token, when we have one, is what makes the reconnect silent.
            var name = Convert.ToBase64String(Encoding.UTF8.GetBytes(_clientName));
            var scheme = _secure ? "wss" : "ws";
            var port = _secure ? SecurePort : InsecurePort;
            var uri = $"{scheme}://{_ip}:{port}/api/v2/channels/samsung.remote.control?name={name}";

            if (!string.IsNullOrEmpty(Token))
                uri += $"&token={Token}";

            return new Uri(uri);
        }

        /// <summary>Closes the channel. The TV keeps the pairing, so reconnecting stays silent.</summary>
        public async Task DisconnectAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try { await DropAsync().ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private async Task DropAsync()
        {
            // The answers these were waiting for can no longer arrive on this socket.
            foreach (var eventName in _pending.Keys)
            {
                if (_pending.TryRemove(eventName, out var pending))
                    pending.TrySetResult(null);
            }

            var socket = _socket;
            var cts = _receiveCts;
            _socket = null;
            _receiveCts = null;

            if (cts is not null)
            {
                try { cts.Cancel(); } catch { /* already done */ }
                cts.Dispose();
            }

            if (socket is not null)
            {
                try
                {
                    if (socket.State == WebSocketState.Open)
                    {
                        using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", closeTimeout.Token)
                            .ConfigureAwait(false);
                    }
                }
                catch { /* the TV may already be gone */ }
                socket.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await DisconnectAsync().ConfigureAwait(false);
            _gate.Dispose();
        }
    }

    /// <summary>What <see cref="SamsungRemoteClient.ProbeAsync"/> found out about a host.</summary>
    public sealed class SamsungRemoteCapability
    {
        public static SamsungRemoteCapability Unsupported => new();

        /// <summary>The host answered the Samsung TV API, so the remote channel should work.</summary>
        public bool Supported { get; init; }

        /// <summary>Set uses the token flow (2016+) — connect over wss and expect a pairing prompt.</summary>
        public bool UsesToken { get; init; }

        /// <summary>Reported friendly name, e.g. "[TV] Living Room".</summary>
        public string Name { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        /// <summary>
        /// The set's own id from the probe (<c>uuid:…</c>). Stable across reboots and address
        /// changes, unlike the IP the user picked it by. Empty when the set didn't report one.
        /// </summary>
        public string DeviceId { get; init; } = string.Empty;

        /// <summary>False when the TV reported standby — keys won't reach it until it is woken.</summary>
        public bool IsAwake { get; init; } = true;

        /// <summary>The TV's MAC, for <see cref="SamsungRemoteWake"/>. Only readable while awake.</summary>
        public string MacAddress { get; init; } = string.Empty;

        /// <summary>
        /// Whether the set has EDEN — Samsung's Smart Hub framework, launcher and app store in one —
        /// from the probe's <c>isSupport.EDEN_available</c>. Null when the set didn't report the flag:
        /// that is "we don't know", not "there is no store", so only an explicit false is worth
        /// telling the user about.
        /// </summary>
        public bool? HasAppStore { get; init; }

        /// <summary>
        /// A hospitality set — hotel, hospital or care-home firmware, with no Smart Hub and no app
        /// store, which is why store apps on one neither install nor launch (#639). True when the
        /// probe says EDEN is absent, or when the model number carries Samsung's <c>HG</c>
        /// hospitality prefix (e.g. <c>HG43U800FAULXL</c>) — the flag alone would miss a set that
        /// doesn't report isSupport at all.
        /// </summary>
        public bool IsHospitality =>
            HasAppStore == false || Model.StartsWith("HG", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// An ordinary consumer set: the probe says Smart Hub (EDEN) is present and the model is not
        /// an <c>HG</c>. On one of these the toolbox's hospitality tools (the hidden system apps, the
        /// hotel-menu combinations) mostly open nothing, which is expected rather than a fault, and
        /// the app-status endpoint is trustworthy enough that a 404 means "not on this TV". False
        /// when the set didn't report the flag: unknown is not consumer.
        /// </summary>
        public bool IsConsumer =>
            HasAppStore == true && !Model.StartsWith("HG", StringComparison.OrdinalIgnoreCase);
    }
}
