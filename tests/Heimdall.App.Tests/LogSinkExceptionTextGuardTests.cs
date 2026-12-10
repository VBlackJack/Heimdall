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
/// Repository-wide source guard over the application log: no <c>FileLogger</c> call of any file
/// under <c>src</c> writes the text of an exception except the sites counted here, and the only
/// call that may write a whole exception is <c>FileLogger.Fatal</c>, on the list held below.
/// </summary>
/// <remarks>
/// <para>The log keeps an exception as its types, codes and top frame. A call site that reads the
/// text itself (<c>.Message</c>, a whole exception in an interpolation hole or joined to a string,
/// <c>ToString</c>) bypasses that. Passing the exception as the second argument of an overload is
/// the right form and is not counted.</para>
/// <para>The ceiling of a file must EQUAL the count measured in it: a higher count is a new site,
/// a lower one is a site that was cleaned and whose ceiling is still standing. Either way the
/// list changes in the same commit, so it only shrinks. The detector and the lexer are shared with
/// the older, stricter guards, which stay.</para>
/// </remarks>
public sealed class LogSinkExceptionTextGuardTests
{
    private const string SourceFolder = "src";

    private const string CSharpPattern = "*.cs";

    private static readonly string[] BuildOutputSegments = { "/obj/", "/bin/" };

    private static readonly Regex FileLoggerCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(3);

    // "var m = <expression>;", "string m = ...;", "m = ...;" and "m += ...;": the local and its initializer.
    private static readonly Regex LocalAssignment = new(
        @"(?<![\w.@])(?:(?:var|string\??)\s+)?(?<name>@?\w+)\s*\+?(?<![=!<>])=(?![=>])(?<init>[^;{}]*);",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex FatalCallStart = new(@"FileLogger\s*\.\s*Fatal\s*\(", RegexOptions.Compiled);

    // Reached means: the scan read files of this folder and found log calls in them. The nested one
    // is a folder two levels under its project, which a one-level enumeration would miss.
    private static readonly string[] ReachedFolders =
    {
        "src/Heimdall.Core/",
        "src/Heimdall.Ssh/",
        "src/Heimdall.Rdp/",
        "src/Heimdall.App/Views/Tools/",
    };

    // The files that still read exception text inside a FileLogger call, with the count measured in
    // each. Sites that interpolate a message themselves belong to the following lots of the cleaning
    // and leave this list as they are converted to the exception overloads.
    private static readonly Dictionary<string, int> Ceilings = new(StringComparer.Ordinal)
    {
        ["src/Heimdall.App/App.xaml.cs"] = 16,
        ["src/Heimdall.App/Behaviors/WorkingAreaMinimumBehavior.cs"] = 2,
        ["src/Heimdall.App/Extensions/TaskExtensions.cs"] = 1,
        ["src/Heimdall.App/MainWindow.WindowUI.cs"] = 2,
        ["src/Heimdall.App/MainWindow.xaml.cs"] = 12,
        ["src/Heimdall.App/Services/BrowserLauncher.cs"] = 1,
        ["src/Heimdall.App/Services/CitrixProcessScan.cs"] = 3,
        ["src/Heimdall.App/Services/CitrixSessionHandle.cs"] = 1,
        ["src/Heimdall.App/Services/CloseGuard/PaneCloseArbiter.cs"] = 3,
        ["src/Heimdall.App/Services/CommandLibrarySettingsService.cs"] = 2,
        ["src/Heimdall.App/Services/FileShareService.cs"] = 2,
        ["src/Heimdall.App/Services/GitIdentityReader.cs"] = 1,
        ["src/Heimdall.App/Services/Handlers/FtpHandler.cs"] = 2,
        ["src/Heimdall.App/Services/Handlers/LocalShellHandler.cs"] = 3,
        ["src/Heimdall.App/Services/Handlers/WebHandler.cs"] = 1,
        ["src/Heimdall.App/Services/Handlers/WinRmHandler.cs"] = 3,
        ["src/Heimdall.App/Services/HeimdallThemeService.cs"] = 2,
        ["src/Heimdall.App/Services/Import/CommandLibraryTransferService.cs"] = 1,
        ["src/Heimdall.App/Services/LoggingRemoteBrowser.cs"] = 1,
        ["src/Heimdall.App/Services/MacroService.cs"] = 2,
        ["src/Heimdall.App/Services/SessionHealthMonitor.cs"] = 2,
        ["src/Heimdall.App/Services/SessionOperationEmitter.cs"] = 1,
        ["src/Heimdall.App/Services/SessionSnapshot/SessionSnapshotService.cs"] = 2,
        ["src/Heimdall.App/Services/SessionTabContextMenuFactory.cs"] = 2,
        ["src/Heimdall.App/Services/SharedSessions/SharedSessionProvider.cs"] = 2,
        ["src/Heimdall.App/Services/SharedSessions/SharedSessionSecretStore.cs"] = 2,
        ["src/Heimdall.App/Services/SharedSessions/SharedSessionSourceCache.cs"] = 3,
        ["src/Heimdall.App/Services/SharedSessions/SharedSessionSourceWatcher.cs"] = 3,
        ["src/Heimdall.App/Services/SingleInstanceGuard.cs"] = 1,
        ["src/Heimdall.App/Services/SystemUpdateInstallerHost.cs"] = 1,
        ["src/Heimdall.App/Services/TaskSchedulerService.cs"] = 4,
        ["src/Heimdall.App/Services/TwinShellBootstrapper.cs"] = 4,
        ["src/Heimdall.App/Services/UpdateInstallFlow.cs"] = 3,
        ["src/Heimdall.App/Services/VisibleWindowSnapshot.cs"] = 1,
        ["src/Heimdall.App/Services/WebView2Helper.cs"] = 1,
        ["src/Heimdall.App/Services/WebView2Lockdown.cs"] = 2,
        ["src/Heimdall.App/Services/WinFormsMonitorEnumerator.cs"] = 1,
        ["src/Heimdall.App/Services/WindowClosingFlow.cs"] = 2,
        ["src/Heimdall.App/Services/WindowWorkingAreaProvider.cs"] = 2,
        ["src/Heimdall.App/Services/WindowsHelloService.cs"] = 2,
        ["src/Heimdall.App/Services/WindowsTpmPresenceService.cs"] = 1,
        ["src/Heimdall.App/Services/X11ServerManager.cs"] = 1,
        ["src/Heimdall.App/ViewModels/CommandLibrary/RunbookRunViewModel.cs"] = 2,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.Commands.cs"] = 3,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.Filtering.cs"] = 1,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.History.cs"] = 3,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.RunbookRun.cs"] = 1,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.Runbooks.cs"] = 2,
        ["src/Heimdall.App/ViewModels/CommandLibraryViewModel.cs"] = 3,
        ["src/Heimdall.App/ViewModels/CommandPalette/CommandPaletteViewModel.SnippetDetail.cs"] = 1,
        ["src/Heimdall.App/ViewModels/CommandPalette/CommandPaletteViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/Dialogs/CommandLibraryPickerDialogViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/Dialogs/FtpsCertificatePromptDialogViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/Dialogs/ServerDialogViewModel.cs"] = 4,
        ["src/Heimdall.App/ViewModels/Dialogs/SharedSessionImportReportDialogViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/EmbeddedEditorViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/LocalFileBrowserViewModel.cs"] = 4,
        ["src/Heimdall.App/ViewModels/MainViewModel.cs"] = 3,
        ["src/Heimdall.App/ViewModels/Scheduled/ScheduledTasksViewModel.cs"] = 1,
        ["src/Heimdall.App/ViewModels/ServerListViewModel.Filtering.cs"] = 2,
        ["src/Heimdall.App/ViewModels/ServerListViewModel.SharedSessions.cs"] = 1,
        ["src/Heimdall.App/ViewModels/ServerListViewModel.cs"] = 4,
        ["src/Heimdall.App/ViewModels/Settings/TrustedWebCertificatesSettingsViewModel.cs"] = 2,
        ["src/Heimdall.App/ViewModels/SettingsViewModel.SavedSettings.cs"] = 1,
        ["src/Heimdall.App/ViewModels/SettingsViewModel.SharedSessionSources.cs"] = 1,
        ["src/Heimdall.App/ViewModels/SettingsViewModel.cs"] = 4,
        ["src/Heimdall.App/ViewModels/Shell/SessionRestoreCoordinator.cs"] = 1,
        ["src/Heimdall.App/ViewModels/Sidebar/SidebarViewModel.cs"] = 1,
        ["src/Heimdall.App/Views/Dialogs/AsciinemaPlayerDialog.xaml.cs"] = 5,
        ["src/Heimdall.App/Views/EmbeddedCitrixView.xaml.cs"] = 1,
        ["src/Heimdall.App/Views/EmbeddedEditorView.xaml.cs"] = 2,
        ["src/Heimdall.App/Views/EmbeddedWebView.xaml.cs"] = 5,
        ["src/Heimdall.App/Views/LocalFileBrowserView.xaml.cs"] = 10,
        ["src/Heimdall.App/Views/SessionPaneControl.xaml.cs"] = 1,
        ["src/Heimdall.Core/Configuration/CitrixCacheScanner.cs"] = 1,
        ["src/Heimdall.Core/Configuration/ConfigManager.cs"] = 4,
        ["src/Heimdall.Core/Configuration/SplitLayoutMemory.cs"] = 2,
        ["src/Heimdall.Core/Configuration/ToolPackMigration.cs"] = 1,
        ["src/Heimdall.Core/Security/SecureFileWriter.cs"] = 2,
        ["src/Heimdall.Core/Security/SftpSudoFallbackPolicy.cs"] = 1,
        ["src/Heimdall.Core/Security/ToolPackPolicy.cs"] = 1,
        ["src/Heimdall.Core/Updates/GitHubReleaseClient.cs"] = 6,
        ["src/Heimdall.Core/Updates/UpdateOutcomeStore.cs"] = 2,
        ["src/Heimdall.Core/Updates/VariantDetector.cs"] = 1,
        ["src/Heimdall.Terminal/ConPty/ConPtySession.cs"] = 7,
        ["src/Heimdall.Terminal/PipeModeSession.cs"] = 9,
    };

    // The only places that write a whole exception: the process-level crash handlers and the
    // startup failure path. A crash cannot be diagnosed without the text and is rare.
    private static readonly Dictionary<string, int> FatalCalls = new(StringComparer.Ordinal)
    {
        // Dispatcher, AppDomain, the startup failure and ShowUnhandledException. An unobserved task
        // exception is not a crash and is not on the list.
        ["src/Heimdall.App/App.xaml.cs"] = 4,
    };

    [Fact]
    public void EveryFileReadsTheTextOfAnExceptionInItsLogCallsExactlyAsOftenAsItsCeiling()
    {
        Dictionary<string, int> measured = MeasureAll();

        List<string> offenders = Compare(measured, Ceilings);

        Assert.True(
            offenders.Count == 0,
            "A file reads the text of an exception inside a FileLogger call a number of times that is not its ceiling. "
                + "Pass the exception to the overload (Error, Warn, Debug, ErrorDetailed, WarnDetailed) instead, then "
                + "lower the ceiling to the new count; a ceiling is never raised to make a new site pass:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheScanReachesEveryProjectAndANestedFolder()
    {
        IReadOnlyList<string> files = SourceFiles();
        string root = FindRepoRoot();

        foreach (string folder in ReachedFolders)
        {
            List<string> inFolder = files.Where(file => file.StartsWith(folder, StringComparison.Ordinal)).ToList();
            Assert.True(inFolder.Count > 0, $"The scan read no file of {folder}.");

            int calls = inFolder.Sum(file => FileLoggerCalls(File.ReadAllText(Path.Combine(root, file))).Count);
            Assert.True(calls > 0, $"The scan found no FileLogger call in {folder}; the guard may be vacuous.");
        }
    }

    [Fact]
    public void EveryCeilingNamesAFileThatExists()
    {
        string root = FindRepoRoot();

        List<string> missing = Ceilings.Keys
            .Concat(FatalCalls.Keys)
            .Where(file => !File.Exists(Path.Combine(root, file)))
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These listed source files were not found:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        Assert.True(Ceilings.Values.All(count => count > 0), "A ceiling of zero is not listed: remove the file.");
    }

    [Fact]
    public void OnlyTheListedFilesCallFatal()
    {
        string root = FindRepoRoot();
        Dictionary<string, int> measured = new(StringComparer.Ordinal);
        foreach (string file in SourceFiles())
        {
            int count = FatalCallCount(File.ReadAllText(Path.Combine(root, file)));
            if (count > 0)
            {
                measured[file] = count;
            }
        }

        List<string> offenders = Compare(measured, FatalCalls);

        Assert.True(
            offenders.Count == 0,
            "FileLogger.Fatal writes the whole text of an exception and is reserved for the crash path. "
                + "A file calls it a number of times that is not on the list:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheDetectorCountsEachFormOfExceptionTextReadInsideALogCall()
    {
        string[] fixtures =
        {
            """catch (Exception ex) { FileLogger.Warn($"lookup: {ex.Message}"); }""",
            """catch (Exception ex) { FileLogger.Warn("lookup: " + ex.Message); }""",
            """catch (Exception ex) { FileLogger.Warn($"lookup: {ex}"); }""",
            """catch (Exception ex) { FileLogger.Warn("lookup: " + ex); }""",
            """catch (Exception ex) { FileLogger.Warn($"lookup: {ex.InnerException}"); }""",
            """catch (Exception ex) { FileLogger.Warn(ex.ToString()); }""",
            """catch (Exception ex) { FileLogger.Warn(string.Format(format, ex)); }""",
            """catch (Exception ex) { Core.Logging.FileLogger.Error($"lookup: {ex.InnerException?.Message}"); }""",
            """catch (IOException failure) { FileLogger.Info($"lookup: {failure.Message}"); }""",
            """catch (Exception ex) { FileLogger.Warn(string.Concat("lookup: ", ex)); }""",
            """catch (Exception ex) { FileLogger.Warn(string.Concat("lookup: ", ex.InnerException)); }""",
            """catch (Exception ex) { FileLogger.Warn($"lookup: {(flag ? ex : null)}"); }""",
            """catch (Exception ex) { FileLogger.Warn("lookup: " + (flag ? null : ex)); }""",
            """catch (Exception ex) { FileLogger.Warn($"lookup: {ex.Data["key"]}"); }""",
            """catch (Exception ex) { var text = ex.Message; FileLogger.Warn(text); }""",
            """catch (Exception ex) { string text; text = ex.ToString(); FileLogger.Warn($"lookup: {text}"); }""",
        };

        List<string> missed = fixtures
            .Where(fixture => LogCallReadCount(fixture) != 1)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A read of exception text inside a log call went unnoticed or was counted twice in:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missed));
        Assert.Equal(
            2,
            LogCallReadCount("""catch (Exception ex) { FileLogger.Warn($"a: {ex.Message}"); FileLogger.Error($"b: {ex}"); }"""));
    }

    [Fact]
    public void TheDetectorIgnoresTheFormsThatDoNotWriteExceptionText()
    {
        string[] clean =
        {
            """catch (Exception ex) { FileLogger.Error("Launch failed", ex); }""",
            """catch (Exception ex) { FileLogger.Warn($"Cleanup failed: {ex.GetType().Name} 0x{ex.HResult:X8}"); }""",
            """catch (Exception ex) { FileLogger.Warn(ExceptionLogText.Describe(ex)); }""",
            """catch (Exception ex) { FileLogger.ErrorDetailed("Launch failed", ex); }""",
            """catch (Exception ex) { FileLogger.Fatal("Unhandled exception", ex); }""",
            """catch (Exception ex) { Show(ex.Message); FileLogger.Info("shown to the user"); }""",
            """catch (Exception ex) { FileLogger.Info("the ex.Message is never written"); }""",
            """catch (Exception ex) { /* FileLogger.Warn($"{ex.Message}"); */ FileLogger.Info("quiet"); }""",
            """FileLogger.Warn($"{result.Message}");""",
            """catch (Exception ex) { FileLogger.Warn($"{nameof(ex.Message)} is not read"); }""",
            """catch (Exception ex) { var text = result.Message; FileLogger.Warn(text); }""",
            """catch (Exception ex) { var text = ex.Message; Show(text); FileLogger.Info("shown to the user"); }""",
            """catch (Exception ex) { FileLogger.Warn("before"); var text = ex.Message; Show(text); }""",
            """catch (Exception ex) { FileLogger.Warn(string.Concat("a", ex.GetType().Name)); }""",
            """catch (Exception ex) { FileLogger.Warn($"{(flag ? ex.HResult : 0)}"); }""",
        };

        List<string> flagged = clean
            .Where(fixture => LogCallReadCount(fixture) != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A form that writes no exception text was counted in:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void TheDetectorCountsTheFatalCallsOfASourceAndNotThoseInCommentsOrLiterals()
    {
        Assert.Equal(1, FatalCallCount("""FileLogger.Fatal("x", ex);"""));
        Assert.Equal(2, FatalCallCount("""Core.Logging.FileLogger.Fatal("x", ex); Heimdall.Core.Logging.FileLogger . Fatal ("y", ex);"""));
        Assert.Equal(0, FatalCallCount("""// FileLogger.Fatal("x", ex);"""));
        Assert.Equal(0, FatalCallCount("""Show("FileLogger.Fatal(");"""));
        Assert.Equal(0, FatalCallCount("""FileLogger.Error("x", ex);"""));
    }

    [Fact]
    public void AnUnlistedCountIsReportedWhetherItIsHigherOrLower()
    {
        Dictionary<string, int> ceilings = new(StringComparer.Ordinal) { ["src/A.cs"] = 2, ["src/B.cs"] = 1 };

        Assert.Empty(Compare(new Dictionary<string, int>(StringComparer.Ordinal) { ["src/A.cs"] = 2, ["src/B.cs"] = 1 }, ceilings));
        Assert.Single(Compare(new Dictionary<string, int>(StringComparer.Ordinal) { ["src/A.cs"] = 3, ["src/B.cs"] = 1 }, ceilings));
        Assert.Single(Compare(new Dictionary<string, int>(StringComparer.Ordinal) { ["src/A.cs"] = 1, ["src/B.cs"] = 1 }, ceilings));
        Assert.Single(Compare(new Dictionary<string, int>(StringComparer.Ordinal) { ["src/A.cs"] = 2 }, ceilings));
        Assert.Single(Compare(new Dictionary<string, int>(StringComparer.Ordinal) { ["src/A.cs"] = 2, ["src/B.cs"] = 1, ["src/C.cs"] = 1 }, ceilings));
    }

    private static List<string> Compare(Dictionary<string, int> measured, Dictionary<string, int> listed)
    {
        List<string> offenders = new();
        foreach (string file in measured.Keys.Concat(listed.Keys).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal))
        {
            int found = measured.GetValueOrDefault(file);
            int allowed = listed.GetValueOrDefault(file);
            if (found != allowed)
            {
                offenders.Add($"{file}: {found} measured, {allowed} listed");
            }
        }

        return offenders;
    }

    private static Dictionary<string, int> MeasureAll()
    {
        string root = FindRepoRoot();
        Dictionary<string, int> measured = new(StringComparer.Ordinal);
        foreach (string file in SourceFiles())
        {
            string source = File.ReadAllText(Path.Combine(root, file));
            if (!source.Contains("FileLogger", StringComparison.Ordinal))
            {
                continue;
            }

            int count = LogCallReadCount(source);
            if (count > 0)
            {
                measured[file] = count;
            }
        }

        return measured;
    }

    // Every .cs file under src, as a repository-relative path with forward slashes, build output
    // excluded. Enumerated recursively: a one-level scan would silently skip the nested folders.
    private static IReadOnlyList<string> SourceFiles()
    {
        string root = FindRepoRoot();
        return Directory.EnumerateFiles(Path.Combine(root, SourceFolder), CSharpPattern, SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(relative => !BuildOutputSegments.Any(segment => ("/" + relative).Contains(segment, StringComparison.Ordinal)))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();
    }

    // The reads of exception text whose position falls inside the arguments of a FileLogger call,
    // plus, for each log call, each local of the same file that was assigned from exception text
    // earlier (var m = ex.Message; FileLogger.Warn(m)) and appears in its arguments.
    private static int LogCallReadCount(string source)
    {
        string code = LogSourceLexer.Lex(source).Code;
        List<(int Start, int End)> calls = FileLoggerCallsInCode(code);
        if (calls.Count == 0)
        {
            return 0;
        }

        List<ExceptionTextRead> reads = ExceptionTextDetector.Find(source);
        int direct = reads.Count(read => calls.Any(call => read.Offset >= call.Start && read.Offset < call.End));

        List<(string Name, int End)> tainted = new();
        foreach (Match assignment in LocalAssignment.Matches(code))
        {
            Group init = assignment.Groups["init"];
            if (reads.Any(read => read.Offset >= init.Index && read.Offset < init.Index + init.Length))
            {
                tainted.Add((assignment.Groups["name"].Value.TrimStart('@'), assignment.Index + assignment.Length));
            }
        }

        int indirect = 0;
        foreach ((int start, int end) in calls)
        {
            string arguments = code[start..end];
            indirect += tainted
                .Where(local => local.End <= start)
                .Select(local => local.Name)
                .Distinct(StringComparer.Ordinal)
                .Count(name => Regex.IsMatch(arguments, @"(?<![\w.@])" + Regex.Escape(name) + @"\b", RegexOptions.None, RegexTimeout));
        }

        return direct + indirect;
    }

    private static List<(int Start, int End)> FileLoggerCalls(string source) =>
        FileLoggerCallsInCode(LogSourceLexer.Lex(source).Code);

    private static List<(int Start, int End)> FileLoggerCallsInCode(string code)
    {
        return FileLoggerCallStart.Matches(code)
            .Select(start => (start.Index, ArgumentsEnd(code, start.Index + start.Length)))
            .ToList();
    }

    private static int FatalCallCount(string source) =>
        FatalCallStart.Matches(LogSourceLexer.Lex(source).Code).Count;

    // Literals are blanked out of the code text, so only real parentheses are counted here.
    private static int ArgumentsEnd(string code, int from)
    {
        int depth = 1;
        int index = from;
        for (; index < code.Length && depth > 0; index++)
        {
            if (code[index] == '(')
            {
                depth++;
            }
            else if (code[index] == ')')
            {
                depth--;
            }
        }

        return index;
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
