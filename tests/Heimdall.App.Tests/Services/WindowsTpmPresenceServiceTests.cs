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

using System.Runtime.Versioning;
using Heimdall.App.Services;

namespace Heimdall.App.Tests.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsTpmPresenceServiceTests
{
    private const uint TpmVersion12 = 1;
    private const uint TpmVersionUnknown = 0;

    [Fact]
    public async Task IsTpm2PresentAsync_SuccessWithVersion20_ReturnsTrue()
    {
        var service = new WindowsTpmPresenceService(
            () => (WindowsTpmPresenceService.TBS_SUCCESS, WindowsTpmPresenceService.TPM_VERSION_20));

        bool present = await service.IsTpm2PresentAsync();

        Assert.True(present);
    }

    [Fact]
    public async Task IsTpm2PresentAsync_SuccessWithVersion12_ReturnsFalse()
    {
        var service = new WindowsTpmPresenceService(
            () => (WindowsTpmPresenceService.TBS_SUCCESS, TpmVersion12));

        bool present = await service.IsTpm2PresentAsync();

        Assert.False(present);
    }

    [Fact]
    public async Task IsTpm2PresentAsync_TpmNotFound_ReturnsFalse()
    {
        var service = new WindowsTpmPresenceService(
            () => (WindowsTpmPresenceService.TBS_E_TPM_NOT_FOUND, TpmVersionUnknown));

        bool present = await service.IsTpm2PresentAsync();

        Assert.False(present);
    }

    [Fact]
    public async Task IsTpm2PresentAsync_WhenProbeThrows_ReturnsFalse()
    {
        var service = new WindowsTpmPresenceService(
            () => throw new InvalidOperationException("Simulated TBS failure"));

        bool present = await service.IsTpm2PresentAsync();

        Assert.False(present);
    }
}
