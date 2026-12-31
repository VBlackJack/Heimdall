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
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

/// <summary>
/// The reachability monitor reads the whole inventory at every cycle, so a diagnostic written at
/// each load fills the log with the same lines for as long as the application runs.
/// </summary>
[Collection("FileLogger")]
public sealed class ConfigManagerRepeatedDiagnosticsLogTests : IDisposable
{
    private const string ServersLine = "Configuration diagnostics for servers.json";
    private const string SettingsLine = "Configuration diagnostics for settings.json";
    private const int InvalidPort = 70000;

    private readonly string _tempDirectory;
    private readonly string _logDirectory;
    private readonly ConfigManager _manager;

    public ConfigManagerRepeatedDiagnosticsLogTests()
    {
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "Heimdall.RepeatedDiagnostics.Tests." + Guid.NewGuid().ToString("N"));
        _logDirectory = Path.Combine(_tempDirectory, "logs");
        Directory.CreateDirectory(Path.Combine(_tempDirectory, "config"));
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory);
        _manager = new ConfigManager(_tempDirectory);
    }

    public void Dispose()
    {
        FileLogger.Flush();
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task LoadServersAsync_SameDiagnosticsAtEveryLoad_AreWrittenOnce()
    {
        // Above the quoting limit, so the summary and its Debug detail are both at stake.
        await WriteServersAsync(ConfigManager.MaxQuotedValidationDiagnostics + 1);

        await LoadServersAsync(times: 4);

        Assert.Equal(
            ["[WARN]", "[DEBUG]"],
            LinesWith(ServersLine).Select(line => line.Contains("[WARN]", StringComparison.Ordinal) ? "[WARN]" : "[DEBUG]"));
    }

    [Fact]
    public async Task LoadServersAsync_ChangedDiagnostics_AreWrittenAgainOnce()
    {
        await WriteServersAsync(invalidCount: 2);
        await LoadServersAsync(times: 2);

        await WriteServersAsync(invalidCount: 1);
        await LoadServersAsync(times: 2);

        IReadOnlyList<string> lines = LinesWith(ServersLine);
        Assert.Equal(2, lines.Count);
        Assert.Contains("2 total", lines[0], StringComparison.Ordinal);
        Assert.Contains("1 total", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadServersAsync_DiagnosticsThatWentAwayAndCameBack_AreWrittenAgain()
    {
        await WriteServersAsync(invalidCount: 1);
        await LoadServersAsync(times: 1);
        await WriteServersAsync(invalidCount: 0);
        await LoadServersAsync(times: 1);

        await WriteServersAsync(invalidCount: 1);
        await LoadServersAsync(times: 1);

        Assert.Equal(2, LinesWith(ServersLine).Count);
    }

    [Fact]
    public async Task LoadServersAsync_DiagnosticsMetWhileLoggingWasOff_AreWrittenOnceItIsOn()
    {
        await WriteServersAsync(invalidCount: 1);
        FileLogger.SetEnabled(false);
        await LoadServersAsync(times: 1);
        FileLogger.SetEnabled(true);

        await LoadServersAsync(times: 2);

        Assert.Single(LinesWith(ServersLine));
    }

    [Fact]
    public async Task Load_EachDocumentRemembersItsOwnDiagnostics()
    {
        await WriteServersAsync(invalidCount: 1);
        await File.WriteAllTextAsync(
            _manager.SettingsPath,
            $$"""{ "sshGateways": [ { "id": "gw", "name": "gw", "host": "gw.example.test", "port": {{InvalidPort}}, "user": "ops" } ] }""");

        for (int load = 0; load < 3; load++)
        {
            await _manager.LoadSettingsAsync();
            await _manager.LoadServersAsync();
        }

        Assert.Single(LinesWith(ServersLine));
        Assert.Single(LinesWith(SettingsLine));
    }

    private async Task LoadServersAsync(int times)
    {
        for (int load = 0; load < times; load++)
        {
            await _manager.LoadServersAsync();
        }
    }

    /// <summary>Writes an inventory of one valid session and <paramref name="invalidCount"/> others.</summary>
    private async Task WriteServersAsync(int invalidCount)
    {
        StringBuilder json = new("[ " + Server("valid", port: 22));
        for (int index = 0; index < invalidCount; index++)
        {
            json.Append(", ").Append(Server($"invalid-{index}", InvalidPort));
        }

        await File.WriteAllTextAsync(_manager.ServersPath, json.Append(" ]").ToString());
    }

    private static string Server(string id, int port) =>
        $$"""{ "id": "{{id}}", "displayName": "{{id}}", "connectionType": "SSH", "remoteServer": "host.example.test", "sshPort": {{port}} }""";

    private IReadOnlyList<string> LinesWith(string text)
    {
        FileLogger.Flush();
        return [.. Directory.GetFiles(_logDirectory)
            .SelectMany(ReadSharedLines)
            .Where(line => line.Contains(text, StringComparison.Ordinal))];
    }

    private static IEnumerable<string> ReadSharedLines(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
