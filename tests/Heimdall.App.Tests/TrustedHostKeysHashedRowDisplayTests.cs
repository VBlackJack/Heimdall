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
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The Trusted host keys list: a hashed pin is stored under the placeholder port 22, which the list must not
/// present as the port; the store key, search and sort stay on that key.
/// </summary>
public sealed class TrustedHostKeysHashedRowDisplayTests
{
    private const string HashedToken = "|1|AQIDBAUGBwgJCgsMDQ4PEBESExQ=|AQIDBAUGBwgJCgsMDQ4PEBESExQ=";

    [Fact]
    public async Task AHashedRow_ShowsTheHashedPortText_NotThePlaceholder22_AndKeepsItsStoreKey()
    {
        var (viewModel, store, localizer) = await CreateAsync();
        var now = DateTimeOffset.UtcNow;
        store.TrustEntry(HashedToken, 22, new HostKeyEntry("SHA256:HHHH", now, now, "ssh-ed25519", HostKeySource.ImportedKnownHosts));

        viewModel.Refresh();

        var row = Assert.Single(viewModel.Rows);
        var hashedText = localizer["LabelKnownHostPortHashed"];
        Assert.NotEqual("LabelKnownHostPortHashed", hashedText);
        Assert.Equal(hashedText, row.PortDisplay);
        Assert.NotEqual("22", row.PortDisplay);
        Assert.Contains(hashedText, row.HostPortDisplay, StringComparison.Ordinal);
        Assert.DoesNotContain(":22", row.HostPortDisplay, StringComparison.Ordinal);
        Assert.Equal(HashedToken + ":22", row.HostPort);
    }

    [Fact]
    public async Task APlainRow_StillShowsItsPortAndItsHostPort()
    {
        var (viewModel, store, _) = await CreateAsync();
        var now = DateTimeOffset.UtcNow;
        store.TrustEntry("plain.example.com", 2222, new HostKeyEntry("SHA256:PPPP", now, now, "ssh-ed25519", HostKeySource.UserConfirmed));
        store.TrustEntry("plain22.example.com", 22, new HostKeyEntry("SHA256:QQQQ", now, now, "ssh-ed25519", HostKeySource.UserConfirmed));

        viewModel.Refresh();

        var rows = viewModel.Rows.ToDictionary(static r => r.Host);
        Assert.Equal("2222", rows["plain.example.com"].PortDisplay);
        Assert.Equal("plain.example.com:2222", rows["plain.example.com"].HostPortDisplay);
        Assert.Equal("22", rows["plain22.example.com"].PortDisplay);
        Assert.Equal("plain22.example.com:22", rows["plain22.example.com"].HostPortDisplay);
    }

    private static async Task<(TrustedHostKeysSettingsViewModel ViewModel, HostKeyStore Store, LocalizationManager Localizer)> CreateAsync()
    {
        var store = new HostKeyStore();
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new TrustedHostKeysSettingsViewModel(
            new HostKeyTrustService(store),
            () => new KnownHostsImportReport(0, 0, []),
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            DispatchProxy.Create<IDialogService, UnusedDialog>(),
            new StubClipboardService(),
            new FakeUiDispatcher());
        return (viewModel, store, localizer);
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    /// <summary>A dialog service the list never calls while it only refreshes its rows.</summary>
    public class UnusedDialog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
