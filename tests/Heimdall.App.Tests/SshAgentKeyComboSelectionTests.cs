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
using System.Windows.Controls;
using System.Windows.Data;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.App.Tests;

/// <summary>
/// The agent key list as the two dialogs bind it: what the closed box shows must stay the chosen
/// key each time the list is rebuilt with new texts.
/// </summary>
public sealed class SshAgentKeyComboSelectionTests
{
    private static readonly byte[] BlobA = [1, 2, 3, 4];
    private static readonly byte[] BlobB = [5, 6, 7, 8];

    private static readonly string FingerprintA = SshAgentKeyFingerprints.Compute(BlobA);
    private static readonly string FingerprintB = SshAgentKeyFingerprints.Compute(BlobB);

    private static readonly SshAgentKeyInfo LoadedA = new("Pageant", "ssh-ed25519", FingerprintA, "", "a");
    private static readonly SshAgentKeyInfo LoadedB = new("Pageant", "ssh-rsa", FingerprintB, "", "b");

    private static readonly string NotLoadedA = $"Not loaded now: {FingerprintA}";
    private static readonly string LoadedTextA = $"a - ssh-ed25519 - {FingerprintA}";

    [Fact]
    public void Gateway_TranslatingTheList_KeepsTheChosenKeyShown() => StaDispatcherRunner.Run(async () =>
    {
        GatewayDialogViewModel vm = Gateway();
        vm.Localizer = await CreateLocalizerAsync();
        ComboBox combo = BindAgentKeyCombo(vm);

        vm.RebuildSshAgentKeyChoices();
        AssertShown(combo, 1, NotLoadedA);

        // The Refresh button, with the chosen key still absent.
        vm.SetLoadedAgentKeys([LoadedB]);
        AssertShown(combo, 2, NotLoadedA);
        vm.SetLoadedAgentKeys([LoadedB]);
        AssertShown(combo, 2, NotLoadedA);

        Assert.Equal(FingerprintA, vm.SshAgentKeyFingerprint);
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Gateway_LoadingAndUnloadingTheChosenKey_KeepsItShown() => StaDispatcherRunner.Run(async () =>
    {
        GatewayDialogViewModel vm = Gateway();
        vm.Localizer = await CreateLocalizerAsync();
        vm.RebuildSshAgentKeyChoices();
        ComboBox combo = BindAgentKeyCombo(vm);

        vm.SetLoadedAgentKeys([LoadedA]);
        AssertShown(combo, 1, LoadedTextA);
        vm.SetLoadedAgentKeys([LoadedB]);
        AssertShown(combo, 2, NotLoadedA);

        Assert.Equal(FingerprintA, vm.SshAgentKeyFingerprint);
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Session_ProbeFindingTheChosenKey_KeepsItShown() => StaDispatcherRunner.Run(async () =>
    {
        ServerDialogViewModel vm = UnprobedSession(await CreateLocalizerAsync());
        ComboBox combo = BindAgentKeyCombo(vm);
        AssertShown(combo, 1, NotLoadedA);

        await ProbeAsync(vm);

        AssertShown(combo, 1, LoadedTextA);
        Assert.Equal(FingerprintA, vm.SshAgentKeyFingerprint);
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Gateway_PickingAnyKeyAfterARebuild_SavesNull() => StaDispatcherRunner.Run(async () =>
    {
        GatewayDialogViewModel vm = Gateway();
        vm.Localizer = await CreateLocalizerAsync();
        ComboBox combo = BindAgentKeyCombo(vm);
        vm.SetLoadedAgentKeys([LoadedA]);

        combo.SelectedIndex = 0;

        Assert.Null(vm.SshAgentKeyFingerprint);
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public void Session_PickingAnyKeyAfterARebuild_SavesNull() => StaDispatcherRunner.Run(async () =>
    {
        ServerDialogViewModel vm = UnprobedSession(await CreateLocalizerAsync());
        ComboBox combo = BindAgentKeyCombo(vm);
        await ProbeAsync(vm);

        combo.SelectedIndex = 0;

        Assert.Null(vm.SshAgentKeyFingerprint);
        Assert.True(vm.IsDirty);
    });

    private static GatewayDialogViewModel Gateway() => GatewayDialogViewModel.FromDto(new SshGatewayDto
    {
        Id = "gw-1",
        Name = "gw",
        Host = "jump.example.test",
        Port = 22,
        User = "operator",
        SshAgentKeyFingerprint = FingerprintA
    });

    /// <summary>
    /// An SSH session pinned to key A whose list has not been probed yet. The probe started by the
    /// protocol change resumes on the dispatcher, so it cannot land before the caller yields: this
    /// method is synchronous for that reason.
    /// </summary>
    private static ServerDialogViewModel UnprobedSession(LocalizationManager localizer)
    {
        ServerDialogViewModel vm = new()
        {
            DisplayName = "Production",
            RemoteServer = "prod.example.test",
            Localizer = localizer
        };
        vm.AgentRegistryFactory = _ => new SshAgentRegistry([new FakeAgent(new FakeKey("a", "ssh-ed25519", BlobA))]);
        vm.ConnectionType = "SSH";
        vm.SshAgentKeyFingerprint = FingerprintA;
        vm.IsDirty = false;
        return vm;
    }

    private static Task ProbeAsync(ServerDialogViewModel vm) =>
        vm.RefreshAgentChipCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(30));

    private static ComboBox BindAgentKeyCombo(object viewModel)
    {
        ComboBox combo = new() { DisplayMemberPath = nameof(SshAgentKeyChoice.DisplayText) };
        BindingOperations.SetBinding(
            combo,
            ItemsControl.ItemsSourceProperty,
            new Binding(nameof(ServerDialogViewModel.SshAgentKeyChoices)) { Source = viewModel });
        BindingOperations.SetBinding(
            combo,
            System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
            new Binding(nameof(ServerDialogViewModel.SelectedSshAgentKeyChoice))
            {
                Source = viewModel,
                Mode = BindingMode.TwoWay
            });
        return combo;
    }

    // SelectionBoxItem is what the closed box draws; SelectedItem can be right while it is blank.
    private static void AssertShown(ComboBox combo, int index, string text)
    {
        Assert.Equal(index, combo.SelectedIndex);
        Assert.Equal(text, Assert.IsType<SshAgentKeyChoice>(combo.SelectionBoxItem).DisplayText);
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return manager;
    }

    private sealed class FakeAgent(params FakeKey[] keys) : ISshAgent
    {
        public string Name => "Pageant";

        public bool IsAvailable() => true;

        public IReadOnlyList<ISshAgentKey> GetIdentities() => keys;
    }

    private sealed class FakeKey(string comment, string keyType, byte[] blob) : ISshAgentKey
    {
        public string Comment => comment;

        public string KeyType => keyType;

        public byte[] PublicKeyBlob => blob;

        public byte[] Sign(byte[] data, SshAgentSignFlags flags) => throw new NotSupportedException();
    }
}
