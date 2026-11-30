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

using System.Text;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A file that belongs to another account is reported as such even when it also carries a security
/// label, so the application can offer the sudo question for it; a file the connecting user owns is
/// never reported as anything the sudo question could lift, whatever it carries.
/// </summary>
/// <remarks>
/// The string-order test runs everywhere. The run tests use the real probe text in a real POSIX
/// shell, with the tools replaced by fakes in a directory that stands in for the fixed search path.
/// </remarks>
public sealed class SftpMetadataPreflightOwnershipRoutingTests
{
    private const string Target = "srv/present.txt";

    private const string CleanTool = "#!/bin/sh\nexit 0\n";

    private const string SelfUid = "1000";

    private const string OtherUid = "1001";

    private const string LabelOutput = "# file: srv/present.txt\\nsecurity.selinux\\n";

    private const string CapabilityOutput = "srv/present.txt cap_net_raw=ep\\n";

    [Fact]
    public void TheProbeAsksAboutCapabilities_ThenTheOwner_ThenTheAttributes_ThenTheAcl()
    {
        string command = SftpMetadataPreflight.Build("/srv/app/agent");

        int capabilities = command.IndexOf("caps=$(getcap -- ", StringComparison.Ordinal);
        int owner = command.IndexOf("owner_uid=$(stat -c %u -- ", StringComparison.Ordinal);
        int attributes = command.IndexOf("xattr_raw=$(getfattr ", StringComparison.Ordinal);
        int acl = command.IndexOf("acl_raw=$(getfacl ", StringComparison.Ordinal);

        Assert.True(capabilities >= 0, "the capability question is missing");
        Assert.True(owner > capabilities, "the owner is asked before the capabilities were");
        Assert.True(attributes > owner, "the attributes are read before the owner is asked");
        Assert.True(acl > attributes, "the ACL is read before the attributes");
    }

    [Fact]
    public void OnlyAnOwnershipRefusal_IsOneThePrivilegedWriteLifts()
    {
        SftpMetadataPreflightVerdict[] lifted = Enum.GetValues<SftpMetadataPreflightVerdict>()
            .Where(SftpMetadataPreflight.IsLiftedByPrivilegedWrite)
            .ToArray();

        Assert.Equal([SftpMetadataPreflightVerdict.OwnershipNotReproducible], lifted);
        Assert.DoesNotContain(lifted, SftpMetadataPreflight.AllowsReplacement);
    }

    [PosixShellFact]
    public async Task ASecurityLabelOnAFileOfAnotherAccount_IsReportedAsOwnership()
    {
        int exit = await RunAsync(owner: OtherUid, getfattr: LabelOutput);

        Assert.Equal(SftpMetadataPreflight.OwnershipStatus, exit);
    }

    [PosixShellFact]
    public async Task ASecurityLabelOnAFileTheUserOwns_StaysARefusalForTheLabel()
    {
        int exit = await RunAsync(owner: SelfUid, getfattr: LabelOutput);

        Assert.Equal(SftpMetadataPreflight.SecurityXattrStatus, exit);
        Assert.False(
            SftpMetadataPreflight.IsLiftedByPrivilegedWrite(SftpMetadataPreflight.Classify(exit)),
            "a file the user owns must never be offered to root because of its label");
    }

    [PosixShellFact]
    public async Task CapabilitiesOnAFileOfAnotherAccount_AreReportedBeforeTheOwner()
    {
        int exit = await RunAsync(owner: OtherUid, getcap: CapabilityOutput);

        Assert.Equal(SftpMetadataPreflight.CapabilitiesStatus, exit);
    }

    [PosixShellFact]
    public async Task CapabilitiesOnAFileTheUserOwns_StayARefusal()
    {
        int exit = await RunAsync(owner: SelfUid, getcap: CapabilityOutput);

        Assert.Equal(SftpMetadataPreflight.CapabilitiesStatus, exit);
        Assert.False(SftpMetadataPreflight.IsLiftedByPrivilegedWrite(SftpMetadataPreflight.Classify(exit)));
    }

    private static async Task<int> RunAsync(string owner, string? getfattr = null, string? getcap = null)
    {
        using LoginShellTree tree = new();
        tree.Write(Target, "x");
        string directory = Path.Combine(tree.Root, "trusted-bin");
        Directory.CreateDirectory(directory);
        WriteTool(directory, "getcap", PrintingTool(getcap));
        WriteTool(directory, "getfattr", PrintingTool(getfattr));
        WriteTool(directory, "getfacl", CleanTool);
        WriteTool(directory, "stat", "#!/bin/sh\necho " + owner + "\nexit 0\n");
        WriteTool(directory, "id", "#!/bin/sh\necho " + SelfUid + "\nexit 0\n");

        string command = SftpMetadataPreflight.Build(Target);
        string shellDirectory = ToShellPath(directory);
        Assert.DoesNotContain(" ", shellDirectory, StringComparison.Ordinal);
        command = command.Replace(SftpMetadataPreflight.TrustedSearchPath, shellDirectory, StringComparison.Ordinal);

        ShellRun run = await tree.RunAsync(LoginShells.PosixShellName, command);
        Assert.True(run.ExitCode is >= 0 and <= SftpMetadataPreflight.OwnershipStatus, run.Describe());
        return run.ExitCode;
    }

    private static string PrintingTool(string? output)
        => output is null ? CleanTool : "#!/bin/sh\nprintf '" + output + "'\nexit 0\n";

    private static void WriteTool(string directory, string name, string script)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, script, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // The shell reads a POSIX path: on Windows the Git shell takes /c/dir for C:\dir.
    private static string ToShellPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        string full = Path.GetFullPath(path);
        return "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }
}
