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

using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

public sealed partial class SshHandlerPlinkPasswordFileWarningTests
{
    [Theory]
    [InlineData(true, false, "StatusSshPlinkStartupCommandUnavailable")]
    [InlineData(false, true, "StatusSshPlinkStrictCryptoUnavailable")]
    public async Task APlinkLaunchThatDropsASetting_CarriesTheNoticeInItsWarning(
        bool startupCommand,
        bool strictCrypto,
        string expectedKey)
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Stored,
            attested: true,
            configure: server =>
            {
                if (startupCommand)
                {
                    server.SshStartupCommand = "uptime";
                }

                if (strictCrypto)
                {
                    server.SshCryptoPolicy = SshCryptoPolicy.StrictModern;
                }
            });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(localizer.HasKey(expectedKey), expectedKey);
        Assert.Equal(localizer[expectedKey], result.Warning);
    }

    // The built-in client offers the certificate with the key; Plink is only given the key.
    [Fact]
    public async Task APlinkLaunchThatLeavesTheUserCertificateOut_SaysSoInItsWarning()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Stored,
            attested: true,
            withKeyFile: true,
            certificatePath: @"C:\keys\id_ed25519-cert.pub");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(localizer.HasKey("StatusSshUserCertificateNotSent"));
        Assert.Equal(localizer["StatusSshUserCertificateNotSent"], result.Warning);
    }

    // The external and native launches start a real process, and the X11 check can start a
    // server: these paths are read from the source.
    [Theory]
    [InlineData(
        "private async Task<ConnectionResult> ConnectSshExternal(",
        "return new ConnectionResult(true, null, null, ExternalClientExited: exitSignal.Task, Warning: JoinWarnings(externalText, x11Notice, externalCertWarning));")]
    [InlineData(
        "private async Task<ConnectionResult> ConnectSshOpenSshAsync(",
        "string? openSshWarning = JoinWarnings(openSshNotice, x11Notice, certWarning);")]
    public void TheProcessLaunchPaths_PutTheirNoticesInTheResultWarning(string signature, string statement)
    {
        string method = SourceStatements.Method(SourceStatements.SshHandlerLogic(), signature);

        SourceStatements.AssertStatementChain(method, "try", statement);
    }

    [Fact]
    public void TheBuiltInClient_PutsItsCapabilityNoticeInTheResultWarning()
    {
        string method = SourceStatements.Method(
            SourceStatements.SshHandlerLogic(),
            "public async Task<ConnectionResult> ConnectAsync(");

        SourceStatements.AssertStatementChain(
            method,
            "string? combinedWarning = JoinWarnings(capabilityWarning, forwardWarning, certWarning);");
    }
}
