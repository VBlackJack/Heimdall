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
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>What the recovered edits tests share: the doubles of the dialog service and the picker, and a way to build entries.</summary>
internal static class RecoveredEditsTestSupport
{
    internal static readonly DateTimeOffset FirstKept = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    internal static LocalizationManager LoadEnglish()
    {
        LocalizationManager localizer = new();
        localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en").GetAwaiter().GetResult();
        return localizer;
    }

    internal static RecoveredEditRequest Request(
        string text,
        string fileName = "app.conf",
        DateTimeOffset? created = null,
        RecoveredEditEncodingKind kind = RecoveredEditEncodingKind.Utf8,
        byte[]? preamble = null,
        RecoveredEditReason reason = RecoveredEditReason.Reconnect,
        string host = "host.example",
        string remotePath = "/etc/app/app.conf")
        => new(
            text,
            created ?? FirstKept,
            Guid.NewGuid(),
            reason,
            "profile-1",
            "Pane title",
            host,
            remotePath,
            fileName,
            kind,
            preamble ?? [],
            DecodedWithFallback: kind == RecoveredEditEncodingKind.Latin1);

    /// <summary>
    /// A dialog service that opens nothing: it records the confirmations and the dialogs it was
    /// asked for, and can hold an answer back until the test releases it.
    /// </summary>
    internal sealed class RecordingDialogs : IDialogService
    {
        public bool ConfirmResult { get; set; } = true;

        /// <summary>When set, the confirmation waits for it instead of answering at once.</summary>
        public TaskCompletionSource<bool>? ConfirmGate { get; set; }

        public int ConfirmCalls { get; private set; }

        public string? LastTitle { get; private set; }

        public string? LastMessage { get; private set; }

        public string? LastSeverity { get; private set; }

        public string? LastConfirmLabel { get; private set; }

        public string? LastDeclineLabel { get; private set; }

        public List<RecoveredEditsDialogViewModel> OpenedRecoveredEdits { get; } = [];

        /// <summary>What the recovered edits dialog does while it is "open"; the default closes at once.</summary>
        public Func<RecoveredEditsDialogViewModel, Task>? RecoveredEditsBehavior { get; set; }

        public Task ShowRecoveredEditsDialogAsync(RecoveredEditsDialogViewModel viewModel)
        {
            OpenedRecoveredEdits.Add(viewModel);
            return RecoveredEditsBehavior?.Invoke(viewModel) ?? Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info")
            => ShowConfirmAsync(title, message, severity, string.Empty, string.Empty, topmost: false);

        /// <summary>The token the last confirmation was given; it is cancelled when the question no longer applies.</summary>
        public CancellationToken LastToken { get; private set; }

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity,
            string confirmLabel,
            string declineLabel,
            bool topmost,
            CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            return ShowConfirmAsync(title, message, severity, confirmLabel, declineLabel, topmost);
        }

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity,
            string confirmLabel,
            string declineLabel,
            bool topmost)
        {
            ConfirmCalls++;
            LastTitle = title;
            LastMessage = message;
            LastSeverity = severity;
            LastConfirmLabel = confirmLabel;
            LastDeclineLabel = declineLabel;
            return ConfirmGate?.Task ?? Task.FromResult(ConfirmResult);
        }

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message)
            => throw new NotSupportedException();

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
            => throw new NotSupportedException();

        public Task<string?> ShowPasswordInputAsync(
            string title,
            string prompt,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(ScheduledTaskDialogViewModel? editVm = null)
            => throw new NotSupportedException();

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(SnapshotRestoreDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult)
            => throw new NotSupportedException();

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult)
            => throw new NotSupportedException();

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview)
            => throw new NotSupportedException();

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel)
            => throw new NotSupportedException();

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null)
            => throw new NotSupportedException();

        public Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<string?> ShowBulkEditUsernameAsync(
            int count,
            string? initialUsername,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public void ShowError(string title, string message) => throw new NotSupportedException();

        public void ShowInfo(string title, string message) => throw new NotSupportedException();

        public void ShowWarning(string title, string message) => throw new NotSupportedException();
    }

    /// <summary>The Save as picker, answering with what the test hands it, now or later.</summary>
    internal sealed class FakeFileDialogs : IRecoveredEditFileDialogs
    {
        /// <summary>The path to answer with; null is a cancel.</summary>
        public string? Target { get; set; }

        /// <summary>When set, the picker waits for it instead of answering at once.</summary>
        public TaskCompletionSource<string?>? Gate { get; set; }

        /// <summary>When set, the picker fails with it.</summary>
        public Exception? Failure { get; set; }

        public int PickCalls { get; private set; }

        public string? LastSuggestedName { get; private set; }

        public Task<string?> PickSaveTargetAsync(string suggestedFileName)
        {
            PickCalls++;
            LastSuggestedName = suggestedFileName;
            if (Failure is not null)
            {
                return Task.FromException<string?>(Failure);
            }

            return Gate?.Task ?? Task.FromResult(Target);
        }
    }
}
