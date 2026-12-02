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
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// The title of the question an SFTP pane asks when it is closed: the unsaved-edit question must
/// not wear the title of a transfer.
/// </summary>
public sealed class EmbeddedSftpCloseGuardTitleTests
{
    [Fact]
    public async Task ResolveCloseAsync_UnsavedEdits_AsksUnderTheUnsavedChangesTitle()
    {
        (string Title, string Message)? asked = await AskAsync(new SftpCloseGuardSnapshot(false, false, true, false, 1));

        Assert.Equal(
            (SftpCloseGuardLocaleKeys.EditorDirtyTitle, SftpCloseGuardLocaleKeys.EditorDirtyMessage),
            asked);
    }

    [Fact]
    public async Task ResolveCloseAsync_Transfer_KeepsTheTransferTitle()
    {
        (string Title, string Message)? asked = await AskAsync(new SftpCloseGuardSnapshot(true, false, false, false, 1));

        Assert.Equal(
            (SftpCloseGuardLocaleKeys.Title, SftpCloseGuardLocaleKeys.TransferMessage),
            asked);
    }

    [Fact]
    public async Task ResolveCloseAsync_TransferAndUnsavedEdits_AsksTheTransferQuestionUnderItsOwnTitle()
    {
        (string Title, string Message)? asked = await AskAsync(new SftpCloseGuardSnapshot(true, false, true, false, 1));

        Assert.Equal(
            (SftpCloseGuardLocaleKeys.Title, SftpCloseGuardLocaleKeys.TransferMessage),
            asked);
    }

    private static async Task<(string Title, string Message)?> AskAsync(SftpCloseGuardSnapshot snapshot)
    {
        (string Title, string Message)? asked = null;
        EmbeddedSftpCloseGuard guard = new(
            () => snapshot,
            (title, message) =>
            {
                asked = (title, message);
                return Task.FromResult(false);
            },
            () => "srv01");

        _ = await guard.ResolveCloseAsync(CloseRequest.Interactive(DisconnectReason.TabClose), CancellationToken.None);
        return asked;
    }
}
