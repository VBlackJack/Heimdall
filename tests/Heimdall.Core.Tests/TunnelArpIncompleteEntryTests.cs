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

using Heimdall.Core.Discovery;

namespace Heimdall.Core.Tests;

public sealed class TunnelArpIncompleteEntryTests
{
    [Fact]
    public void ParseArpHosts_SkipsTheEntriesLeftByAddressesThatNeverAnswered()
    {
        var subnet = new HashSet<string> { "192.0.2.1", "192.0.2.2", "192.0.2.3", "192.0.2.4" };
        const string table =
            "192.0.2.1        0x1         0x2         aa:bb:cc:dd:ee:01     *        eth0\n" +
            "192.0.2.2        0x1         0x0         00:00:00:00:00:00     *        eth0\n" +
            "192.0.2.3                        (incomplete)                              eth0\n" +
            "192.0.2.4        ether   aa:bb:cc:dd:ee:04   C                     eth0\n";

        var found = TunnelOutputParser.ParseArpHosts(table, subnet);

        Assert.Equal(new[] { "192.0.2.1", "192.0.2.4" }, found.Order());
    }
}
