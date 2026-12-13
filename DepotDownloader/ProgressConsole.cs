// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.IO;
using System.Text;
using Spectre.Console;

namespace DepotDownloader
{
    // Keep the transient status separate from ordinary output, including Steam callbacks and retry logs.
    // Both console writers share one gate so a message cannot be written halfway through a redraw.
    sealed class ProgressConsole : IDisposable
    {
        private readonly object gate = new();
        private readonly TextWriter output = Console.Out;
        private readonly TextWriter error = Console.Error;
        private int rows;
        private bool atLineStart = true;
        private bool disposed;

        public bool Interactive { get; }

        public ProgressConsole(bool enabled)
        {
            if (!enabled || Console.IsOutputRedirected || Console.IsErrorRedirected ||
                Console.IsInputRedirected || Environment.GetEnvironmentVariable("TERM") == "dumb")
                return;

            try
            {
                var (supportsAnsi, legacyConsole) = AnsiDetector.Detect(stdError: false, upgrade: true);
                Interactive = supportsAnsi && !legacyConsole && Console.WindowWidth >= 40;
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
            {
                return;
            }

            if (Interactive)
            {
                Console.SetOut(new LogWriter(this, output));
                Console.SetError(new LogWriter(this, error));
            }
        }

        public void Show(string plain, string[] lines)
        {
            lock (gate)
            {
                if (disposed)
                    return;

                if (!Interactive)
                {
                    output.WriteLine(plain);
                    return;
                }

                if (!atLineStart)
                    return; // Do not overwrite a partially written diagnostic line.

                Clear();
                int width;
                try
                {
                    width = Console.WindowWidth - 1;
                    if (width < 39 || Console.WindowHeight <= lines.Length)
                    {
                        output.WriteLine(plain);
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
                {
                    output.WriteLine(plain);
                    return;
                }

                foreach (var line in lines)
                {
                    if (rows > 0)
                        output.WriteLine();

                    // Remove control characters from manifest filenames before rendering terminal status.
                    var safe = new StringBuilder(Math.Min(width, line.Length));
                    foreach (var character in line)
                    {
                        if (safe.Length >= width)
                            break;
                        safe.Append(char.IsControl(character) ? ' ' : character);
                    }
                    output.Write(safe.ToString());
                    rows++;
                }
                output.Flush();
            }
        }

        private void Clear()
        {
            if (rows == 0)
                return;

            output.Write("\r\u001b[2K");
            for (var i = 1; i < rows; i++)
                output.Write("\u001b[1A\r\u001b[2K");
            rows = 0;
        }

        private void Write(TextWriter writer, string value, bool newline)
        {
            lock (gate)
            {
                // The existing Windows taskbar progress is an OSC command, not a log line.
                if (!newline && value != null && value.StartsWith("\u001b]9;4;", StringComparison.Ordinal) &&
                    value.EndsWith('\u0007'))
                {
                    writer.Write(value);
                    return;
                }

                if (!disposed)
                    Clear();

                if (newline)
                {
                    writer.WriteLine(value);
                    atLineStart = true;
                }
                else if (!string.IsNullOrEmpty(value))
                {
                    writer.Write(value);
                    atLineStart = value.EndsWith('\n');
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                if (Interactive)
                {
                    Clear();
                    output.Flush();
                    Console.SetOut(output);
                    Console.SetError(error);
                }
                disposed = true;
            }
        }

        private sealed class LogWriter(ProgressConsole owner, TextWriter writer) : TextWriter
        {
            public override Encoding Encoding => writer.Encoding;
            public override void Write(char value) => owner.Write(writer, value.ToString(), false);
            public override void Write(string value) => owner.Write(writer, value, false);
            public override void Write(char[] buffer, int index, int count) =>
                owner.Write(writer, new string(buffer, index, count), false);
            public override void Write(ReadOnlySpan<char> buffer) => owner.Write(writer, buffer.ToString(), false);
            public override void WriteLine() => owner.Write(writer, null, true);
            public override void WriteLine(string value) => owner.Write(writer, value, true);
            public override void Flush()
            {
                lock (owner.gate)
                    writer.Flush();
            }
        }
    }
}
