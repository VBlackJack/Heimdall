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
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class CrontabBuilderViewInitializeTests
{
    private const string NextRunFormat = "yyyy-MM-dd HH:mm (ddd)";

    [Fact]
    public void Initialize_WithCronArgument_PreservesManualInputAndExpression()
    {
        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            CrontabBuilderView? view = null;
            try
            {
                view = new CrontabBuilderView();
                view.Initialize(new ToolContext(Argument: "15 3 * * 1-5"), localizer: null);

                TextBox manualInput = Assert.IsType<TextBox>(view.FindName("TxtManualInput"));
                TextBox cronExpression = Assert.IsType<TextBox>(view.FindName("TxtCronExpression"));

                Assert.Equal("15 3 * * 1-5", manualInput.Text);
                Assert.Equal("15 3 * * 1-5", cronExpression.Text);
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
    }

    [Fact]
    public void RestrictedDayOfMonthAndDayOfWeek_MatchesEitherField()
    {
        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            CrontabBuilderView? view = null;
            try
            {
                view = new CrontabBuilderView();
                view.Initialize(context: null, localizer: null);

                TextBox manualInput = Assert.IsType<TextBox>(view.FindName("TxtManualInput"));
                ItemsControl nextRunsList = Assert.IsType<ItemsControl>(view.FindName("NextRunsList"));

                manualInput.Text = "0 9 1,15 * 1";

                IEnumerable<string> rawRuns = Assert.IsAssignableFrom<IEnumerable<string>>(nextRunsList.ItemsSource);
                List<DateTime> runs = rawRuns
                    .Select(r => DateTime.ParseExact(r, NextRunFormat, CultureInfo.InvariantCulture))
                    .ToList();

                Assert.NotEmpty(runs);
                Assert.Contains(runs, dt => dt.DayOfWeek == DayOfWeek.Monday && dt.Day != 1 && dt.Day != 15);
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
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
