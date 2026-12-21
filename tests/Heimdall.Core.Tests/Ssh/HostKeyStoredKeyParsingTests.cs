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

namespace Heimdall.Core.Tests.Ssh;

public sealed class HostKeyStoredKeyParsingTests
{
    [Theory]
    [InlineData("web01.corp.example.com", 22)]
    [InlineData("web01.corp.example.com", 2222)]
    [InlineData("10.0.0.1", 22)]
    [InlineData("10.0.0.1", 2222)]
    [InlineData("2001:db8::1", 22)]
    [InlineData("2001:db8::1", 2222)]
    [InlineData("[2001:db8::1]", 22)]
    [InlineData("[2001:db8::1]", 2222)]
    public void ParseStoredKey_ReadsBackWhatMakeKeyWrote(string host, int port)
    {
        HostKeyFormats.ParseStoredKey(HostKeyFormats.MakeKey(host, port), out string readHost, out int readPort);

        Assert.Equal(host, readHost);
        Assert.Equal(port, readPort);
    }

    [Theory]
    [InlineData("web01.corp.example.com", "web01.corp.example.com")]
    [InlineData("10.0.0.1", "10.0.0.1")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("[[2001:db8::1]]", "[2001:db8::1]")]
    public void ParseStoredKey_KeyWithoutAPort_MeansPort22(string key, string expectedHost)
    {
        HostKeyFormats.ParseStoredKey(key, out string host, out int port);

        Assert.Equal(expectedHost, host);
        Assert.Equal(22, port);
    }

    [Fact]
    public void ParseStoredKey_DamagedKey_IsReadAsItAlwaysWas()
    {
        HostKeyFormats.ParseStoredKey("[[2001:db8::1]:22", out string host, out int port);

        Assert.Equal("[2001:db8::1", host);
        Assert.Equal(22, port);
    }
}
