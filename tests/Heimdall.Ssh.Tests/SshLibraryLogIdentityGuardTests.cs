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

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Source guard over the SSH and SFTP libraries and the few app files that probe or verify an SSH
/// host key: no log call writes a host, a remote port, a user name, a key fingerprint or the text
/// of an exception, whether through a hole, through a concatenation, or through a logger overload
/// that appends the exception.
/// </summary>
/// <remarks>
/// The scanner is a copy of the lexer in <c>ToolPathLogGuardTests</c>: it understands comments,
/// character literals, regular, verbatim and raw strings (interpolated or not) and nested holes,
/// so a quote, a parenthesis or a brace inside a literal never moves the end of a call. The rules
/// run over the code text of each call, which keeps the holes and blanks the literal text, so a
/// word in the fixed part of a message is never an offence. A value passed through a local cannot
/// be seen by a name rule; those locals are checked by hand and the review of this file lists them.
/// </remarks>
public sealed class SshLibraryLogIdentityGuardTests
{
    // Floors: measured on 2026-12-05 after the change, 212 log calls across the scanned files.
    private const int LogCallFloor = 200;
    private const int FileFloor = 140;

    private static readonly string[] ScannedDirectories =
    {
        @"src\Heimdall.Ssh",
        @"src\Heimdall.Sftp",
    };

    private static readonly string[] ScannedFiles =
    {
        @"src\Heimdall.App\Services\OpenSshHostKeyResolver.cs",
        @"src\Heimdall.App\Services\Handlers\SshAgentKeyPreflight.cs",
        @"src\Heimdall.App\Services\Handlers\SftpHandler.cs",
        @"src\Heimdall.App\Services\IPlinkHostKeyProbe.cs",
        @"src\Heimdall.App\Services\DialogHostKeyVerifier.cs",
    };

    // Files that must be reached and carry at least one log call, so an empty scan cannot pass.
    private static readonly string[] ReachedFileNames =
    {
        "SshConnectionFactory.cs",
        "SshAgentAuthenticationMethod.cs",
        "RemoteFileEditor.cs",
        "SshShellSession.cs",
        "TunnelSession.cs",
        "TunnelManager.cs",
        "PlinkTunnelRunner.cs",
        "OpenSshHostKeyResolver.cs",
        "SftpHandler.cs",
        "SshAgentKeyPreflight.cs",
        "IPlinkHostKeyProbe.cs",
        "DialogHostKeyVerifier.cs",
    };

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);

    private static readonly Regex ExceptionMessage = new(@"\.Message\b", RegexOptions.Compiled);

    // A whole exception in a hole: a bare identifier named like one, since its ToString carries the
    // message, the stack and the inner exceptions.
    private static readonly Regex WholeExceptionHole = new(
        @"^\{\s*\w*(?:exception|ex)\s*\}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WholeExceptionCode = new(
        @"\bInnerException\b|\.ToString\s*\(",
        RegexOptions.Compiled);

    private static readonly (string Name, Regex Pattern)[] IdentityRules =
    {
        ("fingerprint", new Regex(@"(?i)fingerprint", RegexOptions.Compiled)),
        ("host", new Regex(@"(?i)\b\w*host\b", RegexOptions.Compiled)),
        ("port", new Regex(@"(?i)\b\w*port\b", RegexOptions.Compiled)),
        ("user", new Regex(@"(?i)\b\w*user(name)?\b|\b\w*(login|account)\b", RegexOptions.Compiled)),
        ("endpoint", new Regex(@"(?i)\b\w*(endpoint|address|target)\b", RegexOptions.Compiled)),
        ("description", new Regex(@"(?i)description", RegexOptions.Compiled)),
    };

    // Local endpoints only: the loopback bind of a tunnel and the local port it listens on. Each
    // entry is a file, a fragment of the call's literal text (never a line number) and the exact
    // text the rule found. An entry that matches no offending call fails the guard, so the list only
    // shrinks. A remote host or port never belongs here.
    private static readonly (string File, string Fragment, string Match)[] ParkedLocalEndpoints =
    {
        ("PlinkTunnelRunner.cs", "Plink stderr line received", "localPort"),
        ("PlinkTunnelRunner.cs", "Plink tunnel process exited", "localPort"),
        ("PlinkTunnelRunner.cs", "exit-log suppressed", "localPort"),
        ("PlinkTunnelRunner.cs", "Plink listener ownership", "localBindHost"),
        ("PlinkTunnelRunner.cs", "Plink listener ownership", "localPort"),
        ("TunnelManager.cs", "was already given back", "localPort"),
        ("TunnelManager.cs", "is already tracked by another tunnel", "preferredPort"),
        ("TunnelManager.cs", "is held by another process", "preferredPort"),
        ("TunnelManager.Build.cs", "SOCKS5 proxy started on", "localBindHost"),
        ("TunnelManager.Build.cs", "SOCKS5 proxy started on", "socksProxyPort"),
    };

    [Fact]
    public void NoUnparkedLogCallWritesTheIdentityOfAConnection()
    {
        List<string> offenders = Offenders(AllCalls(), ParkedLocalEndpoints);

        Assert.True(
            offenders.Count == 0,
            "A log call writes a host, a port, a user name, a fingerprint or exception text:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryParkedEntryStillMatchesACall()
    {
        List<string> stale = StaleParkedEntries(AllCalls(), ParkedLocalEndpoints);

        Assert.True(
            stale.Count == 0,
            "These parked entries match no offending call; remove them:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, stale));
    }

    [Fact]
    public void TheParkedEntriesNameOnlyLocalEndpointHoles()
    {
        string[] allowedMatches = { "localPort", "localBindHost", "preferredPort", "socksProxyPort" };

        List<string> foreign = ParkedLocalEndpoints
            .Where(entry => !allowedMatches.Contains(entry.Match, StringComparer.Ordinal))
            .Select(entry => $"{entry.File}: {entry.Match}")
            .ToList();

        Assert.True(
            foreign.Count == 0,
            "A parked entry is not a local endpoint:" + Environment.NewLine + string.Join(Environment.NewLine, foreign));
    }

    [Fact]
    public void EverySourceFileWasReachedAndCarriesALogCall()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        List<string> withoutCalls = ReachedFileNames
            .Where(name => !byFile.TryGetValue(name, out List<LogCall>? calls) || calls.Count < 1)
            .ToList();

        Assert.True(
            withoutCalls.Count == 0,
            "These source files were not reached or carry no log call:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, withoutCalls));
    }

    [Fact]
    public void TheScanReachesFilesInTheSubdirectories()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();

        Assert.True(byFile.ContainsKey("PlinkTunnelRunner.cs"), "The Plink subdirectory was not reached.");
        Assert.True(byFile.ContainsKey("SshAgentAuthenticationMethod.cs"), "The Agents subdirectory was not reached.");
        Assert.True(byFile.ContainsKey("OpenSshPipeAgent.cs"), "The OpenSsh subdirectory was not reached.");
    }

    [Fact]
    public void TheGuardFoundTheFilesAndTheLogCalls()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();
        int files = byFile.Count;
        int calls = byFile.Values.Sum(list => list.Count);

        Assert.True(files >= FileFloor, $"Only {files} files were scanned, the guard expects at least {FileFloor}.");
        Assert.True(calls >= LogCallFloor, $"Only {calls} log calls were found, the guard expects at least {LogCallFloor}.");
    }

    [Fact]
    public void AnExceptionMessageInAHoleIsCaught()
    {
        List<LogCall> calls = CallsIn("Other.cs", """FileLogger.Warn($"lookup: {ex.Message}");""");

        Assert.True(Offenders(calls, Array.Empty<(string, string, string)>()).Count > 0, "An exception message went unnoticed.");
    }

    [Fact]
    public void AWholeExceptionIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Warn($"lookup: {ex}");""",
            """FileLogger.Warn($"lookup: {ex.ToString()}");""",
            """FileLogger.Warn($"lookup: {ex.InnerException}");""",
            """FileLogger.Warn($"lookup: {connectException}");""",
        };

        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture), Array.Empty<(string, string, string)>()).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A whole exception went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void ATwoArgumentLoggerCallIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Error("Launch failed", ex);""",
            """FileLogger.Debug("Cleanup suppressed", ex);""",
            """FileLogger.ErrorDetailed("Launch failed", ex);""",
            """FileLogger.WarnDetailed("Launch failed", ex);""",
        };

        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture), Array.Empty<(string, string, string)>()).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A second argument went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void AnIdentityHoleIsCaughtForEveryRule()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"Key {fingerprint} chosen");""",
            """FileLogger.Info($"Connecting to {connectionParams.Host}");""",
            """FileLogger.Info($"Connecting to {remoteHost}");""",
            """FileLogger.Info($"Forward to {remotePort}");""",
            """FileLogger.Info($"Forward to {connectionParams.Port}");""",
            """FileLogger.Info($"Signed in as {userName}");""",
            """FileLogger.Info($"Signed in as {connectionParams.Username}");""",
            """FileLogger.Info($"Signed in with {accountLogin}");""",
            """FileLogger.Info($"Forward {description} started");""",
            """FileLogger.Info($"Dialled {endpoint}");""",
            """FileLogger.Info($"Dialled {remoteAddress}");""",
            """FileLogger.Info($"Dialled {forwardTarget}");""",
            """FileLogger.Info("Connecting to " + connectionParams.Host);""",
        };

        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture), Array.Empty<(string, string, string)>()).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "An identity hole went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void AFixedTextWithIdentityWordsAndANonIdentifyingHoleIsNotAnOffence()
    {
        string[] fixtures =
        {
            """FileLogger.Warn("The host key does not match; the port and the user name are not written.");""",
            """FileLogger.Warn($"SSH agent {agent.Name}: lookup failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8}).");""",
            """FileLogger.Info($"known_hosts import skipped a revoked key (line {entry.SourceLineNumber})");""",
            """FileLogger.Info($"SSH agent {agent.Name}: using {keys.Count} key(s)");""",
        };

        List<string> flagged = fixtures
            .Where(fixture =>
            {
                List<LogCall> calls = CallsIn("Other.cs", fixture);
                return calls.Count != 1 || Offenders(calls, Array.Empty<(string, string, string)>()).Count != 0;
            })
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "A clean call was flagged:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void AParkedLocalEndpointIsAllowedAndAStaleEntryIsReported()
    {
        List<LogCall> calls = CallsIn(
            "Tunnel.cs",
            """FileLogger.Info($"Listener bind={localBindHost}:{localPort} outcome={ownership}");""");
        (string File, string Fragment, string Match)[] matching =
        {
            ("Tunnel.cs", "Listener bind=", "localBindHost"),
            ("Tunnel.cs", "Listener bind=", "localPort"),
        };
        (string File, string Fragment, string Match)[] oneHoleOnly = { ("Tunnel.cs", "Listener bind=", "localPort") };
        (string File, string Fragment, string Match)[] stale = { ("Tunnel.cs", "no such call", "localPort") };

        Assert.True(
            Offenders(calls, matching).Count == 0 && StaleParkedEntries(calls, matching).Count == 0,
            "A parked call was refused or reported stale.");
        Assert.True(Offenders(calls, oneHoleOnly).Count > 0, "A hole that is not parked went unnoticed.");
        Assert.True(StaleParkedEntries(calls, stale).Count == 1, "A stale parked entry went unnoticed.");
    }

    [Fact]
    public void ARemoteHostOnTheLineOfAParkedLocalHoleIsStillCaught()
    {
        List<LogCall> calls = CallsIn(
            "Tunnel.cs",
            """FileLogger.Info($"Listener bind={localBindHost}:{localPort} to {remoteHost}");""");
        (string File, string Fragment, string Match)[] parked =
        {
            ("Tunnel.cs", "Listener bind=", "localBindHost"),
            ("Tunnel.cs", "Listener bind=", "localPort"),
        };

        List<string> offenders = Offenders(calls, parked);

        Assert.True(
            offenders.Count == 1 && offenders[0].Contains("remoteHost", StringComparison.Ordinal),
            "A remote host next to a parked local hole went unnoticed.");
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        List<string> paths = new();
        foreach (string relative in ScannedDirectories)
        {
            string directory = Path.Combine(root, relative);
            Assert.True(Directory.Exists(directory), $"Source directory not found: {directory}");
            paths.AddRange(Directory
                .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsInBuildOutput(directory, path)));
        }

        paths.AddRange(ScannedFiles.Select(relative => Path.Combine(root, relative)));

        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            Assert.True(File.Exists(path), $"Source file not found: {path}");
            string name = Path.GetFileName(path);
            List<LogCall> calls = CallsIn(name, File.ReadAllText(path));
            if (byFile.TryGetValue(name, out List<LogCall>? existing))
            {
                existing.AddRange(calls);
            }
            else
            {
                byFile[name] = calls;
            }
        }

        return byFile;
    }

    private static bool IsInBuildOutput(string projectDirectory, string path)
    {
        string[] parts = Path.GetRelativePath(projectDirectory, path)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part is "obj" or "bin");
    }

    // One finding is the call plus the exact text the rule found, so a parked entry names a hole.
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

            foreach ((string name, Regex pattern) in IdentityRules)
            {
                foreach (Match found in pattern.Matches(call.Code))
                {
                    yield return (call, name, found.Value);
                }
            }
        }
    }

    private static bool IsParked(
        (LogCall Call, string Rule, string Match) finding,
        (string File, string Fragment, string Match)[] parked) =>
        parked.Any(entry => entry.File == finding.Call.File
            && entry.Match == finding.Match
            && finding.Call.Raw.Contains(entry.Fragment, StringComparison.Ordinal));

    private static List<string> Offenders(IEnumerable<LogCall> calls, (string File, string Fragment, string Match)[] parked) =>
        Findings(calls)
            .Where(finding => !IsParked(finding, parked))
            .Select(finding => $"{finding.Call.File}: {finding.Rule} '{finding.Match}' in: {Compact(finding.Call.Raw)}")
            .ToList();

    private static List<string> StaleParkedEntries(
        IEnumerable<LogCall> calls,
        (string File, string Fragment, string Match)[] parked)
    {
        List<(LogCall Call, string Rule, string Match)> findings = Findings(calls).ToList();
        return parked
            .Where(entry => !findings.Any(finding => finding.Call.File == entry.File
                && finding.Match == entry.Match
                && finding.Call.Raw.Contains(entry.Fragment, StringComparison.Ordinal)))
            .Select(entry => $"{entry.File}: {entry.Fragment} ({entry.Match})")
            .ToList();
    }

    private static List<LogCall> CallsIn(string file, string source)
    {
        LexedSource lexed = Lex(source);
        List<LogCall> calls = new();
        foreach (Match start in LogCallStart.Matches(lexed.Code))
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

    private static LexedSource Lex(string source)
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

    private sealed record LexedHole(int Offset, string Text);

    private sealed record LexedSource(string Code, IReadOnlyList<LexedHole> Holes);

    /// <summary>
    /// One pass over a C# source: comments and literal text are blanked to spaces (offsets and line
    /// breaks are kept), interpolation holes stay as code, and each hole's text is recorded.
    /// </summary>
    private sealed class SourceLexer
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
