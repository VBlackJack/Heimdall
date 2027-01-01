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
using System.Text;
using System.Text.RegularExpressions;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// Source guard for the one rule on naming a connection in the log (P2-2 SSH, RDP-2): a log line
/// names it by the short id of its profile and gateway (<c>LogIdentity</c>), never by the profile's
/// display name, the host or the gateway host. Scans the SSH, SFTP and RDP libraries, the
/// application's files whose name says SSH, SFTP, RDP, tunnel, Plink, gateway or host key, and the
/// shared connect path.
/// </summary>
/// <remarks>
/// <para>The scanner is the lexer of <c>SshLibraryLogIdentityGuardTests</c>, copied. A hole is
/// refused when it names a known identity value (display name, remote server, RD Gateway, host,
/// host hint, credential target) or reads a <c>.Host</c> member.</para>
/// <para>Accepted exceptions (P3-9, P3-10): a loopback port names nothing, and file and remote
/// paths go through the path masker. A local variable that merely holds a host under another name
/// is reviewed by hand.</para>
/// <para>The second rule set covers every file of <c>src</c> by default, named exceptions aside:
/// no log call interpolates a display name, a server name, a remote server or endpoint, a window
/// or session title, a user name or a domain, or a raw server, session, profile or source id that <c>LogIdentity</c> did
/// not wrap, also through a local variable assigned from one of them.</para>
/// </remarks>
public sealed class ConnectionIdentityLogGuardTests
{
    // Floors: measured on 2026-12-08 after the change, 371 files and about 860 log calls.
    private const int LogCallFloor = 750;
    private const int FileFloor = 300;

    // Floors of the scan over all of src, measured on 2026-12-10: about 1100 files and 1880 log calls.
    private const int SrcFileFloor = 800;
    private const int SrcLogCallFloor = 1700;

    // Longest right-hand side of an assignment the alias check reads, so the scan stays linear.
    private const int AliasExpressionLimit = 200;

    private const string SourceDirectory = "src";

    // Files of src that may name what the second rule set refuses, each with its reason. Empty by
    // design: the guard has no known false positive, and a new entry must say why.
    private static readonly Dictionary<string, string> SrcExceptions = new(StringComparer.Ordinal);

    private static readonly string[] WholeDirectories =
    {
        @"src\Heimdall.Ssh",
        @"src\Heimdall.Sftp",
        @"src\Heimdall.Rdp",
    };

    private const string AppDirectory = @"src\Heimdall.App";

    private static readonly Regex AppFileName = new(
        @"ssh|sftp|rdp|knownhost|tunnel|plink|gateway|hostkey|^ConnectionService\.cs$|^SessionCoordinator\.cs$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Files that must be reached and carry at least one log call, so an empty scan cannot pass.
    private static readonly string[] ReachedFileNames =
    {
        "RdpHandler.cs",
        "EmbeddedRdpView.xaml.cs",
        "CredentialAutofill.cs",
        "RdpActiveXHost.cs",
        "SshConnectionFactory.cs",
        "SshHandler.cs",
        "ConnectionService.cs",
        "SessionCoordinator.cs",
    };

    private static readonly Regex LogCallStart = new(@"FileLogger\s*\.\s*\w+\s*\(", RegexOptions.Compiled);

    // A hole that names an identity value. Word-bounded, so "hostHintState" or "HostKey" pass.
    private static readonly Regex IdentityHole = new(
        @"(?i)\b(?:DisplayName|RemoteServer|RdpGateway|ProfileName|LegacyCredentialName|targetHost|hostHint"
            + @"|connectHost|rdpHost|credentialTarget|gatewayHost|RemoteHost|HostName|displayName)\b|^\{\s*host\s*\}$",
        RegexOptions.Compiled);

    // A member named Host, such as connectionParams.Host or request.Host.
    private static readonly Regex IdentityMember = new(@"\.Host\b", RegexOptions.Compiled);

    // Second rule set. A name that is free text of the user or a host: a display name, a server
    // name, a remote server or endpoint, the title of a window, a tab or a pane, a host member.
    private static readonly Regex NameHole = new(
        @"\b(?:DisplayName|displayName|ServerName|RemoteServer|RemoteEndpoint|RdpGateway|ProfileName)\b|\.Title\b|\.Host\b",
        RegexOptions.Compiled);

    // A raw id: an imported or quick-connect id can contain a host, a session key carries its
    // profile id, a shared source id is a name the user typed.
    private static readonly Regex RawIdHole = new(
        @"\b(?:serverId|ServerId|OriginalServerId|originalServerId|profileId|ProfileId|sessionId|SessionId"
            + @"|sourceId|SourceId|oldServerId|serverDto\.Id|paneScopedServerDto\.Id|server\.Id|Server\.Id"
            + @"|profile\.Id|task\.Id|source\.Id|snapshot\.Id|macro\.Id|InventoryProfileId|SshGatewayId|gatewayId|GatewayId)\b",
        RegexOptions.Compiled);

    // A user name or a domain: a value whose last identifier ends in one of the two words. One
    // that is only read through (AppDomain.CurrentDomain.Id, UserName.Length) writes neither.
    private static readonly Regex UserIdentityHole = new(
        @"(?i)\b\w*(?:username|domain)\b(?!\s*[?!]?\.\s*\w)",
        RegexOptions.Compiled);

    // A call of the identity helper, or of DescribeRemint (which writes the short form of the id it
    // is given), whose argument is the one place a raw id may appear.
    private static readonly Regex HelperCallStart = new(
        @"\b(?:LogIdentity\s*\.\s*\w+|(?:AdHocProfileIds|SharedSessionIds)\s*\.\s*DescribeRemint)\s*\(",
        RegexOptions.Compiled);

    // A local variable assigned from an expression, by a declaration or a later assignment; the
    // right-hand side is length-bounded.
    private static readonly Regex AliasAssignment = new(
        @"(?<![\w.])(?:(?:var|string\??)\s+)?(\w+)\s*=(?![=>])\s*([^;{}]{1," + AliasExpressionLimit + @"});",
        RegexOptions.Compiled);

    // A member chain or a variable, optionally with a fallback after ??: no call, no arithmetic.
    private static readonly Regex PlainChain = new(
        @"^[\w.?!]+(?:\s*\?\?\s*[^;]*)?$",
        RegexOptions.Compiled);

    [Fact]
    public void NoLogCallNamesAProfileOrAHost()
    {
        List<string> offenders = Offenders(AllCalls());

        Assert.True(
            offenders.Count == 0,
            "A log call names a profile or a host; write LogIdentity.Profile(id) instead:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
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
    public void TheGuardFoundTheFilesAndTheLogCalls()
    {
        Dictionary<string, List<LogCall>> byFile = CallsByFile();
        int files = byFile.Count;
        int calls = byFile.Values.Sum(list => list.Count);

        Assert.True(files >= FileFloor, $"Only {files} files were scanned, the guard expects at least {FileFloor}.");
        Assert.True(calls >= LogCallFloor, $"Only {calls} log calls were found, the guard expects at least {LogCallFloor}.");
    }

    [Fact]
    public void AProfileNameOrAHostIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"ConnectRdpAsync: {server.DisplayName}");""",
            """FileLogger.Info($"to {server.RemoteServer}:{server.RemotePort}");""",
            """FileLogger.Info($"launch to {rdpHost} refused");""",
            """FileLogger.Info($"verification: host={request.Host}");""",
            """FileLogger.Warn($"probe for {host}:{port}");""",
            """FileLogger.Info($"gateway '{server.RdpGateway}'");""",
            """FileLogger.Info($"autofill hostHint={hostHint}");""",
            """FileLogger.Info($"Post-connect for {displayName}.");""",
        };

        List<string> missed = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A profile name or host went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void TheShortProfileIdPasses()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"ConnectRdpAsync: {profileTag} {Core.Logging.LogIdentity.Gateway(server.SshGatewayId)}");""",
            """FileLogger.Info($"started: hostHint={hintState} port={port}");""",
            """FileLogger.Info($"Post-connect for {LogIdentity.Profile(serverId)}.");""",
            """FileLogger.Info($"host key {hostKeyAlgorithm}");""",
        };

        List<string> flagged = fixtures
            .Where(fixture => Offenders(CallsIn("Other.cs", fixture)).Count != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "An allowed log line was refused:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    [Fact]
    public void NoLogCallOfSrcNamesAConnectionByNameOrByRawId()
    {
        List<string> offenders = SrcCallsByFile()
            .Where(entry => !SrcExceptions.ContainsKey(entry.Key))
            .SelectMany(entry => NameOffenders(entry.Value))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "A log call names a connection by a name, a title or a raw id; write LogIdentity.Profile, "
                + "Session, Gateway or Source instead:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheSrcScanReachedEveryProjectAndTheNestedFolders()
    {
        Dictionary<string, List<LogCall>> byFile = SrcCallsByFile();
        int calls = byFile.Values.Sum(list => list.Count);

        Assert.True(byFile.Count >= SrcFileFloor, $"Only {byFile.Count} files were scanned, the guard expects at least {SrcFileFloor}.");
        Assert.True(calls >= SrcLogCallFloor, $"Only {calls} log calls were found, the guard expects at least {SrcLogCallFloor}.");

        string[] reached =
        {
            @"Heimdall.App\Services\Handlers\WinRmHandler.cs",
            @"Heimdall.App\Services\Handlers\WebHandler.cs",
            @"Heimdall.App\Services\SharedSessions\SharedSessionSourceWatcher.cs",
            @"Heimdall.App\Services\SharedSessions\SharedSessionSourceCache.cs",
            @"Heimdall.App\Services\SharedSessions\SharedSessionProvider.cs",
            @"Heimdall.App\Services\TaskSchedulerService.cs",
            @"Heimdall.App\Services\SplitService.cs",
            @"Heimdall.App\Services\EmbeddedSessionManager.cs",
            @"Heimdall.App\Services\SessionWindowService.cs",
            @"Heimdall.App\Services\MacroService.cs",
            @"Heimdall.App\ViewModels\Scheduled\ScheduledTasksViewModel.cs",
            @"Heimdall.App\ViewModels\ServerListViewModel.Bulk.cs",
            @"Heimdall.App\ViewModels\Session\SessionCoordinator.cs",
            @"Heimdall.App\ViewModels\Tunnels\TunnelsViewModel.cs",
            @"Heimdall.App\Behaviors\WorkingAreaMinimumBehavior.cs",
            @"Heimdall.App\App.xaml.cs",
            @"Heimdall.Rdp\CredentialAutofill.cs",
        };

        List<string> missing = reached
            .Where(name => !byFile.TryGetValue(name, out List<LogCall>? list) || list.Count < 1)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These files were not reached by the scan over src or carry no log call:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void EveryNamedSrcExceptionNamesARealFileAndGivesItsReason()
    {
        Dictionary<string, List<LogCall>> byFile = SrcCallsByFile();

        List<string> broken = SrcExceptions
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value) || !byFile.ContainsKey(entry.Key))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(broken.Count == 0, "Named exceptions without a reason or without a file: " + string.Join(", ", broken));
    }

    [Fact]
    public void ANameATitleOrARawIdIsCaught()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"Web console {server.DisplayName} opened");""",
            """FileLogger.Info($"Scheduled task '{task.ServerName}' is due");""",
            """FileLogger.Warn($"WinRM failed for host '{server.RemoteServer}'");""",
            """FileLogger.Info($"[RdpCertPrompt] {RemoteEndpoint} answer={answer}");""",
            """FileLogger.Warn($"Working-area clamp skipped for '{window.Title}'", ex);""",
            """FileLogger.Info($"Silent close of session '{session.Title}'");""",
            """FileLogger.Warn($"Disconnect request for pane '{pane.Title}'");""",
            """FileLogger.Info($"VNC connected: {serverId}");""",
            """FileLogger.Info($"Split session '{session.ServerId}' as {orientation}");""",
            """FileLogger.Info($"Split with server '{serverDto.Id}'");""",
            """FileLogger.Warn($"profile '{activeTab.OriginalServerId}' not found");""",
            """FileLogger.Warn($"Shared sessions: source {sourceId} is not watched", ex);""",
            """FileLogger.Warn($"Failed to persist the web console zoom for {profileId}", ex);""",
            """FileLogger.Info($"name {server.DisplayName,-20} aligned");""",
            """FileLogger.Info($"Shared source at {watch.Host}");""",
            // Through a local variable assigned from one of them.
            "string label = tab.Title;\nFileLogger.Info($\"closing {label}\");",
            "var id = session.ServerId ?? \"none\";\nFileLogger.Warn($\"gone {id}\");",
            "var shown = server.DisplayName;\nFileLogger.Warn($\"failed for {shown:N}\");",
            // A bare argument, string.Format and a localizer format.
            """FileLogger.Info(string.Format(localizer["LogSessionDetached"], session.Title));""",
            """FileLogger.Info(string.Format(_localizer["LogSplitSwapped"], session.ServerId));""",
            """FileLogger.Warn(message, server.DisplayName);""",
            "string t = tab.Title;\nFileLogger.Warn(t);",
            // A name next to an identity helper is still a name.
            """FileLogger.Info($"{LogIdentity.Profile(server.InventoryProfileId)} of {server.DisplayName}");""",
            """FileLogger.Info(LogIdentity.Profile(a) + server.DisplayName);""",
            // A later assignment, and a chain of variables, in the same block.
            "string label = null;\nlabel = tab.Title;\nFileLogger.Info($\"x {label}\");",
            "var a = tab.Title;\nvar b = a;\nFileLogger.Info($\"x {b}\");",
            "var a = tab.Title;\nstring b = a ?? \"none\";\nFileLogger.Warn(b);",
            // A user name or a domain, one fixture per form (the guard for RDP, VNC and WinRM).
            """FileLogger.Info($"[RDP] user={server.RdpUsername}");""",
            """FileLogger.Warn($"[WinRM] user={profile.UserName}");""",
            """FileLogger.Error($"[FTP] user={username}");""",
            """FileLogger.Info($"[VNC] user={userName ?? "none"}");""",
            """FileLogger.Info($"[RDP] domain={server.RdpDomain}");""",
            """FileLogger.Warn($"[RDP] realm={domain}");""",
            """FileLogger.Info("user " + server.SshUsername);""",
            "string who = server.RdpUsername;\nFileLogger.Info($\"[RDP] {who}\");",
            // An alias is in scope in the nested block of its own method.
            "void A()\n{\n    string label = tab.Title;\n    Run(() =>\n    {\n        FileLogger.Info($\"x {label}\");\n    });\n}",
        };

        List<string> missed = fixtures
            .Where(fixture => NameOffenders(CallsIn("Other.cs", fixture)).Count == 0)
            .ToList();

        Assert.True(
            missed.Count == 0,
            "A name, a title or a raw id went unnoticed in:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void AnIdentityHelperAFixedNameAndAnUnrelatedVariablePass()
    {
        string[] fixtures =
        {
            """FileLogger.Info($"Web console {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} opened");""",
            """FileLogger.Info($"{LogIdentity.Session(session.ServerId)} and {LogIdentity.Gateway(server.SshGatewayId)}");""",
            """FileLogger.Info($"{LogIdentity.ScheduledTask(task.Id, task.ServerId)} is due");""",
            """FileLogger.Warn($"shared {LogIdentity.Source(sourceId)} not watched", ex);""",
            """FileLogger.Warn($"clamp skipped for a {window.GetType().Name}", ex);""",
            """FileLogger.Info($"pane {paneId} enabled={task.Enabled} tab={tabName}");""",
            "var shown = tab.Title;\nFileLogger.Info($\"closing a title of {shown.Length} characters\");",
            "string label = \"fixed\";\nFileLogger.Info($\"closing {label}\");",
            "var t = tab.Title;\nOther.Use(t);\nFileLogger.Info(\"closing\");",
            "string tag = LogIdentity.Session(tab.ServerId);\nFileLogger.Info($\"closing {tag}\");",
            """FileLogger.Info(string.Format(localizer["LogSessionDetached"], LogIdentity.Session(session.ServerId)));""",
            """FileLogger.Info(LogIdentity.Profile(server.InventoryProfileId));""",
            """FileLogger.Warn(SharedSessionIds.DescribeRemint(server.Id));""",
            """FileLogger.Info(string.Format(localizer["X"], paneId));""",
            // A variable that never holds a name, assigned again, or chained.
            "string label = \"x\";\nlabel = \"y\";\nFileLogger.Info($\"x {label}\");",
            "var a = count;\nvar b = a;\nFileLogger.Info($\"x {b}\");",
            // A chained variable out of the block that holds it is not in scope.
            "void A()\n{\n    {\n        var a = tab.Title;\n        var b = a;\n    }\n    FileLogger.Info($\"x {b}\");\n}",
            // Not a user name or a domain: a member read through it, a length, a longer name.
            """FileLogger.Info($"app domain {AppDomain.CurrentDomain.Id}");""",
            """FileLogger.Info($"user name of {server.RdpUsername.Length} characters");""",
            """FileLogger.Info($"domains={domainCount} usernameSource={usernameSourceKind}");""",
            // The alias of another method is not in scope.
            "void A()\n{\n    string label = tab.Title;\n    Other.Use(label);\n}\nvoid B()\n{\n    string label = \"fixed\";\n    FileLogger.Info($\"x {label}\");\n}",
        };

        List<string> flagged = fixtures
            .Where(fixture => NameOffenders(CallsIn("Other.cs", fixture)).Count != 0)
            .ToList();

        Assert.True(
            flagged.Count == 0,
            "An allowed log line was refused:" + Environment.NewLine + string.Join(Environment.NewLine, flagged));
    }

    private static List<LogCall> AllCalls() => CallsByFile().Values.SelectMany(calls => calls).ToList();

    private static Dictionary<string, List<LogCall>> CallsByFile()
    {
        string root = FindRepoRoot();
        IEnumerable<string> paths = WholeDirectories
            .SelectMany(relative => SourceFiles(Path.Combine(root, relative)))
            .Concat(SourceFiles(Path.Combine(root, AppDirectory))
                .Where(path => AppFileName.IsMatch(Path.GetFileName(path))));

        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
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

    private static Dictionary<string, List<LogCall>> SrcCallsByFile()
    {
        string root = FindRepoRoot();
        string source = Path.Combine(root, SourceDirectory);
        Dictionary<string, List<LogCall>> byFile = new(StringComparer.Ordinal);
        foreach (string path in SourceFiles(source))
        {
            string relative = Path.GetRelativePath(source, path).Replace('/', '\\');
            byFile[relative] = CallsIn(relative, File.ReadAllText(path));
        }

        return byFile;
    }

    // The whole call is read, not only its interpolation holes: a bare argument, a string.Format or
    // a localizer format argument names a connection as an interpolated one does. An identity
    // helper call is removed first (its argument is the one sanctioned place for a raw id), and
    // what is left is tested, so a name next to a helper in the same hole is still refused.
    private static List<string> NameOffenders(IEnumerable<LogCall> calls)
    {
        List<string> offenders = new();
        foreach (LogCall call in calls)
        {
            string rest = WithoutHelperCalls(call.Code);
            Match found = NameHole.Match(rest);
            if (!found.Success)
            {
                found = RawIdHole.Match(rest);
            }

            if (!found.Success)
            {
                found = UserIdentityHole.Match(rest);
            }

            if (!found.Success && call.Aliases is not null)
            {
                foreach (string alias in call.Aliases)
                {
                    found = AliasUse(alias).Match(rest);
                    if (found.Success)
                    {
                        break;
                    }
                }
            }

            if (found.Success)
            {
                offenders.Add($"{call.File}: {found.Value} in: {Compact(call.Raw)}");
            }
        }

        return offenders;
    }

    // The variable as a value; its length, count or type is no name.
    private static Regex AliasUse(string name) =>
        new(@"\b" + Regex.Escape(name) + @"\b(?!\s*\.\s*(?:Length|Count|GetType)\b)");

    private static string WithoutHelperCalls(string code)
    {
        StringBuilder builder = new();
        int position = 0;
        foreach (Match match in HelperCallStart.Matches(code))
        {
            if (match.Index < position)
            {
                continue;
            }

            builder.Append(code, position, match.Index - position).Append(' ');
            position = ArgumentsEnd(code, match.Index + match.Length);
        }

        return builder.Append(code, position, code.Length - position).ToString();
    }

    // Local variables assigned straight from a name or a raw id, or from a variable already known
    // (var b = a;), each with the span in which the variable is in scope: from the assignment to
    // the end of the innermost block that holds it.
    private static List<ScopedAlias> AliasesOf(string code)
    {
        List<(int Open, int Close)> blocks = BlocksOf(code);
        List<ScopedAlias> aliases = new();
        foreach (Match match in AliasAssignment.Matches(code))
        {
            string expression = match.Groups[2].Value.Trim();
            if (expression.Contains("LogIdentity", StringComparison.Ordinal) || !PlainChain.IsMatch(expression))
            {
                continue;
            }

            int fallback = expression.IndexOf("??", StringComparison.Ordinal);
            string head = (fallback < 0 ? expression : expression[..fallback]).Trim();
            bool chained = aliases.Any(alias =>
                alias.Name == head && alias.Position < match.Index && match.Index < alias.ScopeEnd);
            if (!chained && !NameHole.IsMatch(head) && !RawIdHole.IsMatch(head) && !UserIdentityHole.IsMatch(head))
            {
                continue;
            }

            int scopeEnd = code.Length;
            int innermostOpen = -1;
            foreach ((int open, int close) in blocks)
            {
                if (open < match.Index && match.Index < close && open > innermostOpen)
                {
                    innermostOpen = open;
                    scopeEnd = close;
                }
            }

            aliases.Add(new ScopedAlias(match.Groups[1].Value, match.Index, scopeEnd));
        }

        return aliases;
    }

    // Literals and comments are blank in the code text, and the braces of an interpolation hole
    // pair up, so every brace pair left is a block.
    private static List<(int Open, int Close)> BlocksOf(string code)
    {
        List<(int Open, int Close)> blocks = new();
        Stack<int> open = new();
        for (int index = 0; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                open.Push(index);
            }
            else if (code[index] == '}' && open.Count > 0)
            {
                blocks.Add((open.Pop(), index));
            }
        }

        while (open.Count > 0)
        {
            blocks.Add((open.Pop(), code.Length));
        }

        return blocks;
    }

    private static IEnumerable<string> SourceFiles(string directory)
    {
        Assert.True(Directory.Exists(directory), $"Source directory not found: {directory}");
        return Directory
            .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsInBuildOutput(directory, path));
    }

    private static bool IsInBuildOutput(string projectDirectory, string path)
    {
        string[] parts = Path.GetRelativePath(projectDirectory, path)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part is "obj" or "bin");
    }

    private static List<string> Offenders(IEnumerable<LogCall> calls) =>
        calls
            .SelectMany(call => call.Holes
                .Where(hole => IdentityHole.IsMatch(hole) || IdentityMember.IsMatch(hole))
                .Select(hole => $"{call.File}: {hole} in: {Compact(call.Raw)}"))
            .ToList();

    private static List<LogCall> CallsIn(string file, string source)
    {
        LexedSource lexed = Lex(source);
        List<ScopedAlias> aliases = AliasesOf(lexed.Code);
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
                holes,
                aliases
                    .Where(alias => alias.Position < start.Index && start.Index < alias.ScopeEnd)
                    .Select(alias => alias.Name)
                    .ToList()));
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

    private sealed record LogCall(
        string File,
        string Raw,
        string Code,
        IReadOnlyList<string> Holes,
        IReadOnlyList<string>? Aliases = null);

    private sealed record ScopedAlias(string Name, int Position, int ScopeEnd);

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
