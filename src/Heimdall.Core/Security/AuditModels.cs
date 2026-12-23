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

using System.Diagnostics.CodeAnalysis;
using Heimdall.Core.Localization;

namespace Heimdall.Core.Security;

// ── Enumerations ─────────────────────────────────────────────────────

/// <summary>
/// Controls the breadth and duration of the audit scan.
/// Quick skips slow probes; Deep enables brute-force credential checks
/// and extended cipher enumeration.
/// </summary>
public enum AuditDepth { Quick, Standard, Deep }

/// <summary>
/// Outcome status of a single audit check.
/// </summary>
public enum AuditStatus { Pass, Warning, Fail, Error, Skipped }

// ── Scope & Options ──────────────────────────────────────────────────

/// <summary>
/// Defines what the audit targets: an explicit host list and/or a CIDR subnet.
/// </summary>
/// <remarks>
/// <see cref="GatewayId"/> records the gateway selected when the scope was built, which only
/// suggested the subnets. No check is tunneled through it: every connection is opened from the
/// computer that runs the audit.
/// </remarks>
public sealed record AuditScope(
    IReadOnlyList<string> Targets,
    string? Subnet,
    string? GatewayId);

/// <summary>
/// Toggles for individual audit chapters and overall depth.
/// </summary>
public sealed record AuditOptions(
    AuditDepth Depth = AuditDepth.Standard,
    bool CheckNetwork = true,
    bool CheckCrypto = true,
    bool CheckAccess = true,
    bool CheckOperations = true);

// ── Report hierarchy ─────────────────────────────────────────────────

/// <summary>
/// Root container for a complete SecNumCloud audit run.
/// <see cref="NetworkSnapshot"/> is typed as <c>object?</c> to avoid
/// a circular reference from Security back into Discovery models;
/// callers cast to <c>NetworkScanSnapshot</c> at the App layer.
/// </summary>
public sealed class AuditReport
{
    public DateTime StartTime { get; init; }
    public DateTime EndTime { get; set; }
    public required AuditScope Scope { get; init; }
    public List<AuditChapter> Chapters { get; init; } = [];
    public object? NetworkSnapshot { get; set; }
}

/// <summary>
/// A chapter groups related checks under a single SecNumCloud reference section
/// (e.g. "Network Security", "Cryptography").
/// </summary>
public sealed class AuditChapter
{
    private LocalizedText _name = LocalizedText.Fixed("");

    /// <summary>A chapter whose texts are set by an object initializer.</summary>
    public AuditChapter()
    {
    }

    /// <summary>A chapter whose name is worded again, in the current language, at each read.</summary>
    [SetsRequiredMembers]
    public AuditChapter(string id, Func<string> name, string secNumCloudRef)
    {
        Id = id;
        Name = string.Empty; // Satisfies the required member; the recipe replaces it.
        _name = new LocalizedText(name);
        SecNumCloudRef = secNumCloudRef;
    }

    public required string Id { get; init; }
    public required string Name { get => _name.Value; init => _name = LocalizedText.Fixed(value); }
    public required string SecNumCloudRef { get; init; }
    public List<AuditCheck> Checks { get; init; } = [];

    public int PassCount => Checks.Count(c => c.Status == AuditStatus.Pass);
    public int WarnCount => Checks.Count(c => c.Status == AuditStatus.Warning);
    public int FailCount => Checks.Count(c => c.Status == AuditStatus.Fail);
}

/// <summary>
/// A single verifiable audit control mapped to a SecNumCloud clause.
/// Status and Summary are populated by the engine after execution.
/// </summary>
public sealed class AuditCheck
{
    private LocalizedText _name = LocalizedText.Fixed("");
    private LocalizedText _summary = LocalizedText.Fixed("");

    /// <summary>A check whose texts are set by an object initializer.</summary>
    public AuditCheck()
    {
    }

    /// <summary>A check whose name is worded again, in the current language, at each read.</summary>
    [SetsRequiredMembers]
    public AuditCheck(string id, Func<string> name, string secNumCloudClause)
    {
        Id = id;
        Name = string.Empty; // Satisfies the required member; the recipe replaces it.
        _name = new LocalizedText(name);
        SecNumCloudClause = secNumCloudClause;
    }

    public required string Id { get; init; }
    public required string Name { get => _name.Value; init => _name = LocalizedText.Fixed(value); }
    public required string SecNumCloudClause { get; init; }
    public AuditStatus Status { get; set; } = AuditStatus.Skipped;
    public string Summary { get => _summary.Value; set => _summary = LocalizedText.Fixed(value); }
    public List<AuditEvidence> Evidence { get; init; } = [];

    /// <summary>
    /// True for a check that informs without measuring a SecNumCloud requirement: it is shown with
    /// its status but left out of the compliance score.
    /// </summary>
    public bool IsInformational { get; init; }

    /// <summary>Sets a summary that is worded again, in the current language, at each read.</summary>
    /// <param name="summary">Words the summary; it must capture values that do not change later.</param>
    public void SetSummary(Func<string> summary) => _summary = new LocalizedText(summary);
}

/// <summary>The compliance score of an audit: passed checks over the checks that were scored.</summary>
public static class AuditScore
{
    /// <summary>
    /// The percentage of passed checks among the checks that count: skipped checks (nothing was
    /// tested) and informational checks are left out. Null when no check counts, so a run where
    /// nothing answered shows no score instead of 0 %.
    /// </summary>
    public static int? Compute(IEnumerable<AuditCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var scored = checks.Where(IsScored).ToList();
        return scored.Count == 0
            ? null
            : (int)Math.Round(100.0 * scored.Count(c => c.Status == AuditStatus.Pass) / scored.Count);
    }

    /// <summary>
    /// The counts behind <see cref="Compute"/>: how many scored checks passed, warned, failed or
    /// errored. Informational and skipped checks are left out, so Pass over the sum of the four
    /// counts is the percentage.
    /// </summary>
    public static AuditTally Tally(IEnumerable<AuditCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var scored = checks.Where(IsScored).ToList();
        return new AuditTally(
            scored.Count(c => c.Status == AuditStatus.Pass),
            scored.Count(c => c.Status == AuditStatus.Warning),
            scored.Count(c => c.Status == AuditStatus.Fail),
            scored.Count(c => c.Status == AuditStatus.Error));
    }

    /// <summary>The one rule that says whether a check counts: not informational, and actually tested.</summary>
    private static bool IsScored(AuditCheck check) =>
        !check.IsInformational && check.Status != AuditStatus.Skipped;
}

/// <summary>The scored checks of an audit, by outcome.</summary>
public sealed record AuditTally(int Pass, int Warning, int Fail, int Error);

/// <summary>
/// A single piece of evidence collected during a check, tied to a specific host.
/// <see cref="RawData"/> may contain banner text, header dumps, or probe output.
/// </summary>
public sealed class AuditEvidence
{
    private LocalizedText _detail = LocalizedText.Fixed("");
    private LocalizedText _rawData = LocalizedText.Fixed("");

    /// <summary>Evidence whose texts are set by an object initializer.</summary>
    public AuditEvidence()
    {
    }

    /// <summary>Evidence whose detail is worded again, in the current language, at each read.</summary>
    [SetsRequiredMembers]
    public AuditEvidence(string host, Func<string> detail)
    {
        Host = host;
        Detail = string.Empty; // Satisfies the required member; the recipe replaces it.
        _detail = new LocalizedText(detail);
    }

    /// <summary>Evidence whose detail and raw data are both worded again at each read.</summary>
    [SetsRequiredMembers]
    public AuditEvidence(string host, Func<string> detail, Func<string> rawData)
        : this(host, detail)
    {
        _rawData = new LocalizedText(rawData);
    }

    public required string Host { get; init; }
    public required string Detail { get => _detail.Value; init => _detail = LocalizedText.Fixed(value); }
    public string RawData { get => _rawData.Value; init => _rawData = LocalizedText.Fixed(value); }
}
