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

using System.Text.RegularExpressions;
using FluentAssertions;
using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>
/// While an SSH session cannot follow a resize, the page holds its xterm grid at the launch size
/// and keeps reporting the pane capacity.
/// </summary>
/// <remarks>
/// No JavaScript engine is referenced by the test projects (there is no WebView2 or script host in
/// Heimdall.App.Tests or Heimdall.App.UiTests), so the page is pinned by the text of the shipped
/// asset, the way its sibling guards are. What a screen would show (the shrunk font, the blank area,
/// the scrolling) is not exercised here.
/// </remarks>
public sealed class TerminalHtmlHeldGridTests
{
    private static string Html => TerminalAssetsLoader.TerminalHtml;

    [Fact]
    public void ThePageAcceptsAHoldGridMessageAndValidatesIt()
    {
        string handler = Block("if (message.indexOf('hold-grid:') === 0) {");

        handler.Should().Contain("heldGridMessagePattern");
        handler.Should().Contain("heldGridMaxColumns");
        handler.Should().Contain("heldGridMaxRows");
        handler.Should().Contain("heldGrid = {");
        handler.Should().Contain("refitTerminal();");
        int validation = handler.IndexOf("return;", StringComparison.Ordinal);
        int assignment = handler.IndexOf("heldGrid = {", StringComparison.Ordinal);
        validation.Should().BeGreaterThan(0).And.BeLessThan(assignment, "an invalid message is ignored before it is applied");
    }

    [Fact]
    public void TheFitResizesToTheHeldGridInsteadOfFitting()
    {
        string fit = Function("fitTerminal");

        fit.Should().Contain("if (heldGrid)");
        fit.Should().Contain("fitHeldGrid()");
        fit.Should().Contain("fitAddon.fit();");
        fit.IndexOf("fitHeldGrid()", StringComparison.Ordinal)
            .Should().BeLessThan(fit.IndexOf("fitAddon.fit();", StringComparison.Ordinal));
        fit.Should().NotContain("postMessage");

        Function("applyHeldGridSize").Should().Contain("term.resize(heldGrid.cols, heldGrid.rows)");
        Function("fitHeldGrid").Should().NotContain("fitAddon.fit()");
        Function("fitHeldGrid").Should().NotContain("postMessage");
    }

    [Fact]
    public void TheHeldSizeIsAppliedEvenWhenTheCellMetricsCannotBeMeasuredYet()
    {
        string fit = Function("fitTerminal");

        int apply = fit.IndexOf("applyHeldGridSize();", StringComparison.Ordinal);
        int measure = fit.IndexOf("fitAddon.proposeDimensions()", StringComparison.Ordinal);
        apply.Should().BeGreaterThan(0);
        apply.Should().BeLessThan(measure, "resizing needs no metrics, so it comes before the measure that can fail");
    }

    [Fact]
    public void TheCapacityIsMeasuredAtTheUsersFontSizeNeverAtTheShrunkOne()
    {
        string held = Function("fitHeldGrid");

        int measure = held.IndexOf("proposeAtFontSize(currentFontSize)", StringComparison.Ordinal);
        int estimate = held.IndexOf("Math.floor(currentFontSize * ratio)", StringComparison.Ordinal);
        measure.Should().BeGreaterThanOrEqualTo(0);
        estimate.Should().BeGreaterThan(measure, "the estimate comes from the capacity measured at the user's size");
        held.Should().Contain("heldCapacity = { cols: capacity.cols, rows: capacity.rows };");
        held.Should().NotContain("heldCapacity = { cols: fitting");
        foreach (string name in new[] { "fitHeldGrid", "settleHeldFontSize" })
        {
            Function(name).Should().NotContain("currentFontSize =", "the shrink is never saved as the user's font size");
            Function(name).Should().NotContain("baseFontSize =");
        }

        Function("settleHeldFontSize").Should().Contain("fontSizeMin");
        Html.Should().Contain("var heldGridMaxCorrections = 4;");
    }

    [Fact]
    public void NothingIsMeasuredAgainWhileThePaneTheGridTheFontAndThePinAreUnchanged()
    {
        string held = Function("fitHeldGrid");
        held.Should().Contain("if (heldCapacity && key === lastHeldFitKey) {");
        int clear = held.IndexOf("lastHeldFitKey = '';", StringComparison.Ordinal);
        clear.Should().BeGreaterThan(held.IndexOf("return true;", StringComparison.Ordinal));
        clear.Should().BeLessThan(held.IndexOf("proposeAtFontSize(currentFontSize)", StringComparison.Ordinal),
            "the key is cleared before measuring, so a fit that fails half way leaves none");
        held.IndexOf("return true;", StringComparison.Ordinal)
            .Should().BeLessThan(held.IndexOf("proposeAtFontSize(currentFontSize)", StringComparison.Ordinal));

        string key = Function("heldFitKey");
        foreach (string part in new[] { "offsetWidth", "offsetHeight", "devicePixelRatio", "heldGrid.cols", "heldGrid.rows", "currentFontSize", "userZoomPinned" })
        {
            key.Should().Contain(part);
        }

        Function("setFontSize").Should().Contain("lastHeldFitKey = '';");
        Block("document.fonts.ready.then(function () {").Should().Contain("lastHeldFitKey = '';");
        Block("if (document.visibilityState === 'visible') {").Should().Contain("lastHeldFitKey = '';");
    }

    [Fact]
    public void AReportedSizeIsAlwaysThePaneCapacityWhileHeld()
    {
        string post = Function("postTerminalSize");

        post.Should().Contain("heldGrid && heldCapacity");
        post.Should().Contain("heldCapacity.cols");
        post.IndexOf("heldCapacity.cols", StringComparison.Ordinal)
            .Should().BeLessThan(post.IndexOf("term.cols", StringComparison.Ordinal));
    }

    [Fact]
    public void OnResizePostsNothingWhileHeld()
    {
        string handler = Block("term.onResize(function (size) {");

        handler.Should().Contain("heldGrid ||");
        handler.IndexOf("heldGrid", StringComparison.Ordinal)
            .Should().BeLessThan(handler.IndexOf("postMessage", StringComparison.Ordinal));
    }

    [Fact]
    public void ARefitPostsTheCapacityWhenItChangedBecauseAHeldGridFiresNoResize()
    {
        string refit = Function("refitTerminal");
        string first = refit[..refit.IndexOf("var measured;", StringComparison.Ordinal)];

        first.Should().Contain("fitTerminal()");
        first.Should().Contain("heldGrid");
        first.Should().Contain("postHeldCapacity();");

        string post = Function("postHeldCapacity");
        post.Should().Contain("surfaceShown");
        post.Should().Contain("postTerminalSize(false)");
    }

    [Fact]
    public void ADeliberateUserZoomPinsTheUsersSizeOverTheShrinkAndTheDefaultSizeLiftsIt()
    {
        string set = Function("setFontSize");

        set.Should().Contain("function setFontSize(size, deliberate) {");
        set.Should().Contain("userZoomPinned = deliberate === true;");
        Function("fitHeldGrid").Should().Contain("if (!userZoomPinned && currentFontSize > fontSizeMin && !heldGridFits(capacity)) {");

        Html.Should().Contain("setFontSize(baseFontSize);");
        Html.Should().NotContain("setFontSize(baseFontSize, true)");
    }

    [Fact]
    public void ZoomStepsStartFromTheSizeOnScreen()
    {
        Function("zoomFontSize").Should().Contain(
            "setFontSize((heldGrid ? term.options.fontSize : currentFontSize) + delta, true);");

        Html.Should().NotContain("setFontSize(currentFontSize + 1)");
        Html.Should().NotContain("setFontSize(currentFontSize - 1)");
        Regex.Matches(Html, @"zoomFontSize\(1\);").Count.Should().Be(2, "the keyboard and the wheel");
        Regex.Matches(Html, @"zoomFontSize\(-1\);").Count.Should().Be(2, "the keyboard and the wheel");
    }

    [Fact]
    public void TheCapacityIsOnlyPostedOnceTheSurfaceIsShownAndTheRealBoxIsThere()
    {
        string post = Function("postHeldCapacity");

        post.Should().Contain("if (awaitingRealBounds || (!hostViewport && !surfaceShown)) {");
        post.IndexOf("return;", StringComparison.Ordinal)
            .Should().BeLessThan(post.IndexOf("postTerminalSize(false)", StringComparison.Ordinal));
    }

    [Fact]
    public void TheHeldBoundsAreTheHostsOwn()
    {
        Regex.Match(Html, @"var heldGridMaxColumns = (\d+);").Groups[1].Value
            .Should().Be(TerminalSize.MaxColumns.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Regex.Match(Html, @"var heldGridMaxRows = (\d+);").Groups[1].Value
            .Should().Be(TerminalSize.MaxRows.ToString(System.Globalization.CultureInfo.InvariantCulture));
        TerminalSize.MaxColumns.ToString(System.Globalization.CultureInfo.InvariantCulture).Length
            .Should().BeLessThanOrEqualTo(3, "the message pattern takes up to three digits");
        Html.Should().Contain(@"/^(\d{1,3}),(\d{1,3})$/");
    }

    [Fact]
    public void TheScrollingPaneHasTheScrollbarOfTheViewport()
    {
        foreach (string selector in new[]
        {
            "#terminal.held-grid::-webkit-scrollbar {",
            "#terminal.held-grid::-webkit-scrollbar-thumb {",
            "#terminal.held-grid::-webkit-scrollbar-thumb:hover {",
        })
        {
            Html.Should().Contain(selector);
        }

        Html.Should().Contain("#terminal.held-grid::-webkit-scrollbar-corner");
    }

    [Fact]
    public void ThePaneScrollsOnlyWhenTheGridDoesNotFitAtTheFloorAndTheCursorStaysInView()
    {
        string layout = Function("layoutHeldGrid");

        layout.Should().Contain("overflow");
        layout.Should().Contain("'auto'");
        layout.Should().Contain("'hidden'");
        layout.Should().Contain("scrollbarWidth");
        Function("keepCursorInView").Should().Contain("scrollLeft");
        Function("keepCursorInView").Should().Contain("scrollTop");
        Html.Should().Contain("onCursorMove");
        Html.Should().Contain("#terminal.held-grid .xterm");
    }

    [Fact]
    public void TheHoldIsReleasedAtSessionEndAfterPendingOutputIsParsed()
    {
        string ended = Block("if (message.indexOf('session-ended:') === 0) {");

        ended.Should().Contain("term.write('', function () {");
        ended.Should().Contain("releaseHeldGrid();");
        ended.IndexOf("term.write('', function", StringComparison.Ordinal)
            .Should().BeGreaterThan(ended.IndexOf("sessionEndedText", StringComparison.Ordinal));

        string release = Function("releaseHeldGrid");
        release.Should().Contain("heldGrid = null;");
        release.Should().Contain("heldCapacity = null;");
        release.Should().Contain("term.options.fontSize = currentFontSize");
        release.Should().Contain("refitTerminal();");
    }

    private static string Function(string name)
    {
        Match match = Regex.Match(
            Html,
            @"function " + name + @"\([^)]*\) \{.*?\r?\n            \}",
            RegexOptions.Singleline);
        match.Success.Should().BeTrue(name);
        return match.Value;
    }

    /// <summary>The text from an opening line to the first closing brace at the same indentation.</summary>
    private static string Block(string opening)
    {
        int start = Html.IndexOf(opening, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, opening);
        int lineStart = Html.LastIndexOf('\n', start) + 1;
        string indentation = Html[lineStart..start];
        Match close = Regex.Match(Html[start..], @"\r?\n" + indentation + @"\}");
        close.Success.Should().BeTrue(opening);
        return Html.Substring(start, close.Index + close.Length);
    }
}
