using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DepotDownloader.Gui;

internal sealed record JobResult(int ExitCode, string Status);

// Owns a single CLI process. Stdout is a strict protocol, stderr is bounded by
// the view model, and stdin remains open until the process exits.
internal sealed class DownloaderProcess
{
    private readonly object gate = new();
    private readonly SemaphoreSlim inputGate = new(1);
    private Process? process;

    public async Task<JobResult> RunAsync(DownloadRequest request, Func<JsonElement, Task> onEvent, Action<string> onDiagnostic)
    {
        var path = request.CliPath;
        var isDll = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo
        {
            FileName = isDll ? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet" : path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (isDll) info.ArgumentList.Add(path);
        foreach (var arg in request.Arguments())
            info.ArgumentList.Add(arg);

        using var child = new Process { StartInfo = info };
        lock (gate)
        {
            if (process != null)
                throw new InvalidOperationException("A download job is already running.");
            if (!child.Start())
                throw new InvalidOperationException("Unable to start DepotDownloader.");
            process = child;
        }

        try
        {
            var events = ReadEventsAsync(child, onEvent);
            var diagnostics = ReadDiagnosticsAsync(child, onDiagnostic);
            var exited = child.WaitForExitAsync();
            await Task.WhenAll(events, diagnostics, exited).ConfigureAwait(false);

            var result = await events.ConfigureAwait(false);
            if (result.ExitCode != child.ExitCode)
                throw new InvalidDataException("The process exit code disagrees with the protocol result.");
            return result;
        }
        finally
        {
            lock (gate)
            {
                TryKill(child);
                process = null;
            }
        }
    }

    private static async Task<JobResult> ReadEventsAsync(Process child, Func<JsonElement, Task> onEvent)
    {
        long sequence = 0;
        JobResult? result = null;
        try
        {
            while (await child.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (result != null)
                    throw new InvalidDataException("Protocol data arrived after the terminal result.");

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("v", out var version) || version.GetInt32() != 1 ||
                    !root.TryGetProperty("seq", out var seq) || seq.GetInt64() != ++sequence)
                    throw new InvalidDataException("Invalid protocol version or event sequence.");

                if (!root.TryGetProperty("type", out var eventType) || eventType.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(eventType.GetString()))
                    throw new InvalidDataException("The protocol event has no valid type.");
                var type = eventType.GetString();
                if (sequence == 1 && (type != "hello" || root.GetProperty("protocol").GetInt32() != 1))
                    throw new InvalidDataException("The CLI did not negotiate frontend protocol v1.");
                if (sequence > 1 && type == "hello")
                    throw new InvalidDataException("Unexpected repeated protocol handshake.");

                if (type == "result")
                {
                    var code = root.GetProperty("exitCode").GetInt32();
                    var status = root.GetProperty("status").GetString();
                    if (status != (code == 0 ? "completed" : code == 130 ? "cancelled" : "failed"))
                        throw new InvalidDataException("Invalid terminal result.");
                    result = new JobResult(code, status!);
                }

                // Do not log or persist raw JSON: future authentication events contain secrets.
                await onEvent(root.Clone()).ConfigureAwait(false);
            }

            return result ?? throw new InvalidDataException("The downloader exited without a terminal result.");
        }
        catch
        {
            TryKill(child);
            throw;
        }
    }

    private static async Task ReadDiagnosticsAsync(Process child, Action<string> onDiagnostic)
    {
        try
        {
            while (await child.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                onDiagnostic(line);
        }
        catch
        {
            TryKill(child);
            throw;
        }
    }

    public Task<bool> CancelAsync() => SendAsync(new { type = "cancel" });

    public Task<bool> RespondAsync(long requestId, string value) =>
        SendAsync(new { type = "response", requestId, value });

    private async Task<bool> SendAsync<T>(T command)
    {
        Process? child;
        lock (gate) child = process;
        if (child == null) return false;

        await inputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate)
            {
                if (!ReferenceEquals(child, process)) return false;
            }
            if (child.HasExited) return false;

            // Serialize only for the private stdin pipe; never write commands to logs.
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(command)).ConfigureAwait(false);
            await child.StandardInput.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
        finally
        {
            inputGate.Release();
        }
    }

    public bool ForceStop()
    {
        lock (gate)
            return process != null && TryKill(process);
    }

    private static bool TryKill(Process child)
    {
        try
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}
