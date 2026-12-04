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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A remote name that is refused at the listing must be counted, not dropped silently: the privileged
/// parser, the browsers and the download planner all carry the count to the download summary.
/// </summary>
public sealed class RemoteListingRefusalTests
{
    private static string Record(string kind, string name)
        => $"{kind}\0644\0user\0group\0{1}\0{1700000000}.0\0{name}\0";

    [Fact]
    public void ParseWithRefusals_CountsATabAndABackslashName_AndKeepsTheCleanEntry()
    {
        string output = Record("f", "bad\tname") + Record("f", "bad\\name") + Record("f", "good");

        RemoteListing listing = SudoDirectoryListing.ParseWithRefusals(output, "/srv");

        Assert.Equal(2, listing.RefusedNameCount);
        Assert.Equal("good", Assert.Single(listing.Entries).Name);
        Assert.Equal("good", Assert.Single(SudoDirectoryListing.Parse(output, "/srv")).Name);
    }

    [Fact]
    public void ParseWithRefusals_ACleanListing_RefusesNothing()
    {
        RemoteListing listing = SudoDirectoryListing.ParseWithRefusals(Record("f", "a") + Record("d", "b"), "/srv");

        Assert.Equal(0, listing.RefusedNameCount);
        Assert.Equal(2, listing.Entries.Count);
    }

    [Theory]
    [InlineData("SftpBrowser.cs")]
    [InlineData("FtpBrowser.cs")]
    public void TheBrowserListing_NeverCountsTheDotEntriesAsRefusedNames(string fileName)
    {
        string source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Heimdall.Sftp", fileName));

        // The scan has to reach the dot-entry skip, or an absent branch would pass for the wrong reason.
        Assert.Equal(2, source.Split("is \".\" or \"..\"").Length);

        // Skipping "." and ".." is not a refusal: counting them would report a loss on every listing.
        Assert.DoesNotMatch(@"is\s+""\.""\s+or\s+""\.\.""\s*\)\s*\{[^}]*refused", source);
    }

    private static FluentFTP.FtpListItem FtpItem(string name) => new()
    {
        Name = name,
        Type = FluentFTP.FtpObjectType.File,
        Size = 1,
        Modified = new DateTime(2026, 1, 15, 12, 34, 0, DateTimeKind.Utc),
    };

    [Fact]
    public void FtpMapListing_KeepsACleanName_CountsAnUnsafeOne_AndIgnoresTheDots()
    {
        FluentFTP.FtpListItem[] items =
            [FtpItem("."), FtpItem(".."), FtpItem("good.txt"), FtpItem("bad\\name"), FtpItem("bad\tname")];

        (List<SftpFileInfo> entries, List<string> rawNames, int refused) = FtpBrowser.MapListing(items, "/srv");

        Assert.Equal(2, refused);
        Assert.Equal("good.txt", Assert.Single(entries).Name);
        Assert.Equal(3, rawNames.Count);
        Assert.DoesNotContain(".", rawNames);
    }

    [Fact]
    public void FtpMapListing_ACleanListing_RefusesNothing()
    {
        (List<SftpFileInfo> entries, _, int refused) = FtpBrowser.MapListing([FtpItem("a"), FtpItem("b")], "/srv");

        Assert.Equal(0, refused);
        Assert.Equal(2, entries.Count);
    }

    private static SftpFileInfo Dir(string path) => new(
        Path.GetFileName(path),
        path,
        RemoteEntryKind.Directory,
        0,
        DateTime.UnixEpoch,
        "rwxr-xr-x",
        "-",
        "-");

    private static SftpFileInfo FileEntry(string path) => new(
        Path.GetFileName(path),
        path,
        RemoteEntryKind.File,
        1,
        DateTime.UnixEpoch,
        "rw-r--r--",
        "-",
        "-");

    private static readonly Dictionary<string, (SftpFileInfo[] Entries, int Refused)> Tree = new(StringComparer.Ordinal)
    {
        ["/r"] = ([Dir("/r/c"), FileEntry("/r/a.txt")], 1),
        ["/r/c"] = ([Dir("/r/c/d")], 0),
        ["/r/c/d"] = ([FileEntry("/r/c/d/z.txt")], 1),
    };

    private static Task<RemoteListing> ListWithRefusals(string path, CancellationToken ct)
        => Task.FromResult(Tree.TryGetValue(path, out var node)
            ? new RemoteListing(node.Entries, node.Refused)
            : new RemoteListing([], 0));

    private static string? Resolve(string parent, string name) => parent + "/" + name;

    [Fact]
    public async Task PlanWithRefusals_SumsTheRefusalsOfEveryDepth()
    {
        RemoteDownloadPlan plan = await RemoteDownloadTreePlanner.PlanWithRefusalsAsync(
            [Dir("/r")],
            "/local",
            ListWithRefusals,
            Resolve);

        Assert.Equal(2, plan.RefusedRemoteNameCount);
        Assert.Equal(5, plan.Ops.Count);
    }

    [Fact]
    public async Task PlanAsync_StillReturnsTheSameOperations_WithNoRefusalsReported()
    {
        RemoteDownloadPlan viaOld = await RemoteDownloadTreePlanner.PlanAsync(
            [Dir("/r")],
            "/local",
            async (path, ct) => (await ListWithRefusals(path, ct)).Entries,
            Resolve);
        RemoteDownloadPlan viaNew = await RemoteDownloadTreePlanner.PlanWithRefusalsAsync(
            [Dir("/r")],
            "/local",
            ListWithRefusals,
            Resolve);

        Assert.Equal(0, viaOld.RefusedRemoteNameCount);
        Assert.Equal(5, viaOld.Ops.Count);
        Assert.Equal(
            viaNew.Ops.Select(op => (op.Kind, op.RemotePath, op.LocalPath)),
            viaOld.Ops.Select(op => (op.Kind, op.RemotePath, op.LocalPath)));
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Heimdall.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
