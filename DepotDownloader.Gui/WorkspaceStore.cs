using System.Text.Json;
using System.Text.Json.Serialization;

namespace DepotDownloader.Gui;

public enum QueueStatus { Pending, Running, Completed, Failed, Cancelled, Interrupted }
public sealed record SavedProfile(Guid Id, string Name, DownloadRequest Request)
{
    public override string ToString() => $"{Name} — App {Request.AppId}";
}

public sealed record QueueJob(Guid Id, string Name, DownloadRequest Request, QueueStatus Status,
    DateTimeOffset AddedUtc, DateTimeOffset? StartedUtc = null, DateTimeOffset? FinishedUtc = null,
    string Outcome = "", long? WrittenBytes = null, long? ReusedBytes = null, double? ElapsedSeconds = null)
{
    public static QueueJob Create(string name, DownloadRequest request) =>
        new(Guid.NewGuid(), name, request, QueueStatus.Pending, DateTimeOffset.UtcNow);

    public string Target => $"App {Request.AppId} · Depot {Request.DepotId?.ToString() ?? "all"} · Manifest {Request.ManifestId?.ToString() ?? "latest"}";
    public string Destination => Request.Directory;
    public string ResultText => WrittenBytes is long written && ReusedBytes is long reused
        ? $"{Outcome} · Written {DashboardSnapshot.Bytes(written)} · Reused {DashboardSnapshot.Bytes(reused)}"
        : Outcome;
    public string FinishedText => FinishedUtc?.ToLocalTime().ToString("g") ?? "";
}

internal sealed record WorkspaceState
{
    public WorkspaceState() { }
    public int Version { get; init; } = 1;
    public string PreferredCliPath { get; init; } = "";
    public int DefaultWorkers { get; init; } = 8;
    public SavedProfile[] Profiles { get; init; } = [];
    public QueueJob[] Jobs { get; init; } = [];

    public WorkspaceState RecoverInterrupted() => this with
    {
        Jobs = Jobs.Select(job => job.Status == QueueStatus.Running ? job with
        {
            Status = QueueStatus.Interrupted,
            FinishedUtc = DateTimeOffset.UtcNow,
            Outcome = "Interrupted before a confirmed result. Retry explicitly to revalidate and resume."
        } : job).ToArray()
    };

    public WorkspaceState ReplaceJob(QueueJob job) => this with
    {
        Jobs = Jobs.Select(existing => existing.Id == job.Id ? job : existing).ToArray()
    };
}

// An exclusive lock protects this GUI workspace across instances. This is not
// a global lock on external CLI processes or installation directories.
internal sealed class WorkspaceStore : IDisposable
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private readonly string path;
    private readonly FileStream lease;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DepotDownloader", "Desktop");

    public WorkspaceStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "workspace.json");
        lease = new FileStream(Path.Combine(directory, "workspace.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    public WorkspaceState Load()
    {
        if (!File.Exists(path)) return new WorkspaceState();
        using var stream = File.OpenRead(path);
        if (stream.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("The desktop workspace exceeds its size limit.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1 ||
            !root.TryGetProperty("Profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("Jobs", out var jobs) || jobs.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid or unsupported desktop workspace.");
        var state = root.Deserialize<WorkspaceState>(Options)
            ?? throw new InvalidDataException("The desktop workspace is empty.");
        if (state.Version != 1 || state.Profiles == null || state.Jobs == null ||
            state.PreferredCliPath == null || state.DefaultWorkers is < 1 or > 128 ||
            state.Profiles.Length > 1000 || state.Jobs.Length > 10000 ||
            state.Profiles.Any(p => p == null || p.Request == null || string.IsNullOrWhiteSpace(p.Name) || p.Id == Guid.Empty) ||
            state.Jobs.Any(j => j == null || j.Request == null || string.IsNullOrWhiteSpace(j.Name) || j.Id == Guid.Empty) ||
            state.Profiles.Select(p => p.Id).Distinct().Count() != state.Profiles.Length ||
            state.Jobs.Select(j => j.Id).Distinct().Count() != state.Jobs.Length)
            throw new InvalidDataException("Invalid or unsupported desktop workspace.");
        return state;
    }

    public void Save(WorkspaceState state)
    {
        if (state.Profiles.Length > 1000 || state.Jobs.Length > 10000)
            throw new InvalidDataException("Workspace limit reached. Remove old profiles or clear finished history.");
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, Options);
                if (stream.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("The desktop workspace exceeds its size limit.");
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public void Dispose() => lease.Dispose();
}
