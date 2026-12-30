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

using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.Theming;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.Core.Configuration;
using ThemeForge.Theme;
using Color = System.Windows.Media.Color;

namespace Heimdall.App.UiTests;

/// <summary>
/// What a settings write does to the theme: nothing when the theme and the tint are unchanged,
/// and on a real change every brush already in use ends on the new colours.
/// </summary>
/// <remarks>
/// The shared application is restored after each test: its dictionaries are what the other
/// tests of the collection resolve against.
/// </remarks>
[Collection(DesktopUiCollection.Name)]
public sealed class HeimdallThemeServiceRefreshTests
{
    private const string FirstTheme = ThemeNames.Drakul;
    private const string SecondTheme = ThemeNames.Parchment;
    private const double OffscreenPosition = -10_000;

    private static readonly string Untinted = nameof(AccentTint.Default);
    private static readonly string Tinted = nameof(AccentTint.Green);
    private static readonly Color Sentinel = Color.FromRgb(1, 2, 3);

    private static readonly (string Brush, string ColourKey)[] AccentBrushes =
    [
        ("AccentTextBrush", "AccentTextColor"),
        ("AccentBorderBrush", ThemeTextColours.AccentBorderKey),
        ("TreeRowSelectedBrush", ThemeTextColours.ActiveAccentKey),
        ("AccentHoverFillBrush", ThemeTextColours.AccentHoverFillKey),
    ];

    [Fact]
    public Task ReapplyingTheSameThemeAndTintWritesNothing() => OnThemedApplication((app, service, _) =>
    {
        service.ApplyTheme(FirstTheme);
        service.ApplyAccentTint(Untinted);
        app.Resources["ErrorTextColor"] = Sentinel;
        ResourceDictionary bridge = Bridge(app);

        service.ApplyTheme(FirstTheme);
        service.ApplyAccentTint(Untinted);

        Assert.Equal(Sentinel, app.Resources["ErrorTextColor"]);
        Assert.Same(bridge, Bridge(app));
    });

    [Fact]
    public Task AThemeChangeDerivesTheAccentFromTheNewTheme() => OnThemedApplication((app, service, brushes) =>
    {
        ResourceDictionary before = Expected(FirstTheme);
        ResourceDictionary after = Expected(SecondTheme);
        Assert.NotEqual(before[ThemeTextColours.ActiveAccentKey], after[ThemeTextColours.ActiveAccentKey]);

        service.ApplyTheme(FirstTheme);
        service.ApplyTheme(SecondTheme);

        Assert.Equal(
            Palette(SecondTheme)[ThemeTextColours.AccentKey],
            app.Resources[ThemeTextColours.ActiveAccentKey]);
        AssertPainted(after, brushes);
    });

    [Fact]
    public Task AnAccentTintChangeReachesTheBrushesInUse() => OnThemedApplication((app, service, brushes) =>
    {
        ResourceDictionary untinted = Expected(FirstTheme);
        service.ApplyTheme(FirstTheme);

        service.ApplyAccentTint(Tinted);

        // The tint's own shades, as ThemeForge merged them.
        ResourceDictionary tinted = Expected(FirstTheme, key => key is "AccentBrush" or "AccentHoverBrush" or "AccentPressedBrush"
            ? app.TryFindResource(key)
            : null);
        Assert.NotEqual(untinted[ThemeTextColours.ActiveAccentKey], tinted[ThemeTextColours.ActiveAccentKey]);
        AssertPainted(tinted, brushes);

        service.ApplyAccentTint(Untinted);

        AssertPainted(untinted, brushes);
    });

    [Fact]
    public Task AThemeChangedSubscriberReadsTheNewThemesBrushes() => OnThemedApplication((app, service, _) =>
    {
        object expected = Expected(SecondTheme)["ErrorTextColor"];
        Assert.NotEqual(Expected(FirstTheme)["ErrorTextColor"], expected);
        service.ApplyTheme(FirstTheme);
        ResourceDictionary previousBridge = Bridge(app);
        Color? seen = null;
        ResourceDictionary? seenBridge = null;
        service.ThemeChanged += _ =>
        {
            seen = ((SolidColorBrush)app.FindResource("ErrorTextBrush")).Color;
            seenBridge = Bridge(app);
        };

        service.ApplyTheme(SecondTheme);

        // Whether a brush in use follows its colour key depends on what consumed it first, so the
        // order is pinned as well: the bridge is already replaced when the subscriber runs.
        Assert.NotSame(previousBridge, seenBridge);
        Assert.Equal(expected, seen);
    });

    private static void AssertPainted(ResourceDictionary expected, IReadOnlyDictionary<string, Border> brushes)
    {
        List<string> stale = [];
        foreach ((string brush, string colourKey) in AccentBrushes)
        {
            Color painted = Assert.IsType<SolidColorBrush>(brushes[brush].Background).Color;
            if (!Equals(expected[colourKey], painted))
            {
                stale.Add($"{brush}: expected {expected[colourKey]}, painted {painted}");
            }
        }

        Assert.True(stale.Count == 0, string.Join(Environment.NewLine, stale));
    }

    private static ResourceDictionary Palette(string theme) =>
        Assert.IsType<ResourceDictionary>(Application.LoadComponent(
            new Uri($"/ThemeForge.Theme;component/Themes/{theme}.xaml", UriKind.Relative)));

    /// <summary>The derived colours of a theme, computed without the service.</summary>
    private static ResourceDictionary Expected(string theme, Func<string, object?>? tint = null)
    {
        ResourceDictionary palette = Palette(theme);
        ResourceDictionary derived = new();
        ThemeTextColours.Apply(
            derived,
            key => tint?.Invoke(key) ?? (palette.Contains(key) && !key.EndsWith("Brush", StringComparison.Ordinal) ? palette[key] : null));
        return derived;
    }

    private static ResourceDictionary Bridge(Application app) =>
        Assert.Single(
            app.Resources.MergedDictionaries,
            dictionary => dictionary.Source?.OriginalString.EndsWith("HeimdallThemeBridge.xaml", StringComparison.Ordinal) == true);

    private static Task OnThemedApplication(
        Action<Application, HeimdallThemeService, IReadOnlyDictionary<string, Border>> test) =>
        WpfTestHost.Dispatcher.InvokeAsync(() =>
        {
            Application app = Application.Current;
            ResourceDictionary[] merged = [.. app.Resources.MergedDictionaries];
            DictionaryEntry[] entries = [.. app.Resources.Keys.Cast<object>().Select(key => new DictionaryEntry(key, app.Resources[key]))];
            Window? window = null;
            try
            {
                Dictionary<string, Border> brushes = AccentBrushes
                    .Select(pair => pair.Brush)
                    // In the application these are always in use, and it is a brush in use that
                    // goes stale: unused, it would take the current colour when first asked for.
                    .Concat(["AccentBrush", "AccentHoverBrush", "AccentPressedBrush", "ErrorTextBrush"])
                    .ToDictionary(key => key, key =>
                    {
                        Border border = new() { Width = 10, Height = 10 };
                        border.SetResourceReference(Border.BackgroundProperty, key);
                        return border;
                    });
                StackPanel panel = new();
                foreach (Border border in brushes.Values)
                {
                    panel.Children.Add(border);
                }

                window = new Window
                {
                    Content = panel,
                    Width = 100,
                    Height = 100,
                    Left = OffscreenPosition,
                    Top = OffscreenPosition,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                window.Show();

                test(app, new HeimdallThemeService(new UnwrittenConfigManager()), brushes);
            }
            finally
            {
                window?.Close();
                Restore(app.Resources, merged, entries);
            }
        }).Task;

    private static void Restore(ResourceDictionary resources, ResourceDictionary[] merged, DictionaryEntry[] entries)
    {
        resources.MergedDictionaries.Clear();
        foreach (ResourceDictionary dictionary in merged)
        {
            resources.MergedDictionaries.Add(dictionary);
        }

        HashSet<object> kept = [.. entries.Select(entry => entry.Key)];
        foreach (object key in resources.Keys.Cast<object>().Where(key => !kept.Contains(key)).ToArray())
        {
            resources.Remove(key);
        }

        foreach (DictionaryEntry entry in entries)
        {
            if (!Equals(resources[entry.Key], entry.Value))
            {
                resources[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>
    /// The ids used here are canonical, so the service has nothing to persist: any call is a fault.
    /// </summary>
    private sealed class UnwrittenConfigManager : IConfigManager
    {
        public string ConfigPath => throw new NotSupportedException();

        public string SettingsPath => throw new NotSupportedException();

        public string ServersPath => throw new NotSupportedException();

        public event Action<AppSettings>? SettingsChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync() => throw new NotSupportedException();

        public Task<AppSettings> LoadSettingsAsync() => throw new NotSupportedException();

        public Task SaveSettingsAsync(AppSettings settings) => throw new NotSupportedException();

        public Task<bool> MergeHostKeyAsync(string hostPortKey, string fingerprint) => throw new NotSupportedException();

        public Task<int> MergeTrustedHostKeysAsync(IEnumerable<KeyValuePair<string, string>> entries) =>
            throw new NotSupportedException();

        public Task MergeSettingAsync(Action<AppSettings> mutate) => throw new NotSupportedException();

        public Task<List<ServerProfileDto>> LoadServersAsync() => throw new NotSupportedException();

        public Task<TResult> MutateServersAsync<TResult>(Func<List<ServerProfileDto>, TResult> mutate) =>
            throw new NotSupportedException();

        public Task SaveServersAsync(List<ServerProfileDto> servers) => throw new NotSupportedException();
    }
}
