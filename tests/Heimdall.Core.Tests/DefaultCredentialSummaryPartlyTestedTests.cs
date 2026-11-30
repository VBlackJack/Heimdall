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
/// A port whose host key was refused after some of its credentials were already tried is said to
/// be partly tested, not untested: "no credential was sent" would be false for it.
/// </summary>
public class DefaultCredentialSummaryPartlyTestedTests
{
    private const string NotTestedOne = "ToolDefCredSummaryHostKeyNotTestedOne";
    private const string NotTestedMany = "ToolDefCredSummaryHostKeyNotTested";
    private const string PartlyOne = "ToolDefCredSummaryHostKeyPartlyTestedOne";
    private const string PartlyMany = "ToolDefCredSummaryHostKeyPartlyTested";

    [Fact]
    public void ARefusedPortWithAChangedRow_IsPartlyTested_AndTheHeadIsTheRefusedOne()
    {
        var results = new List<CredTestResultDto>
        {
            Make(22, CredTestStatus.Changed),
            Make(22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("ToolDefCredNoDefaultsRefused partly-one 22.", summary);
    }

    [Fact]
    public void OnlyThePortWithNoTestedRow_IsListedAsNotTested()
    {
        var results = new List<CredTestResultDto>
        {
            Make(22, CredTestStatus.Default),
            Make(22, CredTestStatus.Error, hostKeyRefused: true),
            Make(2222, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("1 default on 1 service nottested-one 2222. partly-one 22.", summary);
    }

    [Fact]
    public void TwoPartlyTestedPorts_UseThePluralKey()
    {
        var results = new List<CredTestResultDto>
        {
            Make(22, CredTestStatus.Changed),
            Make(22, CredTestStatus.Error, hostKeyRefused: true),
            Make(2222, CredTestStatus.Changed),
            Make(2222, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Equal("ToolDefCredNoDefaultsRefused partly-many 22, 2222.", summary);
    }

    private static CredTestResultDto Make(int port, CredTestStatus status, bool hostKeyRefused = false)
        => new()
        {
            Service = "SSH",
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
            NotTestedOne => "nottested-one {0}.",
            NotTestedMany => "nottested-many {0}.",
            PartlyOne => "partly-one {0}.",
            PartlyMany => "partly-many {0}.",
            _ => key,
        };
    }
}
