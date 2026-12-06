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
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The Plink fallback failure line used to name the server, the gateway and Plink's own message.
/// Read from the log file the shipped writer produces.
/// </summary>
[Collection("ExternalToolLaunchFileLogger")]
public sealed class PlinkFallbackFailureLogTests : IDisposable
{
    private const string Sentinel = "zqsentinel";
    private const string Gateway = "gateway.local";
    private const string ServerId = "server-1";
    private const string LinePrefix = "Plink fallback tunnel not opened";

    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(), $"Heimdall.PlinkFailureLog.Tests.{Guid.NewGuid():N}");
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;

    public PlinkFallbackFailureLogTests()
    {
        Directory.CreateDirectory(_logDirectory);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    [Fact]
    public async Task EstablishPlinkTunnel_Failure_LogsOnlyTheFailureCodeAtDebug()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(FindLocalesPath(), "en");
        HostKeyStore store = new();
        HostKeyTrustService trust = new(store);
        trust.TrustForSession(Gateway, 22, "SHA256:test", "ssh-ed25519");
        using TunnelManager tunnelManager = new();
        TunnelService service = new(
            tunnelManager,
            store,
            trust,
            new ConnectionStateMachine(),
            localizer,
            RejectingHostKeyVerifier.Instance,
            new NoPresentationProbe());
        string plinkStandIn = Path.GetTempFileName();

        try
        {
            TunnelResult result = await service.EstablishPlinkTunnelAsync(
                ServerId,
                new SshConnectionParams
                {
                    Host = Gateway,
                    Port = 22,
                    Username = $"{Sentinel} user"
                },
                "10.0.0.5",
                3389,
                50123,
                new AppSettings
                {
                    PlinkPath = plinkStandIn,
                    HostKeyProbeTimeoutMs = 1000
                },
                "gw-key",
                CancellationToken.None,
                gatewayRoute: "Paris datacentre");

            FileLogger.Flush();
            string log = File.ReadAllText(Assert.Single(Directory.GetFiles(_logDirectory, "heimdall_*.log")));
            string line = Assert.Single(
                log.Split('\n'),
                l => l.Contains(LinePrefix, StringComparison.Ordinal));

            Assert.False(result.Success);
            Assert.NotNull(result.FailureCode);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains("[DEBUG]", line, StringComparison.Ordinal);
            Assert.Contains($"({result.FailureCode})", line, StringComparison.Ordinal);
            Assert.DoesNotContain(ServerId, line, StringComparison.Ordinal);
            Assert.DoesNotContain(Gateway, line, StringComparison.Ordinal);
            Assert.DoesNotContain(Sentinel, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(result.ErrorMessage, line, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(plinkStandIn);
        }
    }

    private static string FindLocalesPath()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "locales");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Cannot find locales directory.");
    }

    private sealed class NoPresentationProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            Task.FromResult<PlinkHostKeyPresentation?>(null);
    }
}
