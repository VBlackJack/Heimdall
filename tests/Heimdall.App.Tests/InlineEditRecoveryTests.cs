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
using System.Text;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// What keeps the text of an unsaved inline edit when its pane is torn down: the store first, a
/// distinct owner-only file in the editor's folder when the store fails, and a notice that says so.
/// </summary>
/// <remarks>
/// Built over a real store in a temporary data root: the store is the part that must actually
/// write, encrypt and be read back, so a double would prove nothing about the hand-over.
/// </remarks>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditRecoveryTests : IDisposable
{
    private const string TypedText = "typed after the file was opened, not the downloaded content";
    private const string DownloadedName = "settings.conf";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-inline-recovery-" + Guid.NewGuid().ToString("N"));

    private readonly string _editorFolder;
    /// <summary>The idle interval of the other log tests: the test flushes explicitly before it reads.</summary>
    private const int IdleFlushIntervalMs = 60000;

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public InlineEditRecoveryTests()
    {
        FileLogger.SetEnabled(true);
        _editorFolder = Path.Combine(_root, "editor");
        Directory.CreateDirectory(_editorFolder);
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

    // The reason ------------------------------------------------------------------------------

    [Theory]
    [InlineData(DisconnectReason.ReconnectInitiated, false, false, RecoveredEditReason.Reconnect)]
    [InlineData(DisconnectReason.ReconnectInitiated, true, true, RecoveredEditReason.Reconnect)]
    [InlineData(DisconnectReason.UserAction, true, false, RecoveredEditReason.ApplicationExit)]
    [InlineData(DisconnectReason.TabClose, true, true, RecoveredEditReason.ApplicationExit)]
    [InlineData(DisconnectReason.FailedSession, true, false, RecoveredEditReason.ApplicationExit)]
    [InlineData(DisconnectReason.UserAction, false, true, RecoveredEditReason.WorkspaceLocked)]
    [InlineData(DisconnectReason.FailedSession, false, true, RecoveredEditReason.WorkspaceLocked)]
    [InlineData(DisconnectReason.TabClose, false, false, RecoveredEditReason.Closed)]
    [InlineData(DisconnectReason.UserAction, false, false, RecoveredEditReason.Closed)]
    [InlineData(DisconnectReason.FailedSession, false, false, RecoveredEditReason.Closed)]
    public void TheReason_IsAReconnectOnlyWhenAReconnectWasNoted(
        DisconnectReason noted,
        bool shuttingDown,
        bool locked,
        RecoveredEditReason expected)
    {
        Assert.Equal(expected, InlineEditRecovery.MapReason(noted, shuttingDown, locked));
    }

    [Theory]
    [InlineData(true, false, RecoveredEditReason.ApplicationExit)]
    [InlineData(false, true, RecoveredEditReason.WorkspaceLocked)]
    [InlineData(true, true, RecoveredEditReason.ApplicationExit)]
    [InlineData(false, false, RecoveredEditReason.Closed)]
    public void WithNoReasonNoted_TheStateOfTheApplicationDecides_ShuttingDownBeforeLocked(
        bool shuttingDown,
        bool locked,
        RecoveredEditReason expected)
    {
        Assert.Equal(expected, InlineEditRecovery.MapReason(noted: null, shuttingDown, locked));
    }

    // The store -------------------------------------------------------------------------------

    [Fact]
    public async Task Keep_StoresTheTextTheUserTyped_NotTheContentTheFileWasOpenedWith()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync(Encoding.UTF8.GetBytes("downloaded content"));

        InlineEditKeepResult result = recovery.Keep(Request(document, notedReason: DisconnectReason.ReconnectInitiated));

        Assert.Equal(InlineEditKeepOutcome.Kept, result.Outcome);
        Assert.Equal(TypedText, store.TryReadText(result.EntryId));
        RecoveredEditEntry entry = Assert.Single(store.List(DateTimeOffset.UtcNow));
        Assert.Equal(result.EntryId, entry.Id);
        Assert.Equal(RecoveredEditReason.Reconnect, entry.Reason);
        Assert.Equal(DownloadedName, entry.FileName);
        Assert.Equal(RecoveredEditEncodingKind.Utf8, entry.EncodingKind);
    }

    [Fact]
    public async Task Keep_WithItsOwnEntryId_ReplacesThatEntryInsteadOfAddingAnother()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync(Encoding.UTF8.GetBytes("downloaded content"));
        InlineEditKeepResult first = recovery.Keep(Request(document));

        InlineEditKeepResult second = recovery.Keep(Request(document, text: "a newer revision", replaceEntryId: first.EntryId));

        Assert.Equal(InlineEditKeepOutcome.Kept, second.Outcome);
        Assert.Equal(first.EntryId, second.EntryId);
        RecoveredEditEntry only = Assert.Single(store.List(DateTimeOffset.UtcNow));
        Assert.Equal(first.EntryId, only.Id);
        Assert.Equal("a newer revision", store.TryReadText(only.Id));
    }

    [Fact]
    public async Task Delete_RemovesTheEntryAKeepReturned()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        InlineEditKeepResult kept = recovery.Keep(Request(await ReadDocumentAsync([.. "x"u8])));

        Assert.True(recovery.Delete(kept.EntryId));

        Assert.Empty(store.List(DateTimeOffset.UtcNow));
    }

    // The fallback ----------------------------------------------------------------------------

    [Fact]
    public async Task WhenTheStoreFails_ADistinctOwnerOnlyFileIsWrittenInTheEditorFolder_InTheOriginalEncoding()
    {
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        byte[] utf16 = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("downloaded")];
        RemoteTextDocument document = await ReadDocumentAsync(utf16);
        string downloaded = Path.Combine(_editorFolder, DownloadedName);
        await File.WriteAllBytesAsync(downloaded, utf16);

        InlineEditKeepResult result = recovery.Keep(Request(document, text: "typed éè in utf-16", editorFolder: _editorFolder));

        Assert.Equal(InlineEditKeepOutcome.KeptInEditorFolder, result.Outcome);
        string kept = Assert.Single(Directory.GetFiles(_editorFolder), path => path != downloaded);
        Assert.StartsWith("unsaved-", Path.GetFileName(kept), StringComparison.Ordinal);
        byte[] expected = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("typed éè in utf-16")];
        byte[] actual = await File.ReadAllBytesAsync(kept);
        Assert.Equal(expected, actual);
        SecureFileWriter.VerifyOwnerOnlyFile(kept);
        Assert.Equal(utf16, await File.ReadAllBytesAsync(downloaded));
    }

    [Fact]
    public async Task WhenTheStoreFails_ALatin1FileIsKeptAsLatin1()
    {
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync([0x63, 0x61, 0x66, 0xE9]);
        Assert.True(document.DecodedWithFallback);

        InlineEditKeepResult result = recovery.Keep(Request(document, text: "café au lait", editorFolder: _editorFolder));

        Assert.Equal(InlineEditKeepOutcome.KeptInEditorFolder, result.Outcome);
        string kept = Assert.Single(Directory.GetFiles(_editorFolder));
        Assert.Equal(Encoding.Latin1.GetBytes("café au lait"), await File.ReadAllBytesAsync(kept));
    }

    [Fact]
    public async Task WhenTheTextHasNoPlaceInTheFilesEncoding_TheCopyIsUtf8WithAMark()
    {
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync([0x63, 0x61, 0x66, 0xE9]);
        const string typed = "price: 5 €";

        InlineEditKeepResult result = recovery.Keep(Request(document, text: typed, editorFolder: _editorFolder));

        Assert.Equal(InlineEditKeepOutcome.KeptInEditorFolder, result.Outcome);
        byte[] bytes = await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(_editorFolder)));
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        Assert.Equal(typed, new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public async Task WhenTheFileNameCannotBeUsed_ThePlainNameIsTried_AndTheNameIsNeverLogged()
    {
        string logDirectory = StartLogCapture();
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);
        const string badName = "bad*SECRETNAME*file.conf";

        InlineEditKeepResult result = recovery.Keep(Request(document, fileName: badName, editorFolder: _editorFolder));

        Assert.Equal(InlineEditKeepOutcome.KeptInEditorFolder, result.Outcome);
        string kept = Assert.Single(Directory.GetFiles(_editorFolder));
        Assert.DoesNotContain("SECRETNAME", Path.GetFileName(kept), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETNAME", ReadLog(logDirectory), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenNothingCanKeepTheText_TheOutcomeIsLost_AndNothingThrows()
    {
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        InlineEditKeepResult noFolder = recovery.Keep(Request(document, editorFolder: null));
        InlineEditKeepResult missingFolder = recovery.Keep(Request(document, editorFolder: Path.Combine(_root, "gone")));

        Assert.Equal(InlineEditKeepOutcome.Lost, noFolder.Outcome);
        Assert.Equal(InlineEditKeepOutcome.Lost, missingFolder.Outcome);
        Assert.Empty(Directory.GetFiles(_editorFolder));
    }

    [Fact]
    public async Task ALostEdit_KeepsTheEarlierEntryIdTheCallerPassed()
    {
        RecoveredEditStore store = StoreThatFails();
        InlineEditRecovery recovery = NewRecovery(store, out _, out _);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);
        string earlier = Guid.NewGuid().ToString("N");

        InlineEditKeepResult result = recovery.Keep(Request(document, replaceEntryId: earlier, editorFolder: null));

        Assert.Equal(InlineEditKeepOutcome.Lost, result.Outcome);
        Assert.Equal(earlier, result.EntryId);
    }

    // The encoding kind -----------------------------------------------------------------------

    [Theory]
    [InlineData(new byte[] { 0x61, 0x62 }, RecoveredEditEncodingKind.Utf8)]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x61 }, RecoveredEditEncodingKind.Utf8Bom)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00 }, RecoveredEditEncodingKind.Utf16LittleEndian)]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, 0x61 }, RecoveredEditEncodingKind.Utf16BigEndian)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x61, 0x00, 0x00, 0x00 }, RecoveredEditEncodingKind.Utf32LittleEndian)]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x61 }, RecoveredEditEncodingKind.Utf32BigEndian)]
    [InlineData(new byte[] { 0x63, 0xE9 }, RecoveredEditEncodingKind.Latin1)]
    public async Task TheEncodingKind_IsReadFromTheDocumentTheCodecProduced(byte[] fileBytes, RecoveredEditEncodingKind expected)
    {
        RemoteTextDocument document = await ReadDocumentAsync(fileBytes);

        Assert.Equal(expected, RemoteTextFileCodec.KindOf(document));
    }

    [Fact]
    public void TheEncodingKind_OfAnEncodingTheCodecDidNotProduce_FollowsItsPreambleAndNeverItsCodePage()
    {
        // The same code page as the codec's UTF-16 big endian, a different instance: a lookup by
        // code page would say Utf16LittleEndian or fail; the preamble says what was read.
        RemoteTextDocument foreign = new("x", new UnicodeEncoding(bigEndian: true, byteOrderMark: true), Encoding.BigEndianUnicode.GetPreamble());
        RemoteTextDocument unknownWithoutMark = new("x", Encoding.ASCII, ReadOnlyMemory<byte>.Empty);

        Assert.Equal(RecoveredEditEncodingKind.Utf16BigEndian, RemoteTextFileCodec.KindOf(foreign));
        Assert.Equal(RecoveredEditEncodingKind.Utf8, RemoteTextFileCodec.KindOf(unknownWithoutMark));
    }

    // The notice ------------------------------------------------------------------------------

    [Fact]
    public async Task TheNotice_IsPostedThroughTheDispatcher_NeverShownFromInsideTheTeardown()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out RecordingDispatcher dispatcher, out List<string> shown);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        _ = recovery.Keep(Request(document));

        Assert.Empty(shown);
        Assert.Equal(1, dispatcher.Queued);

        dispatcher.RunQueued();

        _ = Assert.Single(shown);
    }

    [Fact]
    public async Task TheOutcomesOfOneDispatcherTurn_AreCombinedIntoOneLine_WithTheRightWording()
    {
        RecoveredEditStore store = new(_root);
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(store, out RecordingDispatcher dispatcher, out List<string> shown, localizer);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        _ = recovery.Keep(Request(document));
        dispatcher.RunQueued();
        _ = recovery.Keep(Request(document));
        _ = recovery.Keep(Request(document));
        Assert.Equal(1, dispatcher.Queued);
        dispatcher.RunQueued();

        Assert.Equal(2, shown.Count);
        Assert.Equal(localizer.FormatCount(1, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 1), shown[0]);
        Assert.Equal(localizer.FormatCount(2, RecoveredEditLocaleKeys.KeptStatusOne, RecoveredEditLocaleKeys.KeptStatus, 2), shown[1]);
        Assert.NotEqual(shown[0], shown[1]);
        Assert.Contains("2", shown[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANoticeTheDispatcherAborted_DoesNotSuppressTheNoticesThatFollow()
    {
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out RecordingDispatcher dispatcher, out List<string> shown);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        _ = recovery.Keep(Request(document));
        dispatcher.AbortQueued();
        _ = recovery.Keep(Request(document));

        Assert.Equal(1, dispatcher.Queued);
        dispatcher.RunQueued();
        _ = Assert.Single(shown);
    }

    [Fact]
    public async Task ALostEdit_IsSaidOnTheStatusLine_AheadOfTheKeptOnes()
    {
        RecoveredEditStore failing = StoreThatFails();
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(failing, out RecordingDispatcher dispatcher, out List<string> shown, localizer);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        _ = recovery.Keep(Request(document, editorFolder: _editorFolder));
        _ = recovery.Keep(Request(document, editorFolder: null));
        dispatcher.RunQueued();

        Assert.Equal(localizer[RecoveredEditLocaleKeys.LostStatus], Assert.Single(shown));
    }

    [Fact]
    public async Task ACopyInTheEditorFolder_IsSaidOnTheStatusLine()
    {
        RecoveredEditStore failing = StoreThatFails();
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(failing, out RecordingDispatcher dispatcher, out List<string> shown, localizer);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);

        _ = recovery.Keep(Request(document, editorFolder: _editorFolder));
        dispatcher.RunQueued();

        Assert.Equal(localizer[RecoveredEditLocaleKeys.KeptInEditorFolderStatus], Assert.Single(shown));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheNoticeWording_ExistsInEveryLanguage_AndNamesNoFile(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        string[] keys =
        [
            RecoveredEditLocaleKeys.KeptStatusOne,
            RecoveredEditLocaleKeys.KeptStatus,
            RecoveredEditLocaleKeys.KeptInEditorFolderStatus,
            RecoveredEditLocaleKeys.LostStatus,
        ];

        foreach (string key in keys)
        {
            string text = localizer[key];
            Assert.NotEqual(key, text);

            // No second placeholder: nothing in the line can be a file name, and "{0}" is only a count.
            Assert.DoesNotContain("{1}", text, StringComparison.Ordinal);
        }

        Assert.Contains("{0}", localizer[RecoveredEditLocaleKeys.KeptStatusOne], StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", localizer[RecoveredEditLocaleKeys.LostStatus], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEnglishNotice_DoesNotPromiseAWayToReopenTheEdit()
    {
        LocalizationManager localizer = await EnglishAsync();
        string[] keys =
        [
            RecoveredEditLocaleKeys.KeptStatusOne,
            RecoveredEditLocaleKeys.KeptStatus,
            RecoveredEditLocaleKeys.KeptInEditorFolderStatus,
        ];

        foreach (string key in keys)
        {
            string text = localizer[key];
            Assert.DoesNotContain("reopen", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("restore", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("recover", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("this computer", text, StringComparison.Ordinal);
        }
    }

    // The log ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheLog_CarriesNoText_Host_Path_FileName_OrPaneTitle()
    {
        string logDirectory = StartLogCapture();
        RecoveredEditStore store = new(_root);
        InlineEditRecovery recovery = NewRecovery(store, out RecordingDispatcher dispatcher, out _);
        RemoteTextDocument document = await ReadDocumentAsync([.. "x"u8]);
        InlineEditKeepRequest request = Request(document) with
        {
            Text = "TEXT-TOKEN-4711",
            Host = "HOST-TOKEN-4711.example",
            RemotePath = "/PATH-TOKEN-4711/dir/file.conf",
            FileName = "FILE-TOKEN-4711.conf",
            PaneTitle = "TITLE-TOKEN-4711",
            ProfileId = "PROFILE-TOKEN-4711",
        };

        _ = recovery.Keep(request);
        dispatcher.RunQueued();
        string log = ReadLog(logDirectory);

        Assert.Contains("Unsaved inline edit outcome: Kept", log, StringComparison.Ordinal);
        Assert.DoesNotContain("TOKEN-4711", log, StringComparison.Ordinal);
    }

    // Helpers ---------------------------------------------------------------------------------

    private InlineEditKeepRequest Request(
        RemoteTextDocument document,
        string text = TypedText,
        string fileName = DownloadedName,
        DisconnectReason? notedReason = null,
        string? editorFolder = null,
        string? replaceEntryId = null)
        => new(
            text,
            "profile-1",
            "Pane title",
            "host.example",
            "/remote/" + DownloadedName,
            fileName,
            document,
            notedReason,
            editorFolder,
            replaceEntryId);

    private static InlineEditRecovery NewRecovery(
        RecoveredEditStore store,
        out RecordingDispatcher dispatcher,
        out List<string> shown,
        LocalizationManager? localizer = null)
    {
        dispatcher = new RecordingDispatcher();
        List<string> lines = [];
        shown = lines;
        return new InlineEditRecovery(
            store,
            dispatcher,
            localizer ?? new LocalizationManager(),
            () => false,
            () => false)
        {
            SetStatusText = lines.Add,
        };
    }

    /// <summary>A store whose folder cannot be made: a file stands where the folder should be.</summary>
    private RecoveredEditStore StoreThatFails()
    {
        string dataRoot = Path.Combine(_root, "failing-root");
        string folder = ApplicationDataPathResolver.GetRecoveredEditsDirectory(dataRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllText(folder, "not a directory");
        return new RecoveredEditStore(dataRoot);
    }

    private async Task<RemoteTextDocument> ReadDocumentAsync(byte[] fileBytes)
    {
        string path = Path.Combine(_root, "read-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, fileBytes);
        return await RemoteTextFileCodec.ReadAsync(path);
    }

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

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

    /// <summary>Queues what it is given and runs it only when told to, as a dispatcher turn does.</summary>
    private sealed class RecordingDispatcher : IUiDispatcher
    {
        private readonly List<Action> _queue = [];
        private readonly List<TaskCompletionSource> _completions = [];

        public int Queued => _queue.Count;

        public void RunQueued()
        {
            List<Action> pending = [.. _queue];
            _queue.Clear();
            foreach (TaskCompletionSource completion in _completions)
            {
                completion.TrySetResult();
            }

            _completions.Clear();
            foreach (Action action in pending)
            {
                action();
            }
        }

        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action)
        {
            _queue.Add(action);
            TaskCompletionSource completion = new();
            _completions.Add(completion);
            return completion.Task;
        }

        /// <summary>Drops what is queued and ends each posted task cancelled, as a dispatcher shutting down does.</summary>
        public void AbortQueued()
        {
            _queue.Clear();
            foreach (TaskCompletionSource completion in _completions)
            {
                completion.TrySetCanceled();
            }

            _completions.Clear();
        }

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
