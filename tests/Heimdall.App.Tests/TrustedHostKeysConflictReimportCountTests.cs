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

using System.Reflection;
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The conflict re-import of Settings > Import known_hosts counts only what Import stored: a selection
/// Import refuses (its key blob names another type than its label) is kept, never counted as replaced.
/// </summary>
public sealed class TrustedHostKeysConflictReimportCountTests
{
    private const string Host = "conflict.test";

    [Fact]
    public async Task AReplaceSelectionImportRefuses_IsCountedAsKept_AndTheStoredKeyIsUntouched()
    {
        var (viewModel, store, existing) = await CreateAsync(Selection(replace: true, label: "ssh-rsa", blobType: "ssh-ed25519"));

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Equal("1 kept, 0 replaced, 0 newly added.", viewModel.StatusMessage);
        Assert.Equal(existing, store.GetEntry(Host, 22)?.Fingerprint);
    }

    [Fact]
    public async Task AReplaceSelectionImportAccepts_IsCountedAsReplaced_AndTheStoredKeyChanges()
    {
        var selection = Selection(replace: true, label: "ssh-ed25519", blobType: "ssh-ed25519");
        var (viewModel, store, _) = await CreateAsync(selection);

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Equal("0 kept, 1 replaced, 0 newly added.", viewModel.StatusMessage);
        Assert.Equal(selection.ImportedFingerprint, store.GetEntry(Host, 22)?.Fingerprint);
    }

    private static ImportKnownHostsConflictSelection Selection(bool replace, string label, string blobType)
    {
        var blob = Blob(blobType);
        return new ImportKnownHostsConflictSelection(
            Host,
            22,
            HostKeyFormats.ComputeSha256Fingerprint(blob),
            label,
            replace,
            Convert.ToBase64String(blob));
    }

    private static byte[] Blob(string type)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, 4];
    }

    private static async Task<(TrustedHostKeysSettingsViewModel ViewModel, HostKeyStore Store, string ExistingFingerprint)> CreateAsync(
        ImportKnownHostsConflictSelection selection)
    {
        var store = new HostKeyStore();
        var existing = HostKeyFormats.ComputeSha256Fingerprint(Blob("ssh-ed25519").Append((byte)9).ToArray());
        store.TrustEntry(
            Host,
            22,
            new HostKeyEntry(existing, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "ssh-ed25519", HostKeySource.UserConfirmed));
        var conflicts = new[]
        {
            new KnownHostsImportConflict(Host, 22, existing, selection.ImportedFingerprint, selection.Algorithm, 1, selection.ImportedPublicKeyBase64)
        };
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var dialog = DispatchProxy.Create<IDialogService, ResolvingDialog>();
        ((ResolvingDialog)dialog).Resolution = new ImportKnownHostsConflictResolution([selection]);
        var viewModel = new TrustedHostKeysSettingsViewModel(
            new HostKeyTrustService(store),
            _ => new KnownHostsImportReport(0, 0, conflicts),
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            dialog,
            new StubClipboard(),
            new FakeUiDispatcher(),
            new FixedPicker());
        return (viewModel, store, existing);
    }

    private sealed class FixedPicker : IKnownHostsImportFileDialogs
    {
        public string? PickImportFile(string defaultFilePath) => defaultFilePath;
    }

    private sealed class StubClipboard : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    /// <summary>A dialog service whose only answer is a fixed conflict resolution.</summary>
    public class ResolvingDialog : DispatchProxy
    {
        public ImportKnownHostsConflictResolution? Resolution { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IDialogService.ShowImportKnownHostsConflictAsync)
                ? Task.FromResult(Resolution)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
