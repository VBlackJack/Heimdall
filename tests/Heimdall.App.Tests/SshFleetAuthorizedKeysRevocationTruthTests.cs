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
public sealed class SshFleetAuthorizedKeysRevocationTruthTests : IDisposable
{
    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-fleet-ak-truth-" + Guid.NewGuid().ToString("N"));

    public SshFleetAuthorizedKeysRevocationTruthTests()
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

    [Fact]
    public async Task Revoke_KeyNotFound_KeepsTheRowShowsAReasonAndReportsAnError()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 },
            new ServerProfileDto { Id = "srv-2", DisplayName = "Web2", ConnectionType = "SSH", RemoteServer = "web2.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };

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
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, [entry], 2, true),
                    new(targets[1].ServerId, targets[1].DisplayName, "web2.internal", 22, [entry], 2, true)
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, _, _) =>
            {
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        s.Target.ConnectionParams.Host,
                        s.Target.ConnectionParams.Port,
                        s.Entry,
                        s.Target.ServerId == "srv-1"
                            ? new SshAuthorizedKeysMutationResult(true)
                            : new SshAuthorizedKeysMutationResult(
                                false,
                                ErrorMessage: "not there",
                                ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Matches.Count);
        foreach (var row in vm.Matches)
        {
            row.IsSelected = true;
        }

        vm.NotifySelectionChanged();
        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        var kept = Assert.Single(vm.Matches);
        Assert.Equal("srv-2", kept.ServerId);
        Assert.False(string.IsNullOrWhiteSpace(kept.StatusText));
        Assert.True(vm.IsStatusError);
    }

    [Fact]
    public async Task Revoke_ResultsReturnedOutOfOrder_NeverChangeTheWrongRow()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 },
            new ServerProfileDto { Id = "srv-2", DisplayName = "Web2", ConnectionType = "SSH", RemoteServer = "web2.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };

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
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, [entry], 2, true),
                    new(targets[1].ServerId, targets[1].DisplayName, "web2.internal", 22, [entry], 2, true)
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, _, _) =>
            {
                // Reversed order: the first result describes the second row and the other way round.
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        s.Target.ConnectionParams.Host,
                        s.Target.ConnectionParams.Port,
                        s.Entry,
                        s.Target.ServerId == "srv-1"
                            ? new SshAuthorizedKeysMutationResult(true)
                            : new SshAuthorizedKeysMutationResult(
                                false,
                                ErrorMessage: "not there",
                                ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound)))
                    .Reverse()
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Matches.Count);
        foreach (var row in vm.Matches)
        {
            row.IsSelected = true;
        }

        vm.NotifySelectionChanged();
        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        // Neither mismatched result is applied: both rows stay and none shows an error from the other host.
        Assert.Equal(2, vm.Matches.Count);
        Assert.All(vm.Matches, static row => Assert.True(string.IsNullOrEmpty(row.StatusText)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Revoke_OnlyTheSelectedRowIsTouched_AnotherRowOnTheSameHostWithTheSameLineIsLeftAlone(bool succeeds)
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-alice", DisplayName = "Alice", ConnectionType = "SSH", RemoteServer = "web.internal", SshPort = 22 },
            new ServerProfileDto { Id = "srv-bob", DisplayName = "Bob", ConnectionType = "SSH", RemoteServer = "web.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "shared");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };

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
                    new(targets[0].ServerId, targets[0].DisplayName, "web.internal", 22, [entry], 2, true),
                    new(targets[1].ServerId, targets[1].DisplayName, "web.internal", 22, [entry], 2, true)
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, _, _) =>
            {
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        "web.internal",
                        22,
                        s.Entry,
                        succeeds
                            ? new SshAuthorizedKeysMutationResult(true)
                            : new SshAuthorizedKeysMutationResult(
                                false,
                                ErrorMessage: "down",
                                ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Matches.Count);
        SshFleetKeyRow alice = vm.Matches.Single(r => r.ServerId == "srv-alice");
        SshFleetKeyRow bob = vm.Matches.Single(r => r.ServerId == "srv-bob");
        alice.IsSelected = true;
        vm.NotifySelectionChanged();

        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        Assert.Contains(bob, vm.Matches);
        Assert.True(string.IsNullOrEmpty(bob.StatusText));
        Assert.Equal(succeeds, !vm.Matches.Contains(alice));
        if (!succeeds)
        {
            Assert.False(string.IsNullOrWhiteSpace(alice.StatusText));
        }
    }

    [Fact]
    public void BuildTarget_WithConfirmationOn_GivesBothParameterSetsAnAgentSignCallbackAndALongAuthenticationTimeout()
    {
        var settings = new AppSettings { SshConfirmAgentSigning = true };
        var server = new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 };

        var target = SshFleetAuthorizedKeysDialogViewModel.BuildTarget(
            server, settings, tunnelService: null, services: null, new LocalizationManager(), CancellationToken.None);

        Assert.NotNull(target.ConnectionParams.ConfirmAgentSign);
        Assert.NotNull(target.ConnectionParams.OnBeforeAgentSign);
        Assert.Equal(SshFleetAuthorizedKeysDialogViewModel.ConfirmedAgentSignAuthenticationTimeout, target.ConnectionParams.AuthenticationTimeout);
        Assert.NotNull(target.ResolveConnectionAsync);

        var tunnelled = SshFleetAuthorizedKeysDialogViewModel.BuildConnParams(
            server,
            settings,
            new LocalizationManager(),
            connectHost: "127.0.0.1",
            connectPort: 50123,
            logicalHost: "app1.internal",
            logicalPort: 22,
            CancellationToken.None);
        Assert.NotNull(tunnelled.ConfirmAgentSign);
        Assert.NotNull(tunnelled.OnBeforeAgentSign);
        Assert.Equal("app1.internal", tunnelled.LogicalHost);
    }

    [Fact]
    public async Task BuildTarget_WithConfirmationOn_ResolverRebuildsParametersWithTheCallbackForEachOperation()
    {
        var settings = new AppSettings { SshConfirmAgentSigning = true };
        var server = new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 };
        var target = SshFleetAuthorizedKeysDialogViewModel.BuildTarget(
            server, settings, tunnelService: null, services: null, new LocalizationManager(), CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var (resolved, lease) = await target.ResolveConnectionAsync!(cts.Token);

        Assert.Null(lease);
        Assert.NotNull(resolved.ConfirmAgentSign);
        Assert.NotSame(target.ConnectionParams, resolved);
    }

    [Fact]
    public void BuildTarget_WithConfirmationOff_HasNoCallbackNoResolverAndDefaultTimeout()
    {
        var settings = new AppSettings { SshConfirmAgentSigning = false };
        var server = new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 };

        var target = SshFleetAuthorizedKeysDialogViewModel.BuildTarget(
            server, settings, tunnelService: null, services: null, new LocalizationManager(), CancellationToken.None);

        Assert.Null(target.ConnectionParams.ConfirmAgentSign);
        Assert.Null(target.ConnectionParams.AuthenticationTimeout);
        Assert.Null(target.ResolveConnectionAsync);
    }

    [Fact]
    public void MaxConcurrencyFor_IsOneWhileEverySignatureNeedsConfirmation()
    {
        Assert.Equal(1, SshFleetAuthorizedKeysService.MaxConcurrencyFor(true));
        Assert.Equal(SshFleetAuthorizedKeysService.DefaultMaxConcurrency, SshFleetAuthorizedKeysService.MaxConcurrencyFor(false));
    }
}
