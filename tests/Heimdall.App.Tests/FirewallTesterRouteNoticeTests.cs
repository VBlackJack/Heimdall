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
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The "gateway removed" notice of the firewall tester, on the built view.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class FirewallTesterRouteNoticeTests
{
    private const string Notice = "gateway removed";

    private static readonly TimeSpan RunBound = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task StartingATest_NeverHidesTheNoticeThatIsStillTrue()
    {
        LocalizationManager english = await CreateLocalizerAsync();

        WithView(english, (view, error) =>
        {
            Invoke(view, "ReportRouteStatus", Notice);
            List<Visibility> changes = [];
            var visibility = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(TextBlock));
            visibility.AddValueChanged(error, (_, _) => changes.Add(error.Visibility));
            Assert.IsType<TextBox>(view.FindName("TxtHosts")).Text = "127.0.0.1";
            Assert.IsType<TextBox>(view.FindName("TxtPorts")).Text = "1";

            Pump((Task)Invoke(view, "StartTestAsync")!);

            Assert.NotEmpty(Assert.IsType<Grid>(view.FindName("HeatmapGrid")).Children);
            Assert.Empty(changes);
            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Equal(Notice, error.Text);
        });
    }

    [Fact]
    public async Task ChoosingAGateway_HidesTheNotice()
    {
        LocalizationManager english = await CreateLocalizerAsync();

        WithView(english, (view, error) =>
        {
            Invoke(view, "ReportRouteStatus", Notice);

            Invoke(view, "OnGatewaySelected", new SshGatewayDto { Name = "gw", Host = "127.0.0.1", Port = 22 });

            Assert.Equal(Visibility.Collapsed, error.Visibility);
            Assert.Empty(error.Text);
        });
    }

    [Fact]
    public async Task ChoosingAGateway_KeepsAnotherError()
    {
        LocalizationManager english = await CreateLocalizerAsync();

        WithView(english, (view, error) =>
        {
            Invoke(view, "ReportRouteStatus", Notice);
            // No host: the validation error takes the place of the notice, and no run starts.
            Pump((Task)Invoke(view, "StartTestAsync")!);

            Invoke(view, "OnGatewaySelected", new SshGatewayDto { Name = "gw", Host = "127.0.0.1", Port = 22 });

            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Equal(english["ToolFwErrorNoHosts"], error.Text);
        });
    }

    private static object? Invoke(FirewallTesterView view, string method, params object?[] arguments)
    {
        MethodInfo? info = typeof(FirewallTesterView)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(info);
        return info.Invoke(view, arguments);
    }

    // Runs the dispatcher until the task ends, so that its continuation comes back to this thread.
    private static void Pump(Task task)
    {
        DispatcherFrame frame = new();
        _ = Task.WhenAny(task, Task.Delay(RunBound)).ContinueWith(
            _ => frame.Continue = false,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Assert.True(task.IsCompleted, "The run did not end.");
        task.GetAwaiter().GetResult();
    }

    private static void WithView(LocalizationManager localizer, Action<FirewallTesterView, TextBlock> body)
    {
        RunOnStaThread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Assert.Null(Application.Current);
            // The dispatcher is run below: without this, the queued startup of the application
            // would run too, against the data directory of whoever runs the tests.
            bool suppressedBefore = App.SuppressProductLifecycle;
            App.SuppressProductLifecycle = true;
            App application = new();
            application.InitializeComponent();
            FirewallTesterView? view = null;
            try
            {
                view = new FirewallTesterView();
                view.Initialize(context: null, localizer);
                body(view, Assert.IsType<TextBlock>(view.FindName("TxtError")));
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
                App.SuppressProductLifecycle = suppressedBefore;
            }
        });
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return manager;
    }

    private static void ResetApplicationSingleton(App application)
    {
        Assert.Same(application, Application.Current);
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        FieldInfo? appInstance = typeof(Application).GetField("_appInstance", flags);
        FieldInfo? appCreated = typeof(Application).GetField("_appCreatedInThisAppDomain", flags);
        FieldInfo? isShuttingDown = typeof(Application).GetField("_isShuttingDown", flags);
        Assert.NotNull(appInstance);
        Assert.NotNull(appCreated);
        Assert.NotNull(isShuttingDown);
        appInstance.SetValue(null, null);
        appCreated.SetValue(null, false);
        isShuttingDown.SetValue(null, false);
        Assert.Null(Application.Current);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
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
}
