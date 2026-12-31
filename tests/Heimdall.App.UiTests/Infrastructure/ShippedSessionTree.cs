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
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Heimdall.App.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.UiTests.Infrastructure;

/// <summary>
/// The whole session tree of the main window - both row templates, the container style and the
/// scrolling settings, read from MainWindow.xaml - given a chosen height and shown in a window.
/// </summary>
/// <remarks>
/// <see cref="SessionTreeHarness"/> takes only the container style and puts its own text in the
/// rows, which is enough for the keyboard. A layout test needs the shipped rows as well, because
/// their height is what the scrolling is computed from.
/// </remarks>
internal sealed class ShippedSessionTree
{
    private const double SidebarWidth = 300;
    private const double WindowWidth = 1200;

    /// <summary>Small enough for any desktop to give it, so every machine shows the same window.</summary>
    private const double WindowHeight = 600;

    /// <summary>
    /// Lines per notch of the wheel: the Windows default. Not read from the machine, which reports
    /// -1 when it scrolls one screen at a time.
    /// </summary>
    private const int LinesPerNotch = 3;

    private const string TreeName = "SessionTreeView";
    private const string EventHandlerPattern = "^On[A-Z]\\w+$";
    private const string ShippedPanelPattern = "<services:VirtualizingTreePanel[^>]*/>";
    private const string AppNamespacePattern = "\"(clr-namespace:Heimdall\\.App[\\w.]*)\"";

    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>What the window sets on its text, which decides the height of a row.</summary>
    private static readonly string[] TextAttributes = ["FontFamily", "TextOptions.TextFormattingMode"];

    private readonly TreeSource _source;

    private ShippedSessionTree(IReadOnlyList<FolderViewModel> folders, double height, bool searching, bool compact)
    {
        LayoutRecordingPanel.Reset();
        LayoutRecordingPanel.ForgetSpentBudget();
        _source = new TreeSource(folders) { ShowSearchContext = searching };
        Window = (Window)XamlReader.Parse(WindowMarkup());
        Window.Width = WindowWidth;
        Window.Height = WindowHeight;
        Window.DataContext = new WindowSource(_source);
        Tree = (SessionTreeView)((Grid)Window.Content).Children[0];
        Tree.Height = height;
        LayoutRecordingPanel.BudgetSpent = () => Tree.Dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            () => Tree.SetCurrentValue(ItemsControl.ItemsSourceProperty, null));
        if (compact)
        {
            SessionTreeDensity.Apply(Tree.Resources, Application.Current.TryFindResource, compact: true);
        }

        try
        {
            Window.Show();
            Tree.UpdateLayout();
            Viewer = FindVisualChild<ScrollViewer>(Tree)
                ?? throw new InvalidOperationException("The session tree has no scroll viewer.");
            Settle();
        }
        catch
        {
            Close();
            throw;
        }
    }

    public SessionTreeView Tree { get; }

    public ScrollViewer Viewer { get; }

    public Window Window { get; }

    /// <summary>Whether a search is active, which gives every session row its second line.</summary>
    public bool Searching
    {
        get => _source.ShowSearchContext;
        set => _source.ShowSearchContext = value;
    }

    /// <summary>
    /// Runs a test on the application thread and closes its window afterwards. The test fails if
    /// any layout of the tree, the first one included, spent the measure budget.
    /// </summary>
    public static Task RunAsync(
        IReadOnlyList<FolderViewModel> folders,
        double height,
        bool searching,
        bool compact,
        Action<ShippedSessionTree> test) =>
        WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            ShippedSessionTree tree = new(folders, height, searching, compact);
            try
            {
                AssertBudgetKept();
                test(tree);
                AssertBudgetKept();
            }
            finally
            {
                tree.Close();
            }
        }).Task;

    /// <summary>One open top folder, holding one open subfolder per size given.</summary>
    /// <param name="sizes">How many sessions each subfolder holds; a negative count closes it.</param>
    public static IReadOnlyList<FolderViewModel> TopFolderWithSubfolders(params int[] sizes)
    {
        FolderViewModel top = new() { Name = "top", FullPath = "top", IsExpanded = true };
        int session = 0;
        for (int folder = 0; folder < sizes.Length; folder++)
        {
            FolderViewModel subfolder = new()
            {
                Name = $"folder-{folder}",
                FullPath = $"top/folder-{folder}",
                IsExpanded = sizes[folder] > 0
            };
            for (int i = 0; i < Math.Abs(sizes[folder]); i++, session++)
            {
                subfolder.Servers.Add(ServerItemViewModel.FromDto(new ServerProfileDto
                {
                    Id = $"session-{session}",
                    DisplayName = $"session-{session}",
                    RemoteServer = "host.example.test"
                }));
            }

            top.SubFolders.Add(subfolder);
        }

        return [top];
    }

    /// <summary>Lets every posted layout run, down to the background measure of the cached rows.</summary>
    public static void Settle() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    /// <summary>Moves the scroll bar straight to an offset, as a drag of its thumb does.</summary>
    public void JumpTo(double offset)
    {
        Viewer.ScrollToVerticalOffset(offset);
        Tree.UpdateLayout();
    }

    /// <summary>Turns the mouse wheel down, one layout per notch.</summary>
    public void WheelDown(int notches)
    {
        for (int notch = 0; notch < notches; notch++)
        {
            for (int line = 0; line < LinesPerNotch; line++)
            {
                Viewer.LineDown();
            }

            Tree.UpdateLayout();
        }
    }

    private static void AssertBudgetKept() =>
        Assert.False(
            LayoutRecordingPanel.BudgetWasSpent,
            $"a layout of the tree did not come to rest in {LayoutRecordingPanel.MeasureBudget} panel measures");

    private void Close()
    {
        LayoutRecordingPanel.BudgetSpent = null;
        Window.Close();
    }

    private static string WindowMarkup()
    {
        XElement window = XDocument.Load(
            Path.Combine(WpfTestHost.RepoRoot, "src", "Heimdall.App", "MainWindow.xaml")).Root!;
        return $"""
            <Window xmlns="{Presentation}" xmlns:x="{Xaml}" x:Name="MainWindowRoot" ShowInTaskbar="False" ShowActivated="False"
                    {string.Join(' ', TextAttributes.Select(name => window.Attribute(name)))}>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="{SidebarWidth}"/>
                        <ColumnDefinition/>
                    </Grid.ColumnDefinitions>
                    {TreeMarkup(window)}
                </Grid>
            </Window>
            """;
    }

    private static string TreeMarkup(XElement window)
    {
        XElement tree = new(window.Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == TreeName));

        // The handlers live in the window's code-behind, which this harness does not load.
        tree.Descendants(Presentation + "EventSetter").Remove();
        foreach (XAttribute attribute in tree.DescendantsAndSelf().Attributes().ToList())
        {
            if (Regex.IsMatch(attribute.Value, EventHandlerPattern))
            {
                attribute.Remove();
            }
        }

        foreach (XAttribute declaration in window.Attributes().Where(a => a.IsNamespaceDeclaration))
        {
            tree.SetAttributeValue(declaration.Name, declaration.Value);
        }

        string markup = Regex.Replace(tree.ToString(), AppNamespacePattern, "\"$1;assembly=Heimdall\"");
        Assert.Matches(ShippedPanelPattern, markup);
        return Regex.Replace(markup, ShippedPanelPattern, RecordingPanelMarkup());
    }

    private static string RecordingPanelMarkup()
    {
        Type panel = typeof(LayoutRecordingPanel);
        return $"<test:{panel.Name} xmlns:test=\"clr-namespace:{panel.Namespace};assembly={panel.Assembly.GetName().Name}\"/>";
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found || (found = FindVisualChild<T>(child)!) is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>What the tree binds to on the window: the part of the main view model it reads.</summary>
    private sealed record WindowSource(TreeSource ServerList, int ThemeRevision = 0);

    /// <summary>What the tree binds to on the session list.</summary>
    private sealed class TreeSource(IReadOnlyList<FolderViewModel> folders) : INotifyPropertyChanged
    {
        private bool _showSearchContext;

        public event PropertyChangedEventHandler? PropertyChanged;

        public IReadOnlyList<FolderViewModel> GroupedServers { get; } = folders;

        public bool ShowSearchContext
        {
            get => _showSearchContext;
            set
            {
                _showSearchContext = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSearchContext)));
            }
        }
    }
}
