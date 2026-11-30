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
/// A check that ended with status Error (other than a refused host key) stops the scan summary from
/// saying that every tested service appears secured, and names the port.
/// </summary>
public class DefaultCredentialSummaryErrorRowsTests
{
    [Fact]
    public void AnErrorRow_WithNoDefaults_ReplacesTheSecuredHeadAndNamesThePort()
    {
        var results = new List<CredTestResultDto> { Make("MySQL", 3306, CredTestStatus.Error) };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head error-one 3306.", summary);
    }

    [Fact]
    public void APortWithAChangedRowAndAnErrorRow_IsStillNamed()
    {
        var results = new List<CredTestResultDto>
        {
            Make("MySQL", 3306, CredTestStatus.Changed),
            Make("MySQL", 3306, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head error-one 3306.", summary);
    }

    [Fact]
    public void ErrorPorts_AreListedOnceEachInAscendingOrder_WithThePluralWording()
    {
        var results = new List<CredTestResultDto>
        {
            Make("HTTP", 443, CredTestStatus.Error),
            Make("HTTP", 80, CredTestStatus.Error),
            Make("HTTP", 80, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head error-many 80, 443.", summary);
    }

    [Fact]
    public void ARefusedHostKeyPort_IsNotListedAgainAsAnErrorPort()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
            Make("MySQL", 3306, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head nottested-one 22. error-one 3306.", summary);
    }

    [Fact]
    public void APortWithBothARefusedAndAPlainErrorRow_IsOnlyInTheHostKeySentence()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 22, CredTestStatus.Error),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head nottested-one 22.", summary);
    }

    [Fact]
    public void WhenDefaultsAreFound_TheErrorSentenceIsAppended()
    {
        var results = new List<CredTestResultDto>
        {
            Make("FTP", 21, CredTestStatus.Default),
            Make("MySQL", 3306, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("1 default on 1 service error-one 3306.", summary);
    }

    [Fact]
    public void AServiceThatCannotBeTested_KeepsThePartialHead_AndTheErrorPortIsStillNamed()
    {
        var results = new List<CredTestResultDto>
        {
            Make("MySQL", 3306, CredTestStatus.NotSupported),
            Make("PostgreSQL", 5432, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("partial-head error-one 5432.", summary);
    }

    [Fact]
    public void WithOnlyChangedRows_TheSecuredHeadIsKept()
    {
        var results = new List<CredTestResultDto> { Make("MySQL", 3306, CredTestStatus.Changed) };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("secured-head", summary);
    }

    [Fact]
    public void TheErrorSentence_ComesAfterBothHostKeySentences()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
            Make("SSH", 2222, CredTestStatus.Changed),
            Make("SSH", 2222, CredTestStatus.Error, hostKeyRefused: true),
            Make("MySQL", 3306, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("refused-head nottested-one 22. partly-one 2222. error-one 3306.", summary);
    }

    private static CredTestResultDto Make(string service, int port, CredTestStatus status, bool hostKeyRefused = false)
        => new()
        {
            Service = service,
            Port = port,
            Username = "root",
            Password = "root",
            Status = status,
            HostKeyRefused = hostKeyRefused,
        };

    private static string Localize(string key)
    {
        return key switch
        {
            "ToolDefCredSummary" => "{0} on {1}",
            "ToolDefCredSummaryCredentials" => "{0} defaults",
            "ToolDefCredSummaryCredentialsOne" => "{0} default",
            "ToolDefCredSummaryServices" => "{0} services",
            "ToolDefCredSummaryServicesOne" => "{0} service",
            "ToolDefCredNoDefaults" => "secured-head",
            "ToolDefCredNoDefaultsPartial" => "partial-head",
            "ToolDefCredNoDefaultsRefused" => "refused-head",
            "ToolDefCredSummaryHostKeyNotTestedOne" => "nottested-one {0}.",
            "ToolDefCredSummaryHostKeyNotTested" => "nottested-many {0}.",
            "ToolDefCredSummaryHostKeyPartlyTestedOne" => "partly-one {0}.",
            "ToolDefCredSummaryHostKeyPartlyTested" => "partly-many {0}.",
            "ToolDefCredSummaryErrorPortsOne" => "error-one {0}.",
            "ToolDefCredSummaryErrorPorts" => "error-many {0}.",
            _ => key,
        };
    }
}
