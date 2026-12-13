using System.Text.Json;

namespace DepotDownloader.Gui;

public sealed record SpeedSample(double Seconds, double Cdn, double Write);
public sealed record ActiveDownloadFile(string Path, long Completed, long Total)
{
    public double Percent => DashboardSnapshot.Percentage(Completed, Total);
    public string Detail => $"{Percent:0.0}%  |  {DashboardSnapshot.Bytes(Completed)} / {DashboardSnapshot.Bytes(Total)}";
}

// Independent of Avalonia so the same event reducer can be exercised in offline tests.
// A snapshot is replaced on the UI thread; no raw protocol events or credentials are retained.
public sealed record DashboardSnapshot
{
    public string Phase { get; init; } = "Ready";
    public uint DepotId { get; init; }
    public string ManifestId { get; init; } = "";
    public string Destination { get; init; } = "";
    public long Total { get; init; }
    public long Done { get; init; }
    public long AppTotal { get; init; }
    public long AppDone { get; init; }
    public long Reused { get; init; }
    public long Needed { get; init; }
    public long Undecided { get; init; }
    public long Checksum { get; init; }
    public double ChecksumRate { get; init; }
    public long Files { get; init; }
    public long FileCount { get; init; }
    public long Chunks { get; init; }
    public long ChunkCount { get; init; }
    public long Workers { get; init; }
    public long MaxWorkers { get; init; }
    public long Waiting { get; init; }
    public long Retries { get; init; }
    public long Errors { get; init; }
    public long Timeouts { get; init; }
    public long AuthRetries { get; init; }
    public string HttpErrors { get; init; } = "—";
    public string LastRetry { get; init; } = "No retries reported.";
    public double Cdn { get; init; }
    public double Write { get; init; }
    public double Average { get; init; }
    public double Peak { get; init; }
    public double Elapsed { get; init; }
    public double? Eta { get; init; }
    public double PreparationSeconds { get; init; }
    public double TransferSeconds { get; init; }
    public long Compressed { get; init; }
    public long Written { get; init; }
    public bool HasSummary { get; init; }
    public double? SummaryPeakCdn { get; init; }
    public double? SummaryPeakWrite { get; init; }
    public long? SummaryChecksum { get; init; }
    public long? SummaryValidatedFiles { get; init; }
    public IReadOnlyList<SpeedSample> Samples { get; init; } = [];
    public IReadOnlyList<ActiveDownloadFile> ActiveFiles { get; init; } = [];

    public bool PreparationActive { get; init; }
    public bool IsPreparing => PreparationActive;
    public bool ShowDepot => DepotId != 0 && !HasSummary;
    public bool ShowTransfer => ShowDepot && !IsPreparing;
    public string ChartScale => Samples.Count == 0 ? "Waiting for transfer samples" :
        $"Scale: 0 – {Rate(Math.Max(1, Samples.Max(s => Math.Max(s.Cdn, s.Write))))} · last 120s";
    public string RemainingLabel => IsPreparing ? "Known download bytes" : "Remaining bytes";
    public string DepotLabel => DepotId == 0 ? "No active depot" : $"Depot {DepotId} · Manifest {ManifestId}";
    public double DepotPercent => Percentage(Done, Total);
    public double AppPercent => Percentage(AppDone, AppTotal);
    public string DepotProgressLabel => (IsPreparing ? "Depot preparation: " : "Depot installed: ") + DepotProgress;
    public string DepotProgress => $"{DepotPercent:0.0}% · {Bytes(Done)} / {Bytes(Total)}";
    public string AppProgress => AppTotal > 0 ? $"{AppPercent:0.0}% · {Bytes(AppDone)} / {Bytes(AppTotal)}" : "Not available yet";
    public string CdnText => Rate(Cdn);
    public string WriteText => Rate(Write);
    public string AverageText => Rate(Average);
    public string PeakText => Rate(Peak);
    public string EtaText => Eta is double seconds ? Duration(seconds) : "—";
    public string ElapsedText => Duration(Elapsed);
    public string ReuseText => Bytes(Reused);
    public string NeededText => Bytes(Needed);
    public string UndecidedText => Bytes(Undecided);
    public string ChecksumText => $"{Bytes(Checksum)} · {Rate(ChecksumRate)}";
    public string FilesText => $"{Files:N0} / {FileCount:N0}";
    public string ChunksText => $"{Chunks:N0} / {ChunkCount:N0}";
    public string WorkersText => $"{Workers} / {MaxWorkers} · {Waiting} waiting";
    public string RetryText => $"{Retries:N0} retries · {Errors:N0} errors · {Timeouts:N0} timeouts · {AuthRetries:N0} auth retries";
    public string SummaryData => $"CDN {Bytes(Compressed)} · Written {Bytes(Written)} · Reused {Bytes(Reused)} · Total {Bytes(AppTotal)}";
    public string SummaryTime => $"Elapsed {Duration(Elapsed)} · Preparation {Duration(PreparationSeconds)} · Transfer {Duration(TransferSeconds)}";
    public string SummaryRate => $"Average CDN {(TransferSeconds > 0 ? Rate(Compressed / TransferSeconds) : "—")} · Average write {(TransferSeconds > 0 ? Rate(Written / TransferSeconds) : "—")}";
    public string SummaryPeaks => $"Sampled peak CDN {(SummaryPeakCdn is double cdn ? Rate(cdn) : "—")} · Sampled peak write {(SummaryPeakWrite is double write ? Rate(write) : "—")}";
    public string SummaryValidation => SummaryChecksum is long bytes && SummaryValidatedFiles is long files
        ? $"Checksum read {Bytes(bytes)} · {files:N0} files checked" : "Checksum totals unavailable";
    public string SummaryCounts => $"{Files:N0} files · {Chunks:N0} downloaded chunks · {Retries:N0} retries";

    public static double Percentage(long done, long total) => total > 0 ? Math.Clamp((double)done / total * 100, 0, 100) : 0;
    public static string Bytes(double value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        var i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.00} {units[i]}";
    }
    private static string Rate(double value) => Bytes(value) + "/s";
    private static string Duration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds - 1) return "—";
        var span = TimeSpan.FromSeconds(seconds);
        return span.ToString(span.TotalDays >= 1 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss");
    }

    public DashboardSnapshot Apply(JsonElement e)
    {
        var type = e.GetProperty("type").GetString();
        // Progress reports racing the phase transition must not restore the preparation view.
        if (type == "preparation" && Phase != "Preparing") return this;
        if (type is "preparation" or "preparation_completed" or "progress" or "retry" or "depot_completed")
        {
            if (DepotId != e.GetProperty("depotId").GetUInt32() || ManifestId != e.GetProperty("manifestId").GetString())
                return this;
        }

        switch (type)
        {
            case "depot_started":
                return new DashboardSnapshot
                {
                    Phase = "Preparing", PreparationActive = true, DepotId = e.GetProperty("depotId").GetUInt32(),
                    ManifestId = e.GetProperty("manifestId").GetString() ?? "",
                    Destination = e.GetProperty("directory").GetString() ?? "",
                    Total = N(e, "totalBytes"), Undecided = N(e, "totalBytes"),
                    AppDone = AppDone, AppTotal = AppTotal
                };
            case "preparation":
                return this with
                {
                    Done = N(e, "processedBytes"), Total = N(e, "totalBytes"),
                    Files = N(e, "filesReady"), FileCount = N(e, "fileCount"),
                    Checksum = N(e, "checksumBytes"), ChecksumRate = D(e, "checksumBytesPerSecond"),
                    Reused = N(e, "reusedBytes"), Needed = N(e, "neededBytes"), Undecided = N(e, "undecidedBytes"),
                    Elapsed = D(e, "elapsedSeconds"), Eta = NullableD(e, "etaSeconds")
                };
            case "preparation_completed":
                return this with
                {
                    Phase = "Downloading", PreparationActive = false, Done = N(e, "reusedBytes"), Total = N(e, "totalBytes"),
                    Reused = N(e, "reusedBytes"), Needed = N(e, "neededBytes"), Undecided = 0,
                    Files = N(e, "filesCompleted"), FileCount = N(e, "fileCount"),
                    ChunkCount = N(e, "chunkCount"), Checksum = N(e, "checksumBytes"), ChecksumRate = 0,
                    PreparationSeconds = D(e, "elapsedSeconds"), Elapsed = D(e, "elapsedSeconds"), Eta = null
                };
            case "progress":
                var elapsed = D(e, "elapsedSeconds");
                var cdn = D(e, "cdnBytesPerSecond");
                var write = D(e, "writeBytesPerSecond");
                var samples = Samples.Where(s => s.Seconds < elapsed && s.Seconds >= elapsed - 120)
                    .Append(new SpeedSample(elapsed, cdn, write)).TakeLast(121).ToArray();
                var files = e.GetProperty("activeFiles").EnumerateArray().Take(20)
                    .Select(f => new ActiveDownloadFile(f.GetProperty("path").GetString() ?? "",
                        N(f, "completedBytes"), N(f, "totalBytes"))).ToArray();
                var done = N(e, "completedBytes");
                var total = N(e, "totalBytes");
                return this with
                {
                    Phase = "Downloading", PreparationActive = false, Done = done, Total = total,
                    AppDone = N(e, "appCompletedBytes"), AppTotal = N(e, "appTotalBytes"),
                    Cdn = cdn, Write = write, Average = D(e, "averageCdnBytesPerSecond"), Peak = D(e, "peakCdnBytesPerSecond"),
                    Reused = N(e, "reusedBytes"), Needed = Math.Max(0, total - done),
                    Elapsed = elapsed, Eta = NullableD(e, "etaSeconds"),
                    Files = N(e, "filesCompleted"), FileCount = N(e, "fileCount"),
                    Chunks = N(e, "chunksCompleted"), ChunkCount = N(e, "chunkCount"),
                    Workers = N(e, "activeChunks"), MaxWorkers = N(e, "maxDownloads"), Waiting = N(e, "waitingRetries"),
                    Retries = Math.Max(Retries, N(e, "retries")), Errors = N(e, "errors"),
                    Timeouts = N(e, "timeouts"), AuthRetries = N(e, "authRetries"), HttpErrors = Http(e),
                    ActiveFiles = files, Samples = samples
                };
            case "retry":
                var code = e.TryGetProperty("httpStatus", out var status) && status.ValueKind == JsonValueKind.Number ? $"HTTP {status.GetInt32()}" : "Retry";
                return this with
                {
                    Retries = Math.Max(Retries, N(e, "retryCount")),
                    LastRetry = $"{code} · {D(e, "delaySeconds"):0.00}s backoff · {e.GetProperty("path").GetString()}"
                };
            case "depot_completed":
                return this with
                {
                    Phase = "Depot complete", PreparationActive = false, Total = N(e, "totalBytes"), Done = N(e, "totalBytes"), Needed = 0,
                    Files = N(e, "filesCompleted"), FileCount = N(e, "filesCompleted"),
                    Chunks = ChunkCount, ActiveFiles = [], Workers = 0, Waiting = 0,
                    Cdn = 0, Write = 0, Eta = null
                };
            case "summary":
                // This is an app summary, not proof of a successful child process exit.
                return this with
                {
                    Phase = "Finalizing", PreparationActive = false, HasSummary = true, AppTotal = N(e, "totalBytes"), AppDone = N(e, "totalBytes"),
                    Compressed = N(e, "compressedBytes"), Written = N(e, "writtenBytes"), Reused = N(e, "reusedBytes"),
                    Files = N(e, "filesCompleted"), FileCount = N(e, "filesCompleted"), Chunks = N(e, "chunksCompleted"),
                    ChunkCount = N(e, "chunksCompleted"), Elapsed = D(e, "elapsedSeconds"),
                    PreparationSeconds = D(e, "preparationSeconds"), TransferSeconds = D(e, "transferSeconds"),
                    SummaryPeakCdn = OptionalD(e, "peakCdnBytesPerSecond"), SummaryPeakWrite = OptionalD(e, "peakWriteBytesPerSecond"),
                    SummaryChecksum = OptionalN(e, "checksumBytes"), SummaryValidatedFiles = OptionalN(e, "validatedFiles"),
                    Retries = N(e, "retries"), Errors = N(e, "errors"), Timeouts = N(e, "timeouts"),
                    AuthRetries = N(e, "authRetries"), HttpErrors = Http(e),
                    ActiveFiles = [], Workers = 0, Waiting = 0, Cdn = 0, Write = 0, Eta = null
                };
            default:
                return this;
        }
    }

    public DashboardSnapshot End(string phase) => this with
    {
        Phase = phase, Workers = 0, Waiting = 0, ActiveFiles = [], Cdn = 0, Write = 0, ChecksumRate = 0, Eta = null
    };

    private static long N(JsonElement e, string name) => Math.Max(0, e.GetProperty(name).GetInt64());
    private static double D(JsonElement e, string name) => Math.Max(0, e.GetProperty(name).GetDouble());
    private static double? OptionalD(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? D(e, name) : null;
    private static long? OptionalN(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? N(e, name) : null;
    private static double? NullableD(JsonElement e, string name) =>
        e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : D(e, name);
    private static string Http(JsonElement e)
    {
        var entries = e.GetProperty("httpErrors").EnumerateObject()
            .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}: {p.Value.GetInt64()}").ToArray();
        return entries.Length == 0 ? "None" : string.Join(" · ", entries);
    }
}
