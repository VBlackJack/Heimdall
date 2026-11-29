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
using Heimdall.App.Services.Handlers;
using Heimdall.Terminal;

namespace Heimdall.App.Tests;

/// <summary>
/// The "confirm agent signing" setting only reaches the built-in SSH client: every other transport,
/// and any forwarded agent, signs without the prompt, and the profile has to say so.
/// </summary>
public sealed class AgentConfirmCoverageTests
{
    [Theory]
    [InlineData(false, "SSH", "Direct", false, false)]
    [InlineData(false, "SSH", "PlinkPipe", true, false)]
    [InlineData(true, "SSH", "Direct", false, false)]
    [InlineData(true, "SSH", "NativeOpenSsh", false, true)]
    [InlineData(true, "SSH", "PlinkPipe", false, true)]
    [InlineData(true, "SSH", "ExternalPutty", false, true)]
    [InlineData(true, "SSH", "Direct", true, true)]
    [InlineData(true, "SFTP", "PlinkPipe", true, false)]
    [InlineData(true, "RDP", "Direct", true, false)]
    public void IsUncovered_Matrix(
        bool confirmOn,
        string connectionType,
        string path,
        bool forwarding,
        bool expected)
    {
        Assert.Equal(
            expected,
            AgentConfirmCoverage.IsUncovered(confirmOn, connectionType, Enum.Parse<SshResolvedPath>(path), forwarding));
    }

    [Theory]
    [InlineData("Embedded", false, "Direct")]
    [InlineData(null, false, "Direct")]
    [InlineData("Embedded", true, "PlinkPipe")]
    [InlineData("External", false, "ExternalPutty")]
    [InlineData("external", true, "ExternalPutty")]
    [InlineData("OpenSsh", false, "NativeOpenSsh")]
    public void PredictPath_FollowsTheModeAndForwarding(string? mode, bool forwarding, string expected)
    {
        Assert.Equal(Enum.Parse<SshResolvedPath>(expected), AgentConfirmCoverage.PredictPath(mode, forwarding));
    }

    [Fact]
    public void ConnectedPath_EmbeddedTerminalSession_IsPlink()
    {
        TerminalSessionResult terminal = new(new InertTerminalSession());

        Assert.Equal(SshResolvedPath.PlinkPipe, AgentConfirmCoverage.ConnectedPath("Embedded", terminal));
        Assert.Equal(SshResolvedPath.Direct, AgentConfirmCoverage.ConnectedPath("Embedded", null));
        Assert.Equal(SshResolvedPath.ExternalPutty, AgentConfirmCoverage.ConnectedPath("External", null));
        Assert.Equal(SshResolvedPath.NativeOpenSsh, AgentConfirmCoverage.ConnectedPath("OpenSsh", terminal));
    }

    /// <summary>A terminal session that does nothing; only its type matters here.</summary>
    internal sealed class InertTerminalSession : ITerminalSession
    {
        public event Action<ReadOnlyMemory<byte>>? DataReceived
        {
            add { }
            remove { }
        }

        public event Action<int>? ProcessExited
        {
            add { }
            remove { }
        }

        public bool IsRunning => true;

        public int? ProcessId => 1;

        public Dictionary<string, string>? EnvironmentVariables { get; set; }

        public Task StartAsync(
            string executable,
            string arguments,
            int columns = 80,
            int rows = 24,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public void Write(ReadOnlySpan<byte> data)
        {
        }

        public void Write(string text)
        {
        }

        public void Resize(int columns, int rows)
        {
        }

        public void Kill()
        {
        }

        public void Dispose()
        {
        }
    }
}
