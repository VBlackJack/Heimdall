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
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Heimdall.App.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.UiTests.Infrastructure;

/// <summary>
/// A shown session tree, styled as the shipped one and wired to the selection-changed decisions
/// of the main window, with the means to drive it from the keyboard.
/// </summary>
internal sealed class SessionTreeHarness
{
    private const int FourFolderServerCount = 8;
    private const double TreeHeight = 240;
    private const string RowStyleKey = "ShippedSessionRowStyle";
    private const int MaxKeyboardRecoveries = 3;

    /// <summary>
    /// Four root folders of eight sessions, the third one closed: 28 rows, more than two pages.
    /// </summary>
    public static SessionTreeHarness CreateFourFolders() => new(
    [
        CreateFolder("first", isExpanded: true, FourFolderServerCount),
        CreateFolder("middle", isExpanded: true, FourFolderServerCount),
        CreateFolder("closed", isExpanded: false, FourFolderServerCount),
        CreateFolder("last", isExpanded: true, FourFolderServerCount)
    ]);

    /// <summary>A tree over the given root folders.</summary>
    public static SessionTreeHarness Create(IReadOnlyList<FolderViewModel> folders) => new(folders);

    /// <summary>Runs a test on the application thread and closes its window afterwards.</summary>
    public static Task RunAsync(Func<SessionTreeHarness> create, Action<SessionTreeHarness> test) =>
        WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            SessionTreeHarness harness = create();
            try
            {
                test(harness);
            }
            finally
            {
                harness.Window.Close();
            }
        }).Task;

    public static object? FocusedItem() => (Keyboard.FocusedElement as TreeViewItem)?.DataContext;

    public static string Describe(object? item) => item switch
    {
        FolderViewModel folder => "folder " + folder.Name,
        ServerItemViewModel server => "session " + server.DisplayName,
        null => "no row",
        _ => item.ToString() ?? string.Empty
    };

    public static void PumpDispatcher()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private SessionTreeHarness(IReadOnlyList<FolderViewModel> folders)
    {
        Folders = folders;
        Tree = CreateTree(folders);
        Tree.SelectedItemChanged += OnSelectedItemChanged;
        Window = new Window
        {
            Width = 340,
            Height = 280,
            Content = Tree,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None
        };
        Window.Show();
        Window.Activate();
        Tree.UpdateLayout();
    }

    /// <summary>The root folders shown, in order.</summary>
    public IReadOnlyList<FolderViewModel> Folders { get; }

    /// <summary>The first root folder of the four-folder tree.</summary>
    public FolderViewModel First => Folders[0];

    /// <summary>The second root folder of the four-folder tree.</summary>
    public FolderViewModel Middle => Folders[1];

    /// <summary>The third root folder of the four-folder tree, which is closed.</summary>
    public FolderViewModel Closed => Folders[2];

    /// <summary>The last root folder of the four-folder tree.</summary>
    public FolderViewModel Last => Folders[3];

    public HashSet<ServerItemViewModel> Selected { get; } = [];

    public TreeInteractionState State { get; } = new();

    public SessionTreeView Tree { get; }

    public Window Window { get; }

    /// <summary>Every row the tree shows, top to bottom.</summary>
    public IReadOnlyList<object> VisibleRows()
    {
        List<object> rows = [];
        foreach (FolderViewModel folder in Folders)
        {
            AddRows(folder, rows);
        }

        return rows;
    }

    /// <summary>The position of an item among the rows the tree shows, or -1.</summary>
    public int RowIndex(object? item) =>
        VisibleRows().ToList().FindIndex(row => ReferenceEquals(row, item));

    public int FocusedRowIndex() => RowIndex(FocusedItem());

    public TreeViewItem RowOf(object item)
    {
        Assert.True(TreeInteractionState.TryBuildItemPath(Folders, item, out IReadOnlyList<object> path));
        TreeViewItem? row = TreeInteractionState.RealizeTreeViewItemContainer(Tree, path);
        Assert.NotNull(row);
        return row!;
    }

    public void FocusFolder(FolderViewModel folder) => AssertStartingRow(Focus(folder));

    /// <summary>Gives a row the keyboard focus, as a click or an arrow would.</summary>
    public TreeViewItem Focus(object item)
    {
        TreeViewItem row = RowOf(item);
        Keyboard.Focus(row);
        PumpDispatcher();
        int recoveries = RecoverKeyboardFromAnotherProcess();
        Assert.True(
            row.IsKeyboardFocused,
            $"the row must take the keyboard focus; the focus is on {Describe(FocusedItem())}, "
                + $"the keyboard was taken back {recoveries} time(s), "
                + $"and the window {(HasKeyboard() ? "has" : "does not have")} it now");
        return row;
    }

    public void AssertStartingRow(TreeViewItem row)
    {
        RecoverKeyboardFromAnotherProcess();
        Assert.True(row.IsKeyboardFocused, "the starting row must have the keyboard focus");
        Assert.False(row.IsSelected, "the starting row must not carry the native selection flag");
    }

    public void Press(Key key)
    {
        RecoverKeyboardFromAnotherProcess();
        PresentationSource source = PresentationSource.FromVisual(Window)
            ?? throw new InvalidOperationException("The window has no presentation source.");
        KeyEventArgs down = new(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.KeyDownEvent,
        };
        InputManager.Current.ProcessInput(down);
        PumpDispatcher();
        RecoverKeyboardFromAnotherProcess();
    }

    public void AssertFocused(object expected)
    {
        object? actual = FocusedItem();
        Assert.True(
            ReferenceEquals(expected, actual),
            $"focus expected on {Describe(expected)}, was on {Describe(actual)}");
    }

    private bool HasKeyboard() => WindowNative.GetFocus() == new WindowInteropHelper(Window).Handle;

    /// <summary>
    /// Takes the keyboard back when another process took it, as a test process showing a window on
    /// the same desktop does: this thread then sees no focused window at all. A focus on another
    /// window of this thread is left for the test to judge.
    /// </summary>
    /// <returns>How many times the keyboard was taken back.</returns>
    private int RecoverKeyboardFromAnotherProcess()
    {
        int recoveries = 0;
        while (recoveries < MaxKeyboardRecoveries && WindowNative.GetFocus() == IntPtr.Zero)
        {
            // WPF restores the element focused at the loss or, if the focus had already left every
            // row, the last focused row: a drop at that very instant goes unseen in that run.
            WindowNative.SetFocus(new WindowInteropHelper(Window).Handle);
            PumpDispatcher();
            recoveries++;
        }

        return recoveries;
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        bool preserveMultiSelection = State.SuppressSelectedItemSync;
        State.SuppressSelectedItemSync = false;

        if (MainWindow.ShouldClearNativeSelection(preserveMultiSelection, e.NewValue, Selected.Contains)
            && TreeInteractionState.FindTreeViewItemContainer(Tree, e.NewValue) is { } row)
        {
            MainWindow.ClearNativeSelection(row, e.NewValue);
        }

        if (!preserveMultiSelection && e.NewValue is ServerItemViewModel server)
        {
            Selected.Clear();
            Selected.Add(server);
        }
    }

    /// <summary>Builds a folder holding <paramref name="serverCount"/> sessions.</summary>
    public static FolderViewModel CreateFolder(string name, bool isExpanded, int serverCount)
    {
        FolderViewModel folder = new() { Name = name, FullPath = name, IsExpanded = isExpanded };
        for (int index = 0; index < serverCount; index++)
        {
            folder.Servers.Add(ServerItemViewModel.FromDto(new ServerProfileDto
            {
                Id = $"{name}-{index}",
                DisplayName = $"{name} {index}",
                RemoteServer = $"{name}-{index}.example.test"
            }));
        }

        return folder;
    }

    private static FrameworkElementFactory CreateHeader(string textPath, double height)
    {
        FrameworkElementFactory header = new(typeof(TextBlock));
        header.SetBinding(TextBlock.TextProperty, new Binding(textPath));
        header.SetValue(FrameworkElement.HeightProperty, height);
        return header;
    }

    private static SessionTreeView CreateTree(IEnumerable<FolderViewModel> roots)
    {
        ResourceDictionary theme = Assert.IsType<ResourceDictionary>(Application.LoadComponent(
            new Uri("/Heimdall;component/Themes/CommonControls.xaml", UriKind.Relative)));
        SessionTreeView tree = new()
        {
            Width = 320,
            Height = TreeHeight,
            ItemsSource = roots,
            Padding = new Thickness(8, 4, 0, 0),
            Style = Assert.IsType<Style>(theme["ThemedTreeViewStyle"]),
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingTreePanel)))
        };
        tree.Resources.MergedDictionaries.Add(theme);
        ScrollViewer.SetCanContentScroll(tree, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(tree, true);
        VirtualizingPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);

        // The minimum heights the shipped folder and session row templates of MainWindow.xaml
        // take from the theme, made fixed: a header sized by its text has a fractional height, and
        // WPF's exact page comparison can then leave the last row out by a rounding error.
        tree.Resources.Add(
            new DataTemplateKey(typeof(FolderViewModel)),
            new HierarchicalDataTemplate(typeof(FolderViewModel))
            {
                ItemsSource = new Binding(nameof(FolderViewModel.Children)),
                VisualTree = CreateHeader(
                    nameof(FolderViewModel.Name), (double)theme["SessionTreeFolderRowMinHeight"])
            });
        tree.Resources.Add(
            new DataTemplateKey(typeof(ServerItemViewModel)),
            new DataTemplate(typeof(ServerItemViewModel))
            {
                VisualTree = CreateHeader(
                    nameof(ServerItemViewModel.DisplayName), (double)theme["SessionTreeServerRowMinHeight"])
            });
        tree.ItemContainerStyle = LoadShippedRowStyle();
        return tree;
    }

    private static void AddRows(FolderViewModel folder, List<object> rows)
    {
        rows.Add(folder);
        if (!folder.IsExpanded)
        {
            return;
        }

        foreach (FolderViewModel child in folder.SubFolders)
        {
            AddRows(child, rows);
        }

        rows.AddRange(folder.Servers);
    }

    /// <summary>
    /// The row container style of the shipped session tree, parsed from the main window without
    /// its event handler, which needs the window's code-behind. Page navigation measures the rows,
    /// so a stand-in template would not prove where the shipped one lands.
    /// </summary>
    private static Style LoadShippedRowStyle()
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument view = XDocument.Load(Path.Combine(
            WpfTestHost.RepoRoot, "src", "Heimdall.App", "MainWindow.xaml"));
        XElement tree = Assert.Single(
            view.Descendants(),
            candidate => (string?)candidate.Attribute(xaml + "Name") == "SessionTreeView");
        XElement style = new(Assert.Single(
            tree.Elements(presentation + "TreeView.ItemContainerStyle").Elements(presentation + "Style")));
        style.Elements(presentation + "EventSetter").Remove();
        style.SetAttributeValue(xaml + "Key", RowStyleKey);

        XElement dictionary = new(
            presentation + "ResourceDictionary",
            view.Root!.Attributes().Where(attribute => attribute.IsNamespaceDeclaration),
            new XElement(
                presentation + "ResourceDictionary.MergedDictionaries",
                new XElement(
                    presentation + "ResourceDictionary",
                    new XAttribute("Source", "pack://application:,,,/Heimdall;component/Themes/CommonControls.xaml"))),
            style);
        string markup = Regex.Replace(
            dictionary.ToString(),
            "\"(clr-namespace:Heimdall\\.App[\\w.]*)\"",
            "\"$1;assembly=Heimdall\"");
        ResourceDictionary resources = Assert.IsType<ResourceDictionary>(XamlReader.Parse(markup));
        return Assert.IsType<Style>(resources[RowStyleKey]);
    }
}
