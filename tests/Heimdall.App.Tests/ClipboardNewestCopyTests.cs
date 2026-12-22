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
using Heimdall.App.ViewModels;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>Ctrl+V pastes the copy made last: the remote one, or the files copied in Explorer since.</summary>
public sealed class ClipboardNewestCopyTests
{
    [Theory]
    [InlineData(7u, 8u, true, true)]
    [InlineData(7u, 7u, true, false)]
    [InlineData(7u, 8u, false, false)]
    [InlineData(0u, 8u, true, false)]
    [InlineData(7u, 0u, true, false)]
    public void ExplorerFiles_WinOnlyWhenTheyWereCopiedAfterTheRemoteEntries(
        uint atCopy,
        uint now,
        bool holdsFiles,
        bool expected)
    {
        Assert.Equal(expected, EmbeddedSftpViewModel.ExplorerCopyIsNewer(atCopy, now, holdsFiles));
    }

    [Fact]
    public void ARemoteCopy_RemembersTheWindowsClipboardNumberItWasMadeAt()
    {
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(new ScriptedRemoteBrowser());
        SftpFileInfo file = SftpTestKit.File("/srv/a.txt");
        viewModel.SetSelection([file], file);

        // The number is the machine's, and 0 where the process has no clipboard: only its place
        // between two readings can be asserted.
        uint before = WindowsClipboardSequence.Current();
        viewModel.CopySelectedCommand.Execute(null);
        uint after = WindowsClipboardSequence.Current();

        Assert.NotNull(viewModel.Clipboard);
        Assert.InRange(viewModel.Clipboard!.WindowsClipboardSequence, before, after);
    }
}
