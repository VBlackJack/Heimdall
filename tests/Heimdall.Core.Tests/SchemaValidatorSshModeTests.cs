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

using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

public sealed class SchemaValidatorSshModeTests
{
    [Fact]
    public void ANullModeIsNotAccepted()
    {
        Assert.False(SchemaValidator.TryGetCanonicalSshMode(null, out string canonical));
        Assert.Equal(string.Empty, canonical);
    }

    [Theory]
    [InlineData("openssh", "OpenSsh")]
    [InlineData("OPENSSH", "OpenSsh")]
    [InlineData("embedded", "Embedded")]
    [InlineData("External", "External")]
    public void AnAcceptedModeIsReturnedInItsCanonicalSpelling(string mode, string expected)
    {
        Assert.True(SchemaValidator.TryGetCanonicalSshMode(mode, out string canonical));
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [InlineData(" Embedded")]
    [InlineData("Bogus")]
    [InlineData("")]
    public void AnythingElseIsNotAccepted(string mode)
    {
        Assert.False(SchemaValidator.TryGetCanonicalSshMode(mode, out string canonical));
        Assert.Equal(string.Empty, canonical);
    }
}
