using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Mvc;
using Tmds.DBus;

// All in code and next to the binary: anything read from the current directory would silently vanish when started from elsewhere.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.UseUrls("http://localhost:5247");
builder.Services.Configure<HostFilteringOptions>(o => o.AllowedHosts = ["localhost", "*.ts.net"]);
// The phone polls every 1.5 s: per-request logs would flood the journal.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
var app = builder.Build();

app.UseWebSockets();

// No token (the tailnet is the auth), so a web page open in the PC's browser must not be able to POST to localhost
// or open the pointer socket (a WebSocket handshake is a GET, so it needs its own check).
app.Use(async (ctx, next) =>
{
    if ((HttpMethods.IsPost(ctx.Request.Method) || ctx.WebSockets.IsWebSocketRequest) &&
        !(Uri.TryCreate(ctx.Request.Headers.Origin, UriKind.Absolute, out var origin) && origin.Authority == ctx.Request.Host.Value))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/windows", async () => Results.Content(await KWin.Run("""
    workspace.windowList().filter(w => w.normalWindow).map(w => ({
        id: w.internalId.toString(), caption: w.caption, app: w.resourceClass, desktopFile: w.desktopFileName, output: w.output.name,
        desktops: w.desktops.map(d => d.name), minimized: w.minimized, maximized: w.maximizeMode === 3, active: w.active }))
    """), "application/json"));

// Each action is fixed script text run with the window as `w`.
var windowActions = new Dictionary<string, string>
{
    ["activate"] = "w.minimized = false; workspace.activeWindow = w;",
    ["minimize"] = "w.minimized = true;",
    ["maximize"] = "w.setMaximize(true, true);",
    ["restore"] = "w.setMaximize(false, false);",
};
app.MapPost("/windows/{id}/{action}", async (string id, string action) =>
{
    if (!Guid.TryParse(id, out var guid)) return Results.BadRequest();
    if (!windowActions.TryGetValue(action, out var script)) return Results.NotFound();
    return await KWin.OnWindow(guid, script) ? Results.NoContent() : Results.NotFound();
});

app.MapPost("/windows/{id}/move/{output}", async (string id, string output) =>
{
    if (!Guid.TryParse(id, out var guid)) return Results.BadRequest();
    // The name goes into script text too: only a name KWin itself reported may reach it.
    var screens = JsonSerializer.Deserialize<string[]>(await KWin.Run("workspace.screens.map(s => s.name)"))!;
    if (!screens.Contains(output)) return Results.NotFound();
    var ok = await KWin.OnWindow(guid, $"workspace.sendClientToScreen(w, workspace.screens.find(s => s.name === {JsonSerializer.Serialize(output)}));");
    return ok ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/outputs", async () => Results.Content(await Cli.Exec("kscreen-doctor", "-j"), "application/json"));

string[] rotations = ["normal", "left", "right", "inverted"];
app.MapPost("/outputs/{name}/rotate/{dir}", async (string name, string dir) =>
{
    if (!rotations.Contains(dir)) return Results.BadRequest();
    var outputs = JsonDocument.Parse(await Cli.Exec("kscreen-doctor", "-j")).RootElement.GetProperty("outputs");
    if (!outputs.EnumerateArray().Any(o => o.GetProperty("name").GetString() == name)) return Results.NotFound();
    await Cli.Exec("kscreen-doctor", $"output.{name}.rotation.{dir}");
    return Results.NoContent();
});

app.MapPost("/keys", async ([FromBody] string[] keys) =>
{
    if (Keys.ToArgs(keys) is not { } keyArgs) return Results.BadRequest();
    await Cli.Exec("ydotool", ["key", .. keyArgs]);
    return Results.NoContent();
});

var shortcuts = new Dictionary<string, (string Component, string Name)>
{
    ["overview"] = ("kwin", "Overview"),
    ["present-windows"] = ("kwin", "Expose"),
    ["show-desktop"] = ("kwin", "Show Desktop"),
    ["next-window"] = ("kwin", "Walk Through Windows"),
    ["previous-window"] = ("kwin", "Walk Through Windows (Reverse)"),
    ["desktop-left"] = ("kwin", "Switch One Desktop to the Left"),
    ["desktop-right"] = ("kwin", "Switch One Desktop to the Right"),
    ["play-pause"] = ("mediacontrol", "playpausemedia"),
    ["next-track"] = ("mediacontrol", "nextmedia"),
    ["previous-track"] = ("mediacontrol", "previousmedia"),
    ["volume-up"] = ("kmix", "increase_volume"),
    ["volume-down"] = ("kmix", "decrease_volume"),
    ["lock"] = ("ksmserver", "Lock Session"),
};
app.MapPost("/shortcuts/{name}", async (string name) =>
{
    if (!shortcuts.TryGetValue(name, out var s)) return Results.NotFound();
    await Cli.Exec("qdbus6", "org.kde.kglobalaccel", $"/component/{s.Component}",
        "org.kde.kglobalaccel.Component.invokeShortcut", s.Name);
    return Results.NoContent();
});

// The app's icon from the desktop's icon theme. The name only picks a file name inside the icon folders.
app.MapGet("/icons/{app}", async (string app, HttpContext ctx) =>
{
    if (!Icons.IsAppName(app)) return Results.BadRequest();
    ctx.Response.Headers.CacheControl = "max-age=86400"; // misses too: the window list is redrawn often
    if (await Icons.FindAsync(app) is not { } file) return Results.NotFound();
    // Opened directly, an SVG is a page on this origin: no scripts in it, ever.
    ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
    return Results.File(file, file.EndsWith(".svg") ? "image/svg+xml" : "image/png");
});

app.MapGet("/media", async () => Media.Pick(await Media.PlayersAsync()) is { } now ? Results.Ok(now) : Results.NoContent());

// Text from the phone keyboard, sent as key presses (never through the clipboard: Klipper would keep passwords).
app.MapPost("/type", async ([FromBody] string text) =>
{
    if (Typing.ToEvents(text, out var unsupported) is not { } characters) return Results.BadRequest(new { unsupported });
    using var ydotoold = Pointer.Connect();
    foreach (var events in characters)
    {
        foreach (var e in events) ydotoold.Send(Pointer.Encode(e));
        // Sent in one burst, accented letters (composed from dead keys) overtook the plain ones and came out first.
        await Task.Delay(10);
    }
    return Results.NoContent();
});

// Touchpad: a long-lived socket, since one POST per finger movement would be too slow.
app.Map("/pointer", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    using var ydotoold = Pointer.Connect();
    var held = new HashSet<ushort>(); // buttons a drag left down
    try
    {
        var buffer = new byte[128];
        while (true)
        {
            var received = await ws.ReceiveAsync(buffer, ctx.RequestAborted);
            if (received.MessageType == WebSocketMessageType.Close) break;
            if (!received.EndOfMessage || Pointer.Parse(Encoding.ASCII.GetString(buffer, 0, received.Count)) is not { } events)
            {
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "bad message", ctx.RequestAborted);
                break;
            }
            foreach (var e in events)
            {
                ydotoold.Send(Pointer.Encode(e));
                if (e.Type == Pointer.Key && e.Value == 1) held.Add(e.Code);
                if (e.Type == Pointer.Key && e.Value == 0) held.Remove(e.Code);
            }
        }
    }
    finally
    {
        // The phone dropped mid-drag (screen off, network gone): never leave a button stuck down on the PC.
        foreach (var code in held) foreach (var e in Pointer.Release(code)) ydotoold.Send(Pointer.Encode(e));
    }
    return Results.Empty;
});

app.Run();

public static class Cli
{
    // Arguments go straight to the program as a list: no shell ever sees them.
    public static async Task<string> Exec(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{file} exited with {p.ExitCode}: {await stderr}");
        return await stdout;
    }
}

public static class Keys
{
    // Linux input-event-codes: physical key positions, so letters follow a QWERTY layout.
    internal static readonly Dictionary<string, int> Codes = Build();

    static Dictionary<string, int> Build()
    {
        var codes = new Dictionary<string, int>
        {
            ["esc"] = 1, ["backspace"] = 14, ["tab"] = 15, ["enter"] = 28, ["space"] = 57, ["delete"] = 111,
            ["up"] = 103, ["left"] = 105, ["right"] = 106, ["down"] = 108,
            ["ctrl"] = 29, ["shift"] = 42, ["alt"] = 56, ["super"] = 125,
        };
        foreach (var (row, first) in new[] { ("1234567890", 2), ("qwertyuiop", 16), ("asdfghjkl", 30), ("zxcvbnm", 44) })
            for (var i = 0; i < row.Length; i++) codes[row[i].ToString()] = first + i;
        return codes;
    }

    /// <summary>Press every key in order, release in reverse ("ctrl","c" = Ctrl+C). Null if any key is unknown.</summary>
    public static string[]? ToArgs(string[] keys)
    {
        if (keys.Length is 0 or > 6 || !keys.All(k => k != null && Codes.ContainsKey(k))) return null;
        return [.. keys.Select(k => $"{Codes[k]}:1"), .. keys.Reverse().Select(k => $"{Codes[k]}:0")];
    }
}

public static class KWin
{
    const string Service = "org.plasmaremote.Backend";
    static readonly ConcurrentDictionary<string, TaskCompletionSource<string>> Pending = new();
    static readonly Lazy<Task> Bus = new(async () =>
    {
        var connection = new Connection(Address.Session);
        await connection.ConnectAsync();
        await connection.RegisterObjectAsync(new Receiver());
        await connection.RegisterServiceAsync(Service);
    });

    /// <summary>Runs fixed script text with `w` set to the window; false if no window has that id.</summary>
    /// <remarks>The id goes into script text: only the re-formatted GUID may reach it, never the raw input.</remarks>
    public static async Task<bool> OnWindow(Guid id, string script) => await Run($$"""
        (() => {
            const w = workspace.windowList().find(w => w.internalId.toString() === "{{id:B}}");
            if (!w) return false;
            {{script}}
            return true;
        })()
        """) == "true";

    /// <summary>Runs a JS expression as a temporary KWin script and returns it as JSON, sent back over D-Bus.</summary>
    public static async Task<string> Run(string expression)
    {
        await Bus.Value;
        var token = "plasmaremote_" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath(), token + ".js");
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[token] = result;
        try
        {
            await File.WriteAllTextAsync(file, $"""callDBus("{Service}", "/", "{Service}", "Done", "{token}", JSON.stringify({expression}));""");
            var id = (await Cli.Exec("qdbus6", "org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting.loadScript", file, token)).Trim();
            if (id == "-1") throw new InvalidOperationException("KWin refused to load the script");
            await Cli.Exec("qdbus6", "org.kde.KWin", $"/Scripting/Script{id}", "org.kde.kwin.Script.run");
            // A JS error inside the script never calls back, so it surfaces here as a timeout.
            return await result.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            Pending.TryRemove(token, out _);
            File.Delete(file);
            await Cli.Exec("qdbus6", "org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting.unloadScript", token);
        }
    }

    [DBusInterface(Service)]
    public interface IReceiver : IDBusObject
    {
        Task DoneAsync(string token, string result);
    }

    public class Receiver : IReceiver
    {
        public ObjectPath ObjectPath => new("/");

        public Task DoneAsync(string token, string result)
        {
            if (Pending.TryGetValue(token, out var tcs)) tcs.TrySetResult(result);
            return Task.CompletedTask;
        }
    }
}

public static class Pointer
{
    public readonly record struct Event(ushort Type, ushort Code, int Value);

    internal const ushort Key = 1;
    const ushort Syn = 0, Rel = 2, RelX = 0, RelY = 1, RelWheel = 8;
    internal static readonly Event Sync = new(Syn, 0, 0);
    // Linux input-event-codes; back/forward are the side buttons mice use for history navigation.
    static readonly Dictionary<string, ushort> Buttons = new()
    {
        ["left"] = 0x110, ["right"] = 0x111, ["back"] = 0x113, ["forward"] = 0x114,
    };

    /// <summary>Talks to ydotoold directly: no process per movement.</summary>
    public static Socket Connect()
    {
        var path = Environment.GetEnvironmentVariable("YDOTOOL_SOCKET")
            ?? Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/tmp", ".ydotool_socket");
        var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(path));
        return socket;
    }

    /// <summary>"move dx dy", "scroll notches", "click button", "down button" or "up button" (drag) as input events. Null for anything else.</summary>
    public static Event[]? Parse(string message) => message.Split(' ') switch
    {
        ["move", var x, var y] when Delta(x, out var dx) && Delta(y, out var dy) => [new(Rel, RelX, dx), new(Rel, RelY, dy), Sync],
        ["scroll", var n] when Delta(n, out var notches) => [new(Rel, RelWheel, notches), Sync],
        ["click", var b] when Buttons.TryGetValue(b, out var code) => [new(Key, code, 1), Sync, .. Release(code)],
        ["down", var b] when Buttons.TryGetValue(b, out var code) => [new(Key, code, 1), Sync],
        ["up", var b] when Buttons.TryGetValue(b, out var code) => Release(code),
        _ => null,
    };

    public static Event[] Release(ushort code) => [new(Key, code, 0), Sync];

    static bool Delta(string text, out int value) => int.TryParse(text, out value) && value is >= -1000 and <= 1000;

    /// <summary>struct input_event on 64-bit Linux: a zero timeval (the kernel stamps the time), type, code, value.</summary>
    public static byte[] Encode(Event e)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), e.Type);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), e.Code);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), e.Value);
        return bytes;
    }
}

/// <summary>
/// Characters as key chords for the PC's layout, English (US, alt. intl.). There ' " ` ~ ^ are dead keys,
/// so those come from AltGr, and dead keys build the accents. ¿ ¡ and emoji have no key: refused.
/// </summary>
public static class Typing
{
    const int Shift = 42, AltGr = 100, DeadAcute = 40, DeadTilde = 41;
    static readonly Dictionary<char, int[][]> Chords = Build();

    static Dictionary<char, int[][]> Build()
    {
        var chords = new Dictionary<char, int[][]> { [' '] = [[57]] };
        foreach (var (name, code) in Keys.Codes.Where(k => k.Key.Length == 1))
        {
            chords[name[0]] = [[code]];
            if (char.IsLetter(name[0])) chords[char.ToUpperInvariant(name[0])] = [[Shift, code]];
        }
        foreach (var (pair, code) in new[] { ("!1", 2), ("@2", 3), ("#3", 4), ("$4", 5), ("%5", 6), ("&7", 8), ("*8", 9),
            ("(9", 10), (")0", 11), ("_-", 12), ("+=", 13), ("{[", 26), ("}]", 27), (":;", 39), ("|\\", 43), ("<,", 51), (">.", 52), ("?/", 53) })
        {
            chords[pair[0]] = [[Shift, code]];
            chords[pair[1]] = [[code]];
        }
        chords['^'] = [[AltGr, 7]];
        chords['\''] = [[AltGr, DeadAcute]];
        chords['"'] = [[AltGr, Shift, DeadAcute]];
        chords['`'] = [[AltGr, DeadTilde]];
        chords['~'] = [[AltGr, Shift, DeadTilde]];
        foreach (var (accented, plain) in "áa ée íi óo úu".Split(' ').Select(p => (p[0], p[1])))
        {
            chords[accented] = [[DeadAcute], .. chords[plain]];
            chords[char.ToUpperInvariant(accented)] = [[DeadAcute], .. chords[char.ToUpperInvariant(plain)]];
        }
        chords['ü'] = [[Shift, DeadAcute], .. chords['u']]; // dead diaeresis
        chords['Ü'] = [[Shift, DeadAcute], .. chords['U']];
        chords['ñ'] = [[Shift, DeadTilde], .. chords['n']];
        chords['Ñ'] = [[Shift, DeadTilde], .. chords['N']];
        return chords;
    }

    /// <summary>Key events per character, or null with the characters that have no key (empty: too long or empty).</summary>
    public static Pointer.Event[][]? ToEvents(string text, out string unsupported)
    {
        text = text.Normalize(); // the phone may send "a" + combining accent instead of "á"
        // Runes, not chars: an emoji is two chars, and many emoji share the first one.
        unsupported = string.Concat(text.EnumerateRunes().Where(r => !r.IsBmp || !Chords.ContainsKey((char)r.Value)).Distinct());
        if (text.Length is 0 or > 1000 || unsupported.Length > 0) return null;
        return [.. text.Select(c => Chords[c].SelectMany(chord => (Pointer.Event[])[
            .. chord.SelectMany(k => new[] { new Pointer.Event(Pointer.Key, (ushort)k, 1), Pointer.Sync }),
            .. chord.Reverse().SelectMany(k => new[] { new Pointer.Event(Pointer.Key, (ushort)k, 0), Pointer.Sync })]).ToArray())];
    }
}

/// <summary>What is playing, read from the MPRIS players on the session bus.</summary>
public static class Media
{
    const string Prefix = "org.mpris.MediaPlayer2.";
    static readonly Lazy<Task<Connection>> Bus = new(async () =>
    {
        var connection = new Connection(Address.Session);
        await connection.ConnectAsync();
        return connection;
    });

    // Tmds.DBus turns GetAsync into org.freedesktop.DBus.Properties.Get on this interface.
    [DBusInterface("org.mpris.MediaPlayer2.Player")]
    public interface IPlayer : IDBusObject
    {
        Task<object> GetAsync(string property);
    }

    public record NowPlaying(string Title, string Artist, bool Playing);

    public static async Task<List<(string Name, string Status, IDictionary<string, object> Metadata)>> PlayersAsync()
    {
        var bus = await Bus.Value;
        var players = new List<(string, string, IDictionary<string, object>)>();
        // KDE Connect players are the phone's own media: the phone already shows those.
        foreach (var name in (await bus.ListServicesAsync()).Where(n => n.StartsWith(Prefix) && !n.StartsWith(Prefix + "kdeconnect")))
        {
            var player = bus.CreateProxy<IPlayer>(name, "/org/mpris/MediaPlayer2");
            try
            {
                // A hung player must not hold up the phone's poll.
                var status = (string)await player.GetAsync("PlaybackStatus").WaitAsync(TimeSpan.FromSeconds(1));
                var metadata = (IDictionary<string, object>)await player.GetAsync("Metadata").WaitAsync(TimeSpan.FromSeconds(1));
                players.Add((name, status, metadata));
            }
            catch (Exception e) when (e is DBusException or TimeoutException or InvalidCastException) { } // quit mid-read, or broken
        }
        return players;
    }

    /// <summary>The playing player, else a paused one; null if none has a title.</summary>
    /// <remarks>A browser tab shows up twice: as the browser's own player (raw page title) and through Plasma's
    /// browser integration (clean title and artist). On a tie the integration wins, as in Plasma's own widget.</remarks>
    public static NowPlaying? Pick(IEnumerable<(string Name, string Status, IDictionary<string, object> Metadata)> players) => players
        .Where(p => p.Status is "Playing" or "Paused" && p.Metadata.TryGetValue("xesam:title", out var t) && t is string { Length: > 0 })
        .OrderBy(p => p.Status == "Playing" ? 0 : 1)
        .ThenBy(p => p.Name == Prefix + "plasma-browser-integration" ? 0 : 1)
        .Select(p => new NowPlaying((string)p.Metadata["xesam:title"],
            p.Metadata.TryGetValue("xesam:artist", out var a) && a is string[] artists ? string.Join(", ", artists) : "",
            p.Status == "Playing"))
        .FirstOrDefault();
}

/// <summary>App icons as the desktop shows them: .desktop file, then the icon theme and the themes it inherits.</summary>
public static class Icons
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string[] DataDirs = [
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(Home, ".local/share"),
        .. (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") ?? "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries)];
    // shortcut: built once per run; an app installed later shows its initial until the service restarts.
    static readonly Lazy<Task<List<Dictionary<string, string>>>> Themes = new(LoadThemesAsync);
    static readonly ConcurrentDictionary<string, string?> Found = new();

    public static bool IsAppName(string app) => app.Length is > 0 and <= 200 && app[0] != '.' && app.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    public static async Task<string?> FindAsync(string app)
    {
        if (Found.TryGetValue(app, out var cached)) return cached;
        var desktop = DataDirs.Select(d => Path.Combine(d, "applications", app + ".desktop")).FirstOrDefault(File.Exists);
        var icon = desktop != null ? IconName(await File.ReadAllTextAsync(desktop)) : null;
        string? file = null;
        if (icon != null && Path.IsPathRooted(icon))
            file = File.Exists(icon) && (icon.EndsWith(".svg") || icon.EndsWith(".png")) ? icon : null;
        else
            foreach (var name in new[] { icon, app, app.ToLowerInvariant() }.OfType<string>())
                if ((file = await LookUpAsync(name)) != null) break;
        return Found[app] = file;
    }

    static async Task<string?> LookUpAsync(string icon)
    {
        foreach (var theme in await Themes.Value)
            if (theme.TryGetValue(icon, out var file)) return file;
        return new[] { ".svg", ".png" }.Select(ext => Path.Combine("/usr/share/pixmaps", icon + ext)).FirstOrDefault(File.Exists);
    }

    /// <summary>The Icon= value of the [Desktop Entry] group (later groups are actions with icons of their own).</summary>
    public static string? IconName(string desktopFile)
    {
        foreach (var line in desktopFile.Split('\n').Select(l => l.Trim()).SkipWhile(l => l != "[Desktop Entry]").Skip(1))
        {
            if (line.StartsWith('[')) break;
            if (line.StartsWith("Icon=")) return line["Icon=".Length..].Trim() is { Length: > 0 } icon ? icon : null;
        }
        return null;
    }

    /// <summary>Of several files for one icon, an SVG, else the biggest PNG (size read from the folder: 48x48 or 48).</summary>
    public static int Score(string path) => path.EndsWith(".svg") ? int.MaxValue
        : path.Split('/').Select(part => int.TryParse(part.Split('x')[0], out var size) ? size : 0).Max();

    static async Task<List<Dictionary<string, string>>> LoadThemesAsync()
    {
        var current = (await Cli.Exec("kreadconfig6", "--file", "kdeglobals", "--group", "Icons", "--key", "Theme")).Trim();
        var order = new List<string>();
        var pending = new Queue<string>([current.Length > 0 ? current : "breeze"]);
        while (pending.TryDequeue(out var theme))
        {
            if (order.Contains(theme)) continue;
            order.Add(theme);
            var index = ThemeDirs(theme).Select(d => Path.Combine(d, "index.theme")).FirstOrDefault(File.Exists);
            var inherits = index == null ? null : File.ReadLines(index).FirstOrDefault(l => l.StartsWith("Inherits="));
            foreach (var parent in inherits?["Inherits=".Length..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? []) pending.Enqueue(parent);
        }
        if (!order.Contains("hicolor")) order.Add("hicolor");
        return [.. order.Select(Index)];
    }

    static IEnumerable<string> ThemeDirs(string theme) =>
        DataDirs.Select(d => Path.Combine(d, "icons", theme)).Prepend(Path.Combine(Home, ".icons", theme)).Where(Directory.Exists);

    /// <summary>Icon name to its best file among the theme's app icons.</summary>
    static Dictionary<string, string> Index(string theme)
    {
        var best = new Dictionary<string, string>();
        // Depth-limited: some themes link folders into each other.
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        foreach (var dir in ThemeDirs(theme))
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                if (!file.Contains("/apps/") || !(file.EndsWith(".svg") || file.EndsWith(".png"))) continue;
                var name = Path.GetFileNameWithoutExtension(file);
                if (!best.TryGetValue(name, out var current) || Score(file) > Score(current)) best[name] = file;
            }
        return best;
    }
}
