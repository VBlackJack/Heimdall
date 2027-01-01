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

using System.Collections.Frozen;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Services;

/// <summary>
/// The decisions the exit path takes, as pure predicates: one place for each rule, so
/// the windows and handlers that apply them cannot hold diverging copies.
/// </summary>
/// <remarks>
/// The main window already returned early on a shutting-down application; the floating
/// windows did not, and polled their close guards interactively while the application
/// was exiting. The unhandled-exception handler showed a modal dialog with no such
/// guard, so a fault during teardown kept the process alive until someone clicked it.
/// Each rule below is the one the main window already followed, made shared.
/// </remarks>
internal static class ShutdownDecisions
{
    /// <summary>
    /// The pane statuses of a session that quitting the application really ends: a connected
    /// session and an embedded remote session (WinRM), which is a live remote PowerShell hosted
    /// inside Heimdall for its whole life. Deliberately not the set the close-tab prompts use
    /// (<c>ConnectionStateSets.Connected</c>): that one also holds the external-client status,
    /// and an external client (mstsc, PuTTY, a browser) is a separate process that survives the
    /// exit, so counting it would ask a false question at every quit.
    /// </summary>
    /// <remarks>
    /// Compared ordinally against the exact tokens: the status can also be free failure text,
    /// which an enum parse would accept in forms such as a number or a comma list. A wrong
    /// count only adds or removes a confirmation question, so the strict match is the safe one.
    /// </remarks>
    private static readonly FrozenSet<string> EndedByQuitStatuses =
        new[] { SessionStatusTokens.Connected, SessionStatusTokens.RemoteSessionHandedOff }
            .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Locale key of the title of the exit confirmation.</summary>
    private const string ExitConfirmationTitleKey = "ConfirmCloseSessionGroupTitle";

    /// <summary>Locale key of the message of the exit confirmation: open and connected counts.</summary>
    private const string ExitConfirmationMessageKey = "ConfirmCloseSessionGroupMessage";

    /// <summary>
    /// The title and message of the question asked on exit while sessions are connected.
    /// The message carries two numbers, the sessions that will close and the ones still
    /// connected, and is formatted through the localizer so a mismatch between the template
    /// and its arguments cannot throw on the close path.
    /// </summary>
    /// <param name="localizer">The localizer of the active language.</param>
    /// <param name="openSessionCount">Every open session, attached and detached alike.</param>
    /// <param name="connectedSessionCount">The open sessions that are still connected.</param>
    public static (string Title, string Message) BuildExitConfirmation(
        LocalizationManager localizer,
        int openSessionCount,
        int connectedSessionCount)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        return (
            localizer[ExitConfirmationTitleKey],
            localizer.Format(ExitConfirmationMessageKey, openSessionCount, connectedSessionCount));
    }

    /// <summary>
    /// Whether a floating window may poll its close guards, which can prompt the user.
    /// Never while the application is shutting down: exit owns every session then, and
    /// a prompt would hold the process - and the update relauncher waiting on it.
    /// </summary>
    public static bool FloatingWindowShouldPollGuards(
        bool isShuttingDown,
        bool closeGranted,
        bool reattached,
        bool hostIsGuard)
        => !isShuttingDown && !closeGranted && !reattached && hostIsGuard;

    /// <summary>
    /// Whether a closing floating window should run the interactive session close
    /// itself. During shutdown it only hands the session back to the main collection,
    /// so the exit snapshot records it and the silent close tears it down.
    /// </summary>
    public static bool FloatingWindowShouldCloseSessionInteractively(bool isShuttingDown, bool reattached)
        => !isShuttingDown && !reattached;

    /// <summary>
    /// Whether an unhandled exception may be shown in a dialog. During shutdown it is
    /// logged and flushed only: a modal box on the way out stops the process from ending.
    /// </summary>
    public static bool ShouldShowUnhandledExceptionDialog(bool isShuttingDown) => !isShuttingDown;

    /// <summary>
    /// Whether the warning about a host key removal that could not be saved may be shown. The
    /// exit flush can be the write that fails: during shutdown the log alone records it.
    /// </summary>
    public static bool ShouldShowHostKeyNotSavedWarning(bool isShuttingDown) => !isShuttingDown;

    /// <summary>
    /// How an exception that reached the AppDomain handler is surfaced, on whatever thread
    /// it crashed. The dialog rule is <see cref="ShouldShowUnhandledExceptionDialog"/>, the
    /// one the dispatcher hook applies: the AppDomain handler showed its dialog with no such
    /// guard, and blocked the crashing thread on the UI thread to do it, so a worker that
    /// died during teardown held the exit - and the update relauncher waiting on it.
    /// </summary>
    public static UnhandledExceptionRoute RouteAppDomainUnhandledException(
        bool isShuttingDown,
        bool dispatcherShutdownStarted,
        bool onDispatcherThread)
    {
        if (!ShouldShowUnhandledExceptionDialog(isShuttingDown) || dispatcherShutdownStarted)
        {
            return UnhandledExceptionRoute.LogOnly;
        }

        return onDispatcherThread
            ? UnhandledExceptionRoute.ShowInline
            : UnhandledExceptionRoute.ShowOnDispatcher;
    }

    /// <summary>
    /// How many sessions quitting the application will end, counting the ones detached into
    /// floating windows. The close confirmation counted the main collection only, and detaching
    /// removes a session from it: three detached sessions produced a count of zero.
    /// </summary>
    /// <remarks>
    /// A session counts when one of its panes is <c>Connected</c> or <c>RemoteSessionHandedOff</c>
    /// (an embedded WinRM session). <c>LaunchedExternalClient</c> does not count: that client is
    /// a separate process which outlives Heimdall, and for some of them there is no signal that
    /// it ended. Every other status (connecting, reconnecting, disconnecting, error,
    /// disconnected, free failure text, empty) does not count either.
    /// </remarks>
    public static int CountConnectedSessions(
        IEnumerable<SessionTabViewModel> attached,
        IEnumerable<SessionTabViewModel> detached)
    {
        ArgumentNullException.ThrowIfNull(attached);
        ArgumentNullException.ThrowIfNull(detached);
        return attached.Concat(detached).Count(IsConnected);
    }

    private static bool IsConnected(SessionTabViewModel session)
        => SplitTreeHelper.EnumerateLeaves(session.RootContent)
            .Any(pane => pane.Status is not null && EndedByQuitStatuses.Contains(pane.Status));
}

/// <summary>Where an unhandled exception goes once it is logged and flushed.</summary>
internal enum UnhandledExceptionRoute
{
    /// <summary>Logged and flushed only: no dialog, and no wait on the UI thread.</summary>
    LogOnly,

    /// <summary>Shown directly: the crash is on the UI thread itself.</summary>
    ShowInline,

    /// <summary>Posted to the UI thread, the crashing thread waiting for the dialog with a bound.</summary>
    ShowOnDispatcher,
}
