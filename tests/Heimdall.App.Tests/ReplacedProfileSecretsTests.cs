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

using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

/// <summary>Pins what each saved secret of a replaced profile is bound to.</summary>
public sealed class ReplacedProfileSecretsTests
{
    private const string Saved = "enc-saved";

    // Without this control, a row below could pass because its secret is never carried at all.
    [Theory]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.SshKeyPassphraseEncrypted))]
    [InlineData(nameof(ServerProfileDto.SshProxyPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted))]
    [InlineData(nameof(ServerProfileDto.VncPassword))]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine))]
    public void CarryOver_SameDestination_KeepsTheSecret(string secret)
    {
        ServerProfileDto replaced = Profile();
        Set(replaced, secret, Saved);
        ServerProfileDto replacement = Profile();

        ReplacedSecretsOutcome outcome = ReplacedProfileSecrets.CarryOver(replaced, replacement, Settings());

        Assert.Equal(Saved, Get(replacement, secret));
        Assert.Equal(default, outcome);
    }

    [Theory]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.RemotePort), 4000)]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.RdpGateway), "rdgw2.example.com")]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.RdpUsername), "other")]
    [InlineData(nameof(ServerProfileDto.RdpPasswordEncrypted), nameof(ServerProfileDto.RdpDomain), "OTHER")]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.SshPort), 2222)]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.SshUsername), "other")]
    [InlineData(nameof(ServerProfileDto.SshPasswordEncrypted), nameof(ServerProfileDto.SshKeyPath), @"C:\keys\other")]
    [InlineData(nameof(ServerProfileDto.SshKeyPassphraseEncrypted), nameof(ServerProfileDto.SshKeyPath), @"C:\keys\other")]
    [InlineData(nameof(ServerProfileDto.SshProxyPasswordEncrypted), nameof(ServerProfileDto.SshProxyType), SshProxyType.Http)]
    [InlineData(nameof(ServerProfileDto.SshProxyPasswordEncrypted), nameof(ServerProfileDto.SshProxyHost), "otherproxy.example.com")]
    [InlineData(nameof(ServerProfileDto.SshProxyPasswordEncrypted), nameof(ServerProfileDto.SshProxyPort), 3128)]
    [InlineData(nameof(ServerProfileDto.SshProxyPasswordEncrypted), nameof(ServerProfileDto.SshProxyUsername), "other")]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.WinRmUseSsl), true)]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.WinRmPort), 6000)]
    [InlineData(nameof(ServerProfileDto.WinRmPasswordEncrypted), nameof(ServerProfileDto.WinRmUsername), "other")]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.FtpUseSsl), true)]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.FtpPort), 2121)]
    [InlineData(nameof(ServerProfileDto.FtpPasswordEncrypted), nameof(ServerProfileDto.FtpUsername), "other")]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted), nameof(ServerProfileDto.TelnetPort), 2323)]
    [InlineData(nameof(ServerProfileDto.TelnetPasswordEncrypted), nameof(ServerProfileDto.TelnetUsername), "other")]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.WebUseHttp), true)]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.WebPort), 8443)]
    [InlineData(nameof(ServerProfileDto.WebPasswordEncrypted), nameof(ServerProfileDto.WebUsername), "other")]
    [InlineData(nameof(ServerProfileDto.VncPassword), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.VncPassword), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.VncPassword), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.VncPassword), nameof(ServerProfileDto.VncPort), 5999)]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.ConnectionType), "SFTP")]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.RemoteServer), "other.example.com")]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.SshGatewayId), "gw-2")]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.CitrixStoreFrontUrl), "https://other.example.com")]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.CitrixAppName), "Other")]
    [InlineData(nameof(ServerProfileDto.CitrixLaunchCommandLine), nameof(ServerProfileDto.CitrixId), "other")]
    public void CarryOver_OneBoundFieldChanged_ClearsAndCountsTheSecret(
        string secret,
        string field,
        object value)
    {
        ServerProfileDto replaced = Profile();
        Set(replaced, secret, Saved);
        ServerProfileDto replacement = Profile();
        Assert.NotEqual(value, Get(replacement, field));
        Set(replacement, field, value);

        ReplacedSecretsOutcome outcome = ReplacedProfileSecrets.CarryOver(replaced, replacement, Settings());

        Assert.True(string.IsNullOrEmpty((string?)Get(replacement, secret)));
        ReplacedSecretsOutcome expected = secret == nameof(ServerProfileDto.CitrixLaunchCommandLine)
            ? new ReplacedSecretsOutcome(0, 1)
            : new ReplacedSecretsOutcome(1, 0);
        Assert.Equal(expected, outcome);
    }

    // An old raw inventory keeps the passphrase of a key in the password field and declares no
    // passphrase field: declaring one here would turn that value into a login password.
    [Fact]
    public void CarryOver_LegacyPasswordFromTheFile_StaysAKeyPassphrase()
    {
        ServerProfileDto replaced = Profile();
        replaced.SshKeyPassphraseEncrypted = Saved;
        ServerProfileDto replacement = Profile();
        replacement.SshPasswordEncrypted = "enc-file";
        Assert.True(replacement.UsesLegacySshCredentialMapping);

        ReplacedSecretsOutcome outcome = ReplacedProfileSecrets.CarryOver(replaced, replacement, Settings());

        Assert.Equal("enc-file", replacement.SshPasswordEncrypted);
        Assert.True(replacement.UsesLegacySshCredentialMapping);
        Assert.Equal(default, outcome);
    }

    // The WinRM port is explicit so that changing the SSL switch alone does not move it.
    private static ServerProfileDto Profile() => new()
    {
        Id = "p",
        DisplayName = "P",
        ConnectionType = "SSH",
        RemoteServer = "host.example.com",
        SshGatewayId = "gw-1",
        SshKeyPath = @"C:\keys\id",
        WinRmPort = 5999
    };

    // The gateway the profile names exists, so an unchanged identifier is an unchanged route.
    private static AppSettings Settings() => new()
    {
        SshGateways = [new SshGatewayDto { Id = "gw-1" }, new SshGatewayDto { Id = "gw-2" }]
    };

    private static object? Get(ServerProfileDto profile, string property) =>
        typeof(ServerProfileDto).GetProperty(property)!.GetValue(profile);

    private static void Set(ServerProfileDto profile, string property, object value) =>
        typeof(ServerProfileDto).GetProperty(property)!.SetValue(profile, value);
}
