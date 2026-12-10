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
using System.Reflection;
using System.Text.Json.Nodes;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.Services.WinRm;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Terminal;

namespace Heimdall.App.Tests;

/// <summary>
/// The global <see cref="FileLogger"/> has one instance, so the class that re-points it runs
/// alone.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConnectionNamesInLogCollection
{
    public const string Name = "Connection names in the log file";
}

/// <summary>
/// A log line never names a connection by its display name, its host or a raw id: it writes the
/// short id of the profile, of the scheduled task or of the shared source, run through the real
/// code of the WinRM handler, the task scheduler and the shared source cache.
/// </summary>
[Collection(ConnectionNamesInLogCollection.Name)]
public sealed class ConnectionNamesInLogTests : IDisposable
{
    private const string Customer = "ContosoPayroll";
    private const string CustomerHost = "payroll-db01.contoso.example";
    private const string ProfileGuid = "3f9a1b2c-1111-4222-8333-444455556666";
    private const string ProfileShortId = "3f9a1b2c";
    private const string SourceName = "acmeprodshare";
    private const int WinRmTestPort = 5985;

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-names-log-{Guid.NewGuid():N}");

    public ConnectionNamesInLogTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task WinRmHandler_NamesTheProfileByItsShortId_NeverByItsHost()
    {
        using WinRmHandler handler = new(
            new DirectTunnelService(),
            new ConnectionStateMachine(),
            new LocalizationManager(),
            new WinRmPreflight(tcpProbe: (_, _, _, _) => Task.CompletedTask),
            () => throw new InvalidOperationException("no terminal in this test"),
            new WinRmPowerShellLaunchBuilder(_ => "powershell.exe"),
            null,
            new WinRmBootstrapJanitor(enumerateScripts: _ => Array.Empty<string>()));
        ServerProfileDto server = new()
        {
            Id = ProfileGuid,
            DisplayName = Customer,
            ConnectionType = "WINRM",
            RemoteServer = CustomerHost,
            WinRmPort = WinRmTestPort,
            WinRmUseSsl = false,
            WinRmIdentityMode = WinRmIdentityMode.CurrentUser,
            UseDirectConnection = true,
        };

        ConnectionResult result = await handler.ConnectAsync(server, new AppSettings(), CancellationToken.None);

        Assert.False(result.Success);
        string log = ReadLog();
        Assert.Contains("WinRM launch failed for profile=" + ProfileShortId, log, StringComparison.Ordinal);
        Assert.DoesNotContain(Customer, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contoso", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CustomerHost, log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TaskScheduler_NamesATaskByItsShortId_AndNeverSaysQuickConnectForAnEmptyProfileId()
    {
        string withProfileId = Guid.NewGuid().ToString("N");
        string withoutProfileId = Guid.NewGuid().ToString("N");
        List<ScheduledTaskDto> tasks =
        [
            CreateDueTask(withProfileId, ProfileGuid),
            CreateDueTask(withoutProfileId, string.Empty),
        ];
        using TaskSchedulerService scheduler = new(new FakeUiDispatcher())
        {
            TasksProvider = () => tasks,
            TaskDueCallback = _ => Task.CompletedTask,
            PersistCallback = () => Task.CompletedTask,
        };

        MethodInfo? tick = typeof(TaskSchedulerService).GetMethod("OnTickAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(tick);
        await (Task)tick!.Invoke(scheduler, [])!;

        string log = ReadLog();
        Assert.Contains($"task={LogIdentity.ShortId(withProfileId)} profile={ProfileShortId}", log, StringComparison.Ordinal);
        Assert.Contains($"task={LogIdentity.ShortId(withoutProfileId)} is due", log, StringComparison.Ordinal);
        Assert.DoesNotContain(LogIdentity.QuickConnect, log, StringComparison.Ordinal);
        Assert.DoesNotContain(Customer, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(withProfileId, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SharedSessionSourceCache_NamesASourceByOneShortForm_NeverByItsId()
    {
        SharedSessionSourceCache cache = new(Path.Combine(_logDirectory, "cache"));
        await cache.StoreAsync(SourceName, @"\\fileserver\share\sessions.json", [1, 2, 3], DateTime.UtcNow);

        string path = cache.PathFor(SourceName);
        JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        document["Sha256"] = new string('0', 64);
        await File.WriteAllTextAsync(path, document.ToJsonString());
        Assert.Null(await cache.TryReadAsync(SourceName));

        await File.WriteAllTextAsync(path, "{ this is not json");
        Assert.Null(await cache.TryReadAsync(SourceName));

        string log = ReadLog();
        string tag = LogIdentity.Source(SourceName);
        Assert.Contains($"the offline copy of {tag} does not match its hash", log, StringComparison.Ordinal);
        Assert.Contains($"the offline copy of {tag} could not be read", log, StringComparison.Ordinal);
        Assert.DoesNotContain(SourceName, log, StringComparison.OrdinalIgnoreCase);
    }

    private static ScheduledTaskDto CreateDueTask(string taskId, string serverId) =>
        new()
        {
            Id = taskId,
            ServerId = serverId,
            ServerName = Customer,
            ConnectionType = "SSH",
            Enabled = true,
            ScheduleType = nameof(ScheduleType.Interval),
            IntervalMinutes = 60,
            NextRun = DateTime.Now.AddMinutes(-1),
        };

    private string ReadLog()
    {
        FileLogger.Flush();
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
    }

    private sealed class DirectTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false) =>
            Task.FromResult(new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, (string?)null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }
}
