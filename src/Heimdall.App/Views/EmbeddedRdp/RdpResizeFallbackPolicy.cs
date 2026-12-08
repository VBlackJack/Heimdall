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

namespace Heimdall.App.Views.EmbeddedRdp;

/// <summary>What a resize may do when the seamless display update is refused.</summary>
internal enum RdpResizeFallbackDecision
{
    /// <summary>Fall back to a full reconnect at the new size without asking.</summary>
    AllowFallback,

    /// <summary>Ask the user before falling back to a full reconnect.</summary>
    ConfirmFallback,

    /// <summary>
    /// Do not reconnect: keep the size pending and apply it once the remote sign-in has settled.
    /// </summary>
    HoldUntilSignIn,
}

/// <summary>
/// Decides whether a refused seamless resize may fall back to a full reconnect. Pure, so the
/// decision is testable without a live ActiveX control.
/// </summary>
/// <remarks>
/// <para>Before the remote sign-in completes, the session cannot take a seamless display update:
/// the call throws while the logon screen is up. The reconnect fallback that used to follow then
/// dropped the session with reason 4360, in the middle of the user typing a password. So until the
/// sign-in is seen, a refused resize is held rather than turned into a reconnect.</para>
/// <para>The sign-in event fires before the user's desktop is ready to take a display update, so
/// the hold lasts <see cref="SignInSettleDelay"/> past it. And because a host that never reports
/// a sign-in must not be left unable to resize forever, the hold ends <see cref="HoldCap"/> after
/// the connect, which restores the reconnect fallback such a host relied on.</para>
/// </remarks>
internal static class RdpResizeFallbackPolicy
{
    /// <summary>How long after the sign-in event the hold still applies.</summary>
    internal static readonly TimeSpan SignInSettleDelay = TimeSpan.FromSeconds(5);

    /// <summary>How long after the connect a session that never reported a sign-in stays held.</summary>
    internal static readonly TimeSpan HoldCap = TimeSpan.FromMinutes(3);

    /// <param name="confirmReconnectOnResize">The user asked to confirm resize reconnects.</param>
    /// <param name="sinceSignIn">Time since the sign-in event, or null if none was seen.</param>
    /// <param name="sinceConnected">Time since the session connected.</param>
    internal static RdpResizeFallbackDecision Decide(
        bool confirmReconnectOnResize,
        TimeSpan? sinceSignIn,
        TimeSpan sinceConnected)
    {
        bool signInSettled = sinceSignIn is { } elapsed && elapsed >= SignInSettleDelay;
        bool holdExpired = sinceSignIn is null && sinceConnected >= HoldCap;

        if (!signInSettled && !holdExpired)
        {
            return RdpResizeFallbackDecision.HoldUntilSignIn;
        }

        return confirmReconnectOnResize
            ? RdpResizeFallbackDecision.ConfirmFallback
            : RdpResizeFallbackDecision.AllowFallback;
    }
}
