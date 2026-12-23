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
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.Services.HostsFile;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// An open local tool writes its texts again when the language changes, and changes nothing else.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class LocalToolLanguageChangeTests
{
    [Fact]
    public void PrivilegeLauncher_KeepsTheChosenLevel() => Run((localizer, switchTo) =>
    {
        PrivilegeLauncherView view = new();
        view.Initialize(context: null, localizer);
        ComboBox levels = Find<ComboBox>(view, "CmbPrivilegeLevel");

        foreach (int chosen in new[] { 1, 2 })
        {
            levels.SelectedIndex = chosen;
            string level = LevelOf(levels);

            switchTo("fr");
            Assert.Equal(level, LevelOf(levels));
            switchTo("en");
            Assert.Equal(level, LevelOf(levels));
        }

        view.Dispose();
    });

    [Fact]
    public void PrivilegeLauncher_RewritesItsStatusAndOnlyRenamesTheQuickLaunchButtons() => Run((localizer, switchTo) =>
    {
        PrivilegeLauncherView view = new();
        view.Initialize(context: null, localizer);
        Panel quickLaunch = Find<Panel>(view, "QuickLaunchPanel");
        Button[] buttons = quickLaunch.Children.Cast<Button>().ToArray();
        string taskManager = localizer["ToolPrivLaunchQuickTaskManager"];
        Button translated = Assert.Single(buttons, button => Equals(button.Content, taskManager));

        // The launch button is not clicked: a test must not be one regression away from a launch.
        Func<string> noPath = () => localizer["ToolPrivLaunchErrorNoPath"];
        Invoke(view, "ShowStatus", true, noPath);

        switchTo("fr");

        Assert.Equal(localizer["ToolPrivLaunchErrorNoPath"], Find<TextBlock>(view, "TxtStatus").Text);
        Assert.Equal(buttons, quickLaunch.Children.Cast<Button>().ToArray());
        Assert.NotEqual(taskManager, localizer["ToolPrivLaunchQuickTaskManager"]);
        Assert.Equal(localizer["ToolPrivLaunchQuickTaskManager"], translated.Content);
        Assert.Equal(localizer["ToolPrivLaunchQuickTaskManager"], AutomationProperties.GetName(translated));

        view.Dispose();
    });

    [Fact]
    public void CrontabBuilder_KeepsTheChoicesAndTheExpression() => Run((localizer, switchTo) =>
    {
        CrontabBuilderView view = new();
        view.Initialize(new ToolContext(Argument: "15 3 4 6 1"), localizer);
        ComboBox[] combos = new[] { "CmbMinute", "CmbHour", "CmbDayOfMonth", "CmbMonth", "CmbDayOfWeek" }
            .Select(name => Find<ComboBox>(view, name))
            .ToArray();
        int[] chosen = combos.Select(combo => combo.SelectedIndex).ToArray();
        ComboBox month = combos[3];
        Assert.Equal($"6 ({localizer["ToolCronMonJun"]})", month.SelectionBoxItem);

        switchTo("fr");

        Assert.Equal(chosen, combos.Select(combo => combo.SelectedIndex).ToArray());
        Assert.Equal($"6 ({localizer["ToolCronMonJun"]})", month.SelectionBoxItem);
        Assert.Equal("15 3 4 6 1", Find<TextBox>(view, "TxtCronExpression").Text);
        Assert.Equal("15 3 4 6 1", Find<TextBox>(view, "TxtManualInput").Text);
        Assert.Equal(
            localizer.Format("ToolCronDescCustom", "15 3 4 6 1"),
            Find<TextBlock>(view, "TxtDescription").Text);

        view.Dispose();
    });

    [Fact]
    public void CrontabBuilder_RewritesTheValidationErrorAndLeavesTheTypedText() => Run((localizer, switchTo) =>
    {
        CrontabBuilderView view = new();
        view.Initialize(context: null, localizer);
        TextBox input = Find<TextBox>(view, "TxtManualInput");
        input.Text = "99 * * * *";

        switchTo("fr");

        Assert.Equal("99 * * * *", input.Text);
        Assert.Equal(
            string.Format(localizer["ToolCronValidationOutOfRange"], localizer["ToolCronMinute"], 0, 59),
            Find<TextBlock>(view, "TxtValidationError").Text);

        view.Dispose();
    });

    [Fact]
    public void NetworkCalculator_UsesTheValuesOfTheShownResult() => Run((localizer, switchTo) =>
    {
        NetworkCalculatorView view = new();
        view.Initialize(context: null, localizer);
        TextBox hosts = Find<TextBox>(view, "TxtHostsNeeded");
        TextBox baseNetwork = Find<TextBox>(view, "TxtBaseNetwork");
        hosts.Text = "100";
        baseNetwork.Text = "10.1.2.0";
        Click(Find<Button>(view, "BtnVlanCompute"));
        TextBox result = Find<TextBox>(view, "TxtResult");
        hosts.Text = "5000";
        baseNetwork.Text = "192.168.0.0";
        UIElement panel = Find<UIElement>(view, "ResultsPanel");
        panel.Visibility = Visibility.Collapsed;

        switchTo("fr");

        Assert.Contains(string.Format(localizer["ToolNetCalcVlanNetwork"], "10.1.2.0", 25), result.Text);
        Assert.Contains(string.Format(localizer["ToolNetCalcVlanRequested"], 100.ToString("N0")), result.Text);
        Assert.Equal(Visibility.Collapsed, panel.Visibility);

        hosts.Text = "no";
        Click(Find<Button>(view, "BtnVlanCompute"));
        switchTo("en");

        Assert.Equal(localizer["ToolNetCalcErrorInvalidHostCount"], Find<TextBlock>(view, "TxtError").Text);

        view.Dispose();
    });

    [Fact]
    public void SubnetCalculator_RewritesTheErrorAndTheTooManyHostsText() => Run((localizer, switchTo) =>
    {
        SubnetCalculatorView view = new();
        view.Initialize(context: null, localizer);
        TextBox input = Find<TextBox>(view, "TxtCidrInput");
        TextBlock total = Find<TextBlock>(view, "TxtTotalHosts");
        input.Text = "2001:db8::/32";

        switchTo("fr");
        Assert.Equal(localizer["ToolSubnetIpv6TooManyHosts"], total.Text);

        input.Text = "10.0.0.0/24";
        string count = total.Text;
        switchTo("en");
        Assert.Equal(count, total.Text);

        input.Text = "nonsense";
        switchTo("fr");
        Assert.Equal(localizer["ToolSubnetErrorInvalidCidr"], Find<TextBlock>(view, "TxtError").Text);
        Assert.Equal("nonsense", input.Text);

        view.Dispose();
    });

    [Fact]
    public void HttpStatusCodes_KeepsTheFilterTheSelectionAndTheScroll() => Run((localizer, switchTo) =>
    {
        HttpStatusCodesView view = new();
        view.Initialize(context: null, localizer);
        TextBox filter = Find<TextBox>(view, "TxtFilter");
        ListView list = Find<ListView>(view, "StatusListView");
        filter.Text = "0";
        view.Measure(new Size(500, 320));
        view.Arrange(new Rect(0, 0, 500, 320));
        view.UpdateLayout();
        list.SelectedItem = list.Items.Cast<object>().Single(item => CodeOf(item) == 404);
        ScrollViewer scroller = Descendant<ScrollViewer>(list);
        scroller.ScrollToVerticalOffset(150);
        view.UpdateLayout();
        double offset = scroller.VerticalOffset;
        Assert.True(offset > 0);
        int listed = list.Items.Count;

        switchTo("fr");
        view.UpdateLayout();

        Assert.Equal("0", filter.Text);
        Assert.Equal(listed, list.Items.Count);
        Assert.Equal(404, CodeOf(list.SelectedItem));
        Assert.Equal(offset, scroller.VerticalOffset);
        Assert.Equal(localizer["ToolHttp404"], Property(list.SelectedItem, "Description"));
        Assert.Equal(localizer["ToolHttpCat4xx"], Property(list.SelectedItem, "Category"));
        Assert.Contains(
            list.Items.Groups.Cast<System.Windows.Data.CollectionViewGroup>(),
            group => Equals(group.Name, localizer["ToolHttpCat4xx"]));

        view.Dispose();
    });

    [Fact]
    public void HostsFileEditor_KeepsTheUnsavedEditsAndRewritesTheProblems() => Run((localizer, switchTo) =>
    {
        HostsFileEditorView view = new();
        view.Initialize(context: null, localizer);

        // A document of the test's own, so that nothing depends on the file of this computer.
        HostsFileDocument document = HostsFileDocument.CreateEmpty();
        HostEntry entry = document.AddEntry();
        entry.IpAddress = "not-an-address";
        entry.Hostname = "host.test";
        Invoke(view, "SetDocument", document);
        DataGrid grid = Find<DataGrid>(view, "HostsGrid");

        // The save button is not clicked: the view's store is the hosts file of this computer.
        Invoke(view, "ShowProblems", document.FindProblems());
        TextBlock error = Find<TextBlock>(view, "ErrorText");
        string english = error.Text;
        List<string?> raised = [];
        ((INotifyPropertyChanged)entry).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        switchTo("fr");

        Assert.NotEqual(english, error.Text);
        Assert.StartsWith(localizer["ToolHostsEditorInvalidRows"], error.Text, StringComparison.Ordinal);
        Assert.Contains(localizer["ToolHostsEditorInvalidIp"], error.Text, StringComparison.Ordinal);
        Assert.Same(document.Entries, grid.ItemsSource);
        Assert.Same(entry, Assert.Single(document.Entries));
        Assert.Equal("not-an-address", entry.IpAddress);
        Assert.True(document.IsDirty);
        Assert.Contains(nameof(HostEntry.EnabledDisplay), raised);
        Assert.Contains(nameof(HostEntry.ProblemDisplay), raised);

        view.Dispose();
    });

    [Fact]
    public void ExternalTool_KeepsTheElevationWarningAndRewritesTheRejection() => Run((localizer, switchTo) =>
    {
        ExternalToolWrapperView view = new();
        view.SetToolInfo(Tool(arguments: "{host}", requiresElevation: true));
        view.Initialize(new ToolContext(TargetHost: "-x"), localizer);
        TextBlock error = Find<TextBlock>(view, "TxtError");
        string english = error.Text;

        switchTo("fr");

        Assert.Equal(localizer["ExtToolElevationWarning"], Find<TextBlock>(view, "TxtStatus").Text);
        Assert.NotEqual(english, error.Text);
        Assert.Contains("{Host}", error.Text, StringComparison.Ordinal);

        view.Dispose();
    });

    [Fact]
    public void ExternalTool_RewritesTheStatusOfARunAndLeavesTheSystemMessage() => Run((localizer, switchTo) =>
    {
        ExternalToolWrapperView view = new();
        view.SetToolInfo(Tool(arguments: string.Empty, requiresElevation: false));
        view.Initialize(context: null, localizer);
        TextBlock status = Find<TextBlock>(view, "TxtStatus");
        TextBlock error = Find<TextBlock>(view, "TxtError");
        Assert.Equal(localizer["ExtToolStatusReady"], status.Text);

        // The run button is not clicked: a test must not be one regression away from a launch.
        // The view is given what a failed run writes: its own status and a message of the system.
        const string system = "The system cannot find the file specified.";
        Func<string> failed = () => localizer["ExtToolStatusError"];
        Invoke(view, "ShowStatusLine", failed);
        ToolAsyncStateController state = Assert.IsType<ToolAsyncStateController>(typeof(ExternalToolWrapperView)
            .GetField("_viewState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(view));
        state.ShowError(system, showEmptyState: false);

        switchTo("fr");

        Assert.Equal(localizer["ExtToolStatusError"], status.Text);
        Assert.Equal(system, error.Text);

        view.Dispose();
    });

    [Fact]
    public void ExternalTool_WritesItsOwnSentencesAgain()
    {
        // The elevated run cannot be driven here: it asks the user for consent.
        string source = SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "ExternalToolWrapperView.xaml.cs");
        string handler = SourceStatements.Method(source, "private void OnLocaleChanged(");
        string run = SourceStatements.Method(source, "private async void OnRunClick(");

        SourceStatements.AssertStatementChain(handler, "if (_ownOutput is not null)", "TxtOutput.Text = _ownOutput.Value;");
        SourceStatements.AssertStatementChain(handler, "if (_errorLine is not null)", "_viewState.RewriteError(_errorLine.Value);");
        SourceStatements.AssertStatementChain(
            run, "try", "if (ownMessageKey is not null)", "_ownOutput = new LocalizedText(");
        SourceStatements.AssertStatementChain(run, "catch (Exception ex)", "ShowStatusLine(");
    }

    [Theory]
    [InlineData("catch (UnauthorizedAccessException)")]
    [InlineData("catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)")]
    [InlineData("catch (IOException)")]
    public void HostsFileEditor_KeepsTheReadFailureForTheNextLanguageChange(string catchClause)
    {
        // A file that cannot be read cannot be set up here: the path is the system's own.
        string load = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "Tools", "HostsFileEditorView.xaml.cs"),
            "private void LoadHostsFile(");

        SourceStatements.AssertStatementChain(load, "else", catchClause, "_error = new LocalizedText(");
    }

    private static ExternalToolInfo Tool(string arguments, bool requiresElevation) => new()
    {
        Id = "TEST",
        Name = "Test",
        ProviderName = "Test",
        ExecutablePath = Path.Combine(Path.GetTempPath(), "heimdall-test-missing", "missing.exe"),
        Arguments = arguments,
        RequiresElevation = requiresElevation,
    };

    private static string LevelOf(ComboBox levels) => Property(levels.SelectedItem, "Level");

    private static int CodeOf(object item) => int.Parse(Property(item, "Code"), System.Globalization.CultureInfo.InvariantCulture);

    private static string Property(object item, string name) =>
        item.GetType().GetProperty(name)!.GetValue(item)!.ToString()!;

    private static void Invoke(object view, string method, params object[] arguments) =>
        view.GetType()
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(candidate => candidate.Name == method
                && candidate.GetParameters().Length == arguments.Length
                && candidate.GetParameters()[^1].ParameterType.IsInstanceOfType(arguments[^1]))
            .Invoke(view, arguments);

    private static T Find<T>(FrameworkElement view, string name)
        where T : class => Assert.IsAssignableFrom<T>(view.FindName(name));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static T Descendant<T>(DependencyObject root)
        where T : DependencyObject => Descendants<T>(root).First();

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// Runs the body on an STA thread with an application, for the views' resources, and a way to
    /// switch the language. The dispatcher is never pumped, which would start the application:
    /// the switch resumes on a queue of its own, so that the views are told on their own thread.
    /// </summary>
    private static void Run(Action<LocalizationManager, Action<string>> body)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            App? application = null;
            try
            {
                LocalizationManager localizer = new();
                localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en").GetAwaiter().GetResult();
                Assert.Null(Application.Current);
                application = new App();
                application.InitializeComponent();
                body(localizer, locale => Switch(localizer, locale));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (application is not null)
                {
                    ResetApplicationSingleton();
                }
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

    private static void Switch(LocalizationManager localizer, string locale)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        using QueueingContext context = new();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            context.RunUntil(localizer.SwitchLocaleAsync(locale));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void ResetApplicationSingleton()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(Application).GetField("_appInstance", flags)!.SetValue(null, null);
        typeof(Application).GetField("_appCreatedInThisAppDomain", flags)!.SetValue(null, false);
        typeof(Application).GetField("_isShuttingDown", flags)!.SetValue(null, false);
        Assert.Null(Application.Current);
    }

    private sealed class QueueingContext : SynchronizationContext, IDisposable
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public void RunUntil(Task task)
        {
            while (!task.IsCompleted)
            {
                Assert.True(_queue.TryTake(out var work, Timeout), "The language switch did not finish.");
                work.Callback(work.State);
            }

            task.GetAwaiter().GetResult();
        }

        public void Dispose() => _queue.Dispose();
    }
}
