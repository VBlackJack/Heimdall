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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests.Security;

/// <summary>The compliance score counts only the checks that were tested and are not informational.</summary>
public sealed class AuditScoreTests
{
    [Fact]
    public void Compute_LeavesOutSkippedAndInformationalChecks()
    {
        AuditCheck[] checks =
        [
            Check(AuditStatus.Pass),
            Check(AuditStatus.Fail),
            Check(AuditStatus.Skipped),
            Check(AuditStatus.Pass, informational: true),
            Check(AuditStatus.Warning, informational: true),
        ];

        Assert.Equal(50, AuditScore.Compute(checks));
    }

    [Fact]
    public void Compute_WhenNothingWasTested_IsNoScoreRatherThanZero()
    {
        AuditCheck[] checks = [Check(AuditStatus.Skipped), Check(AuditStatus.Skipped), Check(AuditStatus.Pass, informational: true)];

        Assert.Null(AuditScore.Compute(checks));
    }

    [Fact]
    public void Compute_CountsWarningsAndErrorsAsNotPassed()
    {
        AuditCheck[] checks = [Check(AuditStatus.Pass), Check(AuditStatus.Warning), Check(AuditStatus.Error)];

        Assert.Equal(33, AuditScore.Compute(checks));
    }

    [Fact]
    public void Tally_LeavesOutInformationalAndSkippedChecks()
    {
        AuditCheck[] checks =
        [
            Check(AuditStatus.Pass),
            Check(AuditStatus.Pass, informational: true),
            Check(AuditStatus.Warning, informational: true),
            Check(AuditStatus.Skipped),
        ];

        Assert.Equal(new AuditTally(1, 0, 0, 0), AuditScore.Tally(checks));
    }

    [Fact]
    public void Tally_CountsErrorChecks()
    {
        AuditCheck[] checks = [Check(AuditStatus.Error), Check(AuditStatus.Error), Check(AuditStatus.Fail)];

        Assert.Equal(new AuditTally(0, 0, 1, 2), AuditScore.Tally(checks));
    }

    [Fact]
    public void Tally_AgreesWithComputeOnAMixedSet()
    {
        AuditCheck[] checks =
        [
            Check(AuditStatus.Pass),
            Check(AuditStatus.Pass),
            Check(AuditStatus.Warning),
            Check(AuditStatus.Fail),
            Check(AuditStatus.Error),
            Check(AuditStatus.Skipped),
            Check(AuditStatus.Warning, informational: true),
        ];

        var tally = AuditScore.Tally(checks);
        var percent = (int)Math.Round(100.0 * tally.Pass / (tally.Pass + tally.Warning + tally.Fail + tally.Error));

        Assert.Equal(AuditScore.Compute(checks), percent);
    }

    [Fact]
    public void Tally_WhenEverythingIsInformational_IsZeroAndComputeIsNull()
    {
        AuditCheck[] checks = [Check(AuditStatus.Pass, informational: true), Check(AuditStatus.Fail, informational: true)];

        Assert.Equal(new AuditTally(0, 0, 0, 0), AuditScore.Tally(checks));
        Assert.Null(AuditScore.Compute(checks));
    }

    private static AuditCheck Check(AuditStatus status, bool informational = false) => new()
    {
        Id = "X",
        Name = "X",
        SecNumCloudClause = "0",
        Status = status,
        IsInformational = informational,
    };
}
