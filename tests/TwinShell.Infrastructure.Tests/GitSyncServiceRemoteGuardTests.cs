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
using FluentAssertions;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using TwinShell.Core.Constants;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;
using Fixture = TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests.GitRepositoryFixture;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// A sync only talks to the repository and branch the settings name, and never sends the access
/// token over clear HTTP.
/// </summary>
public sealed class GitSyncServiceRemoteGuardTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullSync_AfterTheUrlOrBranchChanged_IsRefused_AndNothingIsSent(bool changeUrl)
    {
        using Fixture fixture = Fixture.Create();
        string otherRemote = Path.Combine(fixture.RootPath, "other.git");
        Repository.Init(otherRemote, isBare: true);
        string tip = GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName);
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        if (changeUrl)
        {
            settings.GitRemoteUrl = otherRemote;
        }
        else
        {
            settings.GitBranch = "team-library";
        }

        bool touched = false;
        GitSyncServiceCancellationTests.ControllableSyncService syncService = GitSyncTestSupport.ExportingSyncService();
        syncService.ImportHandler = (string _, CancellationToken _) =>
        {
            touched = true;
            return Task.FromResult(new SyncImportResult { Success = true });
        };
        using GitSyncService service = GitSyncTestSupport.Create(settings, syncService);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(GitSyncErrorCode.InvalidConfiguration);
        result.ErrorDetails.Should().Contain(fixture.LocalPath).And.Contain(fixture.BarePath).And.Contain(fixture.BranchName);
        touched.Should().BeFalse();
        GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName).Should().Be(tip);
        (await service.ExportAndPushAsync()).ErrorCode.Should().Be(GitSyncErrorCode.InvalidConfiguration);
        GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName).Should().Be(tip);
    }

    [Fact]
    public async Task FullSync_WithSpacesAroundTheSameUrlAndBranch_IsNotRefused()
    {
        using Fixture fixture = Fixture.Create();
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = " " + fixture.BarePath + " ";
        settings.GitBranch = " " + fixture.BranchName + " ";
        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeTrue(result.ErrorDetails);
        GitSyncTestSupport.Tip(fixture.BarePath, fixture.BranchName)
            .Should().Be(GitSyncTestSupport.Tip(fixture.LocalPath, fixture.BranchName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASync_WithATokenAndAClearHttpOrigin_IsRefused_BeforeAnyRequest(bool push)
    {
        using Fixture fixture = Fixture.Create();
        using RefusingGitServer server = new(fixture.BranchName, new string('1', 40));
        GitSyncTestSupport.SetOrigin(fixture, server.Url);
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = server.Url;
        settings.GitAccessToken = "not-a-real-token";
        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());

        GitOperationResult result = push ? await service.ExportAndPushAsync() : await service.PullAndImportAsync();

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(GitSyncErrorCode.InvalidConfiguration);
        result.Message.Should().Be(MessageKeys.GitSyncResultInvalidRemoteUrl);
        server.Requests.Should().Be(0);
    }

    [Fact]
    public void TheCredentialHandler_WithholdsTheTokenFromAClearHttpUrl()
    {
        UserSettings settings = new() { GitAccessToken = "not-a-real-token" };
        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());
        CredentialsHandler handler = (CredentialsHandler)typeof(GitSyncService)
            .GetMethod("GetCredentialsHandler", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, null)!;

        handler("http://git.example.invalid/library.git", null, SupportedCredentialTypes.UsernamePassword)
            .Should().BeOfType<DefaultCredentials>();
        handler("https://git.example.invalid/library.git", null, SupportedCredentialTypes.UsernamePassword)
            .Should().BeOfType<UsernamePasswordCredentials>();
    }
}
