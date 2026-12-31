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
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Tests;

/// <summary>
/// Two Password Generator tabs share one preset file: what one of them writes must not undo what
/// the other has written since it read the file.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class PasswordPresetStoreSharingTests : IDisposable
{
    private static readonly TimeSpan WriteBound = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan HeldWindow = TimeSpan.FromMilliseconds(300);

    private readonly CredentialProtectorStateScope _protectorState = new();

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), nameof(PasswordPresetStoreSharingTests), Guid.NewGuid().ToString("N"));

    private readonly PasswordPresetStorage _storage;

    public PasswordPresetStoreSharingTests() => _storage = new PasswordPresetStorage(_directory);

    public void Dispose()
    {
        _protectorState.Dispose();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task PuttingAwayAnOlderTab_KeepsAPresetSavedInAnotherOne()
    {
        PasswordGeneratorViewModel first = CreateTab();
        PasswordGeneratorViewModel second = CreateTab();
        second.SavePreset("saved-in-second");
        string path = Path.Combine(_directory, PasswordPresetStorage.PresetsFileName);
        string before = File.ReadAllText(path);

        first.PersistSettingsInBackground();

        // Every write seals afresh, so a changed file is the write having landed.
        Assert.True(SpinWait.SpinUntil(() => TryRead(path) is { } now && now != before, WriteBound));
        await Task.Yield();
        Assert.Equal(["saved-in-second"], SavedNames());
    }

    [Fact]
    public void SavingInAnOlderTab_KeepsAPresetSavedInAnotherOne()
    {
        PasswordGeneratorViewModel first = CreateTab();
        PasswordGeneratorViewModel second = CreateTab();
        second.SavePreset("saved-in-second");

        first.SavePreset("saved-in-first");

        Assert.Equal(["saved-in-second", "saved-in-first"], SavedNames());
        Assert.Equal(2, first.CustomPresetCount);
    }

    [Fact]
    public async Task PuttingAwayAnOlderTab_DoesNotBringADeletedPresetBack()
    {
        PasswordGeneratorViewModel seed = CreateTab();
        seed.SavePreset("to-delete");
        PasswordGeneratorViewModel first = CreateTab();
        PasswordGeneratorViewModel second = CreateTab();
        Assert.True(await second.DeletePresetAsync("to-delete"));

        first.PersistSettingsIfRemembering();

        Assert.Empty(SavedNames());
    }

    [Fact]
    public async Task AnUpdate_WaitsForTheVaultWithoutHoldingItsCaller()
    {
        Task<PasswordGeneratorStore> update;
        using (await VaultSealGate.Shared.EnterExclusiveAsync(WriteBound))
        {
            update = _storage.UpdateAsync(store => store.RememberSettings = true);

            Assert.NotSame(update, await Task.WhenAny(update, Task.Delay(HeldWindow)));
        }

        Assert.True((await update.WaitAsync(WriteBound)).RememberSettings);
        Assert.True(_storage.Load().RememberSettings);
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private PasswordGeneratorViewModel CreateTab()
    {
        PasswordGeneratorViewModel tab = new(_storage);
        tab.Initialize(context: null, localizer: null);
        return tab;
    }

    private IEnumerable<string> SavedNames() => _storage.Load().Presets.Select(p => p.Name).ToArray();
}
