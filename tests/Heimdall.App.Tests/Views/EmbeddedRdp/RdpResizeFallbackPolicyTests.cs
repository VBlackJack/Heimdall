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
using Heimdall.App.Views;
using Heimdall.App.Views.EmbeddedRdp;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

/// <summary>
/// Issue 1041: a resize refused before the remote sign-in fell back to a full reconnect, which
/// dropped the session with reason 4360 while the user was still typing a password.
/// </summary>
public sealed class RdpResizeFallbackPolicyTests
{
    private static readonly TimeSpan JustConnected = TimeSpan.FromSeconds(10);

    private const string ApplyMember = "private async Task ApplyResolvedResolutionAsync(";
    private const string TryOpening = "        try";
    private const string LambdaOpening = "Dispatcher.Invoke(() =>";
    private const string AllowFallbackOnlyWhenDecided =
        "bool allowFallback = fallback == RdpResizeFallbackDecision.AllowFallback;";
    private const string HoldCondition = "if (holdUntilSignIn)";
    private const string ConfirmCondition = "if (result == RdpDisplayUpdateResult.ReconnectRequired";
    private const string HoldCall = "HoldResizeUntilSignIn(width, height, reason, userDriven);";
    private const string Return = "return;";
    private const string ForgetSignIn = "ForgetSignIn();";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decide_BeforeAnySignIn_HoldsInsteadOfReconnecting(bool confirm)
    {
        RdpResizeFallbackDecision decision = RdpResizeFallbackPolicy.Decide(
            confirm, sinceSignIn: null, sinceConnected: JustConnected);

        Assert.Equal(RdpResizeFallbackDecision.HoldUntilSignIn, decision);
    }

    [Fact]
    public void Decide_RightAfterTheSignIn_StillHolds()
    {
        TimeSpan sinceSignIn = RdpResizeFallbackPolicy.SignInSettleDelay - TimeSpan.FromMilliseconds(1);

        RdpResizeFallbackDecision decision = RdpResizeFallbackPolicy.Decide(
            confirmReconnectOnResize: false, sinceSignIn, sinceConnected: JustConnected);

        Assert.Equal(RdpResizeFallbackDecision.HoldUntilSignIn, decision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decide_OnceTheSignInHasSettled_RestoresTheUsualFallback(bool confirm)
    {
        RdpResizeFallbackDecision expected = confirm
            ? RdpResizeFallbackDecision.ConfirmFallback
            : RdpResizeFallbackDecision.AllowFallback;

        RdpResizeFallbackDecision decision = RdpResizeFallbackPolicy.Decide(
            confirm, RdpResizeFallbackPolicy.SignInSettleDelay, sinceConnected: JustConnected);

        Assert.Equal(expected, decision);
    }

    [Fact]
    public void Decide_AHostThatNeverReportsASignIn_IsNotHeldForever()
    {
        RdpResizeFallbackDecision before = RdpResizeFallbackPolicy.Decide(
            confirmReconnectOnResize: false,
            sinceSignIn: null,
            sinceConnected: RdpResizeFallbackPolicy.HoldCap - TimeSpan.FromMilliseconds(1));
        RdpResizeFallbackDecision after = RdpResizeFallbackPolicy.Decide(
            confirmReconnectOnResize: false,
            sinceSignIn: null,
            sinceConnected: RdpResizeFallbackPolicy.HoldCap);

        Assert.Equal(RdpResizeFallbackDecision.HoldUntilSignIn, before);
        Assert.Equal(RdpResizeFallbackDecision.AllowFallback, after);
    }

    [Fact]
    public void Decide_ASignInStillSettling_IsNotOverriddenByTheHoldCap()
    {
        RdpResizeFallbackDecision decision = RdpResizeFallbackPolicy.Decide(
            confirmReconnectOnResize: false,
            sinceSignIn: TimeSpan.Zero,
            sinceConnected: RdpResizeFallbackPolicy.HoldCap + TimeSpan.FromMinutes(1));

        Assert.Equal(RdpResizeFallbackDecision.HoldUntilSignIn, decision);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheHoldNoticeHasAMessageInEveryLanguage(string language)
    {
        string key = EmbeddedRdpView.LocaleKeys.ResolutionHeldUntilSignInToast;
        IReadOnlyDictionary<string, JsonElement> locale = ReadLocale(language);

        Assert.True(locale.TryGetValue(key, out JsonElement value), $"'{key}' is missing from {language}.json");
        Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"'{key}' is blank in {language}.json");
    }

    /// <summary>
    /// A refused resize before the sign-in settles is held, and the hold leaves the method before
    /// the confirmation dialog can offer the very reconnect that drops the session.
    /// </summary>
    /// <remarks>
    /// Each anchor is read as a statement of the block it belongs to, not as a fragment of text,
    /// so folding it behind a term that is false by construction fails here. What this cannot say
    /// is that the block is reached; the policy tests above cover what it decides.
    /// </remarks>
    [Fact]
    public void TheViewHoldsAndLeavesBeforeItOffersTheReconnect()
    {
        string attempt = ViewSource.HandlerBody(ViewSource.HandlerLogic(ApplyMember), TryOpening);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(attempt, AllowFallbackOnlyWhenDecided),
            "The reconnect fallback is no longer gated by the policy decision.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(attempt, HoldCondition),
            "The view no longer holds a refused resize until the sign-in settles.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(attempt, ConfirmCondition),
            "The confirmation branch moved, so its order against the hold is no longer measured.");
        Assert.True(
            attempt.IndexOf(HoldCondition, StringComparison.Ordinal)
                < attempt.IndexOf(ConfirmCondition, StringComparison.Ordinal),
            "The confirmation is offered before the hold is decided.");

        string held = ViewSource.HandlerBody(attempt, HoldCondition);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(held, HoldCall),
            "The hold branch no longer records the held resize.");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(held, Return),
            "The hold branch does not leave, so the confirmation and the reconnect still follow it.");
    }

    /// <summary>
    /// The sign-in of an ended session must not let the next one reconnect at its logon screen.
    /// </summary>
    [Theory]
    [InlineData("private void OnRdpDisconnected(int reason)")]
    [InlineData("private void OnRdpFatalError(int errorCode)")]
    public void TheSignInIsForgottenWhenTheSessionEnds(string member)
    {
        string lambda = ViewSource.HandlerBody(ViewSource.HandlerLogic(member), LambdaOpening);

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(lambda, ForgetSignIn),
            $"{member} no longer forgets the sign-in of the session that ended.");
    }

    /// <summary>The remote sign-in survives an auto-reconnect bounce, so it is kept there.</summary>
    [Fact]
    public void TheSignInIsKeptAcrossAnAutoReconnect()
    {
        string handler = ViewSource.HandlerLogic("private void OnRdpAutoReconnected()");

        Assert.True(handler.Length > 200, $"the slice is only {handler.Length} characters long");
        Assert.DoesNotContain(ForgetSignIn, handler, StringComparison.Ordinal);
    }

    private static IReadOnlyDictionary<string, JsonElement> ReadLocale(string language)
    {
        string path = Path.Combine(ViewSource.RepoRoot(), "locales", $"{language}.json");
        Dictionary<string, JsonElement>? parsed =
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path));

        Assert.NotNull(parsed);
        Assert.True(parsed.Count > 1000, "the locale file did not load");
        return parsed;
    }
}
