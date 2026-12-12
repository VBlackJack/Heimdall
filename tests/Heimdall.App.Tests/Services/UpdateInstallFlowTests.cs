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
using FluentAssertions;
using Heimdall.App.Services;
using Heimdall.Core.Logging;
using Heimdall.Core.Updates;

namespace Heimdall.App.Tests;

[Collection("ExternalToolLaunchFileLogger")]
public sealed class UpdateInstallFlowTests
{
    private static readonly string InstallerSha256 = new('a', 64);

    private static UpdateInfo SampleUpdate() =>
        new(
            HeimdallVersion.Parse("2026.061502"),
            "v2026.061502",
            "https://example.test",
            "notes",
            new UpdateAsset("Heimdall_2026.061502_Standard_Setup.exe", "https://example.test/setup.exe", 1),
            null);

    [Fact]
    public async Task RunAsync_DownloadOkAndLaunched_ReturnsStartedAndRequestsShutdownOnce()
    {
        var updateService = new FakeUpdateService();
        var installer = new FakeUpdateInstaller { BeginInstallResult = true };
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());
        var progress = new Progress<double>();

        var outcome = await flow.RunAsync(SampleUpdate(), progress, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Started);
        installer.BeginInstallCallCount.Should().Be(1);
        installer.LastInstallerPath.Should().Be(updateService.DownloadResultPath);
        lifecycle.RequestShutdownCallCount.Should().Be(1);
        updateService.LastProgress.Should().BeSameAs(progress);
        updateService.Package.TransferCallCount.Should().Be(1);
        updateService.Package.DisposeCallCount.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_RecordsTheAttemptBeforeHandingControlToTheRelauncher()
    {
        var updateService = new FakeUpdateService();
        var store = new FakeUpdateOutcomeStore();
        var installer = new RecordingUpdateInstaller(store) { BeginInstallResult = true };
        var flow = new UpdateInstallFlow(
            updateService,
            installer,
            new FakeApplicationLifecycle(),
            store);

        await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        // Ordering, not presence, and it is a specification rather than a style. The
        // relauncher can be killed the instant it starts and this process is about to
        // exit, so a record written afterwards might never be written at all - in
        // exactly the case that most needs explaining. Proved from the recorded
        // sequence rather than from a counter, which would race the same way.
        store.Calls.Should().StartWith(
            new[] { FakeUpdateOutcomeStore.WriteAttemptCall, RecordingUpdateInstaller.BeginInstallCall });
        store.LastAttemptedVersion.Should().Be(SampleUpdate().Version.ToString());
    }

    [Fact]
    public async Task RunAsync_RelauncherNeverLaunched_ClearsTheAttemptRecord()
    {
        var store = new FakeUpdateOutcomeStore();
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new FakeUpdateInstaller { BeginInstallResult = false },
            new FakeApplicationLifecycle(),
            store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        // Nothing left this process, so there is nothing to explain later. Leaving the
        // record would make the next ordinary startup announce a failure that never was.
        outcome.Should().Be(UpdateInstallOutcome.InstallLaunchFailed);
        store.Calls.Should().Contain(FakeUpdateOutcomeStore.ClearCall);
    }

    /// <remarks>
    /// A throw out of BeginInstall used to fall through to the generic catch: the
    /// record stayed, the user read "download failed", and the next startup announced
    /// a failure for an update that never started.
    /// </remarks>
    [Fact]
    public async Task RunAsync_BeginInstallThrows_ClearsTheRecordAndReportsLaunchFailed()
    {
        var store = new FakeUpdateOutcomeStore();
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new ThrowingUpdateInstaller(new IOException("disk full")),
            lifecycle,
            store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.InstallLaunchFailed);
        store.Calls.Should().Contain(FakeUpdateOutcomeStore.ClearCall);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    /// <remarks>
    /// Once the relauncher is out there the record must stay: it will wait for this
    /// process, refuse to install over it if it never exits, and explain itself.
    /// </remarks>
    [Fact]
    public async Task RunAsync_ShutdownRequestThrows_StillReportsStartedAndKeepsTheRecord()
    {
        var store = new FakeUpdateOutcomeStore();
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new FakeUpdateInstaller { BeginInstallResult = true },
            new ThrowingApplicationLifecycle(),
            store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Started);
        store.Calls.Should().NotContain(FakeUpdateOutcomeStore.ClearCall);
    }

    private sealed class ThrowingUpdateInstaller(Exception exception) : IUpdateInstaller
    {
        public bool BeginInstall(IVerifiedUpdatePackage package) => throw exception;
    }

    private sealed class ThrowingApplicationLifecycle : IApplicationLifecycle
    {
        public Task<bool> ConfirmExitAsync() => Task.FromResult(true);

        public void AbandonExit()
        {
        }

        public Task PersistStateAsync() => Task.CompletedTask;

        public void RequestShutdown() => throw new InvalidOperationException("dispatcher gone");
    }

    /// <remarks>
    /// The shutdown flag makes the main window's close pass return before it saves
    /// anything, so what the close would have saved is persisted here first, silently.
    /// </remarks>
    [Fact]
    public async Task RunAsync_PersistsStateBeforeRequestingShutdown()
    {
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new FakeUpdateInstaller { BeginInstallResult = true },
            lifecycle,
            new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Started);
        lifecycle.Calls.Should().Equal(
            FakeApplicationLifecycle.PersistCall,
            FakeApplicationLifecycle.ShutdownCall);
    }

    [Fact]
    public async Task RunAsync_LaunchFailed_DoesNotPersistOrShutDown()
    {
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new FakeUpdateInstaller { BeginInstallResult = false },
            lifecycle,
            new FakeUpdateOutcomeStore());

        await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        lifecycle.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_ConfirmExitThrows_AbandonsExitAndReturnsCancelled()
    {
        var store = new FakeUpdateOutcomeStore();
        var installer = new FakeUpdateInstaller { BeginInstallResult = true };
        var lifecycle = new FakeApplicationLifecycle { ConfirmExitException = new InvalidOperationException("prompt failed") };
        var flow = new UpdateInstallFlow(new FakeUpdateService(), installer, lifecycle, store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Cancelled);
        lifecycle.AbandonExitCallCount.Should().Be(1);
        store.Calls.Should().BeEmpty();
        installer.BeginInstallCallCount.Should().Be(0);
    }

    [Fact]
    public async Task RunAsync_PersistStateThrowsAfterLaunch_AbandonsExit()
    {
        var store = new FakeUpdateOutcomeStore();
        var installer = new FakeUpdateInstaller { BeginInstallResult = true };
        var lifecycle = new FakeApplicationLifecycle { PersistStateException = new IOException("disk full") };
        var flow = new UpdateInstallFlow(new FakeUpdateService(), installer, lifecycle, store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Started);
        lifecycle.AbandonExitCallCount.Should().Be(1);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    [Fact]
    public async Task RunAsync_ExitDeclined_ReturnsCancelledWithoutRecordLaunchOrShutdown()
    {
        var updateService = new FakeUpdateService();
        var store = new FakeUpdateOutcomeStore();
        var installer = new FakeUpdateInstaller { BeginInstallResult = true };
        var lifecycle = new FakeApplicationLifecycle { ConfirmExitResult = false };
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Cancelled);
        lifecycle.ConfirmExitCallCount.Should().Be(1);
        lifecycle.AbandonExitCallCount.Should().Be(0);
        store.Calls.Should().BeEmpty();
        installer.BeginInstallCallCount.Should().Be(0);
        lifecycle.Calls.Should().BeEmpty();
        lifecycle.RequestShutdownCallCount.Should().Be(0);
        updateService.Package.TransferCallCount.Should().Be(0);
        updateService.Package.DisposeCallCount.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_ConfirmsExitBeforeRecordingTheAttempt()
    {
        var store = new FakeUpdateOutcomeStore();
        var installer = new RecordingUpdateInstaller(store) { BeginInstallResult = true };
        var lifecycle = new FakeApplicationLifecycle(store);
        var flow = new UpdateInstallFlow(new FakeUpdateService(), installer, lifecycle, store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Started);
        store.Calls.Should().Equal(
            FakeApplicationLifecycle.ConfirmExitCall,
            FakeUpdateOutcomeStore.WriteAttemptCall,
            RecordingUpdateInstaller.BeginInstallCall,
            FakeApplicationLifecycle.PersistCall,
            FakeApplicationLifecycle.ShutdownCall);
    }

    [Fact]
    public async Task RunAsync_LaunchFailedAfterConfirm_AbandonsExit()
    {
        var store = new FakeUpdateOutcomeStore();
        var lifecycle = new FakeApplicationLifecycle(store);
        var flow = new UpdateInstallFlow(
            new FakeUpdateService(),
            new FakeUpdateInstaller { BeginInstallResult = false },
            lifecycle,
            store);

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.InstallLaunchFailed);
        lifecycle.ConfirmExitCallCount.Should().Be(1);
        lifecycle.AbandonExitCallCount.Should().Be(1);
        store.Calls.Should().Equal(
            FakeApplicationLifecycle.ConfirmExitCall,
            FakeUpdateOutcomeStore.WriteAttemptCall,
            FakeUpdateOutcomeStore.ClearCall,
            FakeApplicationLifecycle.AbandonExitCall);
    }

    /// <summary>An installer that records itself into the same sequence as the store.</summary>
    private sealed class RecordingUpdateInstaller(FakeUpdateOutcomeStore store) : IUpdateInstaller
    {
        public const string BeginInstallCall = "BeginInstall";

        public bool BeginInstallResult { get; init; }

        public bool BeginInstall(IVerifiedUpdatePackage package)
        {
            store.RecordExternalCall(BeginInstallCall);
            return BeginInstallResult;
        }
    }

    [Fact]
    public async Task RunAsync_BeginInstallFalse_ReturnsInstallLaunchFailedWithoutShutdown()
    {
        var updateService = new FakeUpdateService();
        var installer = new FakeUpdateInstaller { BeginInstallResult = false };
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.InstallLaunchFailed);
        installer.BeginInstallCallCount.Should().Be(1);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
        updateService.Package.TransferCallCount.Should().Be(0);
        updateService.Package.DisposeCallCount.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_DownloadThrowsOperationCanceled_ReturnsCancelled()
    {
        var updateService = new FakeUpdateService { DownloadException = new OperationCanceledException() };
        var installer = new FakeUpdateInstaller();
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.Cancelled);
        installer.BeginInstallCallCount.Should().Be(0);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    /// <summary>
    /// A republished release is reported as superseded, not as a verification failure.
    /// </summary>
    /// <remarks>
    /// A-06. <see cref="UpdateSupersededException"/> derives from
    /// <see cref="InvalidOperationException"/>, so it reaches this method through the same
    /// door as a genuine integrity failure. Reversing the two catch arms is not the mutant
    /// this kills - that does not compile, CS0160 - deleting the superseded arm is: the
    /// exception then lands in the arm below and the user is told to look at a download
    /// that is fine, rather than to check again.
    /// </remarks>
    [Fact]
    public async Task RunAsync_DownloadThrowsSuperseded_ReturnsReleaseSupersededNotVerificationFailed()
    {
        var updateService = new FakeUpdateService
        {
            DownloadException = new UpdateSupersededException(
                "v2026.061590", new string('a', 64), new string('b', 64)),
        };
        var installer = new FakeUpdateInstaller();
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.ReleaseSuperseded);
        installer.BeginInstallCallCount.Should().Be(0);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    [Fact]
    public async Task RunAsync_DownloadThrowsInvalidOperation_ReturnsVerificationFailed()
    {
        var updateService = new FakeUpdateService { DownloadException = new InvalidOperationException("checksum mismatch") };
        var installer = new FakeUpdateInstaller();
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.VerificationFailed);
        installer.BeginInstallCallCount.Should().Be(0);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    [Fact]
    public async Task RunAsync_Superseded_LogsTheTagAndTheHashesAndNotTheExceptionText()
    {
        Exception failure = new UpdateSupersededException("v2026.061590", new string('a', 64), new string('b', 64));

        string log = await RunAndReadLogAsync(failure);

        Assert.Contains("v2026.061590", log, StringComparison.Ordinal);
        Assert.Contains(new string('a', 64), log, StringComparison.Ordinal);
        Assert.Contains(new string('b', 64), log, StringComparison.Ordinal);
        Assert.Contains("UpdateSupersededException", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Refusing to install", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_MissingChecksumAndMismatch_LogDifferentFixedReasons()
    {
        string missing = await RunAndReadLogAsync(
            UpdateVerificationFailures.Tagged("secret-detail-missing-7Q", UpdateVerificationFailures.ChecksumMissing));
        string mismatch = await RunAndReadLogAsync(
            UpdateVerificationFailures.Tagged("secret-detail-mismatch-7Q", UpdateVerificationFailures.ChecksumMismatch));

        Assert.Contains("publishes no SHA-256 checksum", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("does not match", missing, StringComparison.Ordinal);
        Assert.Contains("does not match the published SHA-256", mismatch, StringComparison.Ordinal);
        Assert.DoesNotContain("publishes no", mismatch, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-detail", missing + mismatch, StringComparison.Ordinal);
    }

    private static async Task<string> RunAndReadLogAsync(Exception failure)
    {
        string directory = Path.Combine(Path.GetTempPath(), "heimdall-update-flow-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        bool wasEnabled = FileLogger.IsEnabled;
        try
        {
            FileLogger.SetEnabled(true);
            FileLogger.Initialize(directory, flushIntervalMs: 60000);
            var flow = new UpdateInstallFlow(
                new FakeUpdateService { DownloadException = failure },
                new FakeUpdateInstaller(),
                new FakeApplicationLifecycle(),
                new FakeUpdateOutcomeStore());

            await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

            FileLogger.Flush();
            string? file = Directory.GetFiles(directory, "heimdall_*.log").FirstOrDefault();
            return file is null ? string.Empty : File.ReadAllText(file);
        }
        finally
        {
            FileLogger.SetEnabled(wasEnabled);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task RunAsync_DownloadThrowsGenericException_ReturnsDownloadFailed()
    {
        var updateService = new FakeUpdateService { DownloadException = new IOException("network down") };
        var installer = new FakeUpdateInstaller();
        var lifecycle = new FakeApplicationLifecycle();
        var flow = new UpdateInstallFlow(updateService, installer, lifecycle, new FakeUpdateOutcomeStore());

        var outcome = await flow.RunAsync(SampleUpdate(), null, CancellationToken.None);

        outcome.Should().Be(UpdateInstallOutcome.DownloadFailed);
        installer.BeginInstallCallCount.Should().Be(0);
        lifecycle.RequestShutdownCallCount.Should().Be(0);
    }

    private sealed class FakeUpdateService : IUpdateService
    {
        public string DownloadResultPath { get; set; } = @"C:\Temp\HeimdallSetup.exe";

        public Exception? DownloadException { get; set; }

        public IProgress<double>? LastProgress { get; private set; }

        public FakeVerifiedUpdatePackage Package { get; } = new(
            @"C:\Temp\HeimdallSetup.exe",
            InstallerSha256,
            @"C:\Temp\update-stage");

        public Task<UpdateCheckResult> CheckForUpdatesAsync(HeimdallVersion current, string owner, string repo, CancellationToken cancellationToken)
            => Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate, null));

        public Task<IVerifiedUpdatePackage> DownloadVerifiedAsync(
            UpdateInfo update,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            LastProgress = progress;
            if (DownloadException is not null)
            {
                throw DownloadException;
            }

            return Task.FromResult<IVerifiedUpdatePackage>(Package);
        }
    }

    private sealed class FakeUpdateInstaller : IUpdateInstaller
    {
        public bool BeginInstallResult { get; set; } = true;

        public int BeginInstallCallCount { get; private set; }

        public string? LastInstallerPath { get; private set; }

        public bool BeginInstall(IVerifiedUpdatePackage package)
        {
            BeginInstallCallCount++;
            LastInstallerPath = package.InstallerPath;
            return BeginInstallResult;
        }
    }

    private sealed class FakeVerifiedUpdatePackage(
        string installerPath,
        string expectedSha256,
        string stagingDirectory) : IVerifiedUpdatePackage
    {
        public string InstallerPath { get; } = installerPath;

        public string ExpectedSha256 { get; } = expectedSha256;

        public string StagingDirectory { get; } = stagingDirectory;

        public int TransferCallCount { get; private set; }

        public int DisposeCallCount { get; private set; }

        public void TransferCleanupToRelauncher() => TransferCallCount++;

        public void Dispose() => DisposeCallCount++;
    }

    private sealed class FakeApplicationLifecycle(FakeUpdateOutcomeStore? store = null) : IApplicationLifecycle
    {
        public const string ConfirmExitCall = "ConfirmExit";

        public const string AbandonExitCall = "AbandonExit";

        public const string PersistCall = "Persist";

        public const string ShutdownCall = "Shutdown";

        public bool ConfirmExitResult { get; set; } = true;

        public Exception? ConfirmExitException { get; set; }

        public Exception? PersistStateException { get; set; }

        public int ConfirmExitCallCount { get; private set; }

        public int AbandonExitCallCount { get; private set; }

        public int RequestShutdownCallCount { get; private set; }

        public List<string> Calls { get; } = [];

        public Task<bool> ConfirmExitAsync()
        {
            ConfirmExitCallCount++;
            store?.RecordExternalCall(ConfirmExitCall);
            if (ConfirmExitException is not null)
            {
                throw ConfirmExitException;
            }

            return Task.FromResult(ConfirmExitResult);
        }

        public void AbandonExit()
        {
            AbandonExitCallCount++;
            store?.RecordExternalCall(AbandonExitCall);
        }

        public Task PersistStateAsync()
        {
            Calls.Add(PersistCall);
            store?.RecordExternalCall(PersistCall);
            if (PersistStateException is not null)
            {
                throw PersistStateException;
            }

            return Task.CompletedTask;
        }

        public void RequestShutdown()
        {
            RequestShutdownCallCount++;
            Calls.Add(ShutdownCall);
            store?.RecordExternalCall(ShutdownCall);
        }
    }
}
