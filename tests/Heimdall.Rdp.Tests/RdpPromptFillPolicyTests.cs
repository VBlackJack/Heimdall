/*
 * Copyright 2027 Julien Bombled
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

namespace Heimdall.Rdp.Tests;

public sealed class RdpPromptFillPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AProfileWithoutAGatewayMayFill(string? gateway)
        => Assert.True(RdpPromptFillPolicy.MayFill(gateway));

    [Theory]
    [InlineData("gateway.example.test")]
    // Also the target's own name: the prompt can still be the gateway's.
    [InlineData("rdp.example.test")]
    public void AProfileNamingAGatewayMayNotFill(string gateway)
        => Assert.False(RdpPromptFillPolicy.MayFill(gateway));
}
