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

using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// A folder listed as root says how many refused names it holds, like an ordinary listing. Read
/// from source: the privileged listing needs a live SSH client, so the load cannot be driven here.
/// </summary>
public sealed class EmbeddedSftpRootListingRefusedCountPinTests
{
    private const string LoadSignature = "private async Task<LoadDirectoryOutcome> LoadDirectoryCoreAsync(";
    private const string ToggleBranch = "if (SudoMode && _sshParams is not null";
    private const string PermissionDeniedCatch =
        "catch (Exception ex) when (_sshParams is not null && IsPermissionDenied(ex))";

    // The listing, then both of its parts taken from the same variable, back to back.
    private const string ListingAndCount =
        "RemoteListing rootListing = await ListDirectoryViaSudoAsync(path, ct).ConfigureAwait(false);"
        + "entries = rootListing.Entries;"
        + "refusedCount = rootListing.RefusedNameCount;";

    private static string Load() => Flatten(
        ViewSource.HandlerBody(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "EmbeddedSftpViewModel.cs"),
            LoadSignature));

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    [Fact]
    public void TheToggleListing_CountsTheRefusedNames()
    {
        SourceStatements.AssertStatementChain(
            Load(),
            "try",
            Flatten(ToggleBranch),
            Flatten(ListingAndCount));
    }

    [Fact]
    public void TheFallbackListing_CountsTheRefusedNames()
    {
        SourceStatements.AssertStatementChain(
            Load(),
            "try",
            "else",
            Flatten(PermissionDeniedCatch),
            Flatten(ListingAndCount));
    }
}
