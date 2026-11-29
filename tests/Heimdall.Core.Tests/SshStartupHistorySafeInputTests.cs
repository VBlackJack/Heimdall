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

using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests;

public sealed class SshStartupHistorySafeInputTests
{
    [Fact]
    public void TheExportLine_StartsWithTheHistoryIgnorePrefix()
    {
        string? payload = SshStartupCommandPolicy.BuildHistorySafeInitialShellInput(["TOKEN=abc"], null);

        Assert.Equal(" export TOKEN='abc'\n", payload);
        Assert.StartsWith(SshStartupCommandPolicy.HistoryIgnorePrefix + "export ", payload, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStartupCommandLine_IsNotPrefixed()
    {
        string? payload = SshStartupCommandPolicy.BuildHistorySafeInitialShellInput(
            ["EDITOR=vim"],
            "tmux new -As ops");

        Assert.Equal(" export EDITOR='vim'\ntmux new -As ops\n", payload);
    }

    [Fact]
    public void ACommandAlone_CarriesNoPrefix()
    {
        Assert.Equal(
            "tmux new -As ops\n",
            SshStartupCommandPolicy.BuildHistorySafeInitialShellInput([], "tmux new -As ops"));
    }

    [Fact]
    public void NothingToSend_ReturnsNull()
    {
        Assert.Null(SshStartupCommandPolicy.BuildHistorySafeInitialShellInput([], null));
        Assert.Null(SshStartupCommandPolicy.BuildHistorySafeInitialShellInput(["1BAD=x"], "  "));
    }

    [Fact]
    public void BothBuilders_AgreeApartFromThePrefix()
    {
        string? plain = SshStartupCommandPolicy.BuildInitialShellInput(["A=1", "B=2"], "uptime");
        string? safe = SshStartupCommandPolicy.BuildHistorySafeInitialShellInput(["A=1", "B=2"], "uptime");

        Assert.Equal(SshStartupCommandPolicy.HistoryIgnorePrefix + plain, safe);
    }
}
