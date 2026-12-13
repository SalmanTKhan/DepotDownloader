using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;

namespace DepotDownloader.Gui;

public sealed class DownloadViewModel : INotifyPropertyChanged
{
    private readonly DownloaderProcess downloader = new();
    private readonly object logGate = new();
    private readonly Queue<string> diagnostics = new();
    private readonly DispatcherTimer logTimer;
    private bool logDirty;
    private bool forceStopped;
    private bool cancelRequested;
    private bool isBusy;
    private bool indeterminate;
    private double percent;
    private string status = "Ready";
    private string progressText = "No active download.";
    private string logText = "";
    private string cliPath = DownloadRequest.LocateCli();
    private string appId = "";
    private string depotId = "";
    private string manifestId = "";
    private string directory = "";
    private string branch = "public";
    private string maxDownloads = "8";
    private bool validate;
    private bool manifestOnly;

    public DownloadViewModel()
    {
        logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        logTimer.Tick += (_, _) => RefreshLog();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CliPath { get => cliPath; set => Set(ref cliPath, value ?? ""); }
    public string AppId { get => appId; set => Set(ref appId, value ?? ""); }
    public string DepotId { get => depotId; set => Set(ref depotId, value ?? ""); }
    public string ManifestId { get => manifestId; set => Set(ref manifestId, value ?? ""); }
    public string Directory { get => directory; set => Set(ref directory, value ?? ""); }
    public string Branch { get => branch; set => Set(ref branch, value ?? ""); }
    public string MaxDownloads { get => maxDownloads; set => Set(ref maxDownloads, value ?? ""); }
    public bool Validate { get => validate; set => Set(ref validate, value); }
    public bool ManifestOnly { get => manifestOnly; set => Set(ref manifestOnly, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string ProgressText { get => progressText; private set => Set(ref progressText, value); }
    public string LogText { get => logText; private set => Set(ref logText, value); }
    public double Percent { get => percent; private set => Set(ref percent, value); }
    public bool Indeterminate { get => indeterminate; private set => Set(ref indeterminate, value); }
    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (Set(ref isBusy, value)) RaiseAvailability();
        }
    }
    public bool CanEdit => !IsBusy;
    public bool CanCancel => IsBusy && !cancelRequested;
    public bool CanForceStop => IsBusy && cancelRequested;

    public void SetMessage(string message) => Status = message;

    public async Task StartAsync(bool listBuilds = false)
    {
        if (IsBusy) return;
        DownloadRequest request;
        try
        {
            request = CreateRequest(listBuilds);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Status = ex.Message;
            return;
        }

        lock (logGate)
        {
            diagnostics.Clear();
            logDirty = true;
        }
        RefreshLog();
        cancelRequested = false;
        forceStopped = false;
        IsBusy = true;
        Indeterminate = true;
        Percent = 0;
        ProgressText = "Waiting for the CLI handshake.";
        Status = "Starting DepotDownloader...";
        logTimer.Start();

        try
        {
            var result = await downloader.RunAsync(request,
                async item => await Dispatcher.UIThread.InvokeAsync(() => HandleEvent(item)),
                AddDiagnostic);
            Status = result.Status switch
            {
                "completed" => listBuilds ? "Build query completed." : request.ManifestOnly ? "Manifest query completed." : "Download completed.",
                "cancelled" => "Cancelled. Start the same download to resume.",
                _ => $"Download failed (exit code {result.ExitCode}). See diagnostics."
            };
            if (result.ExitCode == 0)
                Percent = 100;
        }
        catch (Exception ex)
        {
            // A missing or invalid terminal result is never counted as success.
            Status = forceStopped ? "Force stopped. Revalidation may be required." :
                $"Downloader did not complete: {ex.GetType().Name}. See diagnostics and check the CLI path.";
        }
        finally
        {
            logTimer.Stop();
            RefreshLog();
            Indeterminate = false;
            cancelRequested = false;
            IsBusy = false;
        }
    }

    public async Task CancelAsync()
    {
        if (!CanCancel) return;
        cancelRequested = true;
        RaiseAvailability();
        Status = "Cancellation requested. Waiting for the downloader to stop...";
        if (!await downloader.CancelAsync() && IsBusy)
            Status = "Could not send cancellation. Wait for exit or force stop.";
    }

    public void ForceStop()
    {
        if (!CanForceStop) return;
        forceStopped = downloader.ForceStop();
        Status = forceStopped ? "Force stop requested; revalidation may be required." : "Unable to force stop.";
    }

    private DownloadRequest CreateRequest(bool listBuilds)
    {
        if (!uint.TryParse(AppId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var app) ||
            app == 0 || app == uint.MaxValue)
            throw new ArgumentException("Enter a valid numeric App ID.");

        var selectedBranch = Branch.Trim();
        if (string.IsNullOrWhiteSpace(selectedBranch) || selectedBranch.StartsWith('-') || selectedBranch.Any(char.IsControl))
            throw new ArgumentException("Enter a valid branch name (usually public).");

        if (string.IsNullOrWhiteSpace(CliPath))
            throw new ArgumentException("Select the built DepotDownloader CLI or DLL.");
        var cli = Path.GetFullPath(CliPath.Trim());
        if (!File.Exists(cli))
            throw new ArgumentException("The selected CLI file does not exist.");
        if (OperatingSystem.IsWindows() && !cli.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !cli.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select DepotDownloader.exe or DepotDownloader.dll.");

        // Build queries use only app and branch, even when a download form is filled.
        if (listBuilds)
            return new DownloadRequest(cli, app, null, null, "", selectedBranch, 8, false, false, true);

        uint? depot = null;
        if (!string.IsNullOrWhiteSpace(DepotId))
        {
            if (!uint.TryParse(DepotId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                value == 0 || value == uint.MaxValue)
                throw new ArgumentException("Enter a valid Depot ID or leave it blank.");
            depot = value;
        }
        ulong? manifest = null;
        if (!string.IsNullOrWhiteSpace(ManifestId))
        {
            if (depot == null)
                throw new ArgumentException("A Manifest ID requires a Depot ID.");
            if (!ulong.TryParse(ManifestId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                value == 0 || value == ulong.MaxValue)
                throw new ArgumentException("Enter a valid unsigned 64-bit Manifest ID.");
            manifest = value;
        }
        if (string.IsNullOrWhiteSpace(Directory))
            throw new ArgumentException("Select an installation directory.");
        if (!int.TryParse(MaxDownloads.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var workers) ||
            workers < 1 || workers > 128)
            throw new ArgumentException("Concurrent chunks must be between 1 and 128.");

        var destination = Path.GetFullPath(Directory.Trim());
        if (File.Exists(destination))
            throw new ArgumentException("The installation directory points to a file.");
        return new DownloadRequest(cli, app, depot, manifest, destination, selectedBranch, workers, Validate, ManifestOnly, false);
    }

    private void HandleEvent(JsonElement item)
    {
        var kind = item.GetProperty("type").GetString();
        // Do not overwrite cancellation status with ordinary late progress events.
        if (cancelRequested && kind is not ("result" or "protocol_error" or "error"))
            return;

        switch (kind)
        {
            case "hello":
                Status = "Connected to frontend protocol v1.";
                break;
            case "auth_started":
                Status = "Connecting anonymously to Steam...";
                break;
            case "authenticated":
                Status = "Connected to Steam.";
                break;
            case "prompt":
            case "qr_challenge":
            case "mobile_confirmation":
                // GUI-03 owns authentication UI. Never display or log raw challenge URLs.
                _ = CancelUnsupportedAuthenticationAsync();
                break;
            case "app_started":
                Status = $"Resolving app {item.GetProperty("appId").GetUInt32()}...";
                break;
            case "depot_manifest":
                Status = $"Loading manifest for depot {item.GetProperty("depotId").GetUInt32()}...";
                Indeterminate = true;
                break;
            case "depot_started":
                Status = $"Preparing depot {item.GetProperty("depotId").GetUInt32()}";
                Percent = 0;
                Indeterminate = true;
                break;
            case "preparation":
                Status = "Preparing local files";
                SetProgress(item, "processedBytes", "totalBytes");
                ProgressText += $" | Files {item.GetProperty("filesReady").GetInt32()}/{item.GetProperty("fileCount").GetInt32()}";
                break;
            case "preparation_completed":
                Status = "Preparation complete; starting transfer";
                SetProgress(item, "reusedBytes", "totalBytes");
                break;
            case "progress":
                Status = "Downloading";
                SetProgress(item, "appCompletedBytes", "appTotalBytes");
                ProgressText += $" | {Bytes(item.GetProperty("cdnBytesPerSecond").GetDouble())}/s";
                break;
            case "depot_completed":
                Status = "Depot completed";
                // The overall result may still be pending for additional depots.
                ProgressText = $"Depot {item.GetProperty("depotId").GetUInt32()} completed.";
                break;
            case "build":
                var app = item.GetProperty("appId").GetUInt32();
                var found = item.GetProperty("found").GetBoolean();
                ProgressText = found ? $"App {app}: build {item.GetProperty("buildId").GetUInt32()}" :
                    $"App {app}: branch not found.";
                AddDiagnostic(ProgressText);
                break;
            case "summary":
                ProgressText = $"Written {Bytes(item.GetProperty("writtenBytes").GetDouble())} | Reused {Bytes(item.GetProperty("reusedBytes").GetDouble())}";
                break;
            case "protocol_error":
            case "error":
                AddDiagnostic(item.GetProperty("message").GetString() ?? "Protocol error.");
                break;
        }
    }

    private async Task CancelUnsupportedAuthenticationAsync()
    {
        AddDiagnostic("This version supports anonymous jobs only. Steam sign-in UI is planned for GUI-03.");
        await CancelAsync();
    }

    private void SetProgress(JsonElement item, string doneKey, string totalKey)
    {
        var done = item.GetProperty(doneKey).GetDouble();
        var total = item.GetProperty(totalKey).GetDouble();
        Indeterminate = total <= 0;
        Percent = total > 0 ? Math.Clamp(done / total * 100, 0, 100) : 0;
        ProgressText = $"{Percent:0.0}% | {Bytes(done)} / {Bytes(total)}";
    }

    private static string Bytes(double value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.00} {units[index]}";
    }

    private void AddDiagnostic(string line)
    {
        lock (logGate)
        {
            if (diagnostics.Count >= 250) diagnostics.Dequeue();
            diagnostics.Enqueue(line.Length > 4096 ? line[..4096] : line);
            logDirty = true;
        }
    }

    private void RefreshLog()
    {
        string snapshot;
        lock (logGate)
        {
            if (!logDirty) return;
            snapshot = string.Join(Environment.NewLine, diagnostics);
            logDirty = false;
        }
        LogText = snapshot;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void RaiseAvailability()
    {
        foreach (var name in new[] { nameof(CanEdit), nameof(CanCancel), nameof(CanForceStop) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
