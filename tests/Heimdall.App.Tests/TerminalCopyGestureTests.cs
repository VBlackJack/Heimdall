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
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// Terminal copy gestures behind the "copy on select" setting: with it off, selecting copies
/// nothing and an explicit gesture (right-click, Ctrl+C) copies a visible selection; with it on,
/// the page behaves as it always did.
/// </summary>
/// <remarks>
/// Read from the shipped page because the script runs in WebView2, not in a test host. The
/// assertions are line-based on purpose: a statement that has been commented out still contains
/// the text, and a comment must not make these pass.
/// </remarks>
public sealed class TerminalCopyGestureTests
{
    // The inlined vendored xterm.js legitimately contains "{{" in its own template strings, so
    // the unreplaced-token check is on the page's token shape, not on the bare pair.
    private const string UnreplacedTokenPattern = @"\{\{[A-Z0-9_]+\}\}";
    private const string PostCopyFailedStatement =
        "PlayerWebView.CoreWebView2.PostWebMessageAsString(EmbeddedSshView.MsgClipboardCopyFailed);";
    private const string PlaceholderLine = "var copyOnSelect = /*{{TERMINAL_COPY_ON_SELECT}}*/;";
    private const string SelectionAnchor = "term.onSelectionChange(function ()";
    private const string KeyHandlerAnchor = "term.attachCustomKeyEventHandler(function (event)";
    private const string ContextMenuAnchor = "terminalElement.addEventListener('contextmenu', function (event)";
    private const string CopyHelperAnchor = "function copyUserSelection()";
    private const string ConfirmationAnchor = "function showCopyConfirmation()";
    private const string ControlCAnchor =
        "if (event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey && event.keyCode === copyKeyCode)";
    private const string ControlShiftCAnchor = "if (event.ctrlKey && event.shiftKey && event.code === 'KeyC')";
    private const string CopiedMessageAnchor = "if (message.indexOf('clipboard-copied:') === 0)";
    private const string ClipboardWriteLine = "postMessage('clipboard-write:' + stringToBase64(selection));";
    private const string ClipboardReadLine = "postMessage('clipboard-read:');";
    private const string CopyUserSelectionCall = "if (copyUserSelection()) {";

    [Fact]
    public void ThePageCarriesTheCopyOnSelectPlaceholderExactlyOnce()
    {
        string[] lines = ExecutableLines(TerminalAssetsLoader.TerminalHtml);

        Assert.Single(lines, line => line == PlaceholderLine);
        Assert.Single(lines, line => line.Contains("{{TERMINAL_COPY_ON_SELECT}}", StringComparison.Ordinal));
    }

    [Fact]
    public void SelectionAutoCopyIsGatedOnCopyOnSelect()
    {
        string[] lines = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, SelectionAnchor));

        int suppressed = Array.FindIndex(lines, line => line == "if (suppressSelectionCopy) {");
        int tracked = Array.FindIndex(lines, line => line == "userSelectionActive = term.hasSelection();");
        int gate = Array.FindIndex(lines, line => line == "if (!copyOnSelect) {");
        int reset = Array.FindIndex(lines, line => line == "copyConfirmationExpectedAt = 0;");
        int write = Array.FindIndex(lines, line => line == ClipboardWriteLine);

        Assert.True(suppressed >= 0, "The search-match suppression is gone.");

        // A search match replaces the selection without a clear event, so the suppressed branch
        // itself must drop the user-selection flag before it returns.
        Assert.Equal("userSelectionActive = false;", lines[suppressed + 1]);
        Assert.Equal("return;", lines[suppressed + 2]);
        Assert.Equal("}", lines[suppressed + 3]);

        Assert.True(tracked > suppressed + 3, "The user-selection tracking must follow the suppressed branch.");
        Assert.True(gate > tracked, "The copy-on-select gate must follow the selection tracking.");
        Assert.Equal("return;", lines[gate + 1]);
        Assert.Equal("}", lines[gate + 2]);

        // Copy-on-select never shows the indicator: it forgets a pending explicit-copy confirmation.
        Assert.True(reset > gate + 2, "The confirmation reset must be on the copy-on-select path.");
        Assert.True(write > reset, "The auto-copy must come after the confirmation reset.");
    }

    [Fact]
    public void RightClickTriesTheExplicitCopyAfterTheShiftBranchAndBeforeThePaste()
    {
        string[] lines = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, ContextMenuAnchor));

        int shift = Array.FindIndex(lines, line => line == "if (event.shiftKey) {");
        int copy = Array.FindIndex(lines, line => line == CopyUserSelectionCall);
        int paste = Array.FindIndex(lines, line => line == ClipboardReadLine);

        Assert.Equal("event.preventDefault();", lines[1]);
        Assert.True(shift >= 0 && copy > shift, "The explicit copy must come after the Shift branch.");
        Assert.True(paste > copy, "The paste must come after the explicit copy.");
        Assert.Equal(ClipboardReadLine, lines[^2]);
        Assert.Equal("return;", lines[copy + 1]);
        Assert.DoesNotContain(lines, line => line.StartsWith("else", StringComparison.Ordinal) || line.StartsWith("} else", StringComparison.Ordinal));
    }

    [Fact]
    public void ControlCCopiesAVisibleSelectionAndOtherwiseFallsThroughToTheShell()
    {
        string handler = ExtractBlock(TerminalAssetsLoader.TerminalHtml, KeyHandlerAnchor);

        Assert.Equal(
            [
                "{",
                CopyUserSelectionCall,
                "event.preventDefault();",
                "return false;",
                "}",
                "}",
            ],
            ExecutableLines(ExtractBlock(handler, ControlCAnchor)));
        Assert.Single(ExecutableLines(TerminalAssetsLoader.TerminalHtml), line => line == "var copyKeyCode = 67;");
    }

    [Fact]
    public void ControlShiftCStillCopiesAndExpectsTheConfirmation()
    {
        string handler = ExtractBlock(TerminalAssetsLoader.TerminalHtml, KeyHandlerAnchor);
        string[] lines = ExecutableLines(ExtractBlock(handler, ControlShiftCAnchor));

        int write = Array.FindIndex(lines, line => line == "postMessage('clipboard-write:' + stringToBase64(sel));");
        int expect = Array.FindIndex(lines, line => line == "expectCopyConfirmation();");

        Assert.True(write >= 0 && expect > write);
        Assert.Contains("return false;", lines);
        Assert.DoesNotContain(lines, line => line == "term.clearSelection();");
    }

    [Fact]
    public void TheExplicitCopyHelperRefusesWhenCopyOnSelectIsOnOrNothingIsVisible()
    {
        string[] lines = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, CopyHelperAnchor));

        int refuse = Array.FindIndex(
            lines,
            line => line == "if (copyOnSelect || !userSelectionActive || !term.hasSelection() || !selectionIsInViewport()) {");
        int write = Array.FindIndex(lines, line => line == ClipboardWriteLine);
        int expect = Array.FindIndex(lines, line => line == "expectCopyConfirmation();");
        int clear = Array.FindIndex(lines, line => line == "term.clearSelection();");

        Assert.True(refuse >= 0, "The refusal condition is gone.");
        Assert.Equal("return false;", lines[refuse + 1]);
        Assert.True(write > refuse && expect > write && clear > expect);
        Assert.Equal("return true;", lines[clear + 1]);
    }

    /// <summary>
    /// xterm.js raises no selection change when the cells of the previous selection are dragged
    /// again, so the next Ctrl+C would interrupt instead of copying. A zero-length selection
    /// before clearing resets that memory.
    /// </summary>
    [Fact]
    public void TheExplicitCopyForgetsTheSelectionSoThatTheSameOneCanBeMadeAgain()
    {
        string[] lines = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, CopyHelperAnchor));

        int reset = Array.FindIndex(lines, line => line == "term.select(0, 0, 0);");
        int clear = Array.FindIndex(lines, line => line == "term.clearSelection();");

        Assert.True(reset >= 0 && clear == reset + 1, "The selection memory must be reset right before the clear.");

        // Guards the guard: the vendored xterm.js compares a selection with the previous one.
        Assert.Contains("e[0]===this._oldSelectionStart[0]", TerminalAssetsLoader.XtermJs, StringComparison.Ordinal);
    }

    [Fact]
    public void TheIndicatorShowsOnlyOnTheHostConfirmationOfAnExpectedCopy()
    {
        string html = TerminalAssetsLoader.TerminalHtml;
        string[] message = ExecutableLines(ExtractBlock(html, CopiedMessageAnchor));
        string[] confirmation = ExecutableLines(ExtractBlock(html, ConfirmationAnchor));

        Assert.Contains("showCopyConfirmation();", message);

        // The whole accept path, in order: the stale or unexpected case leaves without showing,
        // an accepted confirmation is consumed, then the localized text is set and shown.
        Assert.Equal(
            [
                "{",
                "if (copyConfirmationExpectedAt === 0",
                "|| Date.now() - copyConfirmationExpectedAt > copyConfirmationTimeoutMilliseconds) {",
                "copyConfirmationExpectedAt = 0;",
                "return;",
                "}",
                "copyConfirmationExpectedAt = 0;",
                "copyIndicator.textContent = copiedIndicatorText;",
                "copyIndicator.classList.add('visible');",
                "clearTimeout(copyIndicatorHandle);",
                "copyIndicatorHandle = setTimeout(function () {",
                "copyIndicator.classList.remove('visible');",
                "copyIndicator.textContent = '';",
                "}, copyIndicatorShowMilliseconds);",
                "}",
            ],
            confirmation);
    }

    [Fact]
    public void TheIndicatorRegionStaysRenderedAndOnlyItsVisualClassToggles()
    {
        string html = TerminalAssetsLoader.TerminalHtml;

        foreach (string anchor in new[] { "#copy-indicator", "#copy-indicator.visible" })
        {
            string[] declarations = ExecutableLines(ExtractBlock(html, anchor));

            Assert.DoesNotContain(declarations, line => line.StartsWith("display:", StringComparison.Ordinal));
            Assert.DoesNotContain(declarations, line => line.StartsWith("visibility:", StringComparison.Ordinal));
            Assert.DoesNotContain(declarations, line => line.StartsWith("animation", StringComparison.Ordinal));
            Assert.DoesNotContain(declarations, line => line.StartsWith("transition", StringComparison.Ordinal));
        }

        Assert.Contains("clip-path: inset(50%);", ExecutableLines(ExtractBlock(html, "#copy-indicator")));
        Assert.Single(
            ExecutableLines(html),
            line => line == "<div id=\"copy-indicator\" role=\"status\" aria-live=\"polite\"></div>");
    }

    [Fact]
    public void TheHostCopyConfirmationIsPostedOnlyAfterTheClipboardWriteSucceeded()
    {
        string source = ReadHostSource("EmbeddedSshView.xaml.cs");
        string[] lines = ExecutableLines(ExtractBlock(source, "if (message.StartsWith(MsgClipboardWrite, StringComparison.Ordinal))"));

        int setText = Array.FindIndex(lines, line => line == "Clipboard.SetText(text);");
        int catchIndex = Array.FindIndex(lines, line => line.StartsWith("catch (Exception", StringComparison.Ordinal));

        Assert.True(setText >= 0, "The clipboard write is gone.");
        Assert.Equal("PostTerminalMessage(MsgClipboardCopied);", lines[setText + 1]);
        Assert.Equal("}", lines[setText + 2]);
        Assert.True(catchIndex > setText + 2, "The confirmation must sit inside the success path, before the catch.");
        Assert.Equal("clipboard-copied:", EmbeddedSshView.MsgClipboardCopied);
    }

    [Fact]
    public void AFailedClipboardWriteIsReportedToThePage()
    {
        string source = ReadHostSource("EmbeddedSshView.xaml.cs");
        string[] lines = ExecutableLines(ExtractBlock(source, "if (message.StartsWith(MsgClipboardWrite, StringComparison.Ordinal))"));

        int catchIndex = Array.FindIndex(lines, line => line.StartsWith("catch (Exception", StringComparison.Ordinal));
        int report = Array.FindIndex(lines, line => line == "PostTerminalMessage(MsgClipboardCopyFailed);");

        Assert.True(catchIndex >= 0 && report > catchIndex, "The failure must be reported from the catch.");
        AssertPageShowsFailure(EmbeddedSshView.MsgClipboardCopyFailed, "clipboard-copy-failed:", "copyFailedText");
    }

    [Fact]
    public void ACopyOverTheSizeLimitIsReportedToThePageAsTooLarge()
    {
        string source = ReadHostSource("EmbeddedSshView.xaml.cs");
        string[] lines = ExecutableLines(ExtractBlock(
            source,
            "if (!TryAcceptInboundBase64Payload(\"clipboard-write\", base64))"));

        Assert.Equal(
            ["{", "PostTerminalMessage(MsgClipboardCopyTooLarge);", "return;", "}"],
            lines);
        AssertPageShowsFailure(
            EmbeddedSshView.MsgClipboardCopyTooLarge,
            "clipboard-copy-too-large:",
            "copyTooLargeText");
    }

    [Fact]
    public void TheCopyTooLargeLabelTravelsWithTheOtherPageTexts()
    {
        Func<string, string?> localize = key => key == "TerminalCopyTooLarge" ? "Trop" : null;

        string html = TerminalHtmlLocalizer.Localize(TerminalAssetsLoader.TerminalHtml, localize);
        string json = TerminalHtmlLocalizer.BuildLabelsJson(localize);

        Assert.Contains("var copyTooLargeText = \"Trop\";", ExecutableLines(html));
        Assert.Contains("\"copyTooLarge\":\"Trop\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlayerDialogReportsAFailedCopyToThePage()
    {
        string source = ReadHostSource(Path.Combine("Dialogs", "AsciinemaPlayerDialog.xaml.cs"));
        string[] lines = ExecutableLines(source);

        int setText = Array.FindIndex(lines, line => line == "Clipboard.SetText(text);");
        int catchIndex = Array.FindIndex(lines, setText + 1, line => line.StartsWith("catch (Exception", StringComparison.Ordinal));
        int report = Array.FindIndex(lines, line => line == "PostClipboardCopyFailed();");

        Assert.True(catchIndex > setText && report > catchIndex, "The failure must be reported from the catch.");
        string post = ViewSource.WithoutCommentsAndLiterals(
            ExtractBlock(ExtractBlock(source, "private void PostClipboardCopyFailed()"), "try"));
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(post, PostCopyFailedStatement),
            "The player does not post the failure to its page.");
    }

    /// <summary>A copy that works after one that did not takes the failure text off the screen.</summary>
    [Fact]
    public void ASuccessfulCopyClearsAnEarlierFailureText()
    {
        string[] message = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, CopiedMessageAnchor));

        int clear = Array.FindIndex(message, line => line == "clearCopyFailure();");
        int show = Array.FindIndex(message, line => line == "showCopyConfirmation();");

        Assert.True(clear >= 0 && show > clear);
    }

    /// <summary>Nothing opens from a recording, so its hyperlink hint says only the address.</summary>
    [Fact]
    public void TheReadOnlyPageDoesNotOfferToOpenLinks()
    {
        string html = EmbeddedSshView.BuildReadOnlyTerminalHtml(null, null);

        Assert.Contains("var linksOpenable = true;", ExecutableLines(TerminalAssetsLoader.TerminalHtml));
        Assert.Contains("var linksOpenable = false;", ExecutableLines(html));
        Assert.Contains(
            "linkHintAction.textContent = linksOpenable ? linkHintText : '';",
            ExecutableLines(ExtractBlock(html, "function showLinkHint(event, uri)")));
    }

    private static void AssertPageShowsFailure(string hostMessage, string expectedMessage, string textVariable)
    {
        Assert.Equal(expectedMessage, hostMessage);
        Assert.Contains(
            $"showCopyFailure({textVariable});",
            ExecutableLines(ExtractBlock(
                TerminalAssetsLoader.TerminalHtml,
                $"if (message.indexOf('{hostMessage}') === 0)")));
        Assert.Contains(
            "copyIndicator.textContent = text;",
            ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, "function showCopyFailure(text)")));
    }

    [Fact]
    public void TheCopyFailureLabelTravelsWithTheOtherPageTexts()
    {
        Func<string, string?> localize = key => key == "RdpCopyErrorFailedToast" ? "Echec" : null;

        string html = TerminalHtmlLocalizer.Localize(TerminalAssetsLoader.TerminalHtml, localize);
        string json = TerminalHtmlLocalizer.BuildLabelsJson(localize);

        Assert.Single(ExecutableLines(html), line => line == "var copyFailedText = \"Echec\";");
        Assert.Contains("\"copyFailed\":\"Echec\"", json, StringComparison.Ordinal);
        Assert.Contains(
            "copyFailedText = labels.copyFailed;",
            ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, "function applyLabels(labels)")));
    }

    [Fact]
    public void ThePlayerDialogConfirmsTheCopyThroughTheSameHostMessage()
    {
        string source = ReadHostSource(Path.Combine("Dialogs", "AsciinemaPlayerDialog.xaml.cs"));
        string[] lines = ExecutableLines(source);

        int setText = Array.FindIndex(lines, line => line == "Clipboard.SetText(text);");
        Assert.True(setText >= 0, "The dialog clipboard write is gone.");
        Assert.Equal("PostClipboardCopied();", lines[setText + 1]);
        Assert.Equal("}", lines[setText + 2]);
        Assert.Equal(
            [
                "{",
                "if (_disposed || !_webViewReady || PlayerWebView.CoreWebView2 is null)",
                "{",
                "return;",
                "}",
                "try",
                "{",
                "PlayerWebView.CoreWebView2.PostWebMessageAsString(EmbeddedSshView.MsgClipboardCopied);",
                "}",
                "catch (Exception ex)",
                "{",
                "FileLogger.Warn(\"[AsciinemaPlayerDialog] PostClipboardCopied failed\", ex);",
                "}",
                "}",
            ],
            ExecutableLines(ExtractBlock(source, "private void PostClipboardCopied()")));
    }

    [Fact]
    public void BothPageBuildersReplaceTheCopyOnSelectPlaceholderFromTheSetting()
    {
        string source = ReadHostSource("EmbeddedSshView.xaml.cs");

        AssertReplacesPlaceholder(
            ExecutableLines(ExtractBlock(source, "private string GetTerminalHtml()")),
            "TerminalSettings?.TerminalCopyOnSelect == true ? \"true\" : \"false\",");
        AssertReplacesPlaceholder(
            ExecutableLines(ExtractBlock(
                source,
                "internal static string BuildReadOnlyTerminalHtml(AppSettings? settings, Core.Localization.LocalizationManager? localizer)")),
            "settings?.TerminalCopyOnSelect == true ? \"true\" : \"false\",");
    }

    private static void AssertReplacesPlaceholder(string[] builderLines, string valueLine)
    {
        int placeholder = Array.FindIndex(builderLines, line => line == "\"/*{{TERMINAL_COPY_ON_SELECT}}*/\",");

        Assert.True(placeholder >= 1, "The builder no longer replaces the copy-on-select placeholder.");
        Assert.Equal("html = html.Replace(", builderLines[placeholder - 1]);
        Assert.Equal(valueLine, builderLines[placeholder + 1]);
        Assert.Equal("StringComparison.Ordinal);", builderLines[placeholder + 2]);
    }

    private static string ReadHostSource(string fileUnderViews) => File.ReadAllText(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", fileUnderViews));

    /// <summary>
    /// Guards the guard: the vendored xterm.js has the selection API the page now relies on, and
    /// its selection position is the ordered pair the viewport test reads without sorting.
    /// </summary>
    [Fact]
    public void TheVendoredXtermExposesTheSelectionApiAndOrdersTheSelectionPosition()
    {
        string xterm = TerminalAssetsLoader.XtermJs;

        Assert.Contains("getSelectionPosition(){return this._core.getSelectionPosition()}", xterm, StringComparison.Ordinal);
        Assert.Contains("hasSelection(){return this._core.hasSelection()}", xterm, StringComparison.Ordinal);
        Assert.Contains("clearSelection(){this._core.clearSelection()}", xterm, StringComparison.Ordinal);
        Assert.Contains("get selectionStart(){return this._model.finalSelectionStart}", xterm, StringComparison.Ordinal);
        Assert.Contains("areSelectionValuesReversed()?this.selectionEnd:this.selectionStart", xterm, StringComparison.Ordinal);
    }

    [Fact]
    public void TheViewportTestReadsZeroBasedAbsoluteRowsFromTheSelectionPosition()
    {
        string[] lines = ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, "function selectionIsInViewport()"));

        Assert.Contains("var position = term.getSelectionPosition();", lines);
        Assert.Contains("var firstRow = position.start.y;", lines);
        Assert.Contains("var lastRow = position.end.y;", lines);
        Assert.Contains("var viewportTop = term.buffer.active.viewportY;", lines);
        Assert.Contains("var viewportBottom = viewportTop + term.rows - 1;", lines);
        Assert.Contains("return lastRow >= viewportTop && firstRow <= viewportBottom;", lines);
    }

    [Theory]
    [InlineData(true, "var copyOnSelect = true;")]
    [InlineData(false, "var copyOnSelect = false;")]
    public void TheReadOnlyPageCarriesTheSettingAndNoUnreplacedToken(bool copyOnSelect, string expectedLine)
    {
        AppSettings settings = new() { TerminalCopyOnSelect = copyOnSelect };

        string html = EmbeddedSshView.BuildReadOnlyTerminalHtml(settings, null);

        Assert.DoesNotMatch(UnreplacedTokenPattern, html);
        Assert.Single(ExecutableLines(html), line => line == expectedLine);
    }

    [Fact]
    public void TheReadOnlyPageWithoutSettingsDefaultsToExplicitCopy()
    {
        string html = EmbeddedSshView.BuildReadOnlyTerminalHtml(null, null);

        Assert.DoesNotMatch(UnreplacedTokenPattern, html);
        Assert.Single(ExecutableLines(html), line => line == "var copyOnSelect = false;");
    }

    [Fact]
    public void TheCopiedLabelTravelsWithTheOtherPageTexts()
    {
        string html = TerminalHtmlLocalizer.Localize(
            TerminalAssetsLoader.TerminalHtml,
            key => key == TerminalHtmlLocalizer.KeyCopied ? "Copie" : null);
        string json = TerminalHtmlLocalizer.BuildLabelsJson(key => key == TerminalHtmlLocalizer.KeyCopied ? "Copie" : null);

        Assert.Single(ExecutableLines(html), line => line == "var copiedIndicatorText = \"Copie\";");
        Assert.Contains("\"copied\":\"Copie\"", json, StringComparison.Ordinal);
        Assert.Contains(
            "copiedIndicatorText = labels.copied;",
            ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, "function applyLabels(labels)")));
    }

    /// <summary>
    /// A program with mouse reporting is sent presses and, in any-motion mode, bare moves, and
    /// xterm.js drops the selection with each report. The hold applies only while the user's own
    /// selection is on screen and waits for an explicit copy.
    /// </summary>
    [Fact]
    public void TheMouseReportHoldAppliesOnlyToAVisibleUserSelectionUnderMouseReporting()
    {
        Assert.Equal(
            [
                "{",
                "return mouseReportsReachProgram && !copyOnSelect && userSelectionActive && term.hasSelection()",
                "&& term.getSelection() !== '' && term.modes.mouseTrackingMode !== 'none' && selectionIsInViewport();",
                "}",
            ],
            ExecutableLines(ExtractBlock(TerminalAssetsLoader.TerminalHtml, "function selectionAwaitsCopy()")));
    }

    [Fact]
    public void TheRightPressStopsBeforeXtermAndAnyOtherPressGivesTheSelectionUp()
    {
        string html = TerminalAssetsLoader.TerminalHtml;
        string listener = ExtractBlock(html, "terminalElement.addEventListener('mousedown', function (event)");

        Assert.Equal(
            [
                "{",
                "if (event.button === 0 && event.target !== terminalElement && (event.shiftKey || term.modes.mouseTrackingMode === 'none')) {",
                "userSelectionActive = true;",
                "}",
                "if (event.shiftKey || !selectionAwaitsCopy()) {",
                "return;",
                "}",
                "if (event.button === 2) {",
                "event.preventDefault();",
                "event.stopPropagation();",
                "term.focus();",
                "return;",
                "}",
                "term.select(0, 0, 0);",
                "term.clearSelection();",
                "}",
            ],
            ExecutableLines(listener));

        // Capture on the parent of xterm's element, or xterm's own listener runs first.
        Assert.Contains(listener + ", true);", html, StringComparison.Ordinal);
        Assert.Contains("term.open(terminalElement);", ExecutableLines(html));
    }

    [Fact]
    public void BareMovesStopBeforeXtermWhileTheSelectionAwaitsItsCopy()
    {
        string html = TerminalAssetsLoader.TerminalHtml;
        string listener = ExtractBlock(html, "terminalElement.addEventListener('mousemove', function (event)");

        Assert.Equal(
            [
                "{",
                "if (event.buttons === 0 && term.modes.mouseTrackingMode === 'any' && selectionAwaitsCopy()) {",
                "event.stopPropagation();",
                "}",
                "}",
            ],
            ExecutableLines(listener));
        Assert.Contains(listener + ", true);", html, StringComparison.Ordinal);
    }

    /// <summary>A recording has no program to report to, so its player keeps xterm's own handling.</summary>
    [Fact]
    public void TheReadOnlyPageNeverHoldsMouseReports()
    {
        string html = EmbeddedSshView.BuildReadOnlyTerminalHtml(null, null);

        Assert.Single(
            ExecutableLines(TerminalAssetsLoader.TerminalHtml),
            line => line == "var mouseReportsReachProgram = true;");
        Assert.Single(ExecutableLines(html), line => line == "var mouseReportsReachProgram = false;");
        Assert.DoesNotContain("mouseReportsReachProgram = ", ReadHostSource("EmbeddedSshView.xaml.cs")
            .Split("private string GetTerminalHtml()")[1]
            .Split("internal static string BuildReadOnlyTerminalHtml(")[0], StringComparison.Ordinal);
    }

    /// <summary>
    /// Guards the guard: the vendored xterm.js reports bare moves, clears the selection on user
    /// input, and listens for a release only after a press it received.
    /// </summary>
    [Fact]
    public void TheVendoredXtermStillDropsTheSelectionOnAMouseReport()
    {
        string xterm = TerminalAssetsLoader.XtermJs;

        Assert.Contains("mousemove:e=>{e.buttons||i(e)}", xterm, StringComparison.Ordinal);
        Assert.Contains("this._coreService.onUserInput((()=>{this.hasSelection&&this.clearSelection()}))", xterm, StringComparison.Ordinal);
        Assert.Contains("return i(e),s.mouseup&&this._document.addEventListener(\"mouseup\",s.mouseup)", xterm, StringComparison.Ordinal);
        Assert.Contains("mouseTrackingMode:t", xterm, StringComparison.Ordinal);
    }

    /// <summary>
    /// Lines that can execute: trimmed, with blank and comment-only lines removed.
    /// </summary>
    private static string[] ExecutableLines(string block) => block
        .Split('\n')
        .Select(static line => line.Trim())
        .Where(static line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
        .ToArray();

    private static string ExtractBlock(string source, string anchor)
    {
        int start = source.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Anchor not found: {anchor}");

        int open = source.IndexOf('{', start + anchor.Length);
        Assert.True(open >= 0, $"No block for: {anchor}");

        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[open..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"Unbalanced block for: {anchor}");
    }
}
