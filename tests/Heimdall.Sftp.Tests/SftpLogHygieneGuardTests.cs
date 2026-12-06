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

using System.Text;
using System.Text.RegularExpressions;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Keeps the FTP and SFTP browsers from writing a remote path, a local path, a host, a user name,
/// server error text or an exception message to the log.
/// </summary>
/// <remarks>
/// <para>A remote path such as /home/name/... carries the account name, and an exception message from
/// the transport can quote the path, the host or the server's own wording. A log line states the
/// exception type and HResult, a count, or fixed text.</para>
/// <para>The shared source-statement readers blank every string literal, which would hide the
/// interpolation this guard looks for, so the source is read here with comments removed and literals
/// kept. <c>RemoteFileEditor.cs</c> and <c>RemoteFileStamp.cs</c> are exempt on purpose: they belong
/// to other lots and are listed by name so the exemption can be read and revoked.</para>
/// </remarks>
public sealed class SftpLogHygieneGuardTests
{
    private static readonly string[] ExemptFileNames =
    {
        "RemoteFileEditor.cs",
        "RemoteFileStamp.cs",
    };

    private static readonly Regex LoggerCallStart = new(
        @"FileLogger\s*\.\s*(?:Warn|Info|Error|Debug)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex InterpolationHole = new(@"\{(?<expression>[^{}]*)\}", RegexOptions.Compiled);

    // Holes that are exempt from the forbidden list, and only in SftpBrowser.cs. They carry host:port
    // on the no-clobber failure line (the endpoint) and the host-key refusal wording (the refusal).
    // The exemption is parked for an owner decision: SftpNoClobberGuardTests pins connectionParams.Host
    // and Port in that helper, so removing the host there needs an edit of that existing test.
    private const string ParkedHostPortFile = "SftpBrowser.cs";

    private static readonly string[] ParkedHostPortHoles = { "endpoint", "refusal" };

    private static readonly Regex ForbiddenHoleExpression = new(
        @"path|fullname|filename|host|user|stderr|standarderror|endpoint|refusal|\.message\b|\bmessage\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // A whole exception in a hole: a bare identifier named like one, since its ToString carries the
    // message, the stack and the inner exceptions.
    private static readonly Regex WholeExceptionHole = new(
        @"^\s*[A-Za-z_]\w*(?:exception|ex|failure|fault)\s*$|^\s*(?:exception|ex|failure|fault)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WholeExceptionAnywhere = new(
        @"\bInnerException\b|\.ToString\s*\(",
        RegexOptions.Compiled);

    // Plain concatenation outside any literal: + remotePath, + ex, + host.name and the like.
    private static readonly Regex ForbiddenConcatenation = new(
        @"\+\s*[\w.]*(?:path|fullname|filename|host|user|stderr|standarderror|message|exception|ex|failure|fault)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExceptionMessageAnywhere = new(
        @"\.Message\b|\.StandardError\b|\bstandardError\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoFileLoggerCall_InTheSftpProject_InterpolatesAPathAHostOrAnExceptionMessage()
    {
        string projectDirectory = Path.Combine(FindRepoRoot(), "src", "Heimdall.Sftp");
        List<string> offences = [];
        List<string> scanned = [];
        int callCount = 0;

        foreach (string file in Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (IsInBuildOutput(projectDirectory, file) || ExemptFileNames.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            scanned.Add(name);
            foreach (string arguments in LoggerCallArguments(File.ReadAllText(file)))
            {
                callCount++;
                string? offence = FindOffence(arguments, name);
                if (offence is not null)
                {
                    offences.Add($"{name}: {offence}");
                }
            }
        }

        // The scan has to reach the two browsers and at least ten logger calls, or an
        // empty result would pass for the wrong reason.
        Assert.Contains("FtpBrowser.cs", scanned);
        Assert.Contains("SftpBrowser.cs", scanned);
        Assert.DoesNotContain("RemoteFileEditor.cs", scanned);
        Assert.DoesNotContain("RemoteFileStamp.cs", scanned);
        Assert.True(callCount >= 10, $"only {callCount} FileLogger calls were read; the scan is not reaching the sources.");

        Assert.True(offences.Count == 0, "log calls that carry a path, host or exception message:" + Environment.NewLine
            + string.Join(Environment.NewLine, offences));
    }

    [Fact]
    public void TheScan_FlagsTheRollbackLineThatNamedTheTemporaryPath()
    {
        const string source = """
            private void Rollback()
            {
                FileLogger.Warn($"FTP temp upload rollback failed for '{tempRemotePath}': {ex.Message}");
            }
            """;

        string[] calls = LoggerCallArguments(source).ToArray();

        Assert.Single(calls);
        Assert.NotNull(FindOffence(calls[0], "Fixture.cs"));
    }

    [Fact]
    public void TheScan_AcceptsATypeAndHResultLine_AndIgnoresAnExampleInAComment()
    {
        const string source = """
            // FileLogger.Warn($"never {remotePath} {ex.Message}");
            FileLogger.Warn($"FTP temp upload rollback failed ({ex.GetType().Name}, HResult 0x{ex.HResult:X8}).");
            FileLogger.Warn("a fixed sentence, with a ) and a {brace");
            """;

        string[] calls = LoggerCallArguments(source).ToArray();

        Assert.Equal(2, calls.Length);
        Assert.All(calls, call => Assert.Null(FindOffence(call, "Fixture.cs")));
    }

    [Theory]
    [InlineData("FileLogger.Warn($\"rollback failed for '{tempRemotePath}'.\");")]
    [InlineData("FileLogger.Warn($\"rollback failed ({ex}).\");")]
    [InlineData("FileLogger.Warn($\"rollback failed {failure}\");")]
    [InlineData("FileLogger.Warn($\"rollback failed {ex.InnerException?.GetType().Name}\");")]
    [InlineData("FileLogger.Warn($\"rollback failed {ex.ToString()}\");")]
    [InlineData("FileLogger.Warn(\"rollback failed for \" + tempRemotePath);")]
    [InlineData("FileLogger.Warn(\"rollback failed: \" + ex);")]
    [InlineData("FileLogger.Warn(\"rollback failed on \" + connectionParams.Host);")]
    public void TheScan_FlagsEachMutantShape(string statement)
    {
        string[] calls = LoggerCallArguments(statement).ToArray();

        Assert.Single(calls);
        Assert.NotNull(FindOffence(calls[0], "Fixture.cs"));
    }

    [Fact]
    public void TheParkedHostPortHoles_AreAcceptedOnlyInTheFileThatOwnsThem()
    {
        const string statement = "FileLogger.Warn($\"[x] {operation} failed to {endpoint} ({failure.GetType().Name}).\");";
        string[] calls = LoggerCallArguments(statement).ToArray();

        Assert.Null(FindOffence(calls[0], "SftpBrowser.cs"));
        Assert.NotNull(FindOffence(calls[0], "FtpBrowser.cs"));
    }

    private static string? FindOffence(string arguments, string fileName)
    {
        if (ExceptionMessageAnywhere.IsMatch(arguments))
        {
            return $"reads an exception message or server error text: {arguments.Trim()}";
        }

        if (WholeExceptionAnywhere.IsMatch(arguments))
        {
            return $"writes a whole exception: {arguments.Trim()}";
        }

        if (ForbiddenConcatenation.IsMatch(BlankedLiterals(arguments)))
        {
            return $"concatenates a path, host, user or exception: {arguments.Trim()}";
        }

        foreach (Match hole in InterpolationHole.Matches(arguments))
        {
            string expression = hole.Groups["expression"].Value;
            if (WholeExceptionHole.IsMatch(expression))
            {
                return $"writes the whole exception '{expression}': {arguments.Trim()}";
            }

            bool parked = string.Equals(fileName, ParkedHostPortFile, StringComparison.Ordinal)
                && ParkedHostPortHoles.Contains(expression.Trim(), StringComparer.Ordinal);
            if (!parked && ForbiddenHoleExpression.IsMatch(expression))
            {
                return $"interpolates '{expression}': {arguments.Trim()}";
            }
        }

        return null;
    }

    // The arguments with the inside of every string literal removed, so only code is left to read.
    private static string BlankedLiterals(string arguments)
    {
        StringBuilder result = new(arguments.Length);
        int index = 0;
        while (index < arguments.Length)
        {
            if (arguments[index] == '"')
            {
                index = EndOfStringLiteral(arguments, index);
                result.Append("\"\"");
            }
            else
            {
                result.Append(arguments[index]);
                index++;
            }
        }

        return result.ToString();
    }

    private static IEnumerable<string> LoggerCallArguments(string source)
    {
        string code = WithoutComments(source);
        foreach (Match start in LoggerCallStart.Matches(code))
        {
            int index = start.Index + start.Length;
            int depth = 1;
            StringBuilder arguments = new();
            while (index < code.Length)
            {
                char current = code[index];
                if (current == '"')
                {
                    int end = EndOfStringLiteral(code, index);
                    arguments.Append(code, index, end - index);
                    index = end;
                    continue;
                }

                if (current == '(')
                {
                    depth++;
                }
                else if (current == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        break;
                    }
                }

                arguments.Append(current);
                index++;
            }

            yield return arguments.ToString();
        }
    }

    // The index just after the closing quote of the literal that opens at 'open'. A verbatim literal
    // doubles its quotes; every other one escapes with a backslash.
    private static int EndOfStringLiteral(string code, int open)
    {
        bool verbatim = open > 0 && (code[open - 1] == '@' || (open > 1 && code[open - 1] == '$' && code[open - 2] == '@'));
        int index = open + 1;
        while (index < code.Length)
        {
            if (!verbatim && code[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (code[index] == '"')
            {
                if (verbatim && index + 1 < code.Length && code[index + 1] == '"')
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            index++;
        }

        return code.Length;
    }

    // Removes line and block comments and keeps every string literal whole.
    private static string WithoutComments(string source)
    {
        StringBuilder result = new(source.Length);
        int index = 0;
        while (index < source.Length)
        {
            char current = source[index];
            if (current == '"')
            {
                int end = EndOfStringLiteral(source, index);
                result.Append(source, index, end - index);
                index = end;
            }
            else if (current == '/' && index + 1 < source.Length && source[index + 1] == '/')
            {
                while (index < source.Length && source[index] != '\n')
                {
                    index++;
                }
            }
            else if (current == '/' && index + 1 < source.Length && source[index + 1] == '*')
            {
                int close = source.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = close < 0 ? source.Length : close + 2;
            }
            else
            {
                result.Append(current);
                index++;
            }
        }

        return result.ToString();
    }

    private static bool IsInBuildOutput(string projectDirectory, string file)
    {
        string relative = Path.GetRelativePath(projectDirectory, file);
        return relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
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
