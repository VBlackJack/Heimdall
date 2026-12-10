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

using System.Globalization;
using System.IO;
using System.Text;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;
using static Heimdall.App.Tests.RecoveredEditsTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// What the recovered edits dialog does with the entries kept on this computer: what it lists, what
/// it previews, and the three things it can do with one (save it, discard it, leave it).
/// </summary>
/// <remarks>
/// Built over a real store in a temporary data root, real files and the real English catalogue:
/// what must hold is that the bytes written are the stored encoding's, and that an entry is deleted
/// only when the file really is written. The doubles are the dialog service and the picker.
/// </remarks>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class RecoveredEditsDialogViewModelTests : IDisposable
{
    private const string FirstText = "first version é";
    private const string SecondText = "second version";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-dialog-" + Guid.NewGuid().ToString("N"));

    /// <summary>The idle interval of the other log tests: the test flushes explicitly before it reads.</summary>
    private const int IdleFlushIntervalMs = 60000;

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly LocalizationManager _localizer = LoadEnglish();
    private readonly RecoveredEditStore _store;
    private readonly RecordingDialogs _dialogs = new();
    private readonly FakeFileDialogs _files = new();

    public RecoveredEditsDialogViewModelTests()
    {
        Directory.CreateDirectory(_root);
        _store = new RecoveredEditStore(_root);
        FileLogger.SetEnabled(true);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    // The list ---------------------------------------------------------------------------------

    [Fact]
    public void TheList_ShowsEveryFieldOfAnEntry_NewestFirst_AndPreviewsTheNewest()
    {
        string newestId = Write(Request(SecondText, "newest.conf", FirstKept.AddHours(2), host: "web-01", remotePath: "/etc/nginx/nginx.conf"));
        _ = Write(Request(FirstText, "older.conf", FirstKept));

        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.Equal(2, vm.Items.Count);
        RecoveredEditItemViewModel first = vm.Items[0];
        Assert.Equal(newestId, first.Id);
        Assert.Equal("newest.conf", first.FileName);
        Assert.Equal("web-01", first.Server);
        Assert.Equal("/etc/nginx", first.Folder);
        Assert.Equal(
            FirstKept.AddHours(2).ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            first.KeptText);
        Assert.Same(first, vm.SelectedItem);
        Assert.Equal(SecondText, vm.PreviewText);
    }

    [Theory]
    [InlineData("/file.conf", "/")]
    [InlineData("file.conf", "")]
    [InlineData("/srv/a/b/file.conf", "/srv/a/b")]
    public void TheFolder_IsTheDirectoryOfTheRemotePath(string remotePath, string expected)
    {
        _ = Write(Request(FirstText, remotePath: remotePath));

        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.Equal(expected, vm.Items[0].Folder);
    }

    [Fact]
    public void TheReason_IsWordedByFourDistinctLabels_OneForEachReason()
    {
        _ = Write(Request("a", "reconnect.conf", FirstKept.AddMinutes(4), reason: RecoveredEditReason.Reconnect));
        _ = Write(Request("b", "locked.conf", FirstKept.AddMinutes(3), reason: RecoveredEditReason.WorkspaceLocked));
        _ = Write(Request("c", "exit.conf", FirstKept.AddMinutes(2), reason: RecoveredEditReason.ApplicationExit));
        _ = Write(Request("d", "closed.conf", FirstKept.AddMinutes(1), reason: RecoveredEditReason.Closed));

        RecoveredEditsDialogViewModel vm = NewViewModel();

        Dictionary<string, string> byFile = vm.Items.ToDictionary(item => item.FileName, item => item.ReasonText);
        Assert.Equal(_localizer["RecoveredEditsReasonReconnect"], byFile["reconnect.conf"]);
        Assert.Equal(_localizer["RecoveredEditsReasonLocked"], byFile["locked.conf"]);
        Assert.Equal(_localizer["RecoveredEditsReasonExit"], byFile["exit.conf"]);
        Assert.Equal(_localizer["RecoveredEditsReasonClosed"], byFile["closed.conf"]);
        Assert.Equal(4, byFile.Values.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void AnUnreadableEntry_IsACountLineWithNoName_AndTheListedOnesStayListed()
    {
        _ = Write(Request(FirstText, "readable.conf"));
        PlantUnreadableEntry();

        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.Single(vm.Items);
        Assert.True(vm.HasUnreadable);
        Assert.Equal(_localizer.Format("RecoveredEditsUnreadableOne", 1), vm.UnreadableText);
        Assert.DoesNotContain("readable.conf", vm.UnreadableText, StringComparison.Ordinal);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public void WhenOnlyUnreadableEntriesRemain_TheDialogShowsTheCountLineAndNoList()
    {
        PlantUnreadableEntry(writeOneFirst: true);
        PlantUnreadableEntry();

        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.Empty(vm.Items);
        Assert.False(vm.HasItems);
        Assert.Equal(_localizer.Format("RecoveredEditsUnreadable", 2), vm.UnreadableText);
        Assert.False(vm.IsEmpty);
        Assert.Null(vm.SelectedItem);
    }

    [Fact]
    public void WhenNothingIsKept_TheDialogIsEmpty()
    {
        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasUnreadable);
        Assert.Equal(string.Empty, vm.PreviewText);
    }

    [Fact]
    public void TheIntro_NamesTheRetentionDays_WithBothWordings()
    {
        RecoveredEditsDialogViewModel vm = NewViewModel();

        Assert.Equal(
            _localizer.FormatCount(
                AppConstants.RecoveredEditsRetentionDays,
                "RecoveredEditsIntroOne",
                "RecoveredEditsIntro",
                AppConstants.RecoveredEditsRetentionDays),
            vm.IntroText);
        Assert.Contains(
            AppConstants.RecoveredEditsRetentionDays.ToString(CultureInfo.InvariantCulture),
            vm.IntroText,
            StringComparison.Ordinal);
    }

    // The preview ------------------------------------------------------------------------------

    [Fact]
    public void SelectingAnotherEntry_ShowsItsText_AndClosingDropsTheText()
    {
        _ = Write(Request(SecondText, "newest.conf", FirstKept.AddHours(1)));
        _ = Write(Request(FirstText, "older.conf", FirstKept));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        Assert.Equal(SecondText, vm.PreviewText);

        vm.SelectedItem = vm.Items[1];
        Assert.Equal(FirstText, vm.PreviewText);

        vm.NotifyClosed();

        Assert.Equal(string.Empty, vm.PreviewText);
    }

    [Fact]
    public async Task AfterClose_NothingIsWritten_AndThePreviewStaysEmpty()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        vm.NotifyClosed();
        _files.Target = Path.Combine(_root, "after-close.txt");

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.Equal(0, _files.PickCalls);
        Assert.False(File.Exists(_files.Target));
        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Equal(string.Empty, vm.PreviewText);
    }

    // Save as ----------------------------------------------------------------------------------

    [Fact]
    public async Task SaveAs_WritesTheStoredEncodingAndPreamble_ThenDeletesTheEntry()
    {
        byte[] preamble = Encoding.Unicode.GetPreamble();
        string id = Write(Request(FirstText, "wide.conf", kind: RecoveredEditEncodingKind.Utf16LittleEndian, preamble: preamble));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        string target = Path.Combine(_root, "saved-wide.conf");
        _files.Target = target;

        await vm.SaveAsCommand.ExecuteAsync(null);

        byte[] expected = [.. preamble, .. Encoding.Unicode.GetBytes(FirstText)];
        byte[] actual = await File.ReadAllBytesAsync(target);
        Assert.Equal(expected, actual);
        Assert.Null(_store.TryReadText(id));
        Assert.Empty(vm.Items);
        Assert.True(vm.IsEmpty);
        Assert.Equal("wide.conf", _files.LastSuggestedName);
    }

    [Theory]
    [InlineData(RecoveredEditEncodingKind.Utf8, false)]
    [InlineData(RecoveredEditEncodingKind.Utf8Bom, true)]
    [InlineData(RecoveredEditEncodingKind.Utf16BigEndian, true)]
    [InlineData(RecoveredEditEncodingKind.Utf32LittleEndian, true)]
    [InlineData(RecoveredEditEncodingKind.Utf32BigEndian, true)]
    [InlineData(RecoveredEditEncodingKind.Latin1, false)]
    public async Task SaveAs_WritesEveryKindWithItsOwnBytes(RecoveredEditEncodingKind kind, bool hasPreamble)
    {
        Encoding encoding = EncodingOf(kind);
        byte[] preamble = hasPreamble ? encoding.GetPreamble() : [];
        const string text = "café au lait";
        _ = Write(Request(text, kind: kind, preamble: preamble));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        string target = Path.Combine(_root, "kind-" + kind + ".txt");
        _files.Target = target;

        await vm.SaveAsCommand.ExecuteAsync(null);

        byte[] expected = [.. preamble, .. encoding.GetBytes(text)];
        byte[] actual = await File.ReadAllBytesAsync(target);
        Assert.Equal(expected, actual);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public async Task SaveAs_ACharacterTheEncodingHasNoPlaceFor_IsAFailure_NeverAQuestionMark()
    {
        string id = Write(Request("price 5 €", kind: RecoveredEditEncodingKind.Latin1));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        string target = Path.Combine(_root, "latin1.txt");
        _files.Target = target;

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.False(File.Exists(target));
        Assert.Equal("price 5 €", _store.TryReadText(id));
        Assert.Single(vm.Items);
        Assert.Equal(_localizer["RecoveredEditsSaveEncodingFailed"], vm.StatusMessage);
        Assert.NotEqual(_localizer["RecoveredEditsSaveFailed"], vm.StatusMessage);
    }

    [Fact]
    public async Task SaveAs_Cancelled_KeepsTheEntry_AndSaysNothing()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        _files.Target = null;

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.Equal(1, _files.PickCalls);
        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Single(vm.Items);
        Assert.Equal(string.Empty, vm.StatusMessage);
    }

    [Fact]
    public async Task SaveAs_WhenTheWriteFails_KeepsTheEntry_AndTheMessageCarriesNoExceptionText()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        const string missingFolder = "no-such-folder-MARKER";
        _files.Target = Path.Combine(_root, missingFolder, "out.txt");
        string logDirectory = StartLogCapture();

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Single(vm.Items);
        Assert.Equal(_localizer["RecoveredEditsSaveFailed"], vm.StatusMessage);
        Assert.DoesNotContain(missingFolder, vm.StatusMessage, StringComparison.Ordinal);
        string log = ReadLog(logDirectory);
        Assert.Contains("Recovered edit could not be saved:", log, StringComparison.Ordinal);
        Assert.DoesNotContain(missingFolder, log, StringComparison.Ordinal);
        Assert.DoesNotContain(FirstText, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAs_WhenTheKeptTextCannotBeRead_IsRefused_NoFileAndNoDelete()
    {
        string id = Write(Request(FirstText));
        CorruptTheText(id);
        RecoveredEditsDialogViewModel vm = NewViewModel();
        string target = Path.Combine(_root, "unreadable.txt");
        _files.Target = target;
        Assert.Equal(string.Empty, vm.PreviewText);
        Assert.True(vm.HasPreviewNotice);

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.Equal(0, _files.PickCalls);
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(Path.Combine(EditsDirectory, id + ".hrec")));

        // Nothing was chosen yet, so the message must not speak of a file.
        Assert.Equal(_localizer["RecoveredEditsPreviewUnreadable"], vm.StatusMessage);
    }

    [Fact]
    public async Task SaveAs_WhenThePickerFails_KeepsTheEntry_AndDoesNotThrow()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        _files.Failure = new InvalidOperationException("picker failed");

        await vm.SaveAsCommand.ExecuteAsync(null);

        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Single(vm.Items);
    }

    [Fact]
    public async Task ALockWhileTheDiscardIsBeingConfirmed_CancelsTheQuestion()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = gate;

        Task discard = vm.DiscardCommand.ExecuteAsync(null);
        Assert.False(_dialogs.LastToken.IsCancellationRequested);
        vm.NotifyWorkspaceLocked();

        Assert.True(_dialogs.LastToken.IsCancellationRequested, "the question stays on screen over the lock overlay");
        gate.SetResult(true);
        await discard;
        Assert.Equal(FirstText, _store.TryReadText(id));
    }

    [Fact]
    public async Task SaveAs_WritesTheTextThatWasPreviewed_AndKeepsAnEntryReplacedMeanwhile()
    {
        string id = Write(Request(FirstText, created: FirstKept));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        string target = Path.Combine(_root, "previewed.txt");
        TaskCompletionSource<string?> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _files.Gate = gate;

        Task save = vm.SaveAsCommand.ExecuteAsync(null);
        Assert.True(_store.TryWriteOrReplace(id, Request(SecondText, created: FirstKept.AddMinutes(5))));
        gate.SetResult(target);
        await save;

        Assert.Equal(FirstText, await File.ReadAllTextAsync(target, new UTF8Encoding(false)));
        Assert.Equal(SecondText, _store.TryReadText(id));
        RecoveredEditItemViewModel remaining = Assert.Single(vm.Items);
        Assert.Equal(id, remaining.Id);
        Assert.Equal(SecondText, vm.PreviewText);
    }

    [Fact]
    public async Task ALockWhileThePickerIsOpen_WritesNothing_AndDeletesNothing()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        int closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;
        string target = Path.Combine(_root, "locked.txt");
        TaskCompletionSource<string?> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _files.Gate = gate;

        Task save = vm.SaveAsCommand.ExecuteAsync(null);
        vm.NotifyWorkspaceLocked();
        gate.SetResult(target);
        await save;

        Assert.False(File.Exists(target));
        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Equal(1, closeRequests);
        Assert.Equal(string.Empty, vm.PreviewText);
    }

    // Discard ----------------------------------------------------------------------------------

    [Fact]
    public async Task Discard_Confirmed_DeletesTheEntry()
    {
        string id = Write(Request(FirstText, "doomed.conf"));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        _dialogs.ConfirmResult = true;

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.Equal(1, _dialogs.ConfirmCalls);
        Assert.Contains("doomed.conf", _dialogs.LastMessage, StringComparison.Ordinal);
        Assert.Equal(_localizer["RecoveredEditsDiscardTitle"], _dialogs.LastTitle);
        Assert.Equal(_localizer["RecoveredEditsBtnDiscard"], _dialogs.LastConfirmLabel);
        Assert.Null(_store.TryReadText(id));
        Assert.Empty(vm.Items);
        Assert.Empty(Directory.GetFiles(EditsDirectory, "*.hrec"));
    }

    [Fact]
    public async Task Discard_Declined_KeepsTheEntry()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        _dialogs.ConfirmResult = false;

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.Equal(1, _dialogs.ConfirmCalls);
        Assert.Equal(FirstText, _store.TryReadText(id));
        Assert.Single(vm.Items);
    }

    [Fact]
    public async Task ALockWhileTheDiscardIsBeingConfirmed_DeletesNothing()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = gate;

        Task discard = vm.DiscardCommand.ExecuteAsync(null);
        vm.NotifyWorkspaceLocked();
        gate.SetResult(true);
        await discard;

        Assert.Equal(FirstText, _store.TryReadText(id));
    }

    [Fact]
    public async Task Discard_OfAnEntryReplacedWhileAsking_KeepsTheNewerText()
    {
        string id = Write(Request(FirstText, created: FirstKept));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = gate;

        Task discard = vm.DiscardCommand.ExecuteAsync(null);
        Assert.True(_store.TryWriteOrReplace(id, Request(SecondText, created: FirstKept.AddMinutes(5))));
        gate.SetResult(true);
        await discard;

        Assert.Equal(SecondText, _store.TryReadText(id));
        Assert.Equal(SecondText, vm.PreviewText);
    }

    // Close ------------------------------------------------------------------------------------

    [Fact]
    public void Close_RaisesTheRequest_AndKeepsEveryEntry()
    {
        string id = Write(Request(FirstText));
        RecoveredEditsDialogViewModel vm = NewViewModel();
        int closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;

        vm.CloseCommand.Execute(null);

        Assert.Equal(1, closeRequests);
        Assert.Equal(FirstText, _store.TryReadText(id));
    }

    // Helpers ----------------------------------------------------------------------------------

    private RecoveredEditsDialogViewModel NewViewModel()
        => new(_store, _files, _dialogs, _localizer, () => FirstKept.AddHours(3));

    private string Write(RecoveredEditRequest request)
    {
        Assert.True(_store.TryWrite(request, out string id));
        return id;
    }

    private string EditsDirectory => ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root);

    // A file the store cannot decrypt: its name is a store name, its content is not a store file.
    private void PlantUnreadableEntry(bool writeOneFirst = false)
    {
        if (writeOneFirst)
        {
            string id = Write(Request("to be removed"));
            Assert.True(_store.Delete(id));
        }

        File.WriteAllBytes(
            Path.Combine(EditsDirectory, Guid.NewGuid().ToString("N") + ".hrec"),
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
    }

    // Flips the last bytes of the file: the protected text is the last blob, the metadata stays intact.
    private void CorruptTheText(string id)
    {
        string path = Path.Combine(EditsDirectory, id + ".hrec");
        byte[] bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        bytes[^2] ^= 0xFF;
        bytes[^3] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    private static Encoding EncodingOf(RecoveredEditEncodingKind kind) => kind switch
    {
        RecoveredEditEncodingKind.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
        RecoveredEditEncodingKind.Utf16LittleEndian => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        RecoveredEditEncodingKind.Utf16BigEndian => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
        RecoveredEditEncodingKind.Utf32LittleEndian => new UTF32Encoding(bigEndian: false, byteOrderMark: true),
        RecoveredEditEncodingKind.Utf32BigEndian => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
        RecoveredEditEncodingKind.Latin1 => Encoding.Latin1,
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
    };

    private string StartLogCapture()
    {
        string directory = Path.Combine(_root, "log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        FileLogger.Initialize(directory, flushIntervalMs: IdleFlushIntervalMs);
        return directory;
    }

    private static string ReadLog(string directory)
    {
        FileLogger.Flush();
        StringBuilder all = new();
        foreach (string file in Directory.GetFiles(directory, "heimdall_*.log"))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }
}
