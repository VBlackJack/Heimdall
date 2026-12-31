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

using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Heimdall.App.Services;
using Heimdall.App.Theming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// WebView2 wrapper hosting the Milkdown Markdown editor.
/// Provides a C# API for content sync, theme switching, and link interception.
/// Falls back gracefully if WebView2 is unavailable.
/// </summary>
public partial class MilkdownEditorControl : UserControl, IDisposable
{
    private const int FlushTimeoutMilliseconds = 1500;

    internal static readonly TimeSpan FlushTimeout =
        TimeSpan.FromMilliseconds(FlushTimeoutMilliseconds);

    private static readonly WebViewDocumentPolicy EditorDocumentPolicy =
        new("https://appassets.local/index.html");

    private static readonly string EditorHtmlPath = Path.Combine(
        AppContext.BaseDirectory, "Assets", "milkdown", "index.html");

    private readonly IBrowserLauncher _browserLauncher;
    private readonly MilkdownMessageGate _gate = new();
    private HeimdallThemeService? _themeService;
    private bool _initialized;
    private bool _editorReady;
    private bool _disposed;
    private IDisposable? _lockdown;
    private (string Markdown, long Revision)? _pendingContent;
    private bool? _pendingReadOnly;

    /// <summary>Raised when the editor content changes (debounced by JS side).</summary>
    public event Action<string, bool>? ContentChanged;

    /// <summary>Raised when a [[wiki-link]] is clicked.</summary>
    public event Action<string>? LinkClicked;

    /// <summary>
    /// Raised when the editor refused to store an image in the note. Carries the reason
    /// ("size" or "type") and the size limit in bytes.
    /// </summary>
    public event Action<string, long>? ImageRejected;

    /// <summary>Raised when the editor is ready to receive commands.</summary>
    public event Action? EditorReady;

    /// <summary>Returns true if the WebView2 host was created (asset found and runtime present).</summary>
    public bool IsHostInitialized => _initialized;

    /// <summary>Returns true if the Milkdown editor initialized successfully.</summary>
    public bool IsReady => _editorReady;

    /// <summary>Returns true if the Milkdown HTML asset exists. WebView2 availability
    /// is verified at runtime during <see cref="InitializeAsync"/>.</summary>
    public static bool IsAvailable => File.Exists(EditorHtmlPath);

    public MilkdownEditorControl()
        : this(ResolveBrowserLauncher())
    {
    }

    internal MilkdownEditorControl(IBrowserLauncher browserLauncher)
    {
        _browserLauncher = browserLauncher
            ?? throw new ArgumentNullException(nameof(browserLauncher));
        InitializeComponent();
    }

    public async Task InitializeAsync()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        await WaitUntilLoadedAsync().ConfigureAwait(true);

        if (_initialized || _disposed)
        {
            return;
        }

        if (!IsAvailable)
        {
            Core.Logging.FileLogger.Warn(
                "Milkdown editor asset not found");
            LoadingPanel.Visibility = Visibility.Visible;
            return;
        }

        if (!WebView2Helper.IsAvailable)
        {
            Core.Logging.FileLogger.Warn("Milkdown editor unavailable: WebView2 runtime not found");
            LoadingPanel.Visibility = Visibility.Visible;
            return;
        }

        _initialized = true;

        if (_themeService is not null) _themeService.ThemeChanged -= OnThemeChanged;
        _themeService = (Application.Current as App)?.Services?.GetService<HeimdallThemeService>();
        if (_themeService is not null) _themeService.ThemeChanged += OnThemeChanged;

        try
        {
            Core.Logging.FileLogger.Info(
                "Milkdown editor initializing");
            var env = await WebView2Helper.CreateEnvironmentAsync("MilkdownEditor")
                .ConfigureAwait(true);

            await EditorWebView.EnsureCoreWebView2Async(env).ConfigureAwait(true);
            if (_disposed) return;
            Core.Logging.FileLogger.Info("Milkdown WebView2 host initialized");

            var core = EditorWebView.CoreWebView2;
            _lockdown?.Dispose();
            _lockdown = WebView2Lockdown.Apply(core, OnNewWindow);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;

            // Block external navigation
            core.NavigationStarting -= OnNavigationStarting;
            core.NavigationStarting += OnNavigationStarting;
            core.WebMessageReceived -= OnWebMessageReceived;
            core.WebMessageReceived += OnWebMessageReceived;

            // Map the milkdown assets folder as a virtual host
            var assetsFolder = Path.GetDirectoryName(EditorHtmlPath)!;
            core.SetVirtualHostNameToFolderMapping(
                EditorDocumentPolicy.TrustedDocument.Host,
                assetsFolder,
                WebViewAssetAccess.MarkdownEditor);

            Core.Logging.FileLogger.Info(
                "Milkdown virtual host mapped");
            core.Navigate(EditorDocumentPolicy.TrustedDocument.AbsoluteUri);
            Core.Logging.FileLogger.Info("Milkdown navigation started");
        }
        catch (Exception ex)
        {
            _initialized = false;
            Core.Logging.FileLogger.Warn($"Milkdown editor init failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            LoadingPanel.Visibility = Visibility.Visible;
        }
    }

    public void SetContent(string markdown)
    {
        long revision = _gate.NextRevision();
        if (!CanPostMessages())
        {
            _pendingContent = (markdown, revision);
            return;
        }

        _pendingContent = null;
        PostSetContent(markdown, revision);
    }

    private void PostSetContent(string markdown, long revision) =>
        PostMessage("set-content", new { markdown, revision });

    public async Task FlushPendingChangesAsync()
    {
        if (!CanPostMessages())
        {
            return;
        }

        (long requestId, Task<bool> answered) = _gate.BeginFlush();
        PostMessage("flush", new { requestId });
        try
        {
            await answered.WaitAsync(FlushTimeout).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            _gate.Abandon(requestId);
        }
    }

    public void SetTheme(string theme)
    {
        if (CanPostMessages())
        {
            PostMessage("set-theme", theme);
        }
    }

    public void SetReadOnly(bool readOnly)
    {
        if (!CanPostMessages())
        {
            _pendingReadOnly = readOnly;
            return;
        }

        _pendingReadOnly = null;
        PostMessage("set-readonly", readOnly);
    }

    public void FocusEditor()
    {
        if (CanPostMessages())
        {
            PostMessage("focus");
        }
    }

    public void InsertText(string text)
    {
        if (CanPostMessages())
        {
            PostMessage("insert", text);
        }
    }

    public void SetContextMenuLabels(Dictionary<string, string> labels)
    {
        if (CanPostMessages())
        {
            PostMessage("set-menu-labels", labels);
        }
    }

    private void PostMessage(string type, object? payload = null)
    {
        if (_disposed
            || !CanPostMessages()
            || EditorWebView.CoreWebView2 is not { } core)
        {
            return;
        }

        var msg = payload is not null
            ? JsonSerializer.Serialize(new { type, payload })
            : JsonSerializer.Serialize(new { type });

        core.PostWebMessageAsJson(msg);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        var decision = EditorDocumentPolicy.GetNavigationDecision(
            args.Uri,
            args.IsUserInitiated);

        if (decision == WebViewNavigationDecision.Allow)
        {
            _editorReady = false;
            _gate.AbandonAll();
            return;
        }

        args.Cancel = true;

        if (decision == WebViewNavigationDecision.CancelAndOpenExternally)
        {
            _ = TryOpenExternalLink(args.Uri, _browserLauncher);
        }
    }

    private void OnNewWindow(CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (args.IsUserInitiated)
        {
            _ = TryOpenExternalLink(args.Uri, _browserLauncher);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var activeDocument = EditorWebView.CoreWebView2?.Source;
        if (!EditorDocumentPolicy.ShouldAcceptMessage(e.Source, activeDocument))
        {
            Core.Logging.FileLogger.Debug(
                "Milkdown ignored a WebMessage from an untrusted document.");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            var type = typeProp.GetString();
            switch (type)
            {
                case "ready":
                    _editorReady = true;
                    LoadingPanel.Visibility = Visibility.Collapsed;

                    ApplyCurrentTheme();

                    if (_pendingReadOnly is { } readOnly)
                    {
                        SetReadOnly(readOnly);
                        _pendingReadOnly = null;
                    }

                    if (_pendingContent is { } pending)
                    {
                        _pendingContent = null;
                        PostSetContent(pending.Markdown, pending.Revision);
                    }

                    EditorReady?.Invoke();
                    break;

                case "change":
                    if (root.TryGetProperty("payload", out var payload))
                    {
                        long? revision = TryReadInt64(payload, "revision");
                        long? requestId = TryReadInt64(payload, "requestId");
                        if (_gate.IsCurrent(revision))
                        {
                            var markdown = payload.TryGetProperty("markdown", out var md)
                                ? md.GetString() ?? ""
                                : "";
                            var dirty = payload.TryGetProperty("dirty", out var d) && d.GetBoolean();
                            ContentChanged?.Invoke(markdown, dirty);
                        }

                        _gate.CompleteFlush(requestId);
                    }
                    break;

                case "image-rejected":
                    if (root.TryGetProperty("payload", out var refusal)
                        && refusal.TryGetProperty("reason", out var reason)
                        && TryReadInt64(refusal, "limitBytes") is { } limitBytes)
                    {
                        ImageRejected?.Invoke(reason.GetString() ?? string.Empty, limitBytes);
                    }
                    break;

                case "open-link":
                    if (root.TryGetProperty("payload", out var linkPayload))
                    {
                        var noteRef = linkPayload.GetString();
                        if (!string.IsNullOrWhiteSpace(noteRef))
                        {
                            if (!TryOpenExternalLink(noteRef, _browserLauncher))
                            {
                                LinkClicked?.Invoke(noteRef);
                            }
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"Milkdown message parse error: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    internal static string TrustedEditorOrigin => EditorDocumentPolicy.TrustedOrigin;

    internal static string TrustedEditorDocument =>
        EditorDocumentPolicy.TrustedDocument.AbsoluteUri;

    internal static WebViewNavigationDecision GetNavigationDecision(
        string? target,
        bool isUserInitiated)
    {
        return EditorDocumentPolicy.GetNavigationDecision(target, isUserInitiated);
    }

    internal static bool ShouldAcceptWebMessage(string? source, string? activeDocument)
    {
        return EditorDocumentPolicy.ShouldAcceptMessage(source, activeDocument);
    }

    internal static bool TryOpenExternalLink(
        string? target,
        IBrowserLauncher browserLauncher)
    {
        return EditorDocumentPolicy.TryOpenExternalHttpLink(target, browserLauncher);
    }

    private static long? TryReadInt64(JsonElement payload, string propertyName)
    {
        return payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long parsed)
                ? parsed
                : null;
    }

    private bool CanPostMessages()
    {
        return !_disposed
            && EditorDocumentPolicy.CanExchangeMessages(
                _editorReady,
                EditorWebView.CoreWebView2?.Source);
    }

    private static IBrowserLauncher ResolveBrowserLauncher()
    {
        return (Application.Current as App)?
            .Services?
            .GetService<IBrowserLauncher>()
            ?? new BrowserLauncher();
    }

    private Task WaitUntilLoadedAsync()
    {
        if (IsLoaded)
        {
            return Task.CompletedTask;
        }

        // A Collapsed control never receives the Loaded event.
        // When the caller has already set us to Hidden/Visible,
        // yield once to let the layout pass complete, then proceed.
        return Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded).Task;
    }

    private void OnThemeChanged(string _)
    {
        if (_disposed || !_editorReady)
        {
            return;
        }

        ApplyCurrentTheme();
    }

    /// <summary>
    /// Gives the editor the light or dark look of the current Heimdall theme. One decision for
    /// the first paint and for a theme changed while the editor is open.
    /// </summary>
    private void ApplyCurrentTheme()
    {
        SetTheme(ThemeLuminance.IsCurrentThemeDark() ? "dark" : "light");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _editorReady = false;
        _gate.AbandonAll();

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService = null;
        }

        _lockdown?.Dispose();
        _lockdown = null;

        if (EditorWebView.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.WebMessageReceived -= OnWebMessageReceived;
        }

        try
        {
            EditorWebView.Dispose();
        }
        catch
        {
            // WebView2 may already be disposed
        }

        GC.SuppressFinalize(this);
    }
}
