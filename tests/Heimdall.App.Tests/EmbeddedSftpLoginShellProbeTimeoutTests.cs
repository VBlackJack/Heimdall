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

using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The login shell probe of the sudo connection carries a finite bound: SSH.NET leaves a command's
/// timeout infinite, and the sudo delete passes no token, so nothing else could end a probe that
/// the server accepted and never answered. Read from source, as for the other sudo commands, since
/// reaching the probe needs an authenticated client against a real server.
/// </summary>
public sealed class EmbeddedSftpLoginShellProbeTimeoutTests
{
    private const string ClientSignature =
        "internal async Task<Renci.SshNet.SshClient> CreateSudoSshClientAsync(";

    private const string BoundStatement = "probeCommand.CommandTimeout = SudoCommandTimeout;";

    [Fact]
    public void TheProbeCommandIsBoundedBeforeItRuns()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "EmbeddedSftpViewModel.cs"),
            ClientSignature);

        SourceStatements.AssertStatementChain(
            logic,
            "try",
            "await _sudoLoginShellCheck.EnsureSupportedAsync(",
            BoundStatement);

        int bound = logic.IndexOf(BoundStatement, StringComparison.Ordinal);
        int run = logic.IndexOf("probeCommand.ExecuteAsync(", StringComparison.Ordinal);
        Assert.True(bound >= 0 && run > bound, "the probe runs before its bound is set.");
    }
}
