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

using FluentAssertions;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;
using Fixture = TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests.GitRepositoryFixture;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// A push is reported as done only when the remote branch received the commits, and commits
/// left waiting by a failed push are sent by the next sync.
/// </summary>
public sealed class GitSyncServicePushTests
{
    [Fact]
    public async Task ACommitLeftByAFailedPush_IsSentByTheNextSync()
    {
        using Fixture fixture = Fixture.Create();
        GitSyncTestSupport.SetOrigin(fixture, Path.Combine(fixture.RootPath, "unreachable.git"));
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = Path.Combine(fixture.RootPath, "unreachable.git");
        using (GitSyncService offline = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService()))
        {
            (await offline.ExportAndPushAsync()).Success.Should().BeFalse();
        }

        GitSyncTestSupport.SetOrigin(fixture, fixture.BarePath);
        using GitSyncService service = GitSyncTestSupport.Create(
            GitSyncTestSupport.Settings(fixture),
            GitSyncTestSupport.ExportingSyncService());

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName)
            .Should().Be(GitSyncTestSupport.Tip(fixture.LocalPath, fixture.BranchName));
    }

    [Fact]
    public async Task APushTheServerRefuses_IsAFailureWithItsReason_AtEverySync()
    {
        using Fixture fixture = Fixture.Create();
        using RefusingGitServer server = new(
            fixture.BranchName,
            GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName));
        GitSyncTestSupport.SetOrigin(fixture, server.Url);
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = server.Url;
        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());

        GitOperationResult first = await service.ExportAndPushAsync();
        GitOperationResult second = await service.ExportAndPushAsync();

        first.Success.Should().BeFalse();
        first.ErrorCode.Should().Be(GitSyncErrorCode.PushRejected);
        first.ErrorDetails.Should().Contain(RefusingGitServer.Reason);
        second.Success.Should().BeFalse();
        second.ErrorDetails.Should().Contain(RefusingGitServer.Reason);
    }
}
