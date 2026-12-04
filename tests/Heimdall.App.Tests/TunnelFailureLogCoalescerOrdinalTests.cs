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

using Heimdall.App.Services;
using Heimdall.Ssh;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// The per-run numbers the failure log carries in place of gateway and server
/// identities: stable for a chain, shared by a diagnosis and its repeats, and
/// never given to two different chains or diagnoses.
/// </summary>
public sealed class TunnelFailureLogCoalescerOrdinalTests
{
    private const int MoreChainsThanTheMapRemembers = 300;

    private static TunnelFailureLogCoalescer NewCoalescer(FakeTimeProvider clock) =>
        new(clock, TunnelFailureLogCoalescer.DefaultWindow);

    [Fact]
    public void ANumberIsStablePerChain_AndDistinctBetweenChains()
    {
        TunnelFailureLogCoalescer coalescer = NewCoalescer(new FakeTimeProvider());

        int firstA = coalescer.Evaluate("chain-a", SshFailureCode.AuthRejected, "m1").ChainOrdinal;
        int firstB = coalescer.Evaluate("chain-b", SshFailureCode.AuthRejected, "m1").ChainOrdinal;
        int secondA = coalescer.Evaluate("chain-a", SshFailureCode.NetworkRefused, "m2").ChainOrdinal;
        int thirdA = coalescer.Evaluate("chain-a", SshFailureCode.AuthRejected, "m1").ChainOrdinal;

        Assert.NotEqual(firstA, firstB);
        Assert.Equal(firstA, secondA);
        Assert.Equal(firstA, thirdA);
        Assert.True(firstA > 0);
    }

    [Fact]
    public void NumberingSurvivesEviction_AndANumberIsNeverReused()
    {
        TunnelFailureLogCoalescer coalescer = NewCoalescer(new FakeTimeProvider());
        List<int> issued = new();

        for (int chain = 0; chain < MoreChainsThanTheMapRemembers; chain++)
        {
            issued.Add(coalescer.Evaluate($"chain-{chain}", SshFailureCode.AuthRejected, "m").ChainOrdinal);
        }

        Assert.Equal(MoreChainsThanTheMapRemembers, issued.Distinct().Count());

        // The first chain was forgotten when the map filled up. It comes back
        // under a number nobody held before, not under its old one.
        int returning = coalescer.Evaluate("chain-0", SshFailureCode.AuthRejected, "m").ChainOrdinal;
        Assert.DoesNotContain(returning, issued);
    }

    [Fact]
    public void ARepeatCarriesTheDiagnosisNumberOfItsFullReport()
    {
        TunnelFailureLogCoalescer coalescer = NewCoalescer(new FakeTimeProvider());

        TunnelFailureReportDecision full = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "m");
        TunnelFailureReportDecision repeat = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "m");
        TunnelFailureReportDecision other = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "other");

        Assert.True(full.ShouldReport);
        Assert.False(repeat.ShouldReport);
        Assert.Equal(full.DiagnosisOrdinal, repeat.DiagnosisOrdinal);
        Assert.NotEqual(full.DiagnosisOrdinal, other.DiagnosisOrdinal);
        Assert.Equal(full.ChainOrdinal, other.ChainOrdinal);
    }

    [Fact]
    public void AReReportAfterTheWindowExpires_KeepsTheDiagnosisNumber()
    {
        FakeTimeProvider clock = new();
        TunnelFailureLogCoalescer coalescer = NewCoalescer(clock);

        TunnelFailureReportDecision first = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "m");
        _ = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "m");
        clock.Advance(TunnelFailureLogCoalescer.DefaultWindow + TimeSpan.FromSeconds(1));
        TunnelFailureReportDecision later = coalescer.Evaluate("chain", SshFailureCode.AuthRejected, "m");

        Assert.True(later.ShouldReport);
        Assert.Equal(first.DiagnosisOrdinal, later.DiagnosisOrdinal);
        Assert.Equal(first.ChainOrdinal, later.ChainOrdinal);
    }
}
