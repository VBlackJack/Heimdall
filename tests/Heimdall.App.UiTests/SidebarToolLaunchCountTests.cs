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

using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.ViewModels;

namespace Heimdall.App.UiTests;

/// <summary>
/// One click or one double-click on a leaf of the sidebar Tools list opens its tool once.
/// </summary>
/// <remarks>
/// The tree is a real one and the click handler is the main window's own, run on a window that
/// was never constructed, beside WPF's native item handler. The launch is reproduced as the
/// selection handler does it: nothing on a keyboard selection, otherwise open and drop the
/// selection at once.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class SidebarToolLaunchCountTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    [StaFact]
    public void AClick_OnALeafSelectedWithTheArrowKeys_OpensItOnce() => OnTree(tree =>
    {
        tree.SelectWithTheKeyboard();
        Assert.Equal(0, tree.Launches);

        tree.Click(tree.Leaf, clickCount: 1);

        Assert.Equal(1, tree.Launches);
    });

    [StaFact]
    public void AClick_OnAFocusedLeafThatIsNotSelected_OpensItOnce() => OnTree(tree =>
    {
        Assert.True(tree.Leaf.Focus());
        tree.Leaf.IsSelected = false;
        tree.Launches = 0;

        tree.Click(tree.Leaf, clickCount: 1);

        Assert.Equal(1, tree.Launches);
    });

    [StaFact]
    public void ADoubleClick_OnALeaf_OpensItOnce() => OnTree(tree =>
    {
        tree.Click(tree.Leaf, clickCount: 1);
        tree.Click(tree.Leaf, clickCount: 2);

        Assert.Equal(1, tree.Launches);
    });

    [StaFact]
    public void ADoubleClick_OnACategory_StillTogglesIt() => OnTree(tree =>
    {
        tree.Click(tree.Category, clickCount: 1);
        tree.Click(tree.Category, clickCount: 2);

        Assert.False(tree.Category.IsExpanded);
        Assert.Equal(0, tree.Launches);
    });

    private static void OnTree(Action<ToolTree> test) => WpfTestHost.Invoke(() =>
    {
        ToolTree tree = new();
        try
        {
            test(tree);
        }
        finally
        {
            tree.Window.Close();
        }
    });

    private sealed class ToolTree
    {
        private readonly MainWindow _main;

        public ToolTree()
        {
            SidebarToolItemViewModel item = new()
            {
                Id = "PING",
                Name = "Ping",
                BrushKey = "ToolNetworkBrush",
                Searchable = "ping",
            };
            SidebarToolCategoryViewModel category = new()
            {
                CategoryKey = "network",
                CategoryName = "Network",
                BrushKey = "ToolNetworkBrush",
                Tools = new ObservableCollection<SidebarToolItemViewModel> { item },
            };

            TreeView view = new()
            {
                ItemsSource = new[] { category },
                ItemTemplate = new HierarchicalDataTemplate
                {
                    ItemsSource = new Binding(nameof(SidebarToolCategoryViewModel.Tools)),
                    VisualTree = Label(nameof(SidebarToolCategoryViewModel.CategoryName)),
                    ItemTemplate = new DataTemplate { VisualTree = Label(nameof(SidebarToolItemViewModel.Name)) },
                },
            };

            _main = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            Field("SidebarToolsTreeView").SetValue(_main, view);
            view.PreviewMouseLeftButtonDown += (MouseButtonEventHandler)Delegate.CreateDelegate(
                typeof(MouseButtonEventHandler),
                _main,
                Method("OnSidebarToolsLeftButtonDown"));
            view.SelectedItemChanged += OnSelected;

            Window = new Window
            {
                Content = view,
                Width = 300,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            Window.Show();
            Window.UpdateLayout();
            Category = (TreeViewItem)view.ItemContainerGenerator.ContainerFromItem(category);
            Category.IsExpanded = true;
            Window.UpdateLayout();
            Leaf = (TreeViewItem)Category.ItemContainerGenerator.ContainerFromItem(item);
        }

        public Window Window { get; }

        public TreeViewItem Category { get; }

        public TreeViewItem Leaf { get; }

        public int Launches { get; set; }

        public void SelectWithTheKeyboard()
        {
            SetMostRecentDevice(Keyboard.PrimaryDevice);
            Leaf.IsSelected = true;
            Assert.True(Leaf.Focus(), "the leaf must take the keyboard focus");
        }

        // Raises what the input manager raises for a left press: the preview, then the press
        // itself, which carries the handled flag of the preview.
        public void Click(TreeViewItem row, int clickCount)
        {
            SetMostRecentDevice(Mouse.PrimaryDevice);
            TextBlock target = FirstTextBlock(row);
            MouseButtonEventArgs preview = Press(Mouse.PreviewMouseDownEvent, clickCount);
            target.RaiseEvent(preview);
            MouseButtonEventArgs press = Press(Mouse.MouseDownEvent, clickCount);
            press.Handled = preview.Handled;
            target.RaiseEvent(press);
        }

        private void OnSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is not SidebarToolItemViewModel item
                || (bool)Method("IsSidebarSelectionByKeyboardBrowsing").Invoke(_main, null)!)
            {
                return;
            }

            Launches++;
            Method("ClearSidebarToolSelection").Invoke(_main, [item]);
        }

        private static MouseButtonEventArgs Press(RoutedEvent routedEvent, int clickCount)
        {
            MouseButtonEventArgs args = new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = routedEvent,
            };
            PropertyInfo count = typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!;
            count.GetSetMethod(nonPublic: true)!.Invoke(args, [clickCount]);
            return args;
        }

        private static void SetMostRecentDevice(InputDevice device)
        {
            FieldInfo? field = typeof(InputManager).GetField("_mostRecentInputDevice", Members);
            Assert.NotNull(field);
            field.SetValue(InputManager.Current, device);
            Assert.Same(device, InputManager.Current.MostRecentInputDevice);
        }

        private static FrameworkElementFactory Label(string path)
        {
            FrameworkElementFactory label = new(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new Binding(path));
            return label;
        }

        private static TextBlock FirstTextBlock(DependencyObject root) =>
            FindTextBlock(root) ?? throw new InvalidOperationException("The row has no text.");

        private static TextBlock? FindTextBlock(DependencyObject root)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, index);
                TextBlock? found = child as TextBlock ?? FindTextBlock(child);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static FieldInfo Field(string name) =>
            typeof(MainWindow).GetField(name, Members)
            ?? throw new MissingFieldException(nameof(MainWindow), name);

        private static MethodInfo Method(string name) =>
            typeof(MainWindow).GetMethod(name, Members)
            ?? throw new MissingMethodException(nameof(MainWindow), name);
    }
}
