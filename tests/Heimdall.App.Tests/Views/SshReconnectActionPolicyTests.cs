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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views;

namespace Heimdall.App.Tests.Views;

/// <summary>
/// The SSH session header offers Reconnect only while the reconnect overlay is not offering it
/// too: both carry the access key R, and shown together they split the accelerator.
/// </summary>
public sealed class SshReconnectActionPolicyTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void TheHeaderButton_FollowsTheSessionEndAndTheOverlay(
        bool isDisconnected,
        bool overlayShown,
        bool expected)
        => Assert.Equal(expected, SshReconnectActionPolicy.IsHeaderReconnectVisible(isDisconnected, overlayShown));

    [Fact]
    public void ShowingOrHidingAnOverlay_ReevaluatesTheHeaderButton()
    {
        string logic = ViewSource.HandlerBody(
            Logic("EmbeddedSshView.Reconnect.cs"),
            "private void SetOverlayVisibility(");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logic, "UpdateHeaderReconnectVisibility();"),
            "SetOverlayVisibility does not re-evaluate the header Reconnect button.");
    }

    [Fact]
    public void TheHeaderButton_IsDecidedByTheReconnectOverlayAlone()
    {
        string logic = ViewSource.HandlerBody(
            Logic("EmbeddedSshView.Reconnect.cs"),
            "private void UpdateHeaderReconnectVisibility(");

        // The countdown and connecting overlays carry no Reconnect button of their own.
        string flat = Regex.Replace(logic, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(5));
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                flat,
                "ReconnectButton.Visibility = SshReconnectActionPolicy.IsHeaderReconnectVisible( "
                    + "_headerDisconnected, ReconnectOverlay.Visibility == Visibility.Visible) "
                    + "? Visibility.Visible : Visibility.Collapsed;"),
            "The header button is not decided by the reconnect overlay alone.");
        Assert.DoesNotContain("AutoReconnectOverlay", logic, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectingOverlay", logic, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStatusUpdate_RecordsTheEndedStateAndLeavesTheButtonToThePolicy()
    {
        string logic = ViewSource.HandlerBody(
            Logic("EmbeddedSshView.LocalizationAndStatus.cs"),
            "private void UpdateStatus(");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logic, "_headerDisconnected = isDisconnected;"),
            "UpdateStatus does not record whether the session ended.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logic, "UpdateHeaderReconnectVisibility();"),
            "UpdateStatus does not re-evaluate the header Reconnect button.");
        Assert.DoesNotContain("ReconnectButton.Visibility", logic, StringComparison.Ordinal);
    }

    private static string Logic(string file) => ViewSource.WithoutCommentsAndLiterals(
        File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", file)));
}
