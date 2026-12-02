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

using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// The consent a user gives by answering yes to the unsaved-changes question decides whether a
/// teardown may drop the text of an inline editor. These tests pin who may honour it, and when.
/// </summary>
public sealed class InlineEditConsentTests
{
    private const long Epoch = 7;
    private const long Revision = 42;

    private static InlineEditConsent ConsentGiven(CloseRequest request, string messageKey = SftpCloseGuardLocaleKeys.EditorDirtyMessage)
    {
        InlineEditConsent consent = new();
        consent.BeginResolve(request);
        consent.Answered(messageKey, answeredYes: true, Epoch, Revision);
        return consent;
    }

    [Fact]
    public void ATeardownOfTheSameInteractiveRequest_HonoursTheConsent()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = ConsentGiven(request);

        consent.NoteTeardown(request);

        Assert.True(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void ATeardownOfAnotherRequest_IgnoresTheConsent()
    {
        InlineEditConsent consent = ConsentGiven(CloseRequest.Interactive(DisconnectReason.TabClose));

        consent.NoteTeardown(CloseRequest.Interactive(DisconnectReason.TabClose));

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void ASilentTeardown_IgnoresAConsentGivenForAnInteractiveRequest()
    {
        // A reconnect or a lock tears the pane down silently. The user was asked about a close,
        // not about that, so the text is kept.
        InlineEditConsent consent = ConsentGiven(CloseRequest.Interactive(DisconnectReason.ReconnectInitiated));

        consent.NoteTeardown(CloseRequest.Silent(DisconnectReason.ReconnectInitiated));

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void NoTeardownNoted_IgnoresTheConsent()
    {
        InlineEditConsent consent = ConsentGiven(CloseRequest.Interactive(DisconnectReason.TabClose));

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Theory]
    [InlineData(SftpCloseGuardLocaleKeys.TransferMessage)]
    [InlineData(SftpCloseGuardLocaleKeys.ExternalEditMessage)]
    public void AYesToAnotherQuestion_RecordsNoEditorConsent(string messageKey)
    {
        // The guard prefers the transfer question to the editor question. A yes to it says
        // nothing about the text in the editor.
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = ConsentGiven(request, messageKey);

        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void ANoToTheEditorQuestion_RecordsNoConsent()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = new();
        consent.BeginResolve(request);
        consent.Answered(SftpCloseGuardLocaleKeys.EditorDirtyMessage, answeredYes: false, Epoch, Revision);
        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void ANoAfterAYes_WithdrawsTheEarlierConsent()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = ConsentGiven(request);
        consent.Answered(SftpCloseGuardLocaleKeys.EditorDirtyMessage, answeredYes: false, Epoch, Revision);
        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void TextTypedAfterTheQuestion_MakesTheConsentStale()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = ConsentGiven(request);
        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch, Revision + 1, shuttingDown: false));
    }

    [Fact]
    public void AGuardEpochThatMoved_MakesTheConsentStale()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = ConsentGiven(request);
        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch + 1, Revision, shuttingDown: false));
    }

    [Fact]
    public void AtExit_AConfirmedConsent_IsHonouredOnlyWhileShuttingDown()
    {
        CloseRequest sweep = CloseRequest.Interactive(DisconnectReason.UserAction);
        InlineEditConsent consent = ConsentGiven(sweep);

        consent.ConfirmExit(sweep.RequestId);

        Assert.True(consent.IsConsented(Epoch, Revision, shuttingDown: true));
        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void AtExit_AnUnconfirmedConsent_IsIgnored()
    {
        InlineEditConsent consent = ConsentGiven(CloseRequest.Interactive(DisconnectReason.UserAction));

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public void AtExit_ConfirmingAnotherSweep_ConfirmsNothing()
    {
        InlineEditConsent consent = ConsentGiven(CloseRequest.Interactive(DisconnectReason.UserAction));

        consent.ConfirmExit(CloseRequest.Interactive(DisconnectReason.UserAction).RequestId);

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public void ARevokedExitConsent_IsIgnored()
    {
        CloseRequest sweep = CloseRequest.Interactive(DisconnectReason.UserAction);
        InlineEditConsent consent = ConsentGiven(sweep);
        consent.ConfirmExit(sweep.RequestId);

        consent.Revoke();

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public void ANotedReason_IsExposedForTheRecovery()
    {
        InlineEditConsent consent = new();
        Assert.Null(consent.NotedReason);

        consent.NoteTeardown(CloseRequest.Silent(DisconnectReason.ReconnectInitiated));

        Assert.Equal(DisconnectReason.ReconnectInitiated, consent.NotedReason);
    }

    // The exit path -------------------------------------------------------------------------

    [Fact]
    public async Task TheExitSweep_TellsTheCallerItsRequest_WhichIsTheOneTheHostsWereAskedUnder()
    {
        TargetHost host = new() { Consent = true };
        CloseRequest? told = null;

        bool allowed = await ExitCloseGuardSweep.ConfirmAsync(
            [new ExitCloseHost(host, "One")],
            new PaneCloseArbiter(),
            (_, _) => { },
            request => told = request);

        Assert.True(allowed);
        Assert.NotNull(told);
        Assert.Equal(told.RequestId, host.AskedUnder);
    }

    [Fact]
    public async Task ConfirmedExit_ConfirmsTheConsentsOfThisSweepOnly()
    {
        TargetHost first = new() { Consent = true };
        TargetHost second = new() { Consent = true };
        ConnectionViewModel viewModel = NewViewModel(first, second);

        bool allowed = await viewModel.ConfirmCloseForExitAsync();

        Assert.True(allowed);
        Assert.True(first.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));
        Assert.True(second.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public async Task RefusedExit_RevokesTheConsentsAlreadyGiven()
    {
        TargetHost agreed = new() { Consent = true };
        TargetHost refusing = new() { Consent = false };
        ConnectionViewModel viewModel = NewViewModel(agreed, refusing);

        bool allowed = await viewModel.ConfirmCloseForExitAsync();

        Assert.False(allowed);
        Assert.False(agreed.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public async Task ExitWhileLocked_ConfirmsNothing()
    {
        TargetHost host = new() { Consent = true };
        ConnectionViewModel viewModel = NewViewModel(host);

        bool allowed = await viewModel.ConfirmCloseForExitAsync(workspaceLocked: true);

        Assert.True(allowed);
        Assert.Equal(0, host.ConfirmCalls);
        Assert.False(host.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public async Task AnExitThatDoesNotGoAhead_RevokesWhatTheSweepConfirmed()
    {
        TargetHost host = new() { Consent = true };
        ConnectionViewModel viewModel = NewViewModel(host);
        Assert.True(await viewModel.ConfirmCloseForExitAsync());
        Assert.True(host.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));

        viewModel.RevokeExitConsent();

        Assert.False(host.Ledger.IsConsented(Epoch, Revision, shuttingDown: true));
    }

    [Fact]
    public void TheMainWindow_RevokesTheConsentWhenItResetsItsCloseConfirmation()
    {
        string onClosing = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "MainWindow.xaml.cs"),
            "protected override async void OnClosing("));

        string revoke = Flatten("_closeConfirmed = false; vm.Connection.RevokeExitConsent();");

        // The branch of the close that found the window not loaded.
        SourceStatements.AssertStatementChain(onClosing, "try", "else", revoke);

        // The branch of the close that failed.
        SourceStatements.AssertStatementChain(onClosing, "catch(Exceptionex)", revoke);
    }

    private static ConnectionViewModel NewViewModel(params TargetHost[] hosts)
    {
        IDialogService dialogService = DispatchProxy.Create<IDialogService, NoDialogProxy>();
        ISplitService splitService = DispatchProxy.Create<ISplitService, NoDialogProxy>();
        List<SessionTabViewModel> detached = [];
        foreach (TargetHost host in hosts)
        {
            SessionTabViewModel tab = new() { ServerId = Guid.NewGuid().ToString("N"), Title = "Detached", ConnectionType = "SSH" };
            tab.HostControl = host;
            detached.Add(tab);
        }

        SessionWindowService windows = new(static (_, _) => { }, () => detached);
        return new ConnectionViewModel(
            new LocalizationManager(), dialogService, splitService, new PaneCloseArbiter(), windows);
    }

    private static string Flatten(string text)
        => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", string.Empty);

    /// <summary>
    /// A pane host the way an SFTP view behaves at the two seams: a guard that asks about
    /// unsaved changes and records the consent, and the teardown target the exit path reaches.
    /// </summary>
    private sealed class TargetHost : ICloseGuard, IInlineEditTeardownTarget
    {
        public InlineEditConsent Ledger { get; } = new();

        public bool Consent { get; set; }

        public Guid AskedUnder { get; private set; }

        public int ConfirmCalls { get; private set; }

        public CloseGuardState SampleCloseGuardState() => new(true, Epoch);

        public CloseDecision PollClose(CloseRequest request)
            => CloseDecision.Defer(SftpCloseGuardLocaleKeys.EditorDirtyMessage, Epoch);

        public Task<bool> ResolveCloseAsync(CloseRequest request, CancellationToken cancellationToken)
        {
            AskedUnder = request.RequestId;
            Ledger.BeginResolve(request);
            Ledger.Answered(SftpCloseGuardLocaleKeys.EditorDirtyMessage, Consent, Epoch, Revision);
            return Task.FromResult(Consent);
        }

        void IInlineEditTeardownTarget.NoteTeardown(CloseRequest request) => Ledger.NoteTeardown(request);

        void IInlineEditTeardownTarget.ConfirmExitConsent(Guid requestId)
        {
            ConfirmCalls++;
            Ledger.ConfirmExit(requestId);
        }

        void IInlineEditTeardownTarget.RevokeExitConsent() => Ledger.Revoke();
    }

    private class NoDialogProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
