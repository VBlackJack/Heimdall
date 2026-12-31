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

using System.ComponentModel;
using System.Reflection;
using System.Windows.Automation.Peers;
using CommunityToolkit.Mvvm.ComponentModel;
using Heimdall.App.Automation;
using Heimdall.App.Controls;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;

namespace Heimdall.App.UiTests;

/// <summary>
/// A row whose <c>Loaded</c> event is still pending raises neither <c>Loaded</c> nor
/// <c>Unloaded</c> when it is discarded, so an automation peer that already listens to the item is
/// never told to stop, and the item keeps the row for as long as the inventory lives.
/// </summary>
/// <remarks>
/// The shipped row style is used because it is what puts a row in that state: a row without any
/// <c>Loaded</c> handler counts as loaded at once. Kept apart from
/// <see cref="SessionTreePeerRetentionTests"/>, which runs on its own thread without the
/// application's resources.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class SessionTreePendingRowPeerTests
{
    [Fact]
    public Task RowDiscardedBeforeItsLoadedEvent_ItsPeerIsNotLeftListening() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            ServerItemViewModel item = harness.First.Servers[1];
            SessionTreeViewItem container = RebuildRow(harness, item);
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(container);
            Assert.IsType<SessionTreeViewItemAutomationPeer>(peer);
            Assert.False(container.IsLoaded, "the row must still be waiting for its Loaded event");

            harness.First.Servers.Remove(item);
            harness.Tree.UpdateLayout();
            SessionTreeHarness.PumpDispatcher();

            Assert.DoesNotContain(peer, PropertyChangedListenersOf(item));
        });

    [Fact]
    public Task RowKeptUntilItsLoadedEvent_ItsPeerListens() =>
        SessionTreeHarness.RunAsync(SessionTreeHarness.CreateFourFolders, harness =>
        {
            ServerItemViewModel item = harness.First.Servers[1];
            SessionTreeViewItem container = RebuildRow(harness, item);
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(container);

            SessionTreeHarness.PumpDispatcher();

            Assert.True(container.IsLoaded);
            Assert.Contains(peer, PropertyChangedListenersOf(item));
        });

    /// <summary>Gives a session a new row and returns it before the dispatcher can load it.</summary>
    private static SessionTreeViewItem RebuildRow(SessionTreeHarness harness, ServerItemViewModel item)
    {
        SessionTreeHarness.PumpDispatcher();
        int index = harness.First.Servers.IndexOf(item);
        harness.First.Servers.RemoveAt(index);
        harness.Tree.UpdateLayout();
        harness.First.Servers.Insert(index, item);
        harness.Tree.UpdateLayout();
        return Assert.IsType<SessionTreeViewItem>(harness.RowOf(item));
    }

    /// <summary>Every object subscribed to the item's <c>PropertyChanged</c>.</summary>
    private static object?[] PropertyChangedListenersOf(ServerItemViewModel item)
    {
        FieldInfo? field = typeof(ObservableObject).GetField(
            "PropertyChanged",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return field.GetValue(item) is PropertyChangedEventHandler handler
            ? [.. handler.GetInvocationList().Select(entry => entry.Target)]
            : [];
    }
}
