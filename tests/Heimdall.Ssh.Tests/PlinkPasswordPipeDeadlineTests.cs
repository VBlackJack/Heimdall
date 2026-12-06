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

using System.Diagnostics;
using System.IO.Pipes;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The password pipe's deadline covers the hand-over too: a launcher that connects and then does
/// not read in time must not be able to read the password afterwards.
/// </summary>
public sealed class PlinkPasswordPipeDeadlineTests
{
    private const string Password = "deadline-secret";
    private const string PipeNamespace = @"\\.\pipe\";
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ClientPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task AClientThatConnectsAndReadsOnlyAfterTheDeadlineGetsNothing()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        pipe.Serve(Environment.ProcessId, Deadline);

        using NamedPipeClientStream client = new(".", pipe.Name, PipeDirection.In, PipeOptions.Asynchronous);
        Stopwatch sinceServe = Stopwatch.StartNew();
        await client.ConnectAsync((int)Patience.TotalMilliseconds);
        Assert.True(
            client.IsConnected && sinceServe.Elapsed < Deadline,
            "The client must connect before the deadline, otherwise the test proves nothing.");

        await Task.Delay(ClientPause);

        using CancellationTokenSource readBound = new(Patience);
        byte[] buffer = new byte[64];
        int read = await client.ReadAsync(buffer, readBound.Token);

        Assert.Equal(0, read);

        client.Dispose();
        await AssertNameGoneAsync(pipe.Name);
    }

    private static async Task AssertNameGoneAsync(string name)
    {
        // Lists the pipe namespace instead of connecting: a connect would occupy the instance.
        DateTime limit = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < limit)
        {
            if (!Directory.GetFiles(PipeNamespace).Any(path => path.EndsWith(name, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The pipe stayed open.");
    }
}
