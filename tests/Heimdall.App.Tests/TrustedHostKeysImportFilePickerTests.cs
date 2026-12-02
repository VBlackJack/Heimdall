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
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Settings > Import known_hosts asks which file to import: a cancelled picker imports nothing, the chosen
/// path reaches the importer, and the picker starts on the OpenSSH known_hosts path.
/// </summary>
public sealed class TrustedHostKeysImportFilePickerTests
{
    [Fact]
    public async Task ACancelledPicker_ImportsNothing()
    {
        var fixture = await CreateAsync(pickedPath: null);

        await fixture.ViewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.Picker.Calls);
        Assert.Empty(fixture.ImportedPaths);
        Assert.Equal(string.Empty, fixture.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task TheChosenPath_ReachesTheImporter()
    {
        const string chosen = @"C:\Temp\other_known_hosts";
        var fixture = await CreateAsync(pickedPath: chosen);

        await fixture.ViewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        var path = Assert.Single(fixture.ImportedPaths);
        Assert.Equal(chosen, path);
    }

    [Fact]
    public async Task ThePicker_StartsOnTheDefaultKnownHostsPath()
    {
        var fixture = await CreateAsync(pickedPath: @"C:\Temp\other_known_hosts");

        await fixture.ViewModel.ImportKnownHostsCommand.ExecuteAsync(null);

        Assert.Equal(
            Heimdall.Ssh.KnownHostsImporter.GetDefaultKnownHostsPath(),
            fixture.Picker.LastDefaultPath);
    }

    private static async Task<Fixture> CreateAsync(string? pickedPath)
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var picker = new FakePicker(pickedPath);
        var imported = new List<string?>();
        var viewModel = new TrustedHostKeysSettingsViewModel(
            new HostKeyTrustService(new HostKeyStore()),
            path =>
            {
                imported.Add(path);
                return new KnownHostsImportReport(0, 0, []);
            },
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            DispatchProxy.Create<IDialogService, UnusedDialog>(),
            new StubClipboard(),
            new FakeUiDispatcher(),
            picker);
        return new Fixture(viewModel, picker, imported);
    }

    private sealed record Fixture(
        TrustedHostKeysSettingsViewModel ViewModel,
        FakePicker Picker,
        List<string?> ImportedPaths);

    private sealed class FakePicker(string? answer) : IKnownHostsImportFileDialogs
    {
        public int Calls { get; private set; }

        public string? LastDefaultPath { get; private set; }

        public string? PickImportFile(string defaultFilePath)
        {
            Calls++;
            LastDefaultPath = defaultFilePath;
            return answer;
        }
    }

    private sealed class StubClipboard : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    /// <summary>A dialog service the import never calls when the report holds no conflict.</summary>
    public class UnusedDialog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
