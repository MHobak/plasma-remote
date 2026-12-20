using System.Collections.Concurrent;
using System.Diagnostics;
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

// No token (the tailnet is the auth), so a web page open in the PC's browser must not be able to POST to localhost.
app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsPost(ctx.Request.Method) &&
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
        id: w.internalId.toString(), caption: w.caption, app: w.resourceClass, output: w.output.name,
        desktops: w.desktops.map(d => d.name), minimized: w.minimized, active: w.active }))
    """), "application/json"));

app.MapPost("/windows/{id}/activate", async (string id) =>
{
    // The id goes into script text: only the re-formatted GUID may reach it, never the raw input.
    if (!Guid.TryParse(id, out var guid)) return Results.BadRequest();
    var found = await KWin.Run($$"""
        (() => {
            const w = workspace.windowList().find(w => w.internalId.toString() === "{{guid:B}}");
            if (!w) return false;
            w.minimized = false;
            workspace.activeWindow = w;
            return true;
        })()
        """);
    return found == "true" ? Results.NoContent() : Results.NotFound();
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
    static readonly Dictionary<string, int> Codes = Build();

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
