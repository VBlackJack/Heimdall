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

using System.IO;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// The paste and duplicate log lines about unsupported or refused entries carry counts and a reason
/// only, never a path, a name or a message. Read from the bytes the logger wrote, not from the source.
/// </summary>
/// <remarks>
/// The global logger has one instance, so this class shares the non-parallel collection of the other
/// log-file tests. The staging-file cleanup line cannot be provoked here and is covered by an absence
/// check in <see cref="RefusedNamesCrossPasteTests"/>.
/// </remarks>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class RefusedNamesCrossPasteLogTests : IDisposable
{
    private readonly string _logDirectory;
    private readonly string _marker = "marker" + Guid.NewGuid().ToString("N");

    public RefusedNamesCrossPasteLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(true);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task CrossPaste_LogsCounts_NotThePathsOfUnsupportedOrRefusedEntries()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory($"/src/{_marker}-dir", SftpTestKit.File($"/src/{_marker}-dir/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused($"/src/{_marker}-dir", 2);
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            new NoClobberTargetBrowser(),
            source,
            SftpClipboardMode.Copy,
            localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory($"/src/{_marker}-dir"),
            SftpTestKit.Link($"/src/{_marker}-link"));

        await viewModel.PasteClipboardAsync();

        string log = ReadLog();
        Assert.Contains("left out 2 remote entries with a refused name during cross-endpoint paste", log, StringComparison.Ordinal);
        Assert.Contains("skipped 1 unsupported remote entries during cross-endpoint paste", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrossPasteCut_WhenTheSourceStaysBehind_LogsTheReasonOnly()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            DeleteHandler = (_, _) => throw new RemoteRecursiveDeleteException(
                RemoteRecursiveDeleteFailureReason.ExecUnavailable),
        };
        scripted.AddDirectory($"/src/{_marker}-dir", SftpTestKit.File($"/src/{_marker}-dir/ok.txt", 1));
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            new NoClobberTargetBrowser(),
            scripted,
            SftpClipboardMode.Cut,
            localizer,
            RefusedNamesCrossPasteTests.SourceEndpoint,
            SftpTestKit.Directory($"/src/{_marker}-dir"));

        await viewModel.PasteClipboardAsync();

        string log = ReadLog();
        Assert.Contains("cross-endpoint cut left the source in place (ExecUnavailable)", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SameEndpointPaste_LogsTheCount_NotThePathOfAnUnsupportedEntry()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        (EmbeddedSftpViewModel viewModel, _) = RefusedNamesCrossPasteTests.Arrange(
            new NoClobberTargetBrowser(),
            new ScriptedRemoteBrowser(),
            SftpClipboardMode.Copy,
            localizer,
            RefusedNamesCrossPasteTests.TargetEndpoint,
            SftpTestKit.Link($"/src/{_marker}-link"));

        await viewModel.PasteClipboardAsync();

        string log = ReadLog();
        Assert.Contains("skipped 1 unsupported remote entries during same-endpoint paste", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duplicate_LogsTheCount_NotThePathOfAnUnsupportedEntry()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(new NoClobberTargetBrowser(), localizer: localizer);
        viewModel.CurrentPath = "/dst";

        await viewModel.DuplicateEntriesAsync([SftpTestKit.Link($"/src/{_marker}-link")]);

        string log = ReadLog();
        Assert.Contains("skipped 1 unsupported remote entries during duplicate", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
