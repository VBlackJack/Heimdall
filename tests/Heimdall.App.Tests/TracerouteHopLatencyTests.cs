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

using System.Net.NetworkInformation;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>.NET fills the round trip time of a successful reply only.</summary>
public sealed class TracerouteHopLatencyTests
{
    [Theory]
    [InlineData(IPStatus.TtlExpired, 0L, 12L, 12L)]
    [InlineData(IPStatus.Success, 7L, 12L, 7L)]
    public void AHop_HasTheLatencyThatWasObserved(IPStatus status, long roundtrip, long measured, long expected)
    {
        Assert.Equal(expected, TracerouteService.ReadHopLatency(status, roundtrip, measured));
    }
}
