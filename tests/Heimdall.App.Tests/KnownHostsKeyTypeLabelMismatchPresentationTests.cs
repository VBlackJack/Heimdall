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
using System.Text;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// What the user reads when a known_hosts line is refused because its key-type label does not match its key:
/// the sentence of the Settings import status and the diagnostic of the import dialog.
/// </summary>
public sealed class KnownHostsKeyTypeLabelMismatchPresentationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "heimdall-kh-" + Guid.NewGuid().ToString("N"));

    public KnownHostsKeyTypeLabelMismatchPresentationTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(1, "1 line was refused")]
    [InlineData(2, "2 lines were refused")]
    public async Task SettingsImport_OfAFileWithMislabelledLines_SaysTheyWereRefused(int count, string expected)
    {
        var path = Path.Combine(_directory, "known_hosts");
        var lines = Enumerable.Range(0, count).Select(i => $"host{i}.test ssh-rsa {Key("ssh-ed25519")}");
        await File.WriteAllLinesAsync(path, lines);
        var (viewModel, store) = await CreateAsync(path);

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains(expected, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(store.GetAllEntries());
    }

    [Fact]
    public async Task SettingsImport_OfAFileWithoutMislabelledLines_SaysNothingAboutRefusedLines()
    {
        var path = Path.Combine(_directory, "known_hosts");
        await File.WriteAllTextAsync(path, $"host.test ssh-ed25519 {Key("ssh-ed25519")}");
        var (viewModel, _) = await CreateAsync(path);

        await viewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.DoesNotContain("refused", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportDialog_AKeyTypeLabelMismatchDiagnostic_IsShownAsALocalizedRefusedLine()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [],
            [new KnownHostsImportDiagnostic(
                KnownHostsDiagnosticLevel.Warning,
                7,
                KnownHostsDiagnosticCode.KeyTypeLabelMismatch,
                "ssh-rsa / ssh-ed25519")]));

        var diagnostic = Assert.Single(viewModel.Diagnostics);
        Assert.Contains("Line 7 refused", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("ssh-rsa / ssh-ed25519", diagnostic.Message, StringComparison.Ordinal);
    }

    private static string Key(string type)
    {
        var name = Encoding.ASCII.GetBytes(type);
        byte[] blob = [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, 4];
        return Convert.ToBase64String(blob);
    }

    private static async Task<(TrustedHostKeysSettingsViewModel ViewModel, HostKeyStore Store)> CreateAsync(string path)
    {
        var store = new HostKeyStore();
        var service = new HostKeyTrustService(store);
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var importer = new Heimdall.Ssh.KnownHostsImporter(service);
        var viewModel = new TrustedHostKeysSettingsViewModel(
            service,
            chosen => importer.ImportFile(chosen),
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            DispatchProxy.Create<IDialogService, UnusedDialog>(),
            new StubClipboardService(),
            new FakeUiDispatcher(),
            new FixedFileDialogs(path));
        return (viewModel, store);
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

    /// <summary>A dialog service no call of which is expected.</summary>
    public class UnusedDialog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
