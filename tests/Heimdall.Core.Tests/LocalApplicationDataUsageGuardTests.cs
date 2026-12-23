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

namespace Heimdall.Core.Tests;

/// <summary>
/// Only the resolver builds a path under the user's local application data for Heimdall's own
/// files: a path built by hand ignores the data directory given at startup, so a test instance
/// would write in the user's own folder.
/// </summary>
/// <remarks>
/// The rule reads the source because, without a data directory, a hand-built path and a resolved
/// one are the same string.
/// </remarks>
public sealed class LocalApplicationDataUsageGuardTests
{
    private const string SolutionFileName = "Heimdall.slnx";
    private const string LocalDataFolder = "SpecialFolder.LocalApplicationData";

    // The resolver, and the detectors that look for other products' folders.
    private static readonly string[] AllowedFiles =
    [
        "src/Heimdall.Core/Configuration/ApplicationDataPathResolver.cs",
        "src/Heimdall.Core/Configuration/CitrixCacheScanner.cs",
        "src/Heimdall.Core/Configuration/NanaRunToolProvider.cs",
        "src/Heimdall.Core/Configuration/NirSoftToolProvider.cs",
        "src/Heimdall.Core/Configuration/SysinternalsToolProvider.cs",
    ];

    [Fact]
    public void OnlyTheResolver_BuildsAPathUnderTheUsersLocalData()
    {
        string root = FindRepoRoot();
        List<string> users = SourceFilesNaming(root, LocalDataFolder);

        List<string> unexpected = [.. users.Except(AllowedFiles, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        Assert.True(
            unexpected.Count == 0,
            "Build these paths through ApplicationDataPathResolver: " + string.Join(", ", unexpected));

        // A walk that finds nothing must not pass, and a stale entry must go.
        List<string> missing = [.. AllowedFiles.Except(users, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        Assert.True(
            missing.Count == 0,
            "Stale allow-list entry, or the scan no longer reaches it: " + string.Join(", ", missing));
    }

    private static List<string> SourceFilesNaming(string root, string text)
        => [.. Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal)
                && !path.Contains("/obj/", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(Path.Combine(root, path)).Contains(text, StringComparison.Ordinal))];

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, SolutionFileName)))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException(
            $"Cannot find {SolutionFileName} above the test directory: {AppContext.BaseDirectory}");
    }
}
