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
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The status sentence shown when swapping the two panes of a split tab fails.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class SplitServiceSwapFailureStatusTests
{
    private static readonly TimeSpan StaThreadTimeout = TimeSpan.FromSeconds(30);
    private const string ExceptionDetail = "swap-failure-detail-that-must-not-reach-the-status-bar";

    /// <summary>
    /// A swap that fails shows its own fixed sentence: not the split connection failure sentence,
    /// and never the text of the exception.
    /// </summary>
    [Fact]
    public void FailedSwap_ShowsTheDedicatedSentence_AndNotTheExceptionMessage()
    {
        List<string> statuses = new List<string>();
        string expected = string.Empty;
        string splitFailure = string.Empty;

        RunOnStaThread(() =>
        {
            System.Windows.Application application = new System.Windows.Application();
            string tempDir = Path.Combine(Path.GetTempPath(), $"heimdall-swap-status-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(tempDir, "config"));
            try
            {
                LocalizationManager localizer = new LocalizationManager();
                expected = localizer["ErrorSplitSwapFailed"];
                splitFailure = localizer["ErrorSplitSessionFailed"];

                using TunnelManager tunnelManager = new TunnelManager();
                SplitService sut = new SplitService(
                    new ConfigManager(tempDir),
                    localizer,
                    new ConnectionStateMachine(),
                    tunnelManager,
                    new SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager(),
                    connectionService: null!,
                    new ToolRegistry(),
                    dialogService: null!,
                    closeArbiter: new PaneCloseArbiter(),
                    toolAvailability: AlwaysAvailableToolAvailability.Instance);

                SessionTabViewModel session = new SessionTabViewModel
                {
                    RootContent = new SplitContainerModel
                    {
                        First = new SessionPaneModel { PaneId = "swap-first", ConnectionType = "SSH" },
                        Second = new SessionPaneModel { PaneId = "swap-second", ConnectionType = "SSH" },
                        Orientation = SplitOrientation.Horizontal
                    }
                };
                sut.ActiveSessionsProvider = () => new System.Collections.ObjectModel.ObservableCollection<SessionTabViewModel> { session };
                sut.SetStatusText = statuses.Add;

                // The swap re-announces the tab header once the panes have changed sides; a
                // listener that faults there is how the swap is made to fail.
                session.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SessionTabViewModel.PrimaryPane))
                    {
                        throw new InvalidOperationException(ExceptionDetail);
                    }
                };

                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                Task swap = dispatcher.InvokeAsync(() => sut.SwapSplitPanesAsync(session)).Task.Unwrap();
                _ = swap.ContinueWith(
                    _ => dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal),
                    TaskScheduler.Default);
                Dispatcher.Run();
                swap.GetAwaiter().GetResult();
            }
            finally
            {
                ResetApplicationSingleton(application);
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        });

        string status = Assert.Single(statuses);
        Assert.Equal(expected, status);
        Assert.NotEqual(splitFailure, status);
        Assert.DoesNotContain(ExceptionDetail, status, StringComparison.Ordinal);
    }

    private static void ResetApplicationSingleton(System.Windows.Application application)
    {
        Assert.Same(application, System.Windows.Application.Current);
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        FieldInfo? appInstance = typeof(System.Windows.Application).GetField("_appInstance", flags);
        FieldInfo? appCreated = typeof(System.Windows.Application).GetField("_appCreatedInThisAppDomain", flags);
        FieldInfo? isShuttingDown = typeof(System.Windows.Application).GetField("_isShuttingDown", flags);
        Assert.NotNull(appInstance);
        Assert.NotNull(appCreated);
        Assert.NotNull(isShuttingDown);
        appInstance.SetValue(null, null);
        appCreated.SetValue(null, false);
        isShuttingDown.SetValue(null, false);
        Assert.Null(System.Windows.Application.Current);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        Thread thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(StaThreadTimeout), $"The STA dispatcher thread did not finish within {StaThreadTimeout.TotalSeconds} seconds.");

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
