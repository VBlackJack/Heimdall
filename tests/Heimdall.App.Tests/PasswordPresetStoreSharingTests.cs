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

    private readonly ObservedStorage _tabs;

    public PasswordPresetStoreSharingTests()
    {
        _storage = new PasswordPresetStorage(_directory);
        _tabs = new ObservedStorage(_storage);
    }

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
        first.RememberSettings = true;
        PasswordGeneratorViewModel second = CreateTab();
        second.SavePreset("saved-in-second");

        await PutAway(first);

        Assert.Equal(1, _tabs.BackgroundUpdates);
        Assert.Equal(["saved-in-second"], SavedNames());
    }

    [Fact]
    public async Task PuttingAwayATabWithTheSwitchOff_KeepsWhatAnotherTabAskedToRemember()
    {
        PasswordGeneratorViewModel first = CreateTab();
        PasswordGeneratorViewModel second = CreateTab();
        second.RememberSettings = true;

        await PutAway(first);

        PasswordGeneratorStore saved = _storage.Load();
        Assert.True(saved.RememberSettings);
        Assert.NotNull(saved.Settings);
    }

    [Fact]
    public async Task PuttingAwayATabWithTheSwitchOn_DoesNotUndoAnotherTabForgetting()
    {
        PasswordGeneratorViewModel first = CreateTab();
        first.RememberSettings = true;
        PasswordGeneratorViewModel second = CreateTab();
        second.RememberSettings = false;

        await PutAway(first);

        PasswordGeneratorStore saved = _storage.Load();
        Assert.False(saved.RememberSettings);
        Assert.Null(saved.Settings);
    }

    // A holder without delete sharing blocks the replacement of the file; one without any sharing
    // blocks the read that comes before it.
    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.None)]
    public async Task APresetWhoseWriteFailed_IsSavedWhenTheTabIsPutAway(FileShare share)
    {
        PasswordGeneratorViewModel tab = CreateTab();
        tab.SavePreset("first");
        using (HoldPresetFile(share))
        {
            tab.SavePreset("while-held");
        }

        Assert.Equal(["first"], SavedNames());
        Assert.Equal(2, tab.CustomPresetCount);

        await PutAway(tab);

        Assert.Equal(["first", "while-held"], SavedNames());
        Assert.Equal(2, tab.CustomPresetCount);
    }

    [Fact]
    public async Task FailedChanges_AreAppliedAgainInTheirOrderBeforeTheNextOne()
    {
        PasswordGeneratorViewModel tab = CreateTab();
        tab.SavePreset("first");
        using (HoldPresetFile(FileShare.Read))
        {
            tab.SavePreset("while-held");
            Assert.True(await tab.DeletePresetAsync("first"));
        }

        tab.SavePreset("after");

        Assert.Equal(["while-held", "after"], SavedNames());
    }

    [Fact]
    public async Task AFailedChangeThatHasSinceLanded_IsNotAppliedAgain()
    {
        PasswordGeneratorViewModel tab = CreateTab();
        tab.SavePreset("first");
        using (HoldPresetFile(FileShare.Read))
        {
            tab.SavePreset("while-held");
        }

        tab.SavePreset("after");
        Assert.True(await CreateTab().DeletePresetAsync("while-held"));

        tab.SavePreset("last");

        Assert.Equal(["first", "after", "last"], SavedNames());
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

    private FileStream HoldPresetFile(FileShare share)
        => new(Path.Combine(_directory, PasswordPresetStorage.PresetsFileName), FileMode.Open, FileAccess.Read, share);

    // Awaits the write itself: reading the file to watch for it would block its replacement.
    private async Task PutAway(PasswordGeneratorViewModel tab)
    {
        tab.PersistSettingsInBackground();
        await _tabs.LastBackgroundUpdate.WaitAsync(WriteBound);
    }

    private PasswordGeneratorViewModel CreateTab()
    {
        PasswordGeneratorViewModel tab = new(_tabs);
        tab.Initialize(context: null, localizer: null);
        return tab;
    }

    private IEnumerable<string> SavedNames() => _storage.Load().Presets.Select(p => p.Name).ToArray();

    /// <summary>The real storage, with the write a put-away tab does not wait for made awaitable.</summary>
    private sealed class ObservedStorage(IPasswordPresetStorage inner) : IPasswordPresetStorage
    {
        public Task LastBackgroundUpdate { get; private set; } = Task.CompletedTask;

        public int BackgroundUpdates { get; private set; }

        public PasswordGeneratorStore Load() => inner.Load();

        public void Save(PasswordGeneratorStore store) => inner.Save(store);

        public PasswordGeneratorStore Update(Action<PasswordGeneratorStore> change) => inner.Update(change);

        public Task<PasswordGeneratorStore> UpdateAsync(Action<PasswordGeneratorStore> change)
        {
            BackgroundUpdates++;
            Task<PasswordGeneratorStore> update = inner.UpdateAsync(change);
            LastBackgroundUpdate = update;
            return update;
        }
    }
}
