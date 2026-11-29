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

/// <summary>Pins the canonical form of stored trust-store keys, bracketed hosts and the memoization included.</summary>
public sealed class HostKeyHostNameStoredKeyTests
{
    [Fact]
    public void CanonicalKeyOfStored_ABracketedHostKey_IsTheSameHostAsTheUnbracketedSpelling()
    {
        string stored = HostKeyFormats.MakeKey("[2001:DB8::1]", 22);

        Assert.Equal("[[2001:DB8::1]]:22", stored);
        Assert.Equal(HostKeyHostName.CanonicalKey("2001:db8::1", 22), HostKeyHostName.CanonicalKeyOfStored(stored));
        Assert.Equal("[::1]:2222", HostKeyHostName.CanonicalKeyOfStored("[[0:0:0:0:0:0:0:1]]:2222"));
    }

    [Fact]
    public void CanonicalKeyOfStored_ABracketedKeyWithAnInvalidPort_IsReturnedVerbatim()
    {
        Assert.Equal("[[::1]]:0", HostKeyHostName.CanonicalKeyOfStored("[[::1]]:0"));
        Assert.Equal("[[::1]]:99999", HostKeyHostName.CanonicalKeyOfStored("[[::1]]:99999"));
    }

    [Fact]
    public void CanonicalKeyOfStored_StaysCorrectPastTheCacheBound()
    {
        for (int i = 0; i < 5000; i++)
        {
            Assert.Equal($"host{i}.corp:22", HostKeyHostName.CanonicalKeyOfStored($"HOST{i}.corp.:22"));
        }

        Assert.Equal("host1.corp:22", HostKeyHostName.CanonicalKeyOfStored("HOST1.corp.:22"));
        Assert.Equal("host4999.corp:22", HostKeyHostName.CanonicalKeyOfStored("HOST4999.corp.:22"));
    }
}
