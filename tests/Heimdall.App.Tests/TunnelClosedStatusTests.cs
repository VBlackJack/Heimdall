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
using Heimdall.App.ViewModels.Tunnels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.App.Tests;

/// <summary>
/// The status sentence after a tunnel closes: a plain one for a clean close, one fixed localized
/// sentence for a close that reported a failure, and never the relayed text.
/// </summary>
public sealed class TunnelClosedStatusTests
{
    private const string RelayedText = "secret-host.internal refused: C:\\Users\\someone\\key.pem";

    // Proved against the mutant that appends " ({error})" to the status again: the relayed text
    // is then in the status bar and this goes red.
    [Fact]
    public async Task ACloseThatReportedAnError_ShowsTheFixedSentenceNotTheRelayedText()
    {
        (TunnelsViewModel viewModel, TunnelManager manager, TestHost host, LocalizationManager localizer) =
            await CreateAsync();
        using (viewModel)
        using (manager)
        {
            TunnelInfo info = new("gw", 45902, "target", 3389, DateTime.UtcNow, true);
            Assert.True(manager.TryRegisterExternalTunnel(info, new ThrowingHandle(), () => true));

            manager.ForceCloseTunnel(45902);

            Assert.Equal(localizer.Format("StatusTunnelClosedWithError", 45902), host.StatusText);
            Assert.DoesNotContain("secret-host", host.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(InvalidOperationException), host.StatusText, StringComparison.Ordinal);
        }
    }

    // Proved against the mutant that always picks the error sentence: a clean close then shows it
    // and this goes red.
    [Fact]
    public async Task ACleanClose_ShowsThePlainClosedSentence()
    {
        (TunnelsViewModel viewModel, TunnelManager manager, TestHost host, LocalizationManager localizer) =
            await CreateAsync();
        using (viewModel)
        using (manager)
        {
            TunnelInfo info = new("gw", 45903, "target", 3389, DateTime.UtcNow, true);
            Assert.True(manager.TryRegisterExternalTunnel(info, new QuietHandle(), () => true));

            manager.ForceCloseTunnel(45903);

            Assert.Equal(localizer.Format("StatusTunnelClosed", 45903), host.StatusText);
        }
    }

    private static async Task<(TunnelsViewModel ViewModel, TunnelManager Manager, TestHost Host, LocalizationManager Localizer)>
        CreateAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        TestHost host = new(new AppSettings());
        TunnelManager manager = new();
        TunnelsViewModel viewModel = new(
            host,
            localizer,
            manager,
            new ConnectionStateMachine(),
            new HostKeyStore(),
            new RejectingVerifier(),
            new InMemoryConfigManager(),
            _ => new SshAgentRegistry([]));
        return (viewModel, manager, host, localizer);
    }

    private sealed class ThrowingHandle : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException(RelayedText);
    }

    private sealed class QuietHandle : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class RejectingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) => Task.FromResult(HostKeyDecision.Reject);
    }

    private sealed class TestHost(AppSettings settings) : ITunnelsHost
    {
        public ConnectionViewModel Connection { get; } = new(
            new LocalizationManager(),
            null!,
            null!,
            new PaneCloseArbiter(),
            new SessionWindowService(static (_, _) => { }));

        public AppSettings? CurrentSettings { get; } = settings;

        public string StatusText { get; set; } = string.Empty;

        public void RunOnUi(Action action) => action();
    }
}
