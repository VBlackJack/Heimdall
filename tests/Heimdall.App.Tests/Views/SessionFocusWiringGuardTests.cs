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

using System;
using System.IO;
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests.Views;

/// <summary>
/// Source guards for the call sites that give a session surface or overlay the keyboard focus:
/// each must ask, before anything is hidden, whether the user is typing somewhere else.
/// </summary>
public sealed class SessionFocusWiringGuardTests
{
    private const string Guard = "if (keyboardElsewhere)";

    [Fact]
    public void TheRdpReconnectOverlay_ReadsTheFocusBeforeHidingTheHost_AndStandsAside()
    {
        const string Sample = "bool keyboardElsewhere = SessionFocusPolicy.IsKeyboardElsewhere(this, RdpHostHandle());";
        const string Hide = "FormsHost.Visibility = System.Windows.Visibility.Collapsed;";
        string method = Method("EmbeddedRdpView.xaml.cs", "private void ShowReconnectOverlay()");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(method, Sample));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(method, Hide));
        AssertOrder(method, Sample, Hide);
        AssertStandsAside(ViewSource.HandlerBody(method, "Dispatcher.BeginInvoke("), "_ = target.Focus();");
    }

    [Theory]
    [InlineData("private void ShowReconnectOverlay()", "ReconnectOverlay.Focus();")]
    [InlineData("private void StartAutoReconnectCountdown(", "AutoReconnectOverlay.Focus();")]
    public void TheSshOverlays_ReadTheFocusBeforeHidingTheTerminal_AndStandAside(
        string signature,
        string focus)
    {
        const string Sample =
            "bool keyboardElsewhere = SessionFocusPolicy.IsKeyboardElsewhere(this, TerminalWebView.Handle);";
        string method = Method("EmbeddedSshView.Reconnect.cs", signature);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(method, Sample));

        // No overlay change, which is what hides the terminal, comes before the reading.
        string before = method.Split(Sample, 2)[0];
        Assert.DoesNotContain("Overlay(", before.Replace(signature, string.Empty), StringComparison.Ordinal);
        Assert.DoesNotContain("SetOverlayVisibility(", before, StringComparison.Ordinal);
        AssertStandsAside(ViewSource.HandlerBody(method, "BeginInvokeIfAvailable( () =>"), focus);
    }

    [Fact]
    public void TheVncReconnectOverlay_ReadsTheFocusBeforeHidingTheViewer_AndStandsAside()
    {
        const string Sample = "keyboardElsewhere = SessionFocusPolicy.IsKeyboardElsewhere(this, VncWebView.Handle);";
        const string Hide = "VncWebView.Visibility = Visibility.Collapsed;";
        string method = Method("EmbeddedVncView.xaml.cs", "public void ShowReconnectOverlay(string? message = null)");
        string onUiThread = ViewSource.HandlerBody(method, "Dispatcher.Invoke(");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(onUiThread, Sample));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(onUiThread, Hide));
        AssertOrder(onUiThread, Sample, Hide);
        AssertStandsAside(ViewSource.HandlerBody(method, "Dispatcher.BeginInvoke("), "ReconnectOverlay.Focus();");
    }

    [Fact]
    public void TheSshTabSwitchFocus_AlsoAsksWhetherTheUserIsElsewhere()
    {
        string method = Method("EmbeddedSshView.xaml.cs", "private void OnVisibilityChanged(");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            ViewSource.HandlerBody(method, "BeginInvokeIfAvailable(() =>"),
            "bool focusIsElsewhere = (currentFocus is not null "
                + "&& currentFocus is not System.Windows.Window && !IsKeyboardFocusWithin) "
                + "|| SessionFocusPolicy.IsKeyboardElsewhere(this, TerminalWebView.Handle);"));
    }

    [Fact]
    public void TheSshFirstFocus_AsksWhetherTheUserIsElsewhere_AfterAnAutomaticReconnect()
    {
        string method = Method("EmbeddedSshView.WebViewMessaging.cs", "private void ApplyInitialTerminalFocus()");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            ViewSource.HandlerBody(method, "if (_terminalReady)"),
            "bool focusIsElsewhere = (currentFocus is not null "
                + "&& currentFocus is not System.Windows.Window && !IsKeyboardFocusWithin) "
                + "|| (_createdByAutoReconnect "
                + "&& SessionFocusPolicy.IsKeyboardElsewhere(this, TerminalWebView.Handle));"));
    }

    [Fact]
    public void OnlyTheAutomaticRdpReconnect_YieldsTheSurfaceFocus()
    {
        string automatic = Method("EmbeddedRdpView.xaml.cs", "private void OnRdpAutoReconnected()");
        string all = Logic("EmbeddedRdpView.xaml.cs");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            ViewSource.HandlerBody(automatic, "Dispatcher.Invoke("),
            "_ = Dispatcher.BeginInvoke( DispatcherPriority.Input, "
                + "new Action(() => FocusRdpSurfaceIfAppropriate(yieldToOtherPane: true)));"));
        Assert.Equal(2, all.Split("yieldToOtherPane: true").Length);
    }

    private static void AssertStandsAside(string deferred, string focus)
    {
        Assert.True(ViewSource.IsStatementOfTheMethodBody(deferred, Guard));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(ViewSource.HandlerBody(deferred, Guard), "return;"));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(deferred, focus));
        AssertOrder(deferred, Guard, focus);
    }

    private static void AssertOrder(string method, string first, string second)
        => Assert.True(
            method.IndexOf(first, StringComparison.Ordinal) < method.IndexOf(second, StringComparison.Ordinal),
            $"'{first}' does not come before '{second}'.");

    // One space for any run of white space, so a statement reads the same however it is wrapped.
    private static string Method(string file, string signature)
        => Regex.Replace(ViewSource.HandlerBody(Logic(file), signature), @"\s+", " ");

    private static string Logic(string file)
        => ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", file)));
}
