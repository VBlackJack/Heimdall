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

/// <summary>A host served from the knowledge base was not observed again.</summary>
public sealed class KnowledgeBaseCachedHostTests
{
    private const string Address = "10.0.0.5";

    [Fact]
    public void MergeSnapshot_LeavesAHostServedFromTheKnowledgeBaseAsItWas()
    {
        DateTime seen = DateTime.UtcNow.AddHours(-3);
        var host = new HostScanResult(
            Address, "srv", true, 1, [new ServiceResult(22, true, "ssh", null, null, 0)], null, []);
        NetworkKnowledgeBase kb = KnowledgeBaseManager.MergeSnapshot(
            KnowledgeBaseManager.CreateEmpty(), Snapshot(seen, host));

        kb = KnowledgeBaseManager.MergeSnapshot(
            kb, Snapshot(DateTime.UtcNow, host with { FromKnowledgeBase = true }));

        KnownHost known = KnowledgeBaseManager.Lookup(kb, Address)!;
        Assert.Equal(seen, known.LastSeen);
        Assert.Equal(seen, known.IsAlive!.ObservedAt);
        Assert.Equal(seen, Assert.Single(known.Services).ObservedAt);
    }

    private static NetworkScanSnapshot Snapshot(DateTime at, HostScanResult host) => new(
        "id",
        at,
        new ScanProfile(Address + "/32", ScanDepth.Quick, null, 1, 200, false, false),
        null,
        TimeSpan.Zero,
        [host]);
}
