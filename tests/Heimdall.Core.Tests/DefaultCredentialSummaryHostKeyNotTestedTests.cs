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
/// The scan summary says when an SSH service was not tested because its host key was not accepted:
/// no credential was sent, so "all tested services appear secured" must not stand alone.
/// </summary>
public class DefaultCredentialSummaryHostKeyNotTestedTests
{
    private const string OneKey = "ToolDefCredSummaryHostKeyNotTestedOne";
    private const string ManyKey = "ToolDefCredSummaryHostKeyNotTested";

    [Fact]
    public void ARefusedPort_WithNoDefaults_NamesThePortInsteadOfClearingTheServices()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 22, CredTestStatus.Changed),
            Make("SSH", 2222, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("No defaults among the checks that ran. SSH on port 2222 not tested.", summary);
    }

    [Fact]
    public void ARefusedPort_WithDefaults_AppendsTheSentence()
    {
        var results = new List<CredTestResultDto>
        {
            Make("FTP", 21, CredTestStatus.Default),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("1 default on 1 service SSH on port 22 not tested.", summary);
    }

    [Fact]
    public void TwoRefusedPorts_UseThePluralWording_WithTheSortedDistinctPortList()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 2222, CredTestStatus.Error, hostKeyRefused: true),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.EndsWith("SSH on ports 22, 2222 not tested.", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorThatIsNotAHostKeyRefusal_DoesNotSaySoAndDoesNotClearTheService()
    {
        var results = new List<CredTestResultDto>
        {
            Make("SSH", 22, CredTestStatus.Error),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("No defaults among the checks that ran. Port 22 not fully tested.", summary);
    }

    [Fact]
    public void ARefusedPortAndAServiceThatCannotBeTested_BothAreSaid()
    {
        var results = new List<CredTestResultDto>
        {
            Make("MySQL", 3306, CredTestStatus.NotSupported),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("ToolDefCredNoDefaultsPartial SSH on port 22 not tested.", summary);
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
            "ToolDefCredNoDefaults" => "No defaults found",
            "ToolDefCredNoDefaultsRefused" => "No defaults among the checks that ran.",
            OneKey => "SSH on port {0} not tested.",
            ManyKey => "SSH on ports {0} not tested.",
            "ToolDefCredSummaryErrorPortsOne" => "Port {0} not fully tested.",
            "ToolDefCredSummaryErrorPorts" => "Ports {0} not fully tested.",
            _ => key,
        };
    }
}
