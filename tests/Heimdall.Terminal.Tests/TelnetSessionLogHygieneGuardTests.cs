/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Text;
using Heimdall.Core.Logging;

namespace Heimdall.Terminal.Tests;

/// <summary>
/// The global <see cref="FileLogger"/> has one instance, so a class that re-points it must not
/// run beside another that is reading its own log.
/// </summary>
[CollectionDefinition(TelnetLogFileCollection.Name, DisableParallelization = true)]
public sealed class TelnetLogFileCollection
{
    public const string Name = "Telnet session log file";
}

/// <summary>
/// Fails when a log line of the Telnet session carries an exception message, and pins on real
/// failures that the line it writes names the exception type and HResult.
/// </summary>
/// <remarks>
/// A socket or dispose failure message can name the remote host, the port or library English, and
/// a Telnet target is a user-chosen host. The log therefore keeps the exception type and its
/// HResult only. The absence of a message is checked on the source, with a floor on the number of
/// log lines so the sweep cannot pass over an empty set. The presence of the type and HResult is
/// asserted behaviourally, on the lines the read, write and teardown failures actually log, so a
/// statement folded behind a false condition fails it. Keepalive (TelnetSession.cs:230), Dispose
/// client (:316) and CleanupFailedStart (:329-330) are covered by the absence scan only, because
/// those failures cannot be provoked from a test.
/// </remarks>
[Collection(TelnetLogFileCollection.Name)]
public sealed class TelnetSessionLogHygieneGuardTests
{
    private const string SourceRelativePath = "src/Heimdall.Terminal/TelnetSession.cs";

    private const string LogCallToken = "FileLogger.";

    private const int MinimumLogLines = 8;

    private const int FaultHResult = unchecked((int)0x8007001F);

    private const string FaultMessage = "secret-host.example:2323 refused";

    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    [Fact]
    public void NoLogLineCarriesAnExceptionMessage()
    {
        string[] lines = ReadSource();
        List<string> violations = [];
        int logLines = 0;

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (!line.Contains(LogCallToken, StringComparison.Ordinal))
            {
                continue;
            }

            logLines++;
            bool messageFree = !line.Contains(".Message", StringComparison.Ordinal)
                && !line.Contains("ex.ToString", StringComparison.Ordinal)
                && !line.Contains("{ex}", StringComparison.Ordinal);

            if (!messageFree)
            {
                violations.Add($"  {SourceRelativePath}:{index + 1} - {line.Trim()}");
            }
        }

        Assert.True(
            logLines >= MinimumLogLines,
            $"Expected at least {MinimumLogLines} log lines in {SourceRelativePath}, found {logLines}.");
        Assert.True(
            violations.Count == 0,
            "A Telnet session log line carries an exception message; log ex.GetType().Name and "
            + "ex.HResult only:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public async Task WriteFailure_LogsTheTypeAndHResultButNotTheMessage()
    {
        using FaultyStream stream = new(failWrite: true, failRead: false, failClose: false);

        string log = await RunAsync(
            session =>
            {
                session.StartOnStream(stream);
                session.Write("x");
                return Task.CompletedTask;
            },
            "[TelnetSession] Write:",
            pollForMarker: true);

        AssertLineNamesTypeAndHResultOnly(log, "[TelnetSession] Write:");
    }

    [Fact]
    public async Task ReadFailure_LogsTheTypeAndHResultButNotTheMessage()
    {
        using FaultyStream stream = new(failWrite: false, failRead: true, failClose: false);

        string log = await RunAsync(
            async session =>
            {
                TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
                session.ProcessExited += _ => exited.TrySetResult();
                session.StartOnStream(stream);

                // The read loop logs before it fires the exit, so the exit is the bounded signal.
                await exited.Task.WaitAsync(Backstop);
            },
            "[TelnetSession] ReadLoop:",
            pollForMarker: false);

        AssertLineNamesTypeAndHResultOnly(log, "[TelnetSession] ReadLoop:");
    }

    [Fact]
    public async Task TeardownFailure_LogsTheTypeAndHResultButNotTheMessage()
    {
        // Not disposed here: closing this stream throws by design, and the session already did it.
        FaultyStream stream = new(failWrite: false, failRead: false, failClose: true);

        string log = await RunAsync(
            session =>
            {
                session.StartOnStream(stream);
                session.Dispose();
                return Task.CompletedTask;
            },
            "[TelnetSession] Dispose stream:",
            pollForMarker: false);

        AssertLineNamesTypeAndHResultOnly(log, "[TelnetSession] CloseConnection:");
        AssertLineNamesTypeAndHResultOnly(log, "[TelnetSession] Dispose stream:");
    }

    private static async Task<string> RunAsync(
        Func<TelnetSession, Task> scenario,
        string awaitedMarker,
        bool pollForMarker)
    {
        string directory = Path.Combine(Path.GetTempPath(), "heimdall-telnet-log-" + Guid.NewGuid().ToString("N"));
        bool previousLoggingEnabled = FileLogger.IsEnabled;
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(directory, flushIntervalMs: 60000);
        try
        {
            using TelnetSession session = new("unused.invalid", 23);
            await scenario(session);

            DateTime deadline = DateTime.UtcNow + Backstop;
            while (true)
            {
                FileLogger.Flush();
                string log = ReadLog(directory);
                if (log.Contains(awaitedMarker, StringComparison.Ordinal))
                {
                    return log;
                }

                if (!pollForMarker || DateTime.UtcNow >= deadline)
                {
                    Assert.Fail($"The log never carried '{awaitedMarker}'. What was logged:{Environment.NewLine}{log}");
                }

                await Task.Delay(PollInterval);
            }
        }
        finally
        {
            FileLogger.SetEnabled(previousLoggingEnabled);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: the logger may still hold the file for a moment.
            }
        }
    }

    private static string ReadLog(string directory)
    {
        StringBuilder text = new();
        foreach (string file in Directory.GetFiles(directory))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream);
            _ = text.Append(reader.ReadToEnd());
        }

        return text.ToString();
    }

    private static void AssertLineNamesTypeAndHResultOnly(string log, string marker)
    {
        string expectedTail = $"{nameof(IOException)} HResult=0x{FaultHResult:X8}";
        string line = log
            .Split('\n')
            .First(candidate => candidate.Contains(marker, StringComparison.Ordinal));

        Assert.EndsWith(expectedTail, line.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain(FaultMessage, log, StringComparison.Ordinal);
    }

    private sealed class FaultyStream(bool failWrite, bool failRead, bool failClose) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (failRead)
            {
                throw new IOException(FaultMessage, FaultHResult);
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            failWrite ? throw new IOException(FaultMessage, FaultHResult) : ValueTask.CompletedTask;

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (failClose && disposing)
            {
                throw new IOException(FaultMessage, FaultHResult);
            }

            base.Dispose(disposing);
        }
    }

    private static string[] ReadSource()
    {
        string path = Path.Combine(
            FindRepoRoot(),
            SourceRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Source file not found: {path}");
        return File.ReadAllLines(path);
    }

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Heimdall.slnx")))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException(
            "Cannot find repository root containing Heimdall.slnx from test binary directory: "
            + AppContext.BaseDirectory);
    }
}
