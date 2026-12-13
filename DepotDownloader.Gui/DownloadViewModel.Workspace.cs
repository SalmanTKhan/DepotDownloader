using System.Globalization;
using System.Text.Json;

namespace DepotDownloader.Gui;

public sealed partial class DownloadViewModel
{
    private WorkspaceStore? workspaceStore;
    private WorkspaceState workspace = new();
    private bool workspaceFaulted;
    private bool queueRunning;
    private bool queueStopRequested;
    private string workspaceMessage = "";
    private string profileName = "";
    private SavedProfile? selectedProfile;
    private QueueJob? selectedJob;

    public bool WorkspaceAvailable => workspaceStore != null && !workspaceFaulted;
    public bool CanManageWorkspace => CanEdit && WorkspaceAvailable;
    public bool CanRunQueue => CanManageWorkspace && workspace.Jobs.Any(j => j.Status == QueueStatus.Pending);
    public bool CanUseProfile => CanManageWorkspace && SelectedProfile != null;
    public bool CanUseJob => CanManageWorkspace && SelectedJob != null;
    public bool CanRetryJob => CanUseJob && SelectedJob!.Status is QueueStatus.Failed or QueueStatus.Cancelled or QueueStatus.Interrupted;
    public bool CanMoveJob => CanUseJob && SelectedJob!.Status == QueueStatus.Pending;
    public bool CanRemoveJob => CanUseJob && SelectedJob!.Status != QueueStatus.Running;
    public bool QueueRunning => queueRunning;
    public bool HasHistory => workspace.Jobs.Any(j => j.Status is not (QueueStatus.Pending or QueueStatus.Running));
    public string WorkspaceMessage { get => workspaceMessage; private set => Set(ref workspaceMessage, value); }
    public string QueueOverview => $"{workspace.Jobs.Count(j => j.Status == QueueStatus.Pending)} pending · " +
        $"{workspace.Jobs.Count(j => j.Status == QueueStatus.Completed)} completed · " +
        $"{workspace.Jobs.Count(j => j.Status is QueueStatus.Failed or QueueStatus.Interrupted or QueueStatus.Cancelled)} need attention";
    public string ProfileName { get => profileName; set => Set(ref profileName, value ?? ""); }
    public IReadOnlyList<SavedProfile> Profiles => workspace.Profiles;
    public IReadOnlyList<QueueJob> Jobs => workspace.Jobs;

    public SavedProfile? SelectedProfile
    {
        get => selectedProfile;
        set
        {
            if (!Set(ref selectedProfile, value)) return;
            Notify(nameof(CanUseProfile));
        }
    }
    public QueueJob? SelectedJob
    {
        get => selectedJob;
        set
        {
            if (!Set(ref selectedJob, value)) return;
            foreach (var name in new[] { nameof(CanUseJob), nameof(CanRetryJob), nameof(CanMoveJob), nameof(CanRemoveJob) })
                Notify(name);
        }
    }

    private void InitializeWorkspace()
    {
        try
        {
            workspaceStore = new WorkspaceStore(WorkspaceStore.DefaultDirectory);
            var loaded = workspaceStore.Load();
            var recovered = loaded.RecoverInterrupted();
            if (loaded.Jobs.Any(j => j.Status == QueueStatus.Running))
            {
                workspaceStore.Save(recovered);
                WorkspaceMessage = "An interrupted job was recovered. Select Retry to queue it again.";
            }
            else
                WorkspaceMessage = "Profiles and queue are saved locally. Jobs never start automatically on launch.";
            workspace = recovered;
            if (!string.IsNullOrWhiteSpace(workspace.PreferredCliPath))
                CliPath = workspace.PreferredCliPath;
            MaxDownloads = workspace.DefaultWorkers.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            workspaceStore?.Dispose();
            workspaceStore = null;
            WorkspaceMessage = $"Workspace unavailable ({ex.GetType().Name}). Close other GUI instances or inspect the workspace file. Downloads are disabled to protect saved state.";
            Status = WorkspaceMessage;
        }
    }

    private void Publish(WorkspaceState state)
    {
        var profileId = SelectedProfile?.Id;
        var jobId = SelectedJob?.Id;
        workspace = state;
        Notify(nameof(Profiles));
        Notify(nameof(Jobs));
        SelectedProfile = workspace.Profiles.FirstOrDefault(p => p.Id == profileId);
        SelectedJob = workspace.Jobs.FirstOrDefault(j => j.Id == jobId);
        Notify(nameof(QueueOverview));
        Notify(nameof(HasHistory));
        Notify(nameof(WorkspaceAvailable));
        Notify(nameof(QueueRunning));
        RaiseAvailability();
    }

    private bool Commit(WorkspaceState next)
    {
        if (!WorkspaceAvailable) return false;
        try
        {
            workspaceStore!.Save(next);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            WorkspaceMessage = $"Unable to save workspace ({ex.GetType().Name}). No additional job will start.";
            Status = WorkspaceMessage;
            return false;
        }
        Publish(next);
        return true;
    }

    private DownloadRequest? Capture()
    {
        try { return CreateRequest(false); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Status = ex.Message;
            return null;
        }
    }

    private static string DefaultJobName(DownloadRequest request) =>
        $"App {request.AppId} · {request.ManifestId?.ToString(CultureInfo.InvariantCulture) ?? "latest"}";

    private void ApplyRequest(DownloadRequest request)
    {
        CliPath = request.CliPath;
        AppId = request.AppId.ToString(CultureInfo.InvariantCulture);
        DepotId = request.DepotId?.ToString(CultureInfo.InvariantCulture) ?? "";
        ManifestId = request.ManifestId?.ToString(CultureInfo.InvariantCulture) ?? "";
        Directory = request.Directory;
        Branch = request.Branch;
        MaxDownloads = request.MaxDownloads.ToString(CultureInfo.InvariantCulture);
        Validate = request.Validate;
        ManifestOnly = request.ManifestOnly;
        LoginModeIndex = (int)request.Login;
        Username = request.Username;
        RememberSession = request.RememberSession;
    }

    public void SaveSettings()
    {
        if (!CanManageWorkspace) return;
        if (!int.TryParse(MaxDownloads.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var workers) ||
            workers is < 1 or > 128 || string.IsNullOrWhiteSpace(CliPath))
        {
            Status = "Specify a CLI path and a worker count from 1 to 128.";
            return;
        }
        string path;
        try { path = Path.GetFullPath(CliPath.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Status = "Invalid CLI path.";
            return;
        }
        if (!File.Exists(path))
        {
            Status = "The selected CLI file does not exist.";
            return;
        }
        if (Commit(workspace with { PreferredCliPath = path, DefaultWorkers = workers }))
            Status = "Default CLI path and worker count saved.";
    }

    public void SaveProfile(bool replaceSelected)
    {
        if (!CanManageWorkspace || (replaceSelected && SelectedProfile == null)) return;
        var name = ProfileName.Trim();
        if (name.Length is < 1 or > 120 || name.Any(char.IsControl))
        {
            Status = "Enter a profile name (1–120 characters).";
            return;
        }
        var request = Capture();
        if (request == null) return;
        var id = replaceSelected ? SelectedProfile!.Id : Guid.NewGuid();
        if (workspace.Profiles.Any(p => p.Id != id && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Status = "A profile with that name exists. Choose a different name or update the selected profile.";
            return;
        }
        var profile = new SavedProfile(id, name, request);
        SavedProfile[] profiles = replaceSelected ? workspace.Profiles.Select(p => p.Id == id ? profile : p).ToArray() :
            [.. workspace.Profiles, profile];
        if (Commit(workspace with { Profiles = profiles }))
        {
            SelectedProfile = profile;
            Status = $"Profile '{name}' saved.";
        }
    }

    public void LoadProfile()
    {
        if (!CanUseProfile) return;
        ApplyRequest(SelectedProfile!.Request);
        ProfileName = SelectedProfile.Name;
        SelectedTab = 0;
        Status = "Profile loaded. Review the destination before starting.";
    }

    public void DuplicateProfile()
    {
        if (!CanUseProfile) return;
        var source = SelectedProfile!;
        var suffix = 1;
        string name;
        do
        {
            var ending = suffix == 1 ? " (copy)" : $" (copy {suffix})";
            name = source.Name[..Math.Min(source.Name.Length, 120 - ending.Length)] + ending;
            suffix++;
        } while (workspace.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        var duplicate = source with { Id = Guid.NewGuid(), Name = name };
        if (Commit(workspace with { Profiles = [.. workspace.Profiles, duplicate] }))
        {
            SelectedProfile = duplicate;
            ProfileName = duplicate.Name;
            Status = "Profile duplicated.";
        }
    }

    public void RemoveProfile()
    {
        if (!CanUseProfile) return;
        var id = SelectedProfile!.Id;
        if (Commit(workspace with { Profiles = workspace.Profiles.Where(p => p.Id != id).ToArray() }))
            Status = "Profile removed. Downloaded files are unchanged.";
    }

    public void EnqueueCurrent()
    {
        if (!CanManageWorkspace) return;
        var request = Capture();
        if (request != null) Enqueue(DefaultJobName(request), request);
    }

    public void EnqueueProfile()
    {
        if (CanUseProfile) Enqueue(SelectedProfile!.Name, SelectedProfile.Request);
    }

    private void Enqueue(string name, DownloadRequest request)
    {
        var job = QueueJob.Create(name, request);
        if (Commit(workspace with { Jobs = [.. workspace.Jobs, job] }))
        {
            SelectedJob = job;
            SelectedTab = 3;
            Status = "Job queued. Select Run queue when ready.";
        }
    }

    public void LoadJob()
    {
        if (!CanUseJob) return;
        ApplyRequest(SelectedJob!.Request);
        SelectedTab = 0;
        Status = "Job configuration loaded. Review the destination before starting.";
    }

    public void RetryJob()
    {
        if (!CanRetryJob) return;
        // Keep the prior attempt as history. The new immutable request is appended.
        Enqueue(SelectedJob!.Name, SelectedJob.Request);
    }

    public void MoveJob(int direction)
    {
        if (!CanMoveJob || direction is not (-1 or 1)) return;
        var jobs = workspace.Jobs.ToArray();
        var index = Array.FindIndex(jobs, j => j.Id == SelectedJob!.Id);
        if (index < 0) return;
        for (var other = index + direction; other >= 0 && other < jobs.Length; other += direction)
        {
            if (jobs[other].Status != QueueStatus.Pending) continue;
            (jobs[index], jobs[other]) = (jobs[other], jobs[index]);
            if (Commit(workspace with { Jobs = jobs }))
                Status = "Queue order updated.";
            return;
        }
    }

    public void RemoveJob()
    {
        if (!CanRemoveJob) return;
        var id = SelectedJob!.Id;
        if (Commit(workspace with { Jobs = workspace.Jobs.Where(j => j.Id != id).ToArray() }))
            Status = "Job record removed. Downloaded files are unchanged.";
    }

    public void ClearHistory()
    {
        if (!CanManageWorkspace) return;
        if (Commit(workspace with { Jobs = workspace.Jobs.Where(j => j.Status is QueueStatus.Pending or QueueStatus.Running).ToArray() }))
            Status = "Finished history cleared. Downloaded files are unchanged.";
    }

    public async Task RunQueueAsync()
    {
        if (!CanRunQueue) return;
        queueRunning = true;
        queueStopRequested = false;
        Notify(nameof(QueueRunning));
        RaiseAvailability();
        try
        {
            while (!queueStopRequested && WorkspaceAvailable)
            {
                var job = workspace.Jobs.FirstOrDefault(j => j.Status == QueueStatus.Pending);
                if (job == null) break;
                if (!await RunRecordedJobAsync(job)) break;
            }
        }
        finally
        {
            queueRunning = false;
            Notify(nameof(QueueRunning));
            RaiseAvailability();
        }
    }

    private async Task<bool> RunRecordedJobAsync(QueueJob job)
    {
        var running = job with { Status = QueueStatus.Running, StartedUtc = DateTimeOffset.UtcNow };
        if (!Commit(workspace.ReplaceJob(running))) return false;

        QueueStatus outcome;
        var ran = false;
        try
        {
            // Revalidate persisted arguments and paths before launching. No shell interpolation.
            ApplyRequest(job.Request);
            var request = CreateRequest(false);
            if (request != job.Request)
                throw new ArgumentException("Saved job configuration changed or is invalid. Load it and create a new job.");
            ran = true;
            outcome = await RunJobAsync(request);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Status = $"Job configuration is invalid: {ex.Message}";
            outcome = QueueStatus.Failed;
        }

        var finished = running with
        {
            Status = outcome, FinishedUtc = DateTimeOffset.UtcNow, Outcome = Status,
            WrittenBytes = ran && Dashboard.HasSummary ? Dashboard.Written : null,
            ReusedBytes = ran && Dashboard.HasSummary ? Dashboard.Reused : null,
            ElapsedSeconds = ran && Dashboard.HasSummary ? Dashboard.Elapsed : null
        };
        var next = workspace.ReplaceJob(finished);
        if (!Commit(next))
        {
            // Disk still records Running. Never silently launch another job after
            // losing the durable outcome; a subsequent launch recovers it.
            workspaceFaulted = true;
            Publish(next);
            WorkspaceMessage = "The result could not be saved. Close and reopen the GUI after fixing storage; the prior job will be recovered as interrupted.";
            Status = WorkspaceMessage;
            return false;
        }
        return outcome == QueueStatus.Completed;
    }

    public void Dispose()
    {
        logTimer.Stop();
        workspaceStore?.Dispose();
        workspaceStore = null;
    }
}
