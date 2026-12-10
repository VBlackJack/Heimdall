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
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;
using Fixture = TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests.GitRepositoryFixture;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// Pins what the Git sync writes to the application log when the import or the export reports
/// errors: a count, never the error texts.
/// </summary>
/// <remarks>
/// The error texts of an import or an export come from the importer, the exporter and Git. They can
/// hold a remote URL with a user name and a password in it. The service returns them to the caller,
/// which shows them to the user, but the log keeps only how many there were. Driven against a real
/// repository, with an importer and an exporter that report such a text.
/// </remarks>
public sealed class GitSyncServiceLogTextTests
{
    private const string UserName = "alice-account";

    private const string Password = "s3cr3t-token";

    private const string ConflictedFile = "README.md";

    private static readonly string ErrorText =
        $"fetch from https://{UserName}:{Password}@git.example.invalid/team/library.git failed";

    [Fact]
    public async Task PullAndImport_WhenTheImportReportsErrors_LogsTheirCountAndNotTheirText()
    {
        using Fixture fixture = Fixture.Create();
        CapturingLogger<GitSyncService> logger = new();
        GitSyncServiceCancellationTests.ControllableSyncService syncService = new()
        {
            ImportHandler = (string _, CancellationToken _) => Task.FromResult(
                new SyncImportResult { Success = false, Errors = { ErrorText } }),
        };
        using GitSyncService service = CreateService(fixture, logger, syncService);

        GitOperationResult result = await service.PullAndImportAsync();

        result.Success.Should().BeFalse();
        result.ErrorDetails.Should().Contain(UserName, "the caller still gets the text to show");
        logger.Lines.Should().Contain(line => line.Contains("import failed", StringComparison.Ordinal));
        logger.Lines.Should().Contain(line => line.Contains("1 error(s)", StringComparison.Ordinal));
        AssertNoCredentialInTheLog(logger);
    }

    [Fact]
    public async Task ExportAndPush_WhenTheExportReportsErrors_LogsTheirCountAndNotTheirText()
    {
        using Fixture fixture = Fixture.Create();
        CapturingLogger<GitSyncService> logger = new();
        GitSyncServiceCancellationTests.ControllableSyncService syncService = new()
        {
            ExportHandler = (string _, CancellationToken _) => Task.FromResult(
                new SyncExportResult { Success = false, Errors = { ErrorText } }),
        };
        using GitSyncService service = CreateService(fixture, logger, syncService);

        GitOperationResult result = await service.ExportAndPushAsync("export with errors");

        result.Success.Should().BeFalse();
        logger.Lines.Should().Contain(line => line.Contains("1 error(s)", StringComparison.Ordinal));
        AssertNoCredentialInTheLog(logger);
    }

    [Fact]
    public async Task TestConnection_WithAUrlThatCarriesAUserName_LogsNeitherTheUserNameNorThePassword()
    {
        using Fixture fixture = Fixture.Create();
        CapturingLogger<GitSyncService> logger = new();
        using GitSyncService service = CreateService(
            fixture,
            logger,
            new GitSyncServiceCancellationTests.ControllableSyncService());

        GitOperationResult result = await service.TestConnectionAsync(
            $"https://{UserName}:{Password}@127.0.0.1:1/team/library.git",
            null);

        result.Success.Should().BeFalse();
        logger.Lines.Should().NotBeEmpty();
        AssertNoCredentialInTheLog(logger);
        logger.Lines.Should().NotContain(line => line.Contains("127.0.0.1", StringComparison.Ordinal), "the remote host is not logged");
        logger.Lines.Should().NotContain(line => line.Contains("library.git", StringComparison.Ordinal), "the remote path is not logged");
    }

    [Fact]
    public async Task PullAndImport_WhenTheMergeConflicts_LogsTheCountAndNotTheFileNames()
    {
        using Fixture fixture = Fixture.Create();
        CreateDivergentHistory(fixture);
        CapturingLogger<GitSyncService> logger = new();
        GitSyncServiceCancellationTests.ControllableSyncService syncService = new()
        {
            ImportHandler = (string _, CancellationToken _) => Task.FromResult(new SyncImportResult { Success = true }),
            ExportHandler = (string _, CancellationToken _) => Task.FromResult(new SyncExportResult { Success = true }),
        };
        using GitSyncService service = CreateService(fixture, logger, syncService);

        GitOperationResult result = await service.PullAndImportAsync();

        result.ConflictedFiles.Should().Contain(ConflictedFile, "the caller still gets the names");
        logger.Lines.Should().Contain(line => line.Contains("Merge conflicts detected in 1 files", StringComparison.Ordinal));
        logger.Lines.Should().NotContain(line => line.Contains(ConflictedFile, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FullSync_WhenThePullFails_LogsTheErrorCodeAndNotTheResultMessage()
    {
        using Fixture fixture = Fixture.Create();
        CapturingLogger<GitSyncService> logger = new();
        GitSyncServiceCancellationTests.ControllableSyncService syncService = new()
        {
            ImportHandler = (string _, CancellationToken _) => Task.FromResult(new SyncImportResult { Success = false }),
        };
        using GitSyncService service = CreateService(fixture, logger, syncService);

        GitOperationResult result = await service.FullSyncAsync();

        result.Success.Should().BeFalse();
        result.Message.Should().NotBeNullOrEmpty();
        logger.Lines.Should().Contain(line => line.Contains("Full sync aborted - pull failed with error code", StringComparison.Ordinal));
        logger.Lines.Should().NotContain(line => line.Contains(result.Message!, StringComparison.Ordinal));
    }

    private static void CreateDivergentHistory(Fixture fixture)
    {
        string otherPath = Path.Combine(fixture.RootPath, "teammate");
        Repository.Clone(fixture.BarePath, otherPath, new CloneOptions { BranchName = fixture.BranchName });
        using (Repository teammate = new(otherPath))
        {
            File.WriteAllText(Path.Combine(otherPath, ConflictedFile), "remote side");
            Commands.Stage(teammate, ConflictedFile);
            teammate.Commit("Teammate edit", TestSignature(), TestSignature());
            teammate.Network.Push(teammate.Network.Remotes["origin"], "refs/heads/" + fixture.BranchName, new PushOptions());
        }

        using Repository local = new(fixture.LocalPath);
        File.WriteAllText(Path.Combine(fixture.LocalPath, ConflictedFile), "local side");
        Commands.Stage(local, ConflictedFile);
        local.Commit("Local edit", TestSignature(), TestSignature());
    }

    private static Signature TestSignature()
        => new("TwinShell Tests", "twinshell-tests@example.local", DateTimeOffset.UtcNow);

    private static void AssertNoCredentialInTheLog(CapturingLogger<GitSyncService> logger)
    {
        foreach (string line in logger.Lines)
        {
            line.Should().NotContain(UserName);
            line.Should().NotContain(Password);
        }
    }

    private static GitSyncService CreateService(
        Fixture fixture,
        ILogger<GitSyncService> logger,
        GitSyncServiceCancellationTests.ControllableSyncService syncService)
    {
        UserSettings settings = new()
        {
            GitRepositoryPath = fixture.LocalPath,
            GitRemoteUrl = fixture.BarePath,
            GitBranch = fixture.BranchName,
            GitUserName = "TwinShell Tests",
            GitUserEmail = "twinshell-tests@example.local",
            GitAutoPush = false,
        };

        return new GitSyncService(
            new GitSyncServiceCancellationTests.FakeSettingsService(settings),
            logger,
            new GitSyncServiceCancellationTests.FakeLocalizationService(),
            new GitSyncServiceCancellationTests.SingleServiceScopeFactory(syncService));
    }

    /// <summary>
    /// Keeps each formatted message. The exception of an overload that takes one is not part of the
    /// line: the application sink reduces it to its type and codes before it writes it.
    /// </summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string line = formatter(state, null);
            lock (_lines)
            {
                _lines.Add(line);
            }
        }
    }
}
