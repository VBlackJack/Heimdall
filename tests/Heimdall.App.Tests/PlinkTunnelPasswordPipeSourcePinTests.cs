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

using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>
/// The two wiring sites of the tunnel password pipe that no test can drive without a seam: the
/// runner's refusal when the pipe cannot be created, and the tunnel service handing the attested
/// launch to the runner. Read from source, each anchor as a statement of the block that encloses it.
/// </summary>
public sealed class PlinkTunnelPasswordPipeSourcePinTests
{
    private const string RunnerStartSignature = "public async Task<PlinkTunnelResult> StartAsync(";
    private const string EstablishSignature = "internal async Task<TunnelResult> EstablishPlinkTunnelAsync(";

    private static string RunnerStart() => Flatten(SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.Ssh", "Plink", "PlinkTunnelRunner.cs"),
        RunnerStartSignature));

    private static string Establish() => Flatten(SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Services", "TunnelService.cs"),
        EstablishSignature));

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    [Fact]
    public void ThePipeIsCreatedOnlyForAWindowsLauncherWithAPasswordAfterValidation()
    {
        SourceStatements.AssertStatementChain(
            RunnerStart(),
            "try",
            Flatten(
                "ValidateConnectionInputs(gatewayHost, gatewayPort, username, keyPath, remoteHost, remotePort, localPort, localBindHost);"
                + "if (usePasswordPipe && OperatingSystem.IsWindows() && !string.IsNullOrEmpty(password))"),
            "try",
            Flatten("_passwordPipe = PasswordPipeFactory is { } createPipe ? createPipe(password) : PlinkPasswordPipe.Create(password);"));
    }

    [Fact]
    public void APipeThatCannotBeCreatedFailsTheStartWithItsKeyAndNeverFallsBackToTheFile()
    {
        string catchBlock = SourceStatements.AssertStatementChain(
            RunnerStart(),
            "try",
            Flatten("if (usePasswordPipe && OperatingSystem.IsWindows() && !string.IsNullOrEmpty(password))"),
            Flatten("catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)"));

        // The catch ends in that return, with the key; nothing before it reaches the file.
        SourceStatements.AssertStatementChain(
            catchBlock,
            "returnnewPlinkTunnelResult(",
            "MessageKey=TunnelMessageKeys.MessageKeyPlinkLaunchPreparationFailed");
        string beforeReturn = catchBlock[..catchBlock.IndexOf("returnnewPlinkTunnelResult(", StringComparison.Ordinal)];
        Assert.DoesNotContain("_pwFilePath", beforeReturn, StringComparison.Ordinal);
        Assert.DoesNotContain("BuildArguments", beforeReturn, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteAndProtect", beforeReturn, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTunnelServiceLeasesTheLauncherBeforeTheRunnerAndPassesTheProofOfConsumption()
    {
        SourceStatements.AssertStatementChain(
            Establish(),
            Flatten(
                "using PlinkAttestationLease attestation = PlinkCompatibilityAttestation.Acquire(plinkPath);"
                + "PlinkTunnelRunner runner = new PlinkTunnelRunner(settings.PlinkPortCheckIntervalMs, settings.PlinkKillGracePeriodMs);"
                + "PlinkTunnelResult result;"
                + "try"),
            Flatten(
                "result = await runner.StartAsync(attestation.LaunchPath ?? plinkPath, gatewayParams.Host, gatewayParams.Port, "
                + "gatewayParams.Username, gatewayParams.KeyPath, gatewayParams.Password, remoteHost, remotePort, localPort, "
                + "fingerprint, ct, gatewayParams.KeyPassphrase, _localizer[SshLocalizationKeys.ErrorPlinkPassphraseUnsupported], "
                + "localBindHost, cleanSessionName, requireCleanSession: true, "
                + "usePasswordPipe: attestation.FirstByteProvesConsumption).ConfigureAwait(false);"));
    }
}
