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

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Heimdall.Core.Logging;

namespace Heimdall.Rdp;

/// <summary>
/// Detects RDP credential dialog (CredUI) windows and auto-fills the password.
/// Uses EnumWindows to find secondary CredUI dialogs that are invisible to
/// Process.MainWindowTitle (which returns only one window per process).
/// </summary>
public static partial class CredentialAutofill
{
    #region Win32 P/Invoke

    private delegate bool EnumWindowsDelegate(IntPtr hWnd, IntPtr lParam);
    private delegate bool EnumChildWindowsDelegate(IntPtr hWnd, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumWindowsDelegate lpEnumFunc, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(IntPtr hWndParent, EnumChildWindowsDelegate lpEnumFunc, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumThreadWindows(uint dwThreadId, EnumWindowsDelegate lpfn, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(IntPtr hWnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(IntPtr hWnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameW(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong32(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessageString(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetWindow")]
    private static partial IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size;
        internal uint Tick;
    }

    private const int GWL_STYLE = -16;
    private const long ES_PASSWORD = 0x0020L;
    private const uint WM_SETTEXT = 0x000C;
    private const uint BM_CLICK = 0x00F5;
    private const uint GW_OWNER = 4;

    // Why a broker prompt that passed the host hint is still not filled.
    private const string HostNameNotWholeReason = "host-name-not-whole";
    private const string OwnerUnknownReason = "owner-unknown";
    private const string OtherProcessOwnerReason = "owned-by-another-process";
    private const string NotSurfaceOwnerReason = "not-owned-by-session-surface";
    private const string NoSurfaceReason = "no-session-surface";

    #endregion

    /// <summary>
    /// Whether a dialog's owner window is the given session surface, or sits inside it.
    /// </summary>
    /// <remarks>
    /// The credential prompt the embedded control raises is owned by a window of the control that
    /// raised it, so the owner is what tells two sessions' prompts apart inside one process: their
    /// titles are the same word and neither carries a host.
    /// </remarks>
    private static bool IsOwnedBySurface(IntPtr ownerHandle, IntPtr surfaceHandle)
        => ownerHandle != IntPtr.Zero
            && (ownerHandle == surfaceHandle || IsChild(surfaceHandle, ownerHandle));

    /// <summary>When Windows last saw user input, or null when it cannot say.</summary>
    private static uint? ReadLastInputTick()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? info.Tick : null;
    }

    internal static bool HasPasswordStyle(long style) => (style & ES_PASSWORD) != 0;

    private static long GetWindowStyle(IntPtr hWnd)
        => IntPtr.Size == 8
            ? GetWindowLongPtr64(hWnd, GWL_STYLE).ToInt64()
            : GetWindowLong32(hWnd, GWL_STYLE);

    #region Configuration

    /// <summary>Default interval between window scans.</summary>
    private static readonly TimeSpan DefaultScanInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>Default delay after bringing the credential dialog to the foreground.</summary>
    private static readonly TimeSpan DefaultFocusDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// How many later scans may find the confirmation of a filled prompt still disabled before the
    /// prompt is left to the user: enough for one that is still drawing itself.
    /// </summary>
    private const int ConfirmationRecheckLimit = 6;

    private static readonly JsonSerializerOptions DiagnosticJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Known credential broker process names spawned by Windows for CredUI.</summary>
    private static readonly string[] CredentialBrokerProcessNames =
        ["CredentialUIBroker", "LogonUI", "consent"];

    /// <summary>
    /// Known top-level classes used by modern CredUI hosts.
    /// Note: "#32770" (generic Win32 dialog) is intentionally excluded to avoid
    /// matching unrelated dialogs (e.g., Open File, Save As, confirmation prompts).
    /// </summary>
    private static readonly string[] CredentialDialogClassNames =
        ["Credential Dialog Xaml Host", "Windows Security"];

    /// <summary>
    /// Regex pattern matching credential dialog titles across supported locales.
    /// Covers common Windows Security and CredUI titles, plus mstsc prompts.
    /// </summary>
    /// <remarks>
    /// The stems take their plural ending so that <see cref="TitleNamesHost"/> sees the whole word
    /// as generic. Only that ending, not any letters: "credentialsrv" is a host name.
    /// </remarks>
    internal static readonly Regex TitlePattern = new(
        @"Windows Security"
        + @"|S[e\u00e9]curit[e\u00e9](\s+de)?\s+Windows"
        + @"|Windows-Sicherheit"
        + @"|Seguridad de Windows"
        + @"|Sicurezza di Windows"
        + @"|Seguran[c\u00e7]a do Windows"
        + @"|Windows-beveiliging"
        + @"|Zabezpieczenia systemu Windows"
        + @"|Credentials?|Credenziale|Credencial(es)?|Anmeldeinformation(en)?"
        + @"|mstsc",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Regex pattern matching password fields in UI Automation trees, in the locales
    /// <see cref="TitlePattern"/> recognises a dialog in. Consulted after the IsPassword flag,
    /// which most dialogs set; this is the name fallback for the ones that do not.
    /// </summary>
    internal static readonly Regex PasswordFieldPattern = new(
        @"Password|Mot de passe|Kennwort|Contrase\u00f1a|Senha|Wachtwoord|Has\u0142o",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Regex pattern matching confirmation buttons in credential dialogs, in the locales
    /// <see cref="TitlePattern"/> recognises a dialog in.
    /// </summary>
    /// <remarks>
    /// The title pattern claimed eight locales while this one named the buttons of two, so on the
    /// other six the UI Automation path fell through to "the first enabled button", which on the
    /// Windows Security dialog can be the choices link rather than the confirmation. A leading
    /// ampersand is the classic Win32 mnemonic and is accepted on every label.
    /// </remarks>
    internal static readonly Regex OkButtonPattern = new(
        @"^&?(OK"
        + @"|Sign in|Connect"
        + @"|Se connecter|Connexion"
        + @"|Anmelden|Verbinden"
        + @"|Iniciar sesi\u00f3n|Conectar|Aceptar"
        + @"|Accedi|Connetti"
        + @"|Entrar|Ligar"
        + @"|Aanmelden|Verbinding maken"
        + @"|Zaloguj si\u0119|Po\u0142\u0105cz)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    #endregion

    /// <summary>
    /// Polls for a CredUI credential dialog associated with the given mstsc process
    /// and fills in the password when found. The password is sent via WM_SETTEXT
    /// to the password edit control, then a Tab + Enter sequence submits the dialog.
    /// </summary>
    /// <param name="mstscProcessId">Process ID of the mstsc.exe instance.</param>
    /// <param name="targetHost">
    /// The host the session connects to. A prompt raised by a credential broker is filled only when
    /// its title names this host as a whole name, the generic words of the title apart.
    /// </param>
    /// <param name="password">Cleartext password to inject.</param>
    /// <param name="timeout">Maximum time to wait for the credential dialog to appear.</param>
    /// <param name="cancellationToken">Cancellation token to abort the operation.</param>
    /// <param name="sessionSurfaceHandle">
    /// The window of the embedded session the prompt must be owned by. Two embedded sessions
    /// prompting at once show two identical dialogs, and the owner is the only thing that says
    /// which belongs to which. <see cref="IntPtr.Zero"/> for an external client: its own windows
    /// are told apart by process, and a broker prompt must be owned by a window of that process.
    /// </param>
    /// <returns>True if the password was successfully injected, false if timed out or cancelled.</returns>
    /// <exception cref="UnrecognizedCredentialConfirmationException">
    /// The password is in the prompt's field but no button is a known confirmation, the known one
    /// stayed disabled, or the user gave input before a later scan could press it. The watch is
    /// over: the user finishes by hand.
    /// </exception>
    /// <remarks>
    /// Measured on Windows 11: the prompt of the external client belongs to CredentialUIBroker, its
    /// title never names the host and its owner is a window of the client. With these rules such a
    /// prompt is left to the user.
    /// </remarks>
    public static async Task<bool> WaitAndFillAsync(
        int mstscProcessId,
        string targetHost,
        string password,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        IntPtr sessionSurfaceHandle = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var hostHintPattern = string.IsNullOrWhiteSpace(targetHost)
            ? null
            : new Regex(Regex.Escape(targetHost), RegexOptions.Compiled | RegexOptions.IgnoreCase);
        var passwordBuffer = password.ToCharArray();

        var deadline = DateTime.UtcNow + timeout;
        var scan = 0;

        // One process name per process for the life of this watcher. Every scan enumerates every
        // visible window and the name of its owner is one process handle each; without the cache
        // that was a handle per window every half second for up to ninety seconds.
        var processNames = new Dictionary<int, string>();

        // What this watch already did to each prompt it found.
        var promptStates = new Dictionary<IntPtr, PromptFillState>();

        string hintState = string.IsNullOrWhiteSpace(targetHost) ? "none" : "set";
        FileLogger.Info(
            $"CredentialAutofill started: pid={mstscProcessId} hostHint={hintState} timeout={timeout.TotalSeconds:0}s interval={DefaultScanInterval.TotalMilliseconds:0}ms surface=0x{sessionSurfaceHandle.ToInt64():X}");

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scan++;

                var target = FindCredentialDialog(
                    mstscProcessId,
                    targetHost,
                    hostHintPattern,
                    scan,
                    sessionSurfaceHandle,
                    processNames);
                if (target is not null)
                {
                    FileLogger.Info(
                        $"CredentialAutofill dialog candidate found on scan {scan}: handle=0x{target.Value.Handle.ToInt64():X} class={target.Value.ClassName} pid={target.Value.ProcessId} process={target.Value.ProcessName}");

                    // Allow the dialog to fully render.
                    await Task.Delay(DefaultFocusDelay, cancellationToken).ConfigureAwait(false);

                    if (!promptStates.TryGetValue(target.Value.Handle, out var promptState))
                    {
                        promptState = new PromptFillState();
                        promptStates.Add(target.Value.Handle, promptState);
                    }

                    if (InjectPassword(target.Value, passwordBuffer, promptState))
                    {
                        FileLogger.Info($"CredentialAutofill succeeded on scan {scan}");
                        return true;
                    }

                    FileLogger.Warn(
                        $"CredentialAutofill injection attempt failed on scan {scan}; continuing to watch for CredUI.");
                }

                await Task.Delay(DefaultScanInterval, cancellationToken).ConfigureAwait(false);
            }

            FileLogger.Info($"CredentialAutofill timed out after {scan} scans; brokerMatch=no-match.");
            return false;
        }
        finally
        {
            Array.Clear(passwordBuffer, 0, passwordBuffer.Length);
        }
    }

    /// <summary>
    /// Scans all visible top-level windows via EnumWindows to find a CredUI dialog
    /// matching the title pattern and owned by the target process or a known credential broker.
    /// </summary>
    private static WindowInfo? FindCredentialDialog(
        int mstscProcessId,
        string targetHost,
        Regex? hostHintPattern,
        int scan,
        IntPtr sessionSurfaceHandle,
        IDictionary<int, string> processNames)
    {
        var windows = GetVisibleWindows(processNames);
        var candidates = windows.Where(IsCredentialDialogCandidate).ToList();

        return SelectCredentialDialogTarget(
            mstscProcessId,
            hostHintPattern,
            candidates,
            scan,
            targetHost,
            windows.Count,
            sessionSurfaceHandle: sessionSurfaceHandle);
    }

    internal static WindowInfo? SelectCredentialDialogTarget(
        int mstscProcessId,
        Regex? hostHintPattern,
        IReadOnlyList<WindowInfo> candidates,
        int scan,
        string? targetHost = null,
        int? visibleWindowCount = null,
        Func<WindowInfo, bool>? isCredentialBroker = null,
        IntPtr sessionSurfaceHandle = default,
        Func<IntPtr, IntPtr, bool>? isOwnedBySurface = null,
        Func<IntPtr, int>? resolveOwnerProcessId = null)
    {
        var evaluation = EvaluateCredentialDialogTarget(
            mstscProcessId,
            hostHintPattern,
            candidates,
            scan,
            targetHost,
            visibleWindowCount,
            isCredentialBroker ?? (window => IsCredentialBroker(window.ProcessId, window.ProcessName)),
            sessionSurfaceHandle,
            isOwnedBySurface ?? IsOwnedBySurface,
            resolveOwnerProcessId ?? GetOwnerProcessId);

        // OS window titles are already public desktop metadata; log them as-is for diagnostics.
        FileLogger.Debug(
            "CredentialAutofillBrokerMatch "
            + JsonSerializer.Serialize(evaluation.Diagnostics, DiagnosticJsonOptions));

        if (evaluation.BrokerEnumerationException is not null)
        {
            FileLogger.Warn(
                "CredentialAutofillBrokerEnumerationFailed "
                + JsonSerializer.Serialize(
                    new CredentialBrokerEnumerationFailureLog(
                        scan,
                        !string.IsNullOrWhiteSpace(targetHost),
                        evaluation.BrokerEnumerationException.GetType().Name,
                        evaluation.BrokerEnumerationException.HResult),
                    DiagnosticJsonOptions));
        }

        FileLogger.Info(
            $"CredentialAutofill broker match outcome: scan={scan} outcome={evaluation.Diagnostics.Outcome} matchedHandle={evaluation.Diagnostics.MatchedHandle}");

        return evaluation.Selected;
    }

    /// <summary>
    /// Whether a dialog title names the host as a whole name, outside the generic words that mark
    /// it as a credential dialog.
    /// </summary>
    /// <remarks>
    /// A bare substring search finds a host called "win" or "sec" in "Windows Security", and "srv1"
    /// in a prompt for "srv10". The generic words are located in the title rather than cut out of
    /// it: cutting "Credential" out of "credentials" would leave an "s" standing as a name, and
    /// would break a host whose own name contains one of those words.
    /// </remarks>
    internal static bool TitleNamesHost(string title, string? targetHost)
    {
        if (string.IsNullOrWhiteSpace(targetHost))
        {
            return false;
        }

        var genericWords = TitlePattern.Matches(title);
        var isColonAddress = targetHost.Contains(':');

        for (var start = title.IndexOf(targetHost, StringComparison.OrdinalIgnoreCase);
             start >= 0;
             start = title.IndexOf(targetHost, start + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = start + targetHost.Length;
            if (!ContinuesName(title, start - 1, -1, isColonAddress)
                && !ContinuesName(title, end, 1, isColonAddress)
                && !genericWords.Any(word => word.Index <= start && end <= word.Index + word.Length))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the character next to a found host makes it part of a longer name.
    /// </summary>
    /// <param name="title">The title searched.</param>
    /// <param name="index">The character just before or just after the found text.</param>
    /// <param name="step">The direction leading away from the found text.</param>
    /// <param name="isColonAddress">
    /// Whether the host is an IPv6 address, where ':' joins groups as '.' joins labels:
    /// "fe80::1" is another machine than "fe80::1:2". For any other host ':' starts a port.
    /// </param>
    private static bool ContinuesName(string title, int index, int step, bool isColonAddress)
    {
        if (index < 0 || index >= title.Length)
        {
            return false;
        }

        if (IsNameCharacter(title[index]))
        {
            return true;
        }

        // A separator joins only when something follows it: a full stop can end a sentence.
        var farIndex = index + step;
        return (title[index] == '.' || (isColonAddress && title[index] == ':'))
            && farIndex >= 0
            && farIndex < title.Length
            && (IsNameCharacter(title[farIndex]) || (isColonAddress && title[farIndex] == ':'));
    }

    // A combining mark is the accent of the letter before it: "cafe" followed by one is not "cafe".
    private static bool IsNameCharacter(char value)
        => char.IsLetterOrDigit(value)
            || value is '_' or '-'
            || char.GetUnicodeCategory(value) == UnicodeCategory.NonSpacingMark;

    /// <summary>
    /// Why the direct owner of a broker prompt does not tie it to the watched session, or null when
    /// it does.
    /// </summary>
    private static string? FindOwnerRefusal(
        IntPtr ownerHandle,
        int mstscProcessId,
        IntPtr sessionSurfaceHandle,
        Func<IntPtr, IntPtr, bool> isOwnedBySurface,
        Func<IntPtr, int> resolveOwnerProcessId)
    {
        // Not set yet is possible on a dialog that has just appeared: the next scan looks again.
        if (ownerHandle == IntPtr.Zero)
        {
            return OwnerUnknownReason;
        }

        if (sessionSurfaceHandle != IntPtr.Zero)
        {
            // The owner can be any program's window, not only another session's surface.
            return isOwnedBySurface(ownerHandle, sessionSurfaceHandle) ? null : NotSurfaceOwnerReason;
        }

        var ownerProcessId = resolveOwnerProcessId(ownerHandle);
        if (ownerProcessId == 0)
        {
            return OwnerUnknownReason;
        }

        if (ownerProcessId != mstscProcessId)
        {
            return OtherProcessOwnerReason;
        }

        // Without a surface, this process as the owner would accept any embedded session's prompt.
        return mstscProcessId == Environment.ProcessId ? NoSurfaceReason : null;
    }

    internal static int GetOwnerProcessId(IntPtr ownerHandle)
        => GetWindowThreadProcessId(ownerHandle, out var processId) == 0 ? 0 : processId;

    private static CredentialBrokerMatchEvaluation EvaluateCredentialDialogTarget(
        int mstscProcessId,
        Regex? hostHintPattern,
        IReadOnlyList<WindowInfo> candidates,
        int scan,
        string? targetHost,
        int? visibleWindowCount,
        Func<WindowInfo, bool> isCredentialBroker,
        IntPtr sessionSurfaceHandle,
        Func<IntPtr, IntPtr, bool> isOwnedBySurface,
        Func<IntPtr, int> resolveOwnerProcessId)
    {
        var selected = (WindowInfo?)null;
        var outcome = "no-match";
        Exception? brokerEnumerationException = null;
        var decisions = new Dictionary<IntPtr, (string Decision, string Reason)>();

        // Prefer windows owned by the target mstsc process.
        var ownedByTarget = candidates.Where(w => w.ProcessId == mstscProcessId).ToList();
        if (ownedByTarget.Count > 0)
        {
            // Inside this process every embedded session is "the target process", so the process
            // alone cannot say whose prompt this is. The prompt's owner window can: it is a window
            // of the control that raised it. When a surface is named and any candidate carries an
            // owner, only the candidates owned by that surface are eligible; the rest belong to
            // another session: its own watcher fills them, or its user does when it has none.
            // When no candidate carries an owner at all, nothing is known and the process match
            // stands as it always has, so the watcher of another embedded session can still take
            // a gateway session's prompt.
            // This branch checks no host, so a prompt drawn inside the watched process is accepted
            // whatever machine it names. Callers therefore start no watcher for a profile that
            // names an RD Gateway (RdpPromptFillPolicy): the gateway's prompt would be accepted
            // here and handed the target's password.
            var ownedBySurface = sessionSurfaceHandle == IntPtr.Zero
                ? null
                : ownedByTarget.Where(w => isOwnedBySurface(w.OwnerHandle, sessionSurfaceHandle)).ToList();
            var ownershipKnown = ownedBySurface is not null
                && ownedByTarget.Any(w => w.OwnerHandle != IntPtr.Zero);

            if (ownershipKnown && ownedBySurface!.Count == 0)
            {
                outcome = "no-match-owner";
                foreach (var candidate in candidates)
                {
                    decisions[candidate.Handle] = candidate.ProcessId == mstscProcessId
                        ? ("rejected", "owned-by-another-session-surface")
                        : ("rejected", "not-target-process");
                }
            }
            else
            {
                var eligible = ownershipKnown ? ownedBySurface! : ownedByTarget;
                selected = SelectBestMatch(eligible, hostHintPattern);
                outcome = ownershipKnown ? "matched-session-surface" : "matched-target-process";
                foreach (var candidate in candidates)
                {
                    decisions[candidate.Handle] = candidate.Handle == selected.Value.Handle
                        ? ("accepted", ownershipKnown ? "owned-by-session-surface" : "owned-by-target-process")
                        : candidate.ProcessId == mstscProcessId
                            ? ("rejected", "owned-by-target-process-not-selected")
                            : ("rejected", "target-process-match-took-priority");
                }
            }
        }
        else
        {
            var brokerClassifications = new Dictionary<IntPtr, bool>();

            // For each broker prompt that passes the host hint: why it is refused, or null.
            var refusals = new Dictionary<IntPtr, string?>();
            try
            {
                foreach (var candidate in candidates)
                {
                    brokerClassifications[candidate.Handle] = isCredentialBroker(candidate);
                }

                foreach (var candidate in candidates.Where(w =>
                    brokerClassifications[w.Handle] && hostHintPattern?.IsMatch(w.Title) == true))
                {
                    // A caller that gives a pattern and no host has no name to check whole.
                    refusals[candidate.Handle] =
                        targetHost is not null && !TitleNamesHost(candidate.Title, targetHost)
                            ? HostNameNotWholeReason
                            : FindOwnerRefusal(
                                candidate.OwnerHandle,
                                mstscProcessId,
                                sessionSurfaceHandle,
                                isOwnedBySurface,
                                resolveOwnerProcessId);
                }
            }
            catch (Exception ex)
            {
                brokerEnumerationException = ex;
                outcome = "broker-enumeration-failed";
                foreach (var candidate in candidates)
                {
                    decisions[candidate.Handle] = ("rejected", "broker-enumeration-failed");
                }
            }

            if (brokerEnumerationException is null)
            {
                var brokerMatches = candidates
                    .Where(w => brokerClassifications.TryGetValue(w.Handle, out var isBroker) && isBroker)
                    .ToList();

                if (brokerMatches.Count > 0)
                {
                    // Refused prompts leave before the pick, so one listed first hides no other.
                    var eligible = brokerMatches
                        .Where(w => refusals.TryGetValue(w.Handle, out var refusal) && refusal is null)
                        .ToList();
                    if (eligible.Count > 0)
                    {
                        selected = SelectBestMatch(eligible, hostHintPattern);
                        outcome = "matched-broker-host-title";
                    }
                    else if (refusals.Values.Any(refusal => refusal != HostNameNotWholeReason))
                    {
                        outcome = "no-match-broker-owner";
                    }

                    foreach (var candidate in candidates)
                    {
                        var isBroker = brokerClassifications.TryGetValue(candidate.Handle, out var value) && value;
                        decisions[candidate.Handle] = ResolveBrokerCandidateDecision(
                            candidate,
                            isBroker,
                            hostHintPattern,
                            refusals.GetValueOrDefault(candidate.Handle),
                            selected);
                    }
                }
                else
                {
                    foreach (var candidate in candidates)
                    {
                        decisions[candidate.Handle] = ("rejected", "not-target-process-or-known-broker");
                    }
                }
            }
        }

        var candidateLogs = candidates
            .Select(candidate =>
            {
                var decision = decisions.TryGetValue(candidate.Handle, out var value)
                    ? value
                    : ("rejected", "not-evaluated");
                return new CredentialBrokerCandidateLog(
                    FormatHandle(candidate.Handle),
                    candidate.Title,
                    candidate.ClassName,
                    candidate.ProcessId,
                    candidate.ProcessName,
                    decision.Item1,
                    decision.Item2);
            })
            .ToArray();

        return new CredentialBrokerMatchEvaluation(
            selected,
            brokerEnumerationException,
            new CredentialBrokerMatchLog(
                scan,
                !string.IsNullOrWhiteSpace(targetHost),
                mstscProcessId,
                visibleWindowCount.GetValueOrDefault(candidates.Count),
                candidates.Count,
                candidateLogs,
                outcome,
                selected is { } selectedWindow ? FormatHandle(selectedWindow.Handle) : "no-match"));
    }

    private static (string Decision, string Reason) ResolveBrokerCandidateDecision(
        WindowInfo candidate,
        bool isBroker,
        Regex? hostHintPattern,
        string? refusal,
        WindowInfo? selected)
    {
        if (!isBroker)
        {
            return ("rejected", "not-known-broker");
        }

        if (hostHintPattern is null)
        {
            return ("rejected", "missing-host-hint");
        }

        if (!hostHintPattern.IsMatch(candidate.Title))
        {
            return ("rejected", "host-title-mismatch");
        }

        if (refusal is not null)
        {
            return ("rejected", refusal);
        }

        return selected is { } selectedWindow && selectedWindow.Handle == candidate.Handle
            ? ("accepted", "host-title-match")
            : ("rejected", "host-title-match-not-selected");
    }

    /// <summary>
    /// Selects the best matching window handle, preferring one whose title contains
    /// the host hint if available.
    /// </summary>
    private static WindowInfo SelectBestMatch(List<WindowInfo> candidates, Regex? hostHintPattern)
    {
        if (hostHintPattern is not null)
        {
            var hostMatch = candidates.FirstOrDefault(w => hostHintPattern.IsMatch(w.Title));
            if (hostMatch.Handle != IntPtr.Zero)
            {
                return hostMatch;
            }
        }

        var foregroundHandle = GetForegroundWindow();
        var foregroundMatch = candidates.FirstOrDefault(w => w.Handle == foregroundHandle);
        if (foregroundMatch.Handle != IntPtr.Zero)
        {
            return foregroundMatch;
        }

        var xamlHost = candidates.FirstOrDefault(w =>
            w.ClassName.Contains("Credential Dialog Xaml Host", StringComparison.OrdinalIgnoreCase));
        if (xamlHost.Handle != IntPtr.Zero)
        {
            return xamlHost;
        }

        return candidates[0];
    }

    /// <summary>
    /// Checks whether the given process ID belongs to a known credential broker.
    /// </summary>
    private static bool IsCredentialBroker(int processId, string? processName = null)
    {
        try
        {
            var name = processName;
            if (string.IsNullOrWhiteSpace(name))
            {
                using var proc = System.Diagnostics.Process.GetProcessById(processId);
                name = proc.ProcessName;
            }

            return CredentialBrokerProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[CredentialAutofill] IsCredentialBroker: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    /// <summary>
    /// Checks whether a top-level window matches known CredUI classes or titles.
    /// </summary>
    private static bool IsCredentialDialogCandidate(WindowInfo window)
    {
        if (TitlePattern.IsMatch(window.Title))
        {
            return true;
        }

        return CredentialDialogClassNames.Any(className =>
            window.ClassName.Contains(className, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Presses the confirmation of a prompt an earlier scan filled, only if Windows saw no user
    /// input since. Nothing else is touched: the user may be working elsewhere, so no focus is
    /// taken and nothing is written.
    /// </summary>
    private static bool PressFilledPrompt(WindowInfo dialog, PromptFillState state)
    {
        state.ThrowIfUserActed();

        // Asked again by each path just before its press: finding the button takes time.
        if (TryPressConfirmationViaAutomation(dialog, state.ThrowIfUserActed)
            || TryPressConfirmationViaWin32(dialog, state.ThrowIfUserActed))
        {
            return true;
        }

        if (++state.ConfirmationRechecks >= ConfirmationRecheckLimit)
        {
            throw new UnrecognizedCredentialConfirmationException();
        }

        return false;
    }

    private static bool TryPressConfirmationViaAutomation(WindowInfo dialog, Action beforePress)
    {
        try
        {
            var root = AutomationElement.FromHandle(dialog.Handle);
            var okButton = root is null ? null : FindOkButtonElement(root);
            if (okButton is null)
            {
                return false;
            }

            beforePress();
            return TryInvokeAutomationButton(okButton, takeFocus: false);
        }
        catch (UnrecognizedCredentialConfirmationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"CredentialAutofill UIA confirmation failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    private static bool TryPressConfirmationViaWin32(WindowInfo dialog, Action? beforePress)
    {
        var buttons = GetDescendantWindows(dialog.Handle)
            .Where(w => string.Equals(w.ClassName, "Button", StringComparison.OrdinalIgnoreCase))
            .ToList();

        FileLogger.Info($"CredentialAutofill Win32 found {buttons.Count} descendant Button controls.");

        int confirmation = SelectConfirmationButton(
            buttons.Select(w => (w.Title, IsEnabled: IsWindowEnabled(w.Handle))).ToList());
        if (confirmation < 0)
        {
            return false;
        }

        WindowInfo targetButton = buttons[confirmation];
        beforePress?.Invoke();
        SendMessage(targetButton.Handle, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
        FileLogger.Info(
            $"CredentialAutofill Win32 clicked button handle=0x{targetButton.Handle.ToInt64():X}");
        return true;
    }

    /// <summary>
    /// Injects the password into the credential dialog by:
    /// 1. Bringing the dialog to the foreground
    /// 2. Finding the password Edit control
    /// 3. Sending WM_SETTEXT with the password
    /// </summary>
    private static bool InjectPassword(WindowInfo dialog, char[] passwordBuffer, PromptFillState state)
    {
        if (state.PasswordWritten)
        {
            return PressFilledPrompt(dialog, state);
        }

        FileLogger.Info(
            $"CredentialAutofill injecting: handle=0x{dialog.Handle.ToInt64():X} class={dialog.ClassName}");

        SetForegroundWindow(dialog.Handle);
        var foregroundHandle = GetForegroundWindow();
        FileLogger.Info(
            $"CredentialAutofill foreground after SetForegroundWindow: requested=0x{dialog.Handle.ToInt64():X} actual=0x{foregroundHandle.ToInt64():X}");

        if (TryInjectPasswordViaAutomation(dialog, passwordBuffer, state))
        {
            return true;
        }

        FileLogger.Warn(
            $"CredentialAutofill UI Automation path failed for handle=0x{dialog.Handle.ToInt64():X}; trying Win32 fallback.");
        return TryInjectPasswordViaWin32(dialog, passwordBuffer, state);
    }

    /// <summary>
    /// Uses UI Automation for modern XAML-hosted CredUI dialogs and as a first choice
    /// for classic dialogs when the automation tree is available.
    /// </summary>
    private static bool TryInjectPasswordViaAutomation(
        WindowInfo dialog,
        char[] passwordBuffer,
        PromptFillState state)
    {
        try
        {
            var root = AutomationElement.FromHandle(dialog.Handle);
            if (root is null)
            {
                FileLogger.Warn("CredentialAutofill UIA root was null.");
                return false;
            }

            var passwordText = new string(passwordBuffer);
            IReadOnlyList<PasswordFieldCandidate<AutomationElement>> passwordFields =
                FindPasswordElements(root);
            bool injected = TryAutofillConfirmedPasswordField(
                passwordFields,
                passwordText,
                (element, text) => state.PasswordWritten |= TrySetAutomationValue(element, text, state),
                () =>
                {
                    var okButton = FindOkButtonElement(root);
                    if (okButton is null)
                    {
                        FileLogger.Warn("CredentialAutofill UIA could not locate the confirmation button.");
                        return false;
                    }

                    if (!TryInvokeAutomationButton(okButton, takeFocus: true))
                    {
                        FileLogger.Warn("CredentialAutofill UIA could not invoke the confirmation button.");
                        return false;
                    }

                    return true;
                });

            if (!injected)
            {
                return false;
            }

            FileLogger.Info("CredentialAutofill UIA injection succeeded.");
            return true;
        }
        catch (UnrecognizedCredentialConfirmationException)
        {
            // Not a UI Automation failure: the Win32 fallback must not try in its place.
            throw;
        }
        catch (ElementNotAvailableException ex)
        {
            FileLogger.Warn($"CredentialAutofill UIA element disappeared: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"CredentialAutofill UIA failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    /// <summary>
    /// Falls back to recursive Win32 child enumeration for classic dialogs where direct
    /// descendant Edit/Button handles are exposed. It belongs to the scan that writes: it may
    /// write the field again after UI Automation did, and presses without an input check.
    /// </summary>
    private static bool TryInjectPasswordViaWin32(
        WindowInfo dialog,
        char[] passwordBuffer,
        PromptFillState state)
    {
        List<WindowInfo> editControls = GetDescendantWindows(dialog.Handle)
            .Where(w => string.Equals(w.ClassName, "Edit", StringComparison.OrdinalIgnoreCase))
            .ToList();

        FileLogger.Info($"CredentialAutofill Win32 found {editControls.Count} descendant Edit controls.");

        if (editControls.Count == 0)
        {
            return false;
        }

        IReadOnlyList<PasswordFieldCandidate<WindowInfo>> passwordFields = editControls
            .Select(edit => new PasswordFieldCandidate<WindowInfo>(
                edit,
                string.Empty,
                IsEnabled: true,
                IsPassword: HasPasswordStyle(GetWindowStyle(edit.Handle))))
            .ToList();

        return TryAutofillConfirmedPasswordField(
            passwordFields,
            new string(passwordBuffer),
            (passwordEdit, passwordText) =>
            {
                state.NoteInputBeforeWrite();
                SendMessageString(passwordEdit.Handle, WM_SETTEXT, IntPtr.Zero, passwordText);
                FileLogger.Info(
                    $"CredentialAutofill Win32 password text sent to handle=0x{passwordEdit.Handle.ToInt64():X}");
                state.PasswordWritten = true;
                return true;
            },
            () => TryPressConfirmationViaWin32(dialog, beforePress: null));
    }

    private static IReadOnlyList<PasswordFieldCandidate<AutomationElement>> FindPasswordElements(
        AutomationElement root)
    {
        var edits = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));

        FileLogger.Info($"CredentialAutofill UIA discovered {edits.Count} Edit elements.");

        var passwordFields = new List<PasswordFieldCandidate<AutomationElement>>(edits.Count);

        for (var index = 0; index < edits.Count; index++)
        {
            var element = edits[index];
            var name = SafeAutomationName(element);
            var isEnabled = SafeAutomationBool(element, AutomationElement.IsEnabledProperty);
            var isPassword = SafeAutomationBool(element, AutomationElement.IsPasswordProperty);

            FileLogger.Debug(
                $"CredentialAutofill UIA edit[{index}]: enabled={isEnabled} isPassword={isPassword}");

            passwordFields.Add(new PasswordFieldCandidate<AutomationElement>(
                element,
                name,
                isEnabled,
                isPassword));
        }

        return passwordFields;
    }

    internal static bool TryAutofillConfirmedPasswordField<T>(
        IReadOnlyList<PasswordFieldCandidate<T>> fields,
        string password,
        Func<T, string, bool> writePassword,
        Func<bool> submit)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(writePassword);
        ArgumentNullException.ThrowIfNull(submit);

        var passwordFlagIndex = -1;
        var passwordNameIndex = -1;

        for (var index = 0; index < fields.Count; index++)
        {
            PasswordFieldCandidate<T> field = fields[index];
            if (!field.IsEnabled)
            {
                continue;
            }

            if (passwordFlagIndex < 0 && field.IsPassword)
            {
                passwordFlagIndex = index;
            }

            if (passwordNameIndex < 0 && PasswordFieldPattern.IsMatch(field.Name))
            {
                passwordNameIndex = index;
            }
        }

        int selectedIndex = passwordFlagIndex >= 0 ? passwordFlagIndex : passwordNameIndex;
        if (selectedIndex < 0)
        {
            FileLogger.Info(
                "CredentialAutofill abandoned because no confirmed password field was found.");
            return false;
        }

        if (!writePassword(fields[selectedIndex].Element, password))
        {
            FileLogger.Warn("CredentialAutofill could not set the confirmed password field value.");
            return false;
        }

        return submit();
    }

    /// <summary>
    /// The index of the enabled button whose label is a known confirmation, or -1. Position says
    /// nothing: the first button of a prompt can be the choices link or Cancel.
    /// </summary>
    internal static int FindConfirmationButton(IReadOnlyList<(string Label, bool IsEnabled)> buttons)
    {
        for (int index = 0; index < buttons.Count; index++)
        {
            if (buttons[index].IsEnabled && OkButtonPattern.IsMatch(buttons[index].Label))
            {
                return index;
            }
        }

        return -1;
    }

    private static AutomationElement? FindOkButtonElement(AutomationElement root)
    {
        var buttons = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

        FileLogger.Info($"CredentialAutofill UIA discovered {buttons.Count} Button elements.");

        var labelled = new List<(string Label, bool IsEnabled)>(buttons.Count);

        for (var index = 0; index < buttons.Count; index++)
        {
            var button = buttons[index];
            var isEnabled = SafeAutomationBool(button, AutomationElement.IsEnabledProperty);

            FileLogger.Debug(
                $"CredentialAutofill UIA button[{index}]: enabled={isEnabled}");

            labelled.Add((SafeAutomationName(button), isEnabled));
        }

        int confirmation = SelectConfirmationButton(labelled);
        return confirmation >= 0 ? buttons[confirmation] : null;
    }

    // The button to press, for both paths. Buttons that can be pressed and none recognised: stop,
    // rather than guess. A known confirmation that is not yet enabled, or no enabled button at
    // all, means the prompt may still be drawing itself: -1, and the next scan looks again.
    private static int SelectConfirmationButton(IReadOnlyList<(string Label, bool IsEnabled)> buttons)
    {
        int confirmation = FindConfirmationButton(buttons);
        if (confirmation < 0
            && buttons.Any(button => button.IsEnabled)
            && !buttons.Any(button => OkButtonPattern.IsMatch(button.Label)))
        {
            throw new UnrecognizedCredentialConfirmationException();
        }

        return confirmation;
    }

    private static bool TrySetAutomationValue(AutomationElement element, string value, PromptFillState state)
    {
        try
        {
            element.SetFocus();
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"CredentialAutofill UIA SetFocus failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }

        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePatternObject)
            && valuePatternObject is ValuePattern valuePattern)
        {
            state.NoteInputBeforeWrite();
            valuePattern.SetValue(value);
            FileLogger.Info("CredentialAutofill UIA password set via ValuePattern.");
            return true;
        }

        var nativeHandle = element.Current.NativeWindowHandle;
        if (nativeHandle != 0)
        {
            state.NoteInputBeforeWrite();
            SendMessageString(new IntPtr(nativeHandle), WM_SETTEXT, IntPtr.Zero, value);
            FileLogger.Info($"CredentialAutofill UIA password set via native handle 0x{nativeHandle:X}.");
            return true;
        }

        return false;
    }

    private static bool TryInvokeAutomationButton(AutomationElement button, bool takeFocus)
    {
        if (takeFocus)
        {
            try
            {
                button.SetFocus();
            }
            catch (Exception ex)
            {
                FileLogger.Warn($"CredentialAutofill UIA button SetFocus failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            }
        }

        if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObject)
            && invokeObject is InvokePattern invokePattern)
        {
            invokePattern.Invoke();
            FileLogger.Info("CredentialAutofill UIA confirmation invoked via InvokePattern.");
            return true;
        }

        var nativeHandle = button.Current.NativeWindowHandle;
        if (nativeHandle != 0)
        {
            SendMessage(new IntPtr(nativeHandle), BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            FileLogger.Info($"CredentialAutofill UIA confirmation invoked via native handle 0x{nativeHandle:X}.");
            return true;
        }

        return false;
    }

    #region Window Enumeration

    /// <summary>One visible window, as the scan saw it.</summary>
    /// <param name="OwnerHandle">
    /// The window that owns this one, or <see cref="IntPtr.Zero"/> when it has no owner. Filled
    /// for top-level windows only; a descendant has a parent, not an owner.
    /// </param>
    internal readonly record struct WindowInfo(
        IntPtr Handle,
        string Title,
        string ClassName,
        int ProcessId,
        string ProcessName,
        IntPtr OwnerHandle = default);

    /// <summary>What a watch has done to one prompt, kept from one scan to the next.</summary>
    internal sealed class PromptFillState
    {
        private readonly Func<uint?> _readLastInputTick;

        internal PromptFillState(Func<uint?>? readLastInputTick = null)
            => _readLastInputTick = readLastInputTick ?? ReadLastInputTick;

        /// <summary>The password is in the prompt's field: only the confirmation is left.</summary>
        internal bool PasswordWritten { get; set; }

        /// <summary>Later scans that found the confirmation still not pressable.</summary>
        internal int ConfirmationRechecks { get; set; }

        private bool _inputNoted;
        private uint? _inputTickAtWrite;

        /// <summary>
        /// Notes the input Windows has seen so far, just before the password first goes in. A later
        /// write changes nothing, even when that first read failed: input between two writes must
        /// still hold a later scan back.
        /// </summary>
        internal void NoteInputBeforeWrite()
        {
            if (_inputNoted)
            {
                return;
            }

            _inputNoted = true;
            _inputTickAtWrite = _readLastInputTick();
        }

        /// <summary>
        /// Ends the watch when Windows saw user input since the first write, mouse included: the user
        /// may be half way through typing, and a partial password or user name pressed then is a
        /// failed logon that counts towards account lockout. A tick that cannot be read counts as
        /// input. Asked by later scans only: the scan that writes presses at once, since the tick
        /// also moves with the mouse and finding the button takes long enough for that to stop a
        /// normal fill.
        /// </summary>
        internal void ThrowIfUserActed()
        {
            if (_inputTickAtWrite is not { } atWrite || _readLastInputTick() != atWrite)
            {
                FileLogger.Info("CredentialAutofill left the prompt to the user: input may have followed the write.");
                throw new UnrecognizedCredentialConfirmationException();
            }
        }
    }

    internal readonly record struct PasswordFieldCandidate<T>(
        T Element,
        string Name,
        bool IsEnabled,
        bool IsPassword);

    private sealed record CredentialBrokerMatchEvaluation(
        WindowInfo? Selected,
        Exception? BrokerEnumerationException,
        CredentialBrokerMatchLog Diagnostics);

    // Whether a host hint was given, never the host itself: log lines name no host.
    private sealed record CredentialBrokerMatchLog(
        int Scan,
        bool HasHostHint,
        int MstscProcessId,
        int VisibleWindowCount,
        int CandidateCount,
        IReadOnlyList<CredentialBrokerCandidateLog> Candidates,
        string Outcome,
        string MatchedHandle);

    private sealed record CredentialBrokerCandidateLog(
        string Handle,
        string Title,
        string ClassName,
        int ProcessId,
        string ProcessName,
        string Decision,
        string Reason);

    private sealed record CredentialBrokerEnumerationFailureLog(
        int Scan,
        bool HasHostHint,
        string ExceptionType,
        int HResult);

    /// <summary>
    /// Enumerates ALL visible top-level windows with non-empty titles via EnumWindows.
    /// Unlike Process.MainWindowTitle which returns only one window per process,
    /// this finds secondary windows such as credential dialogs spawned by ActiveX controls.
    /// </summary>
    private static List<WindowInfo> GetVisibleWindows(IDictionary<int, string> processNames)
    {
        var result = new List<WindowInfo>();

        // 1. EnumWindows for top-level windows
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out var pid);
            var title = GetWindowText(hWnd);
            var className = GetClassName(hWnd);
            var processName = ResolveProcessName(pid, processNames, GetProcessName);

            if (string.IsNullOrWhiteSpace(title)
                && !CredentialDialogClassNames.Any(classNameHint =>
                    className.Contains(classNameHint, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            result.Add(new WindowInfo(hWnd, title, className, pid, processName, GetWindow(hWnd, GW_OWNER)));

            return true;
        }, IntPtr.Zero);

        // 2. Also scan all threads of the current process for child/owned dialogs
        // The CredUI dialog from embedded ActiveX may not be a top-level window
        var existingHandles = new HashSet<IntPtr>(result.Select(w => w.Handle));
        try
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
            foreach (System.Diagnostics.ProcessThread thread in process.Threads)
            {
                EnumThreadWindows((uint)thread.Id, (hWnd, _) =>
                {
                    if (existingHandles.Contains(hWnd) || !IsWindowVisible(hWnd))
                        return true;

                    GetWindowThreadProcessId(hWnd, out var pid);
                    var title = GetWindowText(hWnd);
                    var className = GetClassName(hWnd);

                    if (!string.IsNullOrWhiteSpace(title) || CredentialDialogClassNames.Any(cn =>
                        className.Contains(cn, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(new WindowInfo(
                            hWnd,
                            title,
                            className,
                            pid,
                            ResolveProcessName(pid, processNames, GetProcessName),
                            GetWindow(hWnd, GW_OWNER)));
                        existingHandles.Add(hWnd);
                    }
                    return true;
                }, IntPtr.Zero);
            }
        }
        catch (Exception ex) { FileLogger.Warn($"[CredentialAutofill] thread enumeration: {ex.GetType().Name} 0x{ex.HResult:X8}"); }

        return result;
    }

    private static List<WindowInfo> GetDescendantWindows(IntPtr parentHandle)
    {
        var result = new List<WindowInfo>();

        EnumChildWindows(parentHandle, (hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            result.Add(new WindowInfo(
                hWnd,
                GetWindowText(hWnd),
                GetClassName(hWnd),
                pid,
                GetProcessName(pid)));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static string GetWindowText(IntPtr hWnd)
    {
        var len = GetWindowTextLengthW(hWnd);
        if (len <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[len + 1];
        GetWindowTextW(hWnd, buffer, buffer.Length);
        return new string(buffer, 0, len);
    }

    private static string GetClassName(IntPtr hWnd)
    {
        var buffer = new char[256];
        var len = GetClassNameW(hWnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }

    /// <summary>
    /// The name of a process, resolved once per process identifier for the life of the cache.
    /// </summary>
    /// <remarks>
    /// A process identifier can be reused by a new process during the watcher's lifetime, so
    /// the cached name can be stale for such a window. The target process is matched by
    /// identifier, but the name classifies credential brokers, and the prompt broker appears when
    /// a prompt is raised: a stale name can misclassify a window. The owner rule on broker prompts
    /// is what keeps a wrong window from being filled.
    /// </remarks>
    internal static string ResolveProcessName(
        int processId,
        IDictionary<int, string> cache,
        Func<int, string> resolve)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(resolve);

        if (cache.TryGetValue(processId, out var cached))
        {
            return cached;
        }

        var name = resolve(processId);
        cache[processId] = name;
        return name;
    }

    private static string GetProcessName(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[CredentialAutofill] GetProcessName: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return string.Empty;
        }
    }

    private static string SafeAutomationName(AutomationElement element)
    {
        try
        {
            return element.Current.Name ?? string.Empty;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[CredentialAutofill] SafeAutomationName: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return string.Empty;
        }
    }

    private static bool SafeAutomationBool(AutomationElement element, AutomationProperty property)
    {
        try
        {
            var value = element.GetCurrentPropertyValue(property, true);
            return value is bool b && b;
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"[CredentialAutofill] SafeAutomationBool: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    private static string FormatHandle(IntPtr handle) => $"0x{handle.ToInt64():X}";

    #endregion
}
