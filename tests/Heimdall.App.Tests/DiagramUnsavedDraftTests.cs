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
using System.Windows.Interop;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// A diagram handed to the editor opens in its own tab, and two unsaved diagrams never share a
/// draft.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Fact]
    public async Task OpenToolTabAsync_DiagramWithABody_OpensANewTabAndHandsTheBodyOver()
    {
        using TestHarness harness = TestHarness.Create();
        List<ToolContext?> contexts = CaptureToolContexts(harness);
        await harness.Main.OpenToolTabAsync("DIAGRAM", "Diagram", null);

        ToolOpenOutcome outcome = await harness.Main.OpenToolTabAsync(
            "DIAGRAM", "Diagram", new ToolContext(DocumentContent: "<mxfile/>"));

        Assert.Equal(ToolOpenOutcome.Opened, outcome);
        Assert.Equal(2, contexts.Count);
        Assert.Equal("<mxfile/>", contexts[1]?.DocumentContent);
    }

    [Fact]
    public void UnsavedDrafts_OfTwoEditorsDoNotOverwriteOneAnother()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            DiagramDraftStore first = new(root);
            DiagramDraftStore second = new(root);
            first.TryWrite(null, "first");

            second.TryWrite(null, "second");
            Assert.Equal("first", first.TryRead(null));
            Assert.Equal("second", second.TryRead(null));

            second.Discard(null);
            Assert.Equal("first", first.TryRead(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnsavedDrafts_AHandedDocumentNeitherOffersNorReplacesAnEarlierDraft()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            using (DiagramDraftStore previousRun = new(root))
            {
                previousRun.TryWrite(null, "left behind");
            }

            using DiagramDraftStore handed = new(root);
            handed.ReserveEmptyUnsavedDraft();
            Assert.Null(handed.TryRead(null));
            handed.TryWrite(null, "scan");

            using DiagramDraftStore blank = new(root);
            Assert.Equal("left behind", blank.TryRead(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnsavedDrafts_TheDraftOfANumberedSlotIsOfferedAfterARestart()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            using (DiagramDraftStore first = new(root))
            using (DiagramDraftStore second = new(root))
            {
                first.TryWrite(null, "first");
                second.TryWrite(null, "second");
                first.Discard(null);
            }

            using DiagramDraftStore next = new(root);
            Assert.Equal("second", next.TryRead(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnsavedDrafts_ADiscardedHandedDiagramLeavesNoFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            using (DiagramDraftStore handed = new(root))
            {
                handed.ReserveEmptyUnsavedDraft();
                handed.TryWrite(null, "scan");
                handed.DiscardWhenClosed(null);
            }

            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnsavedDrafts_AnEditorKeptAfterADiscardAnswerKeepsItsDraft()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            using (DiagramDraftStore kept = new(root))
            {
                kept.TryWrite(null, "still open");
                kept.DiscardWhenClosed(null);
                kept.KeepWhenClosed();
            }

            using DiagramDraftStore next = new(root);
            Assert.Equal("still open", next.TryRead(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The answer is given in a modal prompt of the view, so the view's steps are read.
    [Fact]
    public void DiagramEditor_ADiscardAnswerRemovesTheDraftForThisCloseOnly()
    {
        string source = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "DiagramEditorView.xaml.cs")));
        string canClose = ViewSource.HandlerBody(source, "public bool CanClose()");

        SourceStatements.AssertStatementChain(
            canClose,
            "if (allowed && _document.IsDirty)",
            "_drafts.DiscardWhenClosed(_document.FilePath);");
        SourceStatements.AssertStatementChain(
            canClose,
            "if (allowed && _document.IsDirty)",
            "WithdrawDiscardAfterClose(Dispatcher, _drafts);");
    }

    // Two dirty diagrams in one tab: the second prompt is modal and pumps the queue while the
    // first answer is still waiting for the close.
    [Fact]
    public void UnsavedDrafts_TwoDiscardAnswersInOneClose_RemoveBothDrafts()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            RunOnStaThread(() =>
            {
                using DiagramDraftStore first = new(root);
                using DiagramDraftStore second = new(root);
                first.TryWrite(null, "first");
                second.TryWrite(null, "second");

                Answer(first);
                ComponentDispatcher.PushModal();
                try
                {
                    Pump();
                }
                finally
                {
                    ComponentDispatcher.PopModal();
                }

                Answer(second);
            });

            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnsavedDrafts_TheAnswerIsWithdrawnOnceTheModalPromptIsOverAndTheEditorStays()
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-diagram-slots", Guid.NewGuid().ToString("N"));
        try
        {
            RunOnStaThread(() =>
            {
                using DiagramDraftStore kept = new(root);
                kept.TryWrite(null, "still open");

                Answer(kept);
                ComponentDispatcher.PushModal();
                try
                {
                    Pump();
                }
                finally
                {
                    ComponentDispatcher.PopModal();
                }

                Pump();
            });

            using DiagramDraftStore next = new(root);
            Assert.Equal("still open", next.TryRead(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Answer(DiagramDraftStore drafts)
    {
        drafts.DiscardWhenClosed(null);
        DiagramEditorView.WithdrawDiscardAfterClose(Dispatcher.CurrentDispatcher, drafts);
    }

    // Runs everything queued at Background priority and above.
    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    // The view needs a live WebView2 host to be driven, so its two calls are read.
    [Fact]
    public void DiagramEditor_ReservesASlotBeforeTheOfferAndReleasesItOnDispose()
    {
        string source = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", "DiagramEditorView.xaml.cs")));
        string initialize = ViewSource.HandlerBody(
            source, "public void Initialize(ToolContext? context, LocalizationManager? localizer)");

        string fromReserve = SourceStatements.AssertStatementChain(
            initialize,
            "if (!string.IsNullOrEmpty(context?.DocumentContent))",
            "_drafts.ReserveEmptyUnsavedDraft();");
        string fromOffer = SourceStatements.AssertStatementChain(initialize, "OfferDraftRecovery();");
        Assert.True(fromReserve.Length > fromOffer.Length, "the slot is reserved after the offer");
        SourceStatements.AssertStatementChain(
            ViewSource.HandlerBody(source, "public void Dispose()"), "_drafts.Dispose();");
    }
}
