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
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>A port read without TLS is asked to redirect to HTTPS, never for an HSTS header.</summary>
/// <remarks>Without a localizer the engine returns the keys, so the assertions name them.</remarks>
public sealed class SecNumCloudPlainHttpHeaderTests
{
    private const int HttpPort = 80;
    private const int HttpsPort = 443;
    private const string Ip = "10.0.0.1";
    private const string NoRedirectKey = "AuditEvidenceNoHttpsRedirect";
    private const string NoHttpsPortKey = "AuditEvidenceRedirectNoHttpsPort";

    [Theory]
    [InlineData("https://host.example.com/")]
    [InlineData("HTTPS://host.example.com/")]
    public async Task Net03_APlainPortThatRedirectsToHttps_Passes(string location)
    {
        AuditCheck check = await RunAsync(
            port => port == HttpPort ? Headers(("Location", location)) : AllRequired(),
            HttpPort, HttpsPort);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Empty(check.Evidence);
    }

    [Fact]
    public async Task Net03_ARedirectWithNoHttpsPortFound_PassesAndSaysSo()
    {
        AuditCheck check = await RunAsync(_ => Headers(("Location", "https://host.example.com/")), HttpPort);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Equal(NoHttpsPortKey, Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Net03_APlainPortThatDoesNotRedirect_FailsWithoutAskingForHsts()
    {
        AuditCheck check = await RunAsync(_ => Headers(("Location", "http://host.example.com/")), HttpPort);

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Contains(check.Evidence, e => e.Detail == NoRedirectKey);
        Assert.DoesNotContain(
            check.Evidence, e => e.Detail.Contains("Strict-Transport-Security", StringComparison.Ordinal));
        Assert.Equal("AuditCheckNet03SummaryFailOne", check.Summary);
    }

    private static async Task<AuditCheck> RunAsync(
        Func<int, Dictionary<string, string>> answer, params int[] ports)
    {
        var engine = new SecNumCloudAuditEngine
        {
            HttpHeadersProbe = (_, port, _, _) => Task.FromResult(answer(port)),
        };
        var check = new AuditCheck { Id = "NET-03", Name = "NET-03", SecNumCloudClause = "0" };
        var host = new HostScanResult(
            Ip, null, true, 0,
            ports.Select(p => new ServiceResult(p, true, "http", null, null, 0)).ToList(), null, []);

        await engine.CheckHttpSecurityHeadersAsync(check, [host], CancellationToken.None);
        return check;
    }

    private static Dictionary<string, string> Headers(params (string Name, string Value)[] headers) =>
        headers.ToDictionary(h => h.Name, h => h.Value, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> AllRequired() => Headers(
        ("Strict-Transport-Security", "max-age=1"),
        ("Content-Security-Policy", "default-src 'self'"),
        ("X-Frame-Options", "DENY"),
        ("X-Content-Type-Options", "nosniff"));
}
