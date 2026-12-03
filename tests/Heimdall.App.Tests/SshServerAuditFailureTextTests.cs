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

using System.Net.Sockets;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The SSH server audit tool shows a fixed localized sentence chosen by the kind of probe
/// failure, never the exception text (it can carry a host name, a gateway or library English).
/// With no localizer attached the view-model returns the key itself, which pins the choice.
/// </summary>
public sealed class SshServerAuditFailureTextTests
{
    private const string LeakedText = "secret-host.internal.example:2222 gateway-detail";

    [Fact]
    public async Task SingleAudit_TimeoutFailure_ShowsTheTimeoutKeyAndNotTheExceptionText()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new TimeoutException(LeakedText))
        {
            Host = "audit.example.test"
        };

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Equal("ToolSshServerAuditErrProbeTimeout", vm.ErrorMessage);
        Assert.DoesNotContain(LeakedText, vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleAudit_RefusedFailure_ShowsTheRefusedKey()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new SocketException((int)SocketError.ConnectionRefused))
        {
            Host = "audit.example.test"
        };

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Equal("ToolSshServerAuditErrProbeRefused", vm.ErrorMessage);
    }

    [Fact]
    public async Task SingleAudit_OtherFailure_ShowsTheFixedSentenceAndNotTheExceptionText()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new InvalidOperationException(LeakedText))
        {
            Host = "audit.example.test"
        };

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Equal("ToolSshServerAuditErrProbeFailed", vm.ErrorMessage);
        Assert.DoesNotContain(LeakedText, vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FleetAudit_ProbeFailure_RowCarriesAFixedSentenceAndNotTheExceptionText()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new InvalidOperationException(LeakedText));

        var servers = new List<ServerProfileDto>
        {
            new()
            {
                Id = "srv-audit",
                DisplayName = "Audit Host",
                RemoteServer = "audit.example.test",
                ConnectionType = "SSH"
            }
        };

        await vm.RunFleetAuditAsync(servers, new AppSettings());

        var entry = Assert.Single(vm.FleetResults);
        Assert.Equal("ToolSshServerAuditErrProbeFailed", entry.ErrorMessage);
        Assert.DoesNotContain(LeakedText, entry.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleAudit_ProbeOwnTimeout_ShowsTheTimeoutKeyNotCancelled()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new OperationCanceledException(LeakedText))
        {
            Host = "audit.example.test"
        };

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Equal("ToolSshServerAuditErrProbeTimeout", vm.ErrorMessage);
    }

    [Fact]
    public async Task SingleAudit_UserCancel_ShowsTheCancelledKey()
    {
        using var vm = new SshServerAuditViewModel(async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        })
        {
            Host = "audit.example.test"
        };

        Task run = vm.RunAuditCommand.ExecuteAsync(null);
        vm.CancelCommand.Execute(null);
        await run;

        Assert.Equal("ToolSshServerAuditCancelled", vm.ErrorMessage);
    }

    [Fact]
    public async Task SingleAudit_AuthRejected_ShowsTheAuthKey()
    {
        using var vm = new SshServerAuditViewModel(
            (_, _, _, _) => throw new SshAuthenticationException(LeakedText))
        {
            Host = "audit.example.test"
        };

        await vm.RunAuditCommand.ExecuteAsync(null);

        Assert.Equal("ToolSshServerAuditErrProbeAuth", vm.ErrorMessage);
        Assert.DoesNotContain(LeakedText, vm.ErrorMessage, StringComparison.Ordinal);
    }
}
