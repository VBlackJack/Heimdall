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
/// A server that asks for a password the check does not send (PostgreSQL, VNC) has nothing tested
/// behind it: its row is "Not tested", never an error, and the summary never says a check failed.
/// </summary>
public class DefaultCredentialPasswordNotSentRowTests
{
    private static CredTestResultDto PasswordRow(string service, int port, bool stopsPort)
    {
        CredCheckResult verdict = CredCheckResult.NotTested(
            CredCheckNotTestedReason.PasswordNotSent, null, stopsPort);
        return new CredTestResultDto
        {
            Service = service,
            Port = port,
            Username = "root",
            Password = "root",
            Status = DefaultCredentialEngine.ToTestStatus(verdict),
            ErrorDetail = "password-not-sent-detail",
            ConnectionFailed = stopsPort,
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APasswordRequest_IsNotSupported_NotAnError(bool stopsPort)
    {
        CredCheckResult verdict = CredCheckResult.NotTested(
            CredCheckNotTestedReason.PasswordNotSent, null, stopsPort);

        Assert.Equal(CredTestStatus.NotSupported, DefaultCredentialEngine.ToTestStatus(verdict));
    }

    [Fact]
    public void TheSummary_NeverSaysACheckFailed_AndIsTheNotClearedHead()
    {
        CredTestResultDto[] rows = [PasswordRow("PostgreSQL", 5432, stopsPort: false), PasswordRow("VNC", 5900, stopsPort: true)];

        string summary = DefaultCredentialEngine.BuildSummaryText(rows, static key => key);

        Assert.Equal("ToolDefCredNoDefaultsPartial", summary);
        Assert.DoesNotContain("ErrorPorts", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolDefCredNoDefaults ", summary, StringComparison.Ordinal);
    }
}
