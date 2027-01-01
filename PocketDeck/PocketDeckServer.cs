using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SonarController.Core;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QRCoder;
using Forms = System.Windows.Forms;

namespace SonarMidiController.App.PocketDeck;

internal sealed class PocketDeckServer : IAsyncDisposable
{
    private readonly int port;
    private readonly WebApplication app;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dispatcher ui;
    private readonly DeckActions actions;
    private readonly string directory;
    private readonly string lan;
    private readonly System.Net.IPNetwork network;
    private Task? ticker;
    public event Action? StopRequested;
    public string PhoneUrl => $"http://{lan}:{port}/";
    public string EditorUrl => $"http://{Admin}:{port}/?editor=2#admin={adminKey}" + (!File.Exists(TrustFile) ? "&show=qr" : "");

    public static (IPAddress address, int prefix) HomeNetwork()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
        {
            var info = adapter.GetIPProperties();
            if (!info.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var item in info.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                var bytes = item.Address.GetAddressBytes();
                if (bytes[0] == 10 || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                    return (item.Address, item.PrefixLength);
            }
        }
        throw new InvalidOperationException("Nessuna rete locale IPv4 disponibile.");
    }

    public PocketDeckServer(ISonarController sonar, Func<SonarSnapshot?> snapshot, Dispatcher dispatcher,
        string dataDirectory, IPAddress address, int prefix, int port = 48731)
    {
        this.port = port;
        directory = dataDirectory;
        ui = dispatcher;
        lan = address.ToString();
        var bytes = address.GetAddressBytes();
        for (int i = prefix; i < 32; i++) bytes[i / 8] &= (byte)~(128 >> (i % 8));
        network = new System.Net.IPNetwork(new IPAddress(bytes), prefix);
        layout = Layout.Load(directory);
        if (File.Exists(TrustFile)) devices.UnionWith(JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(TrustFile)) ?? []);
        actions = new DeckActions(sonar, snapshot, lifetime.Token);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ApplicationName = typeof(PocketDeckServer).Assembly.GetName().Name, ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 2048;
            k.Limits.MaxConcurrentConnections = 60;
            k.Limits.MaxConcurrentUpgradedConnections = 16;
            k.Listen(IPAddress.Loopback, port);
            k.Listen(address, port);
        });
        app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        app.Run(Serve);
    }

    public async Task StartAsync()
    {
        await app.StartAsync(lifetime.Token).ConfigureAwait(false);
        ticker = Task.Run(Tick);
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        foreach (var p in peers.Keys) p.Socket.Abort();
        try
        {
            await app.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (ticker != null) await ticker.ConfigureAwait(false);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            lifetime.Dispose();
            connections.Dispose();
        }
    }

    const string Admin = "127.0.0.1";
    static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly string adminKey = Token();
    readonly object sync = new();
    readonly HashSet<string> devices = new();
    string TrustFile => Path.Combine(directory, "trusted.json");
    static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    string code = "";
    int attempts;
    void Remember(string token)
    {
        var hash = Digest(token);
        File.WriteAllBytes(TrustFile + ".tmp", JsonSerializer.SerializeToUtf8Bytes(devices.Append(hash)));
        File.Move(TrustFile + ".tmp", TrustFile, true);
        devices.Add(hash);
    }
    void EndPair() { pair = ""; code = ""; attempts = 0; }

    readonly ConcurrentDictionary<Peer, byte> peers = new();
    readonly SemaphoreSlim connections = new(16);
    string pair = "";
    DateTime until;
    Layout layout;
    int rev = 1;
    readonly Dictionary<string, (string name, string mime)> files = new()
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
        ["/icons.js"] = ("icons.js", "text/javascript; charset=utf-8"),
        ["/style.css"] = ("style.css", "text/css")
    };
    async Task Serve(HttpContext ctx)
    {
        if (lifetime.IsCancellationRequested) { ctx.Response.StatusCode = 503; return; }
        var req = ctx.Request; var res = ctx.Response;
        var local = ctx.Connection.LocalIpAddress?.ToString();
        var remote = ctx.Connection.RemoteIpAddress?.ToString();
        bool admin = local == Admin && remote == Admin;
        if (req.Host.Value != $"{local}:{port}" || (req.Method != "GET" && !(req.Method == "POST" && req.Path == "/phone" && !admin)) || (!admin && (local != lan || !network.Contains(ctx.Connection.RemoteIpAddress!))))
        {
            res.StatusCode = 403; return;
        }
        res.Headers.CacheControl = "no-store";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Content-Security-Policy"] = $"default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; connect-src 'self' ws://{local}:{port}";
        if (req.Path == "/phone" && req.Method == "POST")
        {
            if (req.Headers["X-PocketDeck"] != "1" || !req.HasJsonContentType() ||
               (req.Headers.Origin.Count > 0 && req.Headers.Origin != $"http://{local}:{port}"))
            {
                res.StatusCode = 403; return;
            }
            try
            {
                var body = await req.ReadFromJsonAsync<JsonElement>(cancellationToken: ctx.RequestAborted);
                await Phone(ctx, body);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or IndexOutOfRangeException or BadHttpRequestException)
            {
                if (!res.HasStarted) res.StatusCode = 400;
            }
            return;
        }
        if (req.Path == "/ws")
        {
            if (!admin || !ctx.WebSockets.IsWebSocketRequest || req.Headers.Origin != $"http://{local}:{port}" || !connections.Wait(0)) { res.StatusCode = 403; return; }
            try
            {
                using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
                using var abort = lifetime.Token.Register(socket.Abort);
                await Handle(new Peer(socket));
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or JsonException or InvalidOperationException or KeyNotFoundException) { }
            finally { connections.Release(); }
            return;
        }
        if (!files.TryGetValue(req.Path.Value!, out var f)) { res.StatusCode = 404; return; }
        res.ContentType = f.mime;
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PocketDeck.Web." + f.name)!;
        await stream.CopyToAsync(res.Body);
    }
    readonly Dictionary<string, long> activePhones = new();
    readonly Dictionary<string, long> lastPress = new();
    volatile object? telemetry;
    readonly string epoch = Token()[..12];
    // Only accept one-time codes on an explicit association request.
    string? Authorize(string key, bool allowPair)
    {
        if (key.Length == 64 && devices.Contains(Digest(key))) return key;
        if (!allowPair || pair == "" || DateTime.UtcNow >= until) return null;
        if (key == pair || (attempts > 0 && key == code))
        {
            var issued = Token(); Remember(issued); EndPair(); return issued;
        }
        if (key.Length == 8 && attempts > 0) attempts--;
        return null;
    }
    async Task Phone(HttpContext ctx, JsonElement body)
    {
        var type = body.GetProperty("type").GetString();
        var key = body.GetProperty("token").GetString() ?? "";
        string? session; bool joined = false; object? config = null;
        lock (sync)
        {
            session = Authorize(key, type == "join");
            if (session != null)
            {
                string id = Digest(session);
                if (type == "sync" && body.TryGetProperty("visible", out var seen) && seen.ValueKind == JsonValueKind.True)
                {
                    joined = !activePhones.ContainsKey(id);
                    activePhones[id] = Environment.TickCount64;
                }
                if (type == "join" || type == "sync")
                {
                    if (type == "join" || body.GetProperty("rev").GetInt32() != rev || body.GetProperty("epoch").GetString() != epoch)
                        config = Data(false);
                }
                else if (type == "press" || type == "mix")
                {
                    long now = Environment.TickCount64;
                    string action = id + type;
                    if (lastPress.TryGetValue(action, out var last) && now - last < (type == "press" ? 110 : 15))
                    {
                        ctx.Response.StatusCode = 429; return;
                    }
                    lastPress[action] = now;
                }
            }
        }
        if (session == null) { ctx.Response.StatusCode = 401; return; }
        if (joined) _ = Counts();
        if (type is "join" or "sync")
        {
            await ctx.Response.WriteAsJsonAsync(new { session = type == "join" ? session : null, epoch, config, live = telemetry });
            return;
        }
        try
        {
            if (body.GetProperty("epoch").GetString() != epoch) { ctx.Response.StatusCode = 409; return; }
            if (type == "press")
            {
                KeyTile tile;
                lock (sync)
                {
                    if (body.GetProperty("rev").GetInt32() != rev) { ctx.Response.StatusCode = 409; return; }
                    tile = layout.Pages[body.GetProperty("page").GetInt32()].Keys[body.GetProperty("key").GetInt32()];
                }
                await actions.Execute(tile);
                await ctx.Response.WriteAsJsonAsync(new { type = "done", text = tile.Label });
            }
            else if (type == "mix")
            {
                var channel = body.GetProperty("channel").GetString() ?? "";
                int? level = body.TryGetProperty("level", out var l) ? l.GetInt32() : null;
                bool? mute = body.TryGetProperty("mute", out var m) ? m.GetBoolean() : null;
                await actions.Mix(channel, level, mute);
                var update = new { type = "mixed", channel, level, mute };
                await Broadcast(update);
                await ctx.Response.WriteAsJsonAsync(update);
            }
            else ctx.Response.StatusCode = 400;
        }
        catch (Exception) { if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 503; }
    }
    void Revoke()
    {
        lock (sync) { File.Delete(TrustFile); devices.Clear(); activePhones.Clear(); lastPress.Clear(); EndPair(); }
        _ = Broadcast(new { type = "revoked" });
    }
    object Data(bool admin)
    {
        lock (sync) return new { type = "layout", rev, layout = admin ? (object)layout : new { layout.Columns, layout.Rows, pages = layout.Pages.Select(p => new { p.Name, keys = p.Keys.Select(k => k.Public()) }) } };
    }
    async Task Handle(Peer p)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); timeout.CancelAfter(6000);
        var auth = await p.Read(1024, timeout.Token);
        var key = auth.GetProperty("token").GetString() ?? "";
        // Only the loopback editor uses WebSockets. Phones use authenticated HTTP requests.
        bool accepted = key == adminKey;
        if (accepted) peers.TryAdd(p, 0);
        if (!accepted) { await p.Send(new { type = "denied" }); return; }
        try
        {
            await p.Send(new { type = "ready", admin = true, lan });
            await p.Send(Data(true)); await Counts();
            while (p.Socket.State == WebSocketState.Open)
            {
                var m = await p.Read(5_200_000, lifetime.Token);
                var type = m.GetProperty("type").GetString();
                try
                {
                    if (type == "dismiss") { lock (sync) EndPair(); continue; }
                    if (type == "mix")
                    {
                        string name = m.GetProperty("channel").GetString() ?? "";
                        int? level = m.TryGetProperty("level", out var l) ? l.GetInt32() : null;
                        bool? mute = m.TryGetProperty("mute", out var flag) ? flag.GetBoolean() : null;
                        await actions.Mix(name, level, mute);
                        await Broadcast(new { type = "mixed", channel = name, level, mute });
                        await Task.Delay(30);
                    }
                    else if (type == "press")
                    {
                        var now = Environment.TickCount64;
                        if (now - p.Last < 120) continue; p.Last = now;
                        KeyTile tile;
                        lock (sync)
                        {
                            if (m.GetProperty("rev").GetInt32() != rev) throw new Exception("Griglia cambiata");
                            tile = layout.Pages[m.GetProperty("page").GetInt32()].Keys[m.GetProperty("key").GetInt32()];
                        }
                        await actions.Execute(tile);
                        await p.Send(new { type = "done", text = tile.Label });
                    }
                    else switch (type)
                        {
                            case "save":
                                var updated = m.GetProperty("layout").Deserialize<Layout>(Layout.Json)!;
                                lock (sync)
                                {
                                    if (m.GetProperty("rev").GetInt32() != rev) throw new Exception("Ricarica prima di salvare");
                                    updated.Save(directory);
                                    layout = updated; rev++;
                                }
                                foreach (var client in peers.Keys) await client.Send(Data(true));
                                await p.Send(new { type = "saved" }); break;
                            case "pair":

                                string link, pin;
                                lock (sync) { pair = Token(); pin = code = RandomNumberGenerator.GetInt32(100000000).ToString("D8"); attempts = 5; until = DateTime.UtcNow.AddMinutes(3); link = $"http://{lan}:{port}/#pair={pair}"; }
                                using (var data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.M))
                                using (var qr = new PngByteQRCode(data))
                                    await p.Send(new { type = "qr", img = Convert.ToBase64String(qr.GetGraphic(7)), link, pin });
                                break;
                            case "revoke": Revoke(); break;
                            case "browse":
                                var picker = ui.InvokeAsync<string?>(() => { using var d = new Forms.OpenFileDialog { Title = "Seleziona programma o file", RestoreDirectory = true }; return d.ShowDialog() == Forms.DialogResult.OK ? d.FileName : null; });

                                if (await picker.Task.WaitAsync(lifetime.Token) is string path) await p.Send(new { type = "file", path });
                                break;
                            case "exit": StopRequested?.Invoke(); return;
                        }
                }
                catch (Exception ex) { await p.Send(new { type = "error", text = ex.Message }); }
            }
        }
        finally { peers.TryRemove(p, out _); await Counts(); }
    }
    Task Counts()
    {
        int n;
        lock (sync) n = activePhones.Count;
        return Broadcast(new { type = "count", n });
    }
    Task Broadcast(object obj) => Task.WhenAll(peers.Keys.Select(p => p.Send(obj)));
    async Task Tick()
    {
        while (!lifetime.IsCancellationRequested)
        {
            try { await Task.Delay(650, lifetime.Token); } catch (OperationCanceledException) { break; }
            bool expired = false, idle;
            lock (sync)
            {
                foreach (var id in activePhones.Where(e => Environment.TickCount64 - e.Value > 7000).Select(e => e.Key).ToArray())
                {
                    activePhones.Remove(id); expired = true;
                }
                idle = activePhones.Count == 0;
            }
            if (expired) await Counts();
            if (peers.IsEmpty && idle) { telemetry = null; continue; }
            try { telemetry = await actions.Read(layout); await Broadcast(telemetry); } catch { }
        }
    }
}
sealed class Peer(WebSocket socket)
{
    public readonly WebSocket Socket = socket;
    public long Last = -1000;
    readonly SemaphoreSlim gate = new(1);
    public async Task Send(object data)
    {
        await gate.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(4000);
            if (Socket.State == WebSocketState.Open) await Socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(data, Layout.Json), WebSocketMessageType.Text, true, cts.Token);
        }
        catch { Socket.Abort(); }
        finally { gate.Release(); }
    }
    public async Task<JsonElement> Read(int max, CancellationToken token)
    {
        using var mem = new MemoryStream();
        byte[] buf = new byte[8192];
        while (true)
        {
            var r = await Socket.ReceiveAsync(buf, token);
            if (r.MessageType != WebSocketMessageType.Text || mem.Length + r.Count > max) throw new IOException();
            mem.Write(buf, 0, r.Count);
            if (r.EndOfMessage) return JsonSerializer.Deserialize<JsonElement>(mem.ToArray());
        }
    }
}
