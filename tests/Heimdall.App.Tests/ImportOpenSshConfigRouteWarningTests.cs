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
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

public sealed class ImportOpenSshConfigRouteWarningTests
{
    [Fact]
    public async Task Initialize_HostWhoseRouteWasNotUnderstood_IsUntickedAndNamedInAnOpenWarning()
    {
        ImportOpenSshConfigDialogViewModel viewModel = await PreviewAsync(
            "Host plain\nHost none\n  ProxyJump none\nHost hidden\n  ProxyCommand nc a b\n");

        Assert.Equal(
            [("plain", true), ("none", true), ("hidden", false)],
            viewModel.Items.Select(item => (item.Alias, item.IsSelected)));
        ImportSessionDiagnosticViewModel first = viewModel.Diagnostics[0];
        Assert.True(first.IsWarning);
        Assert.Contains("hidden", first.Message, StringComparison.Ordinal);
        Assert.Contains("without its jump host", first.Message, StringComparison.Ordinal);
        Assert.True(viewModel.IsDiagnosticsExpanded);

        // The choice stays with the user.
        viewModel.Items[2].IsSelected = true;
        Assert.True(viewModel.Items[2].IsSelected);
    }

    [Fact]
    public async Task Initialize_WithoutAnyWarning_LeavesTheDiagnosticsClosed()
    {
        ImportOpenSshConfigDialogViewModel viewModel = await PreviewAsync("Host plain\n");

        Assert.NotEmpty(viewModel.Diagnostics);
        Assert.False(viewModel.IsDiagnosticsExpanded);
    }

    [Fact]
    public async Task Initialize_IPv6JumpHost_IsShownBetweenBrackets()
    {
        ImportOpenSshConfigDialogViewModel viewModel = await PreviewAsync("Host web\n  ProxyJump [2001:db8::1]:2200\n");

        Assert.Equal("[2001:db8::1]:2200", Assert.Single(viewModel.Items).GatewayChain);
    }

    [Fact]
    public async Task Initialize_MarkedHostThatStillHasAJumpHost_IsNotSaidToConnectDirectly()
    {
        ImportOpenSshConfigDialogViewModel viewModel = await PreviewAsync(
            "Host *.corp\n  ProxyJump gw\nHost web.corp\n  ProxyJump other\n");

        Assert.False(Assert.Single(viewModel.Items).IsSelected);
        ImportSessionDiagnosticViewModel first = viewModel.Diagnostics[0];
        Assert.Contains("web.corp", first.Message, StringComparison.Ordinal);
        Assert.Contains("through the one shown", first.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("directly", first.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Initialize_VeryLongGatewayChain_IsCut()
    {
        string hops = string.Join(',', Enumerable.Range(0, 32).Select(i => $"{new string('u', 100)}@gw{i}"));
        ImportOpenSshConfigDialogViewModel viewModel = await PreviewAsync($"Host web\n  ProxyJump {hops}\n");

        Assert.InRange(Assert.Single(viewModel.Items).GatewayChain.Length, 1, 600);
    }

    private static async Task<ImportOpenSshConfigDialogViewModel> PreviewAsync(string config)
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "heimdall-route-warning-tests", Guid.NewGuid().ToString("N"));
        var configManager = new ConfigManager(rootPath);
        await configManager.InitializeAsync();
        try
        {
            var viewModel = new ImportOpenSshConfigDialogViewModel(
                await CommandLibraryTestHelpers.CreateAppLocalizerAsync(),
                new OpenSshConfigImporter(configManager));
            await viewModel.InitializeAsync(OpenSshConfigParser.Parse(config));
            return viewModel;
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
