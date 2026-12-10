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
/// The terminal page never posts a size it did not measure.
/// </summary>
/// <remarks>
/// When the cell metrics cannot be measured the fit addon does nothing, and the grid is still
/// xterm's built-in 80x24. Posting that as the size released a Plink launch at the default width.
/// The page runs in WebView2, so these tests pin the text of the shipped asset.
/// </remarks>
public sealed class TerminalHtmlUnmeasuredSizeTests
{
    private static string Html => TerminalAssetsLoader.TerminalHtml;

    [Fact]
    public void FitTerminalSaysWhetherTheCellMetricsWereMeasured()
    {
        string fit = Function("fitTerminal");

        fit.Should().Contain("proposeDimensions()");
        fit.Should().Contain("return false;");
        fit.Should().Contain("return true;");
        fit.Should().NotContain("postMessage");
    }

    [Fact]
    public void AReportIsOnlyPostedAfterASuccessfulFit()
    {
        string report = Function("fitAndReportOnce");

        int unmeasuredReturn = report.IndexOf("if (!measured)", StringComparison.Ordinal);
        int post = report.IndexOf("postTerminalSize(force)", StringComparison.Ordinal);
        unmeasuredReturn.Should().BeGreaterThan(0);
        post.Should().BeGreaterThan(unmeasuredReturn);
        report.Substring(unmeasuredReturn, post - unmeasuredReturn).Should().Contain("return;");
    }

    [Fact]
    public void TheReportOwedIsMadeOnceTheMetricsCanBeMeasured()
    {
        string refit = Function("refitTerminal");

        refit.Should().Contain("fitTerminal()");
        refit.Should().Contain("unmeasuredReportForce");
        refit.Should().Contain("postTerminalSize(force)");
    }

    /// <summary>
    /// No JavaScript engine is referenced by the test projects, so the page functions cannot be
    /// driven; this pins the text. The resize event of the fit that delivers an owed report would
    /// post an unmarked copy before the marked one, and the host would compare the size with itself.
    /// </summary>
    [Fact]
    public void TheFitThatDeliversAnOwedReportDoesNotLetOnResizePostACopy()
    {
        string refit = Function("refitTerminal");

        int suppress = refit.IndexOf("suppressResizePost = true;", StringComparison.Ordinal);
        int fit = refit.IndexOf("measured = fitTerminal();", StringComparison.Ordinal);
        int release = refit.IndexOf("suppressResizePost = false;", StringComparison.Ordinal);
        int post = refit.IndexOf("postTerminalSize(force);", StringComparison.Ordinal);
        suppress.Should().BeGreaterThan(0);
        fit.Should().BeGreaterThan(suppress);
        release.Should().BeGreaterThan(fit);
        post.Should().BeGreaterThan(release);
    }

    [Fact]
    public void AnOwedReportIsRetriedOnABoundedTimerAndTheTimerIsCancelledOnDelivery()
    {
        Html.Should().Contain("var owedReportRetryMilliseconds = ");
        Html.Should().Contain("var owedReportMaxRetries = ");

        string arm = Function("armOwedReportRetry");
        arm.Should().Contain("window.setTimeout(");
        arm.Should().Contain("owedReportRetryMilliseconds");
        arm.Should().Contain("owedReportMaxRetries");
        arm.Should().Contain("refitTerminal()");
        arm.Should().NotContain("requestAnimationFrame");

        Function("clearOwedReport").Should().Contain("window.clearTimeout(owedReportRetryHandle)");
        Function("fitAndReportOnce").Should().Contain("armOwedReportRetry();");
        Function("fitAndReportOnce").Should().Contain("clearOwedReport();");
        Function("fitAndReportOnce").Should().Contain("owedReportRetries = 0;");
        Function("refitTerminal").Should().Contain("clearOwedReport();");
    }

    [Fact]
    public void OnlyTheFitHelpersCallFitTerminalDirectly()
    {
        string withoutHelpers = Html;
        foreach (string name in new[] { "fitTerminal", "fitAndReportOnce", "refitTerminal" })
        {
            withoutHelpers = withoutHelpers.Replace(Function(name), string.Empty, StringComparison.Ordinal);
        }

        Regex.Matches(withoutHelpers, @"\bfitTerminal\(\)").Count.Should().Be(1, "only the first fit after term.open may stay");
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
}
