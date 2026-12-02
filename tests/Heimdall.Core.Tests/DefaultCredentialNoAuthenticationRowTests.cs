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
/// An HTTP page that answers without authentication has no login to test: its row is "Not tested",
/// never an error, and it is still not a pass.
/// </summary>
public class DefaultCredentialNoAuthenticationRowTests
{
    private const string NotTestedLabelKey = "ToolDefCredStatusNotSupported";

    // The port stop (ConnectionFailed) of this row is covered by the App test
    // AnHttpServerThatAnswers200ToEverything_IsNotTested_AndStopsThePort.
    private static CredTestResultDto OpenPageRow()
    {
        CredCheckResult verdict = CredCheckResult.NotTested(
            CredCheckNotTestedReason.NoAuthenticationRequired, null, stopsPort: true);
        return new CredTestResultDto
        {
            Service = "HTTP",
            Port = 8080,
            Username = "admin",
            Password = "admin",
            Status = DefaultCredentialEngine.ToTestStatus(verdict),
            ErrorDetail = "no-auth-detail",
            ConnectionFailed = true,
        };
    }

    [Fact]
    public void ThePageThatAnswersWithoutAuthentication_IsNotSupported_NotAnError()
    {
        CredTestResultDto row = OpenPageRow();

        Assert.Equal(CredTestStatus.NotSupported, row.Status);
        Assert.Equal("no-auth-detail", DefaultCredentialEngine.ResultDetail(row, static key => key));
    }

    [Fact]
    public void TheSummary_NeverSaysACheckFailed_AndIsTheNotClearedHead()
    {
        string summary = DefaultCredentialEngine.BuildSummaryText([OpenPageRow()], static key => key);

        Assert.Equal("ToolDefCredNoDefaultsPartial", summary);
        Assert.DoesNotContain("ErrorPorts", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolDefCredNoDefaults ", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheReportAndTheCsv_ShowTheNotTestedLabel_InTheStatusColumn()
    {
        CredTestResultDto row = OpenPageRow();

        string report = DefaultCredentialEngine.BuildReportText([row], static key => key);
        string csv = DefaultCredentialEngine.BuildCsvExport([row], static key => key);

        Assert.Contains(NotTestedLabelKey, report, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolDefCredStatusError", report, StringComparison.Ordinal);
        Assert.Contains("\"" + NotTestedLabelKey + "\"", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolDefCredStatusError", csv, StringComparison.Ordinal);
    }
}
