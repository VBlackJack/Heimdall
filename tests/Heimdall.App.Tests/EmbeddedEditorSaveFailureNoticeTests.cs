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
using Heimdall.Core.Ssh;
using Heimdall.Sftp;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// A save of the integrated editor that did not happen is said in the editor's own notice area,
/// which is the only status line visible while the overlay is open.
/// </summary>
public sealed class EmbeddedEditorSaveFailureNoticeTests
{
    private const string Reason = "R-reason";

    private const string EncodingNotice = "an encoding notice";

    [Fact]
    public async Task AFailedSave_ShowsTheReasonInTheEditor_AndKeepsTheTextModified()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.SaveRequested += (_, _) =>
        {
            editor.ReportSaveFailure(Reason, "detail");
            return Task.FromResult(false);
        };

        bool saved = await editor.SaveAsync("typed text");

        Assert.False(saved);
        Assert.True(editor.IsModified);
        Assert.EndsWith(" *", editor.DisplayTitle, StringComparison.Ordinal);
        Assert.True(editor.HasNotice);
        Assert.Equal(string.Format(localizer["EditorSaveErrorMessage"], Reason), editor.NoticeText);
    }

    [Fact]
    public async Task ASuccessfulSave_GivesBackTheNoticeTheFailureReplaced()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = EncodingNotice;
        bool fail = true;
        editor.SaveRequested += (_, _) =>
        {
            if (fail)
            {
                editor.ReportSaveFailure(Reason, "detail");
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        };

        Assert.False(await editor.SaveAsync("one"));
        fail = false;
        Assert.True(await editor.SaveAsync("two"));

        Assert.Equal(EncodingNotice, editor.NoticeText);
    }

    [Fact]
    public async Task ASuccessfulSave_LeavesANoticeThatNoFailureReplaced()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = EncodingNotice;
        editor.SaveRequested += (_, _) => Task.FromResult(true);

        Assert.True(await editor.SaveAsync("text"));

        Assert.Equal(EncodingNotice, editor.NoticeText);
    }

    [Fact]
    public async Task TwoFailuresInARow_StillGiveBackTheFirstNotice()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = EncodingNotice;
        int calls = 0;
        editor.SaveRequested += (_, _) =>
        {
            calls++;
            if (calls <= 2)
            {
                editor.ReportSaveFailure(Reason + calls, "detail");
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        };

        Assert.False(await editor.SaveAsync("one"));
        Assert.False(await editor.SaveAsync("two"));
        Assert.Equal(string.Format(localizer["EditorSaveErrorMessage"], Reason + 2), editor.NoticeText);
        Assert.True(await editor.SaveAsync("three"));

        Assert.Equal(EncodingNotice, editor.NoticeText);
    }

    [Fact]
    public async Task ANoticeShownAfterTheFailure_IsNotOverwrittenByTheNextSuccessfulSave()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = EncodingNotice;
        bool fail = true;
        editor.SaveRequested += (_, _) =>
        {
            if (fail)
            {
                editor.ReportSaveFailure(Reason, "detail");
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        };

        Assert.False(await editor.SaveAsync("one"));
        editor.NoticeText = "a newer notice";
        fail = false;
        Assert.True(await editor.SaveAsync("two"));

        Assert.Equal("a newer notice", editor.NoticeText);
    }

    [Fact]
    public async Task ANewDocument_DoesNotInheritTheFailureNoticeOfTheOldOne()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.SaveRequested += (_, _) =>
        {
            editor.ReportSaveFailure(Reason, "detail");
            return Task.FromResult(false);
        };

        Assert.False(await editor.SaveAsync("one"));
        editor.LoadContent("other.txt");

        Assert.Equal(string.Empty, editor.NoticeText);
    }

    [Fact]
    public async Task AReloadAfterAFailure_KeepsTheReloadNotice_AcrossTheNextSuccessfulSave()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = EncodingNotice;
        bool fail = true;
        editor.SaveRequested += (_, _) =>
        {
            if (fail)
            {
                editor.ReportSaveFailure(Reason, "detail");
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        };

        Assert.False(await editor.SaveAsync("one"));

        // What the conflict reload does: new content, then its own notice.
        editor.LoadContent("remote.txt");
        editor.NoticeText = "reload";
        fail = false;
        Assert.True(await editor.SaveAsync("two"));

        Assert.Equal("reload", editor.NoticeText);
    }
}

/// <summary>
/// What the log holds for a failed save: one line, a type and a path, never the text of the
/// failure (a remote refusal can name an account) and never the content of the file.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class InlineSaveFailureLogTests : IDisposable
{
    private const string SecretContent = "TYPED-SECRET-CONTENT";

    private readonly string _logDirectory;

    public InlineSaveFailureLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-save-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public async Task AFailureReportedByTheHandler_WritesOneLine_WithoutTheContent()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.SaveRequested += (_, _) =>
        {
            editor.ReportSaveFailure("reason-R", "detail-D");
            return Task.FromResult(false);
        };

        Assert.False(await editor.SaveAsync(SecretContent));

        string line = Assert.Single(FailureLines());
        Assert.Contains("detail-D", line, StringComparison.Ordinal);
        Assert.DoesNotContain("reason-R", line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretContent, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHandlerThatThrows_WithoutADialog_ShowsTheReasonButLogsOnlyTheType()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.SaveRequested += (_, _) => throw new InvalidOperationException("alice-secret-account detail");

        Assert.False(await editor.SaveAsync(SecretContent));

        Assert.Contains("alice-secret-account", editor.NoticeText, StringComparison.Ordinal);
        string line = Assert.Single(FailureLines());
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretContent, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHandlerThatThrows_WithADialog_ShowsTheDialogAndLogsOnlyTheType()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        IDialogService proxy = DispatchProxy.Create<IDialogService, RecordingDialog>();
        RecordingDialog dialog = (RecordingDialog)(object)proxy;
        editor.SetDialogService(proxy);
        editor.SaveRequested += (_, _) => throw new InvalidOperationException("alice-secret-account detail");

        Assert.False(await editor.SaveAsync(SecretContent));

        Assert.Equal(1, dialog.ErrorCount);
        string line = Assert.Single(FailureLines());
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMetadataRefusal_IsShownEverywhere_AndLoggedWithItsVerdictAndAMaskedPath()
    {
        Reporting reporting = await Reporting.CreateAsync();

        reporting.Report(
            new SftpMetadataPreservationException(SftpMetadataPreflightVerdict.ToolingUnavailable, "/home/alice/a.conf"),
            "/home/alice/a.conf");

        string expected = reporting.Localizer.Format("ErrorSftpReplaceRefusedTooling", "/home/alice/a.conf");
        Assert.Equal(expected, reporting.Sftp.StatusText);
        Assert.Equal(string.Format(reporting.Localizer["EditorSaveErrorMessage"], expected), reporting.Editor.NoticeText);

        string line = Assert.Single(FailureLines());
        Assert.Contains("ToolingUnavailable", line, StringComparison.Ordinal);
        Assert.Contains("~/a.conf", line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASudoRefusal_NamesNeitherTheAccountNorTheServerText_InTheLog()
    {
        Reporting reporting = await Reporting.CreateAsync();

        reporting.Report(
            new SudoAuthenticationException(SudoFailureKind.NotPermitted, "alice is not in the sudoers file"),
            "/etc/app.conf");

        string line = Assert.Single(FailureLines());
        Assert.Contains(nameof(SudoAuthenticationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", line, StringComparison.Ordinal);
        Assert.DoesNotContain("sudoers", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASudoNotRun_ShowsTheSameReasonInTheStatusLineAndTheEditor()
    {
        Reporting reporting = await Reporting.CreateAsync();
        SftpSudoNotRunException failure = new(
            SftpSudoDecision.RefusedBySetting,
            new SftpPermissionDeniedException("denied"));

        reporting.Report(failure, "/etc/app.conf");

        string reason = reporting.Sftp.DescribeTransferError(failure);
        Assert.Equal(reason, reporting.Sftp.StatusText);
        Assert.Equal(string.Format(reporting.Localizer["EditorSaveErrorMessage"], reason), reporting.Editor.NoticeText);
        Assert.Contains(nameof(SftpPermissionDeniedException), Assert.Single(FailureLines()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnrecognisedFailure_WritesExactlyOneLine_WithoutItsMessage()
    {
        Reporting reporting = await Reporting.CreateAsync();

        reporting.Report(new IOException("disk exploded for alice-secret-account"), "/etc/app.conf");

        Assert.Equal(reporting.Localizer["SftpStatusTransferFailed"], reporting.Sftp.StatusText);
        string line = Assert.Single(AllFailureLines());
        Assert.Contains(nameof(IOException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalWrappedByTheSudoGate_IsNotLoggedWithItsRemoteText()
    {
        Reporting reporting = await Reporting.CreateAsync();
        SftpSudoNotRunException failure = new(
            SftpSudoDecision.RefusedBySetting,
            new InvalidOperationException("sudo upload failed (exit 1): alice-secret-account is not allowed"));

        reporting.Report(failure, "/etc/app.conf");

        string line = Assert.Single(AllFailureLines());
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("alice-secret-account", line, StringComparison.Ordinal);
    }

    // The line the editor writes for a failed save.
    private IReadOnlyList<string> FailureLines() => ReadLog("EmbeddedEditor save failed");

    // Every line either side could write about a failure: the editor's, and the describer's own.
    private IReadOnlyList<string> AllFailureLines()
        => ReadLog("EmbeddedEditor save failed", "EmbeddedSFTP transfer failed");

    private IReadOnlyList<string> ReadLog(params string[] markers)
    {
        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        return File.ReadAllLines(path)
            .Where(line => markers.Any(marker => line.Contains(marker, StringComparison.Ordinal)))
            .ToList();
    }

    /// <summary>The pane's view model and the editor's, joined by the reporter as the view joins them.</summary>
    private sealed class Reporting
    {
        private Reporting(LocalizationManager localizer, EmbeddedSftpViewModel sftp, EmbeddedEditorViewModel editor)
        {
            Localizer = localizer;
            Sftp = sftp;
            Editor = editor;
        }

        public LocalizationManager Localizer { get; }

        public EmbeddedSftpViewModel Sftp { get; }

        public EmbeddedEditorViewModel Editor { get; }

        public static async Task<Reporting> CreateAsync()
        {
            LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
            EmbeddedSftpViewModel sftp = new(new FakeUiDispatcher());
            FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField(
                "_localizer",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field!.SetValue(sftp, localizer);
            return new Reporting(localizer, sftp, EditorTestSupport.RemoteEditor(localizer));
        }

        public void Report(Exception failure, string remotePath)
            => InlineSaveFailureReporter.Report(Sftp, Editor.ReportSaveFailure, remotePath, failure);
    }

    /// <summary>A dialog service that counts the errors it was asked to show and does nothing else.</summary>
    public class RecordingDialog : DispatchProxy
    {
        public int ErrorCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowError))
            {
                ErrorCount++;
            }

            return null;
        }
    }
}

internal static class EditorTestSupport
{
    public static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return manager;
    }

    public static EmbeddedEditorViewModel RemoteEditor(LocalizationManager localizer)
    {
        EmbeddedEditorViewModel editor = new(localizer);
        editor.LoadContent("remote.txt");
        editor.NotifyTextChanged();
        return editor;
    }
}
