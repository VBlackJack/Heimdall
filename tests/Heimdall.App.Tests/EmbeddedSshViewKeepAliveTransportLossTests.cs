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

namespace Heimdall.App.Tests;

/// <summary>
/// A keepalive tick that finds the session no longer connected asks the session to end itself
/// when its transport is gone, before it stops the timer: a transport that died without a word
/// otherwise leaves the tab connected for ever.
/// </summary>
/// <remarks>
/// Read from source because the view needs a desktop to construct; each anchor is carried
/// through the statement predicate, so a call folded behind a false term does not keep this green.
/// </remarks>
public sealed class EmbeddedSshViewKeepAliveTransportLossTests
{
    private const string TickSignature = "private void SendKeepAlive()";
    private const string NotConnectedGate = "if (!IsSessionConnected)";
    private const string EndsTheSession = "bool transportLost = _session?.EndIfTransportLost() == true;";
    private const string StopsTheTimer = "StopKeepAliveTimer();";

    [Fact]
    public void ATickThatFindsTheSessionNotConnected_AsksTheSessionToEndItselfWhenItsTransportIsGone()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), TickSignature);

        SourceStatements.AssertStatementChain(logic, NotConnectedGate, EndsTheSession);
    }

    [Fact]
    public void ATickThatFindsTheSessionNotConnected_StillStopsItsTimer()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), TickSignature);

        SourceStatements.AssertStatementChain(logic, NotConnectedGate, StopsTheTimer);
    }

    [Fact]
    public void TheSessionIsAskedBeforeTheTimerIsStopped()
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), TickSignature);

        string fromEnd = SourceStatements.AssertStatementChain(logic, NotConnectedGate, EndsTheSession);
        string fromStop = SourceStatements.AssertStatementChain(logic, NotConnectedGate, StopsTheTimer);

        Assert.True(
            fromEnd.Length > fromStop.Length,
            "The timer is stopped before the session is asked to end itself.");
    }
}
