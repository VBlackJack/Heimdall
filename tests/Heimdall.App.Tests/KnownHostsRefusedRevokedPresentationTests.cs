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
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// What the user reads when a known_hosts key is refused because it is revoked: the sentence of the
/// Settings import status, worded by its own count.
/// </summary>
public sealed class KnownHostsRefusedRevokedPresentationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "heimdall-kh-rev-" + Guid.NewGuid().ToString("N"));

    public KnownHostsRefusedRevokedPresentationTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(1, "1 key was refused because it is revoked.")]
    [InlineData(2, "2 keys were refused because they are revoked.")]
    public async Task SettingsImport_WithRefusedRevokedKeys_SaysTheyWereRefused(int count, string expected)
    {
        var report = new KnownHostsImportReport(0, 0, [], RefusedRevoked: count);
        var viewModel = await CreateAsync(report, DispatchProxy.Create<IDialogService, KnownHostsKeyTypeLabelMismatchPresentationTests.UnusedDialog>());

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains(expected, viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1, "1 key imported, 1 already known.")]
    [InlineData(2, 3, "2 keys imported, 3 already known.")]
    [InlineData(0, 1, "0 keys imported, 1 already known.")]
    public async Task SettingsImport_WordsTheImportedAndKnownCountsByTheirOwnNumber(int imported, int matched, string expected)
    {
        var report = new KnownHostsImportReport(imported, matched, []);
        var viewModel = await CreateAsync(report, DispatchProxy.Create<IDialogService, KnownHostsKeyTypeLabelMismatchPresentationTests.UnusedDialog>());

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.StatusMessage);
    }

    [Fact]
    public async Task SettingsImport_WithoutRefusedRevokedKeys_SaysNothingAboutRevokedKeys()
    {
        var report = new KnownHostsImportReport(1, 0, []);
        var viewModel = await CreateAsync(report, DispatchProxy.Create<IDialogService, KnownHostsKeyTypeLabelMismatchPresentationTests.UnusedDialog>());

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.DoesNotContain("revoked", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsImport_ACancelledConflictDialog_StillSaysRevokedKeysWereRefused()
    {
        var conflicts = new[]
        {
            new KnownHostsImportConflict("conflict.example.com", 22, "SHA256:existing", "SHA256:imported", "ssh-rsa", 4, "AAAAimported")
        };
        var report = new KnownHostsImportReport(0, 0, conflicts, RefusedRevoked: 1);
        var viewModel = await CreateAsync(report, DispatchProxy.Create<IDialogService, KnownHostsKeyTypeLabelMismatchPresentationTests.CancelledConflictDialog>());

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains("1 key was refused because it is revoked.", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsImport_OfAHashedRowWhoseKeyIsRevoked_SaysItWasRefused()
    {
        var blob = Blob("ssh-ed25519");
        var key = Convert.ToBase64String(blob);
        var path = Path.Combine(_directory, "known_hosts");
        await File.WriteAllTextAsync(
            path,
            $"@revoked [server.example]:2222 ssh-ed25519 {key}\n{HashedTokenOf("[server.example]:2222")} ssh-ed25519 {key}\n");
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        var importer = new Heimdall.Ssh.KnownHostsImporter(service);
        var localizer = await LoadLocalizerAsync();
        var viewModel = new TrustedHostKeysSettingsViewModel(
            service,
            chosen => importer.ImportFile(chosen),
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            DispatchProxy.Create<IDialogService, KnownHostsKeyTypeLabelMismatchPresentationTests.UnusedDialog>(),
            new StubClipboardService(),
            new FakeUiDispatcher(),
            new FixedFileDialogs(path));

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains("1 key was refused because it is revoked.", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(store.GetAllEntries());
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private static async Task<TrustedHostKeysSettingsViewModel> CreateAsync(KnownHostsImportReport report, IDialogService dialogs)
        => new(
            new HostKeyTrustService(new HostKeyStore()),
            _ => report,
            () => new KnownHostsExportReport(0, 0, 0),
            await LoadLocalizerAsync(),
            dialogs,
            new StubClipboardService(),
            new FakeUiDispatcher(),
            new DefaultPathImportFileDialogs());

    private static byte[] Blob(string type, byte tail = 4)
    {
        var name = Encoding.ASCII.GetBytes(type);
        return [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, tail];
    }

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    private sealed class FixedFileDialogs(string path) : IKnownHostsImportFileDialogs
    {
        public string? PickImportFile(string defaultFilePath) => path;
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }
}
