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
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// <see cref="ToolAsyncStateController.RewriteError"/>: a shown error is written again, in the new
/// language, without anything else about the tool changing.
/// </summary>
public sealed class ToolAsyncStateControllerRewriteErrorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShownErrorTakesTheNewText(bool keepResultsVisible)
    {
        RunOnStaThread(() =>
        {
            Fixture fixture = new();
            fixture.Controller.ShowError("old", "status", keepResultsVisible: keepResultsVisible);
            Visibility results = fixture.Results.Visibility;
            Visibility emptyState = fixture.EmptyState.Visibility;

            fixture.Controller.RewriteError("new");

            Assert.Equal("new", fixture.Error.Text);
            Assert.Equal(Visibility.Visible, fixture.Error.Visibility);
            Assert.Equal(results, fixture.Results.Visibility);
            Assert.Equal(emptyState, fixture.EmptyState.Visibility);
            Assert.Equal("status", fixture.Status.Text);
        });
    }

    [Fact]
    public void AHiddenErrorIsLeftAlone()
    {
        RunOnStaThread(() =>
        {
            Fixture fixture = new();
            fixture.Controller.ShowError("old", "status");
            fixture.Controller.ShowResults();
            fixture.Error.Visibility = Visibility.Collapsed;

            fixture.Controller.RewriteError("new");

            Assert.Equal("old", fixture.Error.Text);
            Assert.Equal(Visibility.Collapsed, fixture.Error.Visibility);
            Assert.Equal(Visibility.Visible, fixture.Results.Visibility);
            Assert.Equal(Visibility.Collapsed, fixture.EmptyState.Visibility);
            Assert.Equal("status", fixture.Status.Text);
        });
    }

    /// <summary>
    /// The announcement is queued on the dispatcher and raised only for an element on screen, which
    /// a test without a window cannot have: the body of the method is read instead.
    /// </summary>
    [Fact]
    public void TheRewriteIsNotAnnounced()
    {
        string source = File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Services", "ToolAsyncStateController.cs"));
        string logic = ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), "public void RewriteError(");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, "_errorText.Text = message;"), "RewriteError does not write the error");
        Assert.DoesNotContain("Announce", logic, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteError", logic, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowError", logic, StringComparison.Ordinal);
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

    private sealed class Fixture
    {
        public Fixture()
        {
            Controller = new ToolAsyncStateController(null, null, Error, EmptyState, Results, Status);
        }

        public TextBlock Error { get; } = new();

        public Border EmptyState { get; } = new();

        public Border Results { get; } = new();

        public TextBlock Status { get; } = new();

        public ToolAsyncStateController Controller { get; }
    }
}
