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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The ephemeral <c>known_hosts</c> files live under the application's data root, so an instance
/// started with <c>--data-dir</c> neither writes in nor sweeps the user's own data folder.
/// </summary>
/// <remarks>
/// These tests pin the default location and the shape under a given root. That the default goes
/// through the resolver is checked by <c>LocalApplicationDataUsageGuardTests</c> in
/// Heimdall.Core.Tests.
/// </remarks>
public sealed class OpenSshKnownHostsDirectoryTests
{
    [Fact]
    public void WithoutADataDirectory_TheLocationIsTheOneOfEarlierVersions()
    {
        // Spelled out on purpose: leftovers of an earlier version are swept only if this holds.
        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Heimdall",
            "tmp",
            "openssh");

        Assert.Equal(expected, OpenSshEphemeralKnownHosts.GetDefaultDirectory());
    }

    [Fact]
    public void TheDirectory_IsInsideTheGivenDataRoot()
    {
        Assert.Equal(
            @"D:\hand-test\tmp\openssh",
            ApplicationDataPathResolver.GetOpenSshTemporaryDirectory(@"D:\hand-test"));
    }
}
