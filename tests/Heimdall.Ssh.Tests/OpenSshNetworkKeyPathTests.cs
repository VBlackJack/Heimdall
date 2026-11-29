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

namespace Heimdall.Ssh.Tests;

public sealed class OpenSshNetworkKeyPathTests
{
    private const string KnownHosts = @"C:\temp\kh.txt";

    private static OpenSshLaunchSpec Spec() => new()
    {
        Host = "prod.example.com",
        Username = "alice",
        EphemeralKnownHostsPath = KnownHosts,
    };

    public static TheoryData<bool, string> NetworkPaths()
    {
        string[] paths = [@"\\srv\share\id", "//srv/share/id", @"\\?\C:\keys\id", @"\??\C:\keys\id"];
        TheoryData<bool, string> data = [];
        foreach (bool isKey in new[] { true, false })
        {
            foreach (string path in paths)
            {
                data.Add(isKey, path);
            }
        }

        return data;
    }

    private static OpenSshLaunchSpec With(bool isKey, string path) =>
        isKey ? Spec() with { KeyPath = path } : Spec() with { CertificatePath = path };

    [Theory]
    [MemberData(nameof(NetworkPaths))]
    public void ANetworkOrDevicePath_RefusesTheLaunch(bool isKey, string path)
    {
        OpenSshLaunchException ex = Assert.Throws<OpenSshLaunchException>(
            () => OpenSshLaunchBuilder.Build(With(isKey, path)));

        Assert.Equal(OpenSshLaunchFailure.NetworkPathNotAllowed, ex.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALocalRootedPath_IsStillAccepted(bool isKey)
    {
        OpenSshLaunchPlan plan = OpenSshLaunchBuilder.Build(With(isKey, @"C:\keys\id"));

        Assert.Contains(plan.Arguments, a => a.Contains(@"C:\keys\id", StringComparison.Ordinal));
    }
}
