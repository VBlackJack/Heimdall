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

namespace Heimdall.Core.Tests;

/// <summary>
/// Source guard: no log call of the command credential provider writes the server host, the user
/// name, the entry title or the port, which identify the target of the credential lookup.
/// </summary>
public sealed class CommandCredentialProviderLogGuardTests
{
    // Floor: 8 FileLogger calls measured on 2026-12-06.
    private const int MinimumLogCalls = 8;

    // Identifiers of the provider that hold the lookup target, the command line or a secret.
    private const string Id =
        @"\b(?:serverHost|host|username|resolvedUsername|title|port|template|_commandTemplate"
        + @"|_usernameCommandTemplate|expandedCommand|executable|arguments|password|resolved"
        + @"|stdout|output|_unlockSecret|_databasePath|_keyFilePath)\b";

    private static readonly Regex LogCall = new(
        @"FileLogger\s*\.\s*\w+\s*\((?<body>.*?)\)\s*;",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex ForbiddenIdentifier = new(
        // An interpolation hole naming one of the identifiers.
        @"\{[^{}]*" + Id + @"[^{}]*\}"
        // An identifier passed as an argument or concatenated after an opening parenthesis, comma or plus.
        + @"|[(,+]\s*@?" + Id
        // An identifier followed by a plus, comma or closing parenthesis.
        + "|" + Id + @"\s*[+,)]"
        // A member read that yields the host, user name, password, title, port or arguments.
        + @"|\.\s*(?:Host|UserName|Username|User|Password|Title|Port|Arguments)\b",
        RegexOptions.Compiled);

    [Fact]
    public void LogCallsDoNotWriteTheLookupTarget()
    {
        string source = File.ReadAllText(
            Path.Combine(FindRepoRoot(), "src", "Heimdall.Core", "Security", "CommandCredentialProvider.cs"));

        MatchCollection calls = LogCall.Matches(source);
        Assert.True(calls.Count >= MinimumLogCalls, "The guard must reach the log calls of the provider.");

        var offenders = calls
            .Select(m => m.Value)
            .Where(v => ForbiddenIdentifier.IsMatch(v))
            .ToList();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("FileLogger.Info($\"executing command for host={serverHost}\");")]
    [InlineData("FileLogger.Info($\"h={serverHost.Trim()}\");")]
    [InlineData("FileLogger.Info(\"h=\" + serverHost);")]
    [InlineData("FileLogger.Info(serverHost + \" x\");")]
    [InlineData("FileLogger.Info(string.Format(\"h={0}\", serverHost));")]
    [InlineData("FileLogger.Info(username);")]
    [InlineData("FileLogger.Info($\"{server.Host}\");")]
    [InlineData("FileLogger.Warn($\"got {password}\");")]
    public void GuardCatchesALogCallThatWritesTheTarget(string statement)
    {
        Match call = LogCall.Match(statement);

        Assert.True(call.Success);
        Assert.Matches(ForbiddenIdentifier, call.Value);
    }

    [Fact]
    public void GuardAcceptsAFixedMessageThatOnlyMentionsAWord()
    {
        Match call = LogCall.Match("FileLogger.Warn(\"CommandCredentialProvider: username command timed out\");");

        Assert.True(call.Success);
        Assert.DoesNotMatch(ForbiddenIdentifier, call.Value);
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Heimdall.slnx")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new InvalidOperationException("Heimdall.slnx not found above the test directory.");
    }
}
