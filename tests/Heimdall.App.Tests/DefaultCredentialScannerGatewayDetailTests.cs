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

using Heimdall.Core.Configuration;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The detail of a check that failed on the gateway route is a fixed localized sentence: an
/// exception message can carry the whole remote command line, and with it the password.
/// </summary>
public class DefaultCredentialScannerGatewayDetailTests
{
    [Fact]
    public async Task AGatewayCheckThatFails_ReportsAFixedSentence_NeverTheExceptionMessage()
    {
        using var closed = new ClosedLoopbackPort();
        var gateway = new SshGatewayDto { Host = CredentialScanTestScanner.Loopback, Port = closed.Port };
        var scanner = CredentialScanTestScanner.Create(gateway);

        CredTestResultDto result = await scanner.TestCredentialAsync(
            "10.0.0.5", 3306, "MySQL", "root", "hunter2", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.False(result.ConnectionFailed);
        Assert.StartsWith(Heimdall.App.Services.DefaultCredentialScanner.CheckFailedDetailKey + "|MySQL|", result.ErrorDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("--password", result.ErrorDetail, StringComparison.Ordinal);

        var masked = new CredTestResultDto
        {
            Service = result.Service,
            Port = result.Port,
            Username = result.Username,
            Password = "***",
            Status = result.Status,
            ErrorDetail = result.ErrorDetail,
        };
        Assert.DoesNotContain("--password", DefaultCredentialEngine.BuildReportText([masked]), StringComparison.Ordinal);
        Assert.DoesNotContain("--password", DefaultCredentialEngine.BuildCsvExport([masked]), StringComparison.Ordinal);
    }
}
