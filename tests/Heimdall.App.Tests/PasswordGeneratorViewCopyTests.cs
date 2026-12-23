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

using System.Reflection;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Microsoft.Extensions.DependencyInjection;
using Button = System.Windows.Controls.Button;
using ItemsControl = System.Windows.Controls.ItemsControl;

namespace Heimdall.App.Tests;

/// <summary>
/// The copy button of a row copies the password of that row. The view is built with a recording
/// clipboard and a preset store held in memory, so nothing reaches the real ones. Passwords are
/// compared with <see cref="Assert.True(bool, string)"/> so that a failure never prints one.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class PasswordGeneratorViewCopyTests
{
    private const int Rows = 3;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AMaskedRow_CopiesItsOwnPassword(int row)
        => WithBatch((view, vm, clipboard) =>
        {
            vm.MaskBatch = true;
            Layout(view);
            Assert.Single(vm.BatchRows.Distinct(StringComparer.Ordinal));
            Assert.Equal(Rows, vm.GeneratedBatch.Distinct(StringComparer.Ordinal).Count());

            Click(RowButtons(view, "BatchList")[row]);

            AssertCopied(clipboard, vm.GeneratedBatch[row]);
        });

    [Fact]
    public void RowsThatAreTheSameObject_AreStillToldApartByPlace()
        => WithBatch((view, vm, clipboard) =>
        {
            string same = new('x', 8);
            for (int index = 0; index < Rows; index++)
            {
                vm.BatchRows[index] = same;
            }

            Layout(view);
            Click(RowButtons(view, "BatchList")[2]);

            AssertCopied(clipboard, vm.GeneratedBatch[2]);
        });

    [Fact]
    public void AButtonOutsideTheList_CopiesNothing()
        => WithBatch((view, _, clipboard) =>
        {
            MethodInfo? copy = typeof(PasswordGeneratorView)
                .GetMethod("OnBatchCopyRow", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(copy);
            var stray = new Button { Content = "stray" };

            copy.Invoke(view, [stray, new RoutedEventArgs(ButtonBase.ClickEvent)]);

            Assert.Empty(clipboard.Texts);
            Assert.Equal("stray", stray.Content);
        });

    [Fact]
    public void AHistoryRow_CopiesItsOwnPassword_AndNoButtonCarriesAPasswordInItsTag()
        => WithBatch((view, vm, clipboard) =>
        {
            vm.Generate();
            Layout(view);
            Assert.True(vm.PasswordHistory.Count > 1);
            List<Button> buttons = RowButtons(view, "HistoryList");

            Click(buttons[1]);

            AssertCopied(clipboard, vm.PasswordHistory[1]);
            Assert.All(
                buttons.Concat(RowButtons(view, "BatchList")),
                button => Assert.True(button.Tag is null, "a copy button carries a tag"));
        });

    private static void AssertCopied(MaskedCopyTestSupport.RecordingClipboard clipboard, string expected)
    {
        string copied = Assert.Single(clipboard.Texts);
        Assert.True(string.Equals(expected, copied, StringComparison.Ordinal), "another password was copied");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static List<Button> RowButtons(PasswordGeneratorView view, string listName)
    {
        ItemsControl list = Assert.IsType<ItemsControl>(view.FindName(listName));
        var buttons = new List<Button>();
        for (int index = 0; index < list.Items.Count; index++)
        {
            DependencyObject container = list.ItemContainerGenerator.ContainerFromIndex(index);
            Assert.NotNull(container);
            buttons.Add(Assert.Single(Descendants(container).OfType<Button>()));
        }

        return buttons;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new System.Windows.Size(1200, 4000));
        view.Arrange(new Rect(0, 0, 1200, 4000));
        view.UpdateLayout();
    }

    private void WithBatch(
        Action<PasswordGeneratorView, PasswordGeneratorViewModel, MaskedCopyTestSupport.RecordingClipboard> body)
    {
        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            var clipboard = new MaskedCopyTestSupport.RecordingClipboard();
            using ServiceProvider services = new ServiceCollection()
                .AddSingleton<IClipboardService>(clipboard)
                .AddSingleton<IPasswordPresetStorage>(new InMemoryPresetStorage())
                .BuildServiceProvider();
            application.HostServices = services;
            PasswordGeneratorView? view = null;
            try
            {
                view = new PasswordGeneratorView();
                view.Initialize(context: null, localizer: null);
                FieldInfo? field = typeof(PasswordGeneratorView)
                    .GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(field);
                PasswordGeneratorViewModel vm = Assert.IsType<PasswordGeneratorViewModel>(field.GetValue(view));
                vm.BatchCount = Rows;
                Layout(view);
                body(view, vm, clipboard);
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
    }

    /// <summary>
    /// Holds the presets without sealing them: the real file store goes through the process-wide
    /// credential protector, which these tests have no reason to touch.
    /// </summary>
    private sealed class InMemoryPresetStorage : IPasswordPresetStorage
    {
        private PasswordGeneratorStore _store = new();

        public PasswordGeneratorStore Load() => _store;

        public void Save(PasswordGeneratorStore store) => _store = store;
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
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA thread did not finish");
        Assert.Null(exception);
    }
}
