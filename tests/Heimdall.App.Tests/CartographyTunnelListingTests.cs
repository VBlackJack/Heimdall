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
using Heimdall.Core.Discovery;

namespace Heimdall.App.Tests;

/// <summary>A gateway scan does not list an address that never answered and shows nothing.</summary>
public sealed class CartographyTunnelListingTests
{
    [Fact]
    public void AnAddressThatNeverAnswered_WithNothingFound_IsNotListed()
    {
        Assert.False(CartographyScanner.ShouldListTunnelHost(answered: false, Host(null)));
    }

    [Fact]
    public void AnAddressThatAnswered_IsListed_EvenWithNothingFound()
    {
        Assert.True(CartographyScanner.ShouldListTunnelHost(answered: true, Host(null)));
    }

    [Fact]
    public void AnAddressWithAName_IsListed()
    {
        Assert.True(CartographyScanner.ShouldListTunnelHost(answered: false, Host("printer.example.com")));
    }

    private static HostScanResult Host(string? hostname) =>
        new("192.0.2.10", hostname, true, 0, [], null, []);
}
