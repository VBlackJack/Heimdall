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

using System.Runtime.Versioning;
using Heimdall.App.ViewModels;

namespace Heimdall.App.Tests;

/// <summary>
/// The SSH key status lines of the server list show a fixed localized sentence when a command
/// throws, never the exception's own text.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ServerListSshKeyFailureTextTests
{
    private const string Sentinel = "RAW-LIBRARY-TEXT-C:\\Users\\someone\\secret-host";

    [Fact]
    public async Task AFailureWithATargetHost_DoesNotShowTheExceptionText()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = ServerListViewModel.DescribeSshKeyCommandFailure(
            new InvalidOperationException(Sentinel), localizer, "app1.internal");

        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureWithoutATargetHost_DoesNotShowTheExceptionText()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = ServerListViewModel.DescribeSshKeyCommandFailure(
            new InvalidOperationException(Sentinel), localizer, null);

        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
    }
}
