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

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(3);

    // The names of the logging delegates and diagnostic helpers (a leading underscore is allowed and
    // a call may be written name(...) or name?.Invoke(...)). A name that a source declares as a
    // delegate and that looks like a logger but is on neither list fails the discovery test, so a
    // new delegate is noticed. Declared before the regex that is built from it.
    private static readonly string[] SinkDelegateNames =
    {
        "log", "logWarn", "logWarning", "logInfo", "logError", "logDebug", "warn", "logger", "Logger",
        "LogWriteErrorOnce", "WarnDiagnostic", "TerminalSizeLog", "failureLogWriter",
    };

    // The calls the guard reads: FileLogger itself; the logging delegates and properties of
    // SinkDelegateNames, called name(...) or name?.Invoke(...), an explicit list because a generic
    // "any callback" rule would flag every status and UI callback; the two private diagnostic
    // helpers of the session log and the NDJSON log (LogWriteErrorOnce, WarnDiagnostic); and every
    // ILogger extension call on a field or variable named logger.
    private static readonly Regex FileLoggerCallStart = new(
        @"FileLogger\s*\.\s*\w+\s*\("
            + @"|(?<![\w.])_?(?:" + string.Join("|", SinkDelegateNames) + @")\s*(?:\?\s*\.\s*Invoke\s*)?\("
            + @"|(?<!\w)_?logger\s*\??\s*\.\s*Log\w*\s*\(",
        RegexOptions.Compiled,
        RegexTimeout);

    // The calls of FileLogger alone, which the reach test counts on their own.
    private static readonly Regex OnlyFileLoggerCallStart = new(
        @"FileLogger\s*\.\s*\w+\s*\(",
        RegexOptions.Compiled,
        RegexTimeout);

    // Declared delegates whose name contains log or warn and that are not a sink of the application
    // log, each with its reason.
    private static readonly Dictionary<string, string> NotASinkDelegates = new(StringComparer.Ordinal);

    // A delegate declaration: its type (Action, Func or a type named ...LogWriter, ...LogSink or
    // ...LogCallback), then the name of a field, a parameter or a property (a "{" may follow it).
    // A name looks like a logger when it starts with log or warn (after an optional "on"), or ends
    // in Log, Warn, LogWriter, LogSink or LogCallback: "Dialog", "OperationWarningRaised" and
    // "sessionLoggingEnabledProvider" are not logger-like names.
    private static readonly Regex LoggerLikeDelegateDeclaration = new(
        @"(?<![\w.])(?:Action<[^<>()]*>|Func<[^<>()]*>|\w*Log(?:Writer|Sink|Callback)\w*)\??\s+_?(?<name>(?:[Oo]n)?(?:[Ll]og|[Ww]arn)\w*|\w*(?:Log|Warn)(?:Writer|Sink|Callback)?)\s*(?=[,;)={])",
        RegexOptions.Compiled,
        RegexTimeout);

    // An ILogger extension call: its first argument may be the exception (the overload that hands it
    // to the sink, which reduces it to its type and codes); any later argument may not be one.
    private static readonly Regex ILoggerCallStart = new(
        @"(?<!\w)_?logger\s*\??\s*\.\s*Log(?:Trace|Debug|Information|Warning|Error|Critical)\s*\(",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BareExceptionArgument = new(
        @"^\s*(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*$",
        RegexOptions.Compiled,
        RegexTimeout);

    // "var m = <expression>;", "string m = ...;", "m = ...;" and "m += ...;": the local and its initializer.
    private static readonly Regex LocalAssignment = new(
        @"(?<![\w.@])(?:(?:var|string\??)\s+)?(?<name>@?\w+)\s*\+?(?<![=!<>])=(?![=>])(?<init>(?:[^;{}]|\{[^{};]*\})*);",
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

    // The files that still read exception text inside a log call (FileLogger, a logging delegate, a
    // diagnostic helper or an ILogger call), with the count measured in each. None is listed: every
    // call passes the exception to an overload or describes it. A new site fails the guard and a
    // ceiling would have to be written to let it pass.
    private static readonly Dictionary<string, int> Ceilings = new(StringComparer.Ordinal);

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

    // Remote text that is not an exception: the standard error and output of a remote command, the
    // standard streams of a child process, and the text of a message the VNC page sends. A length
    // of any of them may be written; the text may not. Each form is matched inside the arguments
    // of a log call only.
    private static readonly Regex RemoteTextInLogCall = new(
        @"(?<![\w@])(?:stderr|stdout|stdErr|stdOut|StdErr|StdOut|standardError|standardOutput|StandardError|StandardOutput)\b(?!\s*\??\s*\.\s*Length)"
            + @"|(?<![\w.@])error\b(?!\s*\??\s*\.\s*Length)"
            + @"|(?<![\w.])message\s*\["
            + @"|(?<![\w.])(?:payload|errorMsg)\b(?!\s*\??\s*\.\s*Length)"
            + @"|(?<![\w.@])(?:standardErrorText|standardOutputText|errorText|errorOutput)\b(?!\s*\??\s*\.\s*Length)"
            + @"|(?<![\w@])(?:cmd|command|cmdResult|sshCommand|result|response|process|proc)\s*\??\s*\.\s*(?:Error|Result|StandardError|StandardOutput|ErrorOutput)\b(?!\s*\??\s*\.\s*Length)"
            + @"|(?<![\w@])(?:failure|Failure)\s*\??\s*\.\s*Reason\b",
        RegexOptions.Compiled,
        RegexTimeout);

    [Fact]
    public void NoLogCallWritesTheTextOfARemoteStreamOrOfAPageMessage()
    {
        string root = FindRepoRoot();
        Dictionary<string, int> measured = new(StringComparer.Ordinal);
        foreach (string file in SourceFiles())
        {
            string source = File.ReadAllText(Path.Combine(root, file));
            int count = RemoteTextReadCount(source);
            if (count > 0)
            {
                measured[file] = count;
            }
        }

        List<string> offenders = Compare(measured, RemoteTextExemptions);

        Assert.True(
            offenders.Count == 0,
            "A log call writes the text of a remote stream (stderr, stdout) or of a page message. "
                + "Write its length, its exit status or what the code made of it instead:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheRemoteTextDetectorSeesTheFormsItIsMeantToRefuseAndIgnoresTheOthers()
    {
        string[] dirty =
        {
            """FileLogger.Warn($"sudo {label} refused: {error}");""",
            """FileLogger.Warn($"probe said: {stderr}");""",
            """FileLogger.Info("out: " + stdout);""",
            """FileLogger.Warn($"remote: {result.StandardError}");""",
            """FileLogger.Info($"VNC console: {payload}");""",
            """FileLogger.Warn($"VNC disconnect detail: {message["disconnect-detail:".Length..]}");""",
            """FileLogger.Error($"VNC error: {errorMsg}");""",
            """logWarn($"exec failed: {stdErr}");""",
            """FileLogger.Warn($"ssh said: {cmd.Error}");""",
            """FileLogger.Warn($"ssh said: {command?.Error}");""",
            """FileLogger.Warn($"ssh said: {standardErrorText}");""",
            """FileLogger.Warn($"sign-in refused: {failure.Reason}");""",
            """FileLogger.Warn($"exec: {result.StandardOutput}");""",
        };
        string[] clean =
        {
            """FileLogger.Warn($"sudo {label} refused: exit={exit} stderrLength={error.Length}");""",
            """FileLogger.Warn($"probe said {stderr.Length} chars");""",
            """FileLogger.Info($"VNC console [{level}]: length={payload.Length}");""",
            """FileLogger.Error(VncPageLogText.ErrorLine(id, errorMsg));""",
            """Show(stderr); FileLogger.Info("shown to the user");""",
            """FileLogger.Info("the stderr is never written");""",
            """// FileLogger.Warn($"{stderr}");""",
            """FileLogger.Warn($"exec exited {cmd.ExitStatus}, {cmd.Error.Length} chars");""",
            """FileLogger.Warn($"refused ({ex.Reason})");""",
            """FileLogger.Warn($"exec: {result.ExitStatus}");""",
        };

        List<string> missed = dirty.Where(fixture => RemoteTextReadCount(fixture) != 1).ToList();
        List<string> wrong = clean.Where(fixture => RemoteTextReadCount(fixture) != 0).ToList();

        Assert.True(missed.Count == 0, "A remote text read went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
        Assert.True(wrong.Count == 0, "A form that writes no remote text was counted in:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    // The files whose log calls match the remote text patterns without writing remote text, with
    // the count measured in each and the reason; the count must equal what is measured.
    private static readonly Dictionary<string, int> RemoteTextExemptions = new(StringComparer.Ordinal)
    {
        // The two geometry diagnostics of Heimdall's own terminal page: "WxH@ratio" numbers.
        ["src/Heimdall.App/Views/EmbeddedSshView.xaml.cs"] = 2,

        // "error" is the Win32 error number of the failed CredRead.
        ["src/Heimdall.Core/Security/WindowsCredentialManagerProvider.cs"] = 1,
    };

    private static readonly Regex VncPageLogTextCall = new(
        @"VncPageLogText\s*\.\s*\w+\s*\(",
        RegexOptions.Compiled,
        RegexTimeout);

    // The arguments of the VncPageLogText helpers are blanked: they hand the page text to the code
    // that reduces it to a level and a length.
    private static int RemoteTextReadCount(string source)
    {
        string code = LogSourceLexer.Lex(source).Code;
        char[] masked = code.ToCharArray();
        foreach (Match helper in VncPageLogTextCall.Matches(code))
        {
            int end = ArgumentsEnd(code, helper.Index + helper.Length);
            for (int index = helper.Index; index < end && index < masked.Length; index++)
            {
                masked[index] = ' ';
            }
        }

        string cleaned = new(masked);
        return FileLoggerCallsInCode(code)
            .Sum(call => RemoteTextInLogCall.Matches(cleaned[call.Start..call.End]).Count);
    }

    [Fact]
    public void TheDiscoveryFindsLoggerLikeDelegatesAndPropertiesAndIgnoresTheOthers()
    {
        string[] sinks =
        {
            "internal Action<string> TerminalSizeLog { get; set; } = FileLogger.Info;",
            "public Handler(ITunnelService tunnel, Action<string>? onWarn)",
            "private readonly Action<string> _logWarning;",
            "public Sweeper(TunnelFailureLogWriter failureLogWriter = null)",
            "public int Sweep(Action<string>? warn = null)",
            "public Action<string> Logger { get; init; }",
        };
        string[] others =
        {
            "private readonly Action<string> _setStatusText;",
            "public event Action<string>? OperationWarningRaised;",
            "Func<bool> sessionLoggingEnabledProvider,",
            "Action<string> isStartupDialogOpen,",
            "Action onPrologueFailure,",
        };

        List<string> missed = sinks.Where(fixture => DeclaredLoggerLikeNames(fixture).Count != 1).ToList();
        List<string> wrong = others.Where(fixture => DeclaredLoggerLikeNames(fixture).Count != 0).ToList();

        Assert.True(missed.Count == 0, "A logger-like delegate went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
        Assert.True(wrong.Count == 0, "A name that is no logger was found in:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    private static List<string> DeclaredLoggerLikeNames(string source) =>
        LoggerLikeDelegateDeclaration.Matches(LogSourceLexer.Lex(source).Code)
            .Select(match => match.Groups["name"].Value)
            .ToList();

    [Fact]
    public void EveryDelegateThatLooksLikeALoggerIsOnTheListOfSinks()
    {
        string root = FindRepoRoot();
        SortedSet<string> unknown = new(StringComparer.Ordinal);
        SortedSet<string> declared = new(StringComparer.Ordinal);
        foreach (string file in SourceFiles())
        {
            string code = LogSourceLexer.Lex(File.ReadAllText(Path.Combine(root, file))).Code;
            foreach (Match match in LoggerLikeDelegateDeclaration.Matches(code))
            {
                string name = match.Groups["name"].Value;
                declared.Add(name);
                if (!SinkDelegateNames.Contains(name, StringComparer.Ordinal)
                    && !NotASinkDelegates.ContainsKey(name))
                {
                    unknown.Add($"{name} ({file})");
                }
            }
        }

        Assert.True(declared.Count > 0, "The scan found no logging delegate; the discovery may be vacuous.");
        Assert.True(
            unknown.Count == 0,
            "A delegate that looks like a logger is declared and is on neither list of the guard. "
                + "Add it to SinkDelegateNames if it writes to the application log, or to NotASinkDelegates with its reason:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, unknown));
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
            """catch (Exception ex) { var text = $"lookup: {ex.Message}"; FileLogger.Warn(text); }""",
            """Action log = () => { var text = ex.Message; FileLogger.Warn(text); };""",
            """void F(Exception ex, string c = "") { var text = ex.Message; FileLogger.Warn(text); } private int _x;""",
            """catch (Exception ex) { string text = $"lookup {name}: {ex.InnerException?.Message} done"; FileLogger.Info(text); }""",
            """catch (Exception ex) { logWarn($"[App] cleanup: {ex.Message}"); }""",
            """catch (Exception ex) { logWarn($"[App] {name} failed: {ex}"); }""",
            """catch (IOException failure) { warn($"[Size] could not create: {failure.Message}"); }""",
            """catch (Exception ex) { logger($"[View] {operation} failed: {ex.Message}"); }""",
            """catch (IOException ex) { LogWriteErrorOnce(ex.Message); }""",
            """catch (Exception ex) { WarnDiagnostic("LogWriteError", key, ex.Message); }""",
            """catch (Exception ex) { _logger.LogWarning("could not delete {Path}: {Reason}", path, ex.Message); }""",
            """catch (Exception ex) { _logger.LogWarning("could not list {Root}: {Reason}", root, ex.ToString()); }""",
            """catch (Exception ex) { _logger.LogWarning("could not list {Root}: {Reason}", root, ex); }""",
            """catch (Exception ex) { _logger.LogWarning(ex, "could not list {Root}: {Reason}", root, ex.Message); }""",
            """catch (Exception ex) { var reason = ex.Message; LogWriteErrorOnce(reason); }""",
            """catch (Exception ex) { warn?.Invoke($"Stale sweep: could not delete: {ex.Message}"); }""",
            """catch (Exception ex) { _log?.Invoke($"failed: {ex}"); }""",
            """catch (Exception ex) { _failureLogWriter(true, ex.Message); }""",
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
            """catch (Exception ex) { var text = $"lookup: {result.Message}"; FileLogger.Warn(text); }""",
            """catch (Exception ex) { var text = $"lookup: {ex.Message}"; Show(text); FileLogger.Warn("shown to the user only"); }""",
            """catch (Exception ex) { FileLogger.Warn("before"); var text = ex.Message; Show(text); }""",
            """catch (Exception ex) { FileLogger.Warn(string.Concat("a", ex.GetType().Name)); }""",
            """catch (Exception ex) { FileLogger.Warn($"{(flag ? ex.HResult : 0)}"); }""",
            """catch (Exception ex) { logWarn($"[App] cleanup: {ExceptionLogText.Describe(ex)}"); }""",
            """catch (Exception ex) { logWarn($"[App] failed: {ExceptionLogText.DescribeWithStack(ex)}"); }""",
            """catch (IOException ex) { LogWriteErrorOnce(ExceptionLogText.Describe(ex)); }""",
            """catch (Exception ex) { WarnDiagnostic("LogWriteError", key, ExceptionLogText.Describe(ex)); }""",
            """catch (Exception ex) { _logger.LogError(ex, "Failed to clone from {RemoteUrl}", sanitizedUrl); }""",
            """catch (Exception ex) { _logger.LogWarning(ex, "Attempt {Attempt} failed", attempt); }""",
            """_logger.LogWarning("import failed: {ErrorCount} error(s)", result.Errors.Count);""",
            """catch (Exception ex) { warn($"[Size] could not create: {ex.GetType().Name}"); Show(ex.Message); }""",
            """catch (Exception ex) { _logger.LogWarning("Pull failed with {ErrorCode}", result.ErrorCode); Show(ex.Message); }""",
            """catch (Exception ex) { var reason = ex.Message; Show(reason); logWarn("quiet"); }""",
            """catch (Exception ex) { warn?.Invoke($"could not delete one entry: {ex.GetType().Name}"); }""",
            """catch (Exception ex) { _log?.Invoke(ExceptionLogText.Describe(ex)); Show(ex.Message); }""",
            """catch (Exception ex) { _failureLogWriter(true, $"failed ({code})"); }""",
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
            if (!source.Contains("log", StringComparison.OrdinalIgnoreCase)
                && !source.Contains("warn", StringComparison.OrdinalIgnoreCase))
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

        return direct + indirect + BareExceptionArgumentCount(code);
    }

    // An exception handed to an ILogger call as a template argument, not as the first argument,
    // formats as its whole text.
    private static int BareExceptionArgumentCount(string code)
    {
        int count = 0;
        foreach (Match start in ILoggerCallStart.Matches(code))
        {
            int from = start.Index + start.Length;
            int end = ArgumentsEnd(code, from) - 1;
            if (end < from)
            {
                continue;
            }

            count += TopLevelArguments(code[from..end])
                .Skip(1)
                .Count(argument => BareExceptionArgument.IsMatch(argument));
        }

        return count;
    }

    private static List<string> TopLevelArguments(string arguments)
    {
        List<string> parts = new();
        int depth = 0;
        int start = 0;
        for (int index = 0; index < arguments.Length; index++)
        {
            char c = arguments[index];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(arguments[start..index]);
                start = index + 1;
            }
        }

        parts.Add(arguments[start..]);
        return parts;
    }

    private static List<(int Start, int End)> FileLoggerCalls(string source)
    {
        string code = LogSourceLexer.Lex(source).Code;
        return OnlyFileLoggerCallStart.Matches(code)
            .Select(start => (start.Index, ArgumentsEnd(code, start.Index + start.Length)))
            .ToList();
    }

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
