using System.Reflection;
using System.Text.Json;
using DepotDownloader.Gui;

// This executable doubles as a deterministic mock CLI when launched by the process client.
if (args.Contains("-json"))
{
    var app = args[Array.IndexOf(args, "-app") + 1];
    if (app == "3")
    {
        Console.WriteLine("not a JSON event");
        return 1;
    }
    Emit(new { v = 1, seq = 1, type = "hello", protocol = 1 });

    if (app == "2")
    {
        using var command = JsonDocument.Parse(Console.ReadLine() ?? "{}");
        if (command.RootElement.GetProperty("type").GetString() != "cancel")
            return 1;
        Emit(new { v = 1, seq = 2, type = "result", exitCode = 130, status = "cancelled" });
        return 130;
    }
    if (app == "4")
        return 0; // A process exit without a result is not a completed job.
    if (app == "5")
    {
        Emit(new { v = 1, seq = 2, type = "result", exitCode = 0, status = "completed" });
        return 1;
    }

    var manifest = args[Array.IndexOf(args, "-manifest") + 1];
    var destination = args[Array.IndexOf(args, "-dir") + 1];
    if (manifest != "1475582979936908023" || !destination.EndsWith("path with spaces", StringComparison.Ordinal))
        return 1;

    // Enough diagnostics to expose a client that waits for stdout before draining stderr.
    for (var i = 0; i < 2000; i++)
        Console.Error.WriteLine($"diagnostic {i:D4} {new string('x', 100)}");
    Emit(new { v = 1, seq = 2, type = "progress", completedBytes = 1, totalBytes = 2 });
    Emit(new { v = 1, seq = 3, type = "result", exitCode = 0, status = "completed" });
    return 0;
}

var cli = Assembly.GetExecutingAssembly().Location;
var target = Path.Combine(Path.GetTempPath(), "path with spaces");
var client = new DownloaderProcess();
DownloadRequest Request(uint app) => new(cli, app, 372001, 1475582979936908023UL, target, "public", 8, true, false, false);
var count = 0;
var types = new List<string>();
var success = await client.RunAsync(Request(1), item =>
{
    types.Add(item.GetProperty("type").GetString()!);
    return Task.CompletedTask;
}, _ => Interlocked.Increment(ref count)).WaitAsync(TimeSpan.FromSeconds(30));
Require(success.ExitCode == 0 && success.Status == "completed", "valid completion");
Require(count == 2000 && types.SequenceEqual(["hello", "progress", "result"]), "both streams drained");
Console.WriteLine("PASS: argument preservation, ordered events, concurrent stderr drain and successful result");

var cancelled = await client.RunAsync(Request(2), async item =>
{
    if (item.GetProperty("type").GetString() == "hello")
        Require(await client.CancelAsync(), "cancel sent");
}, _ => { }).WaitAsync(TimeSpan.FromSeconds(15));
Require(cancelled.ExitCode == 130 && cancelled.Status == "cancelled", "cancel result");
Console.WriteLine("PASS: cooperative cancellation");

foreach (var app in new uint[] { 3, 4, 5 })
{
    var rejected = false;
    try
    {
        await client.RunAsync(Request(app), _ => Task.CompletedTask, _ => { }).WaitAsync(TimeSpan.FromSeconds(15));
    }
    catch (Exception ex) when (ex is JsonException or InvalidDataException)
    {
        rejected = true;
    }
    Require(rejected, $"invalid protocol scenario {app}");
}
Console.WriteLine("PASS: malformed output, missing terminal result and exit-code mismatch rejected");
Console.WriteLine("GUI process smoke: PASS");
return 0;

static void Emit<T>(T item) => Console.WriteLine(JsonSerializer.Serialize(item));
static void Require(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"FAIL: {name}");
}
