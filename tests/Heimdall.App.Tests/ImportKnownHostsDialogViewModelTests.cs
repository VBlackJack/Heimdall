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

using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

public sealed class ImportKnownHostsDialogViewModelTests
{
    [Fact]
    public async Task Initialize_ConflictItems_IsSelectableFalse_AndIsSelectedFalse()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(
                CreateCandidate("host", 22, "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"),
                KnownHostsCandidateStatus.Conflict,
                null)
        ],
        []));

        var item = Assert.Single(viewModel.Items);
        Assert.False(item.IsSelectable);
        Assert.False(item.IsSelected);
    }

    [Fact]
    public async Task ConfirmCommand_FiltersOutConflict_BeforeCallingImporter()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
        [
            new KnownHostsPreviewRow(
                CreateCandidate("conflict", 22, "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"),
                KnownHostsCandidateStatus.Conflict,
                null),
            new KnownHostsPreviewRow(
                CreateCandidate("new", 22, "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"),
                KnownHostsCandidateStatus.New,
                null)
        ],
        []));

        await viewModel.ConfirmCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.Result);
        Assert.Equal(1, viewModel.Result!.Imported);
        Assert.Equal(0, viewModel.Result!.SkippedConflict);
        Assert.Equal(0, viewModel.Result!.SkippedExisting);
    }

    // B-08: FileTooLarge and FileReadError had no locale key, so the dialog showed the
    // raw enum name; they are file-level diagnostics carrying line 0, which must not be
    // rendered as a line number either.
    [Theory]
    [InlineData(KnownHostsDiagnosticCode.FileTooLarge, "1234567 bytes")]
    [InlineData(KnownHostsDiagnosticCode.FileReadError, "access denied")]
    public async Task Initialize_FileLevelDiagnosticWithLineZero_IsLocalizedWithoutALineNumber(
        KnownHostsDiagnosticCode code,
        string context)
    {
        ImportKnownHostsDialogViewModel viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [],
            [new KnownHostsImportDiagnostic(KnownHostsDiagnosticLevel.Warning, 0, code, context)]));

        KnownHostDiagnosticViewModel diagnostic = Assert.Single(viewModel.Diagnostics);
        Assert.NotEqual(code.ToString(), diagnostic.Message);
        Assert.Contains(context, diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("0", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Initialize_LegacyKeyTypeDiagnostic_IsLocalizedWithLineAndKeyType()
    {
        ImportKnownHostsDialogViewModel viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [],
            [new KnownHostsImportDiagnostic(KnownHostsDiagnosticLevel.Info, 7, KnownHostsDiagnosticCode.LegacyKeyType, "ssh-dss")]));

        KnownHostDiagnosticViewModel diagnostic = Assert.Single(viewModel.Diagnostics);
        Assert.NotEqual(KnownHostsDiagnosticCode.LegacyKeyType.ToString(), diagnostic.Message);
        Assert.Contains("7", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("ssh-dss", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rules_AreListedSeparately_RevocationTicked_CertAuthorityNot()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1),
            Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 2)));

        Assert.True(viewModel.HasRules);
        Assert.Empty(viewModel.Items);
        var ca = Assert.Single(viewModel.Rules, rule => rule.IsCertAuthority);
        var revoked = Assert.Single(viewModel.Rules, rule => !rule.IsCertAuthority);
        Assert.True(ca.IsSelectable);
        Assert.False(ca.IsSelected);
        Assert.True(revoked.IsSelected);
        Assert.Contains("vouches for every host", ca.Notes, StringComparison.Ordinal);
        Assert.Equal(ca.Notes, ca.AccessibleHelpText);
        Assert.False(ca.IsBroad);
    }

    [Fact]
    public async Task ABroadCertAuthority_CarriesTheStrongerWarning()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(Rule(KnownHostsRuleKind.CertAuthority, "*", 1)));

        var ca = Assert.Single(viewModel.Rules);
        Assert.True(ca.IsBroad);
        Assert.Contains("match every host", ca.Notes, StringComparison.Ordinal);
        Assert.False(ca.IsSelected);
    }

    [Fact]
    public async Task ARule_ShowsItsFullFingerprint_IsNamedForScreenReaders_AndCopiesIt()
    {
        var (viewModel, clipboard) = await CreateRuleViewModelAsync();
        var rule = Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1);
        await viewModel.InitializeAsync(RulePreview(rule));

        var item = Assert.Single(viewModel.Rules);
        Assert.IsAssignableFrom<Heimdall.App.ViewModels.IAccessibleItemViewModel>(item);
        Assert.Equal(rule.Fingerprint, item.Fingerprint);
        Assert.DoesNotContain("...", item.Fingerprint, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(item.AccessibleName));
        Assert.Contains("*.corp.example", item.AccessibleName, StringComparison.Ordinal);
        Assert.Contains("@cert-authority", item.AccessibleName, StringComparison.Ordinal);

        item.CopyFingerprintCommand.Execute(null);

        Assert.Equal(rule.Fingerprint, clipboard.Text);
    }

    [Fact]
    public async Task ConfirmIsDisabled_WhenTheOnlyRuleIsAnUntickedCertAuthority()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1)));

        Assert.False(viewModel.CanConfirm);
        Assert.False(viewModel.ConfirmCommand.CanExecute(null));

        viewModel.Rules.Single().IsSelected = true;

        Assert.True(viewModel.CanConfirm);
        Assert.True(viewModel.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task AFileWithOnlyARevocation_CanBeConfirmedAsIs()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 1)));

        Assert.True(viewModel.CanConfirm);
    }

    [Fact]
    public async Task ACertAuthorityAlsoRevokedInTheFile_CannotBeTicked()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1, KnownHostsRuleStatus.AlsoRevoked)));

        var ca = Assert.Single(viewModel.Rules);
        Assert.False(ca.IsSelectable);
        ca.IsSelected = true;
        Assert.False(ca.IsSelected);
        Assert.False(viewModel.CanConfirm);
        Assert.Contains("revokes this key", ca.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARuleAlreadyHeld_CannotBeTicked()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 1, KnownHostsRuleStatus.Existing)));

        var rule = Assert.Single(viewModel.Rules);
        Assert.False(rule.IsSelectable);
        Assert.False(rule.IsSelected);
        Assert.False(viewModel.CanConfirm);
    }

    [Fact]
    public async Task SelectAll_ActsOnKeyRowsOnly_NeverOnRules()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [
                new KnownHostsPreviewRow(
                    CreateCandidate("new", 22, "SHA256:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"),
                    KnownHostsCandidateStatus.New,
                    null)
            ],
            [],
            Rules: [Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1)]));

        viewModel.AllSelected = false;
        viewModel.AllSelected = true;

        Assert.True(viewModel.Items.Single().IsSelected);
        Assert.False(viewModel.Rules.Single().IsSelected);
    }

    [Fact]
    public async Task Confirm_ImportsOnlyTheTickedRules()
    {
        var (viewModel, _, store, config) = await CreateRuleViewModelWithStoreAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1),
            Rule(KnownHostsRuleKind.CertAuthority, "*.lab.example", 2),
            Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 3)));
        viewModel.Rules.Single(rule => rule.HostPatterns == "*.lab.example").IsSelected = true;

        await viewModel.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Result!.ImportedRules);
        var ca = Assert.Single(store.GetCertAuthorities());
        Assert.Equal("*.lab.example", ca.HostPatterns);
        Assert.Single(store.GetRevokedKeys());
        var saved = await config.LoadSettingsAsync();
        Assert.Equal("*.lab.example", Assert.Single(saved.TrustedCertAuthorities).HostPatterns);
    }

    [Fact]
    public async Task Confirm_WithNoCertAuthorityTicked_TrustsNone()
    {
        var (viewModel, _, store, _) = await CreateRuleViewModelWithStoreAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.CertAuthority, "*", 1),
            Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 2)));

        await viewModel.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(store.GetCertAuthorities());
        Assert.Single(store.GetRevokedKeys());
        Assert.Equal(1, viewModel.Result!.ImportedRules);
    }

    [Fact]
    public async Task TheSummaryCountsRules_AndFollowsTheTicks()
    {
        var (viewModel, _) = await CreateRuleViewModelAsync();
        await viewModel.InitializeAsync(RulePreview(
            Rule(KnownHostsRuleKind.CertAuthority, "*.corp.example", 1),
            Rule(KnownHostsRuleKind.Revoked, "bad.example.com", 2)));

        Assert.Equal("2 rules: 1 selected", viewModel.RulesSummaryText);

        viewModel.Rules.Single(rule => rule.IsCertAuthority).IsSelected = true;

        Assert.Equal("2 rules: 2 selected", viewModel.RulesSummaryText);
    }

    [Fact]
    public async Task APolicyLineThatFailsToParse_IsReportedWithItsLineAndReason()
    {
        ImportKnownHostsDialogViewModel viewModel = await CreateViewModelAsync();

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [],
            [new KnownHostsImportDiagnostic(KnownHostsDiagnosticLevel.Warning, 9, KnownHostsDiagnosticCode.PolicyLineInvalid, "bad base64")]));

        KnownHostDiagnosticViewModel diagnostic = Assert.Single(viewModel.Diagnostics);
        Assert.NotEqual(KnownHostsDiagnosticCode.PolicyLineInvalid.ToString(), diagnostic.Message);
        Assert.Contains("9", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("bad base64", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FingerprintDisplay_TruncatesCorrectly_AndTooltipCarriesFull()
    {
        const string fullFingerprint = "SHA256:abcdefghijklmnopqrstuvwxyz0123456789ABCDEF=";
        var item = new KnownHostItemViewModel(
            CreateCandidate("host", 22, fullFingerprint),
            "host",
            22,
            fullFingerprint,
            KnownHostsCandidateStatus.New,
            "New",
            string.Empty,
            "Known host host port 22, New");

        Assert.Equal(fullFingerprint, item.Fingerprint);
        Assert.Equal("SHA256:abcdefghij...789ABCDEF=", item.FingerprintDisplay);
    }

    private static async Task<ImportKnownHostsDialogViewModel> CreateViewModelAsync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var importer = new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore());
        return new ImportKnownHostsDialogViewModel(importer, localizer);
    }

    private sealed class RecordingClipboard : Heimdall.App.Services.IClipboardService
    {
        public string? Text { get; private set; }

        public void SetText(string text) => Text = text;
    }

    private static async Task<(ImportKnownHostsDialogViewModel ViewModel, RecordingClipboard Clipboard)> CreateRuleViewModelAsync()
    {
        var (viewModel, clipboard, _, _) = await CreateRuleViewModelWithStoreAsync();
        return (viewModel, clipboard);
    }

    private static async Task<(ImportKnownHostsDialogViewModel ViewModel, RecordingClipboard Clipboard, HostKeyStore Store, InMemoryConfigManager Config)>
        CreateRuleViewModelWithStoreAsync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var config = new InMemoryConfigManager();
        var store = new HostKeyStore();
        var clipboard = new RecordingClipboard();
        var viewModel = new ImportKnownHostsDialogViewModel(new KnownHostsImporter(config, store), localizer, clipboard);
        return (viewModel, clipboard, store, config);
    }

    private static KnownHostsImportPreview RulePreview(params KnownHostsPreviewRule[] rules) => new([], [], Rules: rules);

    private static KnownHostsPreviewRule Rule(
        KnownHostsRuleKind kind,
        string patterns,
        int line,
        KnownHostsRuleStatus status = KnownHostsRuleStatus.New)
    {
        var blob = Enumerable.Range(line, 32).Select(i => (byte)i).ToArray();
        var fingerprint = HostKeyFormats.ComputeSha256Fingerprint(blob);
        return kind == KnownHostsRuleKind.CertAuthority
            ? new KnownHostsPreviewRule(
                kind, patterns, "ssh-ed25519", fingerprint, line, status,
                new KnownHostsCertAuthorityEntry(patterns, "ssh-ed25519", fingerprint, blob, line), null)
            : new KnownHostsPreviewRule(
                kind, patterns, "ssh-ed25519", fingerprint, line, status,
                null, new KnownHostsRevokedEntry(patterns, "ssh-ed25519", fingerprint, line));
    }

    private static KnownHostsImportCandidate CreateCandidate(string host, int port, string fingerprint)
    {
        return new KnownHostsImportCandidate
        {
            Host = host,
            Port = port,
            Fingerprint = fingerprint,
            SourceLineNumber = 1
        };
    }
}
