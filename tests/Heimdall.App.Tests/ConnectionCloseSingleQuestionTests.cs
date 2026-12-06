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
using Heimdall.App.Services.CloseGuard;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// A tab asks its "close this connected session?" question once. The confirmation is a modal that
/// pumps messages, so a second click on the close button lands while the first question is open.
/// </summary>
public sealed class ConnectionCloseSingleQuestionTests
{
    [Fact]
    public async Task ASecondCloseWhileTheQuestionIsOpen_AsksNothingMore()
    {
        Fixture fixture = new();
        PaneCloseResult? nested = null;
        fixture.Dialog.OnConfirm = () =>
        {
            // The nested pump of the modal: the user clicks the close button again.
            if (fixture.Dialog.ConfirmCallCount == 1)
            {
                Task<PaneCloseResult> second = fixture.ViewModel.CloseSessionAsync(
                    fixture.Session,
                    DisconnectReason.TabClose);
                nested = second.IsCompletedSuccessfully ? second.Result : null;
            }

            return false;
        };

        await fixture.ViewModel.CloseSessionAsync(fixture.Session, DisconnectReason.TabClose);

        Assert.Equal(1, fixture.Dialog.ConfirmCallCount);
        Assert.Equal(PaneCloseOutcome.Blocked, nested?.Outcome);
    }

    [Fact]
    public async Task ACloseAfterTheQuestionWasAnswered_AsksAgain()
    {
        Fixture fixture = new();
        fixture.Dialog.OnConfirm = () => false;

        await fixture.ViewModel.CloseSessionAsync(fixture.Session, DisconnectReason.TabClose);
        await fixture.ViewModel.CloseSessionAsync(fixture.Session, DisconnectReason.TabClose);

        Assert.Equal(2, fixture.Dialog.ConfirmCallCount);
    }

    [Fact]
    public async Task ACloseRefusedAsAlreadyPending_ReleasesTheRequestItWasHanded()
    {
        Fixture fixture = new();
        CloseRequest handed = CloseRequest.Interactive(DisconnectReason.TabClose);
        fixture.Dialog.OnConfirm = () =>
        {
            if (fixture.Dialog.ConfirmCallCount == 1)
            {
                _ = fixture.ViewModel.CloseSessionAsync(
                    fixture.Session,
                    DisconnectReason.TabClose,
                    clearedRequest: handed);
            }

            return false;
        };

        await fixture.ViewModel.CloseSessionAsync(fixture.Session, DisconnectReason.TabClose);

        Assert.Equal(1, fixture.Dialog.ConfirmCallCount);
        Assert.Contains(handed, fixture.Arbiter.Released);
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            Dialog = DispatchProxy.Create<IDialogService, ConfirmProxy>() as ConfirmProxy
                ?? throw new InvalidOperationException("The proxy type was not created.");
            Arbiter = new RecordingArbiter();
            ViewModel = new ConnectionViewModel(
                new LocalizationManager(),
                (IDialogService)Dialog,
                new ConnectionViewModelCloseTests.TrackingSplitService { CloseAllPanesResult = true },
                Arbiter,
                new SessionWindowService(static (_, _) => { }));
            Session = new SessionTabViewModel
            {
                Title = "Tab",
                RootContent = new SplitContainerModel
                {
                    First = new SessionPaneModel { PaneId = "primary", Status = "Connected", Title = "Primary" },
                    Second = new SessionPaneModel { PaneId = "secondary", Status = "Disconnected", Title = "Secondary" }
                }
            };
            ViewModel.ActiveSessions.Add(Session);
            ViewModel.ActiveSession = Session;
            ViewModel.HasActiveSessions = true;
        }

        public ConfirmProxy Dialog { get; }

        public RecordingArbiter Arbiter { get; }

        public ConnectionViewModel ViewModel { get; }

        public SessionTabViewModel Session { get; }
    }

    /// <summary>Answers only the confirmation, through a delegate the test sets.</summary>
    private class ConfirmProxy : DispatchProxy
    {
        public Func<bool> OnConfirm { get; set; } = () => false;

        public int ConfirmCallCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowConfirmAsync))
            {
                ConfirmCallCount++;
                return Task.FromResult(OnConfirm());
            }

            throw new NotSupportedException($"unexpected dialog call: {targetMethod?.Name}");
        }
    }

    /// <summary>The real arbiter, noting which requests were released.</summary>
    private sealed class RecordingArbiter : IPaneCloseArbiter
    {
        private readonly PaneCloseArbiter _inner = new();

        public List<CloseRequest> Released { get; } = [];

        public CloseDecision Poll(CloseRequest request, IReadOnlyList<object?> hosts)
            => _inner.Poll(request, hosts);

        public Task<bool> ResolveAsync(CloseRequest request, IReadOnlyList<object?> hosts)
            => _inner.ResolveAsync(request, hosts);

        public void Release(CloseRequest request)
        {
            Released.Add(request);
            _inner.Release(request);
        }
    }
}
