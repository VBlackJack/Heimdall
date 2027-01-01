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

using System.IO;
using System.Text;
using FluentAssertions;
using Heimdall.App.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Heimdall.App.Tests;

/// <summary>
/// Unit tests for <see cref="SessionLogService"/>: header/footer, no-op safety, UTF-8/ANSI
/// handling across chunk boundaries, size rollover, cross-session concurrency, and disposal.
/// </summary>
public sealed class SessionLogServiceTests : IDisposable
{
    private readonly List<string> _tempDirectories = [];

    private static string Localize(string key) => key switch
    {
        "SessionLogHeader" => "HEADER ts={0} proto={1} host={2} title={3}",
        "SessionLogFooter" => "FOOTER ts={0} dur={1}",
        "LogSessionLogRollover" => "ROLLOVER {0}",
        "LogSessionLogWriteError" => "WRITEERR {0}: {1}",
        _ => key
    };

    private string NewTempDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "HeimdallSessionLogTests",
            Guid.NewGuid().ToString("N"));
        _tempDirectories.Add(path);
        return path;
    }

    private SessionLogService CreateService(string rootDirectory, SessionLogOptions options)
    {
        return new SessionLogService(
            rootDirectory,
            options,
            NullLogger<SessionLogService>.Instance,
            Localize);
    }

    private static SessionLogContext Context(string sessionKey, DateTime startedUtc)
    {
        return new SessionLogContext(sessionKey, "SSH", "host.example", "host.example (admin)", startedUtc);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    // Reads a transcript even while its writer still holds the file open (live tailing): the writer
    // keeps a write handle, so a reader must allow FileShare.ReadWrite to coexist with it.
    private static string ReadAllSharedText(string path)
    {
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void PruneExpiredTranscripts_DeletesOnlyTranscriptsPastTheRetention()
    {
        string root = NewTempDirectory();
        Directory.CreateDirectory(root);
        DateTime now = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);
        string expired = Transcript(root, "SSH_old.example_20260801_101500.log", now.AddDays(-40));
        string expiredContinuation = Touch(root, "SSH_old.example_20260801_101500.2.log", now.AddDays(-40));
        string recent = Transcript(root, "SSH_new.example_20260930_080000.log", now.AddDays(-5));
        string eventLog = Touch(root, "session-events.log", now.AddDays(-400));
        string unrelated = Touch(root, "notes.log", now.AddDays(-400));
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        int deleted = service.PruneExpiredTranscripts(30, now);

        deleted.Should().Be(2);
        File.Exists(expired).Should().BeFalse();
        File.Exists(expiredContinuation).Should().BeFalse();
        File.Exists(recent).Should().BeTrue();
        File.Exists(eventLog).Should().BeTrue("the shared event log is not a transcript");
        File.Exists(unrelated).Should().BeTrue();
    }

    [Fact]
    public void PruneExpiredTranscripts_ZeroDays_KeepsEverything()
    {
        string root = NewTempDirectory();
        Directory.CreateDirectory(root);
        DateTime now = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);
        string ancient = Transcript(root, "SSH_old.example_20200101_000000.log", now.AddYears(-6));
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        service.PruneExpiredTranscripts(0, now).Should().Be(0);
        File.Exists(ancient).Should().BeTrue("retention is off unless the user sets a number of days");
    }

    [Fact]
    public void PruneExpiredTranscripts_NeverDeletesATranscriptStillBeingWritten()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());
        string? active = service.StartSession(Context("s1", DateTime.UtcNow));
        active.Should().NotBeNull();

        service.PruneExpiredTranscripts(1, DateTime.UtcNow.AddDays(30)).Should().Be(0);
        File.Exists(active!).Should().BeTrue();
    }

    private static string Touch(string root, string name, DateTime lastWriteUtc, string content = "x")
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    // What every transcript this service writes opens with.
    private static string Transcript(string root, string name, DateTime lastWriteUtc)
        => Touch(root, name, lastWriteUtc, "===== Session started 2026-08-01 | SSH | host x | x =====\n");

    [Fact]
    public void PruneExpiredTranscripts_LeavesAnotherToolsLogThatMerelyLooksLikeATranscript()
    {
        string root = NewTempDirectory();
        Directory.CreateDirectory(root);
        DateTime now = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);
        string putty = Touch(root, "srv01_20260105_143000.log", now.AddDays(-200), "=~=~=~=~=~=~= PuTTY log =~=~=~=~=~=~=\n");
        string ours = Transcript(root, "SSH_srv01_20260105_143000.log", now.AddDays(-200));
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        service.PruneExpiredTranscripts(30, now).Should().Be(1);

        File.Exists(putty).Should().BeTrue("a file this service did not write is never its to delete");
        File.Exists(ours).Should().BeFalse();
    }

    [Fact]
    public void PruneExpiredTranscripts_KeepsATranscriptWhoseContinuationIsStillRecent()
    {
        string root = NewTempDirectory();
        Directory.CreateDirectory(root);
        DateTime now = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);
        string first = Transcript(root, "SSH_long.example_20260801_101500.log", now.AddDays(-40));
        string continuation = Touch(root, "SSH_long.example_20260801_101500.1.log", now.AddDays(-2));
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        service.PruneExpiredTranscripts(30, now).Should().Be(0);

        File.Exists(first).Should().BeTrue("its last part is still within the retention");
        File.Exists(continuation).Should().BeTrue();
    }

    [Theory]
    [InlineData("SSH_host_20260105_143000", "SSH_host_20260105_143000.log")]
    [InlineData("SSH_host_20260105_143000", "SSH_host_20260105_143000.3.log")]
    [InlineData("SSH_srv.corp.local_20260105_143000", "SSH_srv.corp.local_20260105_143000.log")]
    public void TranscriptStem_GroupsAFileWithItsContinuations(string expectedStem, string name)
    {
        SessionLogService.TranscriptStem(Path.Combine("dir", name)).Should().Be(Path.Combine("dir", expectedStem));
    }

    [Fact]
    public void IsHeimdallTranscript_AcceptsTheHeaderAfterAByteOrderMark()
    {
        string root = NewTempDirectory();
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "SSH_x_20260105_143000.log");
        File.WriteAllText(path, "===== Session started =====\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        SessionLogService.IsHeimdallTranscript(path).Should().BeTrue();
    }

    [Fact]
    public void StartSession_FileNameNeverCarriesTheUserName()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        string? path = service.StartSession(new SessionLogContext(
            "s1",
            "SSH",
            "alice@corp.example@host.example:22",
            "host.example",
            DateTime.UtcNow));

        path.Should().NotBeNull();
        string name = Path.GetFileName(path!);
        name.Should().NotContain("alice").And.NotContain("corp.example");
        name.Should().StartWith("SSH_host.example");

        // The header, inside the restricted file, still says who connected.
        ReadAllSharedText(path!).Should().Contain("alice@corp.example@host.example:22");
    }

    [Fact]
    public void StartSession_CreatesFileWithHeader_AndStopWritesFooterWithDuration()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        DateTime started = DateTime.UtcNow.AddSeconds(-3);
        string? path = service.StartSession(Context("s1", started));

        path.Should().NotBeNull();
        File.Exists(path!).Should().BeTrue();

        string afterStart = ReadAllSharedText(path!);
        afterStart.Should().Contain("HEADER ts=");
        afterStart.Should().Contain("proto=SSH");
        afterStart.Should().Contain("host=host.example");
        afterStart.Should().Contain("title=host.example (admin)");

        service.StopSession("s1");
        service.IsSessionActive("s1").Should().BeFalse();

        string afterStop = ReadAllSharedText(path!);
        afterStop.Should().Contain("FOOTER ts=");
        afterStop.Should().Contain("dur=");
    }

    [Fact]
    public void StartSession_RestartingSameKey_FootersThePreviousFile()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        string? first = service.StartSession(Context("s1", DateTime.UtcNow.AddSeconds(-2)));
        first.Should().NotBeNull();
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("first segment output"));

        // Restart semantics: a second StartSession for the same key (e.g. a reconnect) must close
        // the previous segment with a footer rather than abandoning it header-only.
        string? second = service.StartSession(Context("s1", DateTime.UtcNow));
        second.Should().NotBeNull();
        second.Should().NotBe(first);

        string firstContent = ReadAllSharedText(first!);
        firstContent.Should().Contain("HEADER ts=");
        firstContent.Should().Contain("FOOTER ts=");
        firstContent.Should().Contain("dur=");

        service.StopSession("s1");
    }

    [Fact]
    public void WriteOutput_BeforeStartOrUnknownKey_IsNoOp()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        byte[] data = Encoding.UTF8.GetBytes("orphan output");

        Action act = () => service.WriteOutput("never-started", data);

        act.Should().NotThrow();
        service.IsSessionActive("never-started").Should().BeFalse();

        bool anyFiles = Directory.Exists(root) && Directory.EnumerateFiles(root).Any();
        anyFiles.Should().BeFalse();
    }

    [Fact]
    public void WriteOutput_DecodesUtf8AndStripsAnsi_AcrossSplitChunks()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, SessionLogOptions.CreateDefault());

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        // Logical stream: 'A' + ESC[31m (color, must be stripped) + 'é' (0xC3 0xA9) + 'B'.
        // Split so both the CSI escape and the multi-byte character straddle chunk boundaries.
        service.WriteOutput("s1", new byte[] { 0x41, 0x1B, 0x5B, 0x33 }); // 'A' ESC '[' '3'
        service.WriteOutput("s1", new byte[] { 0x31, 0x6D, 0xC3 });       // '1' 'm' + first é byte
        service.WriteOutput("s1", new byte[] { 0xA9, 0x42 });             // second é byte + 'B'

        service.StopSession("s1");

        string content = ReadAllSharedText(path!);
        content.Should().Contain("AéB");
        content.Should().NotContain("");
        content.Should().NotContain("[31m");
    }

    [Fact]
    public void WriteOutput_ExceedingSizeCap_RollsOverToContinuationFile()
    {
        string root = NewTempDirectory();
        // Tiny cap forces rollover after the header plus a few small chunks.
        using SessionLogService service = CreateService(root, new SessionLogOptions(MaxFileBytes: 64, FlushIntervalMs: 50));

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        for (int i = 0; i < 20; i++)
        {
            service.WriteOutput("s1", Encoding.UTF8.GetBytes("0123456789"));
        }

        service.StopSession("s1");

        // The first overflow opens a ".1.log" continuation; a 64-byte cap spreads the chunks across
        // several files. Each chunk is written atomically (rollover only happens between entries), so
        // every "0123456789" payload stays intact and the total over all files must be exactly 20.
        string continuation = path![..^4] + ".1.log";
        File.Exists(continuation).Should().BeTrue();

        int payloadCount = Directory.GetFiles(root)
            .Sum(file => CountOccurrences(ReadAllSharedText(file), "0123456789"));
        payloadCount.Should().Be(20);
    }

    [Fact]
    public void WriteOutput_ParallelAcrossSessions_KeepsEachFileIsolated()
    {
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(root, new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: 50));

        string[] markers = ["AAAA", "BBBB", "CCCC", "DDDD"];
        Dictionary<int, string> paths = [];
        for (int i = 0; i < markers.Length; i++)
        {
            string? path = service.StartSession(Context($"s{i}", DateTime.UtcNow));
            path.Should().NotBeNull();
            paths[i] = path!;
        }

        Parallel.For(0, markers.Length, i =>
        {
            byte[] payload = Encoding.UTF8.GetBytes(markers[i]);
            for (int n = 0; n < 500; n++)
            {
                service.WriteOutput($"s{i}", payload);
            }
        });

        for (int i = 0; i < markers.Length; i++)
        {
            service.StopSession($"s{i}");
        }

        for (int i = 0; i < markers.Length; i++)
        {
            string content = ReadAllSharedText(paths[i]);
            content.Should().Contain(markers[i]);
            for (int j = 0; j < markers.Length; j++)
            {
                if (j != i)
                {
                    content.Should().NotContain(markers[j]);
                }
            }
        }
    }

    [Fact]
    public void Dispose_FlushesFootersAndReleasesAllFiles()
    {
        string root = NewTempDirectory();
        SessionLogService service = CreateService(root, new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: 1000));

        string? path1 = service.StartSession(Context("s1", DateTime.UtcNow));
        string? path2 = service.StartSession(Context("s2", DateTime.UtcNow));
        path1.Should().NotBeNull();
        path2.Should().NotBeNull();

        service.WriteOutput("s1", Encoding.UTF8.GetBytes("session one body"));
        service.WriteOutput("s2", Encoding.UTF8.GetBytes("session two body"));

        service.Dispose();

        foreach (string path in new[] { path1!, path2! })
        {
            string content = ReadAllSharedText(path);
            content.Should().Contain("FOOTER ts=");

            // No open handle must remain: an exclusive open must succeed.
            Action exclusiveOpen = () =>
            {
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            };
            exclusiveOpen.Should().NotThrow();
        }
    }

    private const int DefaultTestStreamBufferSize = 4096;
    private const int ManualFlushIntervalMs = 60_000;
    private const int FastFlushIntervalMs = 20;
    private const int ExhaustedFlushAttempts = 4;
    private const int RolloverTestMaxFileBytes = 64;
    private const int RolloverTestLineCount = 12;
    private const int ArmedSegmentOpenOrdinal = 3;
    private const int SingleInjectedFailure = 1;
    private static readonly TimeSpan FaultWaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Flush_TransientWriteFailure_RetriesAndPreservesAllLines()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController();
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: ManualFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        fault.ArmRemainingFailures(1);
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("alpha-line\n"));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("beta-line\n"));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("gamma-line\n"));

        service.StopSession("s1");

        fault.TotalFailedWrites.Should().Be(1);
        string content = ReadAllSharedText(path!);
        CountOccurrences(content, "alpha-line").Should().Be(1);
        CountOccurrences(content, "beta-line").Should().Be(1);
        CountOccurrences(content, "gamma-line").Should().Be(1);
    }

    [Fact]
    public async Task Flush_PersistentWriteFailure_ReenqueuesAndWritesAllLinesAfterRecovery()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController(ExhaustedFlushAttempts);
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: FastFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        fault.ArmIndefinitely();
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("persist-one\n"));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("persist-two\n"));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("persist-three\n"));

        await fault.AttemptsExhausted.WaitAsync(FaultWaitTimeout);

        fault.Disarm();
        service.StopSession("s1");

        fault.TotalFailedWrites.Should().BeGreaterThanOrEqualTo(ExhaustedFlushAttempts);
        string content = ReadAllSharedText(path!);
        CountOccurrences(content, "persist-one").Should().Be(1);
        CountOccurrences(content, "persist-two").Should().Be(1);
        CountOccurrences(content, "persist-three").Should().Be(1);
    }

    [Fact]
    public void Flush_FailureAfterRollover_WritesEachLineExactlyOnceAcrossSegments()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController();
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: RolloverTestMaxFileBytes, FlushIntervalMs: ManualFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        // The failure is armed as soon as the first continuation segment is opened, so it fires on
        // a write that happens after the first rollover has already committed earlier lines.
        fault.ArmFailuresOnOpen(ArmedSegmentOpenOrdinal, SingleInjectedFailure);
        string[] markers = Enumerable.Range(0, RolloverTestLineCount)
            .Select(i => $"roll-line-{i:D2}")
            .ToArray();
        foreach (string marker in markers)
        {
            service.WriteOutput("s1", Encoding.UTF8.GetBytes(marker + "\n"));
        }

        service.StopSession("s1");

        fault.TotalFailedWrites.Should().Be(SingleInjectedFailure);
        string continuation = path![..^4] + ".1.log";
        File.Exists(continuation).Should().BeTrue();
        string allContent = string.Concat(Directory.GetFiles(root).Order().Select(ReadAllSharedText));
        foreach (string marker in markers)
        {
            CountOccurrences(allContent, marker).Should().Be(1, $"{marker} must be written exactly once");
        }
    }

    [Fact]
    public void Flush_TransientWriteFailure_ReopensTheBrokenStreamBeforeRetrying()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController();
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: ManualFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        int opensBeforeFault = fault.OpenCount;
        fault.ArmRemainingFailures(SingleInjectedFailure);
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("reopen-line\n"));
        service.StopSession("s1");

        fault.TotalFailedWrites.Should().Be(SingleInjectedFailure);
        fault.OpenCount.Should().BeGreaterThan(opensBeforeFault);
        CountOccurrences(ReadAllSharedText(path!), "reopen-line").Should().Be(1);
    }

    // Output that arrives while a failing flush is still retrying must not overtake the batch
    // that flush holds.
    [Fact]
    public async Task Flush_OutputArrivingDuringRetries_StaysBehindTheFailedBatch()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController(ExhaustedFlushAttempts);
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: FastFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        fault.OnFirstFailure = () => service.WriteOutput("s1", Encoding.UTF8.GetBytes("later-line\n"));
        fault.ArmRemainingFailures(ExhaustedFlushAttempts);
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("earlier-line\n"));

        await fault.AttemptsExhausted.WaitAsync(FaultWaitTimeout);
        service.StopSession("s1");

        string content = ReadAllSharedText(path!);
        CountOccurrences(content, "earlier-line").Should().Be(1);
        CountOccurrences(content, "later-line").Should().Be(1);
        content.IndexOf("earlier-line", StringComparison.Ordinal)
            .Should().BeLessThan(content.IndexOf("later-line", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Flush_FailureThatIsNotAnIoError_KeepsTheBatch()
    {
        string root = NewTempDirectory();
        var fault = new FaultInjectingStreamController();
        using SessionLogService service = new(
            root,
            new SessionLogOptions(MaxFileBytes: 1024 * 1024, FlushIntervalMs: FastFlushIntervalMs),
            NullLogger<SessionLogService>.Instance,
            Localize,
            fault.Open);

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        TaskCompletionSource failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fault.Failure = () => new UnauthorizedAccessException("Simulated refusal");
        fault.OnFirstFailure = () => failed.TrySetResult();
        fault.ArmRemainingFailures(SingleInjectedFailure);
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("kept-line\n"));

        await failed.Task.WaitAsync(FaultWaitTimeout);
        service.StopSession("s1");

        CountOccurrences(ReadAllSharedText(path!), "kept-line").Should().Be(1);
    }

    [Fact]
    public void Flush_DroppedOutputMarker_FollowsTheOutputThatWasKept()
    {
        const int SmallFileBytes = 64;
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(
            root,
            new SessionLogOptions(MaxFileBytes: SmallFileBytes * 16, FlushIntervalMs: ManualFlushIntervalMs));

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        service.WriteOutput("s1", Encoding.UTF8.GetBytes("kept-line\n"));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes(new string('z', SmallFileBytes * 100)));
        service.StopSession("s1");

        string content = string.Concat(Directory.GetFiles(root).Order().Select(ReadAllSharedText));
        content.IndexOf("kept-line", StringComparison.Ordinal).Should().BeGreaterThan(0)
            .And.BeLessThan(content.IndexOf("SessionLogOutputDropped", StringComparison.Ordinal));
    }

    // The refused output belongs to the session: its marker comes before the footer that ends it.
    [Fact]
    public void Close_DroppedOutputMarker_ComesBeforeTheFooter()
    {
        const int SmallFileBytes = 64;
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(
            root,
            new SessionLogOptions(MaxFileBytes: SmallFileBytes * 16, FlushIntervalMs: ManualFlushIntervalMs));

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        service.WriteOutput("s1", Encoding.UTF8.GetBytes(new string('z', SmallFileBytes * 100)));
        service.StopSession("s1");

        string content = string.Concat(Directory.GetFiles(root).Order().Select(ReadAllSharedText));
        content.IndexOf("SessionLogOutputDropped", StringComparison.Ordinal).Should().BeGreaterThan(0)
            .And.BeLessThan(content.IndexOf("FOOTER", StringComparison.Ordinal));
    }

    // A buffer too full for the footer must neither lose it nor count it as dropped output.
    [Fact]
    public void Close_WithAFullBuffer_KeepsTheFooterAndReportsOneDrop()
    {
        const int SmallFileBytes = 64;
        const int BufferChars = SmallFileBytes * 16 * 4;
        string root = NewTempDirectory();
        using SessionLogService service = CreateService(
            root,
            new SessionLogOptions(MaxFileBytes: SmallFileBytes * 16, FlushIntervalMs: ManualFlushIntervalMs));

        string? path = service.StartSession(Context("s1", DateTime.UtcNow));
        path.Should().NotBeNull();

        service.WriteOutput("s1", Encoding.UTF8.GetBytes(new string('z', BufferChars)));
        service.WriteOutput("s1", Encoding.UTF8.GetBytes("refused"));
        service.StopSession("s1");

        string content = string.Concat(Directory.GetFiles(root).Order().Select(ReadAllSharedText));
        CountOccurrences(content, "FOOTER").Should().Be(1);
        CountOccurrences(content, "SessionLogOutputDropped").Should().Be(1);
        CountOccurrences(content, new string('z', BufferChars)).Should().Be(1);
    }

    private sealed class FaultInjectingStreamController
    {
        private readonly int _exhaustionThreshold;
        private readonly TaskCompletionSource _attemptsExhausted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armedIndefinitely;
        private int _remainingFailures;
        private int _totalFailedWrites;
        private int _openCount;
        private int _armAtOpenOrdinal;
        private int _failuresOnArm;

        public FaultInjectingStreamController(int exhaustionThreshold = 0)
        {
            _exhaustionThreshold = exhaustionThreshold;
        }

        public Task AttemptsExhausted => _attemptsExhausted.Task;

        /// <summary>Run on the writing thread, once, as the first injected failure is raised.</summary>
        public Action? OnFirstFailure { get; set; }

        public Func<Exception> Failure { get; set; } = () => new IOException("Simulated disk write failure");

        public int TotalFailedWrites => Volatile.Read(ref _totalFailedWrites);

        public void ArmRemainingFailures(int count)
        {
            Volatile.Write(ref _armedIndefinitely, 0);
            Volatile.Write(ref _remainingFailures, count);
        }

        public int OpenCount => Volatile.Read(ref _openCount);

        public void ArmFailuresOnOpen(int openOrdinal, int count)
        {
            Volatile.Write(ref _failuresOnArm, count);
            Volatile.Write(ref _armAtOpenOrdinal, openOrdinal);
        }

        public void ArmIndefinitely()
        {
            Volatile.Write(ref _remainingFailures, 0);
            Volatile.Write(ref _armedIndefinitely, 1);
        }

        public void Disarm()
        {
            Volatile.Write(ref _armedIndefinitely, 0);
            Volatile.Write(ref _remainingFailures, 0);
        }

        public Stream Open(string path)
        {
            int ordinal = Interlocked.Increment(ref _openCount);
            if (ordinal == Volatile.Read(ref _armAtOpenOrdinal))
            {
                Volatile.Write(ref _remainingFailures, Volatile.Read(ref _failuresOnArm));
            }

            FileStream inner = new(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                DefaultTestStreamBufferSize,
                FileOptions.SequentialScan);
            return new FaultInjectingStream(inner, this);
        }

        private bool ShouldFailWrite()
        {
            if (Volatile.Read(ref _armedIndefinitely) != 0)
            {
                Interlocked.Increment(ref _totalFailedWrites);
                return true;
            }

            while (true)
            {
                int current = Volatile.Read(ref _remainingFailures);
                if (current <= 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _remainingFailures, current - 1, current) == current)
                {
                    Interlocked.Increment(ref _totalFailedWrites);
                    return true;
                }
            }
        }

        private void OnFailingStreamDisposed()
        {
            if (_exhaustionThreshold > 0 && Volatile.Read(ref _totalFailedWrites) >= _exhaustionThreshold)
            {
                _attemptsExhausted.TrySetResult();
            }
        }

        private sealed class FaultInjectingStream : Stream
        {
            private readonly Stream _inner;
            private readonly FaultInjectingStreamController _controller;
            private bool _failedOnWrite;

            public FaultInjectingStream(Stream inner, FaultInjectingStreamController controller)
            {
                _inner = inner;
                _controller = controller;
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => _inner.CanWrite;
            public override long Length => _inner.Length;

            public override long Position
            {
                get => _inner.Position;
                set => _inner.Position = value;
            }

            public override void Flush() => _inner.Flush();

            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

            public override void SetLength(long value) => _inner.SetLength(value);

            public override void Write(byte[] buffer, int offset, int count)
            {
                ThrowIfArmed();
                _inner.Write(buffer, offset, count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                ThrowIfArmed();
                _inner.Write(buffer);
            }

            public override void WriteByte(byte value)
            {
                ThrowIfArmed();
                _inner.WriteByte(value);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                    if (_failedOnWrite)
                    {
                        _controller.OnFailingStreamDisposed();
                    }
                }

                base.Dispose(disposing);
            }

            private void ThrowIfArmed()
            {
                // A handle that has failed stays dead, like a real broken handle: later writes to it,
                // including the flush performed while it is disposed, fail too.
                if (_failedOnWrite || _controller.ShouldFailWrite())
                {
                    _failedOnWrite = true;
                    Action? first = _controller.OnFirstFailure;
                    _controller.OnFirstFailure = null;
                    first?.Invoke();
                    throw _controller.Failure();
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (string directory in _tempDirectories)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp artifacts.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup of temp artifacts.
            }
        }
    }
}
