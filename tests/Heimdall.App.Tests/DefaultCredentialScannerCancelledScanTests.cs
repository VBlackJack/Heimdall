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

namespace Heimdall.App.Tests;

/// <summary>A scan the user cancels never turns the half-finished check into a row.</summary>
public class DefaultCredentialScannerCancelledScanTests
{
    [Fact]
    public async Task ACancelledScan_AgainstASilentFtp_ThrowsAndReportsNoRow()
    {
        using var server = new ScriptedTcpServer((_, ct) => Task.Delay(Timeout.Infinite, ct));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CredentialScanTestScanner.Create().TestCredentialAsync(
                CredentialScanTestScanner.Loopback, server.Port, "FTP", "root", "root", cts.Token));
    }
}
