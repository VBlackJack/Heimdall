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
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class SecNumCloudAuditViewDepthTests
{
    private const int StandardIndex = 1;
    private const int DeepIndex = 2;

    [Fact]
    public async Task Initialize_InAnotherLanguage_KeepsTheChosenDepth()
    {
        LocalizationManager english = await CreateLocalizerAsync("en");
        LocalizationManager french = await CreateLocalizerAsync("fr");
        Assert.NotEqual(english["ToolAuditDepthDeep"], french["ToolAuditDepthDeep"]);

        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            SecNumCloudAuditView? view = null;
            try
            {
                view = new SecNumCloudAuditView();
                // A target is given so that the view does not look for the local subnet.
                ToolContext context = new(TargetHost: "192.0.2.0/24");
                view.Initialize(context, english);
                ComboBox depth = Assert.IsType<ComboBox>(view.FindName("CmbDepth"));
                Assert.Equal(StandardIndex, depth.SelectedIndex);
                depth.SelectedIndex = DeepIndex;

                view.Initialize(context, french);

                Assert.Equal(DeepIndex, depth.SelectedIndex);
                ComboBoxItem selected = Assert.IsType<ComboBoxItem>(depth.SelectedItem);
                Assert.Equal(AuditDepth.Deep, selected.Tag);
                Assert.Equal(french["ToolAuditDepthDeep"], selected.Content);
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
    }

    [Fact]
    public async Task Initialize_InAnotherLanguage_TranslatesWhatWasDetected()
    {
        LocalizationManager english = await CreateLocalizerAsync("en");
        LocalizationManager french = await CreateLocalizerAsync("fr");
        const string scope = "192.0.2.0/24";

        WithView((view, context) =>
        {
            view.Initialize(context, english);
            TextBlock detected = Assert.IsType<TextBlock>(view.FindName("TxtDetected"));
            TextBlock gatewayNote = Assert.IsType<TextBlock>(view.FindName("TxtGatewayChecksLocal"));
            Assert.Equal(string.Format(english["ToolAuditDetectedCidr"], scope), detected.Text);
            // As if a gateway had been selected.
            gatewayNote.Visibility = Visibility.Visible;

            view.Initialize(context, french);

            Assert.Equal(string.Format(french["ToolAuditDetectedCidr"], scope), detected.Text);
            Assert.Equal(french[SecNumCloudAuditView.GatewayChecksLocalKey], gatewayNote.Text);

            // An emptied scope must not get the earlier line back with the next language.
            TextBox scopeBox = Assert.IsType<TextBox>(view.FindName("TxtScope"));
            scopeBox.Text = string.Empty;
            InvokeApplyLocalization(view);
            Assert.Empty(detected.Text);
        });
    }

    [Fact]
    public async Task Initialize_InAnotherLanguage_KeepsTheButtonThatMatchesTheAuditState()
    {
        LocalizationManager english = await CreateLocalizerAsync("en");
        LocalizationManager french = await CreateLocalizerAsync("fr");

        WithView((view, context) =>
        {
            view.Initialize(context, english);
            Button startStop = Assert.IsType<Button>(view.FindName("BtnStartStop"));
            FieldInfo? isAuditing = typeof(SecNumCloudAuditView)
                .GetField("_isAuditing", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(isAuditing);
            // As during an audit, without starting one.
            isAuditing.SetValue(view, true);

            view.Initialize(context, french);

            Assert.Equal(french["ToolAuditBtnStop"], startStop.Content);
            Assert.Equal(french["ToolAuditBtnStop"], AutomationProperties.GetName(startStop));

            isAuditing.SetValue(view, false);
            view.Initialize(context, french);

            Assert.Equal(french["ToolAuditBtnStart"], startStop.Content);
            Assert.Equal(french["ToolAuditBtnStart"], AutomationProperties.GetName(startStop));
        });
    }

    private static void InvokeApplyLocalization(SecNumCloudAuditView view)
    {
        MethodInfo? apply = typeof(SecNumCloudAuditView)
            .GetMethod("ApplyLocalization", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(apply);
        apply.Invoke(view, null);
    }

    private static void WithView(Action<SecNumCloudAuditView, ToolContext> body)
    {
        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            SecNumCloudAuditView? view = null;
            try
            {
                view = new SecNumCloudAuditView();
                // A target is given so that the view does not look for the local subnet.
                body(view, new ToolContext(TargetHost: "192.0.2.0/24"));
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
