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
using Heimdall.Ssh.Agents;
using Heimdall.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// The key tools read the user name, key file and port a profile inherits from its folder, on a
/// copy that is never saved.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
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

    private readonly CredentialProtectorStateScope _protectorState = new();

    public SshKeyInheritedSettingsTests()
    {
        Directory.CreateDirectory(_rootDir);
        _folderKey = WriteKeyPair("folder_key");
        _ownKey = WriteKeyPair("own_key");
    }

    public void Dispose()
    {
        _protectorState.Dispose();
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

    // A folder key may not be on a new server yet: the password is still asked, unless an agent offers a key.
    [Fact]
    public async Task Deployment_WithOnlyTheFolderKey_StillAsksForThePassword()
    {
        using RefusedLoopbackPort port = RefusedLoopbackPort.Reserve();
        (ServiceProvider services, PromptRecorder dialog, _) = await PromptServicesAsync(port.Port, keyPath: null);

        await SshPublicKeyDeployUiHelper.DeployInteractivelyAsync(
            services, NewPublicKey(), new LocalizationManager(), (_, _) => { });

        Assert.Equal(ExpectedPrompts(), dialog.Prompts);
    }

    [Fact]
    public async Task Deployment_WithTheProfilesOwnKey_AsksNothing()
    {
        using RefusedLoopbackPort port = RefusedLoopbackPort.Reserve();
        (ServiceProvider services, PromptRecorder dialog, _) = await PromptServicesAsync(port.Port, _ownKey);

        await SshPublicKeyDeployUiHelper.DeployInteractivelyAsync(
            services, NewPublicKey(), new LocalizationManager(), (_, _) => { });

        Assert.Equal(0, dialog.Prompts);
    }

    [Fact]
    public async Task Rotation_WithOnlyTheFolderKey_StillAsksForThePassword()
    {
        using RefusedLoopbackPort port = RefusedLoopbackPort.Reserve();
        (ServiceProvider services, PromptRecorder dialog, ServerProfileDto stored) =
            await PromptServicesAsync(port.Port, keyPath: null);
        var vm = new SshKeyRotationDialogViewModel(
            services, stored, await SettingsAsync(services), new LocalizationManager())
        {
            NewPrivateKeyPath = Path.Combine(_rootDir, "rotated_key")
        };

        Assert.Equal(_folderKey, vm.CurrentKeyDisplay);

        await vm.StartRotationCommand.ExecuteAsync(null);

        Assert.Equal(ExpectedPrompts(), dialog.Prompts);
    }

    [Fact]
    public async Task AuthorizedKeys_WithOnlyTheFolderKey_StillAsksForThePassword()
    {
        using RefusedLoopbackPort port = RefusedLoopbackPort.Reserve();
        (ServiceProvider services, PromptRecorder dialog, ServerProfileDto stored) =
            await PromptServicesAsync(port.Port, keyPath: null);
        var vm = new SshAuthorizedKeysDialogViewModel(
            services, stored, await SettingsAsync(services), await CommandLibraryTestHelpers.CreateAppLocalizerAsync());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(ExpectedPrompts(), dialog.Prompts);
        if (dialog.Prompts > 0)
        {
            Assert.Contains($"{FolderUser}@127.0.0.1", dialog.LastMessageArguments, StringComparison.Ordinal);
        }
    }

    // The folder's key is not on this computer: the typed password must still reach the server,
    // which shows as a second connection after the host key probe.
    [Theory]
    [InlineData(KeyTool.Deployment)]
    [InlineData(KeyTool.Rotation)]
    [InlineData(KeyTool.AuthorizedKeys)]
    [InlineData(KeyTool.FleetScan)]
    public async Task KeyTool_WithAFolderKeyThatCannotBeLoaded_SignsInWithoutIt(KeyTool tool) =>
        Assert.Equal(2, await ConnectionsMadeByAsync(tool, ownKey: false));

    [Theory]
    [InlineData(KeyTool.Deployment)]
    [InlineData(KeyTool.Rotation)]
    [InlineData(KeyTool.AuthorizedKeys)]
    [InlineData(KeyTool.FleetScan)]
    public async Task KeyTool_WithAnOwnKeyThatCannotBeLoaded_StopsAfterTheHostKeyProbe(KeyTool tool) =>
        Assert.Equal(1, await ConnectionsMadeByAsync(tool, ownKey: true));

    public enum KeyTool
    {
        Deployment,
        Rotation,
        AuthorizedKeys,
        FleetScan
    }

    private async Task<int> ConnectionsMadeByAsync(KeyTool tool, bool ownKey)
    {
        using var server = new FakeSshHostKeyServer();
        string missingKey = Path.Combine(_rootDir, "missing_key");
        File.Copy(_folderKey + ".pub", missingKey + ".pub");

        ConfigManager config = await ConfigWithInheritingProfileAsync();
        AppSettings settings = await config.LoadSettingsAsync();
        settings.GroupDefaults[Folder].SshKeyPath = missingKey;
        await config.SaveSettingsAsync(settings);

        ServerProfileDto stored = InheritingProfile();
        stored.RemoteServer = "127.0.0.1";
        stored.SshPort = server.Port;
        stored.SshKeyPath = ownKey ? missingKey : string.Empty;
        stored.SshPasswordEncrypted = CredentialProtector.Protect("not-checked");
        await config.SaveServersAsync([stored]);

        IDialogService dialog = DispatchProxy.Create<IDialogService, PromptRecorder>();
        ServiceProvider services = new ServiceCollection()
            .AddSingleton<IConfigManager>(config)
            .AddSingleton(dialog)
            .AddSingleton(new HostKeyStore())
            .AddSingleton<IHostKeyVerifier>(new TrustingHostKeyVerifier())
            .BuildServiceProvider();

        switch (tool)
        {
            case KeyTool.Deployment:
                await SshPublicKeyDeployUiHelper.DeployInteractivelyAsync(
                    services, NewPublicKey(), new LocalizationManager(), (_, _) => { });
                break;
            case KeyTool.Rotation:
                var rotation = new SshKeyRotationDialogViewModel(services, stored, settings, new LocalizationManager())
                {
                    NewPrivateKeyPath = Path.Combine(_rootDir, "rotated_key")
                };
                await rotation.StartRotationCommand.ExecuteAsync(null);
                break;
            case KeyTool.AuthorizedKeys:
                var authorizedKeys = new SshAuthorizedKeysDialogViewModel(
                    services, stored, settings, await CommandLibraryTestHelpers.CreateAppLocalizerAsync());
                await authorizedKeys.RefreshCommand.ExecuteAsync(null);
                break;
            default:
                var fleet = new SshFleetAuthorizedKeysDialogViewModel(services, config, new LocalizationManager());
                await fleet.ScanFleetCommand.ExecuteAsync(null);
                break;
        }

        return server.Connections;
    }

    private sealed class TrustingHostKeyVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(string host, int port, string algorithm,
            string presentedFingerprint, string? storedFingerprint, CancellationToken ct = default) =>
            Task.FromResult(HostKeyDecision.TrustOnce);
    }

    private static string NewPublicKey() =>
        SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, "deploy").PublicKeyOpenSsh;

    // A machine whose agent holds a key is never asked, whatever the profile says.
    private static int ExpectedPrompts() =>
        SshAgentRegistry.CreateDefault(new AppSettings().SshAgentPreference)
            .Observe().OfferableIdentityCount > 0 ? 0 : 1;

    private static Task<AppSettings> SettingsAsync(IServiceProvider services) =>
        services.GetRequiredService<IConfigManager>().LoadSettingsAsync();

    private async Task<(ServiceProvider Services, PromptRecorder Dialog, ServerProfileDto Stored)> PromptServicesAsync(
        int port,
        string? keyPath)
    {
        ConfigManager config = await ConfigWithInheritingProfileAsync();
        ServerProfileDto stored = InheritingProfile();
        stored.RemoteServer = "127.0.0.1";
        stored.SshPort = port;
        stored.SshKeyPath = keyPath ?? string.Empty;
        await config.SaveServersAsync([stored]);

        IDialogService dialog = DispatchProxy.Create<IDialogService, PromptRecorder>();
        var recorder = (PromptRecorder)(object)dialog;
        ServiceProvider services = new ServiceCollection()
            .AddSingleton<IConfigManager>(config)
            .AddSingleton(dialog)
            .AddSingleton(new HostKeyStore())
            .AddSingleton<IHostKeyVerifier>(RejectingHostKeyVerifier.Instance)
            .BuildServiceProvider();
        return (services, recorder, stored);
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

    /// <summary>Picks the first server, counts the password prompts and cancels each.</summary>
    public class PromptRecorder : DispatchProxy
    {
        public int Prompts { get; private set; }

        public string LastMessageArguments { get; private set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IDialogService.ShowChoiceAsync):
                    return Task.FromResult<int?>(0);
                case nameof(IDialogService.ShowPasswordInputAsync):
                    Prompts++;
                    LastMessageArguments = (string)args![1]!;
                    return Task.FromResult<string?>(null);
                default:
                    throw new InvalidOperationException($"Unexpected dialog: {targetMethod?.Name}");
            }
        }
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
