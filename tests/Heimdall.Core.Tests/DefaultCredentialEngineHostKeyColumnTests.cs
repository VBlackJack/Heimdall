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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// The host key fingerprint a scan recorded is exported as a trailing CSV column: the columns that
/// were there keep their place, so a script reading the export by position is not broken.
/// </summary>
public class DefaultCredentialEngineHostKeyColumnTests
{
    private const string Fingerprint = "SHA256:abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";

    [Fact]
    public void BuildCsvExport_AppendsTheHostKeyColumnAfterTheDetailColumn()
    {
        var results = new List<CredTestResultDto>
        {
            new()
            {
                Service = "SSH",
                Port = 22,
                Username = "root",
                Password = "root",
                Status = CredTestStatus.Changed,
                HostKeyFingerprint = Fingerprint,
            },
        };

        string[] lines = DefaultCredentialEngine.BuildCsvExport(results, key => key)
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            "ToolDefCredColService,ToolDefCredColPort,ToolDefCredColUser,ToolDefCredColPass,ToolDefCredColStatus,ToolDefCredColDetail,ToolDefCredColHostKey",
            lines[0]);
        Assert.EndsWith($",\"{Fingerprint}\"", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("\"SSH\",22,\"root\",\"root\",", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildCsvExport_LeavesTheHostKeyColumnEmptyForAServiceWithoutOne()
    {
        var results = new List<CredTestResultDto>
        {
            new()
            {
                Service = "FTP",
                Port = 21,
                Username = "admin",
                Password = "admin",
                Status = CredTestStatus.Changed,
            },
        };

        string[] lines = DefaultCredentialEngine.BuildCsvExport(results, key => key)
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.EndsWith(",\"\"", lines[1], StringComparison.Ordinal);
    }
}
