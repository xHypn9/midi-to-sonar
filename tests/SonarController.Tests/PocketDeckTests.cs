using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Windows.Threading;
using SonarController.Core;
using SonarMidiController.App.PocketDeck;

namespace SonarController.Tests;

public sealed class PocketDeckTests
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "SonarMidiControllerTests", Guid.NewGuid().ToString("N"));
    private readonly IPAddress _phone = IPAddress.Parse("127.0.0.2");
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private static int GetPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public async Task ToggleClosesBothListenersAndPreservesPhonePairing()
    {
        var port = GetPort();
        using var sonar = new SteelSeriesSonarController();
        PocketDeckServer NewServer() => new(sonar, () => null, _dispatcher, _path, _phone, 8, port);
        using var client = new HttpClient(new HttpClientHandler {UseProxy=false}) {Timeout=TimeSpan.FromSeconds(4)};
        client.DefaultRequestHeaders.Add("X-PocketDeck","1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        string session;
        using var socket=new ClientWebSocket();
        async Task<JsonElement> Read(string type)
        {
            while(true)
            {
                var bytes=new byte[65536];
                var r=await socket.ReceiveAsync(bytes,timeout.Token);
                var m=JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0,r.Count));
                if(m.GetProperty("type").GetString()==type)return m;
            }
        }
        await using(var server=NewServer())
        {
            await server.StartAsync();
            var editor = new Uri(server.EditorUrl);
            var secret=editor.Fragment.Split('=')[1].Split('&')[0];
            Assert.Contains("PocketDeck",await client.GetStringAsync(server.PhoneUrl));
            Assert.Contains("syncPhone",await client.GetStringAsync(server.PhoneUrl+"app.js"));
            using var denied=await client.PostAsJsonAsync(server.PhoneUrl+"phone",new{type="join",token=secret});
            Assert.Equal(HttpStatusCode.Unauthorized,denied.StatusCode);
            socket.Options.SetRequestHeader("Origin",editor.GetLeftPart(UriPartial.Authority));
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"),timeout.Token);
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new{token=secret}),WebSocketMessageType.Text,true,timeout.Token);
            await Read("ready");
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new{type="pair"}),WebSocketMessageType.Text,true,timeout.Token);
            var code=(await Read("qr")).GetProperty("pin").GetString();
            using var login=await client.PostAsJsonAsync(server.PhoneUrl+"phone",new{type="join",token=code});
            login.EnsureSuccessStatusCode();
            var config=await login.Content.ReadFromJsonAsync<JsonElement>();
            session=config.GetProperty("session").GetString()!;
            Assert.Equal(64,session.Length);
            Assert.DoesNotContain("notepad.exe", config.GetRawText());
            using var reused=await client.PostAsJsonAsync(server.PhoneUrl+"phone",new{type="join",token=code});
            Assert.Equal(HttpStatusCode.Unauthorized,reused.StatusCode);
        }
        foreach(var address in new[]{IPAddress.Loopback,_phone})
        {
            using var check=new TcpClient();
            await Assert.ThrowsAsync<SocketException>(()=>check.ConnectAsync(address,port));
        }
        await using(var restarted=NewServer())
        {
            await restarted.StartAsync();
            using var login=await client.PostAsJsonAsync(restarted.PhoneUrl+"phone",new{type="join",token=session});
            Assert.Equal(HttpStatusCode.OK,login.StatusCode);
        }
    }

    [Fact]
    public async Task OccupiedPortFailsWithoutTakingOverExistingListener()
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        using var sonar=new SteelSeriesSonarController();
        await using var server=new PocketDeckServer(sonar,()=>null,_dispatcher,_path,_phone,8,port);
        await Assert.ThrowsAnyAsync<IOException>(server.StartAsync);
        Assert.True(listener.Server.IsBound);
    }
}
