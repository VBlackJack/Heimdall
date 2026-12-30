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
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;

using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// Keyboard focus is put back on a rebuilt row without opening a closed folder and without
/// narrowing the selection.
/// </summary>
public sealed class SessionTreeRowFocusTests
{
    private const double OffScreenPosition = -10_000;

    [Theory]
    [InlineData(true, true, "session")]
    [InlineData(true, false, "child")]
    [InlineData(false, true, "root")]
    [InlineData(false, false, "root")]
    public void TheFocusTargetIsTheOutermostClosedFolderOrTheNodeItself(
        bool rootOpen,
        bool childOpen,
        string expected)
    {
        (FolderViewModel root, FolderViewModel child, ServerItemViewModel session) = CreateBranch(rootOpen, childOpen);

        object? target = TreeInteractionState.ResolveVisibleFocusTarget([root], session);

        object wanted = expected switch { "root" => root, "child" => child, _ => session };
        Assert.Same(wanted, target);
        Assert.Equal(rootOpen, root.IsExpanded);
        Assert.Equal(childOpen, child.IsExpanded);
    }

    [Fact]
    public void AClosedFolderIsItsOwnFocusTarget()
    {
        (FolderViewModel root, FolderViewModel child, _) = CreateBranch(rootOpen: true, childOpen: false);

        Assert.Same(child, TreeInteractionState.ResolveVisibleFocusTarget([root], child));
    }

    [Fact]
    public void ASessionTheTreeDoesNotShowHasNoFocusTarget()
    {
        (FolderViewModel root, _, _) = CreateBranch(rootOpen: true, childOpen: true);

        Assert.Null(TreeInteractionState.ResolveVisibleFocusTarget([root], CreateServer("filtered-out")));
    }

    [Fact]
    public void FocusingARowKeepsTheMultiSelection()
    {
        RunOnSta(() =>
        {
            TreeInteractionState state = new();
            ServerItemViewModel[] servers = [CreateServer("a"), CreateServer("b"), CreateServer("c")];
            List<ServerItemViewModel> selection = [.. servers];
            (Window window, _, TreeViewItem[] rows) = ShowRows(state, selection, servers);
            try
            {
                MainWindow.FocusRowKeepingSelection(state, rows[1]);

                Assert.True(rows[1].IsFocused);
                Assert.Equal(servers, selection);
                Assert.False(state.SuppressSelectedItemSync);

            }
            finally
            {
                window.Close();
            }

            // Control: a bare focus does narrow the selection. It runs on a tree of its own,
            // where nothing is focused yet: in a scope that already has a focused element,
            // Focus() moves logical focus only if keyboard focus was obtained, which depends on
            // the OS. Here it moves it in every case.
            List<ServerItemViewModel> narrowed = [.. servers];
            (Window control, _, TreeViewItem[] controlRows) = ShowRows(new TreeInteractionState(), narrowed, servers);
            try
            {
                controlRows[2].Focus();

                Assert.Equal([servers[2]], narrowed);
            }
            finally
            {
                control.Close();
            }
        });
    }

    /// <summary>
    /// Selecting a row from code takes the focus to it when the tree holds the focus, which is
    /// what the restore of a hidden selection does. Focusing the wanted row afterwards takes it
    /// back and leaves the selection alone.
    /// </summary>
    [Fact]
    public void FocusingARowAfterARestoreTakesTheFocusBackWithoutChangingTheSelection()
    {
        RunOnSta(() =>
        {
            TreeInteractionState state = new();
            ServerItemViewModel wanted = CreateServer("wanted");
            ServerItemViewModel restored = CreateServer("restored");
            List<ServerItemViewModel> selection = [restored];
            (Window window, TreeView tree, TreeViewItem[] rows) = ShowRows(state, selection, [wanted, restored]);
            TreeViewItem wantedRow = rows[0];
            TreeViewItem restoredRow = rows[1];
            try
            {
                MainWindow.FocusRowKeepingSelection(state, wantedRow);
                Assert.True(wantedRow.IsFocused);

                // Control: the restore moves the focus. WPF does so on IsSelected only while the
                // tree holds keyboard focus, which the OS grants or not to a window that was
                // never activated, so the expectation follows what was granted.
                bool treeHasKeyboardFocus = tree.IsKeyboardFocusWithin;
                MainWindow.SelectRowProgrammatically(state, restoredRow, restored, _ => { });
                Assert.Equal(treeHasKeyboardFocus, restoredRow.IsFocused);

                MainWindow.FocusRowKeepingSelection(state, wantedRow);

                Assert.True(wantedRow.IsFocused);
                Assert.Equal([restored], selection);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// The refocus and the restore are posted at one priority, so the one posted last, the
    /// refocus, is served last.
    /// </summary>
    [Theory]
    [InlineData("private void RefocusNearestVisibleRow(object node)")]
    [InlineData("private void RestoreTreeSelectionRow(ServerItemViewModel? server)")]
    public void TheRefocusAndTheSelectionRestoreArePostedAtOnePriority(string member)
    {
        string fromCall = SourceStatements.AssertStatementChain(
            Method("MainWindow.TreeInteractions.cs", member),
            "_ = Dispatcher.BeginInvoke(");

        Assert.Equal(
            "_ = Dispatcher.BeginInvoke( DispatcherPriority.Background",
            string.Join(' ', fromCall.Split(',')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    [Fact]
    public void TheRefocusGoesThroughTheSelectionKeepingFocus()
    {
        string refocus = Method("MainWindow.TreeInteractions.cs", "private void RefocusNearestVisibleRow(object node)");

        string lambda = SourceStatements.AssertStatementChain(refocus, "_ = Dispatcher.BeginInvoke(");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                lambda,
                "object? target = TreeInteractionState.ResolveVisibleFocusTarget(vm.ServerList.GroupedServers, node);"),
            "the row to focus is no longer resolved without opening folders");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(lambda, "FocusRowKeepingSelection(_treeState, container);"),
            "the row is no longer focused through the selection-keeping path");
    }

    private static string Method(string file, string signature) =>
        ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(
                Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", file))),
            signature);

    private static (FolderViewModel Root, FolderViewModel Child, ServerItemViewModel Session) CreateBranch(
        bool rootOpen,
        bool childOpen)
    {
        ServerItemViewModel session = CreateServer("session");
        FolderViewModel child = new() { Name = "child", FullPath = "root/child", IsExpanded = childOpen };
        child.Servers.Add(session);
        FolderViewModel root = new() { Name = "root", FullPath = "root", IsExpanded = rootOpen };
        root.SubFolders.Add(child);
        return (root, child, session);
    }

    private static ServerItemViewModel CreateServer(string id) =>
        ServerItemViewModel.FromDto(new ServerProfileDto
        {
            Id = id,
            DisplayName = id,
            RemoteServer = $"{id}.example.test",
            ConnectionType = "SSH"
        });

    /// <summary>The decision the window's selection handler takes, over the same state.</summary>
    private static void FollowNativeSelection(
        TreeView tree,
        TreeInteractionState state,
        List<ServerItemViewModel> selection) =>
        tree.SelectedItemChanged += (_, e) =>
        {
            bool preserve = state.SuppressSelectedItemSync;
            state.SuppressSelectedItemSync = false;
            ServerItemViewModel? server = (e.NewValue as TreeViewItem)?.DataContext as ServerItemViewModel;
            if (!preserve && server is not null)
            {
                selection.Clear();
                selection.Add(server);
            }
        };

    /// <summary>A shown tree of one row per session, following its native selection.</summary>
    private static (Window Window, TreeView Tree, TreeViewItem[] Rows) ShowRows(
        TreeInteractionState state,
        List<ServerItemViewModel> selection,
        ServerItemViewModel[] servers)
    {
        TreeView tree = new();
        TreeViewItem[] rows = servers
            .Select(server => new TreeViewItem { Header = server.Id, DataContext = server })
            .ToArray();
        foreach (TreeViewItem row in rows)
        {
            tree.Items.Add(row);
        }

        FollowNativeSelection(tree, state, selection);
        return (ShowOffScreen(tree), tree, rows);
    }

    /// <summary>
    /// Off screen and never activated, so that the run does not take the foreground. No
    /// assertion requires the window to get keyboard focus: they read logical focus, or follow
    /// what was granted.
    /// </summary>
    private static Window ShowOffScreen(TreeView tree)
    {
        Window window = new()
        {
            Content = tree,
            Width = 320,
            Height = 240,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = OffScreenPosition,
            Top = OffScreenPosition,
            WindowStyle = WindowStyle.ToolWindow
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
