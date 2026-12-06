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

using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Import;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Abstraction for showing dialogs from ViewModels without referencing WPF types.
/// All methods are async to support both modal dialogs and potential future
/// non-blocking implementations.
/// </summary>
public interface IDialogService
{
    /// <summary>
    /// Shows a confirmation dialog with OK/Cancel buttons.
    /// </summary>
    /// <param name="title">Dialog title (locale key or pre-resolved text).</param>
    /// <param name="message">Dialog message body.</param>
    /// <param name="severity">Visual severity hint: "info", "warning", or "error".</param>
    /// <returns>True if the user confirmed, false if cancelled.</returns>
    Task<bool> ShowConfirmAsync(string title, string message, string severity = "info");

    /// <summary>
    /// Confirmation variant that can render above a topmost popup (e.g. the Ctrl+K
    /// command palette). Default implementation ignores <paramref name="topmost"/>
    /// and delegates to the 3-arg overload, so existing implementations need no change.
    /// </summary>
    Task<bool> ShowConfirmAsync(string title, string message, string severity, bool topmost)
        => ShowConfirmAsync(title, message, severity);

    /// <summary>
    /// Confirmation whose buttons are named after the acts they perform, with the
    /// non-destructive one taking Enter.
    /// </summary>
    /// <remarks>
    /// The plain overloads label their buttons Yes and No and make the affirmative the
    /// default. That is wrong wherever the affirmative destroys something and the user
    /// has been pressing Enter at a surface that was not responding - which is exactly
    /// the situation this exists for. A default implementation forwards to the plain
    /// overload so existing implementations need no change.
    /// </remarks>
    /// <param name="confirmLabel">Label for the answer that performs the act.</param>
    /// <param name="declineLabel">Label for the answer that does nothing, and takes Enter.</param>
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string severity,
        string confirmLabel,
        string declineLabel)
        => ShowConfirmAsync(title, message, severity);

    /// <summary>
    /// The labeled confirmation that can render above a topmost popup (e.g. the Ctrl+K
    /// command palette). It declines by default, like the labeled overload it extends: the
    /// decline button takes Enter and Escape, and an application that is shutting down
    /// answers false. A default implementation ignores <paramref name="topmost"/> and
    /// forwards to the labeled overload so existing implementations need no change.
    /// </summary>
    /// <param name="confirmLabel">Label for the answer that performs the act.</param>
    /// <param name="declineLabel">Label for the answer that does nothing, and takes Enter.</param>
    /// <param name="topmost">Whether the dialog renders above a topmost popup.</param>
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string severity,
        string confirmLabel,
        string declineLabel,
        bool topmost)
        => ShowConfirmAsync(title, message, severity, confirmLabel, declineLabel);

    /// <summary>
    /// The labeled confirmation that closes, answering false, when <paramref name="cancellationToken"/>
    /// is cancelled: a question whose reason has gone must not stay on screen. A default
    /// implementation ignores the token and forwards to the overload without it, so existing
    /// implementations need no change.
    /// </summary>
    /// <param name="confirmLabel">Label for the answer that performs the act.</param>
    /// <param name="declineLabel">Label for the answer that does nothing, and takes Enter.</param>
    /// <param name="topmost">Whether the dialog renders above a topmost popup.</param>
    /// <param name="cancellationToken">Cancelled when the question no longer applies.</param>
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string severity,
        string confirmLabel,
        string declineLabel,
        bool topmost,
        CancellationToken cancellationToken)
        => ShowConfirmAsync(title, message, severity, confirmLabel, declineLabel, topmost);

    /// <summary>
    /// The labeled confirmation in a large dialog, for a long message such as a preview that has to be
    /// read before it is accepted. A default implementation shows the ordinary labeled confirmation, so
    /// existing implementations need no change.
    /// </summary>
    /// <param name="confirmLabel">Label for the answer that performs the act.</param>
    /// <param name="declineLabel">Label for the answer that does nothing, and takes Enter.</param>
    Task<bool> ShowLargeConfirmAsync(
        string title,
        string message,
        string severity,
        string confirmLabel,
        string declineLabel)
        => ShowConfirmAsync(title, message, severity, confirmLabel, declineLabel);

    /// <summary>
    /// Shows a three-choice dialog (Save / Discard / Cancel).
    /// </summary>
    /// <returns>True = Save, false = Discard, null = Cancel.</returns>
    Task<bool?> ShowSaveDiscardCancelAsync(string title, string message);

    /// <summary>
    /// Asks the user to pick one of several named answers, or to cancel.
    /// </summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="message">The question.</param>
    /// <param name="choices">One label per answer, in display order.</param>
    /// <param name="defaultIndex">The answer Enter picks.</param>
    /// <param name="cancelLabel">Label of the button that picks nothing, and takes Escape.</param>
    /// <returns>The index of the answer picked, or null when the user cancelled.</returns>
    /// <remarks>
    /// The default implementation answers with <paramref name="defaultIndex"/> without asking,
    /// so a surface with no dialog to show - a test double, a headless host - behaves as if the
    /// user pressed Enter, and existing implementations need no change.
    /// </remarks>
    Task<int?> ShowChoiceAsync(
        string title,
        string message,
        IReadOnlyList<string> choices,
        int defaultIndex,
        string cancelLabel)
        => Task.FromResult<int?>(defaultIndex);

    /// <summary>
    /// Opens a scope in which the choice dialogs this call shows are closed, as if the user had
    /// cancelled them, when <paramref name="ct"/> is cancelled. Dispose the scope when the question
    /// is over. Only the dialogs shown under this scope are closed: never another caller's, never
    /// one shown with no scope.
    /// </summary>
    /// <param name="ct">Cancelled when the question lost its meaning while it was open.</param>
    /// <remarks>
    /// The default does nothing: a surface with no dialog to show has nothing to close.
    /// </remarks>
    IDisposable BeginCancellableChoice(CancellationToken ct) => NoChoiceScope.Instance;

    /// <summary>
    /// Shows a text input dialog and returns the entered value.
    /// </summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="prompt">Descriptive prompt label.</param>
    /// <param name="defaultValue">Pre-filled text, or null for empty.</param>
    /// <returns>The entered string, or null if the user cancelled.</returns>
    Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null);

    /// <summary>
    /// Shows a password input dialog and returns the entered secret.
    /// </summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="prompt">Descriptive prompt label.</param>
    /// <param name="cancellationToken">Cancellation token checked before showing the dialog.</param>
    /// <returns>The entered password, or null if the user cancelled.</returns>
    Task<string?> ShowPasswordInputAsync(
        string title,
        string prompt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows the password input dialog with a choice to remember the password on this computer.
    /// </summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="prompt">Descriptive prompt label.</param>
    /// <param name="rememberLabel">The label of the remember choice.</param>
    /// <param name="cancellationToken">Cancellation token checked before showing the dialog.</param>
    /// <returns>The entered password and the choice, or null if the user cancelled.</returns>
    /// <remarks>A test double that only answers the plain prompt never remembers.</remarks>
    async Task<PasswordPromptResult?> ShowPasswordInputWithRememberAsync(
        string title,
        string prompt,
        string rememberLabel,
        CancellationToken cancellationToken = default)
    {
        string? password = await ShowPasswordInputAsync(title, prompt, cancellationToken).ConfigureAwait(false);
        return password is null ? null : new PasswordPromptResult(password, Remember: false);
    }

    /// <summary>
    /// Shows the server add/edit dialog.
    /// </summary>
    /// <param name="editVm">Pre-populated ViewModel for edit mode, or null for add mode.</param>
    /// <returns>The dialog result containing the DTO and save status, or null if cancelled.</returns>
    Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null);

    /// <summary>
    /// Shows the SSH gateway add/edit dialog.
    /// </summary>
    /// <param name="editVm">Pre-populated ViewModel for edit mode, or null for add mode.</param>
    /// <returns>The dialog result containing the DTO and save status, or null if cancelled.</returns>
    Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null);

    /// <summary>
    /// Shows the read-only gateway overview dialog.
    /// </summary>
    Task ShowGatewayOverviewAsync(GatewayOverviewDialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shows the dialog of the unsaved remote edits kept on this computer and returns when it
    /// closes. Default no-op so headless test doubles need not implement it; the WPF
    /// implementation overrides it.
    /// </summary>
    /// <param name="viewModel">The dialog view model that lists, previews, saves and discards.</param>
    Task ShowRecoveredEditsDialogAsync(RecoveredEditsDialogViewModel viewModel) => Task.CompletedTask;

    /// <summary>
    /// Shows the scheduled task add/edit dialog.
    /// </summary>
    /// <param name="editVm">Pre-populated ViewModel for edit mode, or null for add mode.</param>
    /// <returns>The dialog result containing the DTO and save status, or null if cancelled.</returns>
    Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(ScheduledTaskDialogViewModel? editVm = null);

    /// <summary>
    /// Shows the PIN entry dialog for authentication.
    /// </summary>
    /// <param name="viewModel">The PIN dialog ViewModel managing verification state.</param>
    Task ShowPinDialogAsync(PinDialogViewModel viewModel);

    /// <summary>
    /// Shows the blocking master-password unlock dialog for the vault at startup.
    /// Default no-op so headless test doubles need not implement it; the WPF
    /// implementation overrides it.
    /// </summary>
    /// <param name="viewModel">The unlock dialog ViewModel managing unlock + lockout state.</param>
    Task ShowVaultUnlockDialogAsync(VaultUnlockDialogViewModel viewModel) => Task.CompletedTask;

    /// <summary>Shows the "Enable master password" dialog. Default no-op for test doubles.</summary>
    /// <param name="viewModel">The enable dialog ViewModel.</param>
    Task ShowVaultEnableDialogAsync(VaultEnableDialogViewModel viewModel) => Task.CompletedTask;

    /// <summary>Shows the "Change master password" dialog. Default no-op for test doubles.</summary>
    /// <param name="viewModel">The change-password dialog ViewModel.</param>
    Task ShowVaultChangePasswordDialogAsync(VaultChangePasswordDialogViewModel viewModel) => Task.CompletedTask;

    /// <summary>Shows the "Disable master password" dialog. Default no-op for test doubles.</summary>
    /// <param name="viewModel">The disable dialog ViewModel.</param>
    Task ShowVaultDisableDialogAsync(VaultDisableDialogViewModel viewModel) => Task.CompletedTask;

    /// <summary>
    /// Shows the PIN setup dialog for setting, changing, or removing the application PIN.
    /// </summary>
    /// <param name="viewModel">The PIN setup dialog ViewModel managing setup state.</param>
    /// <returns>The completed setup result, or null if cancelled.</returns>
    Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel);

    /// <summary>
    /// Shows the startup restore dialog for a previously saved session snapshot.
    /// Returns <c>null</c> when the user dismisses the dialog via the window close button.
    /// </summary>
    Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(SnapshotRestoreDialogViewModel viewModel);

    /// <summary>
    /// Shows the .rdp import preview dialog and returns the user's selection,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel);

    /// <summary>
    /// Shows the OpenSSH config import preview dialog and returns the import outcome,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult);

    /// <summary>
    /// Shows the PuTTY sessions import preview dialog and returns the import outcome,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult);

    /// <summary>
    /// Shows the known_hosts import preview dialog and returns the import outcome,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview);

    /// <summary>
    /// Shows the trusted host key details dialog.
    /// </summary>
    Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel);

    /// <summary>
    /// Shows the read-only import report of a shared session source. Returns once it is closed.
    /// </summary>
    /// <remarks>A test double that does not show dialogs has nothing to show it in.</remarks>
    Task ShowSharedSessionImportReportAsync(SharedSessionImportReportDialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shows the masked terminal text for review, with a Copy that places it on the clipboard.
    /// Returns once the dialog is closed.
    /// </summary>
    /// <remarks>A test double that does not show dialogs has nothing to show it in.</remarks>
    Task ShowMaskedCopyAsync(MaskedCopyDialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shows known_hosts import conflicts and returns the user's resolution,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
        ImportKnownHostsConflictDialogViewModel viewModel);

    /// <summary>
    /// Shows the Command Library picker dialog and returns the selected action,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
        CommandLibraryPickerDialogViewModel viewModel,
        AutoPrefillContext? prefillContext = null,
        string? existingActionId = null,
        IReadOnlyDictionary<string, string>? existingValues = null);

    /// <summary>
    /// Shows the terminal macro editor dialog and returns the requested save/delete action,
    /// or <c>null</c> when the user cancels.
    /// </summary>
    Task<MacroEditorDialogResult?> ShowMacroEditorAsync(TerminalMacro macro)
    {
        ArgumentNullException.ThrowIfNull(macro);
        return Task.FromResult<MacroEditorDialogResult?>(null);
    }

    /// <summary>
    /// Shows the bulk port edit dialog and returns the validated port value,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken);

    /// <summary>
    /// Shows the bulk username edit dialog and returns the validated username value,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<string?> ShowBulkEditUsernameAsync(int count, string? initialUsername, CancellationToken cancellationToken);

    /// <summary>
    /// Shows the bulk password edit dialog (with confirmation field) and returns
    /// the plaintext password, or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken);

    /// <summary>
    /// Shows the bulk gateway edit dialog and returns one explicit routing choice,
    /// or <c>null</c> when the dialog is cancelled.
    /// </summary>
    Task<ServerBulkEditGatewayResult?> ShowBulkEditGatewayAsync(
        int count,
        IReadOnlyList<GatewayOption> availableGateways,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<ServerBulkEditGatewayResult?>(null);
    }

    /// <summary>
    /// Shows a non-blocking error notification.
    /// </summary>
    /// <param name="title">Error title.</param>
    /// <param name="message">Error details.</param>
    void ShowError(string title, string message);

    /// <summary>
    /// Shows a non-blocking informational notification.
    /// </summary>
    /// <param name="title">Info title.</param>
    /// <param name="message">Info details.</param>
    void ShowInfo(string title, string message);

    /// <summary>
    /// Shows a non-blocking warning notification.
    /// </summary>
    /// <param name="title">Warning title.</param>
    /// <param name="message">Warning details.</param>
    void ShowWarning(string title, string message);
}

/// <summary>A password typed in the password input dialog, and whether to remember it.</summary>
/// <param name="Password">The password; may be empty.</param>
/// <param name="Remember">Whether the user chose to remember it on this computer.</param>
public sealed record PasswordPromptResult(string Password, bool Remember);

/// <summary>The scope of a surface that has no choice dialog to close.</summary>
internal sealed class NoChoiceScope : IDisposable
{
    public static readonly NoChoiceScope Instance = new();

    public void Dispose()
    {
    }
}
