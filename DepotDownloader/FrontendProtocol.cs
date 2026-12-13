// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DepotDownloader;

// Version 1: stdout is exclusively NDJSON, stderr is human-readable diagnostics,
// stdin accepts one JSON command per line. No reflection-based serialization (Native AOT).
static class FrontendProtocol
{
    private static readonly object Gate = new();
    private static readonly CancellationTokenSource Cancellation = new();
    private static Stream output;
    private static long sequence;
    private static long requestSequence;
    private static long pendingId;
    private static TaskCompletionSource<string> pending;
    private static bool finished;
    public static bool Enabled { get; private set; }
    public static CancellationToken Token => Cancellation.Token;

    public static void Start()
    {
        Enabled = true;
        output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        Emit("hello", w => w.WriteNumber("protocol", 1));
        _ = Task.Run(ReadCommandsAsync);
    }

    public static void Emit(string type, Action<Utf8JsonWriter> fields = null)
    {
        if (!Enabled)
            return;

        lock (Gate)
        {
            if (finished)
                return;

            var bytes = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(bytes))
            {
                writer.WriteStartObject();
                writer.WriteNumber("v", 1);
                writer.WriteNumber("seq", ++sequence);
                writer.WriteString("type", type);
                fields?.Invoke(writer);
                writer.WriteEndObject();
                writer.Flush();
            }

            output.Write(bytes.WrittenSpan);
            output.WriteByte((byte)'\n');
            output.Flush();
        }
    }

    public static void Finish(int exitCode)
    {
        lock (Gate)
        {
            Emit("result", w =>
            {
                w.WriteNumber("exitCode", exitCode);
                w.WriteString("status", exitCode == 0 ? "completed" : exitCode == 130 ? "cancelled" : "failed");
            });
            finished = true;
        }
    }

    public static async Task<string> RequestAsync(string kind, string prompt, bool previousIncorrect = false)
    {
        Token.ThrowIfCancellationRequested();
        TaskCompletionSource<string> response;
        lock (Gate)
        {
            if (pending != null)
                throw new InvalidOperationException("An authentication prompt is already pending.");
            pendingId = ++requestSequence;
            pending = response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Emit("prompt", w =>
            {
                w.WriteNumber("requestId", pendingId);
                w.WriteString("kind", kind);
                w.WriteString("message", prompt);
                w.WriteBoolean("previousIncorrect", previousIncorrect);
            });
        }

        try
        {
            return await response.Task.WaitAsync(Token).ConfigureAwait(false);
        }
        finally
        {
            lock (Gate)
            {
                pending = null;
                pendingId = 0;
            }
        }
    }

    private static async Task ReadCommandsAsync()
    {
        try
        {
            while (!Token.IsCancellationRequested)
            {
                var line = await Console.In.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                {
                    Cancellation.Cancel();
                    return;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                    {
                        InvalidCommand();
                        continue;
                    }

                    if (type.GetString() == "cancel")
                    {
                        Cancellation.Cancel();
                        Emit("cancelling");
                        return;
                    }

                    if (type.GetString() == "response" &&
                        root.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.Number &&
                        id.TryGetInt64(out var requestId) &&
                        root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
                    {
                        bool accepted;
                        lock (Gate)
                        {
                            accepted = pending != null && pendingId == requestId &&
                                pending.TrySetResult(value.GetString());
                        }
                        if (!accepted)
                            InvalidCommand();
                    }
                    else
                    {
                        InvalidCommand();
                    }
                }
                catch (JsonException)
                {
                    InvalidCommand();
                }
            }
        }
        catch (IOException)
        {
            Cancellation.Cancel();
        }
    }

    // Never echo malformed input: it could contain a password or Steam Guard code.
    private static void InvalidCommand() => Emit("protocol_error", w => w.WriteString("message", "Invalid or unexpected command."));
}
