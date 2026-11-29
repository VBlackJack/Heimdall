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
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// The warning a connection ends with is kept for the connected status. A connection whose session
/// never reaches that status must not leave it behind.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task RunConnectionPipelineAsync_FailedMaterialization_DoesNotLeaveTheConnectWarningBehind()
    {
        const string SessionId = "session-ssh-warning-discard";
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler sshHandler = harness.GetHandler("SSH");
        ServerProfileDto server = harness.CreateServer("SSH");
        server.SshMode = "External";
        harness.EmbeddedSessionManager.CreateHostControlBehavior = (_, _) =>
            throw new InvalidOperationException("host creation failed");
        sshHandler.Result.SetResult(new ConnectionResult(
            true,
            null,
            new TerminalSessionResult(new AgentConfirmCoverageTests.InertTerminalSession()),
            Warning: "kept for the status"));

        BulkConnectOutcome outcome = await harness.RunPipelineAsync(server, SessionId).WaitAsync(TestTimeout);

        Assert.Equal(BulkConnectOutcomeStatus.ConnectionFailed, outcome.Status);
        Assert.Null(harness.Main.ServerList.ConnectionService.TakeConnectWarning(SessionId));
    }
}
