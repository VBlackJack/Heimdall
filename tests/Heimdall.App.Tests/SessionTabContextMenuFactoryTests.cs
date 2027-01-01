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

using System.Collections.Specialized;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    [Theory]
    [InlineData("SSH", "SessionCloseTab")]
    [InlineData("TOOL:PING", "SessionCloseTab")]
    public void SessionTabContextMenu_SessionType_ExposesSingleCloseActionAndClosesOnce(
        string connectionType,
        string expectedHeaderKey)
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", connectionType);
            harness.Main.Connection.ActiveSessions.Add(session);
            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);
            string closeTabHeader = harness.Main.Localize("SessionCloseTab");
            string closeSessionHeader = harness.Main.Localize("SessionCloseSession");
            List<MenuItem> closeItems = menu.Items
                .OfType<MenuItem>()
                .Where((MenuItem item) => item.Header is string header
                    && (string.Equals(header, closeTabHeader, StringComparison.Ordinal)
                        || string.Equals(header, closeSessionHeader, StringComparison.Ordinal)))
                .ToList();

            MenuItem closeItem = Assert.Single(closeItems);
            Assert.Equal(harness.Main.Localize(expectedHeaderKey), closeItem.Header);

            int removalCount = 0;
            NotifyCollectionChangedEventHandler collectionChanged = (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Remove
                    && args.OldItems?.Contains(session) == true)
                {
                    removalCount++;
                }
            };
            harness.Main.Connection.ActiveSessions.CollectionChanged += collectionChanged;

            try
            {
                closeItem.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally
            {
                harness.Main.Connection.ActiveSessions.CollectionChanged -= collectionChanged;
            }

            Assert.Equal(1, removalCount);
            Assert.DoesNotContain(session, harness.Main.Connection.ActiveSessions);
        });
    }

    [Fact]
    public async Task SaveRecordedMacroAsync_WhenSaveThrows_DoesNotThrowAndSetsStatusText()
    {
        using TestHarness harness = TestHarness.Create();
        List<MacroEntry> entries = [new MacroEntry { Input = "ls\n", DelayMs = 10 }];

        Exception? recorded = await Record.ExceptionAsync(() =>
            SessionTabContextMenuFactory.SaveRecordedMacroAsync(
                harness.Main,
                "deploy",
                entries,
                _ => throw new System.IO.IOException("disk full")));

        Assert.Null(recorded);
        Assert.Equal(harness.Main.Localize("MacroSaveFailed"), harness.Main.StatusText);
    }

    [Theory]
    [InlineData(0, "MacroRecordingEmpty")]
    [InlineData(1, "MacroRecordingDiscarded")]
    public async Task FinishRecordingAsync_WhenNothingIsSaved_SaysWhy(int capturedCount, string statusKey)
    {
        using TestHarness harness = TestHarness.Create();
        harness.Main.StatusText = harness.Main.Localize("MacroRecordingStarted");
        List<MacroEntry> entries = Enumerable.Range(0, capturedCount)
            .Select(static _ => new MacroEntry { Input = "ls\n", DelayMs = 10 })
            .ToList();
        int saved = 0;

        // The name dialog of the fake returns nothing, as a cancelled one does.
        await SessionTabContextMenuFactory.FinishRecordingAsync(
            harness.Main,
            entries,
            _ =>
            {
                saved++;
                return Task.CompletedTask;
            });

        Assert.Equal(0, saved);
        Assert.NotEqual(statusKey, harness.Main.Localize(statusKey));
        Assert.Equal(harness.Main.Localize(statusKey), harness.Main.StatusText);
    }

    [Fact]
    public void SessionTabContextMenu_ResolvedProfile_AddsProfileActions()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            ServerProfileDto server = harness.CreateServer("SSH");
            harness.PersistServerAsync(server).GetAwaiter().GetResult();
            ServerItemViewModel serverVm = Assert.Single(
                harness.Main.ServerList.Servers,
                (ServerItemViewModel item) => string.Equals(item.Id, server.Id, StringComparison.Ordinal));
            SessionTabViewModel session = CreateSession(server.Id, "SSH");

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            MenuItem editItem = AssertMenuItem(menu, harness.Main.Localize("TreeCtxEdit"));
            Assert.Same(harness.Main.ServerList.EditServerCommand, editItem.Command);
            Assert.Same(serverVm, editItem.CommandParameter);
            Assert.Equal("Ctrl+E", editItem.InputGestureText);

            MenuItem copyHostnameItem = AssertMenuItem(
                menu,
                harness.Main.Localize("TreeCtxCopyHostname"));
            Assert.Same(harness.Main.ServerList.CopyHostnameCommand, copyHostnameItem.Command);
            Assert.Same(serverVm, copyHostnameItem.CommandParameter);

            MenuItem copyUsernameItem = AssertMenuItem(
                menu,
                harness.Main.Localize("TreeCtxCopyUsername"));
            Assert.Same(harness.Main.ServerList.CopyUsernameCommand, copyUsernameItem.Command);
            Assert.Same(serverVm, copyUsernameItem.CommandParameter);
            Assert.True(copyUsernameItem.IsEnabled);
        });
    }

    [Fact]
    public void SessionTabContextMenu_UnresolvedProfile_DoesNotAddProfileActions()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("missing-profile", "SSH");

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxEdit")));
            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxCopyHostname")));
            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxCopyUsername")));
        });
    }

    [Fact]
    public void SessionTabContextMenu_ToolTab_DoesNotAddProfileActions()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            ServerProfileDto server = harness.CreateServer("SSH");
            harness.PersistServerAsync(server).GetAwaiter().GetResult();
            SessionTabViewModel session = CreateSession(server.Id, "TOOL:PING");

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxEdit")));
            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxCopyHostname")));
            Assert.Null(FindMenuItem(menu, harness.Main.Localize("TreeCtxCopyUsername")));
        });
    }

    [Fact]
    public void SessionTabContextMenu_BlankUsername_DisablesCopyUsername()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            ServerProfileDto server = harness.CreateServer("SSH");
            server.SshUsername = "";
            harness.PersistServerAsync(server).GetAwaiter().GetResult();
            SessionTabViewModel session = CreateSession(server.Id, "SSH");

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            MenuItem copyUsernameItem = AssertMenuItem(
                menu,
                harness.Main.Localize("TreeCtxCopyUsername"));
            Assert.False(copyUsernameItem.IsEnabled);
        });
    }

    [Theory]
    [InlineData("SSH")]
    [InlineData("RDP")]
    public async Task SessionTabContextMenu_AdHocDuplicate_UsesSnapshotAndKeepsSource(string protocol)
    {
        TestHarness? harness = null;
        ControlledProtocolHandler? protocolHandler = null;
        ServerProfileDto? snapshot = null;
        SessionTabViewModel? source = null;
        string expectedSnapshotId = $"adhoc-{protocol.ToLowerInvariant()}-demo.example.com";
        TaskCompletionSource<SessionTabViewModel> duplicateAdded = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            RunOnStaThread(() =>
            {
                harness = TestHarness.Create();
                protocolHandler = harness.GetHandler(protocol);
                snapshot = harness.CreateServer(protocol);
                snapshot.Id = expectedSnapshotId;
                source = harness.Main.Connection.AddSession(
                    snapshot.Id,
                    snapshot.DisplayName,
                    snapshot.ConnectionType);
                source.MarkAsAdHoc(snapshot);
                harness.Main.Connection.ActiveSessions.CollectionChanged += (_, args) =>
                {
                    if (args.NewItems is null)
                    {
                        return;
                    }

                    foreach (object item in args.NewItems)
                    {
                        if (item is SessionTabViewModel added && !ReferenceEquals(added, source))
                        {
                            added.PropertyChanged += (_, changeArgs) =>
                            {
                                if (string.Equals(
                                        changeArgs.PropertyName,
                                        nameof(SessionTabViewModel.AdHocProfileSnapshot),
                                        StringComparison.Ordinal)
                                    && added.IsAdHoc)
                                {
                                    duplicateAdded.TrySetResult(added);
                                }
                            };
                        }
                    }
                };

                ContextMenu menu = CreateSessionTabMenu(harness.Main, source);
                MenuItem duplicateItem = AssertMenuItem(
                    menu,
                    harness.Main.Localize("SessionDuplicateTab"));

                duplicateItem.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
            });

            Assert.NotNull(harness);
            Assert.NotNull(protocolHandler);
            Assert.NotNull(snapshot);
            Assert.NotNull(source);

            CancellationToken token = await protocolHandler.Started.Task.WaitAsync(TestTimeout);
            Assert.False(token.IsCancellationRequested);
            Assert.Contains(source, harness.Main.Connection.ActiveSessions);
            Assert.Equal(expectedSnapshotId, snapshot.Id);

            protocolHandler.Result.SetResult(SuccessWithTerminalSession());
            SessionTabViewModel duplicate = await duplicateAdded.Task.WaitAsync(TestTimeout);

            Assert.Contains(source, harness.Main.Connection.ActiveSessions);
            Assert.True(duplicate.IsAdHoc);
            Assert.Same(snapshot, duplicate.AdHocProfileSnapshot);
            Assert.NotEqual(source.ServerId, duplicate.ServerId);
            Assert.Equal(expectedSnapshotId, snapshot.Id);
        }
        finally
        {
            harness?.Dispose();
        }
    }

    [Fact]
    public async Task SessionTabContextMenu_PersistedDuplicate_StillUsesInventoryConnection()
    {
        TestHarness? harness = null;
        ControlledProtocolHandler? sshHandler = null;
        ServerProfileDto? server = null;
        SessionTabViewModel? source = null;
        TaskCompletionSource<SessionTabViewModel> duplicateAdded = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            RunOnStaThread(() =>
            {
                harness = TestHarness.Create();
                sshHandler = harness.GetHandler("SSH");
                server = harness.CreateServer("SSH");
            });

            Assert.NotNull(harness);
            Assert.NotNull(sshHandler);
            Assert.NotNull(server);
            await harness.PersistServerAsync(server);

            RunOnStaThread(() =>
            {
                source = harness.Main.Connection.AddSession(
                    "existing-runtime-session",
                    server.DisplayName,
                    server.ConnectionType);
                source.OriginalServerId = server.Id;
                harness.Main.Connection.ActiveSessions.CollectionChanged += (_, args) =>
                {
                    if (args.NewItems is null)
                    {
                        return;
                    }

                    foreach (object item in args.NewItems)
                    {
                        if (item is SessionTabViewModel added && !ReferenceEquals(added, source))
                        {
                            duplicateAdded.TrySetResult(added);
                        }
                    }
                };

                ContextMenu menu = CreateSessionTabMenu(harness.Main, source);
                MenuItem duplicateItem = AssertMenuItem(
                    menu,
                    harness.Main.Localize("SessionDuplicateTab"));

                duplicateItem.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
            });

            Assert.NotNull(source);

            CancellationToken token = await sshHandler.Started.Task.WaitAsync(TestTimeout);
            Assert.False(token.IsCancellationRequested);
            SessionTabViewModel duplicate = await duplicateAdded.Task.WaitAsync(TestTimeout);

            Assert.Contains(source, harness.Main.Connection.ActiveSessions);
            Assert.False(duplicate.IsAdHoc);
            Assert.Equal(server.Id, duplicate.OriginalServerId);

            sshHandler.Result.SetResult(SuccessWithTerminalSession());
            await WaitUntilAsync(() => harness.EmbeddedSessionManager.AttachSshSessionCalls == 1);
        }
        finally
        {
            harness?.Dispose();
        }
    }

    [Fact]
    public void SessionTabContextMenu_HostlessUnsplitSession_DisablesDetach()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("external-rdp", "RDP");

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            MenuItem detachItem = AssertMenuItem(
                menu,
                harness.Main.Localize("SessionCtxDetach"));
            Assert.False(detachItem.IsEnabled);
        });
    }

    [Fact]
    public void SessionTabContextMenu_HostedUnsplitSession_EnablesDetach()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("embedded-rdp", "RDP");
            session.HostControl = new Border();

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            MenuItem detachItem = AssertMenuItem(
                menu,
                harness.Main.Localize("SessionCtxDetach"));
            Assert.True(detachItem.IsEnabled);
        });
    }

    [Fact]
    public void SessionTabContextMenu_MergeDuplicate_UsesUniqueRuntimeSessionId()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel target = harness.Main.Connection.AddSession(
                "runtime-target",
                "Target",
                "SSH");
            target.OriginalServerId = "profile-shared";
            target.HostControl = new Border();

            SessionTabViewModel firstDuplicate = harness.Main.Connection.AddSession(
                "runtime-first",
                "First duplicate",
                "SSH");
            firstDuplicate.OriginalServerId = "profile-shared";
            firstDuplicate.HostControl = new Border();

            SessionTabViewModel selectedDuplicate = harness.Main.Connection.AddSession(
                "runtime-selected",
                "Selected duplicate",
                "SSH");
            selectedDuplicate.OriginalServerId = "profile-shared";
            selectedDuplicate.HostControl = new Border();

            ContextMenu menu = CreateSessionTabMenu(harness.Main, target);
            MenuItem mergeMenu = AssertMenuItem(
                menu,
                harness.Main.Localize("SplitMergeWith"));
            MenuItem selectedSessionMenu = AssertMenuItem(
                mergeMenu,
                "Selected duplicate");
            MenuItem horizontalItem = AssertMenuItem(
                selectedSessionMenu,
                harness.Main.Localize("OrientationHorizontal"));

            horizontalItem.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));

            Assert.Contains(target, harness.Main.Connection.ActiveSessions);
            Assert.Contains(firstDuplicate, harness.Main.Connection.ActiveSessions);
            Assert.DoesNotContain(selectedDuplicate, harness.Main.Connection.ActiveSessions);
            Assert.True(target.IsSplit);
            Assert.Contains(
                SplitTreeHelper.EnumerateLeaves(target.RootContent),
                (SessionPaneModel pane) => string.Equals(
                    pane.ServerId,
                    "runtime-selected",
                    StringComparison.Ordinal));
            Assert.DoesNotContain(
                SplitTreeHelper.EnumerateLeaves(target.RootContent),
                (SessionPaneModel pane) => string.Equals(
                    pane.ServerId,
                    "runtime-first",
                    StringComparison.Ordinal));
        });
    }

    [Fact]
    public void SessionTabContextMenu_EmptyRuntimeId_DoesNotOfferMergeCandidate()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel target = harness.Main.Connection.AddSession(
                "runtime-target",
                "Target",
                "SSH");
            target.HostControl = new Border();

            SessionTabViewModel emptyIdSource = harness.Main.Connection.AddSession(
                string.Empty,
                "Invalid source",
                "SSH");
            emptyIdSource.HostControl = new Border();

            ContextMenu menu = CreateSessionTabMenu(harness.Main, target);

            Assert.Null(FindMenuItem(menu, harness.Main.Localize("SplitMergeWith")));
        });
    }

    /// <summary>
    /// The resolution menu header the context menu builds must read the same locale templates as
    /// the toolbar header it mirrors. The templates are supplied here through a stub locale whose
    /// separator differs from the ASCII fallback compiled into the formatter, so a call site that
    /// drops them cannot produce this string.
    /// </summary>
    [Fact]
    public void ResolutionActiveModeHeader_WithDimensions_UsesTheLocalizedSizeTemplate()
    {
        string header = SessionTabContextMenuFactory.BuildActiveModeHeaderText(
            new RdpEffectiveResolutionState(RdpResolutionMode.Fixed, 1280, 720),
            StubLocalize);

        Assert.Equal("Mode actif : Fixe (1280x720)", header);
    }

    [Fact]
    public void ResolutionActiveModeHeader_WithoutDimensions_UsesTheLocalizedModeOnlyTemplate()
    {
        string header = SessionTabContextMenuFactory.BuildActiveModeHeaderText(
            new RdpEffectiveResolutionState(RdpResolutionMode.FitWindow, null, null),
            StubLocalize);

        Assert.Equal("Mode actif : Ajuster", header);
    }

    /// <summary>
    /// Stands in for <c>MainViewModel.Localize</c>. Every value differs from the corresponding
    /// English string, so a header assembled from anything other than these keys is visible.
    /// </summary>
    private static string StubLocalize(string key) => key switch
    {
        "RdpResolutionActiveModeLabel" => "Mode actif",
        "ServerDialogResolutionModeFixed" => "Fixe",
        "ServerDialogResolutionModeFitWindow" => "Ajuster",
        "RdpResolutionHeaderFormat" => "{0} : {1}",
        "RdpResolutionHeaderWithSizeFormat" => "{0} : {1} ({2}x{3})",
        _ => key,
    };

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }

    [Fact]
    public void SessionTabContextMenu_ArrangeByFolder_FollowsTheCheckedStateNotTheClick()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            MenuItem item = AssertMenuItem(
                CreateSessionTabMenu(harness.Main, session),
                harness.Main.Localize("SessionGroupTabsByFolder"));
            Assert.True(item.IsCheckable);
            Assert.False(item.IsChecked);

            // What the UIA Toggle pattern does: flip the state, raise no Click.
            item.IsChecked = true;
            Assert.True(harness.Main.Connection.GroupTabsByFolder);

            item.IsChecked = false;
            Assert.False(harness.Main.Connection.GroupTabsByFolder);
        });
    }

    [Fact]
    public void SessionTabContextMenu_OwnRow_FollowsCheckedState_EnabledOnlyWhileArranged()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            string header = harness.Main.Localize("SessionTabGroupsOnOwnRow");

            MenuItem item = AssertMenuItem(CreateSessionTabMenu(harness.Main, session), header);
            Assert.True(item.IsCheckable);
            Assert.False(item.IsChecked);
            Assert.False(item.IsEnabled);

            harness.Main.Connection.GroupTabsByFolder = true;
            item = AssertMenuItem(CreateSessionTabMenu(harness.Main, session), header);
            Assert.True(item.IsEnabled);

            // What the UIA Toggle pattern does: flip the state, raise no Click.
            item.IsChecked = true;
            Assert.True(harness.Main.Connection.TabGroupsOnOwnRow);

            item.IsChecked = false;
            Assert.False(harness.Main.Connection.TabGroupsOnOwnRow);
        });
    }

    [Fact]
    public void SessionTabContextMenu_OwnRow_HidesCollapseItems()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            harness.Main.Connection.GroupTabsByFolder = true;
            harness.Main.Connection.TabGroupsOnOwnRow = true;
            AwaitTabGroupPreferences(harness, ownRow: true);
            SessionTabViewModel ops = CreateSession("ops", "SSH");
            SessionTabViewModel lab = CreateSession("lab", "SSH");
            harness.Main.Connection.ActiveSessions.Add(ops);
            harness.Main.Connection.ActiveSessions.Add(lab);
            ops.TabGroupKey = "Ops";
            lab.TabGroupKey = "Lab";
            string collapse = harness.Main.Localize("SessionCollapseTabGroup");
            string collapseOthers = harness.Main.Localize("SessionCollapseOtherTabGroups");

            Assert.True(harness.Main.Connection.IsTabGroupRowActive);
            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, ops), collapse));
            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, ops), collapseOthers));

            harness.Main.Connection.TabGroupsOnOwnRow = false;
            AwaitTabGroupPreferences(harness, ownRow: false);
            ops.TabGroupKey = "Ops";
            lab.TabGroupKey = "Lab";
            Assert.NotNull(FindMenuItem(CreateSessionTabMenu(harness.Main, ops), collapse));
            Assert.NotNull(FindMenuItem(CreateSessionTabMenu(harness.Main, ops), collapseOthers));
        });
    }

    [Fact]
    public void SessionTabContextMenu_TabInAFolder_OffersToCollapseItsFolder()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            string collapse = harness.Main.Localize("SessionCollapseTabGroup");

            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, session), collapse));

            session.TabGroupKey = "Ops";
            MenuItem item = AssertMenuItem(CreateSessionTabMenu(harness.Main, session), collapse);
            Assert.Same(harness.Main.Connection.ToggleTabGroupCollapsedCommand, item.Command);
            Assert.Same(session, item.CommandParameter);
        });
    }

    [Fact]
    public void TabListMenu_ListsEveryTab_FoldedOnesIncluded_AndSelectsTheClickedOne()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel first = CreateSession("first", "SSH");
            SessionTabViewModel folded = CreateSession("folded", "SSH");
            folded.Title = "Folded session";
            harness.Main.Connection.ActiveSessions.Add(first);
            harness.Main.Connection.ActiveSessions.Add(folded);
            harness.Main.Connection.ActiveSession = first;

            // Set after the adds: adding a tab recomputes every tab's folder flags.
            folded.TabGroupKey = "Ops";
            folded.TabGroupLabel = "Ops";
            folded.IsHiddenInCollapsedGroup = true;
            Assert.True(folded.IsHiddenInCollapsedGroup);

            ContextMenu menu = TabListMenuFactory.Create(harness.Main.Connection);

            List<MenuItem> items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(2, items.Count);
            Assert.True(items[0].IsChecked);
            Assert.False(items[1].IsChecked);
            Assert.Equal(System.Windows.FontWeights.SemiBold, items[0].FontWeight);
            Assert.Equal(System.Windows.FontWeights.Normal, items[1].FontWeight);
            Assert.Equal("Ops", items[1].InputGestureText);

            items[1].RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));

            Assert.Same(folded, harness.Main.Connection.ActiveSession);
        });
    }

    [Fact]
    public void SessionTabContextMenu_ConnectionTab_OpensOnReconnect_AndClosesLast()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.Equal(harness.Main.Localize("SessionReconnectTab"), Assert.IsType<MenuItem>(menu.Items[0]).Header);
            Assert.Equal(
                harness.Main.Localize("SessionCloseTab"),
                Assert.IsType<MenuItem>(menu.Items[menu.Items.Count - 1]).Header);
            AssertSeparatorsOnlyBetweenItems(menu);
        });
    }

    [Theory]
    [InlineData("SSH")]
    [InlineData("TOOL:PING")]
    public void SessionTabContextMenu_OffersCloseAllTabs_JustAboveTheCloseItem(string connectionType)
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", connectionType);
            harness.Main.Connection.ActiveSessions.Add(session);

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            // The command was written and tested, and no gesture reached it.
            MenuItem closeAll = Assert.IsType<MenuItem>(menu.Items[menu.Items.Count - 2]);
            Assert.Equal(harness.Main.Localize("SessionCloseAllTabs"), closeAll.Header);
            Assert.Same(harness.Main.Connection.CloseAllSessionsCommand, closeAll.Command);
        });
    }

    [Fact]
    public void SessionTabContextMenu_ToolTab_OpensOnRename_AndClosesLast()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("tool-id", "TOOL:PING");
            harness.Main.Connection.ActiveSessions.Add(session);

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.Equal(harness.Main.Localize("SessionRenameTab"), Assert.IsType<MenuItem>(menu.Items[0]).Header);
            Assert.Equal(
                harness.Main.Localize("SessionCloseTab"),
                Assert.IsType<MenuItem>(menu.Items[menu.Items.Count - 1]).Header);
            AssertSeparatorsOnlyBetweenItems(menu);
        });
    }

    [Fact]
    public void SessionTabContextMenu_ProfileFilteredOutOfTheTree_StillOffersItsProfileActions()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            ServerProfileDto server = harness.CreateServer("SSH");
            harness.PersistServerAsync(server).GetAwaiter().GetResult();
            SessionTabViewModel session = CreateSession(server.Id, "SSH");

            harness.Main.ServerList.FavoriteFilterEnabled = true;
            Assert.DoesNotContain(
                harness.Main.ServerList.Servers,
                (ServerItemViewModel row) => string.Equals(row.Id, server.Id, StringComparison.Ordinal));

            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.NotNull(FindMenuItem(menu, harness.Main.Localize("TreeCtxEdit")));
            Assert.NotNull(FindMenuItem(menu, harness.Main.Localize("SessionRevealInTree")));
        });
    }

    [Fact]
    public void JoinSections_SkipsEmptySections_AndSeparatesOnlyBetweenNonEmptyOnes()
    {
        IReadOnlyList<object> joined = SessionTabContextMenuFactory.JoinSections(
            [[], ["a1", "a2"], [], [], ["b1"], []],
            static () => "|");

        Assert.Equal(new object[] { "a1", "a2", "|", "b1" }, joined);
        Assert.Empty(SessionTabContextMenuFactory.JoinSections([[], []], static () => "|"));
    }

    private static void AssertSeparatorsOnlyBetweenItems(ContextMenu menu)
    {
        List<object> items = menu.Items.Cast<object>().ToList();
        Assert.IsNotType<Separator>(items[0]);
        Assert.IsNotType<Separator>(items[^1]);
        for (int index = 1; index < items.Count; index++)
        {
            Assert.False(
                items[index] is Separator && items[index - 1] is Separator,
                $"Two separators touch at position {index}.");
        }
    }

    [Fact]
    public void SessionTabContextMenu_Fullscreen_ShowsF11InTheShortcutColumn()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);

            MenuItem fullscreen = AssertMenuItem(
                CreateSessionTabMenu(harness.Main, session),
                harness.Main.Localize("SessionFullscreen"));

            Assert.Equal("F11", fullscreen.InputGestureText);
            Assert.DoesNotContain("F11", (string)fullscreen.Header, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SessionTabContextMenu_ReopenClosedTab_OnlyOnceATabWasClosed()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel closing = harness.Main.Connection.AddSession("closing-session", "Closing", "SSH");
            closing.OriginalServerId = "closing";
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            string reopen = harness.Main.Localize("SessionReopenClosedTab");

            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, session), reopen));

            harness.Main.Connection.CloseSessionAsync(closing, DisconnectReason.TabClose, confirm: false)
                .GetAwaiter().GetResult();
            Assert.True(harness.Main.Connection.HasRecentlyClosedTab);

            Assert.NotNull(FindMenuItem(CreateSessionTabMenu(harness.Main, session), reopen));
        });
    }

    [Fact]
    public void SessionTabContextMenu_TabInAFolder_OffersToCloseTheFolderTabs()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("session-id", "SSH");
            harness.Main.Connection.ActiveSessions.Add(session);
            string closeFolder = harness.Main.Localize("SessionCloseFolderTabs");

            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, session), closeFolder));

            session.TabGroupKey = "Ops";
            Assert.NotNull(FindMenuItem(CreateSessionTabMenu(harness.Main, session), closeFolder));
        });
    }

    [Fact]
    public void ToolsTab_CloseGroupMenu_SaysToolTabs()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel session = CreateSession("tool-id", "TOOL:PING");
            harness.Main.Connection.ActiveSessions.Add(session);
            string closeFolder = harness.Main.Localize("SessionCloseFolderTabs");
            string closeTools = harness.Main.Localize("SessionTabGroupToolsCloseTabs");
            string collapseFolder = harness.Main.Localize("SessionCollapseTabGroup");
            string collapseTools = harness.Main.Localize("SessionTabGroupToolsCollapseTabs");

            session.TabGroupKey = ConnectionViewModel.ToolsTabGroupKey;
            ContextMenu menu = CreateSessionTabMenu(harness.Main, session);

            Assert.NotNull(FindMenuItem(menu, closeTools));
            Assert.Null(FindMenuItem(menu, closeFolder));
            Assert.NotNull(FindMenuItem(menu, collapseTools));
            Assert.Null(FindMenuItem(menu, collapseFolder));

            session.TabGroupKey = "Tools";
            ContextMenu folderMenu = CreateSessionTabMenu(harness.Main, session);

            Assert.NotNull(FindMenuItem(folderMenu, closeFolder));
            Assert.Null(FindMenuItem(folderMenu, closeTools));
        });
    }

    [Fact]
    public void SessionTabContextMenu_CollapseOtherFolders_OnlyWithAnotherFolderInTheStrip()
    {
        RunOnStaThread(() =>
        {
            using TestHarness harness = TestHarness.Create();
            SessionTabViewModel ops = CreateSession("ops", "SSH");
            SessionTabViewModel lab = CreateSession("lab", "SSH");
            harness.Main.Connection.ActiveSessions.Add(ops);
            harness.Main.Connection.ActiveSessions.Add(lab);
            ops.TabGroupKey = "Ops";
            string collapseOthers = harness.Main.Localize("SessionCollapseOtherTabGroups");

            Assert.Null(FindMenuItem(CreateSessionTabMenu(harness.Main, ops), collapseOthers));

            lab.TabGroupKey = "Lab";
            MenuItem item = AssertMenuItem(CreateSessionTabMenu(harness.Main, ops), collapseOthers);
            Assert.Same(harness.Main.Connection.CollapseOtherTabGroupsCommand, item.Command);
            Assert.Same(ops, item.CommandParameter);
        });
    }

    // Writing a tab grouping preference saves the settings, and the save publishes them back: the
    // view model then re-applies what it read from a pooled thread. A toggle made while an earlier
    // write is still on its way is overwritten by that stale echo, so the test waits until the
    // stored choice and the view model agree, and stay agreed, before it reads anything.
    private static void AwaitTabGroupPreferences(TestHarness harness, bool ownRow)
    {
        const int settleAttempts = 400;
        const int settlePollMilliseconds = 25;
        const int stablePollsRequired = 6;

        int stablePolls = 0;
        for (int attempt = 0; attempt < settleAttempts && stablePolls < stablePollsRequired; attempt++)
        {
            AppSettings stored = harness.Main.ConfigManager.LoadSettingsAsync().GetAwaiter().GetResult();
            bool settled = stored.SessionTabGroupsOnOwnRow == ownRow
                && harness.Main.Connection.TabGroupsOnOwnRow == ownRow;
            stablePolls = settled ? stablePolls + 1 : 0;
            Thread.Sleep(settlePollMilliseconds);
        }

        Assert.Equal(ownRow, harness.Main.Connection.TabGroupsOnOwnRow);
    }

    private static SessionTabViewModel CreateSession(string serverId, string connectionType)
    {
        return new SessionTabViewModel
        {
            Title = "Demo session",
            ServerId = serverId,
            OriginalServerId = serverId,
            ConnectionType = connectionType
        };
    }

    private static ContextMenu CreateSessionTabMenu(MainViewModel vm, SessionTabViewModel session)
    {
        SessionTabContextMenuFactory factory = new SessionTabContextMenuFactory();
        return factory.CreateMenu(session, vm, new NullSessionTabContextCallbacks());
    }

    private static MenuItem AssertMenuItem(ItemsControl menu, string header)
    {
        MenuItem? item = FindMenuItem(menu, header);
        Assert.NotNull(item);
        return item!;
    }

    private static MenuItem? FindMenuItem(ItemsControl menu, string header)
    {
        foreach (object rawItem in menu.Items)
        {
            if (rawItem is MenuItem menuItem
                && menuItem.Header is string itemHeader
                && string.Equals(itemHeader, header, StringComparison.Ordinal))
            {
                return menuItem;
            }
        }

        return null;
    }

    private sealed class NullSessionTabContextCallbacks : ISessionTabContextCallbacks
    {
        public string? RevealedServerId { get; private set; }

        public void OnResolutionChanged(SessionPaneModel pane, ResolutionChoice choice)
        {
        }

        public void ToggleFullscreen()
        {
        }

        public void DetachSessionToFloatingWindow(SessionTabViewModel session)
        {
        }

        public void DetachSecondaryToFloatingWindow(SessionTabViewModel session)
        {
        }

        public void RequestSplitSession(SessionTabViewModel session, SplitOrientation orientation)
        {
        }

        public void UnsplitSession(SessionTabViewModel session)
        {
        }

        public void RevealServerInTree(string serverId)
        {
            RevealedServerId = serverId;
        }
    }
}
