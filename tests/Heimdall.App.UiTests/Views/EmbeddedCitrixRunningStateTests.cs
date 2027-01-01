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

using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// A Citrix view that reports its session ended and then running again (the Workspace sign-in
/// window closes before the application window appears) leaves the connection state machine
/// Connected, as the tab says.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedCitrixRunningStateTests
{
    private const string ServerId = "citrix-1";

    [StaFact]
    public void ASessionThatEndsAndRunsAgain_IsConnectedInTheStateMachine()
    {
        ConnectionStateMachine machine = ConnectedMachine();
        SessionTabViewModel tab = new() { ServerId = ServerId };
        ConnectionState ended = ConnectionState.Connected;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedCitrixView view = Wire(machine, tab);

            UpdateStatus(view, false);
            ended = machine.GetState(ServerId);
            UpdateStatus(view, true);
        });

        Assert.Equal(ConnectionState.Disconnected, ended);
        Assert.Equal(ConnectionState.Connected, machine.GetState(ServerId));
        Assert.Equal(SessionStatusTokens.Connected, tab.Status);
    }

    // A session torn down elsewhere stays torn down: a late report must not track it again.
    [StaFact]
    public void ARunningReportForAnUntrackedSession_DoesNotConnectIt()
    {
        ConnectionStateMachine machine = ConnectedMachine();
        SessionTabViewModel tab = new() { ServerId = ServerId };

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedCitrixView view = Wire(machine, tab);

            UpdateStatus(view, false);
            machine.Teardown(ServerId);
            UpdateStatus(view, true);
        });

        Assert.Equal(ConnectionState.Disconnected, machine.GetState(ServerId));
    }

    private static ConnectionStateMachine ConnectedMachine()
    {
        ConnectionStateMachine machine = new();
        Assert.True(machine.TryTransition(ServerId, ConnectionState.Initializing));
        Assert.True(machine.TryTransition(ServerId, ConnectionState.ValidatingConfig));
        Assert.True(machine.TryTransition(ServerId, ConnectionState.LaunchingCitrix));
        Assert.True(machine.TryTransition(ServerId, ConnectionState.Connected));
        return machine;
    }

    /// <summary>A view wired by the session manager, as InitializeSession leaves it: running.</summary>
    private static EmbeddedCitrixView Wire(ConnectionStateMachine machine, SessionTabViewModel tab)
    {
        EmbeddedSessionManager manager = new(
            null!, null!, null!, machine, null!, null!, null!, null!, null!, null!, null!);
        EmbeddedCitrixView view = new();
        (typeof(EmbeddedCitrixView).GetField("_statusRunning", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("_statusRunning not found.")).SetValue(view, true);
        (typeof(EmbeddedSessionManager).GetMethod("WireCitrixView", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("WireCitrixView not found.")).Invoke(manager, [view, tab]);
        return view;
    }

    private static void UpdateStatus(EmbeddedCitrixView view, bool running)
        => (typeof(EmbeddedCitrixView).GetMethod("UpdateStatus", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("UpdateStatus not found.")).Invoke(view, [running]);
}
