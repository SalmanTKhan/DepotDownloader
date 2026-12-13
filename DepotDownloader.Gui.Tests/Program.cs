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
    if (app == "6")
    {
        if (!args.Contains("-username") || args[Array.IndexOf(args, "-username") + 1] != "test-account" ||
            !args.Contains("-remember-password") || args.Contains("-password") || args.Contains("-qr"))
            return 1;
        Emit(new { v = 1, seq = 2, type = "prompt", requestId = 1, kind = "password" });
        using var password = JsonDocument.Parse(Console.ReadLine() ?? "{}");
        if (!ResponseMatches(password.RootElement, 1, "dummy password"))
            return 1;
        Emit(new { v = 1, seq = 3, type = "prompt", requestId = 2, kind = "device_code" });
        using var guard = JsonDocument.Parse(Console.ReadLine() ?? "{}");
        if (!ResponseMatches(guard.RootElement, 2, "ABCDE"))
            return 1;
        Emit(new { v = 1, seq = 4, type = "authenticated", accountName = "test-account" });
        Emit(new { v = 1, seq = 5, type = "result", exitCode = 0, status = "completed" });
        return 0;
    }
    if (app == "7")
    {
        if (!args.Contains("-qr") || args.Contains("-username") || args.Contains("-remember-password"))
            return 1;
        Emit(new { v = 1, seq = 2, type = "qr_challenge", url = "https://example.invalid/first" });
        Emit(new { v = 1, seq = 3, type = "qr_challenge", url = "https://example.invalid/second" });
        Emit(new { v = 1, seq = 4, type = "authenticated", accountName = "test-account" });
        Emit(new { v = 1, seq = 5, type = "result", exitCode = 0, status = "completed" });
        return 0;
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
var loginRequest = Request(6) with { Login = LoginMode.Account, Username = "test-account", RememberSession = true };
var login = await client.RunAsync(loginRequest, async item =>
{
    if (item.GetProperty("type").GetString() != "prompt") return;
    var id = item.GetProperty("requestId").GetInt64();
    Require(await client.RespondAsync(id, id == 1 ? "dummy password" : "ABCDE"), "auth response");
}, _ => { }).WaitAsync(TimeSpan.FromSeconds(15));
Require(login.ExitCode == 0, "password and Steam Guard prompts");
var qrCount = 0;
var qr = await client.RunAsync(Request(7) with { Login = LoginMode.Qr }, item =>
{
    if (item.GetProperty("type").GetString() == "qr_challenge") qrCount++;
    return Task.CompletedTask;
}, _ => { }).WaitAsync(TimeSpan.FromSeconds(15));
Require(qr.ExitCode == 0 && qrCount == 2, "QR refresh");
Require(!((Request(1) with { RememberSession = true }).Arguments()).Contains("-remember-password"), "anonymous remember flag ignored");
Console.WriteLine("PASS: password and Steam Guard responses, QR refresh events and authentication argument isolation");
// Replay lifecycle events directly through the pure dashboard reducer.
var dashboard = new DashboardSnapshot();
dashboard = Apply(dashboard, """{"type":"depot_started","depotId":372001,"manifestId":"1475582979936908023","directory":"example","totalBytes":1000}""");
dashboard = Apply(dashboard, """{"type":"preparation","depotId":372001,"manifestId":"1475582979936908023","processedBytes":800,"totalBytes":1000,"filesReady":4,"fileCount":5,"checksumBytes":750,"checksumBytesPerSecond":250,"reusedBytes":600,"neededBytes":200,"undecidedBytes":200,"elapsedSeconds":3,"etaSeconds":1}""");
Require(dashboard.IsPreparing && dashboard.DepotPercent == 80 && dashboard.Checksum == 750 && dashboard.Reused == 600, "preparation stats");
dashboard = Apply(dashboard, """{"type":"preparation_completed","depotId":372001,"manifestId":"1475582979936908023","fileCount":5,"filesCompleted":3,"totalBytes":1000,"reusedBytes":700,"neededBytes":300,"checksumBytes":950,"chunkCount":6,"elapsedSeconds":4}""");
Require(dashboard.Phase == "Downloading" && dashboard.DepotPercent == 70 && dashboard.Needed == 300, "transition to installed byte progress");
var stale = Apply(dashboard, """{"type":"preparation","depotId":372001,"manifestId":"1475582979936908023"}""");
Require(ReferenceEquals(stale, dashboard), "stale preparation snapshot ignored");
dashboard = Apply(dashboard, """{"type":"retry","depotId":372001,"manifestId":"1475582979936908023","path":"data/bg.ipf","httpStatus":503,"delaySeconds":1.3,"retryCount":2}""");
Require(dashboard.Retries == 2 && dashboard.LastRetry.Contains("503"), "retry diagnostics");
var progressEvent = """{"type":"progress","depotId":372001,"manifestId":"1475582979936908023","completedBytes":850,"totalBytes":1000,"appCompletedBytes":850,"appTotalBytes":2000,"cdnBytesPerSecond":100,"writeBytesPerSecond":120,"averageCdnBytesPerSecond":90,"peakCdnBytesPerSecond":130,"reusedBytes":700,"elapsedSeconds":5,"etaSeconds":null,"filesCompleted":4,"fileCount":5,"chunksCompleted":3,"chunkCount":6,"activeChunks":2,"maxDownloads":8,"retries":2,"errors":2,"timeouts":0,"authRetries":0,"waitingRetries":1,"httpErrors":{"503":2},"activeFiles":[{"path":"data/bg.ipf","completedBytes":50,"totalBytes":100}]}""";
dashboard = Apply(dashboard, progressEvent);
Require(dashboard.DepotPercent == 85 && dashboard.AppPercent == 42.5 && dashboard.Eta == null &&
    dashboard.ActiveFiles.Single().Percent == 50 && dashboard.Samples.Count == 1 && dashboard.HttpErrors.Contains("503: 2"), "download metrics");
for (var second = 6; second < 250; second++)
    dashboard = Apply(dashboard, progressEvent.Replace("\"elapsedSeconds\":5,", $"\"elapsedSeconds\":{second},"));
Require(dashboard.Samples.Count <= 121 && dashboard.Samples[^1].Seconds == 249 &&
    dashboard.Samples[0].Seconds >= 129, "bounded chronological throughput history");
dashboard = Apply(dashboard, """{"type":"depot_completed","depotId":372001,"manifestId":"1475582979936908023","totalBytes":1000,"filesCompleted":5}""");
Require(dashboard.DepotPercent == 100 && dashboard.ActiveFiles.Count == 0 && dashboard.Workers == 0, "depot completion");
dashboard = Apply(dashboard, """{"type":"summary","totalBytes":2000,"compressedBytes":250,"writtenBytes":300,"reusedBytes":1700,"filesCompleted":10,"chunksCompleted":6,"elapsedSeconds":12,"preparationSeconds":4,"transferSeconds":8,"retries":2,"errors":2,"timeouts":0,"authRetries":0,"httpErrors":{"503":2}}""");
Require(dashboard.HasSummary && dashboard.Phase == "Finalizing" && dashboard.AppPercent == 100, "summary not terminal");
Require(dashboard.End("Failed").Phase == "Failed" && dashboard.End("Completed").Phase == "Completed", "terminal result controls outcome");
var nextDepot = Apply(dashboard, """{"type":"depot_started","depotId":372002,"manifestId":"123","directory":"other","totalBytes":10}""");
Require(nextDepot.Samples.Count == 0 && nextDepot.Retries == 0 && !nextDepot.HasSummary, "new depot clears scoped metrics");
Console.WriteLine("PASS: dashboard phase transitions, progress, retries, bounded chart history and final summary");
// Persistence contract: no Steam or GUI dependencies and no real workspace writes.
var workspaceDir = Path.Combine(Path.GetTempPath(), "DepotDownloader.Gui.Tests-" + Guid.NewGuid().ToString("N"));
try
{
    var originalRequest = Request(1) with { Login = LoginMode.Account, Username = "test-account", RememberSession = true };
    var profile = new SavedProfile(Guid.NewGuid(), "Historical manifest", originalRequest);
    var pending = QueueJob.Create(profile.Name, originalRequest);
    var running = QueueJob.Create("Interrupted job", Request(2)) with { Status = QueueStatus.Running, StartedUtc = DateTimeOffset.UtcNow };
    var completed = QueueJob.Create("Finished job", Request(3)) with
    {
        Status = QueueStatus.Completed, FinishedUtc = DateTimeOffset.UtcNow, WrittenBytes = 12, ReusedBytes = 34, ElapsedSeconds = 5
    };
    var state = new WorkspaceState
    {
        PreferredCliPath = cli, DefaultWorkers = 16, Profiles = [profile], Jobs = [pending, running, completed]
    };

    using (var store = new WorkspaceStore(workspaceDir))
    {
        Require(store.Load().Jobs.Length == 0, "new workspace");
        store.Save(state);
        var read = store.Load();
        Require(read.DefaultWorkers == 16 && read.PreferredCliPath == cli && read.Profiles.Single().Request == originalRequest,
            "settings/profile round trip");
        Require(read.Jobs.Select(j => j.Id).SequenceEqual(state.Jobs.Select(j => j.Id)), "queue order round trip");
        Require(read.Jobs[0].Request.ManifestId == 1475582979936908023UL && read.Jobs[2].WrittenBytes == 12,
            "manifest and history round trip");
        var updated = read with { Profiles = [profile with { Request = originalRequest with { ManifestId = 99UL } }] };
        Require(updated.Jobs[0].Request.ManifestId == originalRequest.ManifestId, "queued snapshot independent of profile edits");
        var recovered = updated.RecoverInterrupted();
        Require(recovered.Jobs[0].Status == QueueStatus.Pending && recovered.Jobs[1].Status == QueueStatus.Interrupted &&
            recovered.Jobs[2].Status == QueueStatus.Completed, "restart recovery");
        var retry = QueueJob.Create(running.Name, running.Request);
        Require(retry.Id != running.Id && retry.Status == QueueStatus.Pending && retry.Request == running.Request, "retry is a new attempt");
        var next = recovered.ReplaceJob(pending with { Status = QueueStatus.Completed });
        Require(next.Jobs[0].Status == QueueStatus.Completed && next.Jobs[1].Status == QueueStatus.Interrupted,
            "job result updates only one record");
        store.Save(recovered with { Jobs = [.. recovered.Jobs, retry] });
        Require(!File.Exists(Path.Combine(workspaceDir, "workspace.json.tmp")), "temporary file cleaned");
    }
    using (var reopened = new WorkspaceStore(workspaceDir))
    {
        Require(reopened.Load().Jobs.Length == 4 && reopened.Load().Jobs[1].Status == QueueStatus.Interrupted,
            "persistent history and recovery");
    }
    var file = Path.Combine(workspaceDir, "workspace.json");
    var json = File.ReadAllText(file);
    Require(!json.Contains("\"Password\"", StringComparison.OrdinalIgnoreCase) &&
        !json.Contains("\"RefreshToken\"", StringComparison.OrdinalIgnoreCase) &&
        !json.Contains("\"GuardCode\"", StringComparison.OrdinalIgnoreCase), "no credential fields");
    File.WriteAllText(file, "{\"Version\":999}");
    using var invalid = new WorkspaceStore(workspaceDir);
    var rejectedWorkspace = false;
    try { invalid.Load(); }
    catch (InvalidDataException) { rejectedWorkspace = true; }
    Require(rejectedWorkspace && File.ReadAllText(file) == "{\"Version\":999}", "unsupported workspace not overwritten");
}
finally
{
    if (Directory.Exists(workspaceDir)) Directory.Delete(workspaceDir, recursive: true);
}
Console.WriteLine("PASS: persistent profiles, settings, queue snapshots, interrupted recovery and history");
Console.WriteLine("GUI process smoke: PASS");
return 0;

static DashboardSnapshot Apply(DashboardSnapshot snapshot, string json)
{
    using var document = JsonDocument.Parse(json);
    return snapshot.Apply(document.RootElement);
}

static bool ResponseMatches(JsonElement value, long id, string secret) =>
    value.GetProperty("type").GetString() == "response" &&
    value.GetProperty("requestId").GetInt64() == id &&
    value.GetProperty("value").GetString() == secret;
static void Emit<T>(T item) => Console.WriteLine(JsonSerializer.Serialize(item));
static void Require(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"FAIL: {name}");
}
