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

using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The status bar keeps its badges clear of the status message: a long message is trimmed in the
/// space the badges leave, and the badges never slide left over it.
/// </summary>
/// <remarks>
/// The layout is measured on the real markup, loaded into a window that has the base construction
/// only (as <see cref="MainWindowMarkupLoadTests"/> does), and arranged at the narrowest width the
/// window allows. The markup pins that follow read the same file and say which element is the
/// fill column, because a behavioural result that stays right by accident is not a guard.
/// </remarks>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class MainWindowStatusBarLayoutTests
{
    private const string MainWindowComponentUriFormat = "/{0};component/mainwindow.xaml";
    private const string HintName = "Mw_StatusBarShortcutHint";
    private const string StatusTextName = "Mw_StatusBarText";
    private const string BadgesName = "Mw_StatusBarBadges";
    private const string SharingPanelName = "Mw_SharingStatusPanel";
    private const string StatusBindingPath = "StatusText";
    private const int LongStatusLength = 600;
    private const double BarWidth = 800;
    private const double BarHeight = 40;
    private const double BarHorizontalMargin = 8;
    private const double Tolerance = 0.5;

    private static readonly XNamespace s_presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void ALongStatusMessage_IsTrimmed_AndTheBadgesStayRightOfTheTextAndInsideTheBar()
    {
        RunOnStaThread(() =>
        {
            Assert.Null(Application.Current);
            App application = new();
            application.InitializeComponent();
            try
            {
                MainWindow window = WindowWithoutItsServices();
                Application.LoadComponent(window, MainWindowMarkup());

                FrameworkElement hint = Assert.IsAssignableFrom<FrameworkElement>(window.FindName(HintName));
                Border bar = AncestorBorder(hint);
                TextBlock text = LogicalDescendants(bar)
                    .OfType<TextBlock>()
                    .Single(candidate => BindingOperations.GetBinding(candidate, TextBlock.TextProperty)
                        ?.Path.Path == StatusBindingPath);
                FrameworkElement sharing = Assert.IsAssignableFrom<FrameworkElement>(window.FindName(SharingPanelName));
                FrameworkElement badges = Assert.IsAssignableFrom<FrameworkElement>(LogicalTreeHelper.GetParent(sharing));

                text.Text = new string('x', LongStatusLength);
                bar.Measure(new Size(BarWidth, BarHeight));
                bar.Arrange(new Rect(0, 0, BarWidth, BarHeight));

                Assert.True(badges.ActualWidth > 0, "The badges took no width, so nothing was measured.");
                double badgesLeft = badges.TranslatePoint(new Point(0, 0), bar).X;
                double badgesRight = badgesLeft + badges.ActualWidth;
                double textRight = text.TranslatePoint(new Point(text.ActualWidth, 0), bar).X;

                // The hint is arranged at its own width even when its slot is empty, and then clipped to
                // the slot, so what shows is the slot, not the element.
                FrameworkElement hintParent = Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetParent(hint));
                double hintVisibleRight = hintParent.TranslatePoint(
                    new Point(LayoutInformation.GetLayoutSlot(hint).Right, 0),
                    bar).X;

                Assert.True(
                    text.ActualWidth <= LayoutInformation.GetLayoutSlot(text).Width + Tolerance,
                    "The message is wider than the room it was given: it is clipped, not trimmed.");
                Assert.True(
                    textRight <= badgesLeft + Tolerance,
                    $"The message ends at {textRight}, past the left edge of the badges at {badgesLeft}.");
                Assert.True(
                    hintVisibleRight <= badgesLeft + Tolerance,
                    $"The shortcut hint shows up to {hintVisibleRight}, past the left edge of the badges at {badgesLeft}.");
                Assert.True(
                    badgesRight <= BarWidth - BarHorizontalMargin + Tolerance,
                    $"The badges end at {badgesRight}, outside the bar.");
            }
            finally
            {
                ResetApplicationSingleton(application);
            }
        });
    }

    [Fact]
    public void TheMarkup_GivesTheMessageAToolTipAndTrimming_AndTheBadgesAnAutoColumn()
    {
        XDocument markup = XDocument.Load(MainWindowPath());
        XElement text = ViewSource.NamedElement(markup, StatusTextName);
        XElement hint = ViewSource.NamedElement(markup, HintName);
        XElement badges = ViewSource.NamedElement(markup, BadgesName);

        Assert.Equal("{Binding StatusText}", (string?)text.Attribute("ToolTip"));
        Assert.Equal("CharacterEllipsis", (string?)text.Attribute("TextTrimming"));
        Assert.Equal("CharacterEllipsis", (string?)hint.Attribute("TextTrimming"));

        // The tooltip is an attribute: a property element holding a TextBlock would make a second
        // TextBlock bound to the status text, which the status contract refuses.
        Assert.DoesNotContain(text.Elements(), element => element.Name.LocalName == "TextBlock.ToolTip");

        // An empty message gets no tooltip.
        XElement trigger = Assert.Single(text.Descendants(s_presentation + "DataTrigger"));
        Assert.Equal("{Binding StatusText}", (string?)trigger.Attribute("Binding"));
        Assert.Equal(string.Empty, (string?)trigger.Attribute("Value"));
        Assert.Contains(
            trigger.Elements(s_presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "ToolTipService.IsEnabled"
                && (string?)setter.Attribute("Value") == "False");

        // The message and the hint sit in the star column, the badges in the auto column.
        XElement messageColumn = Assert.IsType<XElement>(text.Parent);
        Assert.Equal("DockPanel", messageColumn.Name.LocalName);
        Assert.Equal("0", (string?)messageColumn.Attribute("Grid.Column"));
        Assert.Same(hint.Parent, messageColumn);

        XElement grid = Assert.IsType<XElement>(messageColumn.Parent);
        Assert.Equal("Grid", grid.Name.LocalName);
        Assert.Same(grid, badges.Parent);
        Assert.Equal("1", (string?)badges.Attribute("Grid.Column"));

        XElement[] columns = grid.Element(s_presentation + "Grid.ColumnDefinitions")!
            .Elements(s_presentation + "ColumnDefinition")
            .ToArray();
        Assert.Equal("*,Auto", string.Join(",", columns.Select(column => (string?)column.Attribute("Width"))));
        Assert.Null(badges.Attribute("DockPanel.Dock"));
        Assert.Null(badges.Attribute("HorizontalAlignment"));
    }

    private static Border AncestorBorder(FrameworkElement start)
    {
        DependencyObject? current = LogicalTreeHelper.GetParent(start);
        while (current is not null)
        {
            if (current is Border border)
            {
                return border;
            }

            current = LogicalTreeHelper.GetParent(current);
        }

        throw new InvalidOperationException("The shortcut hint is not inside a Border.");
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject element)
            {
                yield return element;
                foreach (DependencyObject nested in LogicalDescendants(element))
                {
                    yield return nested;
                }
            }
        }
    }

    private static Uri MainWindowMarkup() => new(
        string.Format(
            CultureInfo.InvariantCulture,
            MainWindowComponentUriFormat,
            typeof(MainWindow).Assembly.GetName().Name),
        UriKind.Relative);

    private static string MainWindowPath() => Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml");

    /// <summary>
    /// A <see cref="MainWindow"/> that has run the construction of <see cref="Window"/> and not its
    /// own, which is what loading markup into it needs.
    /// </summary>
    private static MainWindow WindowWithoutItsServices()
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        ConstructorInfo baseConstruction = typeof(Window).GetConstructor(Type.EmptyTypes)
            ?? throw new MissingMethodException(typeof(Window).FullName, ".ctor");
        baseConstruction.Invoke(window, null);
        return window;
    }

    private static void ResetApplicationSingleton(Application application)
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
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure?.Throw();
    }
}
