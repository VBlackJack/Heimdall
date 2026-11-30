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

using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins which terminal panes the Command Library broadcast treats as PowerShell.
/// </summary>
/// <remarks>
/// The judgement is made on the <b>pane</b>: a split tab can hold a WinRM session beside an SSH
/// one, and the tab only knows the connection type of its first pane. A local shell counts as
/// PowerShell unless its view positively says it is another shell, so an unknown one is never
/// sent a Linux command on a guess.
/// </remarks>
public sealed class BroadcastPowerShellPaneTests
{
    [Theory]
    [InlineData("WINRM", true)]
    [InlineData("winrm", true)]
    [InlineData("LOCAL", true)]
    [InlineData("SSH", false)]
    [InlineData("TELNET", false)]
    public void AnUnsplitPane_IsJudgedByItsConnectionType(string connectionType, bool expected)
    {
        var (session, pane) = Tab("host-01", connectionType);

        Assert.Equal(expected, EmbeddedSessionManager.IsPowerShellBroadcastPane(session, pane));
    }

    [Fact]
    public void ASecondPaneOnWinRm_InAnSshTab_IsPowerShell()
    {
        var first = new SessionPaneModel { ConnectionType = "SSH", HostControl = new object() };
        var second = new SessionPaneModel { ConnectionType = "WINRM", HostControl = new object() };
        var session = Split(first, second);

        Assert.Equal("SSH", session.ConnectionType);
        Assert.False(EmbeddedSessionManager.IsPowerShellBroadcastPane(session, first));
        Assert.True(EmbeddedSessionManager.IsPowerShellBroadcastPane(session, second));
    }

    [Fact]
    public void ASecondPaneOnSsh_InAWinRmTab_IsNotPowerShell()
    {
        var first = new SessionPaneModel { ConnectionType = "WINRM", HostControl = new object() };
        var second = new SessionPaneModel { ConnectionType = "SSH", HostControl = new object() };
        var session = Split(first, second);

        Assert.Equal("WINRM", session.ConnectionType);
        Assert.True(EmbeddedSessionManager.IsPowerShellBroadcastPane(session, first));
        Assert.False(EmbeddedSessionManager.IsPowerShellBroadcastPane(session, second));
    }

    /// <summary>
    /// A pane that carries no connection type of its own is read as the tab's, so a pane that
    /// has not been given one yet is not silently treated as a non-PowerShell terminal.
    /// </summary>
    [Fact]
    public void APaneWithoutAType_FallsBackToTheTabs()
    {
        var first = new SessionPaneModel { ConnectionType = "WINRM", HostControl = new object() };
        var second = new SessionPaneModel { ConnectionType = string.Empty, HostControl = new object() };
        var session = Split(first, second);

        Assert.True(EmbeddedSessionManager.IsPowerShellBroadcastPane(session, second));
    }

    [Theory]
    [InlineData("pwsh.exe", true)]
    [InlineData("C:\\x\\powershell.exe", true)]
    [InlineData("cmd.exe", false)]
    [InlineData("bash.exe", false)]
    [InlineData("wsl.exe", false)]
    [InlineData("C:\\Program Files\\Git\\bin\\bash.exe", false)]
    [InlineData("gsudo.exe", null)]
    [InlineData("nu.exe", null)]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    public void ALocalShell_IsClassifiedAsPowerShellNotPowerShellOrUnknown(string? executable, bool? expected)
    {
        Assert.Equal(expected, EmbeddedSessionManager.ClassifyLocalShell(executable));
    }

    private static (SessionTabViewModel Session, SessionPaneModel Pane) Tab(string title, string connectionType)
    {
        var pane = new SessionPaneModel { ConnectionType = connectionType, HostControl = new object() };
        var session = new SessionTabViewModel { RootContent = pane };
        session.Title = title;
        return (session, pane);
    }

    private static SessionTabViewModel Split(SessionPaneModel first, SessionPaneModel second)
    {
        var session = new SessionTabViewModel
        {
            RootContent = new SplitContainerModel
            {
                First = first,
                Second = second,
                Orientation = SplitOrientation.Vertical
            }
        };
        session.Title = "split";
        return session;
    }
}
