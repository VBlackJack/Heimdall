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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Tests;

/// <summary>A refused host certificate is shown as such, not as an unavailable key.</summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class HostCertificateRefusalTextTests
{
    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    [Fact]
    public async Task APlinkRefusalOfTheCertificate_SaysTheCertificateIsInvalid()
    {
        LocalizationManager localizer = await EnglishAsync();
        HostKeyStore store = new();
        using SshHandler handler = new(
            null!,
            new ConnectionStateMachine(),
            localizer,
            store,
            new HostKeyTrustService(store),
            AutoAcceptHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            dialogService: null!,
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
        PlinkHostKeyDecision decision = new(
            ShouldProceed: false,
            Fingerprint: null,
            SshFailureCode.HostCertificateInvalid,
            SshLocalizationKeys.ErrorSshHostCertificateInvalid,
            StoredFingerprint: null,
            PresentedFingerprint: null);

        MethodInfo build = typeof(SshHandler).GetMethod(
            "BuildPlinkHostKeyRejectionResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ConnectionResult result = (ConnectionResult)build.Invoke(
            handler, ["server", "web01.corp.example.com", 22, decision])!;

        Assert.False(result.Success);
        Assert.Equal(SshFailureMessageBuilder.HostCertificateInvalid(localizer), result.ErrorMessage);
    }

    [Fact]
    public async Task TheGatewayDiagnostic_SaysTheCertificateIsInvalid()
    {
        LocalizationManager localizer = await EnglishAsync();
        GatewayDialogViewModel viewModel = GatewayDialogViewModel.FromDto(
            new Heimdall.Core.Configuration.SshGatewayDto { Id = "g", Name = "g", Host = "g.invalid", User = "audit" });
        viewModel.Localizer = localizer;
        viewModel.ConfigureDiagnostics([], (_, _, _, _, _) => Task.FromResult<IReadOnlyList<GatewayDiagnosticStep>>(
            [new(1, false, false, SshFailureCode.HostCertificateInvalid, 3)]));

        await viewModel.TestGatewayRouteCommand.ExecuteAsync(null);

        Assert.Contains(
            localizer[SshLocalizationKeys.ErrorSshHostCertificateInvalid],
            viewModel.DiagnosticReport,
            StringComparison.Ordinal);
    }
}
