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
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A file read as Latin-1 has no place for every character the user can type: saving it never
/// writes a question mark in its place, it asks whether to save as UTF-8.
/// </summary>
public sealed class EditorLatin1ConversionTests
{
    // "cafe" with an e acute in Latin-1: not valid UTF-8, so it is read with the fallback.
    private static readonly byte[] Latin1Bytes = [0x63, 0x61, 0x66, 0xE9];

    private const string Accented = "caf\u00e9";

    private const string OutsideLatin1 = "caf\u00e9 \u20ac";

    [Fact]
    public async Task TheCodec_RefusesACharacterTheEncodingHasNoPlaceFor_AndTouchesNothing()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string path = Path.Combine(scratch.Path, "a.conf");
        await File.WriteAllBytesAsync(path, Latin1Bytes);
        RemoteTextDocument document = await RemoteTextFileCodec.ReadAsync(path);

        await Assert.ThrowsAsync<EncoderFallbackException>(
            () => RemoteTextFileCodec.WriteAsync(path, OutsideLatin1, document));

        Assert.Equal(Latin1Bytes, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFiles(scratch.Path));
    }

    [Fact]
    public async Task ALocalSave_AcceptedAsUtf8_KeepsEveryCharacterAndDropsTheLatin1Notice()
    {
        using LocalFile file = await LocalFile.OpenAsync(answer: true);

        Assert.True(await file.Editor.SaveAsync(OutsideLatin1));
        Assert.True(await file.Editor.SaveAsync(OutsideLatin1));

        Assert.Equal(Encoding.UTF8.GetBytes(OutsideLatin1), await File.ReadAllBytesAsync(file.Path));
        Assert.Equal(string.Empty, file.Editor.NoticeText);
        Assert.Single(file.Dialog.Confirmations);
    }

    [Fact]
    public async Task ALocalSave_Declined_LeavesTheFileAndTheTextAsTheyAre()
    {
        using LocalFile file = await LocalFile.OpenAsync(answer: false);
        file.Editor.NotifyTextChanged();
        string notice = file.Editor.NoticeText;

        Assert.False(await file.Editor.SaveAsync(OutsideLatin1));

        Assert.Equal(Latin1Bytes, await File.ReadAllBytesAsync(file.Path));
        Assert.True(file.Editor.IsModified);
        Assert.Equal(notice, file.Editor.NoticeText);
        Assert.Single(file.Dialog.Confirmations);
    }

    [Fact]
    public async Task ALocalSave_OfCharactersLatin1Has_AsksNothing()
    {
        using LocalFile file = await LocalFile.OpenAsync(answer: true);

        Assert.True(await file.Editor.SaveAsync(Accented));

        Assert.Equal(Latin1Bytes, await File.ReadAllBytesAsync(file.Path));
        Assert.Empty(file.Dialog.Confirmations);
    }

    [Fact]
    public async Task ALocalSave_WithNoDialogToAsk_FailsAndKeepsTheFile()
    {
        using LocalFile file = await LocalFile.OpenAsync(answer: null);

        Assert.False(await file.Editor.SaveAsync(OutsideLatin1));

        Assert.Equal(Latin1Bytes, await File.ReadAllBytesAsync(file.Path));
        Assert.StartsWith(
            file.Localizer["EditorSaveErrorMessage"].Split("{0}")[0],
            file.Editor.NoticeText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemoteSave_AfterAConversion_DoesNotGiveTheLatin1NoticeBack()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoticeText = localizer["EditorEncodingFallbackNotice"];
        bool fail = true;
        editor.SaveRequested += (_, _) =>
        {
            editor.NoteConvertedToUtf8();
            if (fail)
            {
                editor.ReportSaveFailure("reason", "detail");
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        };

        Assert.False(await editor.SaveAsync(OutsideLatin1));
        fail = false;
        Assert.True(await editor.SaveAsync(OutsideLatin1));

        Assert.Equal(string.Empty, editor.NoticeText);
    }

    [Fact]
    public async Task ADocumentLoadedAfterAConversion_KeepsItsOwnLatin1Notice()
    {
        LocalizationManager localizer = await EditorTestSupport.EnglishAsync();
        EmbeddedEditorViewModel editor = EditorTestSupport.RemoteEditor(localizer);
        editor.NoteConvertedToUtf8();
        editor.LoadContent("other.conf");
        editor.NoticeText = localizer["EditorEncodingFallbackNotice"];
        editor.SaveRequested += (_, _) => Task.FromResult(true);

        Assert.True(await editor.SaveAsync("text"));

        Assert.Equal(localizer["EditorEncodingFallbackNotice"], editor.NoticeText);
    }

    private sealed class LocalFile : IDisposable
    {
        private readonly SftpTestKit.ScratchFolder _scratch = new();

        private LocalFile(LocalizationManager localizer)
        {
            Localizer = localizer;
            Path = System.IO.Path.Combine(_scratch.Path, "a.conf");
        }

        public LocalizationManager Localizer { get; }

        public string Path { get; }

        public EmbeddedEditorViewModel Editor { get; private set; } = null!;

        public ScriptedDialogProxy Dialog { get; private set; } = null!;

        public static async Task<LocalFile> OpenAsync(bool? answer)
        {
            LocalFile file = new(await EditorTestSupport.EnglishAsync());
            await File.WriteAllBytesAsync(file.Path, Latin1Bytes);
            (IDialogService service, ScriptedDialogProxy script) = ScriptedDialogProxy.Create();
            script.Confirm = (_, _) => answer == true;
            file.Dialog = script;
            file.Editor = new EmbeddedEditorViewModel(file.Localizer, answer is null ? null : service);
            await file.Editor.LoadFileAsync(file.Path);
            return file;
        }

        public void Dispose() => _scratch.Dispose();
    }
}
