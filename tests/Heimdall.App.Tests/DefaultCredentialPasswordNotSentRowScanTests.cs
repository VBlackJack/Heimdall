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
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A server that asks for a password the scanner does not send is "Not tested" on the wire too:
/// the row is not an error, the detail says why, and VNC stops the port while PostgreSQL does not.
/// </summary>
public class DefaultCredentialPasswordNotSentRowScanTests
{
    private const int PostgresAuthenticationLength = 8;
    private const byte PostgresSaslCode = 10;
    private const byte VncAuthenticationType = 2;

    private static DefaultCredentialScanner NewScanner()
        => new(gateway: null, hostKeyTrust: null, localize: key => key + "|{0}")
        {
            VncExchangeTimeoutMs = CredentialScanTestScanner.VncExchangeTimeoutMs,
        };

    [Fact]
    public async Task APostgresSaslRequest_IsANotTestedRow_WithItsDetail_AndDoesNotStopThePort()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            byte[] request = [(byte)'R', 0, 0, 0, PostgresAuthenticationLength, 0, 0, 0, PostgresSaslCode];
            await stream.WriteAsync(request, ct);
        });

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "PostgreSQL", "postgres", "postgres", CancellationToken.None);

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|PostgreSQL", result.ErrorDetail);
    }

    [Fact]
    public async Task AVncAuthenticationType_IsANotTestedRow_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer(async (stream, ct) =>
        {
            await ScriptedTcpServer.WriteAsync(stream, "RFB 003.008\n", ct);
            await ScriptedTcpServer.ReadSomeAsync(stream, ct);
            await stream.WriteAsync(new byte[] { 1, VncAuthenticationType }, ct);
        });

        CredTestResultDto result = await NewScanner().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "VNC", "root", "root", CancellationToken.None);

        Assert.Equal(CredTestStatus.NotSupported, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.Equal(DefaultCredentialScanner.PasswordNotSentDetailKey + "|VNC", result.ErrorDetail);
    }
}
