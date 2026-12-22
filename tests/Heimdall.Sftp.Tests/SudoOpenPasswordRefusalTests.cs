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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// Opening as root runs a stat and then the read. A password sudo refused must stop after the
/// first, or one wrong password counts as two failed sudo logins.
/// </summary>
public sealed class SudoOpenPasswordRefusalTests
{
    private const string Refused = "sudo: 1 incorrect password attempt\n";

    [Fact]
    public void ARefusedPassword_StopsWithTheTextOfTheRead()
    {
        var result = new PrivilegedCommandResult(1, string.Empty, Refused);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => RemoteFileEditor.ThrowIfSudoRefusedThePasswordAtOpen(result));

        Assert.Equal("sudo base64 failed (exit 1): " + Refused, thrown.Message);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(0, Refused)]
    [InlineData(1, "stat: cannot statx '/etc/x': No such file or directory")]
    public void AnyOtherAnswer_GoesOnToTheRead(int exitStatus, string error)
    {
        var result = new PrivilegedCommandResult(exitStatus, string.Empty, error);

        RemoteFileEditor.ThrowIfSudoRefusedThePasswordAtOpen(result);
    }
}
