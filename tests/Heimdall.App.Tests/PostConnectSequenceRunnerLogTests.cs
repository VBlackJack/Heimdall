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
using Heimdall.App.Services.PostConnect;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// A step that cannot be sent is logged by its number and the failure type: its text can hold a
/// password or a token. Read from the bytes the logger wrote.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class PostConnectSequenceRunnerLogTests : IDisposable
{
    private const int IdleFlushIntervalMs = 60000;

    private readonly string _logDirectory =
        Path.Combine(Path.GetTempPath(), $"heimdall-postconnect-log-{Guid.NewGuid():N}");

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public PostConnectSequenceRunnerLogTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: IdleFlushIntervalMs);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task AFailedStep_IsLoggedWithoutItsText()
    {
        string secret = "secret-" + Guid.NewGuid().ToString("N");

        PostConnectRunResult result = await new PostConnectSequenceRunner().RunAsync(
            [new PostConnectStep { Input = "export TOKEN=" + secret, DelayMs = 0 }],
            static input => throw new InvalidOperationException("not connected: " + input),
            progress: null,
            CancellationToken.None);

        Assert.Equal(1, result.StepsFailed);
        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream);
        string log = reader.ReadToEnd();
        Assert.Contains("literal step 1/1 failed (InvalidOperationException)", log, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
    }
}
