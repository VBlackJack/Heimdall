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

using System.Net.Http;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Updates;

namespace Heimdall.Core.Tests;

/// <summary>
/// Real failures driven through call sites that used to write the text of the exception: the log
/// line names the exception type and keeps nothing the thrower wrote.
/// </summary>
[Collection("FileLogger")]
public sealed class LogLinesWithoutExceptionTextTests : IDisposable
{
    private const string SecretText = "secret-host-text-7Q.example";

    private readonly string _root;

    private readonly string _logDirectory;

    public LogLinesWithoutExceptionTextTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "Heimdall.Tests." + Guid.NewGuid().ToString("N"));
        _logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public async Task ReleaseCheck_TransportFailure_LogsTheTypeAndNotTheThrownText()
    {
        using HttpClient httpClient = new(new ThrowingHandler(new HttpRequestException(SecretText)));
        GitHubReleaseClient client = new(httpClient, "2026.061501");

        await client.GetLatestReleaseAsync("owner", "repo", CancellationToken.None);

        string log = ReadLog();
        Assert.Contains("GitHub release check error", log, StringComparison.Ordinal);
        Assert.Contains("HttpRequestException", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssetTextFetch_TransportFailure_LogsTheTypeAndNotTheThrownText()
    {
        using HttpClient httpClient = new(new ThrowingHandler(new HttpRequestException(SecretText)));
        GitHubReleaseClient client = new(httpClient, "2026.061501");

        await client.GetAssetTextAsync("https://github.com/VBlackJack/Heimdall/releases/download/v2026.061502/SHA256SUMS.txt", CancellationToken.None);

        string log = ReadLog();
        Assert.Contains("HttpRequestException", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretText, log, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitLayoutMemory_UnreadableFile_LogsTheTypeAndNotTheParserText()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "split-layouts.json"), "{ \"entries\": [ 1 ");

        _ = new SplitLayoutMemory(_root);

        string log = ReadLog();
        Assert.Contains("Failed to load split layout memory", log, StringComparison.Ordinal);
        Assert.Contains("Json", log, StringComparison.Ordinal);
        Assert.DoesNotContain("BytePositionInLine", log, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateOutcomeStore_ClearBlockedByAFolder_LogsTheTypeAndNotThePath()
    {
        string data = Path.Combine(_root, "unique-data-folder-4Z");
        Directory.CreateDirectory(Path.Combine(data, "update-attempt.json"));
        UpdateOutcomeStore store = new(data);

        store.Clear();

        string log = ReadLog();
        Assert.Contains("Update attempt record not cleared", log, StringComparison.Ordinal);
        Assert.Contains("UnauthorizedAccessException", log, StringComparison.Ordinal);
        Assert.DoesNotContain("unique-data-folder-4Z", log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string? logFile = Directory.GetFiles(_logDirectory, "heimdall_*.log").FirstOrDefault();
        return logFile is null ? string.Empty : File.ReadAllText(logFile);
    }

    private sealed class ThrowingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw failure;
    }
}
