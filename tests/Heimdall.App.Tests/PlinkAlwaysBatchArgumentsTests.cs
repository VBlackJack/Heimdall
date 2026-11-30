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
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Pageant;
using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// Plink in pipe mode always carries -batch, right after -no-antispoof, whatever else the launch
/// carries: a prompt Plink cannot show on its windowless console must end the session, not hang it.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class PlinkAlwaysBatchArgumentsTests : IDisposable
{
    // The stored-password test protects a password through the process-global protector: pinned
    // to the no-vault baseline so a writer scheduled before this class cannot leave it locked.
    private readonly CredentialProtectorStateScope _scope = new();

    private static readonly byte[] KeyBlob = SshHandlerAgentKeyTests.Blob("ssh-ed25519", 1);

    public void Dispose() => _scope.Dispose();

    private const string BatchShape = "-no-antispoof -batch ";

    public static TheoryData<string?, string?, string?, string?> LaunchShapes => new()
    {
        { null, null, null, null },
        { "id.ppk", null, null, null },
        { null, "agent.pub", null, null },
        { null, null, "pw.txt", null },
        { null, null, null, "session" },
        { "id.ppk", null, "pw.txt", "session" },
        { null, "agent.pub", "pw.txt", "session" },
    };

    [Theory]
    [MemberData(nameof(LaunchShapes))]
    public void EveryLaunchShape_CarriesBatchExactlyOnce_RightAfterNoAntispoof(
        string? keyPath,
        string? agentPublicKeyFilePath,
        string? passwordFilePath,
        string? sizeSessionName)
    {
        string args = SshHandler.BuildPipeModeArguments(
            keyPath,
            compression: true,
            agentForwarding: true,
            x11Forwarding: false,
            port: 22,
            target: "operator@server01",
            hostKeyFingerprint: "SHA256:abc",
            passwordFilePath: passwordFilePath,
            sizeSessionName: sizeSessionName,
            agentPublicKeyFilePath: agentPublicKeyFilePath);

        Assert.Equal(1, Regex.Count(args, "-batch", RegexOptions.CultureInvariant));
        Assert.Contains(BatchShape, args, StringComparison.Ordinal);
        Assert.Equal(passwordFilePath is not null, args.Contains("-pwfile", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThePasswordRetryLaunch_WithAStoredPassword_IsBatchAndKeepsThePasswordFile()
    {
        using SshHandlerPlinkAgentOnlyTests.PlinkPromptHarness harness =
            await SshHandlerPlinkAgentOnlyTests.PlinkPromptHarness.CreateAsync(
                [new SshHandlerAgentKeyTests.FakeAgent(
                    PageantAgent.AgentName,
                    [new SshHandlerAgentKeyTests.FakeKey("a", KeyBlob)])],
                answer: null);

        ConnectionResult result = await harness.ConnectViaPlinkAsync(
            server => server.SshPasswordEncrypted = CredentialProtector.Protect("stored-secret"));
        try
        {
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains(BatchShape, harness.LastArguments, StringComparison.Ordinal);
            Assert.Contains("-pwfile", harness.LastArguments, StringComparison.Ordinal);
            Assert.Equal("stored-secret", Assert.Single(harness.PasswordFileContents));
        }
        finally
        {
            (result.Session as TerminalSessionResult)?.Session.Dispose();
        }
    }
}
