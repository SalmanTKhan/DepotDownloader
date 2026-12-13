using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using QRCoder;

namespace DepotDownloader.Gui;

public sealed partial class DownloadViewModel : INotifyPropertyChanged, IDisposable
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
    private int loginModeIndex;
    private string username = "";
    private bool rememberSession;
    private string authMessage = "";
    private string promptMessage = "";
    private string promptKind = "";
    private long? pendingPrompt;
    private bool sendingResponse;
    private Bitmap? qrImage;
    private bool authenticated;
    private bool suppressAuthDiagnostics;
    private int selectedTab;
    private DashboardSnapshot dashboard = new();

    public DownloadViewModel()
    {
        logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        logTimer.Tick += (_, _) => RefreshLog();
        InitializeWorkspace();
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
    public int LoginModeIndex
    {
        get => loginModeIndex;
        set
        {
            if (!Set(ref loginModeIndex, value)) return;
            Notify(nameof(ShowUsername));
            Notify(nameof(ShowRememberSession));
        }
    }
    public bool ShowUsername => LoginModeIndex == 1;
    public bool ShowRememberSession => LoginModeIndex is 1 or 2;
    public string Username { get => username; set => Set(ref username, value ?? ""); }
    public bool RememberSession { get => rememberSession; set => Set(ref rememberSession, value); }
    public string AuthMessage { get => authMessage; private set { if (Set(ref authMessage, value)) Notify(nameof(ShowAuthMessage)); } }
    public bool ShowAuthMessage => !string.IsNullOrEmpty(AuthMessage);
    public string PromptMessage { get => promptMessage; private set => Set(ref promptMessage, value); }
    public bool HasPrompt => pendingPrompt.HasValue;
    public bool CanRespond => IsBusy && HasPrompt && !sendingResponse && !cancelRequested;
    public Bitmap? QrImage
    {
        get => qrImage;
        private set
        {
            var previous = qrImage;
            if (!Set(ref qrImage, value)) return;
            Notify(nameof(HasQr));
            previous?.Dispose();
        }
    }
    public bool HasQr => QrImage != null;
    // The view clears its masked text box whenever the prompt changes.
    public event EventHandler? ClearSecretInput;
    public int SelectedTab { get => selectedTab; set => Set(ref selectedTab, value); }
    public DashboardSnapshot Dashboard { get => dashboard; private set => Set(ref dashboard, value); }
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
    public bool CanEdit => !IsBusy && !queueRunning;
    public bool CanStart => CanEdit && WorkspaceAvailable;
    public bool CanCancel => IsBusy && !cancelRequested;
    public bool CanForceStop => IsBusy && cancelRequested;

    public void SetMessage(string message) => Status = message;

    public async Task StartAsync(bool listBuilds = false)
    {
        if (!CanStart) return;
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

        if (listBuilds)
        {
            await RunJobAsync(request);
            return;
        }

        var job = QueueJob.Create(DefaultJobName(request), request);
        if (!Commit(workspace with { Jobs = [.. workspace.Jobs, job] })) return;
        await RunRecordedJobAsync(job);
    }

    private async Task<QueueStatus> RunJobAsync(DownloadRequest request)
    {
        var listBuilds = request.ListBuilds;
        var outcome = QueueStatus.Failed;
        lock (logGate)
        {
            diagnostics.Clear();
            logDirty = true;
        }
        RefreshLog();
        ResetAuthentication();
        Dashboard = new DashboardSnapshot { Phase = "Connecting", Destination = request.Directory };
        SelectedTab = 1;
        suppressAuthDiagnostics = request.Login != LoginMode.Anonymous;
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
                _ => Status.StartsWith("Steam authentication", StringComparison.Ordinal) || Status.StartsWith("Steam rejected", StringComparison.Ordinal) ? Status :
                    $"Download failed (exit code {result.ExitCode}). See diagnostics."
            };
            outcome = result.Status switch
            {
                "completed" => QueueStatus.Completed,
                "cancelled" => QueueStatus.Cancelled,
                _ => QueueStatus.Failed
            };
            if (result.ExitCode == 0)
                Percent = 100;
            Dashboard = Dashboard.End(result.Status switch
            {
                "completed" => listBuilds ? "Build query complete" : request.ManifestOnly ? "Manifest query complete" : "Completed",
                "cancelled" => "Cancelled",
                _ => "Failed"
            });
        }
        catch (Exception ex)
        {
            // A missing or invalid terminal result is never counted as success.
            outcome = forceStopped ? QueueStatus.Interrupted : QueueStatus.Failed;
            Dashboard = Dashboard.End(forceStopped ? "Force stopped" : "Failed");
            Status = forceStopped ? "Force stopped. Revalidation may be required." :
                $"Downloader did not complete: {ex.GetType().Name}. See diagnostics and check the CLI path.";
        }
        finally
        {
            ResetAuthentication();
            logTimer.Stop();
            RefreshLog();
            Indeterminate = false;
            cancelRequested = false;
            IsBusy = false;
        }
        return outcome;
    }

    public async Task CancelAsync()
    {
        if (!CanCancel) return;
        queueStopRequested = true;
        cancelRequested = true;
        Dashboard = Dashboard.End("Cancelling");
        ResetAuthentication();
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

        if (LoginModeIndex is < 0 or > 2)
            throw new ArgumentException("Select a Steam sign-in method.");
        var login = (LoginMode)LoginModeIndex;
        var account = login == LoginMode.Account ? Username.Trim() : "";
        if (login == LoginMode.Account && (string.IsNullOrWhiteSpace(account) || account.StartsWith('-') || account.Any(char.IsWhiteSpace) || account.Any(char.IsControl)))
            throw new ArgumentException("Enter a valid Steam account name (not your display name).");

        var remember = login != LoginMode.Anonymous && RememberSession;
        // Build queries use only app and branch plus authentication, even when a download form is filled.
        if (listBuilds)
            return new DownloadRequest(cli, app, null, null, "", selectedBranch, 8, false, false, true, login, account, remember);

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
        return new DownloadRequest(cli, app, depot, manifest, destination, selectedBranch, workers, Validate, ManifestOnly, false, login, account, remember);
    }

    private void HandleEvent(JsonElement item)
    {
        var kind = item.GetProperty("type").GetString();
        // Do not overwrite cancellation status with ordinary late progress events.
        if (cancelRequested && kind is not ("result" or "protocol_error" or "error"))
            return;

        var next = Dashboard.Apply(item);
        if (kind is "preparation" or "preparation_completed" or "progress" or "retry" or "depot_completed")
        {
            if (ReferenceEquals(next, Dashboard)) return;
        }
        Dashboard = next;
        switch (kind)
        {
            case "hello":
                Status = "Connected to frontend protocol v1.";
                break;
            case "auth_started":
                Status = "Connecting to Steam...";
                AuthMessage = LoginModeIndex == 0 ? "Connecting anonymously..." : "Waiting for Steam authentication...";
                break;
            case "authenticated":
                ResetAuthentication();
                authenticated = true;
                Volatile.Write(ref suppressAuthDiagnostics, false);
                var accountName = item.TryGetProperty("accountName", out var account) ? account.GetString() : null;
                if (!string.IsNullOrWhiteSpace(accountName))
                    Username = accountName;
                Status = string.IsNullOrWhiteSpace(accountName) ? "Connected to Steam." : $"Connected to Steam as {accountName}.";
                break;
            case "auth_failed":
                ResetAuthentication();
                AuthMessage = (item.TryGetProperty("reason", out var reason) ? reason.GetString() : null) switch
                {
                    "token_rejected" => "Steam rejected the remembered session. Start again with Remember session off, or choose QR login.",
                    "service_unavailable" => "Steam authentication service is temporarily unavailable. Try again later.",
                    _ => "Steam authentication failed. Check your credentials or try QR login."
                };
                // Keep the safe, structured explanation in the status, not raw logs.
                Status = AuthMessage;
                break;
            case "prompt":
                SelectedTab = 1;
                authenticated = false;
                Volatile.Write(ref suppressAuthDiagnostics, true);
                ShowPrompt(item);
                break;
            case "qr_challenge":
                if (authenticated) break;
                SelectedTab = 1;
                ClearPrompt();
                ShowQr(item.GetProperty("url").GetString() ?? "");
                break;
            case "mobile_confirmation":
                if (authenticated) break;
                AuthMessage = "Approve this sign-in in the Steam Mobile app, or wait for a Steam Guard prompt.";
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
                Indeterminate = false;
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
                Indeterminate = false;
                ProgressText = $"Written {Bytes(item.GetProperty("writtenBytes").GetDouble())} | Reused {Bytes(item.GetProperty("reusedBytes").GetDouble())}";
                break;
            case "protocol_error":
            case "error":
                AddDiagnostic(item.GetProperty("message").GetString() ?? "Protocol error.");
                break;
        }
    }

    private void ShowPrompt(JsonElement item)
    {
        var kind = item.GetProperty("kind").GetString();
        if (kind is not ("password" or "device_code" or "email_code"))
            throw new InvalidDataException("Unsupported Steam authentication prompt.");
        QrImage = null;
        ClearPrompt();
        promptKind = kind;
        pendingPrompt = item.GetProperty("requestId").GetInt64();
        var message = kind switch
        {
            "password" => "Enter your Steam account password.",
            "device_code" => "Enter the code from your Steam Guard authenticator.",
            _ => "Enter the Steam Guard code sent to your email."
        };
        PromptMessage = item.TryGetProperty("previousIncorrect", out var previous) && previous.GetBoolean()
            ? "The previous code was incorrect. " + message : message;
        AuthMessage = "Steam sign-in requires your input.";
        Notify(nameof(HasPrompt));
        Notify(nameof(CanRespond));
    }

    private void ShowQr(string url)
    {
        // The challenge is sensitive and ephemeral; never expose it in text or logs.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            url.Length > 4096)
            throw new InvalidDataException("Invalid Steam QR challenge.");
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        using var renderer = new PngByteQRCode(data);
        using var stream = new MemoryStream(renderer.GetGraphic(8));
        QrImage = new Bitmap(stream);
        AuthMessage = "Scan the QR code with the Steam Mobile app and approve sign-in. The code refreshes automatically.";
    }

    public async Task RespondAsync(string value)
    {
        if (!CanRespond || pendingPrompt is not long id) return;
        if (promptKind != "password") value = value.Trim();
        if (string.IsNullOrEmpty(value))
        {
            AuthMessage = "Enter the requested password or code.";
            return;
        }
        sendingResponse = true;
        Notify(nameof(CanRespond));
        ClearSecretInput?.Invoke(this, EventArgs.Empty);
        try
        {
            var sent = await downloader.RespondAsync(id, value);
            // A newer prompt may have arrived before the pipe write completes.
            if (pendingPrompt != id) return;
            if (sent)
            {
                ClearPrompt();
                AuthMessage = "Waiting for Steam to verify your sign-in...";
            }
            else
                AuthMessage = "Could not submit the response. Retry or cancel this job.";
        }
        finally
        {
            sendingResponse = false;
            Notify(nameof(CanRespond));
        }
    }

    private void ClearPrompt()
    {
        pendingPrompt = null;
        promptKind = "";
        PromptMessage = "";
        ClearSecretInput?.Invoke(this, EventArgs.Empty);
        Notify(nameof(HasPrompt));
        Notify(nameof(CanRespond));
    }

    private void ResetAuthentication()
    {
        ClearPrompt();
        QrImage = null;
        AuthMessage = "";
        authenticated = false;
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
        // During account authentication, third-party diagnostics can contain sensitive
        // values. Only locally generated authentication messages are shown separately.
        if (Volatile.Read(ref suppressAuthDiagnostics)) return;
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

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void RaiseAvailability()
    {
        foreach (var name in new[] { nameof(CanEdit), nameof(CanStart), nameof(CanCancel), nameof(CanForceStop), nameof(CanRespond), nameof(CanManageWorkspace), nameof(CanRunQueue), nameof(CanUseProfile), nameof(CanUseJob), nameof(CanRetryJob), nameof(CanMoveJob), nameof(CanRemoveJob) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
