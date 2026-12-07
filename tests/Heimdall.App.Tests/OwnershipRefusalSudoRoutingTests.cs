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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Heimdall.Ssh;
using Renci.SshNet.Common;
using static Heimdall.App.Tests.EmbeddedSftpSudoConsentTests;

namespace Heimdall.App.Tests;

/// <summary>
/// A replacement refused because the file belongs to another account goes to the sudo question
/// instead of ending as a refusal; every other metadata refusal stays one, and a file the user owns
/// is never offered to root.
/// </summary>
public sealed class OwnershipRefusalSudoRoutingTests
{
    private const string Target = "/srv/in/one.txt";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static SftpMetadataPreservationException Ownership(string path = Target)
        => new(SftpMetadataPreflightVerdict.OwnershipNotReproducible, path);

    public static TheoryData<SftpMetadataPreflightVerdict> OtherRefusals()
    {
        TheoryData<SftpMetadataPreflightVerdict> data = [];
        foreach (SftpMetadataPreflightVerdict verdict in Enum.GetValues<SftpMetadataPreflightVerdict>())
        {
            if (!SftpMetadataPreflight.AllowsReplacement(verdict) && !SftpMetadataPreflight.IsLiftedByPrivilegedWrite(verdict))
            {
                data.Add(verdict);
            }
        }

        return data;
    }

    // --- The predicates -------------------------------------------------------------------------

    [Fact]
    public void TheReplacementPredicate_AcceptsOnlyAnOwnershipRefusal()
    {
        Assert.True(EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(Ownership()));

        foreach (SftpMetadataPreflightVerdict verdict in Enum.GetValues<SftpMetadataPreflightVerdict>()
            .Where(verdict => !SftpMetadataPreflight.AllowsReplacement(verdict)))
        {
            bool expected = verdict == SftpMetadataPreflightVerdict.OwnershipNotReproducible;
            Assert.Equal(
                expected,
                EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(new SftpMetadataPreservationException(verdict, Target)));
        }

        Assert.False(EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(new SftpPermissionDeniedException("denied")));
        Assert.False(EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(new InvalidOperationException("x")));
        Assert.False(EmbeddedSftpViewModel.IsReplacementOnlyRootCanMake(
            new SftpSudoNotRunException(SftpSudoDecision.Declined, Ownership())));
    }

    [Fact]
    public void AnOwnershipRefusal_IsNotAPermissionRefusal_SoNoOtherActWidens()
    {
        Assert.False(EmbeddedSftpViewModel.IsPermissionDenied(Ownership()));
        Assert.True(EmbeddedSftpViewModel.IsPermissionDenied(new SftpPermissionDeniedException("denied")));
    }

    // --- The words ------------------------------------------------------------------------------

    [Fact]
    public void TheOwnerQuestion_ReplacesOnlyTheMessage_OfAnUploadAnOverwriteAndAnInlineSave()
    {
        foreach (SftpRootActKind act in Enum.GetValues<SftpRootActKind>())
        {
            if (ActKeys(act) is not { } plain)
            {
                continue;
            }

            Assert.Equal(plain, SftpSudoConsentLocaleKeys.For(act, SftpSudoReason.ServerRefused));
            SftpSudoQuestionKeys owner = SftpSudoConsentLocaleKeys.For(act, SftpSudoReason.ReplacementOwnedByAnotherAccount);
            string? ownerMessage = act switch
            {
                SftpRootActKind.Upload or SftpRootActKind.Overwrite => "SftpConfirmSudoUploadJobOwner",
                SftpRootActKind.InlineSave => "SftpConfirmSudoInlineSaveOwner",
                _ => null,
            };

            Assert.Equal(plain with { Message = ownerMessage ?? plain.Message }, owner);
        }

        Assert.Contains("SftpConfirmSudoUploadJobOwner", SftpSudoConsentLocaleKeys.All);
        Assert.Contains("SftpConfirmSudoInlineSaveOwner", SftpSudoConsentLocaleKeys.All);
    }

    // For(act) throws for an act with no question: those are skipped here.
    private static SftpSudoQuestionKeys? ActKeys(SftpRootActKind act)
    {
        try
        {
            return SftpSudoConsentLocaleKeys.For(act);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // --- An upload job --------------------------------------------------------------------------

    [Theory]
    [InlineData(SftpSudoFallbackMode.Never, true, 0, false)]
    [InlineData(SftpSudoFallbackMode.Ask, false, 1, false)]
    [InlineData(SftpSudoFallbackMode.Ask, true, 1, true)]
    [InlineData(SftpSudoFallbackMode.Automatic, false, 0, true)]
    public async Task AnUploadJob_FollowsTheSudoSetting_ForAnOwnershipRefusal(
        SftpSudoFallbackMode mode,
        bool answer,
        int expectedQuestions,
        bool rootAllowed)
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string file = await WriteAsync(scratch, "one.txt");
        Harness harness = await Harness.CreateAsync(mode, answer);
        harness.Scripted.UploadHandler = (_, _, _) => throw Ownership();

        await harness.ViewModel.UploadEntriesAsync([file], "/srv/in").WaitAsync(Patience);

        Assert.Equal(expectedQuestions, harness.Dialog.Questions.Count);
        if (!rootAllowed)
        {
            Assert.Equal(0, harness.ViewModel.RootActivity.Snapshot().OperationCount);
        }

        if (expectedQuestions == 1)
        {
            LabeledQuestion question = harness.Dialog.Questions[0];
            SftpTransferJob job = Assert.Single(harness.ViewModel.TransferJobs);
            Assert.Equal(harness.Localizer["SftpConfirmSudoUploadTitle"], question.Title);
            Assert.Equal(
                harness.Localizer.Format(
                    "SftpConfirmSudoUploadJobOwner",
                    ExecutionTrustDescriber.Visible(Target),
                    ExecutionTrustDescriber.Visible(job.Title)),
                question.Message);
        }

        string refusal = harness.Localizer.Format("ErrorSftpReplaceRefusedOwnership", Target);
        if (rootAllowed)
        {
            // Root was tried: it fails here at once on the missing host-key store, so the refusal
            // the user would have seen is replaced by the failure of that attempt.
            Assert.DoesNotContain(refusal, harness.ViewModel.StatusText, StringComparison.Ordinal);

            // Positive proof that the root attempt ran: the status is the failure of that attempt.
            string attempt = harness.ViewModel.DescribeTransferError(
                new ArgumentNullException("hostKeyStore"), logUnrecognised: false);
            Assert.Contains(attempt, harness.ViewModel.StatusText, StringComparison.Ordinal);
        }
        else
        {
            string note = harness.Localizer[mode == SftpSudoFallbackMode.Never
                ? SftpSudoConsentLocaleKeys.NoteNever
                : SftpSudoConsentLocaleKeys.NoteDeclined];
            Assert.Contains(
                harness.Localizer.Format(SftpSudoConsentLocaleKeys.RefusalWithNote, refusal, note),
                harness.ViewModel.StatusText,
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(OtherRefusals))]
    public async Task EveryOtherMetadataRefusal_StaysARefusal_AskingNobodyAndRunningNothingAsRoot(
        SftpMetadataPreflightVerdict verdict)
    {
        foreach (SftpSudoFallbackMode mode in new[] { SftpSudoFallbackMode.Ask, SftpSudoFallbackMode.Automatic })
        {
            using SftpTestKit.ScratchFolder scratch = new();
            string file = await WriteAsync(scratch, "one.txt");
            Harness harness = await Harness.CreateAsync(mode, answer: true);
            SftpMetadataPreservationException refusal = new(verdict, Target);
            harness.Scripted.UploadHandler = (_, _, _) => throw refusal;

            await harness.ViewModel.UploadEntriesAsync([file], "/srv/in").WaitAsync(Patience);

            Assert.Empty(harness.Dialog.Questions);
            Assert.Equal(0, harness.ViewModel.RootActivity.Snapshot().OperationCount);
            Assert.Contains(
                harness.Localizer.Format(refusal.MessageKey, Target),
                harness.ViewModel.StatusText,
                StringComparison.Ordinal);
            Assert.DoesNotContain("SftpSudo", harness.ViewModel.StatusText, StringComparison.Ordinal);
        }
    }

    // --- The scope, the cancellation, the inline document ---------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APermissionRefusalThenAnOwnershipRefusal_InOneJob_AskOnce(bool answer)
    {
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer);
        SftpSudoConsentScope job = new(SftpRootActKind.Upload, SftpSudoScopeKind.Job, "the job");

        Task first = harness.ViewModel.RequireSudoAsync(
            SftpRootActKind.Upload, "/srv/in/a.txt", job, new SftpPermissionDeniedException("denied"));
        if (answer)
        {
            await first.WaitAsync(Patience);
        }
        else
        {
            await Assert.ThrowsAsync<SftpSudoNotRunException>(() => first);
        }

        Task second = harness.ViewModel.RequireSudoAsync(SftpRootActKind.Upload, Target, job, Ownership());
        if (answer)
        {
            await second.WaitAsync(Patience);
        }
        else
        {
            SftpSudoNotRunException notRun = await Assert.ThrowsAsync<SftpSudoNotRunException>(() => second);
            Assert.Equal(SftpSudoDecision.Declined, notRun.Decision);
        }

        Assert.Single(harness.Dialog.Questions);
        Assert.Equal(0, harness.ViewModel.RootActivity.Snapshot().OperationCount);
    }

    [Fact]
    public async Task ACancellationDuringTheOwnerQuestion_EndsTheCallAndRunsNothingAsRoot()
    {
        using CancellationTokenSource cancel = new();
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: true);
        harness.Dialog.WhileOpen = cancel.Cancel;
        SftpSudoConsentScope job = new(SftpRootActKind.Upload, SftpSudoScopeKind.Job, "the job");

        Exception ended = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => harness.ViewModel.RequireSudoAsync(SftpRootActKind.Upload, Target, job, Ownership(), cancel.Token));

        Assert.IsNotType<SftpSudoNotRunException>(ended);
        Assert.Single(harness.Dialog.Questions);
        Assert.Equal(0, harness.ViewModel.RootActivity.Snapshot().OperationCount);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheInlineSave_AsksTheOwnerQuestionOncePerDocument_AndSaysWhyRootWasNotRunInEveryLanguage(string locale)
    {
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: true, locale);
        SftpSudoConsentScope document = new(SftpRootActKind.InlineSave, SftpSudoScopeKind.Document);

        await harness.ViewModel.RequireSudoAsync(SftpRootActKind.InlineSave, Target, document, Ownership());
        await harness.ViewModel.RequireSudoAsync(SftpRootActKind.InlineSave, Target, document, Ownership());

        LabeledQuestion question = Assert.Single(harness.Dialog.Questions);
        Assert.Equal(harness.Localizer["SftpConfirmSudoInlineSaveTitle"], question.Title);
        Assert.Equal(
            harness.Localizer.Format("SftpConfirmSudoInlineSaveOwner", ExecutionTrustDescriber.Visible(Target)),
            question.Message);

        Harness never = await Harness.CreateAsync(SftpSudoFallbackMode.Never, answer: true, locale);
        string text = never.ViewModel.DescribeTransferError(
            new SftpSudoNotRunException(SftpSudoDecision.RefusedBySetting, Ownership()));
        Assert.Equal(
            never.Localizer.Format(
                SftpSudoConsentLocaleKeys.RefusalWithNote,
                never.Localizer.Format("ErrorSftpReplaceRefusedOwnership", Target),
                never.Localizer[SftpSudoConsentLocaleKeys.NoteNever]),
            text);
    }

    // --- The privileged write itself ------------------------------------------------------------

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task AWriteThatCouldNotKeepTheOwner_IsATypedRefusalWithALocalizedMessage_AndNoRemoteText(string locale)
    {
        const string remoteText = "Refusing: could not preserve the replaced file metadata of alice-secret-account.";
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: true, locale);

        SudoMetadataNotPreservedException refusal = Assert.Throws<SudoMetadataNotPreservedException>(
            () => EmbeddedSftpViewModel.EnsureSudoSucceeded(
                PrivilegedFileCommands.MetadataPreservationFailedExitStatus,
                remoteText,
                "atomic write",
                Target));

        string text = harness.ViewModel.DescribeTransferError(refusal);
        Assert.Equal(harness.Localizer["SftpErrorSudoMetadataNotPreserved"], text);
        Assert.DoesNotContain("alice-secret-account", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SftpError", text, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", refusal.Message, StringComparison.Ordinal);
    }

    // --- Helpers --------------------------------------------------------------------------------

    private static async Task<string> WriteAsync(SftpTestKit.ScratchFolder scratch, string name)
    {
        string path = Path.Combine(scratch.Path, name);
        await File.WriteAllTextAsync(path, "x");
        return path;
    }

    internal sealed class Harness
    {
        private Harness(
            EmbeddedSftpViewModel viewModel,
            ScriptedRemoteBrowser scripted,
            ConsentDialog dialog,
            LocalizationManager localizer)
        {
            ViewModel = viewModel;
            Scripted = scripted;
            Dialog = dialog;
            Localizer = localizer;
        }

        public EmbeddedSftpViewModel ViewModel { get; }

        public ScriptedRemoteBrowser Scripted { get; }

        public ConsentDialog Dialog { get; }

        public LocalizationManager Localizer { get; }

        public static async Task<Harness> CreateAsync(
            SftpSudoFallbackMode mode,
            bool answer,
            string locale = "en",
            string username = "tester")
        {
            LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync(locale);
            ScriptedRemoteBrowser scripted = new();
            IDialogService service = ConsentDialog.Create(out ConsentDialog dialog);
            dialog.Answer = answer;
            EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(
                scripted,
                localizer: localizer,
                dialogService: service);
            FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField("_sshParams", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field!.SetValue(viewModel, new SshConnectionParams { Host = "example.test", Username = username });
            viewModel.SetSudoFallbackModeProvider(() => mode);
            return new Harness(viewModel, scripted, dialog, localizer);
        }
    }
}

/// <summary>
/// The refusal's journey leaves one line in the log: the verdict, the file's base name and no
/// account, no owner and no remote directory.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class OwnershipRefusalSudoLogTests : IDisposable
{
    private const string AccountName = "owner-account-zzz";

    private const string RemoteDirectory = "/srv/alice-secret-dir";

    private readonly string _logDirectory;

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public OwnershipRefusalSudoLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), "heimdall-ownership-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A temporary directory left behind is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task TheFallbackToSudo_IsLoggedWithTheVerdict_AndNamesNoAccountAndNoRemoteDirectory()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string file = Path.Combine(scratch.Path, "one.txt");
        await File.WriteAllTextAsync(file, "x");
        OwnershipRefusalSudoRoutingTests.Harness harness = await OwnershipRefusalSudoRoutingTests.Harness.CreateAsync(
            SftpSudoFallbackMode.Automatic, answer: true, username: AccountName);
        harness.Scripted.UploadHandler = (_, _, _) => throw new SftpMetadataPreservationException(
            SftpMetadataPreflightVerdict.OwnershipNotReproducible, RemoteDirectory + "/one.txt");

        await harness.ViewModel.UploadEntriesAsync([file], RemoteDirectory).WaitAsync(TimeSpan.FromSeconds(10));

        FileLogger.Flush();
        string log = File.ReadAllText(Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log")));
        string[] fallbackLines = log.Split('\n')
            .Where(line => line.Contains("falling back to sudo", StringComparison.Ordinal))
            .ToArray();

        string fallback = Assert.Single(fallbackLines);
        Assert.Contains(
            "falling back to sudo (SftpMetadataPreservationException:OwnershipNotReproducible)",
            fallback,
            StringComparison.Ordinal);
        Assert.Contains("one.txt", fallback, StringComparison.Ordinal);
        Assert.Contains("ArgumentNullException", log, StringComparison.Ordinal);
        Assert.Contains("0x80004003", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter 'hostKeyStore'", log, StringComparison.Ordinal);
        Assert.DoesNotContain(AccountName, log, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-dir", log, StringComparison.Ordinal);
    }
}
