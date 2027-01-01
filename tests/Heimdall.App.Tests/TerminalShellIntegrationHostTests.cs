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
using System.Text;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// What the SSH view does with the shell-integration messages of its page: everything in them comes
/// from the remote side.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class TerminalShellIntegrationHostTests
{
    private const string PriorDirectory = "/srv/prior";

    [Theory]
    [InlineData("/tmp/a\nb")]
    [InlineData("/tmp/a\0b")]
    [InlineData("/tmp/../etc")]
    [InlineData("/tmp\\x")]
    [InlineData("tmp/x")]
    [InlineData("-rf")]
    [InlineData(" /tmp")]
    [InlineData("/tmp ")]
    [InlineData("")]
    public void AnUnusableDirectory_ClearsTheKnownOne_AndRaisesNothing(string reported)
        => AssertDirectoryRefused(reported);

    [Fact]
    public void AnOverLongDirectory_ClearsTheKnownOne_AndRaisesNothing()
        => AssertDirectoryRefused("/" + new string('a', 4096));

    [Fact]
    public void AUsableDirectory_IsKeptAndRaised()
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            List<string> raised = [];
            view.CurrentDirectoryChanged += raised.Add;

            EmbeddedViewTestHost.Invoke(view, "ApplyReportedDirectory", Encode("/var/my logs"));

            Assert.Equal("/var/my logs", view.LastKnownRemoteDirectory);
            Assert.Equal(["/var/my logs"], raised);
        });
    }

    [Theory]
    [InlineData("Disconnected", "before")]
    [InlineData("Connected", "Osc133CmdDoneSuccess")]
    public void ACommandReport_IsShownOnlyOnAConnectedSession(string status, string expected)
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            SessionTabViewModel tab = new() { RootContent = new SessionPaneModel { PaneId = "p" } };
            tab.Status = status;
            EmbeddedViewTestHost.Set(view, "_sessionTab", tab);
            TextBlock statusText = Assert.IsType<TextBlock>(view.FindName("StatusTextBlock"));
            statusText.Text = "before";

            EmbeddedViewTestHost.Invoke(view, "ShowCommandDone", 0, 12_000L);

            Assert.Equal(expected, statusText.Text);
        });
    }

    [Fact]
    public void ACutOutput_LosesItsPartialFirstLine()
    {
        Assert.Equal("next", EmbeddedSshView.PrepareLastCommandOutput("word=tail-of-a-secret\nnext", truncated: true));
        Assert.Equal("a\nb", EmbeddedSshView.PrepareLastCommandOutput("a\nb", truncated: false));
    }

    [Fact]
    public void ACutOutputOfOneLine_IsReportedAsNoOutput()
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            Task shown = Assert.IsAssignableFrom<Task>(
                EmbeddedViewTestHost.Invoke(view, "OpenMaskedCopyForLastCommandAsync", "tail-of-a-secret", true));

            Assert.True(shown.IsCompletedSuccessfully);
            Assert.Equal("Osc133NoLastCommand", Assert.IsType<TextBlock>(view.FindName("StatusTextBlock")).Text);
        });
    }

    [Fact]
    public void TheClipboardSequence_ObeysTheLiveOption()
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            List<string> written = [];
            bool allowed = true;
            TimeProviderStub clock = new();
            EmbeddedViewTestHost.Set(view, "_osc52Writer", new Osc52ClipboardWriter(() => true, written.Add, clock));

            // No provider: refused.
            EmbeddedViewTestHost.Invoke(view, "HandleOsc52Write", Encode("none"));

            view.Osc52ClipboardAllowedProvider = () => allowed;
            EmbeddedViewTestHost.Invoke(view, "HandleOsc52Write", Encode("on"));
            allowed = false;
            clock.Advance(TimeSpan.FromMinutes(1));
            EmbeddedViewTestHost.Invoke(view, "HandleOsc52Write", Encode("off"));

            Assert.Equal(["on"], written);
        });
    }

    [Fact]
    public void TheManager_HandsAViewTheCurrentClipboardOption()
    {
        string root = Path.Combine(Path.GetTempPath(), $"heimdall-osc52-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            EmbeddedViewTestHost.Run<Grid>(_ =>
            {
                ConfigManager configManager = new(root);
                Save(configManager, allowed: true);
                EmbeddedSessionManager manager = new(
                    new LocalizationManager(), null!, null!, null!, null!, null!, null!, null!, null!,
                    configManager, AlwaysAvailableToolAvailability.Instance);
                SessionTabViewModel tab = new() { RootContent = new SessionPaneModel { PaneId = "p" } };

                EmbeddedSshView view = manager.CreateConnectingSshHostControl(
                    tab, "box", new ServerProfileDto(), configManager.CurrentSettings);
                try
                {
                    Assert.NotNull(view.Osc52ClipboardAllowedProvider);
                    Assert.True(view.Osc52ClipboardAllowedProvider());
                    Save(configManager, allowed: false);
                    Assert.False(view.Osc52ClipboardAllowedProvider());
                }
                finally
                {
                    view.Dispose();
                }
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheDropConfirmation_ShowsHiddenCharactersOfTheTarget()
    {
        string label = SessionCoordinator.DescribeDropTarget("/srv/a\u202Ecod.exe");

        Assert.DoesNotContain('\u202E', label);
        Assert.Contains("202E", label, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("~", SessionCoordinator.DescribeDropTarget("."));
        Assert.Equal("/srv/www", SessionCoordinator.DescribeDropTarget("/srv/www"));
    }

    private static void Save(ConfigManager configManager, bool allowed)
        => Task.Run(() => configManager.SaveSettingsAsync(new AppSettings { TerminalAllowOsc52Clipboard = allowed }))
            .GetAwaiter()
            .GetResult();

    private static void AssertDirectoryRefused(string reported)
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            List<string> raised = [];
            EmbeddedViewTestHost.Set(view, "_lastKnownCwd", PriorDirectory);
            view.CurrentDirectoryChanged += raised.Add;

            EmbeddedViewTestHost.Invoke(view, "ApplyReportedDirectory", Encode(reported));

            Assert.Null(view.LastKnownRemoteDirectory);
            Assert.Empty(raised);
        });
    }

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}
