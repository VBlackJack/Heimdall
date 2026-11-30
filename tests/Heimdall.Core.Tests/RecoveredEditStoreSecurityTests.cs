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

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

/// <summary>
/// Who can open the recovered-edit folder and its files, what happens when the folder is not what
/// it should be, and what the store writes to the log. The permissions are read back from the real
/// NTFS descriptors, independently of the code that sets them.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("FileLogger")]
public sealed class RecoveredEditStoreSecurityTests : IDisposable
{
    private const string TextMarker = "log-guard-secret-text";
    private const string HostMarker = "log-guard-host.example.test";
    private const string PathMarker = "/srv/log-guard-path/application.conf";
    private const string FileNameMarker = "log-guard-file.conf";
    private const string TitleMarker = "log-guard-title pane";
    private const string JunctionCommandTimeoutMessage = "The junction command did not finish.";
    private const int JunctionCommandTimeoutMs = 20_000;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-edit-security-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _logDirectory;
    private readonly SecurityIdentifier _user = WindowsIdentity.GetCurrent().User!;

    public RecoveredEditStoreSecurityTests()
    {
        _logDirectory = Path.Combine(_root, "logs-under-test");
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory);
    }

    private string EditsDirectory => ApplicationDataPathResolver.GetRecoveredEditsDirectory(DataRoot);

    private string DataRoot => Path.Combine(_root, "data");

    public void Dispose()
    {
        FileLogger.Flush();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temporary folder.
        }
    }

    [Fact]
    public void Directory_IsProtected_HoldsOneRuleForTheCurrentUser_AndIsOwnedByThem()
    {
        Assert.True(new RecoveredEditStore(DataRoot).TryWrite(Request(), out _));

        DirectorySecurity security = new DirectoryInfo(EditsDirectory)
            .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(_user, security.GetOwner(typeof(SecurityIdentifier)));
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(_user, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, rule.InheritanceFlags);
        Assert.Equal(PropagationFlags.None, rule.PropagationFlags);
        Assert.False(rule.IsInherited);
    }

    [Fact]
    public void File_HoldsOneExplicitRuleWithNoInheritanceFlags_AndIsOwnedByTheCurrentUser()
    {
        Assert.True(new RecoveredEditStore(DataRoot).TryWrite(Request(), out string id));

        FileSecurity security = new FileInfo(Path.Combine(EditsDirectory, id + RecoveredEditStore.EntryExtension))
            .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(_user, security.GetOwner(typeof(SecurityIdentifier)));
        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(_user, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        Assert.Equal(InheritanceFlags.None, rule.InheritanceFlags);
        Assert.Equal(PropagationFlags.None, rule.PropagationFlags);
        Assert.False(rule.IsInherited);
    }

    [Fact]
    public void ExistingDirectoryWithInheritedRules_IsRestrictedBeforeTheWrite()
    {
        Directory.CreateDirectory(EditsDirectory);
        DirectorySecurity before = new DirectoryInfo(EditsDirectory).GetAccessControl(AccessControlSections.Access);
        Assert.False(before.AreAccessRulesProtected);
        Assert.True(
            before.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count > 0,
            "the precondition is a directory that inherits permissions");

        Assert.True(new RecoveredEditStore(DataRoot).TryWrite(Request(), out _));

        DirectorySecurity after = new DirectoryInfo(EditsDirectory)
            .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        Assert.True(after.AreAccessRulesProtected);
        FileSystemAccessRule rule = Assert.Single(
            after.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(_user, rule.IdentityReference);
        Assert.Equal(_user, after.GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public void RootThatIsAFile_FailsWithoutLeavingAnyEntryOrTemporaryFile()
    {
        Directory.CreateDirectory(DataRoot);
        File.WriteAllText(EditsDirectory, "a file where the folder should be");

        Assert.False(new RecoveredEditStore(DataRoot).TryWrite(Request(), out string id));

        Assert.Equal(string.Empty, id);
        Assert.True(File.Exists(EditsDirectory), "the file is left as it was");
        Assert.False(Directory.Exists(EditsDirectory));
        Assert.Empty(Directory.GetFiles(DataRoot, "*.hrec", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(DataRoot, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void DirectoryThatIsAJunction_IsRefused_AndNothingIsWrittenThroughIt()
    {
        string target = Path.Combine(_root, "junction-target");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(DataRoot);
        if (!TryCreateJunction(EditsDirectory, target))
        {
            Assert.Fail("A junction could not be created on this machine, so the reparse-point refusal was not exercised.");
        }

        try
        {
            RecoveredEditStore store = new(DataRoot);

            Assert.False(store.TryWrite(Request(), out _));
            Assert.Empty(store.List(DateTimeOffset.UtcNow));

            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally
        {
            Directory.Delete(EditsDirectory);
        }
    }

    [Fact]
    public void Log_NeverCarriesAnEntryValueOrAPath_EvenWhenAWriteFails()
    {
        RecoveredEditStore store = new(DataRoot);
        Assert.True(store.TryWrite(Request(), out string id));
        string collidingTemp = Path.Combine(EditsDirectory, id + RecoveredEditStore.TempExtension);
        File.WriteAllText(collidingTemp, "a stray temporary file of the same entry");
        Assert.False(store.TryWriteOrReplace(id, Request()), "the write must fail so a failure line is logged");
        Assert.True(store.TryWrite(Request(), out string readableId));
        File.WriteAllBytes(Path.Combine(EditsDirectory, readableId + RecoveredEditStore.EntryExtension), [1, 2, 3]);
        _ = store.List(DateTimeOffset.UtcNow);
        _ = store.TryReadText(readableId);
        FileLogger.Flush();

        string log = string.Concat(
            Directory.GetFiles(_logDirectory, "*.log").Select(File.ReadAllText));

        Assert.Contains("Recovered edit", log, StringComparison.Ordinal);
        foreach (string forbidden in new[]
        {
            TextMarker, HostMarker, PathMarker, FileNameMarker, TitleMarker,
            _root, EditsDirectory, Path.GetFileName(_root),
        })
        {
            Assert.DoesNotContain(forbidden, log, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static RecoveredEditRequest Request() => new(
        TextMarker,
        DateTimeOffset.UtcNow,
        Guid.NewGuid(),
        RecoveredEditReason.Reconnect,
        "profile-id",
        TitleMarker,
        HostMarker,
        PathMarker,
        FileNameMarker,
        RecoveredEditEncodingKind.Utf8,
        ReadOnlyMemory<byte>.Empty,
        DecodedWithFallback: false);

    private static bool TryCreateJunction(string link, string target)
    {
        ProcessStartInfo startInfo = new("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(link);
        startInfo.ArgumentList.Add(target);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(JunctionCommandTimeoutMessage);
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        if (!process.WaitForExit(JunctionCommandTimeoutMs))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(JunctionCommandTimeoutMessage);
        }

        return process.ExitCode == 0 && Directory.Exists(link);
    }
}
