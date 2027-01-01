using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SonarController.Core;
using SonarMidiController.App.Services;

namespace SonarMidiController.App.PocketDeck;

record KeyTile(string Label, string Icon, string Color, string Kind, string Value = "", string Image = "")
{
    public object Public() => new { Label, Icon, Color, Kind, Value = Kind.StartsWith("sonar") || Kind == "page" ? Value : "", Image };
    public void Validate(int pages)
    {
        if (Label.Length > 36 || Icon.Length > 48 || !System.Text.RegularExpressions.Regex.IsMatch(Color, "^#[0-9a-fA-F]{6}$")
        || Image.Length > 100000 || Image != "" && !Image.StartsWith("data:image/png;base64,")) throw new Exception("Immagine o colore non valido");
        bool ok = Kind switch
        {
            "none" or "play" or "next" or "prev" or "up" or "down" or "mute" or "mouse" or "headset" or "mixer" => true,
            "sonarMute" or "sonarUp" or "sonarDown" => Enum.GetNames<SonarChannel>().Contains(Value),
            "page" => int.TryParse(Value, out int n) && n >= 0 && n < pages,
            "open" => Path.IsPathFullyQualified(Value) && !Value.StartsWith(@"\\") && (File.Exists(Value) || Directory.Exists(Value)),
            "web" => Uri.TryCreate(Value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http",
            "keys" => Value.Length is > 0 and < 400 && Value.Split(';').Length <= 16 && Value.Split(';').All(c => c.Split('+').Length <= 6 && c.Split('+').All(s => int.TryParse(s, out int k) && k is >= 8 and <= 254)),
            _ => false
        };
        if (!ok) throw new Exception($"Controlla l'azione di «{Label}»");
    }
}
record Page(string Name, KeyTile[] Keys);
record Layout(int Columns, int Rows, Page[] Pages)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Layout Load(string directory)
    {
        Directory.CreateDirectory(directory);
        string fileName = Path.Combine(directory, "layout.json");
        if (File.Exists(fileName))
        {
            var saved = JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(fileName), Json)!;
            var old = Array.FindIndex(saved.Pages, p => p.Name == "Mixer Sonar" && p.Keys.All(k => k.Kind is "sonarUp" or "sonarDown" or "sonarMute" or "none"));
            if (old < 0 || saved.Pages.Length == 1) return saved;
            var remaining = saved.Pages.Where((_, i) => i != old).ToArray();
            foreach (var page in remaining)
                for (int i = 0; i < page.Keys.Length; i++)
                {
                    var k = page.Keys[i];
                    if (k.Kind == "page" && int.TryParse(k.Value, out int dest))
                        page.Keys[i] = dest == old ? k with { Kind = "mixer", Value = "" } : dest > old ? k with { Value = (dest - 1).ToString() } : k;
                }
            return saved with { Pages = remaining };
        }
        const string mint = "#52E1BA", blue = "#74A9FF", lilac = "#B89AFF", orange = "#FFB476", pink = "#FF839D";
        string win = Environment.GetFolderPath(Environment.SpecialFolder.System);
        KeyTile[] main = [
            new("Microfono","mic",mint,"sonarMute","Mic"),new("Gioco","gamepad-2",mint,"sonarMute","Game"),
            new("Chat","messages-square",mint,"sonarMute","Chat"),new("Media","music",mint,"sonarMute","Media"),new("Master","volume-2",mint,"sonarMute","Master"),
            new("Precedente","skip-back",blue,"prev"),new("Play / Pausa","play",blue,"play"),new("Successiva","skip-forward",blue,"next"),
            new("Copia","copy",lilac,"keys","17+67"),new("Incolla","clipboard",lilac,"keys","17+86"),
            new("Esplora file","folder-open",orange,"open",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")),
            new("Calcolatrice","calculator",orange,"open",Path.Combine(win,"calc.exe")),
            new("Blocco note","notebook-pen",orange,"open",Path.Combine(win,"notepad.exe")),
            new("Cattura","scissors",pink,"keys","91+16+83"),new("Mixer Sonar","sliders-horizontal",mint,"mixer")];
        return new(5, 3, [new("Principale", main)]);
    }
    public void Save(string directory)
    {
        string fileName = Path.Combine(directory, "layout.json");
        if (Columns is < 2 or > 6 || Rows is < 2 or > 5 || Pages.Length is < 1 or > 10) throw new Exception("Griglia non valida");
        foreach (var p in Pages)
        {
            if (p.Keys.Length != Rows * Columns || p.Name.Trim().Length is < 1 or > 24) throw new Exception("Controlla il profilo");
            foreach (var k in p.Keys) k.Validate(Pages.Length);
        }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (data.Length > 5_000_000) throw new Exception("Configurazione oltre 5 MB");
        File.WriteAllBytes(fileName + ".new", data);
        File.Move(fileName + ".new", fileName, true);
    }
}
sealed class DeckActions(ISonarController sonar, Func<SonarSnapshot?> snapshotProvider, CancellationToken lifetime)
{
    readonly SemaphoreSlim gate = new(1);
    WirelessBattery[] batteries = [];
    long readAfter;
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] input, int size);
    static void Send(int[] keys)
    {
        Input Event(int k, bool up) => new() { Type = 1, Key = (ushort)k, Flags = (up ? 2u : 0u) | (k is >= 33 and <= 46 or 91 or 92 or >= 166 and <= 183 ? 1u : 0u) };
        var data = keys.Select(k => Event(k, false)).Concat(keys.Reverse().Select(k => Event(k, true))).ToArray();
        if (SendInput((uint)data.Length, data, 40) != data.Length) throw new Exception("Comando bloccato da Windows");
    }
    public async Task<object> Read(Layout layout)
    {
        Dictionary<string, object> channels = new();
        try
        {
            var snapshot = snapshotProvider();
            if (snapshot != null)
                foreach (var (c, s) in snapshot.Channels) channels[c.ToString()] = new { level = (int)Math.Round(s.Volume * 100), mute = s.IsMuted };
        }
        catch { }
        if (Environment.TickCount64 >= readAfter && layout.Pages.Any(p => p.Keys.Any(t => t.Kind is "mouse" or "headset")))
        {
            readAfter = Environment.TickCount64 + 60000;
            try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime); cts.CancelAfter(4000); batteries = await WirelessBatteryReader.ReadAsync(cts.Token); } catch { batteries = []; }
        }
        return new { type = "live", channels, mouse = batteries.FirstOrDefault(x => x.Name.Contains("mouse"))?.DisplayLevel, headset = batteries.FirstOrDefault(x => x.Name == "G935")?.DisplayLevel };
    }
    public async Task Mix(string name, int? level, bool? mute)
    {
        if (!Enum.GetNames<SonarChannel>().Contains(name) || level is < 0 or > 100 || level.HasValue == mute.HasValue) throw new Exception("Regolazione non valida");
        var channel = Enum.Parse<SonarChannel>(name);
        await gate.WaitAsync(lifetime);
        try
        {
            if (level is int volume) await sonar.SetVolumeAsync(channel, volume / 100d, lifetime);
            else await sonar.SetMuteAsync(channel, mute!.Value, lifetime);
        }
        finally { gate.Release(); }
    }
    public async Task Execute(KeyTile k)
    {
        if (!await gate.WaitAsync(0, lifetime)) throw new Exception("Comando già in corso");
        try
        {
            switch (k.Kind)
            {
                case "none": case "mouse": case "headset": case "page": return;
                case "open":
                case "web":
                    Process.Start(new ProcessStartInfo(k.Value) { UseShellExecute = true }); break;
                case "keys":
                    foreach (var chord in k.Value.Split(';'))
                    {
                        Send(chord.Split('+').Select(int.Parse).ToArray());
                        await Task.Delay(100, lifetime);
                    }
                    break;
                case "sonarMute":
                case "sonarUp":
                case "sonarDown":
                    var c = Enum.Parse<SonarChannel>(k.Value);
                    var s = (await sonar.GetSnapshotAsync(lifetime))[c];
                    if (k.Kind == "sonarMute") await sonar.SetMuteAsync(c, !s.IsMuted, lifetime);
                    else await sonar.SetVolumeAsync(c, s.Volume + (k.Kind == "sonarUp" ? .05 : -.05), lifetime); break;
                default: Send([k.Kind switch { "play" => 179, "next" => 176, "prev" => 177, "up" => 175, "down" => 174, "mute" => 173, _ => throw new Exception() }]); break;
            }
        }
        finally { gate.Release(); }
    }

}
