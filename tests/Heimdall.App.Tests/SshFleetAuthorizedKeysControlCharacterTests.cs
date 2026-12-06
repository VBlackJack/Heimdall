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
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A fleet revocation that cannot match a line holding a carriage return or a NUL character says
/// so in words the user can act on, not with the raw engine message.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class SshFleetAuthorizedKeysControlCharacterTests : IDisposable
{
    private const string RawEngineMessage = "RAW-ENGINE-MESSAGE-NOT-FOR-THE-USER";

    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-fleet-ak-ctl-" + Guid.NewGuid().ToString("N"));

    public SshFleetAuthorizedKeysControlCharacterTests()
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
    public async Task Revoke_ALineWithAControlCharacter_ShowsTheLocalizedReasonOnTheRow()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            localizer,
            initialQuery: kp.Fingerprint,
            dialogService: dialog,
            scanOverride: (targets, _, _) =>
            {
                IReadOnlyList<SshFleetAuthorizedKeysHostResult> results =
                [
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, [entry], 2, true)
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
                        new SshAuthorizedKeysMutationResult(
                            false,
                            ErrorMessage: RawEngineMessage,
                            ErrorCode: SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        foreach (var row in vm.Matches)
        {
            row.IsSelected = true;
        }

        vm.NotifySelectionChanged();
        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        var kept = Assert.Single(vm.Matches);
        Assert.NotEqual(RawEngineMessage, kept.StatusText);
        Assert.Equal(localizer["SshAuthKeysErrLineHasControlChar"], kept.StatusText);
        Assert.NotEqual("SshAuthKeysErrLineHasControlChar", kept.StatusText);
    }
}
