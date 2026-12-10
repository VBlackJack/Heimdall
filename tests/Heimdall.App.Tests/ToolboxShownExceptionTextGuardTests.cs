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
using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>
/// Source guard over the toolbox files whose failures were moved off the exception's own text:
/// each file may read the message of a caught exception at most as many times as it does today.
/// </summary>
/// <remarks>
/// <para>A ceiling per file rather than a ban: the sites that stay are deliberate, and a count is
/// the form that lets a new site arrive only through this list, with its reason written beside
/// the number. Lowering a ceiling when a site is cleaned is the ratchet; raising one is the
/// decision this guard exists to make visible.</para>
/// <para>The count is taken over code, not over comments, and reads an exception by the names this
/// repository gives one (<c>e</c>, <c>ex</c>, <c>exFallback</c>, <c>readEx</c>,
/// <c>innerException</c>), the same naming rule as the log guard of the toolbox files.</para>
/// </remarks>
public sealed class ToolboxShownExceptionTextGuardTests
{
    private sealed record Ceiling(string File, int Max, string Remaining);

    private static readonly Ceiling[] Ceilings =
    {
        new(
            @"src\Heimdall.App\ViewModels\Tools\NotesToolViewModel.cs",
            0,
            "Every failure goes through ReportFailure, which describes it by its cause."),
        new(
            @"src\Heimdall.App\Views\Tools\NotesToolView.xaml.cs",
            2,
            "The Confluence and HTML exports, to a path the user chose in a save dialog."),
        new(
            @"src\Heimdall.App\Views\Tools\SshKeyAuditView.xaml.cs",
            6,
            "Diagnostics of the local SSH agent calls the user asked for, and the CSV export to a "
                + "path the user chose."),
        new(
            @"src\Heimdall.App\Views\Tools\SshKeyGeneratorView.xaml.cs",
            2,
            "The key generation on the user's own parameters and the load of the user's key into "
                + "the local SSH agent."),
        new(
            @"src\Heimdall.App\Views\Tools\SshServerAuditView.xaml.cs",
            6,
            "The clipboard copies and the HTML and CSV exports to a path the user chose."),
        new(
            @"src\Heimdall.App\Views\Tools\DiagramEditorView.xaml.cs",
            4,
            "Open, save, export and merge of a file the user chose."),        new(
            @"src\Heimdall.App\Views\Tools\NetworkCartographyView.xaml.cs",
            3,
            "The two exports to a path the user chose and the hand-over of the diagram to the editor."),
    };

    // An exception named the way this repository names one, then its message: the text a status
    // line shows. A finding's Message (a plain field) is not one.
    private static readonly Regex ExceptionMessageRead = new(
        @"\b(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\.\s*Message\b",
        RegexOptions.Compiled);

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex LineComment = new(@"^[ \t]*//.*$", RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void NoListedFileReadsTheTextOfAnExceptionMoreOftenThanItsCeiling()
    {
        string root = FindRepoRoot();
        Dictionary<string, (string Source, int Max)> sources = Ceilings.ToDictionary(
            ceiling => ceiling.File,
            ceiling => (File.ReadAllText(Path.Combine(root, ceiling.File)), ceiling.Max),
            StringComparer.Ordinal);

        List<string> offenders = Offenders(sources);

        Assert.True(
            offenders.Count == 0,
            "A toolbox file reads the text of an exception more often than its ceiling. Describe the "
                + "failure by its cause (FileFailureText.Describe, SshDialogFailureText.Describe) or raise "
                + "the ceiling here with the reason:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryListedFileExists()
    {
        string root = FindRepoRoot();

        List<string> missing = Ceilings
            .Where(ceiling => !File.Exists(Path.Combine(root, ceiling.File)))
            .Select(ceiling => ceiling.File)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These listed source files were not found:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        Assert.Equal(Ceilings.Length, Ceilings.Select(ceiling => ceiling.File).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryCeilingDescribesWhatRemains()
    {
        List<string> undescribed = Ceilings
            .Where(ceiling => string.IsNullOrWhiteSpace(ceiling.Remaining))
            .Select(ceiling => ceiling.File)
            .ToList();

        Assert.True(
            undescribed.Count == 0,
            "These ceilings carry no reason:" + Environment.NewLine + string.Join(Environment.NewLine, undescribed));
    }

    [Fact]
    public void TheCounterSeesAnExceptionMessage()
    {
        string[] fixtures =
        {
            "catch (Exception ex) { ShowStatus(ex.Message); }",
            "catch (Exception ex) { Show(string.Format(L(\"Key\"), ex . Message)); }",
            "catch (IOException readEx) { Show(readEx.Message); }",
            "catch (Exception exFallback) { Show(exFallback.Message); }",
            "Show(failure.InnerException is { } innerException ? innerException.Message : string.Empty);",
        };

        List<string> missed = fixtures
            .Where(fixture => CountExceptionTextReads(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "An exception message went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void TheCounterIgnoresCommentsAndOrdinaryMembers()
    {
        string[] clean =
        {
            "// the status used to show ex.Message",
            "/// <summary>Never the ex.Message of the exception.</summary>",
            "/* ex.Message */ Show(ex.GetType().Name);",
            "Message = finding.Message,",
            "Show($\"{ex.GetType().Name} 0x{ex.HResult:X8}\");",
        };

        List<string> flagged = clean
            .Where(fixture => CountExceptionTextReads(fixture) != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean line was counted in:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void AnExceededCeilingFailsNamingTheFileAndTheCount()
    {
        const string SampleFile = @"src\Sample.cs";
        Dictionary<string, (string Source, int Max)> sources = new(StringComparer.Ordinal)
        {
            [SampleFile] = ("a(ex.Message); b(ex.Message); c(ex.Message);", 2),
        };

        List<string> offenders = Offenders(sources);

        string offence = Assert.Single(offenders);
        Assert.Contains(SampleFile, offence, StringComparison.Ordinal);
        Assert.Contains("3", offence, StringComparison.Ordinal);
        Assert.Contains("2", offence, StringComparison.Ordinal);
        Assert.Empty(Offenders(new Dictionary<string, (string Source, int Max)>(StringComparer.Ordinal)
        {
            [SampleFile] = ("a(ex.Message); b(ex.Message);", 2),
        }));
    }

    private static List<string> Offenders(Dictionary<string, (string Source, int Max)> sources)
    {
        List<string> offenders = new();
        foreach ((string file, (string source, int max)) in sources)
        {
            int count = CountExceptionTextReads(source);
            if (count > max)
            {
                offenders.Add($"{file}: {count} read(s) of an exception message, the ceiling is {max}");
            }
        }

        return offenders;
    }

    private static int CountExceptionTextReads(string source)
    {
        string code = LineComment.Replace(BlockComment.Replace(source, string.Empty), string.Empty);
        return ExceptionMessageRead.Matches(code).Count;
    }

    private static string FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Heimdall.slnx")))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException(
            $"Cannot find repository root containing Heimdall.slnx from test binary directory: {AppContext.BaseDirectory}");
    }
}
