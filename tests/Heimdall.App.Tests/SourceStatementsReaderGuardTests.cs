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
using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The source-reading guard also recognises a read through <c>SourceStatements</c>, for every
/// test file edited from now on.
/// </summary>
/// <remarks>
/// <para><b>Why a second pass.</b> The baseline file was measured with the readers the guard knew
/// then. Recognising <c>SourceStatements</c> reads finds sites that file never listed, and adding
/// them to it would be the frozen baseline the owner refused. So the baseline stays as it is, is
/// never consulted for the wider pass, and the wider pass reports any finding that today's pass
/// does not already report.</para>
/// <para><b>The six frozen files.</b> Six test files carry such findings today. They are exempt
/// from the wider pass only while their content hashes to the value recorded here, so the first
/// edit of one of them lapses its exemption and obliges that edit to carry its anchors through
/// <c>SourceStatements.AssertStatementChain</c> or
/// <c>ViewSource.IsStatementOfTheMethodBody</c>. Rows may only be DELETED. Changing a hash
/// re-exempts an edited file, which is exactly the option that was refused; a lapse means
/// strengthening the assertions of that file, never removing them or refreshing its row.</para>
/// <para><b>What stays unchanged.</b> Today's pass, its four tests, its messages and the
/// baseline file. The only counter of today's pass that moves is the sanctioned-statement one,
/// because every anchor of a <c>SourceStatements.AssertStatementChain</c> call is now sanctioned
/// in both passes.</para>
/// </remarks>
public sealed class SourceStatementsReaderGuardTests
{
    /// <summary>The floor of the wider pass's own discovery rule.</summary>
    private const int ReaderFilesFloor = 18;

    /// <summary>The table may only shrink: six files today.</summary>
    private const int MaxFrozenRows = 6;

    /// <summary>
    /// Files exempt from the wider pass until their next edit. Delete a row when its file lapses
    /// or is repaired; never change a hash.
    /// </summary>
    internal static readonly (string Path, string Hash)[] FrozenFiles =
    {
        ("tests/Heimdall.App.Tests/EmbeddedSftpLoginShellProbeTimeoutTests.cs",
            "9739aef2bbb413c9ffd3d612f68f02c59b5eff0dfc7e1bf038dad4bc6671aec2"),
        ("tests/Heimdall.App.Tests/EmbeddedSshViewCastKeepSourceTests.cs",
            "9ee8aa5e3f764dcd72c3e685040fe983eacf218eaf3308d5a1687999c5ac0b09"),
        ("tests/Heimdall.App.Tests/MacroServiceRestrictedWriteSourceTests.cs",
            "d7bddbd876dd6ada4316bd320ddcd3dc9bc9ea29c000fd64d9731cbdf616cbcc"),
        ("tests/Heimdall.App.Tests/RemoteFileEditorLoginShellProbeSourceTests.cs",
            "a78762b7517045c4235c0c951890f6dd4c4e3cb2b59610a340d28feaab7358f6"),
        ("tests/Heimdall.App.Tests/RemoteFileEditorSudoPreWriteCheckSourceTests.cs",
            "cdbf932164c5117b48949b6bc88f211e0caa8de6dcca6bcdd2d7de185a8f2a27"),
        ("tests/Heimdall.App.Tests/SshKeyRotationDialogWiringTests.cs",
            "08d11c2b75699056de1ce9b3e1c19708f10981da90a0bea2f68d167d27f7c5f2"),
    };

    /// <summary>SHA-256 of the text with line endings normalised to LF, as lowercase hex.</summary>
    internal static string ContentHash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        byte[] bytes = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>Whether the file is listed and its current content still hashes to its row.</summary>
    internal static bool IsExempt(
        string path,
        Func<string, string?> readText,
        IReadOnlyList<(string Path, string Hash)> table)
    {
        foreach ((string rowPath, string rowHash) in table)
        {
            if (string.Equals(rowPath, path, StringComparison.Ordinal))
            {
                string? text = readText(path);
                return text is not null
                    && string.Equals(ContentHash(text), rowHash, StringComparison.Ordinal);
            }
        }

        return false;
    }

    /// <summary>
    /// The findings only the wider pass reports, minus the files whose exemption still holds.
    /// The baseline is never consulted here.
    /// </summary>
    internal static List<BareSourceAssertion> WidenedArrivals(
        SourceReadingScanResult wide,
        SourceReadingScanResult narrow,
        Func<string, string?> readText,
        IReadOnlyList<(string Path, string Hash)> table)
    {
        HashSet<string> today = narrow.Findings
            .Select(finding => finding.BaselineLine)
            .ToHashSet(StringComparer.Ordinal);

        return wide.Findings
            .Where(finding => !today.Contains(finding.BaselineLine))
            .Where(finding => !IsExempt(finding.TestFile, readText, table))
            .ToList();
    }

    /// <summary>What is wrong with the table, each problem naming the row to delete.</summary>
    internal static List<string> TableProblems(
        IReadOnlyList<(string Path, string Hash)> table,
        Func<string, string?> readText,
        IReadOnlySet<string> widenedFiles)
    {
        List<string> problems = new();
        if (table.Count > MaxFrozenRows)
        {
            problems.Add($"The table holds {table.Count} rows; it may only shrink below {MaxFrozenRows}.");
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach ((string path, string hash) in table)
        {
            if (!seen.Add(path))
            {
                problems.Add($"{path}: listed twice - delete the duplicate row.");
                continue;
            }

            string? text = readText(path);
            if (text is null)
            {
                problems.Add($"{path}: the file no longer exists - delete this row.");
            }
            else if (!string.Equals(ContentHash(text), hash, StringComparison.Ordinal))
            {
                problems.Add($"{path}: the file was edited, its exemption lapsed - delete this row.");
            }
            else if (!widenedFiles.Contains(path))
            {
                problems.Add($"{path}: no widened finding is left in it - delete this row.");
            }
        }

        return problems;
    }

    /// <summary>The wider pass reports what the baseline never listed, and today's pass does not move.</summary>
    [Theory]
    [InlineData("Logic")]
    [InlineData("ViewLogic")]
    [InlineData("SshHandlerLogic")]
    [InlineData("Method")]
    [InlineData("AssertStatementChain")]
    public void AnyMemberOfSourceStatementsIsASourceRead(string member)
    {
        string body =
            "        string body = SourceStatements." + member + "(Member);"
            + "\n        Assert.Contains(\"TryReset();\", body, StringComparison.Ordinal);";

        SourceReadingScanResult wide = SourceReadingAssertionGuardTests.ScanWideFixture(body);
        SourceReadingScanResult narrow = SourceReadingAssertionGuardTests.ScanNarrowFixture(body);

        BareSourceAssertion finding = Assert.Single(wide.Findings);
        Assert.Equal(SourceReadingScan.PresenceRule, finding.Rule);
        Assert.Equal("\"TryReset();\"", finding.Needle);
        Assert.Equal(1, wide.Count(SourceReadingScan.SourceStatementsReaderRule));
        Assert.Empty(narrow.Findings);
        Assert.Equal(0, narrow.Count(SourceReadingScan.SourceStatementsReaderRule));
    }

    /// <summary>A helper that reads through the family makes its callers' text source text.</summary>
    [Fact]
    public void AHelperThatReadsThroughSourceStatementsPropagatesToItsCallers()
    {
        string source = FixtureClass(
            "    private static string Read() => SourceStatements.Logic(\"src\", \"A.cs\");\n\n"
            + "    [Fact]\n    public void ATest()\n    {\n"
            + "        string body = Read();\n"
            + "        Assert.Contains(\"TryReset();\", body, StringComparison.Ordinal);\n"
            + "    }\n");

        SourceReadingScanResult wide = SourceReadingScan.Scan(
            new[] { ("tests/Fixture.cs", source) }, includeSourceStatementsReaders: true);
        SourceReadingScanResult narrow = SourceReadingScan.Scan(
            new[] { ("tests/Fixture.cs", source) });

        _ = Assert.Single(wide.Findings);
        Assert.Empty(narrow.Findings);
    }

    /// <summary>Every anchor of a chain is a statement assertion, in both passes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryAnchorOfAStatementChainIsSanctioned(bool wide)
    {
        string body =
            "        string body = ViewSource.HandlerLogic(Member);"
            + "\n        SourceStatements.AssertStatementChain(body, \"A();\", \"B();\", \"C();\");"
            + "\n        Assert.Contains(\"A();\", body, StringComparison.Ordinal);"
            + "\n        Assert.Contains(\"B();\", body, StringComparison.Ordinal);"
            + "\n        Assert.Contains(\"C();\", body, StringComparison.Ordinal);";

        SourceReadingScanResult scan = wide
            ? SourceReadingAssertionGuardTests.ScanWideFixture(body)
            : SourceReadingAssertionGuardTests.ScanNarrowFixture(body);

        Assert.Empty(scan.Findings);
        Assert.Equal(3, scan.Count(SourceReadingScan.SanctionedRule));
        Assert.Equal(3, scan.Count(SourceReadingScan.PresenceRule));
    }

    /// <summary>The first argument of a chain is the method text, not an anchor.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFirstArgumentOfAStatementChainIsNotSanctioned(bool wide)
    {
        string body =
            "        string body = ViewSource.HandlerLogic(Member);"
            + "\n        SourceStatements.AssertStatementChain(\"TryReset();\", \"Other();\");"
            + "\n        Assert.Contains(\"TryReset();\", body, StringComparison.Ordinal);";

        SourceReadingScanResult scan = wide
            ? SourceReadingAssertionGuardTests.ScanWideFixture(body)
            : SourceReadingAssertionGuardTests.ScanNarrowFixture(body);

        BareSourceAssertion finding = Assert.Single(scan.Findings);
        Assert.Equal("\"TryReset();\"", finding.Needle);
    }

    /// <summary>One changed character ends the exemption.</summary>
    [Fact]
    public void AFileEditedByOneCharacterIsNoLongerExempt()
    {
        const string path = "tests/Fixture.cs";
        const string original = "line one\nline two\n";
        (string Path, string Hash)[] table = { (path, ContentHash(original)) };

        Assert.True(IsExempt(path, _ => original, table));
        Assert.False(IsExempt(path, _ => "line one\nline twp\n", table));
        Assert.False(IsExempt(path, _ => original + " ", table));
        Assert.False(IsExempt("tests/Other.cs", _ => original, table));
        Assert.False(IsExempt(path, _ => null, table));
    }

    /// <summary>The hash is of the text, so a checkout's line endings do not decide the exemption.</summary>
    [Fact]
    public void TheHashIgnoresLineEndingsAndIsLowercaseHex()
    {
        Assert.Equal(ContentHash("a\nb"), ContentHash("a\r\nb"));
        Assert.Equal(
            "7e18f737311b2dc3b2f269dd78396b0351f14fb66efa879f768cb23181883c78",
            ContentHash("a\r\nb"));
    }

    /// <summary>A table with a defect reports it; a clean table reports nothing.</summary>
    [Fact]
    public void TheTableHygieneNamesEveryKindOfDefect()
    {
        const string clean = "tests/Clean.cs";
        const string text = "clean";
        string hash = ContentHash(text);
        string? Read(string path) => path switch
        {
            clean => text,
            "tests/Edited.cs" => "edited",
            "tests/Covered.cs" => text,
            _ => null,
        };

        HashSet<string> widened = new(StringComparer.Ordinal) { clean, "tests/Gone.cs", "tests/Edited.cs" };

        Assert.Empty(TableProblems(new[] { (clean, hash) }, Read, widened));
        _ = Assert.Single(TableProblems(new[] { ("tests/Gone.cs", hash) }, Read, widened));
        _ = Assert.Single(TableProblems(new[] { ("tests/Edited.cs", hash) }, Read, widened));
        _ = Assert.Single(TableProblems(new[] { ("tests/Covered.cs", hash) }, Read, widened));
        _ = Assert.Single(TableProblems(new[] { (clean, hash), (clean, hash) }, Read, widened));

        (string Path, string Hash)[] seven = Enumerable
            .Range(0, MaxFrozenRows + 1)
            .Select(index => ("tests/Clean" + index + ".cs", hash))
            .ToArray();
        Assert.Contains(
            TableProblems(seven, _ => text, seven.Select(row => row.Item1).ToHashSet(StringComparer.Ordinal)),
            problem => problem.Contains("may only shrink", StringComparison.Ordinal));
    }

    /// <summary>The real table is clean: every row still exists, matches and covers a finding.</summary>
    [Fact]
    public void TheFrozenTableHoldsNothingStale()
    {
        SourceReadingScanResult wide = SourceReadingAssertionGuardTests.ScanRepositoryWide();
        SourceReadingScanResult narrow = SourceReadingAssertionGuardTests.ScanRepositoryNarrow();
        HashSet<string> today = narrow.Findings
            .Select(finding => finding.BaselineLine)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> widenedFiles = wide.Findings
            .Where(finding => !today.Contains(finding.BaselineLine))
            .Select(finding => finding.TestFile)
            .ToHashSet(StringComparer.Ordinal);

        List<string> problems = TableProblems(FrozenFiles, ReadRepositoryFile, widenedFiles);

        Assert.True(
            problems.Count == 0,
            "The frozen table no longer describes the repository:"
                + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>No file edited since the table was frozen reads a bare anchor through the family.</summary>
    [Fact]
    public void NoWidenedFindingArrivesOutsideTheFrozenFiles()
    {
        List<BareSourceAssertion> arrivals = WidenedArrivals(
            SourceReadingAssertionGuardTests.ScanRepositoryWide(),
            SourceReadingAssertionGuardTests.ScanRepositoryNarrow(),
            ReadRepositoryFile,
            FrozenFiles);

        Assert.True(
            arrivals.Count == 0,
            $"{arrivals.Count} assertion(s) over production source read through SourceStatements "
                + "anchor on a fragment the test never carried through "
                + "SourceStatements.AssertStatementChain or ViewSource.IsStatementOfTheMethodBody. "
                + "Carry the anchor through one of them:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, arrivals.Take(40).Select(finding => finding.BaselineLine)));
    }

    /// <summary>The wider pass's own discovery rule must keep reaching the files it was built for.</summary>
    [Fact]
    public void TheSourceStatementsReaderRuleStillReachesItsFloor()
    {
        int reached = SourceReadingAssertionGuardTests.ScanRepositoryWide()
            .Count(SourceReadingScan.SourceStatementsReaderRule);

        Assert.True(
            reached >= ReaderFilesFloor,
            $"The '{SourceReadingScan.SourceStatementsReaderRule}' rule reached {reached} files, "
                + $"below its floor of {ReaderFilesFloor}.");
    }

    /// <summary>The baseline is for today's pass: it never lists a finding only the wider pass makes.</summary>
    [Fact]
    public void TheBaselineNeverHoldsAFindingOnlyTheWiderPassReports()
    {
        HashSet<string> today = SourceReadingAssertionGuardTests.ScanRepositoryNarrow().Findings
            .Select(finding => finding.BaselineLine)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> baseline = SourceReadingAssertionGuardTests.BaselineLines();

        List<string> wideOnlyInBaseline = SourceReadingAssertionGuardTests.ScanRepositoryWide().Findings
            .Select(finding => finding.BaselineLine)
            .Where(line => !today.Contains(line) && baseline.Contains(line))
            .ToList();

        Assert.True(
            wideOnlyInBaseline.Count == 0,
            "These lines exist only under the wider pass and have no place in the baseline, "
                + "which the staleness check would flag at once. Carry the anchor through "
                + "SourceStatements.AssertStatementChain instead:"
                + Environment.NewLine + string.Join(Environment.NewLine, wideOnlyInBaseline));
    }

    /// <summary>This file and the guard's own files report nothing under the wider pass.</summary>
    [Fact]
    public void TheGuardsOwnFilesReportNothingUnderTheWiderPass()
    {
        Assert.DoesNotContain(
            SourceReadingAssertionGuardTests.ScanRepositoryWide().Findings,
            finding => finding.TestFile.EndsWith("SourceStatementsReaderGuardTests.cs", StringComparison.Ordinal)
                || finding.TestFile.EndsWith("SourceReadingAssertionGuardTests.cs", StringComparison.Ordinal)
                || finding.TestFile.EndsWith("SourceReadingScan.cs", StringComparison.Ordinal));
    }

    private static string FixtureClass(string members) =>
        "namespace Fixture;\n\npublic sealed class Fixture\n{\n" + members + "}\n";

    private static string? ReadRepositoryFile(string relativePath)
    {
        string full = Path.Combine(ViewSource.RepoRoot(), relativePath);
        return File.Exists(full) ? File.ReadAllText(full) : null;
    }
}
