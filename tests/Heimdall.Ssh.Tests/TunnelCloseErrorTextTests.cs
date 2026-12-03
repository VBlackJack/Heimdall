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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// What the tunnel manager relays when closing a tunnel fails: the exception type only, never
/// the exception text, which can carry a host, a path or library English.
/// </summary>
public sealed class TunnelCloseErrorTextTests
{
    private const string SecretText = "secret-host.internal refused: C:\\Users\\someone\\key.pem";

    // Proved against the mutant that relays ex.Message again: the relayed error is then the
    // secret text and this goes red.
    [Fact]
    public void AFailingClose_RelaysTheExceptionTypeNotItsText()
    {
        using TunnelManager manager = new();
        int? closedPort = null;
        string? closedError = null;
        manager.TunnelClosed += (port, error) =>
        {
            closedPort = port;
            closedError = error;
        };
        TunnelInfo info = new(
            ServerName: "gw",
            LocalPort: 45901,
            RemoteHost: "target",
            RemotePort: 3389,
            StartedAt: DateTime.UtcNow,
            IsAlive: true);
        Assert.True(manager.TryRegisterExternalTunnel(info, new ThrowingHandle(), () => true));

        manager.ForceCloseTunnel(45901);

        Assert.Equal(45901, closedPort);
        Assert.Equal(nameof(InvalidOperationException), closedError);
        Assert.DoesNotContain("secret-host", closedError, StringComparison.Ordinal);
    }

    private sealed class ThrowingHandle : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(SecretText);
    }
}
