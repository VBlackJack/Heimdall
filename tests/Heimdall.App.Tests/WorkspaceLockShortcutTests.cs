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

using System.Windows.Input;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// While the workspace is locked no shortcut acts, and the only keys that reach anything are the
/// overlay's own and Alt+F4.
/// </summary>
public sealed class WorkspaceLockShortcutTests
{
    /// <summary>The chords the audit showed acting behind the lock overlay.</summary>
    public static TheoryData<Key, ModifierKeys> ChordsThatActedWhileLocked() => new()
    {
        { Key.M, ModifierKeys.Control | ModifierKeys.Shift },
        { Key.E, ModifierKeys.Control },
        { Key.N, ModifierKeys.Control },
        { Key.W, ModifierKeys.Control },
        { Key.Delete, ModifierKeys.None },
        { Key.K, ModifierKeys.Control },
    };

    [Theory]
    [MemberData(nameof(ChordsThatActedWhileLocked))]
    public void ASuspendedService_DispatchesNoAction_AndActsAgainOnceResumed(Key key, ModifierKeys modifiers)
    {
        bool locked = true;
        int invocations = 0;
        var service = new KeyboardShortcutService { IsSuspended = () => locked };
        service.Register(key, modifiers, () => invocations++);

        Assert.False(service.TryHandle(key, modifiers));
        Assert.Equal(0, invocations);

        locked = false;

        Assert.True(service.TryHandle(key, modifiers));
        Assert.Equal(1, invocations);
    }

    [Fact]
    public void AServiceWithoutASuspension_DispatchesAsBefore()
    {
        int invocations = 0;
        var service = new KeyboardShortcutService();
        service.Register(Key.E, ModifierKeys.Control, () => invocations++);

        Assert.True(service.TryHandle(Key.E, ModifierKeys.Control));
        Assert.Equal(1, invocations);
    }

    [Theory]
    [InlineData(Key.A)]
    [InlineData(Key.Enter)]
    [InlineData(Key.Tab)]
    [InlineData(Key.Back)]
    public void AKeyFromTheOverlay_IsLeftToIt_SoThePasswordCanBeTypedAndSubmitted(Key key)
    {
        Assert.False(MainWindow.ShouldSwallowKeyWhileLocked(key, Key.None, sourceInsideOverlay: true));
    }

    [Theory]
    [InlineData(Key.Delete, Key.None)]
    [InlineData(Key.Apps, Key.None)]
    [InlineData(Key.Enter, Key.None)]
    [InlineData(Key.System, Key.F10)]
    public void AKeyFromBehindTheOverlay_IsTaken(Key key, Key systemKey)
    {
        Assert.True(MainWindow.ShouldSwallowKeyWhileLocked(key, systemKey, sourceInsideOverlay: false));
    }

    [Fact]
    public void AltF4_IsNeverTaken_SoTheApplicationCanStillBeClosedWhileLocked()
    {
        Assert.False(MainWindow.ShouldSwallowKeyWhileLocked(Key.System, Key.F4, sourceInsideOverlay: false));
    }

    [Fact]
    public void WindowPreviewHandlers_AreNotRouted_WhileLocked()
    {
        Assert.False(MainWindow.ShouldRouteWindowPreviewKey(isWorkspaceLocked: true));
        Assert.True(MainWindow.ShouldRouteWindowPreviewKey(isWorkspaceLocked: false));
    }

    [Fact]
    public void F11_AndEscape_DoNotToggleFullscreen_WhileLocked()
    {
        Assert.Equal(
            FullscreenShortcutAction.None,
            MainWindow.ResolveWindowFullscreenShortcut(
                Key.F11,
                ModifierKeys.None,
                isFullscreen: false,
                isWorkspaceLocked: true));
        Assert.Equal(
            FullscreenShortcutAction.None,
            MainWindow.ResolveWindowFullscreenShortcut(
                Key.F11,
                ModifierKeys.None,
                isFullscreen: true,
                isWorkspaceLocked: true));
        Assert.Equal(
            FullscreenShortcutAction.None,
            MainWindow.ResolveWindowFullscreenShortcut(
                Key.Escape,
                ModifierKeys.None,
                isFullscreen: true,
                isWorkspaceLocked: true));

        Assert.Equal(
            FullscreenShortcutAction.EnterFullscreen,
            MainWindow.ResolveWindowFullscreenShortcut(
                Key.F11,
                ModifierKeys.None,
                isFullscreen: false,
                isWorkspaceLocked: false));
        Assert.Equal(
            FullscreenShortcutAction.ExitFullscreen,
            MainWindow.ResolveWindowFullscreenShortcut(
                Key.Escape,
                ModifierKeys.None,
                isFullscreen: true,
                isWorkspaceLocked: false));
    }

    [Theory]
    [InlineData(Key.Escape)]
    [InlineData(Key.F11)]
    public void Escape_AndF11_FromTheOverlay_AreNotSwallowed_SoOverlayControlsKeepThem(Key key)
    {
        Assert.False(MainWindow.ShouldSwallowKeyWhileLocked(key, Key.None, sourceInsideOverlay: true));
    }
}
