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

using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>
/// An imported RemoteForward is kept, and the import preview lists it as one the first connection
/// asks about, at the line of the directive that won.
/// </summary>
public sealed class OpenSshConfigRemoteForwardConsentTests
{
    [Fact]
    public void Parse_RemoteForward_ListsItInThePreviewAtItsLine()
    {
        var result = OpenSshConfigParser.Parse(
            "Host app\n  HostName 10.0.0.1\n  RemoteForward 2222 127.0.0.1:8080\n");

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(2222, candidate.RemoteForwardBindPort);
        Assert.Equal(8080, candidate.RemoteForwardLocalPort);

        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Code == OpenSshDiagnosticCode.RemoteForwardNeedsConsent);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal(3, diagnostic.LineNumber);
        Assert.Equal("app: 2222 -> 127.0.0.1:8080", diagnostic.Context);
    }

    [Fact]
    public void Parse_NoRemoteForward_ListsNothing()
    {
        var result = OpenSshConfigParser.Parse("Host app\n  HostName 10.0.0.1\n");

        Assert.DoesNotContain(
            result.Diagnostics,
            item => item.Code == OpenSshDiagnosticCode.RemoteForwardNeedsConsent);
    }

    [Fact]
    public void Parse_RemoteForwardFromHostStar_ListsOneLinePerHost()
    {
        var result = OpenSshConfigParser.Parse(
            "Host *\n  RemoteForward 2222 127.0.0.1:8080\nHost one\n  HostName 10.0.0.1\nHost two\n  HostName 10.0.0.2\n");

        string[] contexts = result.Diagnostics
            .Where(item => item.Code == OpenSshDiagnosticCode.RemoteForwardNeedsConsent)
            .Select(item => item.Context ?? string.Empty)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["one: 2222 -> 127.0.0.1:8080", "two: 2222 -> 127.0.0.1:8080"], contexts);
    }
}
