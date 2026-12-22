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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// A gateway written as a bracketed IPv6 address has a key with two pairs of brackets: removing its
/// pin in Settings must work, and must take the gateway fingerprint with it.
/// </summary>
public sealed class BracketedAddressRemovalTests
{
    private const string Host = "[2001:db8::1]";
    private const int Port = 2222;
    private const string Fingerprint = "SHA256:bracketed";

    [Fact]
    public async Task RemovingTheRow_ClearsThePinAndTheGatewayFingerprint()
    {
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.Trust(Host, Port, Fingerprint, "ssh-ed25519", HostKeySource.UserConfirmed);
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        PlainConfirmDialogs dialogs = new() { ConfirmResult = true };
        TrustedHostKeysSettingsViewModel viewModel = new(
            trust,
            _ => new KnownHostsImportReport(0, 0, []),
            () => new KnownHostsExportReport(0, 0, 0),
            localizer,
            dialogs,
            new NoClipboard(),
            new ImmediateDispatcher(),
            new DefaultPathImportFileDialogs());
        List<string> removedKeys = [];
        trust.EntryRemoved += removedKeys.Add;

        TrustedHostKeyRowViewModel row = Assert.Single(viewModel.Rows);
        Assert.Equal(Host, row.Host);
        Assert.Equal(Port, row.Port);
        await viewModel.RemoveCommand.ExecuteAsync(row);

        Assert.Null(store.GetEntry(Host, Port));
        Assert.Empty(viewModel.Rows);
        Assert.Equal($"[{Host}]:{Port}", Assert.Single(removedKeys));
    }

    [Fact]
    public async Task ClearingTheGatewayFingerprint_OfABracketedAddress_LeavesAnotherPortAlone()
    {
        InMemoryConfigManager config = new();
        await config.MergeSettingAsync(settings => settings.SshGateways =
        [
            new SshGatewayDto { Id = "a", Name = "a", Host = Host, Port = Port, HostKeyFingerprint = Fingerprint },
            new SshGatewayDto { Id = "b", Name = "b", Host = Host, Port = 22, HostKeyFingerprint = Fingerprint },
        ]);
        using HostKeyPersistenceCoalescer coalescer = new(
            config, new FakeTimeProvider(), TimeSpan.FromMilliseconds(250));

        coalescer.ClearGatewayFingerprints($"[{Host}]:{Port}");
        await coalescer.FlushAsync();

        List<SshGatewayDto> gateways = [];
        await config.MergeSettingAsync(settings => gateways = [.. settings.SshGateways]);
        Assert.Null(gateways.Single(gateway => gateway.Id == "a").HostKeyFingerprint);
        Assert.Equal(Fingerprint, gateways.Single(gateway => gateway.Id == "b").HostKeyFingerprint);
    }

    private const string HandlerSignature = "void ForgetGatewayFingerprintWhenUntrusted(string key)";

    private const string WiringEnd = "hostKeyStore.KeyRemoved += ForgetGatewayFingerprintWhenUntrusted;";

    // The start-up file as a whole defeats the literal blanking, so only the wiring is cut out.
    private static string StartupWiring()
    {
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "App.xaml.cs"));
        int start = source.IndexOf(HandlerSignature, StringComparison.Ordinal);
        Assert.True(start >= 0, "The wiring handler is missing from App.xaml.cs.");
        int end = source.IndexOf(WiringEnd, start, StringComparison.Ordinal);
        Assert.True(end >= 0, "The wiring subscriptions are missing from App.xaml.cs.");
        string blanked = ViewSource.WithoutCommentsAndLiterals(source[start..(end + WiringEnd.Length)]);
        return System.Text.RegularExpressions.Regex.Replace(blanked, @"\s+", " ");
    }

    /// <summary>
    /// The handler that follows a removal is a local function of the application start-up, which
    /// needs a desktop to run, so it is read from source.
    /// </summary>
    [Fact]
    public void TheStartUpHandler_AlsoClearsTheGatewayFingerprintOfAStoredKeyTheStrictParserRefuses()
    {
        SourceStatements.AssertStatementChain(
            SourceStatements.Method(StartupWiring(), HandlerSignature),
            "else if (HostKeyFormats.TryParseStoredKey(key, out string storedHost, out int storedPort) && hostKeyStore.GetEntry(storedHost, storedPort) is null)",
            "hostKeyPersistence.ClearGatewayFingerprints(key);");
    }

    [Fact]
    public async Task AnExportThatDropsAConflictingKey_SaysSo()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        TrustedHostKeysSettingsViewModel viewModel = new(
            new HostKeyTrustService(new HostKeyStore()),
            _ => new KnownHostsImportReport(0, 0, []),
            () => new KnownHostsExportReport(1, 0, 0, SkippedConflicting: 1),
            localizer,
            new PlainConfirmDialogs(),
            new NoClipboard(),
            new ImmediateDispatcher(),
            new DefaultPathImportFileDialogs());

        await viewModel.ExportKnownHostsCommand.ExecuteAsync(null);

        Assert.Contains("another key of the same type", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    private sealed class NoClipboard : IClipboardService
    {
        public void SetText(string text)
        {
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public T Invoke<T>(Func<T> func) => func();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => action();

        public bool CheckAccess() => true;
    }
}
