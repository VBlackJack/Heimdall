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
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Enums;
using TwinShell.Core.Interfaces;
using TwinShell.Persistence;
using TwinShell.Persistence.Configurations;
using TwinShell.Persistence.Repositories;
using TwinShell.Persistence.Seeding;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TwinShellSeedDirectoryCollection
{
    public const string Name = "TwinShell shipped seed directory";
}

/// <summary>
/// Pins that the command library, an optional tool, never stops the application from starting.
/// </summary>
/// <remarks>
/// Not run beside other tests: one of these holds a file of the output seed directory, which
/// other tests read.
/// </remarks>
[Collection(TwinShellSeedDirectoryCollection.Name)]
public sealed class TwinShellLibraryStartupTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "heimdall_library_start_" + Guid.NewGuid().ToString("N"));

    public TwinShellLibraryStartupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task AnUnreadableSeedFile_KeepsTheStoredCatalogue_AndRecordsNothing()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        using (IServiceScope scope = provider.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<TwinShellDbContext>().Database.EnsureCreatedAsync();
            await scope.ServiceProvider.GetRequiredService<IActionRepository>().AddAsync(new ActionModel
            {
                Id = "stored",
                Title = "Stored",
                Category = "Ops",
                Platform = Platform.Linux
            });
        }

        string locked = Path.Combine(AppContext.BaseDirectory, "data", "seed", "actions", "zz-unreadable-probe.json");
        try
        {
            using var hold = new FileStream(locked, FileMode.Create, FileAccess.Write, FileShare.None);

            await TwinShellBootstrapper.InitializeAsync(provider);
        }
        finally
        {
            File.Delete(locked);
        }

        using IServiceScope check = provider.CreateScope();
        var context = check.ServiceProvider.GetRequiredService<TwinShellDbContext>();
        Assert.Equal(["stored"], await context.Actions.Select(a => a.Id).ToListAsync());
        var refresher = new SystemSeedRefresher(context);
        Assert.Null(await refresher.ReadAppliedHashAsync());
        Assert.Null(await refresher.ReadAppliedFingerprintAsync());
        Assert.False(provider.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    [Fact]
    public async Task ADamagedDatabase_LeavesTheLibraryUnavailable_AndTheFileUntouched()
    {
        string database = Path.Combine(_root, "twinshell.db");
        byte[] damaged = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        await File.WriteAllBytesAsync(database, damaged);
        using ServiceProvider provider = Provider(database);

        await TwinShellBootstrapper.InitializeAsync(provider);

        Assert.True(provider.GetRequiredService<CommandLibraryState>().IsUnavailable);
        SqliteConnection.ClearAllPools();
        Assert.Equal(damaged, await File.ReadAllBytesAsync(database));
    }

    // The hash and the parse used to open every file twice: one refused the second time retired
    // its action while the hash of the complete folder was recorded.
    [Fact]
    public async Task TheSeedIsParsedFromTheBytesThatWereHashed()
    {
        string file = Path.Combine(_root, "one.json");
        byte[] body = "{\"id\":\"one\",\"title\":\"One\",\"category\":\"Ops\"}"u8.ToArray();

        List<ActionModel> actions = await TwinShellBootstrapper.ReadSeedActionsAsync(
            [file], new Dictionary<string, byte[]> { [file] = [0xEF, 0xBB, 0xBF, .. body] });

        Assert.Equal("one", Assert.Single(actions).Id);
    }

    [Fact]
    public void StartupParsesTheHashedBytes()
    {
        string logic = Logic(
            "public static async Task InitializeAsync(IServiceProvider services)",
            "src", "Heimdall.App", "Services", "TwinShellBootstrapper.cs");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            logic, "var validActions = await ReadSeedActionsAsync(jsonFiles, bodies);"));
    }

    [Fact]
    public void StartupSkipsTheGitSyncAndSaysWhy_WhenTheLibraryIsUnavailable()
    {
        string logic = Logic(
            "private void StartCommandLibrarySync(", "src", "Heimdall.App", "App.xaml.cs");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            logic,
            """
            if (libraryState.IsUnavailable)
                    {
                        if (_mainViewModel is not null)
                        {
                            _mainViewModel.StatusText = localization[CommandLibraryState.UnavailableMessageKey];
                        }

                        return;
                    }
            """.ReplaceLineEndings("\n")));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, "_ = RunStartupGitSyncAsync("));
    }

    // A valid header and schema let the open and upgrade stages pass; the damage is met later.
    [Fact]
    public async Task DamagedActionPages_LeaveTheLibraryUnavailable_InsteadOfStoppingTheStart()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(provider);
        await DamageTableAsync(database, "Actions");

        using ServiceProvider restarted = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(restarted);

        Assert.True(restarted.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    // The first start after an update: the seed differs, so the refresh meets the damage first.
    [Fact]
    public async Task DamagedActionPages_MetByASeedRefresh_LeaveTheLibraryUnavailable()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(provider);
        await ExecuteAsync(database, $"UPDATE {SeedStateConfiguration.TableName} SET Value = 'stale'");
        await DamageTableAsync(database, "Actions");

        using ServiceProvider restarted = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(restarted);

        Assert.True(restarted.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    // A refusal that is not damage rolls the refresh back and leaves the library on.
    [Fact]
    public async Task ASeedRefreshRefusedByTheDatabase_KeepsTheLibraryAvailable()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(provider);
        await ExecuteAsync(
            database,
            $"UPDATE {SeedStateConfiguration.TableName} SET Value = 'stale';"
            + "CREATE TRIGGER refuse_action BEFORE UPDATE ON Actions BEGIN SELECT RAISE(ABORT, 'refused'); END;");

        using ServiceProvider restarted = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(restarted);

        Assert.False(restarted.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    [Fact]
    public async Task ADatabaseErrorWhileReadingTheSeedState_LeavesTheLibraryUnavailable()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(provider);
        await DamageTableAsync(database, SeedStateConfiguration.TableName);

        using ServiceProvider restarted = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(restarted);

        Assert.True(restarted.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    [Fact]
    public async Task ADatabaseErrorWhileRecordingTheFingerprint_LeavesTheLibraryUnavailable()
    {
        string database = Path.Combine(_root, "twinshell.db");
        using ServiceProvider provider = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(provider);

        // A stale fingerprint makes the next start read the seed and write the new one back.
        await ExecuteAsync(
            database,
            $"UPDATE {SeedStateConfiguration.TableName} SET Value = 'stale' "
            + $"WHERE Key = '{SystemSeedRefresher.SeedFingerprintKey}';"
            + $"CREATE TRIGGER refuse_write BEFORE UPDATE ON {SeedStateConfiguration.TableName} "
            + "BEGIN SELECT RAISE(ABORT, 'refused'); END;");

        using ServiceProvider restarted = Provider(database);
        await TwinShellBootstrapper.InitializeAsync(restarted);

        Assert.True(restarted.GetRequiredService<CommandLibraryState>().IsUnavailable);
    }

    // A seed folder that cannot be listed cannot be produced without changing rights on the
    // shared output folder, so the guard around the listing is pinned on the source.
    [Fact]
    public void StartupListsTheSeedFilesUnderTheSeedReadGuard()
    {
        string logic = Logic(
            "public static async Task InitializeAsync(IServiceProvider services)",
            "src", "Heimdall.App", "Services", "TwinShellBootstrapper.cs");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            logic,
            """
            try
                    {
                        jsonFiles = Directory.GetFiles(
            """.ReplaceLineEndings("\n")));
    }

    [Fact]
    public void TheUnsealedNotice_KeepsTheReasonTheLibraryIsUnavailable()
    {
        string logic = Logic(
            "private void ShowUnsealedStoresStatus(", "src", "Heimdall.App", "App.xaml.cs");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            logic,
            """
            string[] names = storeNameKeys
                        .Where(key => !libraryUnavailable || key != HistoryVaultSecretStore.NameKey)
                        .Select(key => localization.GetString(key))
                        .ToArray();
            """.ReplaceLineEndings("\n")));
        // Blanked like the method it is looked for in: the interpolated text is a literal.
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, ViewSource.WithoutCommentsAndLiterals(
            """
            _mainViewModel.StatusText = libraryUnavailable
                        ? $"{localization[CommandLibraryState.UnavailableMessageKey]} {notice}"
                        : notice;
            """.ReplaceLineEndings("\n"))));
    }

    private static string Logic(string signature, params string[] path) => ViewSource.HandlerBody(
        ViewSource.WithoutCommentsAndLiterals(
            File.ReadAllText(Path.Combine([ViewSource.RepoRoot(), .. path])).ReplaceLineEndings("\n")),
        signature);

    private static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Overwrites the root page of a table and of each of its indexes, leaving the header and the
    /// schema readable.
    /// </summary>
    private static async Task DamageTableAsync(string database, string table)
    {
        SqliteConnection.ClearAllPools();
        var pages = new List<long>();
        long pageSize;
        await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            await command.ExecuteNonQueryAsync();
            command.CommandText = "PRAGMA page_size";
            pageSize = (long)(await command.ExecuteScalarAsync())!;
            command.CommandText = "SELECT rootpage FROM sqlite_master WHERE tbl_name = $table AND rootpage > 0";
            command.Parameters.AddWithValue("$table", table);
            await using SqliteDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                pages.Add(reader.GetInt64(0));
            }
        }

        Assert.NotEmpty(pages);
        byte[] garbage = Enumerable.Repeat((byte)0xFF, (int)pageSize).ToArray();
        await using var file = new FileStream(database, FileMode.Open, FileAccess.Write);
        foreach (long page in pages)
        {
            file.Position = (page - 1) * pageSize;
            await file.WriteAsync(garbage);
        }
    }

    private static ServiceProvider Provider(string database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddSingleton<CommandLibraryState>();
        services.AddDbContext<TwinShellDbContext>(options => options.UseSqlite($"Data Source={database}"));
        services.AddScoped<IActionRepository, ActionRepository>();
        return services.BuildServiceProvider();
    }
}
