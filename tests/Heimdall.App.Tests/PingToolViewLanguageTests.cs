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
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class PingToolViewLanguageTests
{
    private const int SentPings = 3;

    [Fact]
    public async Task Initialize_InAnotherLanguage_KeepsTheStopButtonAndTheSentCountOfARunningPing()
    {
        LocalizationManager english = await CreateLocalizerAsync("en");
        LocalizationManager french = await CreateLocalizerAsync("fr");

        WithView((view, vm) =>
        {
            view.Initialize(context: null, english);
            // As during a run, without sending a ping.
            vm.IsRunning = true;
            vm.SentCount = SentPings;

            view.Initialize(context: null, french);

            Button toggle = Assert.IsType<Button>(view.FindName("BtnToggle"));
            Assert.Equal(french["ToolPingBtnStop"], toggle.Content);
            Assert.Equal(french["ToolPingBtnStop"], AutomationProperties.GetName(toggle));
            TextBlock sent = Assert.IsType<TextBlock>(view.FindName("TxtPingCount"));
            Assert.Equal(PingToolView.DescribeSentCount(french, SentPings), sent.Text);
            vm.IsRunning = false;
        });
    }

    [Fact]
    public async Task Initialize_InAnotherLanguage_ShowsStartAndNoCountWhenNothingRuns()
    {
        LocalizationManager english = await CreateLocalizerAsync("en");
        LocalizationManager french = await CreateLocalizerAsync("fr");

        WithView((view, _) =>
        {
            view.Initialize(context: null, english);

            view.Initialize(context: null, french);

            Button toggle = Assert.IsType<Button>(view.FindName("BtnToggle"));
            Assert.Equal(french["ToolPingBtnStart"], toggle.Content);
            Assert.Equal(french["ToolPingBtnStart"], AutomationProperties.GetName(toggle));
            Assert.Empty(Assert.IsType<TextBlock>(view.FindName("TxtPingCount")).Text);
        });
    }

    private static void WithView(Action<PingToolView, PingToolViewModel> body)
    {
        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            PingToolView? view = null;
            try
            {
                view = new PingToolView();
                FieldInfo? field = typeof(PingToolView)
                    .GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(field);
                body(view, Assert.IsType<PingToolViewModel>(field.GetValue(view)));
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return manager;
    }

    private static App CreateApplication()
    {
        Assert.Null(Application.Current);
        App application = new();
        application.InitializeComponent();
        return application;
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
