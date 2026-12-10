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

using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// Tab, pane and session titles hold server and profile names, and the exception text of a failed
/// disconnect can hold them too. These tests pin that the split view log lines carry an internal id
/// (and a type plus HResult for an exception) and never the title or the message.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class SplitServiceLogTitleTests : IAsyncLifetime
{
    private const string SecretTitle = "Confidential Tab Title";
    private const string SecretPaneTitle = "Confidential Pane Title";
    private const string SecretText = "secret-library-text-9f3a";
    private const string SessionId = "session-id-7c1";
    private const string SourceSessionId = "source-session-id";

    private static readonly string SessionTag = LogIdentity.Session(SessionId);
    private static readonly string SourceTag = LogIdentity.Session(SourceSessionId);

    private readonly string _tempDir;
    private readonly string _logDir;
    private readonly ConfigManager _configManager;
    private readonly LocalizationManager _localizer = new();
    private readonly ConnectionStateMachine _connectionSm = new();
    private readonly TunnelManager _tunnelManager = new();
    private SplitService _sut = null!;
    private ObservableCollection<SessionTabViewModel> _active = new();

    public SplitServiceLogTitleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"heimdall-split-title-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempDir, "config"));
        _logDir = Path.Combine(_tempDir, "log");
        Directory.CreateDirectory(_logDir);
        _configManager = new ConfigManager(_tempDir);
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDir, flushIntervalMs: 60000);
    }

    public async Task InitializeAsync()
    {
        await _localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        _sut = BuildSut(_ => Task.FromResult(new ConnectionResult(false, null, null)));
    }

    public Task DisposeAsync()
    {
        FileLogger.SetEnabled(true);
        _tunnelManager.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* test cleanup */ }
        catch (UnauthorizedAccessException) { /* test cleanup */ }
        return Task.CompletedTask;
    }

    [Fact]
    public void RegisterSession_Twice_LogsTheSessionIdNotTheTitle()
    {
        SessionTabViewModel session = MakeSession(MakePane("pane-a", "SSH"));
        _sut.RegisterSession(session);

        _sut.RegisterSession(session);

        AssertLine("RegisterSession ignored", SessionTag);
    }

    [Fact]
    public async Task Split_WhenTheTargetPaneIsMissing_LogsTheSessionIdNotTheTitle()
    {
        SessionTabViewModel session = MakeSession(MakePane("pane-a", "SSH"));
        ActivateSessions(session);

        await _sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, "no-such-pane");

        AssertLine("Split aborted: target pane", SessionTag, "no-such-pane");
    }

    [Fact]
    public async Task Split_WhenThePaneBudgetIsReached_LogsTheSessionIdNotTheTitle()
    {
        SessionTabViewModel session = MakeSession(BuildEightLeafTree());
        ActivateSessions(session);

        await _sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical);

        AssertLine("Split rejected", SessionTag);
    }

    [Fact]
    public async Task Split_WhenTheTabIsClosedDuringTheConnection_LogsTheSessionIdNotTheTitle()
    {
        SessionTabViewModel session = MakeSession(MakePane("pane-a", "SSH"));
        ActivateSessions(session);
        await SaveProfileAsync();
        _sut = BuildSut(_ => Task.FromCanceled<ConnectionResult>(new CancellationToken(true)));
        ActivateSessions(session);

        await _sut.SplitSessionWithServerAsync(session, "server-1", SplitOrientation.Vertical, "pane-a");

        AssertLine("Split cancelled for session", SessionTag);
    }

    [Fact]
    public void SplitWithTool_LogsTheSessionIdAndTheToolIdNotTheTitles()
    {
        SessionTabViewModel session = MakeSession(MakePane("pane-a", "SSH"));

        bool split = _sut.SplitSessionWithTool(session, "PING", SplitOrientation.Vertical);

        Assert.True(split);
        AssertLine("with tool 'PING'", "Split session " + SessionTag);
    }

    [Fact]
    public void Merge_WhenASourcePaneIsStillConnecting_LogsThePaneIdNotTheTitle()
    {
        SessionPaneModel connectedLeaf = MakePane("connected", "SSH");
        connectedLeaf.HostControl = new object();
        SessionPaneModel connectingLeaf = MakePane("connecting-pane", "SSH");
        (SessionTabViewModel target, SessionTabViewModel source) = MakeMergePair(
            new SplitContainerModel { First = connectedLeaf, Second = connectingLeaf });

        _sut.MergeExistingSession(target, source.ServerId, SplitOrientation.Vertical);

        AssertLine("Merge blocked: source pane", "connecting-pane");
    }

    [Fact]
    public void Merge_WhenTheSourceSessionHasNotAttached_LogsTheSessionIdNotTheTitle()
    {
        SessionPaneModel leaf = MakePane("source-leaf", "SSH");
        leaf.HostControl = new object();
        (SessionTabViewModel target, SessionTabViewModel source) = MakeMergePair(leaf);
        _sut.IsSessionConnecting = _ => true;

        _sut.MergeExistingSession(target, source.ServerId, SplitOrientation.Vertical);

        AssertLine("Merge blocked: source session", SourceTag);
    }

    [Fact]
    public void Merge_WhenASourceToolRefusesToClose_LogsThePaneIdNotTheTitle()
    {
        SessionPaneModel toolLeaf = MakePane("tool-leaf", "TOOL:PING");
        toolLeaf.HostControl = new StubToolView(ToolCloseRefusal.Busy);
        (SessionTabViewModel target, SessionTabViewModel source) = MakeMergePair(toolLeaf);

        _sut.MergeExistingSession(target, source.ServerId, SplitOrientation.Vertical);

        AssertLine("Merge blocked: source tool", "tool-leaf", "Busy");
    }

    [Fact]
    public void Merge_WhenItSucceeds_LogsTheSessionIdsNotTheTitles()
    {
        SessionPaneModel leaf = MakePane("source-leaf", "SSH");
        leaf.HostControl = new object();
        (SessionTabViewModel target, SessionTabViewModel source) = MakeMergePair(leaf);

        _sut.MergeExistingSession(target, source.ServerId, SplitOrientation.Vertical);

        AssertLine("Merged session", SourceTag, SessionTag);
    }

    [Fact]
    public void ClosePane_WhenTheGuardWithholdsTheClose_LogsThePaneIdNotTheTitle()
    {
        SessionPaneModel pane = MakePane("guarded-pane", "SSH");
        pane.HostControl = new StubCloseGuard();
        SessionTabViewModel session = MakeSession(pane);

        _sut.ClosePane(session, pane.PaneId, CloseRequest.Interactive(DisconnectReason.UserAction));

        AssertLine("ClosePane withheld", "guarded-pane", "Deny");
    }

    [Fact]
    public void ClosePane_WhenAToolRefusesToClose_LogsThePaneIdNotTheTitle()
    {
        SessionPaneModel pane = MakePane("tool-pane", "TOOL:PING");
        pane.HostControl = new StubToolView(ToolCloseRefusal.SaveFailed);
        SessionTabViewModel session = MakeSession(pane);

        _sut.ClosePane(session, pane.PaneId, CloseRequest.Interactive(DisconnectReason.UserAction));

        AssertLine("ClosePane blocked", "tool-pane", "SaveFailed");
    }

    [Fact]
    public void CloseAllPanes_WhenTheGuardWithholdsTheClose_LogsTheSessionIdNotTheTitle()
    {
        SessionPaneModel pane = MakePane("guarded-pane", "SSH");
        pane.HostControl = new StubCloseGuard();
        SessionTabViewModel session = MakeSession(pane);

        _sut.CloseAllPanes(session, CloseRequest.Interactive(DisconnectReason.UserAction));

        AssertLine("CloseAllPanes withheld", SessionTag, "Deny");
    }

    [Fact]
    public async Task Reconnect_WhenTheTabIsClosedDuringTheReconnection_LogsTheSessionIdNotTheTitle()
    {
        SessionPaneModel pane = MakePane("pane-a", "RDP");
        pane.OriginalServerId = "server-1";
        pane.HostControl = new object();
        SessionTabViewModel session = MakeSession(pane);
        await SaveProfileAsync();
        _sut = BuildSut(_ => Task.FromCanceled<ConnectionResult>(new CancellationToken(true)));
        ActivateSessions(session);

        await _sut.ReconnectPaneAsync(session, "pane-a");

        AssertLine("ReconnectPane cancelled for session", SessionTag);
    }

    [Fact]
    public void ToggleSplitOrientation_LogsTheSessionIdNotTheTitle()
    {
        SessionTabViewModel session = MakeSession(
            new SplitContainerModel
            {
                First = MakePane("pane-a", "SSH"),
                Second = MakePane("pane-b", "SSH"),
                Orientation = SplitOrientation.Horizontal
            });

        _sut.ToggleSplitOrientation(session);

        AssertLine("Toggled split orientation", SessionTag, "Vertical");
    }

    [Fact]
    public void ToggleSplitOrientation_WithAMintedKey_LogsTheProfileAndDiscriminatorOnly()
    {
        const string profile = "3f9a1b2c-4d5e-4f60-8a7b-9c0d1e2f3a4b";
        string key = profile + "_1a2b3c4d";
        SessionTabViewModel session = MakeSession(
            new SplitContainerModel
            {
                First = MakePane("pane-a", "SSH"),
                Second = MakePane("pane-b", "SSH"),
                Orientation = SplitOrientation.Horizontal
            });
        session.ServerId = key;

        _sut.ToggleSplitOrientation(session);

        string line = AssertLine("Toggled split orientation", LogIdentity.Session(key), "Vertical");
        Assert.Contains("3f9a1b2c", line);
        Assert.Contains("1a2b3c4d", line);
        Assert.DoesNotContain(profile, line);
        Assert.DoesNotContain(key, line);
    }

    [Fact]
    public void CloseAllPanes_WhenDisconnectingAHostThrows_LogsTheTypeAndHResultNotTheMessage()
    {
        InvalidOperationException thrown = new(SecretText);
        SessionPaneModel pane = MakePane("throwing-pane", "SSH");
        pane.HostControl = new ThrowingHost(thrown);
        SessionTabViewModel session = MakeSession(pane);

        PaneCloseResult result = _sut.CloseAllPanes(session, CloseRequest.Silent(DisconnectReason.UserAction));

        Assert.True(result.IsClosed);
        AssertLine(
            "DisconnectSession failed",
            "throwing-pane",
            "UserAction",
            SshDialogFailureText.LogDetail(thrown));
        string log = ReadLog();
        string afterMarker = log[log.IndexOf("DisconnectSession failed", StringComparison.Ordinal)..];
        Assert.Contains("ThrowingHost.Dispose", afterMarker);
        Assert.DoesNotContain(SecretText, log);
    }

    private string AssertLine(string marker, params string[] expected)
    {
        string? line = ReadLog().Split('\n')
            .FirstOrDefault(l => l.Contains(marker, StringComparison.Ordinal));
        Assert.True(line is not null, $"No log line carries the marker '{marker}': the path did not run.");
        foreach (string part in expected)
        {
            Assert.Contains(part, line);
        }

        Assert.DoesNotContain(SecretTitle, line);
        Assert.DoesNotContain(SecretPaneTitle, line);
        Assert.DoesNotContain(SecretText, line);
        Assert.DoesNotContain(SessionId, line);
        Assert.DoesNotContain(SourceSessionId, line);
        return line;
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        StringBuilder all = new();
        foreach (string file in Directory.GetFiles(_logDir, "heimdall_*.log"))
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            all.Append(reader.ReadToEnd());
        }

        return all.ToString();
    }

    private static SessionPaneModel MakePane(string paneId, string connectionType)
        => new()
        {
            PaneId = paneId,
            ServerId = $"{paneId}-server",
            ConnectionType = connectionType,
            Title = SecretPaneTitle
        };

    private static SessionTabViewModel MakeSession(ISplitContent root, string serverId = SessionId)
    {
        SessionTabViewModel session = new() { RootContent = root, Title = SecretTitle };
        session.ServerId = serverId;
        return session;
    }

    private (SessionTabViewModel Target, SessionTabViewModel Source) MakeMergePair(ISplitContent sourceRoot)
    {
        SessionTabViewModel source = MakeSession(sourceRoot, "source-session-id");
        SessionTabViewModel target = MakeSession(MakePane("target-pane", "SSH"));
        ActivateSessions(target, source);
        return (target, source);
    }

    private void ActivateSessions(params SessionTabViewModel[] sessions)
    {
        _active = new ObservableCollection<SessionTabViewModel>(sessions);
        _sut.ActiveSessionsProvider = () => _active;
    }

    private static SplitContainerModel BuildEightLeafTree()
    {
        static SplitContainerModel Join(ISplitContent a, ISplitContent b)
            => new() { First = a, Second = b, Orientation = SplitOrientation.Vertical };

        int next = 0;
        SessionPaneModel Leaf() => MakePane($"leaf-{next++}", "SSH");
        return Join(
            Join(Join(Leaf(), Leaf()), Join(Leaf(), Leaf())),
            Join(Join(Leaf(), Leaf()), Join(Leaf(), Leaf())));
    }

    private async Task SaveProfileAsync()
    {
        await _configManager.SaveServersAsync(new List<ServerProfileDto>
        {
            new() { Id = "server-1", DisplayName = SecretTitle, ConnectionType = "RDP", RdpMode = "Embedded" }
        });
    }

    private SplitService BuildSut(Func<ServerProfileDto, Task<ConnectionResult>> connect)
        => new(
            _configManager,
            _localizer,
            _connectionSm,
            _tunnelManager,
            sessionManager: new SessionCoordinatorPreMountTests.FakeEmbeddedSessionManager(),
            new ScriptedConnectionService(connect),
            new ToolRegistry(),
            dialogService: null!,
            new PaneCloseArbiter(),
            AlwaysAvailableToolAvailability.Instance);

    private sealed class ThrowingHost(Exception thrown) : IDisposable
    {
        public void Dispose() => throw thrown;
    }

    private sealed class StubToolView(ToolCloseRefusal refusal) : IToolView
    {
        public ToolCloseRefusal CloseRefusal { get; } = refusal;

        public void Initialize(ToolContext? context, LocalizationManager? localizer) { }

        public bool CanClose() => false;

        public void Dispose() { }
    }

    private sealed class StubCloseGuard : ICloseGuard
    {
        public CloseGuardState SampleCloseGuardState() => new(true, 1);

        public CloseDecision PollClose(CloseRequest request) => CloseDecision.Deny("StubGuardBusy", 1);

        public Task<bool> ResolveCloseAsync(CloseRequest request, CancellationToken cancellationToken)
            => Task.FromResult(false);
    }

    private sealed class ScriptedConnectionService(Func<ServerProfileDto, Task<ConnectionResult>> connect)
        : IConnectionService
    {
        public AppSettings? CurrentSettings => null;

        public PreflightResult RunPreflight(ServerProfileDto server, AppSettings settings)
            => PreflightResult.Ok();

        public Task<ConnectionResult> ConnectSshAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectRdpAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct = default,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile) => connect(server);

        public Task<ConnectionResult> ConnectSftpAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectVncAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectWebAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectTelnetAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectFtpAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectCitrixAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectLocalShellAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public Task<ConnectionResult> ConnectWinRmAsync(
            ServerProfileDto server, AppSettings settings, CancellationToken ct = default) => connect(server);

        public void Dispose() { }
    }
}
