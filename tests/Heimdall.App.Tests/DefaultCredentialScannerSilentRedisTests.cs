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

using Heimdall.App.Services;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A Redis server that never answers the PING: the check times out, which is not a rejection. This
/// class holds the 5 s wait alone so it runs in parallel with the others.
/// </summary>
public class DefaultCredentialScannerSilentRedisTests
{
    [Fact]
    public async Task ASilentRedis_TimesOut_IsNotTested_AndStopsThePort()
    {
        using var server = new ScriptedTcpServer((_, ct) => Task.Delay(Timeout.Infinite, ct));

        CredTestResultDto result = await CredentialScanTestScanner.Create().TestCredentialAsync(
            CredentialScanTestScanner.Loopback, server.Port, "Redis", "root", "root", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, result.Status);
        Assert.True(result.ConnectionFailed);
        Assert.StartsWith(DefaultCredentialScanner.TimedOutDetailKey + "|Redis|", result.ErrorDetail, StringComparison.Ordinal);
    }
}
