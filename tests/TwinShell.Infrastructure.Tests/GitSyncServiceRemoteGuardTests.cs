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
using System.Text.Json;
using FluentAssertions;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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

    /// <summary>
    /// A settings export takes the user part out of an https address: the clone made with it
    /// still belongs to the same repository. Any other difference, and any difference in an
    /// http or SSH address, still names another one. A password or a new user name written in
    /// the configured address is not ignored: the clone would go on using the former one.
    /// </summary>
    [Theory]
    [InlineData("https://org@git.example.invalid/o/r.git", "https://git.example.invalid/o/r.git", true)]
    [InlineData("https://git.example.invalid/o/r.git", "https://org@git.example.invalid/o/r.git", false)]
    [InlineData("http://org@git.example.invalid/o/r.git", "http://git.example.invalid/o/r.git", false)]
    [InlineData("https://user:old@git.example.invalid/o/r.git", "https://git.example.invalid/o/r.git", true)]
    [InlineData("https://user:old@git.example.invalid/o/r.git", "https://user@git.example.invalid/o/r.git", true)]
    [InlineData("https://user:old@git.example.invalid/o/r.git", "https://user:new@git.example.invalid/o/r.git", false)]
    [InlineData("https://git.example.invalid/o/r.git", "https://user:new@git.example.invalid/o/r.git", false)]
    [InlineData("https://old-token@git.example.invalid/o/r.git", "https://new-token@git.example.invalid/o/r.git", false)]
    [InlineData("https://org@git.example.invalid/o/r.git", "https://other.example.invalid/o/r.git", false)]
    [InlineData("https://org@git.example.invalid/o/r.git", "https://git.example.invalid:8443/o/r.git", false)]
    [InlineData("https://org@git.example.invalid/o/r.git", "https://git.example.invalid/o/R.git", false)]
    [InlineData("https://org@git.example.invalid/o/r.git", "http://git.example.invalid/o/r.git", false)]
    [InlineData("ssh://git@git.example.invalid/o/r.git", "ssh://git.example.invalid/o/r.git", false)]
    [InlineData("git@git.example.invalid:o/r.git", "other@git.example.invalid:o/r.git", false)]
    [InlineData("https://host.example/r.git", "https://host.example/r.git", true)]
    [InlineData("https://host.example/r.git", "https://user@host.example/r.git", false)]
    [InlineData("https://host.example/r.git?a=1", "https://host.example/r.git?a=2", false)]
    [InlineData("http://user:tok@host.example/r.git", "http://host.example/r.git", false)]
    [InlineData("http://user:tok@host.example/r.git", "http://user@host.example/r.git", false)]
    [InlineData("http://user:tok@host.example/r.git", "http://user:tok@host.example/r.git", true)]
    [InlineData("ssh://git@host.example/r.git", "ssh://git@host.example/r.git", true)]
    public void TheCloneAddress_MayDifferByTheUserPartOfAnHttpAddressOnly(string origin, string configured, bool same)
    {
        using Fixture fixture = Fixture.Create();
        GitSyncTestSupport.SetOrigin(fixture, origin);
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = configured;
        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());
        object? refusal = typeof(GitSyncService)
            .GetMethod("CheckManagedClone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [fixture.LocalPath]);

        (refusal is null).Should().Be(same);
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

    /// <summary>The message asks to enter the address again: what it shows has to be typeable.</summary>
    [Theory]
    [InlineData("git@git.example.invalid:org/library.git", "git@git.example.invalid:org/library.git", false)]
    [InlineData("ssh://git@git.example.invalid/org/library.git", "ssh://git@git.example.invalid/org/library.git", false)]
    [InlineData("ssh://git:not-a-real-secret@git.example.invalid:2222/o/r.git", "ssh://git@git.example.invalid:2222/o/r.git", true)]
    [InlineData("https://not-a-real-token@git.example.invalid/o/r.git", "https://git.example.invalid/o/r.git", true)]
    [InlineData("https://not-a-real-org@git.example.invalid/o/r.git", "https://git.example.invalid/o/r.git", true)]
    public async Task ARefusedClone_IsNamedByAnAddressThatCanBeTypedBack(string origin, string shown, bool removed)
    {
        using Fixture fixture = Fixture.Create();
        GitSyncTestSupport.SetOrigin(fixture, origin);
        using GitSyncService service = GitSyncTestSupport.Create(
            GitSyncTestSupport.Settings(fixture),
            GitSyncTestSupport.ExportingSyncService());

        GitOperationResult result = await service.ExportAndPushAsync();

        result.ErrorCode.Should().Be(GitSyncErrorCode.InvalidConfiguration);
        result.ErrorDetails!.Split(GitSyncTestSupport.ArgumentSeparator).Should().Contain(shown);
        result.ErrorDetails.Should().NotContain("not-a-real");
        result.ErrorDetails.Contains(MessageKeys.GitSyncResultRepositoryMismatchAddressCut, StringComparison.Ordinal)
            .Should().Be(removed);
    }

    /// <summary>What was cut may be a bare user name, as in an "https://org@host" address.</summary>
    [Theory]
    [InlineData("en", "user name")]
    [InlineData("fr", "nom d'utilisateur")]
    [InlineData("es", "nombre de usuario")]
    public void TheNoteOnACutAddress_AlsoNamesAUserName(string language, string userName)
        => LocaleText(language, MessageKeys.GitSyncResultRepositoryMismatchAddressCut)
            .Should().Contain(userName);

    /// <summary>The library only goes to the other repository when the push setting is on.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheMismatchMessage_TiesTheSendingToThePushSetting(string language)
        => LocaleText(language, MessageKeys.GitSyncResultRepositoryMismatchDetails)
            .Should().Contain(LocaleText(language, "SettingsCmdLibSyncAutoPush"));

    private static string LocaleText(string language, string key)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Heimdall.slnx")))
        {
            root = root.Parent;
        }

        root.Should().NotBeNull();
        string json = File.ReadAllText(Path.Combine(root!.FullName, "locales", language + ".json"));
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(key).GetString()!;
    }

    [Fact]
    public async Task TheSyncHistory_DoesNotKeepTheUserNameOfTheShownAddress()
    {
        using Fixture fixture = Fixture.Create();
        GitSyncTestSupport.SetOrigin(fixture, "someone@git.example.invalid:org/library.git");
        RecordingHistory history = new();
        using GitSyncService service = new(
            new GitSyncServiceCancellationTests.FakeSettingsService(GitSyncTestSupport.Settings(fixture)),
            NullLogger<GitSyncService>.Instance,
            new GitSyncTestSupport.EchoLocalization(),
            history);

        await service.ExportAndPushAsync();
        await service.PullAndImportAsync();

        history.Entries.Should().HaveCount(2);
        history.Entries.Should().OnlyContain(entry =>
            entry.ErrorDetails!.Contains("git.example.invalid:org/library.git", StringComparison.Ordinal)
            && !entry.ErrorDetails.Contains("someone", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATokenOverClearHttp_IsExplainedByALocalizedText(bool firstClone)
    {
        using Fixture fixture = Fixture.Create();
        const string Url = "http://git.example.invalid/library.git";
        UserSettings settings = GitSyncTestSupport.Settings(fixture);
        settings.GitRemoteUrl = Url;
        settings.GitAccessToken = "not-a-real-token";
        if (firstClone)
        {
            settings.GitRepositoryPath = Path.Combine(fixture.RootPath, "first-clone");
        }
        else
        {
            GitSyncTestSupport.SetOrigin(fixture, Url);
        }

        using GitSyncService service = GitSyncTestSupport.Create(settings, GitSyncTestSupport.ExportingSyncService());

        GitOperationResult result = firstClone
            ? await service.InitializeRepositoryAsync()
            : await service.PullAndImportAsync();

        result.ErrorDetails.Should().Be(MessageKeys.GitSyncResultClearHttpDetails);
    }

    private sealed class RecordingHistory
        : ISyncHistoryRepository, IServiceScopeFactory, IServiceScope, IServiceProvider
    {
        internal List<SyncHistoryEntry> Entries { get; } = [];

        public IServiceScope CreateScope() => this;

        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType)
            => serviceType == typeof(ISyncHistoryRepository) ? this : null;

        public void Dispose()
        {
        }

        public Task AddAsync(SyncHistoryEntry entry)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<IEnumerable<SyncHistoryEntry>> GetRecentAsync(int count = 50)
            => Task.FromResult<IEnumerable<SyncHistoryEntry>>(Entries);

        public Task<IEnumerable<SyncHistoryEntry>> GetByOperationTypeAsync(string operationType, int count = 50)
            => GetRecentAsync(count);

        public Task<IEnumerable<SyncHistoryEntry>> GetByDateRangeAsync(DateTime startDate, DateTime endDate)
            => GetRecentAsync();

        public Task<SyncHistoryEntry?> GetLastSuccessfulAsync() => Task.FromResult<SyncHistoryEntry?>(null);

        public Task<int> DeleteOldEntriesAsync(DateTime olderThan) => Task.FromResult(0);

        public Task<int> DeleteBeyondNewestPerRemoteAsync(int keepPerRemote) => Task.FromResult(0);

        public Task<int> GetCountAsync() => Task.FromResult(Entries.Count);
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
