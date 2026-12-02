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
using Heimdall.App.Views;

namespace Heimdall.App.Tests;

/// <summary>
/// The question about a file open in an external editor has its own title: it used to be
/// titled "Transfer In Progress" although no transfer was running.
/// </summary>
public sealed class SftpCloseGuardExternalEditTitleTests
{
    [Theory]
    [InlineData(false, false, true, SftpCloseGuardLocaleKeys.ExternalEditTitle, SftpCloseGuardLocaleKeys.ExternalEditMessage)]
    [InlineData(true, false, false, SftpCloseGuardLocaleKeys.Title, SftpCloseGuardLocaleKeys.TransferMessage)]
    [InlineData(false, true, false, SftpCloseGuardLocaleKeys.EditorDirtyTitle, SftpCloseGuardLocaleKeys.EditorDirtyMessage)]
    public async Task EachQuestion_IsAskedUnderItsOwnTitle(
        bool transfer,
        bool dirty,
        bool external,
        string expectedTitle,
        string expectedMessage)
    {
        SftpCloseGuardSnapshot snapshot = new(transfer, false, dirty, external, 1);
        List<(string Title, string Message)> asked = [];
        EmbeddedSftpCloseGuard guard = new(
            () => snapshot,
            (title, message) =>
            {
                asked.Add((title, message));
                return Task.FromResult(false);
            },
            () => "srv01");

        Assert.False(await guard.ResolveCloseAsync(CloseRequest.Interactive(DisconnectReason.TabClose), CancellationToken.None));

        Assert.Equal([(expectedTitle, expectedMessage)], asked);
    }
}
