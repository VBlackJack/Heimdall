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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.TestSupport;
using Renci.SshNet;

namespace Heimdall.App.Tests;

/// <summary>A silent agent met while opening a tunnel or a tool route.</summary>
public sealed class SshAgentTunnelTimeoutTests
{
    private const string Loopback = "127.0.0.1";

    [Fact]
    public async Task ATunnel_SaysThatTheAgentDidNotAnswer()
    {
        LocalizationManager localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var silent = new SshAgentTimeoutException(new TimeoutException());

        TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(silent, () => { }, isChained: false);

        Assert.Equal(SshFailureCode.AuthTimeout, built.FailureCode);
        Assert.Equal(
            localizer["ErrorSshAgentSignTimeout"],
            TunnelFailureMessageResolver.Localize(built, localizer).ErrorMessage);
        Assert.Equal(
            localizer["ErrorSshAgentSignTimeout"],
            TunnelFailureMessageResolver.DescribeException(new InvalidOperationException("outer", silent), localizer));
    }

    [Fact]
    public async Task TheToolGateway_HandsItsTokenToTheHandshake()
    {
        TestHostAuthority authority = new();
        using FakeSshCertificateServer server = new(key => authority.Certify(key, Loopback));
        HostKeyStore store = new();
        store.AddCertAuthority("*", authority.Fingerprint);
        using CancellationTokenSource cancellation = new();
        CancellationToken seen = default;
        SshConnectionParams hop = new() { Host = Loopback, Port = server.Port, Username = "audit", Password = "not-used" };

        await Record.ExceptionAsync(() => ToolGatewayConnector.ConnectCoreAsync(
            [hop], new HostKeyTrustService(store), new LocalizationManager(), 30, cancellation.Token,
            createClient: (parameters, _) =>
            {
                SshClient client = SshConnectionFactory.CreateSshClient(parameters);
                client.HostKeyReceived += (_, _) => seen = SshAgentSignCancellation.Current;
                return client;
            },
            hostKeyStore: store));

        Assert.Equal(cancellation.Token, seen);
    }
}
