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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// The key tools read the user name, key file and port a profile inherits from its folder, on a
/// copy that is never saved.
/// </summary>
public sealed class SshKeyInheritedSettingsTests : IDisposable
{
    private const string Folder = "Prod";
    private const string FolderUser = "folder-user";
    private const int FolderPort = 2222;

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-key-inherit-" + Guid.NewGuid().ToString("N"));

    private readonly string _folderKey;
    private readonly string _ownKey;

    public SshKeyInheritedSettingsTests()
    {
        Directory.CreateDirectory(_rootDir);
        _folderKey = WriteKeyPair("folder_key");
        _ownKey = WriteKeyPair("own_key");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
            {
                Directory.Delete(_rootDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Rotation_KeyInheritedFromTheFolder_LeavesTheRemovalBoxUnticked()
    {
        SshKeyRotationDialogViewModel vm = RotationFor(_folderKey);

        Assert.True(vm.CanRemoveOldKey);
        Assert.False(vm.RemoveOldKeyFromServer);
        Assert.True(vm.HasFolderKeyNotice);
    }

    [Fact]
    public void Rotation_KeyOfTheProfileItself_KeepsTheRemovalBoxTicked()
    {
        SshKeyRotationDialogViewModel vm = RotationFor(_ownKey);

        Assert.True(vm.CanRemoveOldKey);
        Assert.True(vm.RemoveOldKeyFromServer);
        Assert.False(vm.HasFolderKeyNotice);
    }

    [Fact]
    public void Rotation_SaveOfAnInheritedKey_WritesOnlyTheNewKeyOnTheProfile()
    {
        ServerProfileDto stored = InheritingProfile();
        Dictionary<string, GroupDefaultsDto> defaults = Defaults();
        string newKey = Path.Combine(_rootDir, "new_key");
        List<ServerProfileDto> inventory = [stored];

        SshKeyRotationSaves.MoveConfirmedProfiles(
            inventory,
            stored.Id,
            _folderKey,
            oldPublicKeyLine: null,
            new HashSet<string>(),
            removalPlanned: false,
            defaults,
            newKey,
            encryptedPassphrase: null);

        Assert.Equal(newKey, stored.SshKeyPath);
        Assert.True(string.IsNullOrEmpty(stored.SshUsername));
        Assert.False(stored.HasSshPortField);
        Assert.Equal(_folderKey, defaults[Folder].SshKeyPath);
    }

    [Fact]
    public async Task InteractiveDeployment_OffersEachServerWithItsInheritedPort()
    {
        ConfigManager config = await ConfigWithInheritingProfileAsync();
        IDialogService dialog = DispatchProxy.Create<IDialogService, ChoiceRecorder>();
        ServiceProvider services = new ServiceCollection()
            .AddSingleton<IConfigManager>(config)
            .AddSingleton(dialog)
            .AddSingleton(new HostKeyStore())
            .AddSingleton<IHostKeyVerifier>(RejectingHostKeyVerifier.Instance)
            .BuildServiceProvider();
        string publicKey = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "deploy").PublicKeyOpenSsh;

        await SshPublicKeyDeployUiHelper.DeployInteractivelyAsync(
            services,
            publicKey,
            new LocalizationManager(),
            (_, _) => { });

        Assert.Equal($"App (app.internal:{FolderPort})", Assert.Single(((ChoiceRecorder)(object)dialog).Choices));
    }

    [Fact]
    public async Task FleetScan_UsesTheInheritedUserKeyAndPort()
    {
        ConfigManager config = await ConfigWithInheritingProfileAsync();
        IReadOnlyList<SshFleetAuthorizedKeysTarget> scanned = [];
        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            new LocalizationManager(),
            scanOverride: (targets, _, _) =>
            {
                scanned = targets;
                return Task.FromResult<IReadOnlyList<SshFleetAuthorizedKeysHostResult>>([]);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);

        SshConnectionParams connection = Assert.Single(scanned).ConnectionParams;
        Assert.Equal(FolderUser, connection.Username);
        Assert.Equal(_folderKey, connection.KeyPath);
        Assert.Equal(FolderPort, connection.Port);
    }

    private SshKeyRotationDialogViewModel RotationFor(string keyPath)
    {
        var target = new ServerProfileDto
        {
            Id = "srv-1",
            DisplayName = "App",
            Group = Folder,
            ConnectionType = "SSH",
            RemoteServer = "app.internal",
            SshKeyPath = keyPath
        };
        var settings = new AppSettings { GroupDefaults = Defaults() };
        return new SshKeyRotationDialogViewModel(
            new ServiceCollection().BuildServiceProvider(),
            target,
            settings,
            new LocalizationManager());
    }

    private static ServerProfileDto InheritingProfile() => new()
    {
        Id = "srv-1",
        DisplayName = "App",
        Group = Folder,
        ConnectionType = "SSH",
        RemoteServer = "app.internal"
    };

    private Dictionary<string, GroupDefaultsDto> Defaults() => new()
    {
        [Folder] = new GroupDefaultsDto { SshUsername = FolderUser, SshKeyPath = _folderKey, SshPort = FolderPort }
    };

    private async Task<ConfigManager> ConfigWithInheritingProfileAsync()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync([InheritingProfile()]);
        AppSettings settings = await config.LoadSettingsAsync();
        settings.GroupDefaults = Defaults();
        await config.SaveSettingsAsync(settings);
        return config;
    }

    private string WriteKeyPair(string name)
    {
        string path = Path.Combine(_rootDir, name);
        GeneratedSshKeyPair pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, name);
        File.WriteAllText(path, "not read by these tests");
        File.WriteAllText(path + ".pub", pair.PublicKeyOpenSsh);
        return path;
    }

    /// <summary>Records the choices offered and dismisses the dialog, so nothing is deployed.</summary>
    public class ChoiceRecorder : DispatchProxy
    {
        public IReadOnlyList<string> Choices { get; private set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IDialogService.ShowChoiceAsync))
            {
                throw new InvalidOperationException($"Unexpected dialog: {targetMethod?.Name}");
            }

            Choices = (IReadOnlyList<string>)args![2]!;
            return Task.FromResult<int?>(null);
        }
    }
}
