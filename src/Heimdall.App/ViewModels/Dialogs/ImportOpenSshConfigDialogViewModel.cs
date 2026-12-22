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
using System.Text;
using Heimdall.App.Services.Import;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;

namespace Heimdall.App.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the OpenSSH config import preview dialog.
/// </summary>
public sealed class ImportOpenSshConfigDialogViewModel(
    LocalizationManager localizer,
    OpenSshConfigImporter importer) : ImportSessionsPreviewDialogViewModel(localizer)
{
    /// <summary>Characters of a gateway chain shown on one row.</summary>
    internal const int MaxGatewayChainLength = 512;

    private readonly OpenSshConfigImporter _importer = importer;

    public override string DialogTitle => Localizer["DialogTitleImportOpenSshConfig"];

    public async Task InitializeAsync(OpenSshParseResult parseResult, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        var assessments = await _importer.ComputeStatusesAsync(parseResult.Candidates, ct).ConfigureAwait(false);
        SetPreviewData(
            assessments.Select(assessment => new ImportSessionItemViewModel(
                assessment.Candidate,
                assessment.Candidate.Alias,
                assessment.Candidate.HostName,
                assessment.Candidate.Port,
                assessment.Candidate.User,
                assessment.Candidate.IdentityFile,
                FormatGatewayChain(assessment.GatewayPreviewSteps),
                assessment.Status,
                Localizer,
                leaveUnticked: assessment.Candidate.RouteNotUnderstood)),
            parseResult.Candidates
                .Where(candidate => candidate.RouteNotUnderstood)
                .Select(BuildRouteWarning)
                .Concat(parseResult.Diagnostics.Select(BuildDiagnostic)));

        // A warning nobody sees warns nobody.
        IsDiagnosticsExpanded = Diagnostics.Any(diagnostic => diagnostic.IsWarning);
    }

    protected override Task<ImportOutcome> PerformImportAsync(IReadOnlyList<ImportSessionItemViewModel> selectedItems)
    {
        var selected = selectedItems
            .Select(item => item.SourceCandidate)
            .OfType<OpenSshImportCandidate>()
            .ToList();
        return _importer.ImportSelectedAsync(selected);
    }

    private ImportSessionDiagnosticViewModel BuildRouteWarning(OpenSshImportCandidate candidate)
    {
        // A marked host that still has a chain would not connect directly: saying so would be untrue.
        var key = candidate.ProxyJumpChain.Count == 0
            ? "WarnImportRouteNotUnderstood"
            : "WarnImportRouteOverridden";
        return new ImportSessionDiagnosticViewModel(isWarning: true, Localizer.Format(key, candidate.Alias));
    }

    private ImportSessionDiagnosticViewModel BuildDiagnostic(OpenSshImportDiagnostic diagnostic)
    {
        var key = diagnostic.Code switch
        {
            OpenSshDiagnosticCode.MatchBlockIgnored => "DiagMatchBlockIgnored",
            OpenSshDiagnosticCode.IncludeDirectiveIgnored => "DiagIncludeDirectiveIgnored",
            OpenSshDiagnosticCode.WildcardAliasIgnored => "DiagWildcardAliasIgnored",
            OpenSshDiagnosticCode.UnknownDirectiveIgnored => "DiagUnknownDirectiveIgnored",
            OpenSshDiagnosticCode.InvalidPort => "DiagInvalidPort",
            OpenSshDiagnosticCode.DuplicateAliasInFile => "DiagDuplicateAliasInFile",
            OpenSshDiagnosticCode.ProxyJumpCapturedButNotMapped => "DiagProxyJumpCapturedButNotMapped",
            OpenSshDiagnosticCode.ProxyCommandUnsupported => "WarnProxyJumpUnsupportedProxyCommand",
            OpenSshDiagnosticCode.ProxyJumpMixedWithProxyCommand => "WarnProxyJumpMixedWithProxyCommand",
            OpenSshDiagnosticCode.ProxyJumpTokenSubstitution => "WarnProxyJumpTokenSubstitution",
            OpenSshDiagnosticCode.ProxyJumpCycle => "WarnProxyJumpCycle",
            OpenSshDiagnosticCode.ProxyJumpUnrecognizedSyntax => "WarnProxyJumpUnrecognisedSyntax",
            OpenSshDiagnosticCode.IdentityFileTildeExpanded => "DiagIdentityFileTildeExpanded",
            OpenSshDiagnosticCode.HostNameFallbackToAlias => "DiagHostNameFallbackToAlias",
            OpenSshDiagnosticCode.HostNameTokenSubstitution => "WarnHostNameTokenSubstitution",
            OpenSshDiagnosticCode.RemoteForwardNotImported => "DiagRemoteForwardNotImported",
            OpenSshDiagnosticCode.RemoteForwardExtraIgnored => "DiagRemoteForwardExtraIgnored",
            OpenSshDiagnosticCode.LocalForwardNotImported => "DiagLocalForwardNotImported",
            OpenSshDiagnosticCode.DynamicForwardNotImported => "DiagDynamicForwardNotImported",
            OpenSshDiagnosticCode.DynamicForwardBindAddressIgnored => "DiagDynamicForwardBindAddressIgnored",
            OpenSshDiagnosticCode.DynamicForwardExtraIgnored => "DiagDynamicForwardExtraIgnored",
            OpenSshDiagnosticCode.IdentityFileTokenNotExpanded => "DiagIdentityFileTokenNotExpanded",
            OpenSshDiagnosticCode.IncludeRefused => "DiagIncludeRefused",
            OpenSshDiagnosticCode.IncludeNoMatch => "DiagIncludeNoMatch",
            OpenSshDiagnosticCode.ProxyJumpNestedHopFlattened => "WarnProxyJumpNestedHopFlattened",
            OpenSshDiagnosticCode.RemoteForwardNeedsConsent => "DiagRemoteForwardNeedsConsent",
            OpenSshDiagnosticCode.HostLimitReached => "DiagImportHostLimitReached",
            OpenSshDiagnosticCode.ProxyJumpLimitReached => "WarnProxyJumpLimitReached",
            OpenSshDiagnosticCode.LocalForwardLimitReached => "DiagLocalForwardLimitReached",
            OpenSshDiagnosticCode.HostNameTooLong => "DiagHostNameTooLong",
            OpenSshDiagnosticCode.MatchBlockRouteIgnored => "DiagMatchBlockRouteIgnored",
            OpenSshDiagnosticCode.DirectiveValueTooLong => "DiagDirectiveValueTooLong",
            OpenSshDiagnosticCode.DiagnosticLimitReached => "DiagImportDiagnosticsLimitReached",
            OpenSshDiagnosticCode.PatternLimitReached => "WarnImportPatternLimitReached",
            _ => null
        };

        var diagnosticText = key is null
            ? diagnostic.Code.ToString()
            : Localizer.Format(key, diagnostic.Context ?? string.Empty);
        var message = string.IsNullOrEmpty(diagnostic.SourceFile)
            ? Localizer.Format("LabelImportDiagnosticLine", diagnostic.LineNumber, diagnosticText)
            : Localizer.Format(
                "LabelImportDiagnosticFileLine",
                Path.GetFileName(diagnostic.SourceFile),
                diagnostic.LineNumber,
                diagnosticText);

        return new ImportSessionDiagnosticViewModel(
            diagnostic.Level == OpenSshDiagnosticLevel.Warning,
            message,
            diagnostic.LineNumber);
    }

    private string FormatGatewayChain(IReadOnlyList<OpenSshGatewayPreviewStep> steps)
    {
        if (steps.Count == 0)
        {
            return string.Empty;
        }

        // The same long user can sit on every hop of every row.
        var chain = new StringBuilder();
        foreach (var step in steps)
        {
            chain.Append(chain.Length == 0 ? string.Empty : " -> ").Append(FormatGatewayStep(step));
            if (chain.Length > MaxGatewayChainLength)
            {
                return string.Concat(chain.ToString(0, MaxGatewayChainLength), "...");
            }
        }

        return chain.ToString();
    }

    private string FormatGatewayStep(OpenSshGatewayPreviewStep step)
    {
        var userPrefix = string.IsNullOrWhiteSpace(step.User) ? string.Empty : $"{step.User}@";
        // An IPv6 address needs brackets, else its last group reads as the port.
        var host = step.Host.Contains(':', StringComparison.Ordinal) ? $"[{step.Host}]" : step.Host;
        var display = $"{userPrefix}{host}:{step.Port}";
        return string.IsNullOrWhiteSpace(step.ReusedGatewayName)
            ? display
            : $"{display} ({Localizer.Format("InfoProxyJumpReusingGateway", step.ReusedGatewayName)})";
    }
}
