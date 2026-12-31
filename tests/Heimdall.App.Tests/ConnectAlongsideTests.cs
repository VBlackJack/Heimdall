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
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// Opening one session never cancels a connection that is still in progress.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    public enum SecondConnect
    {
        PaletteEnter,
        PaletteSelection,
        PaletteCtrlEnter,
        DuplicateTab,
        ReopenClosedTab
    }

    [Theory]
    [InlineData(SecondConnect.PaletteEnter)]
    [InlineData(SecondConnect.PaletteSelection)]
    [InlineData(SecondConnect.PaletteCtrlEnter)]
    [InlineData(SecondConnect.DuplicateTab)]
    [InlineData(SecondConnect.ReopenClosedTab)]
    public async Task SecondConnect_LeavesTheConnectionInProgressRunning(SecondConnect route)
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler slow = harness.GetHandler("SSH");
        ControlledProtocolHandler other = harness.GetHandler("WINRM");
        ServerProfileDto first = harness.CreateServer("SSH");
        ServerProfileDto second = harness.CreateServer("WINRM");
        await harness.PersistServerAsync(first);
        await harness.PersistServerAsync(second);
        ServerItemViewModel firstRow = harness.Main.ServerList.Servers.Single(row => row.Id == first.Id);
        ServerItemViewModel secondRow = harness.Main.ServerList.Servers.Single(row => row.Id == second.Id);
        other.Result.SetResult(new ConnectionResult(false, "refused by the test", null));

        Task pending = harness.Main.ServerList.ConnectCommand.ExecuteAsync(firstRow);
        CancellationToken firstToken = await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        CommandPaletteViewModel palette = harness.Main.CommandPalette;
        switch (route)
        {
            case SecondConnect.PaletteEnter:
                await palette.ConnectFromPaletteCommand.ExecuteAsync(secondRow);
                break;
            case SecondConnect.PaletteSelection:
                palette.ExecuteSelection(secondRow);
                break;
            case SecondConnect.PaletteCtrlEnter:
                harness.Main.Connection.ActiveSession = null;
                await palette.ConnectSplitFromPaletteCommand.ExecuteAsync(secondRow);
                break;
            case SecondConnect.DuplicateTab:
                SessionTabViewModel source = harness.Main.Connection.AddSession(second.Id, "Source", "WINRM");
                harness.Main.Session.DuplicateSession(source);
                break;
            default:
                SessionTabViewModel closed = harness.Main.Connection.AddSession(second.Id, "Closed", "WINRM");
                closed.Status = "Disconnected";
                await harness.Main.Connection.CloseSessionCommand.ExecuteAsync(closed);
                harness.Main.Session.ReopenClosedTab();
                break;
        }

        await WaitUntilAsync(() => other.LastServer is not null);
        Assert.False(firstToken.IsCancellationRequested);

        slow.Result.SetResult(new ConnectionResult(false, "refused by the test", null));
        await pending;
    }
}
