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
using System.Windows.Controls;
using System.Windows.Data;
using System.Xml.Linq;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// A SOCKS or remote forward saved on a profile without a gateway is applied to the session,
/// so the dialog has to show it and let the user remove it.
/// </summary>
public sealed class ServerDialogForwardsWithoutGatewayTests
{
    private const int Port = 1080;

    [Theory]
    [InlineData(Port, 0)]
    [InlineData(0, Port)]
    public void ProfileLoadedWithAForwardAndNoGateway_ShowsTheForwardCards(int socksPort, int remotePort)
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(Seed(socksPort, remotePort));

        Assert.False(vm.UsesGateway);
        Assert.True(vm.ShowsForwardCards);
    }

    [Fact]
    public void ProfileWithNeitherForwardNorGateway_KeepsTheCardsHidden_WhateverIsTyped()
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(Seed(0, 0));

        vm.SocksProxyPort = Port;

        Assert.False(vm.ShowsForwardCards);
    }

    [Fact]
    public void GatewayProfile_ShowsTheForwardCards()
    {
        ServerProfileDto dto = Seed(0, 0);
        dto.SshGatewayId = "gw-1";

        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(dto);

        Assert.True(vm.ShowsForwardCards);
    }

    [Theory]
    [InlineData(Port, 0)]
    [InlineData(0, Port)]
    public void SettingALoadedForwardToZero_RemovesItAndKeepsTheCards(int socksPort, int remotePort)
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(Seed(socksPort, remotePort));

        vm.SocksProxyPort = 0;
        vm.RemoteBindPort = 0;
        ServerProfileDto saved = vm.ToDto();

        Assert.Equal(0, saved.SocksProxyPort);
        Assert.Equal(0, saved.RemoteBindPort);
        Assert.True(vm.ShowsForwardCards);
    }

    [Theory]
    [InlineData(nameof(ServerDialogViewModel.SocksProxyPort))]
    [InlineData(nameof(ServerDialogViewModel.RemoteBindPort))]
    [InlineData(nameof(ServerDialogViewModel.RemoteLocalPort))]
    public void EmptyingAPortBox_SavesNoPort(string property)
    {
        ServerProfileDto dto = Seed(Port, Port);
        dto.RemoteLocalPort = Port;
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(dto);

        StaDispatcherRunner.Run(() =>
        {
            TextBox box = BoundPortBox(vm, property);

            box.Text = string.Empty;

            Assert.Equal(string.Empty, box.Text);
            Assert.False(Validation.GetHasError(box));

            box.Text = "2000";
            Assert.Equal("2000", box.Text);
            box.Text = string.Empty;
            return Task.CompletedTask;
        });

        ServerProfileDto saved = vm.ToDto();
        int savedPort = property switch
        {
            nameof(ServerDialogViewModel.SocksProxyPort) => saved.SocksProxyPort,
            nameof(ServerDialogViewModel.RemoteBindPort) => saved.RemoteBindPort,
            _ => saved.RemoteLocalPort
        };
        Assert.Equal(0, savedPort);
    }

    [Fact]
    public void TypingInAPortBox_KeepsTheUsualNumberRules()
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(Seed(Port, 0));

        StaDispatcherRunner.Run(() =>
        {
            TextBox box = BoundPortBox(vm, nameof(ServerDialogViewModel.SocksProxyPort));
            Assert.Equal("1080", box.Text);

            box.Text = "2000";
            Assert.Equal(2000, vm.SocksProxyPort);

            box.Text = "abc";
            Assert.True(Validation.GetHasError(box));
            Assert.Equal(2000, vm.SocksProxyPort);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Without a gateway only an SSH session applies these ports, and the cards say what an
    /// SSH connection opens.
    /// </summary>
    [Theory]
    [InlineData("RDP")]
    [InlineData("SFTP")]
    [InlineData("WINRM")]
    public void DirectProfileOfAnotherProtocol_KeepsTheCardsHidden(string protocol)
    {
        ServerProfileDto dto = Seed(Port, Port);
        dto.ConnectionType = protocol;

        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(dto);

        Assert.False(vm.ShowsForwardCards);
    }

    [Fact]
    public void ChangingTheProtocol_RaisesTheForwardCardsAndHidesThem()
    {
        ServerDialogViewModel vm = ServerDialogViewModel.FromDto(Seed(Port, 0));
        List<string?> raised = [];
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ConnectionType = "RDP";

        Assert.Contains(nameof(ServerDialogViewModel.ShowsForwardCards), raised);
        Assert.False(vm.ShowsForwardCards);
    }

    [Fact]
    public void Markup_ShowsTheForwardCardsOnTheirOwnCondition_AndReadsAnEmptyPortBoxAsZero()
    {
        XDocument dialog = LoadDialog();

        foreach (string boxName in new[] { "DlgSrv_SocksPortBox", "DlgSrv_RemoteBindPortBox", "DlgSrv_RemoteLocalPortBox" })
        {
            XElement box = Named(dialog, boxName);
            Assert.Contains(
                "Converter={StaticResource BlankPortAsZeroConverter}",
                box.Attribute("Text")!.Value,
                StringComparison.Ordinal);
        }

        XElement socksCard = Card(Named(dialog, "DlgSrv_SocksSectionTitle"));
        XElement remoteCard = Card(Named(dialog, "DlgSrv_RemoteFwdSectionTitle"));
        Assert.Equal("{Binding ShowsForwardCards}", VisibilityTrigger(socksCard));
        Assert.Equal("{Binding ShowsForwardCards}", VisibilityTrigger(remoteCard));
        Assert.Equal(
            "{Binding ShowsForwardCards, Converter={StaticResource BoolToVisibilityConverter}}",
            socksCard.Parent!.Attribute("Visibility")?.Value);
        Assert.Equal("{Binding UsesGateway}", VisibilityTrigger(Card(Named(dialog, "DlgSrv_TunnelingTitle"))));
        Assert.Equal("Collapsed", Card(Named(dialog, "DlgSrv_DirectConnTitle")).Attribute("Visibility")?.Value);
    }

    [Fact]
    public void Markup_GivesEachPortBoxItsOwnConverter()
    {
        XElement resource = Assert.Single(
            LoadDialog().Descendants(),
            element => element.Name.LocalName == "BlankPortAsZeroConverter");

        Assert.Equal(
            "False",
            resource.Attributes().Single(attribute => attribute.Name.LocalName == "Shared").Value);
    }

    private static TextBox BoundPortBox(ServerDialogViewModel vm, string property)
    {
        var box = new TextBox();
        box.SetBinding(TextBox.TextProperty, new Binding(property)
        {
            Source = vm,
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            Converter = new Heimdall.App.Converters.BlankPortAsZeroConverter()
        });
        return box;
    }

    private static XDocument LoadDialog() => XDocument.Load(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Dialogs", "ServerDialog.xaml"));

    private static XElement Named(XDocument dialog, string name) =>
        Assert.Single(dialog.Descendants(), element => element.Attributes().Any(
            attribute => attribute.Name.LocalName == "Name" && attribute.Value == name));

    private static XElement Card(XElement child) =>
        child.Ancestors().First(element => element.Name.LocalName == "Border");

    private static string? VisibilityTrigger(XElement element) =>
        element.Elements()
            .Where(child => child.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))
            .Descendants()
            .SingleOrDefault(node => node.Name.LocalName == "DataTrigger")
            ?.Attribute("Binding")?.Value;

    private static ServerProfileDto Seed(int socksPort, int remotePort) => new()
    {
        DisplayName = "Direct",
        ConnectionType = "SSH",
        RemoteServer = "host.example",
        SshUsername = "ops",
        SocksProxyPort = socksPort,
        RemoteBindPort = remotePort
    };
}
