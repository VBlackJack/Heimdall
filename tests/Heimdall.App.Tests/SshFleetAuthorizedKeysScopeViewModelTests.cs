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
using System.Runtime.Versioning;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class SshFleetAuthorizedKeysScopeViewModelTests : IDisposable
{
    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-fleet-ak-scope-" + Guid.NewGuid().ToString("N"));

    public SshFleetAuthorizedKeysScopeViewModelTests()
    {
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        _scope.Dispose();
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

    private async Task<(SshFleetAuthorizedKeysDialogViewModel Vm, SessionCoordinatorPreMountTests.FakeDialogService Dialog, List<bool> RevokeCalls)> BuildAsync(
        int totalKeys,
        AuthorizedKeysFileSource source = AuthorizedKeysFileSource.Effective,
        string sourceFile = ".ssh/authorized_keys",
        IReadOnlyDictionary<string, int>? countsByFile = null)
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0] with { SourceFile = sourceFile };
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };
        var revokeCalls = new List<bool>();

        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            new LocalizationManager(),
            initialQuery: kp.Fingerprint,
            dialogService: dialog,
            scanOverride: (targets, _, _) =>
            {
                IReadOnlyList<SshFleetAuthorizedKeysHostResult> results =
                [
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, [entry], totalKeys, true)
                    {
                        FilesSource = source,
                        KeyCountsByFile = countsByFile ?? new Dictionary<string, int>()
                    }
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, allowLast, _) =>
            {
                revokeCalls.Add(allowLast);
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        s.Target.ConnectionParams.Host,
                        s.Target.ConnectionParams.Port,
                        s.Entry,
                        new SshAuthorizedKeysMutationResult(true)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        return (vm, dialog, revokeCalls);
    }

    [Fact]
    public async Task Cancel_OnTheLastKeyWarning_RevokesNothing()
    {
        var (vm, dialog, revokeCalls) = await BuildAsync(totalKeys: 1);
        vm.Matches[0].IsSelected = true;
        vm.NotifySelectionChanged();

        // The first confirmation (revoke) is accepted; the last-key warning that follows is cancelled.
        dialog.ConfirmInvoked = () =>
        {
            if (dialog.ConfirmCallCount == 2)
            {
                dialog.ConfirmResult = false;
            }
        };

        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, dialog.ConfirmCallCount);
        Assert.Empty(revokeCalls);
        Assert.Single(vm.Matches);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Accepting_TheLastKeyWarning_RevokesWithTheLastKeyAllowed()
    {
        var (vm, dialog, revokeCalls) = await BuildAsync(totalKeys: 1);
        vm.Matches[0].IsSelected = true;
        vm.NotifySelectionChanged();

        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, dialog.ConfirmCallCount);
        Assert.Equal([true], revokeCalls);
        Assert.Empty(vm.Matches);
    }

    [Fact]
    public async Task NoLastKeyRisk_AsksOnceAndRevokesWithoutAllowingTheLastKey()
    {
        var (vm, dialog, revokeCalls) = await BuildAsync(totalKeys: 3);
        vm.Matches[0].IsSelected = true;
        vm.NotifySelectionChanged();

        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Equal([false], revokeCalls);
    }

    [Fact]
    public async Task TheLastKeyRule_CountsAllFilesOnlyForAnEffectiveConfiguration()
    {
        var counts = new Dictionary<string, int> { [".ssh/authorized_keys"] = 1, [".ssh/authorized_keys2"] = 3 };

        var (effective, _, _) = await BuildAsync(4, AuthorizedKeysFileSource.Effective, countsByFile: counts);
        Assert.False(effective.Matches[0].IsLastKeyOnHost);
        Assert.Equal(4, effective.Matches[0].TotalKeysOnHost);

        var (fallback, _, _) = await BuildAsync(4, AuthorizedKeysFileSource.Default, countsByFile: counts);
        Assert.True(fallback.Matches[0].IsLastKeyOnHost);
        Assert.Equal(1, fallback.Matches[0].TotalKeysOnHost);
    }

    [Fact]
    public async Task TheFileColumn_NamesTheFileAndFlagsASecondaryFileThatMayBeIgnored()
    {
        var (effective, _, _) = await BuildAsync(2, AuthorizedKeysFileSource.Effective, ".ssh/authorized_keys2");
        Assert.Equal("~/.ssh/authorized_keys2", effective.Matches[0].File);

        var (fallback, _, _) = await BuildAsync(2, AuthorizedKeysFileSource.Default, ".ssh/authorized_keys2");
        Assert.StartsWith("~/.ssh/authorized_keys2 (", fallback.Matches[0].File, StringComparison.Ordinal);

        var (primary, _, _) = await BuildAsync(2, AuthorizedKeysFileSource.Default, ".ssh/authorized_keys");
        Assert.Equal("~/.ssh/authorized_keys", primary.Matches[0].File);
    }
}
