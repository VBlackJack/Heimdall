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

using System.Reflection;
using System.Windows;
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// What a VNC pane shows when the session cannot start or ends in a failure: the error state with
/// Reconnect, the busy bar gone, and the reason the proxy gave rather than the page's generic one.
/// </summary>
/// <remarks>
/// No browser engine runs: the page's messages are handed to
/// <see cref="EmbeddedVncView.HandlePageMessage"/> as the page would send them, and the proxy's
/// reasons to <see cref="EmbeddedVncView.HandleTargetConnectFailure"/>.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedVncFailureStatesTests
{
    // R3-6: the proxy is started inside the try. Before, a Start that threw left the tab on
    // "Connecting" with a busy bar and nothing behind it.
    // Kills: the factory call moved out of the try (the exception then escapes the view).
    [StaFact]
    public void AProxyThatCannotStart_ShowsTheErrorState_WithReconnect_AndNoBusyBar()
    {
        Visibility overlay = Visibility.Collapsed;
        Visibility busyBar = Visibility.Visible;
        string? message = null;
        string? reported = null;
        Exception? escaped = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = new();
            view.ProxyFactory = (_, _) => throw new InvalidOperationException("the listener refused to start");
            view.SessionError += (_, text) => reported = text;

            try
            {
                view.InitializeSessionAsync(
                        new VncSessionResult("s1", "127.0.0.1", 5901), null!, "lab", localizer: null)
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                escaped = ex;
            }

            overlay = view.ReconnectOverlay.Visibility;
            busyBar = view.VncLoadingBar.Visibility;
            message = view.ReconnectMessageText.Text;
        });

        Assert.Null(escaped);
        Assert.Equal(Visibility.Visible, overlay);
        Assert.Equal(Visibility.Collapsed, busyBar);
        Assert.Equal("ErrorVncProxyStartFailed", message);
        Assert.Equal("ErrorVncProxyStartFailed", reported);
    }

    // R3-1: each reason has its own words, since the fix differs.
    // Kills: one message for every reason.
    [StaFact]
    public void EachReasonTheProxyGives_ShowsItsOwnMessage()
    {
        Dictionary<VncTargetFailure, string?> shown = [];

        foreach (VncTargetFailure failure in Enum.GetValues<VncTargetFailure>())
        {
            WpfTestHost.Invoke(() =>
            {
                using EmbeddedVncView view = Build();
                view.HandleTargetConnectFailure(failure);
                shown[failure] = view.ReconnectMessageText.Text;
            });
        }

        Assert.Equal("ErrorVncTargetRefused", shown[VncTargetFailure.Refused]);
        Assert.Equal("ErrorVncTargetTimedOut", shown[VncTargetFailure.TimedOut]);
        Assert.Equal("ErrorVncTargetUnreachable", shown[VncTargetFailure.Unreachable]);
        Assert.Equal(shown.Count, shown.Values.Distinct().Count());
    }

    [StaFact]
    public void AReasonFromTheProxy_EndsTheAttemptWithReconnect_AndNoBusyBar()
    {
        Visibility overlay = Visibility.Collapsed;
        Visibility busyBar = Visibility.Visible;
        string? reported = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.SessionError += (_, text) => reported = text;

            view.HandleTargetConnectFailure(VncTargetFailure.Refused);
            overlay = view.ReconnectOverlay.Visibility;
            busyBar = view.VncLoadingBar.Visibility;
        });

        Assert.Equal(Visibility.Visible, overlay);
        Assert.Equal(Visibility.Collapsed, busyBar);
        Assert.Equal("ErrorVncTargetRefused", reported);
    }

    // The page learns only that its socket closed and says so, after the proxy's own reason.
    // Kills: the page's generic "connection lost" replacing the reason the proxy knew.
    [StaFact]
    public void ThePagesGenericError_DoesNotReplaceTheReasonTheProxyGave()
    {
        string? message = null;
        string? status = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.HandleTargetConnectFailure(VncTargetFailure.TimedOut);

            view.HandlePageMessage("error:The VNC connection was lost unexpectedly.");
            view.HandlePageMessage("disconnected:error");

            message = view.ReconnectMessageText.Text;
            status = view.StatusTextBlock.Text;
        });

        Assert.Equal("ErrorVncTargetTimedOut", message);
        Assert.Equal("ErrorVncTargetTimedOut", status);
    }

    // R3-7: an "error:" from the page ended nothing the user could see: the status line changed
    // under a busy bar that kept running, and no Reconnect was offered.
    // Kills: the handler that only updates the status line.
    [StaFact]
    public void AnErrorFromThePage_ShowsTheOverlayWithReconnect_AndHidesTheBusyBar()
    {
        Visibility overlay = Visibility.Collapsed;
        Visibility busyBar = Visibility.Visible;
        Visibility reconnect = Visibility.Collapsed;
        string? reported = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.SessionError += (_, text) => reported = text;
            view.VncLoadingBar.Visibility = Visibility.Visible;

            view.HandlePageMessage("error:noVNC library failed to load");

            overlay = view.ReconnectOverlay.Visibility;
            busyBar = view.VncLoadingBar.Visibility;
            reconnect = view.ReconnectButton.Visibility;
        });

        Assert.Equal(Visibility.Visible, overlay);
        Assert.Equal(Visibility.Collapsed, busyBar);
        Assert.Equal(Visibility.Visible, reconnect);
        Assert.Equal("noVNC library failed to load", reported);
    }

    [StaFact]
    public void APageErrorFollowedByDisconnect_KeepsThePageErrorOnTheStatusLine()
    {
        string? status = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.HandlePageMessage("error:Authentication failure");
            view.HandlePageMessage("disconnected:error");

            status = view.StatusTextBlock.Text;
        });

        Assert.Equal("Authentication failure", status);
    }

    [StaFact]
    public void ASecurityFailureFollowedByDisconnect_KeepsTheSecurityReasonOnTheStatusLine()
    {
        string? status = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.HandlePageMessage("security-failure:{\"afterPassword\":true,\"reason\":\"Invalid password\"}");
            view.HandlePageMessage("disconnected:error");

            status = view.StatusTextBlock.Text;
        });

        Assert.Equal("ErrorVncPasswordRejected", status);
    }

    [StaFact]
    public void AConnectedSessionFollowedByCleanDisconnect_ShowsDisconnectedStatus()
    {
        string? status = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.HandlePageMessage("error:Previous attempt failed");
            view.HandlePageMessage("connected:");
            view.HandlePageMessage("disconnected:clean");

            status = view.StatusTextBlock.Text;
        });

        Assert.Equal("StatusVncDisconnected", status);
    }

    // A dead page cannot send "disconnected:", so the view has to end the session itself.
    // Kills: a crash that leaves the tab Connected, the proxy running and the machine kept awake.
    [StaTheory]
    [InlineData("BrowserProcessExited")]
    [InlineData("RenderProcessExited")]
    [InlineData("RenderProcessUnresponsive")]
    public void AViewerProcessThatDies_EndsTheSessionWithReconnect(string kind)
    {
        List<string> disconnected = [];
        Visibility overlay = Visibility.Collapsed;
        string? message = null;
        bool keptAwake = true;
        object? proxy = null;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.SessionDisconnected += disconnected.Add;
            SetPrivateField(view, "_proxy", new WebSocketVncProxy("127.0.0.1", 5901));
            view.HandlePageMessage("connected:");

            FailViewerProcess(view, kind);
            FailViewerProcess(view, kind);

            overlay = view.ReconnectOverlay.Visibility;
            message = view.ReconnectMessageText.Text;
            keptAwake = (bool)GetPrivateField(view, "_sleepPreventionActive")!;
            proxy = GetPrivateField(view, "_proxy");
        });

        Assert.Equal(["s1"], disconnected);
        Assert.Equal(Visibility.Visible, overlay);
        Assert.Equal("ErrorVncViewerStopped", message);
        Assert.False(keptAwake);
        Assert.Null(proxy);
    }

    // WebView2 restarts these helpers by itself and the page carries on.
    [StaFact]
    public void AGraphicsProcessThatDies_ChangesNothing()
    {
        List<string> disconnected = [];
        Visibility overlay = Visibility.Visible;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.SessionDisconnected += disconnected.Add;
            view.ReconnectOverlay.Visibility = Visibility.Collapsed;

            FailViewerProcess(view, "GpuProcessExited");

            overlay = view.ReconnectOverlay.Visibility;
        });

        Assert.Empty(disconnected);
        Assert.Equal(Visibility.Collapsed, overlay);
    }

    // The attempt is still connecting, where the connection state machine takes Error and refuses
    // Disconnected. Kills: a crash before the connection reported as a clean end.
    [StaFact]
    public void AViewerProcessThatDiesBeforeTheConnection_FailsTheAttempt()
    {
        List<string> disconnected = [];
        List<string> errors = [];
        Visibility overlay = Visibility.Collapsed;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.SessionDisconnected += disconnected.Add;
            view.SessionError += (_, text) => errors.Add(text);

            FailViewerProcess(view, "BrowserProcessExited");

            overlay = view.ReconnectOverlay.Visibility;
        });

        Assert.Equal(["ErrorVncViewerStopped"], errors);
        Assert.Empty(disconnected);
        Assert.Equal(Visibility.Visible, overlay);
    }

    // The overlay's own Reconnect is the button the message points at. Kills: the dead viewer
    // uncovered by the reconnect press.
    [StaTheory]
    [InlineData("OnOverlayReconnectClick")]
    [InlineData("OnReconnectClick")]
    public void ReconnectAfterTheViewerDied_KeepsTheDeadViewerHidden(string handler)
    {
        Visibility viewer = Visibility.Visible;
        int asked = 0;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.RequestReconnect += _ => asked++;
            view.HandlePageMessage("connected:");
            FailViewerProcess(view, "BrowserProcessExited");

            InvokePrivate(view, handler, view, new RoutedEventArgs());

            viewer = ((UIElement)view.FindName("VncWebView")).Visibility;
        });

        Assert.Equal(1, asked);
        Assert.Equal(Visibility.Collapsed, viewer);
    }

    // The viewer can die while the password question is open. Kills: the answer taking the
    // overlay, and its Reconnect, off a dead viewer.
    [StaFact]
    public void APasswordAnsweredAfterTheViewerDied_LeavesTheOverlayUp()
    {
        Visibility overlay = Visibility.Collapsed;
        Visibility viewer = Visibility.Visible;
        List<string> retried = [];

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            DyingKeeper keeper = new(() => FailViewerProcess(view, "BrowserProcessExited"));
            SetPrivateField(view, "_passwordFlow", new VncPasswordFlow(null, keeper));
            view.SessionRetrying += retried.Add;
            view.HandlePageMessage("credentials-required:[\"password\"]");

            InvokePrivate(view, "OnOverlayEnterPasswordClick", view, new RoutedEventArgs());

            overlay = view.ReconnectOverlay.Visibility;
            viewer = ((UIElement)view.FindName("VncWebView")).Visibility;
        });

        Assert.Empty(retried);
        Assert.Equal(Visibility.Visible, overlay);
        Assert.Equal(Visibility.Collapsed, viewer);
    }

    /// <summary>Runs an action while the question is open, then answers it.</summary>
    private sealed class DyingKeeper(Action whileAsking) : IVncPasswordKeeper
    {
        public Task<PasswordPromptResult?> AskAsync(CancellationToken cancellationToken)
        {
            whileAsking();
            return Task.FromResult<PasswordPromptResult?>(new PasswordPromptResult("typed", false));
        }

        public Task RememberAsync(string password) => Task.CompletedTask;

        public Task ForgetAsync() => Task.CompletedTask;
    }

    private static void InvokePrivate(object target, string methodName, params object[] args)
        => (target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Method {methodName} not found.")).Invoke(target, args);

    /// <summary>A view as InitializeSessionAsync leaves it, without the WebView2 it starts.</summary>
    private static EmbeddedVncView Build()
    {
        EmbeddedVncView view = new();
        view.PageMessageSink = _ => { };
        SetPrivateField(view, "_session", new VncSessionResult("s1", "127.0.0.1", 5901));
        SetPrivateField(view, "_passwordFlow", new VncPasswordFlow(null, null));
        return view;
    }

    // By name: this project does not reference the WebView2 assembly that declares the kinds.
    private static void FailViewerProcess(EmbeddedVncView view, string kind)
    {
        MethodInfo handler = typeof(EmbeddedVncView).GetMethod(
            "HandleViewerProcessFailed", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("HandleViewerProcessFailed not found.");
        handler.Invoke(view, [Enum.Parse(handler.GetParameters()[0].ParameterType, kind)]);
    }

    private static object? GetPrivateField(object target, string fieldName)
        => (target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Field {fieldName} not found.")).GetValue(target);

    private static void SetPrivateField(object target, string fieldName, object value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Field {fieldName} not found.");
        field.SetValue(target, value);
    }
}
