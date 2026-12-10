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
/// Source guard over the files of the targeted exception-text lot (challenge of 2026-12-08): vault
/// dialogs and Windows Hello, WinRM credential bootstrap and its janitor, the command credential
/// provider, the server list's credential lookup, the ephemeral file server, the VNC view and proxy,
/// the Citrix view, the default credential tool, and the SSH host key prompt and persistence, and the toolbox views, view models, services and engines cleaned on
/// 2026-12-09. No log call of these files writes the text of an exception, whether through <c>.Message</c>, a whole
/// exception in a hole, an exception's <c>ToString</c> or inner exception, or a logger overload that
/// appends the exception. A failure is logged with its type and HResult only.
/// </summary>
/// <remarks>
/// The scanner is the lexer of <c>SshLibraryLogIdentityGuardTests</c>, copied. The list is explicit
/// rather than repo-wide on purpose: these are the files where an exception text can carry a
/// credential, a token, a path or a host, and the rest of the repository is a separate decision.
/// </remarks>
public sealed class TargetedLogExceptionTextGuardTests
{
    // Floor: measured on 2026-12-09 after the change, 263 log calls across the 60 files.
    private const int LogCallFloor = 260;

    private static readonly string[] ScannedFiles =
    {
        @"src\Heimdall.App\ViewModels\Dialogs\VaultChangePasswordDialogViewModel.cs",
        @"src\Heimdall.App\ViewModels\Dialogs\VaultDisableDialogViewModel.cs",
        @"src\Heimdall.App\ViewModels\Dialogs\VaultEnableDialogViewModel.cs",
        @"src\Heimdall.App\ViewModels\Dialogs\VaultUnlockDialogViewModel.cs",
        @"src\Heimdall.App\Services\WindowsVaultHelloService.cs",
        @"src\Heimdall.App\Services\WinRm\WinRmCredentialBootstrap.cs",
        @"src\Heimdall.App\Services\WinRm\WinRmBootstrapJanitor.cs",
        @"src\Heimdall.Core\Security\CommandCredentialProvider.cs",
        @"src\Heimdall.App\ViewModels\ServerListViewModel.CredentialLookup.cs",
        @"src\Heimdall.App\Services\EphemeralFileServer.cs",
        @"src\Heimdall.App\Views\EmbeddedVncView.xaml.cs",
        @"src\Heimdall.App\Services\WebSocketVncProxy.cs",
        @"src\Heimdall.App\Views\EmbeddedCitrixView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\DefaultCredentialView.xaml.cs",
        @"src\Heimdall.App\ViewModels\Dialogs\HostKeyPromptDialogViewModel.cs",
        @"src\Heimdall.App\Services\HostKeyPersistenceCoalescer.cs",

        // Toolbox cleanup (2026-12-09), services.
        @"src\Heimdall.App\Services\ExternalToolProviderService.cs",
        @"src\Heimdall.App\Services\HostsFile\HostsFileStore.cs",
        @"src\Heimdall.App\Services\PasswordPresetStorage.cs",
        @"src\Heimdall.App\Services\DiagramDraftStore.cs",
        @"src\Heimdall.App\Services\DiagramRecentFiles.cs",
        @"src\Heimdall.App\Services\DiagramTemplates.cs",
        @"src\Heimdall.App\Services\NoteFileWriter.cs",
        @"src\Heimdall.App\Services\NotesStorageService.cs",

        // Toolbox cleanup, view models.
        @"src\Heimdall.App\ViewModels\Tools\ArpMonitorViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\CertInspectorViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\CronJobViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\HashGeneratorViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\HmacGeneratorViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\NetworkCartographyViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\TlsAuditViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\TotpGeneratorViewModel.cs",
        @"src\Heimdall.App\ViewModels\Tools\WifiNetworksViewModel.cs",

        // Toolbox cleanup, views.
        @"src\Heimdall.App\Views\Tools\ArpMonitorView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\BannerGrabberView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\CommandLibraryView.BottomPanel.cs",
        @"src\Heimdall.App\Views\Tools\CommandLibraryView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\DiagramEditorView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\FirewallTesterView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\HttpHeaderAnalyzerView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\LogViewerView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\MilkdownEditorControl.xaml.cs",
        @"src\Heimdall.App\Views\Tools\NetworkCartographyView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\NotesToolView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\PingToolView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\PortScannerView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\SecNumCloudAuditView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\SmbEnumeratorView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\SnmpWalkerView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\TcpPingView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\TcpTracerouteView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\TotpGeneratorView.xaml.cs",
        @"src\Heimdall.App\Views\Tools\WifiNetworksView.xaml.cs",

        // Toolbox cleanup, core engines.
        @"src\Heimdall.Core\Discovery\CartographyEngine.cs",
        @"src\Heimdall.Core\Discovery\KnowledgeBaseManager.cs",
        @"src\Heimdall.Core\Discovery\NtlmProbe.cs",
        @"src\Heimdall.Core\Discovery\UdpProbeEngine.cs",
        @"src\Heimdall.Core\Security\NetworkScanner.cs",
        @"src\Heimdall.Core\Security\PrivilegeLauncher.cs",
        @"src\Heimdall.Core\Security\TlsAuditEngine.cs",
    };

    // The two places that log a blocked embedded RDP launch (the connect path and the server list's
    // pre-check), and the service whose failure reason ends up in the Credential Guard check line.
    private static readonly string[] CredentialGuardLogFiles =
    {
        @"src\Heimdall.App\Services\Handlers\RdpHandler.cs",
        @"src\Heimdall.App\ViewModels\ServerListViewModel.cs",
    };

    private const string CredentialGuardServiceFile = @"src\Heimdall.App\Services\CredentialGuardService.cs";

    private const string BlockedLaunchLocaleKey = "LogEmbeddedCredentialGuardBlocked";

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);

    private static readonly Regex GuardStatusStart = new(@"new\s+CredentialGuardStatus\s*\(", RegexOptions.Compiled);

    // The profile's display name in code, as an argument of a log line: a name the user typed.
    private static readonly Regex DisplayNameInCode = new(@"\bDisplayName\b", RegexOptions.Compiled);

    private static readonly Regex ExceptionMessage = new(@"\.Message\b", RegexOptions.Compiled);

    // A whole exception in a hole: a bare identifier named like one (ex, e, launchEx, exFallback,
    // innerException), since its ToString carries the message, the stack and the inner exceptions.
    // Case-sensitive, so a name such as "index" that merely ends in "ex" is not one.
    private static readonly Regex WholeExceptionHole = new(
        @"^\{\s*(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\}$",
        RegexOptions.Compiled);

    // An exception's own ToString or inner exception; the HResult's ToString("X8") is fine.
    private static readonly Regex WholeExceptionCode = new(
        @"\bInnerException\b|\b(?:e|ex|ex[A-Z]\w*|\w*Ex|\w*[Ee]xception)\s*\.\s*ToString\s*\(",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallWritesTheTextOfAnException()
    {
        List<string> offenders = Offenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A log call writes exception text; log the type and HResult instead:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryListedFileExistsAndCarriesALogCall()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        List<string> withoutCalls = byFile
            .Where(entry => entry.Value.Count < 1)
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(
            withoutCalls.Count == 0,
            "These source files carry no log call:" + Environment.NewLine + string.Join(Environment.NewLine, withoutCalls));
        Assert.True(
            byFile.Values.Sum(list => list.Count) >= LogCallFloor,
            $"Fewer than {LogCallFloor} log calls were found; the guard may be vacuous.");
    }

    [Fact]
    public void AnExceptionMessageIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"lookup: {ex.Message}");""",
            """FileLogger.Warn($"fallback: {exFallback.Message}");""",
            """FileLogger.Warn("broker " + JsonSerializer.Serialize(new Log(error.Message)));""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void AWholeExceptionIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"lookup: {ex}");""",
            """FileLogger.Warn($"lookup: {e}");""",
            """FileLogger.Warn($"lookup: {launchEx}");""",
            """FileLogger.Warn($"lookup: {ex.ToString()}");""",
            """FileLogger.Warn($"lookup: {ex.InnerException}");""",
            """FileLogger.Warn($"lookup: {connectException}");""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void ATwoArgumentLoggerCallIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Error("Launch failed", ex);""",
            """FileLogger.Error($"Resolver failed: {inputs}", ex);""",
            """FileLogger.ErrorDetailed("Launch failed", ex);""",
            """FileLogger.WarnDetailed($"Release failed reason={reason}", ex);""",
        };

        AssertAllCaught(fixtures);
    }

    [Fact]
    public void TheBlockedEmbeddedLaunchLineNamesNoProfileDisplayName()
    {
        string root = FindRepoRoot();
        List<string> offenders = new();
        foreach (string relative in CredentialGuardLogFiles)
        {
            string path = Path.Combine(root, relative);
            Assert.True(File.Exists(path), $"Listed source file not found: {path}");

            List<LogCall> lines = CallsIn(Path.GetFileName(path), File.ReadAllText(path))
                .Where(call => call.Raw.Contains(BlockedLaunchLocaleKey, StringComparison.Ordinal))
                .ToList();

            Assert.True(lines.Count >= 1, $"No blocked-launch log line was found in {relative}; the guard may be vacuous.");
            offenders.AddRange(DisplayNameOffenders(lines));
        }

        Assert.True(
            offenders.Count == 0,
            "A log line names the profile's display name; use the profile tag:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheCredentialGuardFailureReasonCarriesNoExceptionText()
    {
        string path = Path.Combine(FindRepoRoot(), CredentialGuardServiceFile);
        Assert.True(File.Exists(path), $"Listed source file not found: {path}");

        List<LogCall> statuses = CallsIn(Path.GetFileName(path), File.ReadAllText(path), GuardStatusStart);

        Assert.True(statuses.Count >= 1, "No status was built in the Credential Guard service; the guard may be vacuous.");
        Assert.True(
            ExceptionTextOffenders(statuses).Count == 0,
            "The failure reason is logged by its callers; it must carry the type and HResult only:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, ExceptionTextOffenders(statuses)));
    }

    [Fact]
    public void ADisplayNameInABlockedLaunchLineIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn(_localizer.Format("LogEmbeddedCredentialGuardBlocked", server.DisplayName));""",
            """Core.Logging.FileLogger.Warn(_localizer.Format("LogEmbeddedCredentialGuardBlocked", profile.DisplayName));""",
        };

        List<string> missed = fixtures
            .Where(fixture => DisplayNameOffenders(CallsIn("Other.cs", fixture)).Count == 0)
            .ToList();
        List<LogCall> clean = CallsIn(
            "Other.cs",
            """FileLogger.Warn(_localizer.Format("LogEmbeddedCredentialGuardBlocked", profileTag));""");

        Assert.True(
            missed.Count == 0,
            "A display name went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
        Assert.Empty(DisplayNameOffenders(clean));
    }

    [Fact]
    public void AStatusBuiltFromExceptionTextIsCaught()
    {
        string[] fixtures =
        {
            """new CredentialGuardStatus(CredentialGuardState.Indeterminate, $"{ex.GetType().Name}: {ex.Message}");""",
            """new CredentialGuardStatus(CredentialGuardState.Indeterminate, $"{ex}");""",
        };
        string clean =
            """new CredentialGuardStatus(CredentialGuardState.Indeterminate, $"{ex.GetType().Name} 0x{ex.HResult:X8}");""";

        List<string> missed = fixtures
            .Where(fixture => ExceptionTextOffenders(CallsIn("Other.cs", fixture, GuardStatusStart)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "Exception text went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
        Assert.Empty(ExceptionTextOffenders(CallsIn("Other.cs", clean, GuardStatusStart)));
    }

    [Fact]
    public void TheTypeAndHResultAndOrdinaryHolesAreNotAnOffence()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"RDP cleanup failed: {ex.GetType().Name} 0x{ex.HResult:X8}");""",
            """FileLogger.Warn($"put failed hr=0x{ex.HResult.ToString("X8", CultureInfo.InvariantCulture)}");""",
            """FileLogger.Debug($"UIA edit[{index}]: enabled={isEnabled}");""",
            """FileLogger.Info($"outcome={result.Outcome} type={result.FailureTypeName}");""",
            """FileLogger.Warn("The exception message is never written.");""",
        };

        List<string> flagged = fixtures
            .Where(fixture =>
            {
                List<LogCall> calls = CallsIn("Other.cs", fixture);
                return calls.Count != 1 || Offenders(calls).Count != 0;
            })
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean call was flagged:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    private static void AssertAllCaught(string[] fixtures)
    {
        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "Exception text went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string relative in ScannedFiles)
        {
            string path = Path.Combine(root, relative);
            Assert.True(File.Exists(path), $"Listed source file not found: {path}");
            byFile[relative] = CallsIn(Path.GetFileName(path), File.ReadAllText(path));
        }

        return byFile;
    }

    private static IEnumerable<(LogCall Call, string Rule, string Match)> Findings(IEnumerable<LogCall> calls)
    {
        foreach (LogCall call in calls)
        {
            foreach (Match found in ExceptionMessage.Matches(call.Code))
            {
                yield return (call, "exception message", found.Value);
            }

            foreach (Match found in WholeExceptionCode.Matches(call.Code))
            {
                yield return (call, "whole exception", found.Value);
            }

            foreach (string hole in call.Holes.Where(hole => WholeExceptionHole.IsMatch(hole)))
            {
                yield return (call, "whole exception", hole);
            }

            if (HasTopLevelComma(call.Code))
            {
                yield return (call, "second argument", ",");
            }
        }
    }

    private static List<string> Offenders(IEnumerable<LogCall> calls) =>
        Findings(calls)
            .Select(finding => $"{finding.Call.File}: {finding.Rule} '{finding.Match}' in: {Compact(finding.Call.Raw)}")
            .ToList();

    // The exception-text findings only: a status is built with two arguments by design.
    private static List<string> ExceptionTextOffenders(IEnumerable<LogCall> calls) =>
        Findings(calls)
            .Where(finding => finding.Rule != "second argument")
            .Select(finding => $"{finding.Call.File}: {finding.Rule} '{finding.Match}' in: {Compact(finding.Call.Raw)}")
            .ToList();

    private static List<string> DisplayNameOffenders(IEnumerable<LogCall> calls) =>
        calls
            .Where(call => DisplayNameInCode.IsMatch(call.Code))
            .Select(call => $"{call.File}: display name in: {Compact(call.Raw)}")
            .ToList();

    private static List<LogCall> CallsIn(string file, string source) => CallsIn(file, source, LogCallStart);

    private static List<LogCall> CallsIn(string file, string source, Regex callStart)
    {
        LexedSource lexed = Lex(source);
        List<LogCall> calls = new();
        foreach (Match start in callStart.Matches(lexed.Code))
        {
            int end = ArgumentsEnd(lexed.Code, start.Index + start.Length);
            List<string> holes = lexed.Holes
                .Where(hole => hole.Offset >= start.Index && hole.Offset < end)
                .Select(hole => hole.Text)
                .ToList();
            calls.Add(new LogCall(
                file,
                source.Substring(start.Index, end - start.Index),
                lexed.Code.Substring(start.Index, end - start.Index),
                holes));
        }

        return calls;
    }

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

    // A comma at the first nesting level of the call, outside any literal and any hole, separates
    // arguments. Literal text is already blank and a hole's alignment or format is blank too;
    // brackets and braces nest like parentheses, so a comma inside a hole never counts.
    private static bool HasTopLevelComma(string code)
    {
        int open = code.IndexOf('(', StringComparison.Ordinal);
        int depth = 0;
        for (int index = open; index >= 0 && index < code.Length; index++)
        {
            char c = code[index];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (depth == 1 && c == ',')
            {
                return true;
            }
        }

        return false;
    }

    private static string Compact(string call) => Regex.Replace(call, @"\s+", " ");

    internal static LexedSource Lex(string source)
    {
        SourceLexer lexer = new(source);
        return lexer.Run();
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

    private sealed record LogCall(string File, string Raw, string Code, IReadOnlyList<string> Holes);

    internal sealed record LexedHole(int Offset, string Text);

    internal sealed record LexedSource(string Code, IReadOnlyList<LexedHole> Holes);

    /// <summary>
    /// One pass over a C# source: comments and literal text are blanked to spaces (offsets and line
    /// breaks are kept), interpolation holes stay as code, and each hole's text is recorded.
    /// </summary>
    internal sealed class SourceLexer
    {
        private readonly string _text;
        private readonly char[] _code;
        private readonly List<LexedHole> _holes = new();

        public SourceLexer(string text)
        {
            _text = text;
            _code = text.ToCharArray();
        }

        public LexedSource Run()
        {
            _ = ScanCode(0, inHole: false);
            return new LexedSource(new string(_code), _holes);
        }

        // Scans code; in a hole it stops at the hole's closing brace, or at the first top-level
        // comma or colon, which starts an alignment or a format. Returns the index it stopped at.
        private int ScanCode(int index, bool inHole)
        {
            int depth = 0;
            while (index < _text.Length)
            {
                char c = _text[index];
                if (c == '/' && Peek(index + 1) == '/')
                {
                    int end = LineEnd(index);
                    Blank(index, end);
                    index = end;
                    continue;
                }

                if (c == '/' && Peek(index + 1) == '*')
                {
                    int close = _text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    int end = close < 0 ? _text.Length : close + 2;
                    Blank(index, end);
                    index = end;
                    continue;
                }

                if (c == '\'')
                {
                    index = ScanCharacter(index);
                    continue;
                }

                if (c is '"' or '$' or '@')
                {
                    int next = ScanString(index);
                    if (next > index)
                    {
                        index = next;
                        continue;
                    }
                }

                if (inHole)
                {
                    if (c == ':' && Peek(index + 1) == ':')
                    {
                        index += 2;
                        continue;
                    }

                    if (c is '(' or '[' or '{')
                    {
                        depth++;
                    }
                    else if (c is ')' or ']')
                    {
                        depth--;
                    }
                    else if (c == '}')
                    {
                        if (depth == 0)
                        {
                            return index;
                        }

                        depth--;
                    }
                    else if (depth == 0 && c is ',' or ':')
                    {
                        return index;
                    }
                }

                index++;
            }

            return index;
        }

        private int ScanCharacter(int start)
        {
            int index = start + 1;
            while (index < _text.Length && _text[index] != '\'' && _text[index] != '\n')
            {
                index += _text[index] == '\\' ? 2 : 1;
            }

            index = Math.Min(index + 1, _text.Length);
            Blank(start, index);
            return index;
        }

        // Returns the index after the string that starts at the offset, or the offset itself when
        // the dollars and at-signs there are not the prefix of a string (a verbatim identifier).
        private int ScanString(int start)
        {
            int quote = start;
            int dollars = 0;
            bool verbatim = false;
            while (quote < _text.Length && _text[quote] is '$' or '@')
            {
                if (_text[quote] == '$')
                {
                    dollars++;
                }
                else
                {
                    verbatim = true;
                }

                quote++;
            }

            if (quote >= _text.Length || _text[quote] != '"')
            {
                return start;
            }

            int quotes = RunLength(quote, '"');
            if (!verbatim && quotes >= 3)
            {
                return ScanRawString(start, quote, quotes, dollars);
            }

            if (!verbatim && quotes == 2)
            {
                Blank(start, quote + 2);
                return quote + 2;
            }

            return ScanRegularString(start, quote + 1, verbatim, dollars > 0);
        }

        private int ScanRegularString(int start, int contentStart, bool verbatim, bool interpolated)
        {
            Blank(start, contentStart);
            int index = contentStart;
            while (index < _text.Length)
            {
                char c = _text[index];
                if (!verbatim && c == '\\')
                {
                    int end = Math.Min(index + 2, _text.Length);
                    Blank(index, end);
                    index = end;
                }
                else if (c == '"')
                {
                    if (verbatim && Peek(index + 1) == '"')
                    {
                        Blank(index, index + 2);
                        index += 2;
                        continue;
                    }

                    Blank(index, index + 1);
                    return index + 1;
                }
                else if (interpolated && c == '{')
                {
                    if (Peek(index + 1) == '{')
                    {
                        Blank(index, index + 2);
                        index += 2;
                    }
                    else
                    {
                        index = ScanHole(index, 1);
                    }
                }
                else if (interpolated && c == '}' && Peek(index + 1) == '}')
                {
                    Blank(index, index + 2);
                    index += 2;
                }
                else
                {
                    Blank(index, index + 1);
                    index++;
                }
            }

            return index;
        }

        // A raw string of N quotes closes only on a run of at least N quotes. With D dollars, a run
        // of k >= D braces opens a hole after its first k - D braces, which are literal text; a
        // shorter run is literal text. There is no brace escape.
        private int ScanRawString(int start, int quote, int delimiter, int dollars)
        {
            int index = quote + delimiter;
            Blank(start, index);
            while (index < _text.Length)
            {
                char c = _text[index];
                if (c == '"')
                {
                    int run = RunLength(index, '"');
                    Blank(index, index + run);
                    index += run;
                    if (run >= delimiter)
                    {
                        return index;
                    }
                }
                else if (dollars > 0 && c == '{')
                {
                    int run = RunLength(index, '{');
                    if (run < dollars)
                    {
                        Blank(index, index + run);
                        index += run;
                    }
                    else
                    {
                        int literal = run - dollars;
                        Blank(index, index + literal);
                        index = ScanHole(index + literal, dollars);
                    }
                }
                else
                {
                    Blank(index, index + 1);
                    index++;
                }
            }

            return index;
        }

        // The offset is the first brace of the hole's opening run; the run is braceCount long. The
        // format or alignment is blanked from the code text and kept in the recorded hole text.
        private int ScanHole(int open, int braceCount)
        {
            int expressionStart = open + braceCount;
            int stop = ScanCode(expressionStart, inHole: true);
            int close = stop;
            if (close < _text.Length && _text[close] != '}')
            {
                close = _text.IndexOf('}', stop);
                if (close < 0)
                {
                    close = _text.Length;
                }

                Blank(stop, close);
            }

            string inner = Regex.Replace(_text.Substring(expressionStart, close - expressionStart), @"\s+", " ").Trim();
            _holes.Add(new LexedHole(expressionStart, "{" + inner + "}"));

            int after = close;
            int taken = 0;
            while (after < _text.Length && _text[after] == '}' && taken < braceCount)
            {
                after++;
                taken++;
            }

            return after;
        }

        private char Peek(int index) => index < _text.Length ? _text[index] : '\0';

        private int RunLength(int index, char c)
        {
            int end = index;
            while (end < _text.Length && _text[end] == c)
            {
                end++;
            }

            return end - index;
        }

        private int LineEnd(int index)
        {
            int end = index;
            while (end < _text.Length && _text[end] != '\n' && _text[end] != '\r')
            {
                end++;
            }

            return end;
        }

        private void Blank(int from, int to)
        {
            for (int index = from; index < to && index < _code.Length; index++)
            {
                if (_code[index] is not ('\r' or '\n'))
                {
                    _code[index] = ' ';
                }
            }
        }
    }
}
