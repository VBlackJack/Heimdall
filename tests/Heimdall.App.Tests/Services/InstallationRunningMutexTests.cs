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

using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests.Services;

/// <summary>
/// The mutex Setup looks for. Every test uses its own name: the real one belongs to whatever
/// installed Heimdall runs on this machine.
/// </summary>
public sealed class InstallationRunningMutexTests
{
    private static string UniqueName() => @"Global\Heimdall-Running-Test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void TryHold_CopyNotInstalledInPlace_CreatesNothing()
    {
        string name = UniqueName();

        using InstallationRunningMutex? held = InstallationRunningMutex.TryHold(name, installedInPlace: false);

        Assert.Null(held);
        Assert.False(Exists(name));
    }

    [Fact]
    public void TryHold_InstalledCopy_HoldsTheMutexUntilDisposed()
    {
        string name = UniqueName();

        InstallationRunningMutex? held = InstallationRunningMutex.TryHold(name, installedInPlace: true);

        Assert.NotNull(held);
        Assert.True(Exists(name));
        held.Dispose();
        Assert.False(Exists(name));
    }

    [Fact]
    public void TryHold_InstalledCopy_LetsEveryAccountOpenIt()
    {
        string name = UniqueName();

        using InstallationRunningMutex? held = InstallationRunningMutex.TryHold(name, installedInPlace: true);

        using Mutex opened = MutexAcl.OpenExisting(name, MutexRights.ReadPermissions);
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, domainSid: null);
        MutexAccessRule rule = Assert.Single(
            opened.GetAccessControl()
                .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<MutexAccessRule>());
        Assert.Equal(everyone, rule.IdentityReference);
        Assert.Equal(MutexRights.Synchronize, rule.MutexRights);
    }

    [Fact]
    public void TryHold_SecondCopy_KeepsTheMutexAliveAfterTheFirstExits()
    {
        string name = UniqueName();
        InstallationRunningMutex? first = InstallationRunningMutex.TryHold(name, installedInPlace: true);
        using InstallationRunningMutex? second = InstallationRunningMutex.TryHold(name, installedInPlace: true);
        Assert.NotNull(first);
        Assert.NotNull(second);

        first.Dispose();

        Assert.True(Exists(name));
    }

    /// <summary>
    /// A startup that stopped creating the mutex would leave every test above green and the
    /// directive in the Setup script looking for nothing.
    /// </summary>
    [Fact]
    public void Startup_HoldsTheMutexTheSetupScriptNames()
    {
        string startup = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Heimdall.App", "App.xaml.cs"));

        // The block that builds the services, with each call on one line.
        string logic = Regex.Replace(ViewSource.WithoutCommentsAndLiterals(startup), @"(?<=[(,=])\s+", " ")
            .Replace("( ", "(", StringComparison.Ordinal);
        string block = ViewSource.HandlerBody(logic, "var splash = CreateSplashWindow();");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                block,
                "_installationRunningMutex = InstallationRunningMutex.TryHold(UpdateSource.RunningMutexName, "
                    + "_serviceProvider.GetRequiredService<IVariantDetector>().IsInstalledInPlace());"),
            "the startup does not hold the mutex the Setup script names");
    }

    private static bool Exists(string name)
    {
        if (!MutexAcl.TryOpenExisting(name, MutexRights.Synchronize, out Mutex? opened))
        {
            return false;
        }

        opened.Dispose();
        return true;
    }

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Heimdall.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new DirectoryNotFoundException("Cannot find the repository root.");
    }
}
