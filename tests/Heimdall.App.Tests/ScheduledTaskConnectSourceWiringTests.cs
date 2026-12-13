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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Xunit.Sdk;

namespace Heimdall.App.Tests;

/// <summary>
/// Reads how the task scheduler starts a connection when a scheduled task becomes due.
/// </summary>
/// <remarks>
/// <para><b>Why <c>ConnectCommand.Execute(</c> is forbidden here.</b>
/// <c>ServerListViewModel.ConnectCommand</c> is a cancelable <c>AsyncRelayCommand</c>: invoking
/// <c>Execute</c> while another connection is still in flight cancels the first one. Two
/// scheduled tasks due on the same tick, or a scheduled task firing during a manual connect,
/// therefore aborted the connection already running.</para>
/// <para><b>Why this is read rather than run.</b> <c>OnTaskDueAsync</c> sits behind a live main
/// view-model and connection coordinator; this guard pins that it never goes back to calling
/// <c>ConnectCommand.Execute(</c>.</para>
/// </remarks>
public sealed class ScheduledTaskConnectSourceWiringTests
{
    private const string Member = "private async Task OnTaskDueAsync(ScheduledTaskDto task)";
    private const string ApplyEnabledMember = "internal static bool ApplyEnabled(ScheduledTaskDto task, bool enabled, DateTime now)";
    private const string RecomputeCondition = "if (enabled && (task.NextRun is null || task.NextRun <= now))";
    private const string EnabledAssignment = "task.Enabled = enabled;";
    private const string ForbiddenCall = "ConnectCommand.Execute";
    private const string ScheduledConnectStatement = "_ = RunScheduledConnectAsync(task, server);";
    private const string OldConnectStatement = "_main.ServerList.ConnectCommand.Execute(server);";

    [Fact]
    public void OnTaskDueAsync_DoesNotCallConnectCommandExecute()
        => Assert.DoesNotContain(
            ForbiddenCall,
            Logic(Source()),
            StringComparison.Ordinal);

    [Fact]
    public void OnTaskDueAsync_StartsTheGuardedScheduledConnectAsAStatementOfItsBody()
        => Assert.True(
            ViewSource.IsStatementOfTheMethodBody(Logic(Source()), ScheduledConnectStatement),
            $"OnTaskDueAsync no longer runs '{ScheduledConnectStatement}' as a statement of its body.");

    // ApplyEnabled runs on the UI thread while the scheduler tick reads the same task: NextRun
    // must be settled before Enabled turns true, or a tick sees an enabled task with a stale slot.
    // The DTO is sealed with plain properties, so the order cannot be observed; it is read. Both
    // anchors are statements of the body: the recompute block closes before the next statement at
    // body level starts, so the block standing above the assignment is the order this pins. What
    // the block computes is asserted behaviourally by the ApplyEnabled tests.
    [Fact]
    public void ApplyEnabled_AssignsNextRunBeforeEnabled()
    {
        string body = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(Source()),
            ApplyEnabledMember);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(body, RecomputeCondition),
            "ApplyEnabled no longer recomputes NextRun as a statement of its body.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(body, EnabledAssignment),
            "ApplyEnabled no longer assigns Enabled as a statement of its body.");

        int recomputeIndex = body.IndexOf(RecomputeCondition, StringComparison.Ordinal);
        int enabledIndex = body.IndexOf(EnabledAssignment, StringComparison.Ordinal);
        Assert.True(recomputeIndex < enabledIndex, "ApplyEnabled must compute NextRun before it sets Enabled.");
    }

    // Positive control: putting the old ConnectCommand.Execute call back in OnTaskDueAsync
    // must break the exact same assertion.
    [Fact]
    public void TheGuardRejectsConnectCommandExecuteWhenRestored()
    {
        string mutated = Mutate(ScheduledConnectStatement, OldConnectStatement);

        Assert.Throws<DoesNotContainException>(
            () => Assert.DoesNotContain(ForbiddenCall, Logic(mutated), StringComparison.Ordinal));
    }

    /// <summary>The member still exists, so nothing above can pass by reading an empty body.</summary>
    [Fact]
    public void TheMemberThisFileMeasuresStillExists()
        => Assert.NotEqual(string.Empty, Logic(Source()).Trim());

    private static string Source() => File.ReadAllText(Path.Combine(
        ViewSource.RepoRoot(),
        "src",
        "Heimdall.App",
        "ViewModels",
        "Scheduled",
        "ScheduledTasksViewModel.cs"));

    private static string Logic(string source) =>
        ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), Member);

    private static string Mutate(string original, string replacement)
    {
        string source = Source();
        Assert.True(
            source.Contains(original, StringComparison.Ordinal),
            $"The fragment this control mutates is no longer in the source: {original}");

        return source.Replace(original, replacement, StringComparison.Ordinal);
    }
}
