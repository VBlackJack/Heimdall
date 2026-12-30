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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;

using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;

namespace Heimdall.App.UiTests;

/// <summary>
/// The notes tree paints the hovered row from its own item template, which is loaded here from
/// the shipped markup: the view itself needs the application's services to be built.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class NotesTreeHoverTests
{
    private const double OffScreenPosition = -10_000;
    private const string TemplateKey = "NotesRow";

    [Fact]
    public Task HoveringANote_PaintsItsRowAndNotTheFolderAboveIt() => OnUiThread((folderRow, noteRow, hover) =>
    {
        SessionTreeThemedStyleTests.PutPointerOver(Chrome(noteRow));
        noteRow.UpdateLayout();

        Assert.Same(hover, Chrome(noteRow).Background);
        Assert.NotSame(hover, Chrome(folderRow).Background);
    });

    [Fact]
    public Task HoveringAFolder_PaintsTheFolderRow() => OnUiThread((folderRow, noteRow, hover) =>
    {
        SessionTreeThemedStyleTests.PutPointerOver(Chrome(folderRow));
        folderRow.UpdateLayout();

        Assert.Same(hover, Chrome(folderRow).Background);
        Assert.NotSame(hover, Chrome(noteRow).Background);
    });

    /// <summary>The margin around the content belongs to the row too.</summary>
    [Fact]
    public Task HoveringTheRowOutsideItsContent_StillPaintsTheRow() => OnUiThread((folderRow, noteRow, hover) =>
    {
        SessionTreeThemedStyleTests.PutPointerOver(
            Assert.IsType<Border>(noteRow.Template.FindName("SelectionBorder", noteRow)));
        noteRow.UpdateLayout();

        Assert.Same(hover, Chrome(noteRow).Background);
    });

    private static Border Chrome(TreeViewItem row)
    {
        ContentPresenter header = Assert.IsType<ContentPresenter>(row.Template.FindName("HeaderHost", row));
        return Assert.IsType<Border>(header.ContentTemplate.FindName("ItemChrome", header));
    }

    private static Task OnUiThread(Action<TreeViewItem, TreeViewItem, Brush> assert) =>
        WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            ResourceDictionary theme = Assert.IsType<ResourceDictionary>(Application.LoadComponent(
                new Uri("/Heimdall;component/Themes/CommonControls.xaml", UriKind.Relative)));
            NoteTreeNode folder = new() { Name = "Folder" };
            NoteTreeNode note = new() { Name = "Note", FilePath = "note.md" };
            folder.Children.Add(note);
            TreeView tree = new()
            {
                ItemTemplate = LoadRowTemplate(),
                ItemsSource = new[] { folder },
                ItemContainerStyle = new Style(
                    typeof(TreeViewItem),
                    Assert.IsType<Style>(theme["ThemedTreeViewItemStyle"]))
                {
                    Setters = { new Setter(TreeViewItem.IsExpandedProperty, true) },
                },
            };
            tree.Resources.MergedDictionaries.Add(theme);
            Brush hover = new SolidColorBrush(Colors.Magenta);
            tree.Resources["SurfaceBrush"] = hover;
            Window window = new()
            {
                Content = tree,
                Width = 340,
                Height = 280,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = OffScreenPosition,
                Top = OffScreenPosition,
                WindowStyle = WindowStyle.None,
            };
            window.Show();
            try
            {
                tree.UpdateLayout();
                TreeViewItem folderRow = Assert.IsType<TreeViewItem>(
                    tree.ItemContainerGenerator.ContainerFromItem(folder));
                TreeViewItem noteRow = Assert.IsType<TreeViewItem>(
                    folderRow.ItemContainerGenerator.ContainerFromItem(note));

                assert(folderRow, noteRow, hover);
            }
            finally
            {
                window.Close();
            }
        }).Task;

    /// <summary>
    /// The item template of the shipped view, parsed with the one view resource it names.
    /// </summary>
    private static HierarchicalDataTemplate LoadRowTemplate()
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument view = XDocument.Load(Path.Combine(
            WpfTestHost.RepoRoot, "src", "Heimdall.App", "Views", "Tools", "NotesToolView.xaml"));
        XElement tree = Assert.Single(
            view.Descendants(presentation + "TreeView"),
            candidate => (string?)candidate.Attribute(xaml + "Name") == "NotesTreeView");
        XElement template = new(Assert.Single(tree.Descendants(presentation + "HierarchicalDataTemplate")));
        template.SetAttributeValue(xaml + "Key", TemplateKey);
        XElement metaStyle = Assert.Single(
            view.Descendants(presentation + "Style"),
            candidate => (string?)candidate.Attribute(xaml + "Key") == "NotesMetaLineTextStyle");

        XElement dictionary = new(
            presentation + "ResourceDictionary",
            view.Root!.Attributes().Where(attribute => attribute.IsNamespaceDeclaration),
            new XElement(metaStyle),
            template);
        ResourceDictionary resources = Assert.IsType<ResourceDictionary>(XamlReader.Parse(dictionary.ToString()));
        return Assert.IsType<HierarchicalDataTemplate>(resources[TemplateKey]);
    }
}
