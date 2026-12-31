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

namespace Heimdall.App.Tests;

public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task RunConnectionPipelineAsync_ExternalRdpLaunch_KeepsTheConnectWarningInTheStatus()
    {
        using TestHarness harness = TestHarness.Create();
        ControlledProtocolHandler rdpHandler = harness.GetHandler("RDP");
        ServerProfileDto server = harness.CreateServer("RDP");
        rdpHandler.Result.SetResult(new ConnectionResult(true, null, null, Warning: "password not handed over"));

        await harness.RunPipelineAsync(server, "session-rdp-external-warning").WaitAsync(TestTimeout);

        Assert.Contains("password not handed over", harness.Main.StatusText, StringComparison.Ordinal);
    }
}
