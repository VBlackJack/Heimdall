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
using System.Text.Json;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the hint that a remote forward (<c>-R</c>) is bound where the <b>server</b> decides.
/// </summary>
/// <remarks>
/// Heimdall asks for a listener on <c>127.0.0.1</c>, but a server with <c>GatewayPorts yes</c>
/// listens on every interface. The hint belongs to the remote mode only: shown for a local or a
/// dynamic forward it would warn about something that cannot happen there. Where the dialogs show
/// it (their XAML, and the server dialog's code-behind) is left to the UI tests: asserting over
/// production source text is refused by <c>SourceReadingAssertionGuardTests</c>.
/// </remarks>
public sealed class RemoteForwardGatewayPortsHintTests
{
    private const string HintKey = "NewTunnelRemoteGatewayPortsHint";

    [Fact]
    public void TheNewTunnelDialog_ShowsTheHintOnlyInRemoteMode()
    {
        var vm = new NewTunnelDialogViewModel([CreateGateway()], new LocalizationManager());

        vm.ForwardMode = TunnelForwardMode.Local;
        Assert.False(vm.ShowGatewayPortsHint);

        vm.ForwardMode = TunnelForwardMode.DynamicSocks5;
        Assert.False(vm.ShowGatewayPortsHint);

        vm.ForwardMode = TunnelForwardMode.Remote;
        Assert.True(vm.ShowGatewayPortsHint);

        vm.ForwardMode = TunnelForwardMode.Local;
        Assert.False(vm.ShowGatewayPortsHint);
    }

    [Fact]
    public void TheNewTunnelDialog_RaisesTheChangeWhenTheModeChanges()
    {
        var vm = new NewTunnelDialogViewModel([CreateGateway()], new LocalizationManager());
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ForwardMode = TunnelForwardMode.Remote;

        Assert.Contains(nameof(NewTunnelDialogViewModel.ShowGatewayPortsHint), raised);
    }

    [Fact]
    public void TheHotForwardDialog_ShowsTheHintOnlyInRemoteMode()
    {
        var vm = new HotPortForwardDialogViewModel(new LocalizationManager());
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.False(vm.ShowGatewayPortsHint);

        vm.SelectedModeOption = vm.ForwardModes.Single(m => m.Kind == Heimdall.Ssh.SshSessionForwardKind.DynamicSocks);
        Assert.False(vm.ShowGatewayPortsHint);

        vm.SelectedModeOption = vm.ForwardModes.Single(m => m.Kind == Heimdall.Ssh.SshSessionForwardKind.Remote);
        Assert.True(vm.ShowGatewayPortsHint);
        Assert.Contains(nameof(HotPortForwardDialogViewModel.ShowGatewayPortsHint), raised);

        vm.SelectedModeOption = vm.ForwardModes.Single(m => m.Kind == Heimdall.Ssh.SshSessionForwardKind.Local);
        Assert.False(vm.ShowGatewayPortsHint);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheHintIsTranslated(string language)
    {
        string path = Path.Combine(SettingsNumericFields.FindRepoRoot(), "locales", language + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));

        Assert.True(document.RootElement.TryGetProperty(HintKey, out JsonElement value));
        Assert.Contains("GatewayPorts", value.GetString(), StringComparison.Ordinal);
    }

    private static SshGatewayDto CreateGateway() => new()
    {
        Id = "gateway-1",
        Name = "Gateway 1",
        Host = "gateway.example.test",
        Port = 22,
        User = "admin"
    };
}
