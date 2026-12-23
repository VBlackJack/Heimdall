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

using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A language change rewrites the audit results where they are: the same elements, opened or not,
/// carry the texts that results shown in that language from the start would carry.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class SecNumCloudAuditViewLanguageTests
{
    private const int DeepIndex = 2;
    private static readonly TimeSpan SwitchTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void ALanguageChange_RewritesTheShownResultsInPlace()
    {
        WithResults((localizer, view, report) =>
        {
            StackPanel results = Find<StackPanel>(view, "ResultsPanel");
            Expander[] expanders = [.. Descendants(results).OfType<Expander>()];
            // The user's own choice of what is opened, opposite to what was built.
            foreach (Expander expander in expanders)
            {
                expander.IsExpanded = !expander.IsExpanded;
            }

            bool[] opened = [.. expanders.Select(e => e.IsExpanded)];
            ComboBox depth = Find<ComboBox>(view, "CmbDepth");
            depth.SelectedIndex = DeepIndex;
            // As after a completed audit.
            Find<TextBlock>(view, "TxtPhase").Text = "completed";
            Switch(localizer, "en");
            List<string> english = Shown(view);

            Switch(localizer, "fr");

            Assert.Equal(expanders, Descendants(results).OfType<Expander>());
            Assert.Equal(opened, expanders.Select(e => e.IsExpanded));
            Assert.Equal(DeepIndex, depth.SelectedIndex);
            Assert.Equal(localizer["ToolAuditDepthDeep"], depth.SelectionBoxItem);
            List<string> french = Shown(view);
            Assert.NotEqual(english, french);

            SecNumCloudAuditView reference = Create(localizer);
            try
            {
                Show(reference, report);
                Find<TextBlock>(reference, "TxtPhase").Text = "completed";
                Invoke(reference, "RewriteShownTexts");
                Find<ComboBox>(reference, "CmbDepth").SelectedIndex = DeepIndex;
                Assert.Equal(Shown(reference), french);
            }
            finally
            {
                reference.Dispose();
            }

            Assert.Equal(
                string.Format(localizer["ToolAuditComplete"], AuditScore.Compute(report.Chapters.SelectMany(c => c.Checks))),
                Find<TextBlock>(view, "TxtPhase").Text);

            Switch(localizer, "en");
            Assert.Equal(english, Shown(view));
        });
    }

    [Fact]
    public void ALanguageChangeDuringAnAudit_LeavesItsProgressAndTheFooterAlone()
    {
        WithResults((localizer, view, _) =>
        {
            TextBlock phase = Find<TextBlock>(view, "TxtPhase");
            TextBlock footer = Find<TextBlock>(view, "TxtFooterStats");
            Switch(localizer, "en");
            string englishFooter = footer.Text;
            Assert.NotEmpty(englishFooter);
            FieldInfo auditing = Field("_isAuditing");
            auditing.SetValue(view, true);
            phase.Text = "progress";

            Switch(localizer, "fr");

            Assert.Equal("progress", phase.Text);
            Assert.Equal(englishFooter, footer.Text);

            // The audit is stopped: the footer of the results still shown follows.
            auditing.SetValue(view, false);
            phase.Text = string.Empty;
            Invoke(view, "SetUiAuditing", false);

            Assert.NotEqual(englishFooter, footer.Text);
            Assert.Empty(phase.Text);
        });
    }

    [Fact]
    public void AShownError_FollowsTheLanguage_AndNeverReturnsOverARouteMessage()
    {
        WithResults((localizer, view, _) =>
        {
            TextBlock error = Find<TextBlock>(view, "TxtError");
            Switch(localizer, "en");
            Func<string> describe = () => localizer["ToolAuditErrorScope"];
            Invoke(view, "ShowInlineError", describe);
            string english = error.Text;

            Switch(localizer, "fr");

            Assert.Equal(localizer["ToolAuditErrorScope"], error.Text);
            Assert.NotEqual(english, error.Text);
            Assert.Equal(Visibility.Visible, error.Visibility);

            Invoke(view, "ReportRouteStatus", "gateway removed");
            Switch(localizer, "en");

            Assert.Equal("gateway removed", error.Text);
        });
    }

    /// <summary>Every text of the results, the badge, the footer and the completion line.</summary>
    private static List<string> Shown(SecNumCloudAuditView view)
    {
        List<string> texts = [];
        foreach (string name in new[]
        {
            "TxtCompliancePercent", "TxtPassCount", "TxtWarnCount", "TxtFailCount", "TxtErrorCount",
            "TxtFooterStats", "TxtPhase", "ResultsPanel",
        })
        {
            foreach (DependencyObject element in Descendants(Find<FrameworkElement>(view, name)))
            {
                texts.Add(AutomationProperties.GetName(element));
                texts.Add(element switch
                {
                    TextBlock block => block.Text,
                    TextBox box => box.Text,
                    Run run => run.Text,
                    ContentControl { Content: string content } => content,
                    _ => string.Empty,
                });
            }
        }

        texts.AddRange(Find<ComboBox>(view, "CmbDepth").Items.Cast<ComboBoxItem>().Select(i => (string)i.Content));
        return [.. texts.Where(t => t.Length > 0)];
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        new[] { root }.Concat(LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(Descendants));

    private static void WithResults(Action<LocalizationManager, SecNumCloudAuditView, AuditReport> body)
    {
        RunOnStaThread(() =>
        {
            // The application is built for its resources only. No dispatcher frame is pushed either:
            // the first one would run the product startup on the real data of this computer.
            bool suppressed = App.SuppressProductLifecycle;
            App.SuppressProductLifecycle = true;
            App application = CreateApplication();
            SecNumCloudAuditView? view = null;
            try
            {
                LocalizationManager localizer = new();
                Task.Run(() => localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en"))
                    .GetAwaiter().GetResult();
                // The recipes of the report read the localizer at each read, as the view's engine does.
                AuditReport report = Task.Run(() => SecNumCloudReportSample.BuildAsync(key => localizer[key]))
                    .GetAwaiter().GetResult();
                view = Create(localizer);
                Show(view, report);
                body(localizer, view, report);
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
                App.SuppressProductLifecycle = suppressed;
            }
        });
    }

    private static SecNumCloudAuditView Create(LocalizationManager localizer)
    {
        SecNumCloudAuditView view = new();
        // A target is given so that the view does not look for the local subnet.
        view.Initialize(new ToolContext(TargetHost: "192.0.2.0/24"), localizer);
        return view;
    }

    private static void Show(SecNumCloudAuditView view, AuditReport report)
    {
        Field("_lastReport").SetValue(view, report);
        Invoke(view, "DisplayResults", report);
    }

    /// <summary>
    /// Switches the language, then runs on this thread what the switch posted back to it, which is
    /// where the view is told about the change.
    /// </summary>
    private static void Switch(LocalizationManager localizer, string locale)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        using QueuedContext context = new();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            Task change = localizer.SwitchLocaleAsync(locale);
            while (!change.IsCompleted)
            {
                Assert.True(context.RunOne(SwitchTimeout), "The language change did not complete in time.");
            }

            change.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>Keeps what is posted to it until the thread that owns it runs it.</summary>
    private sealed class QueuedContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _posted = [];

        public override void Post(SendOrPostCallback d, object? state) => _posted.Add((d, state));

        public bool RunOne(TimeSpan timeout)
        {
            if (!_posted.TryTake(out (SendOrPostCallback Callback, object? State) work, timeout))
            {
                return false;
            }

            work.Callback(work.State);
            return true;
        }

        public void Dispose() => _posted.Dispose();
    }

    private static T Find<T>(SecNumCloudAuditView view, string name) => Assert.IsAssignableFrom<T>(view.FindName(name));

    private static FieldInfo Field(string name)
    {
        FieldInfo? field = typeof(SecNumCloudAuditView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return field;
    }

    private static void Invoke(SecNumCloudAuditView view, string name, params object[] arguments)
    {
        MethodInfo? method = typeof(SecNumCloudAuditView)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(view, arguments);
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
