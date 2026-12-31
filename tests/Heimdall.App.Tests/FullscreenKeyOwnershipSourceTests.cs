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

namespace Heimdall.App.Tests;

/// <summary>
/// The full screen keys belong to the main window: in a dialog, a detached session window or the
/// command palette, Escape and F11 are left to the window that has them.
/// </summary>
/// <remarks>
/// The handlers live in the main window, which no test can build, so the statements are read.
/// </remarks>
public sealed class FullscreenKeyOwnershipSourceTests
{
    [Theory]
    [InlineData(
        "private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)",
        "if (action == FullscreenShortcutAction.None || !MainWindowOwnsFullscreenKeys())")]
    [InlineData(
        "private bool OnLowLevelKeyboardHookKeyDown(Key key, ModifierKeys modifiers)",
        "if (!MainWindowOwnsFullscreenKeys())")]
    public void AHook_RoutesFullscreenKeys_OnlyWhenTheMainWindowOwnsThem(string signature, string condition)
    {
        Assert.True(ViewSource.IsStatementOfTheMethodBody(Body(signature), condition));
    }

    [Theory]
    [InlineData(
        "private bool MainWindowOwnsFullscreenKeys()",
        "private bool MainWindowOwnsFullscreenKeys() => IsActive && !IsCommandPaletteOpen();")]
    [InlineData(
        "private bool IsCommandPaletteOpen()",
        "private bool IsCommandPaletteOpen() => GetMainVm()?.CommandPalette.IsOpen == true;")]
    public void Ownership_NeedsTheActiveMainWindow_AndAClosedPalette(string signature, string declaration)
    {
        Assert.Equal(declaration, Body(signature).Trim());
    }

    [Fact]
    public void ThePreviewHandler_LeavesKeysToTheOpenPalette_BeforeResolvingFullscreen()
    {
        const string PaletteTest = "if (IsCommandPaletteOpen())";
        const string Resolve =
            "var action = ResolveWindowFullscreenShortcut(e.Key, modifiers, _uiState.IsFullscreen, locked);";
        string body = Body("private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(body, PaletteTest));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(body, Resolve));
        Assert.True(
            body.IndexOf(PaletteTest, StringComparison.Ordinal) < body.IndexOf(Resolve, StringComparison.Ordinal),
            "The palette is looked at after the full screen keys are resolved.");
    }

    [Theory]
    [InlineData(
        "_keyboardShortcutService.Register( Key.F11, ModifierKeys.None, ToggleFullscreen, "
            + "canExecute: () => Keyboard.Modifiers == ModifierKeys.None && !IsCommandPaletteOpen());")]
    [InlineData(
        "_keyboardShortcutService.Register(Key.Escape, ModifierKeys.None, ToggleFullscreen, "
            + "canExecute: () => _uiState.IsFullscreen && Keyboard.Modifiers == ModifierKeys.None "
            + "&& !IsCommandPaletteOpen());")]
    public void TheShortcutService_LeavesFullscreenKeys_ToTheOpenPalette(string registration)
    {
        // The palette's keys bubble to the main window's KeyDown, which the service reads.
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.xaml.cs"));
        string body = Regex.Replace(
            ViewSource.HandlerBody(
                ViewSource.WithoutCommentsAndLiterals(source),
                "private void RegisterKeyboardShortcuts()"),
            @"\s+",
            " ");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(body, registration));
    }

    private static string Body(string signature)
    {
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "MainWindow.WindowUI.cs"));
        return ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(source), signature);
    }
}
