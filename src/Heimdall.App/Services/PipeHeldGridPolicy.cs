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

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Heimdall.Terminal;

namespace Heimdall.App.Services;

/// <summary>
/// Decides whether the terminal grid must be held at the size an SSH session was launched with, and
/// builds the message that tells the page.
/// </summary>
/// <remarks>
/// <para>A Plink (pipe-mode) session never sends a window change: the remote PTY keeps the launch
/// size for good. If the page then refits to a wider pane, the shell wraps at the old width while
/// xterm wraps at the new one, and a long command line is redrawn over the prompt. Holding the xterm
/// grid at the launch size keeps both ends in agreement.</para>
/// <para>Only an SSH tab is held. The local shell and the WinRM fallback also run through a
/// pipe-mode session, but they are not Plink and keep the behaviour they have today. A transport
/// that resizes after it attaches (SSH.NET, ConPTY) is never held.</para>
/// </remarks>
internal static class PipeHeldGridPolicy
{
    /// <summary>The connection type of an SSH tab.</summary>
    internal const string SshConnectionType = "SSH";

    /// <summary>Outbound message prefix: the page holds its grid at the given columns and rows.</summary>
    internal const string HoldGridMessagePrefix = "hold-grid:";

    /// <summary>
    /// The size to hold the grid at, or <see langword="null"/> when the session can follow a resize
    /// or has no valid launch size.
    /// </summary>
    /// <param name="session">The terminal session attached to the view.</param>
    /// <param name="connectionType">The connection type of the tab that owns the view.</param>
    public static TerminalSize? Resolve(object? session, string? connectionType)
    {
        if (!IsSshPipeSession(session, connectionType, out PipeModeSession? pipe))
        {
            return null;
        }

        if (pipe.LaunchColumns is not { } columns || pipe.LaunchRows is not { } rows || !IsUsable(columns, rows))
        {
            return null;
        }

        return new TerminalSize(columns, rows);
    }

    /// <summary>
    /// Whether a started SSH pipe session has a launch size that cannot be held (outside the limits
    /// the host accepts), which the owner logs: the session then runs with the pane-following grid.
    /// A session that has not started has no launch size and is not reported.
    /// </summary>
    public static bool HasUnusableLaunchSize(object? session, string? connectionType) =>
        IsSshPipeSession(session, connectionType, out PipeModeSession? pipe)
        && pipe.LaunchColumns is { } columns
        && pipe.LaunchRows is { } rows
        && !IsUsable(columns, rows);

    private static bool IsUsable(int columns, int rows) =>
        columns is >= 1 and <= TerminalSize.MaxColumns && rows is >= 1 and <= TerminalSize.MaxRows;

    private static bool IsSshPipeSession(object? session, string? connectionType, [NotNullWhen(true)] out PipeModeSession? pipe)
    {
        pipe = session as PipeModeSession;
        return pipe is not null
            && string.Equals(connectionType, SshConnectionType, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The message that tells the page to hold its grid at the given size.</summary>
    public static string BuildMessage(TerminalSize size)
    {
        ArgumentNullException.ThrowIfNull(size);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{HoldGridMessagePrefix}{size.Columns},{size.Rows}");
    }
}
