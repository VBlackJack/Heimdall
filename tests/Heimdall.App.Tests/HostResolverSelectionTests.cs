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

using System.Net;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>Covers which address a resolved host list gives to the probes.</summary>
public sealed class HostResolverSelectionTests
{
    private static readonly IPAddress V6 = IPAddress.Parse("2001:db8::1");
    private static readonly IPAddress V4 = IPAddress.Parse("192.0.2.10");

    [Fact]
    public void SelectAddress_PrefersIPv4_WhenIPv6IsListedFirst()
    {
        Assert.Equal(V4, HostResolver.SelectAddress([V6, V4]));
    }

    [Fact]
    public void SelectAddress_FallsBackToTheFirstAddress_WhenThereIsNoIPv4()
    {
        Assert.Equal(V6, HostResolver.SelectAddress([V6]));
    }

    [Fact]
    public void SelectAddress_ThrowsTheResolutionException_WhenTheListIsEmpty()
    {
        Assert.Throws<HostResolutionException>(() => HostResolver.SelectAddress([]));
    }
}
