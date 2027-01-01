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
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The decisions the diagram editor's view must keep taking: an explicit save
/// reaches the disk, browser accelerators cannot reload the surface, closing
/// asks about unsaved work, and no tool view spells a file dialog filter in
/// English.
/// </summary>
/// <remarks>
/// <para>Every anchor here is a whole statement of the method body it is read
/// from, carried through <see cref="ViewSource.IsStatementOfTheMethodBody"/>, so
/// a statement folded behind a term that is false by construction is not
/// mistaken for one that stands. What this cannot say is that the site runs: the
/// predicate walks past every conditional early return above it.</para>
/// <para>These come from one audit. Ctrl+S inside the editor wrote nothing
/// because the save was only ever recorded in a field, F5 dropped the diagram
/// because browser accelerators were left on, closing a tab with unsaved work
/// said nothing because <c>CanClose()</c> was never implemented, and three views
/// spelled the same .drawio filter three different ways.</para>
/// <para>The vendored bundle and the iframe host page are guarded separately, in
/// <see cref="DrawioAssetGuardTests"/>: they are web assets, and the statement
/// predicate reads C#.</para>
/// </remarks>
public sealed class DiagramEditorGuardTests
{
    private const string ViewFile = "Views/Tools/DiagramEditorView.xaml.cs";

    private const string SettingsMember = "private static void ConfigureWebViewSettings(CoreWebView2 core)";
    private const string SaveRequestMember = "private void HandleSaveRequest(string xml)";
    private const string CanCloseMember = "public bool CanClose()";
    private const string OpenDocumentMember = "private void OpenDocument(string? path = null)";
    private const string InitializeMember = "public void Initialize(ToolContext? context, LocalizationManager? localizer)";
    private const string ApplyTemplateMember = "private void ApplyTemplate(DiagramTemplate template)";
    private const string MergeScanMember = "private void MergeScanIntoDocument()";

    private const string AcceleratorKeysStatement = "core.Settings.AreBrowserAcceleratorKeysEnabled = false;";
    private const string ScriptDialogsStatement = "core.Settings.AreDefaultScriptDialogsEnabled = false;";
    private const string SaveStatement = "PerformSave(chooseNewLocation: false);";
    private const string ConfirmStatement = "bool allowed = ConfirmDiscardUnsavedChanges();";
    private const string DraftRecoveryStatement = "OfferDraftRecovery();";
    private const string PersistDraftStatement = "PersistDraftIfDirty();";

    /// <summary>
    /// A string literal assigned to <c>Filter</c>. The view source reader blanks every literal,
    /// quotes included, so the literal is the run of blanks that follows the equals sign and is
    /// itself followed by something that cannot start an operand. A real operand (an identifier, a
    /// call, a bracket) starts right after the blanks and does not match.
    /// </summary>
    private static readonly Regex LiteralFilterAssignment = new(
        @"\bFilter\s*=(?>\s+)(?![\w@$!(\[{<~-])", RegexOptions.CultureInvariant);

    /// <summary>
    /// F5 and Ctrl+R reload the host page and drop whatever the editor holds.
    /// </summary>
    [Fact]
    public void WebViewSettings_TurnOffBrowserAcceleratorKeys()
    {
        string logic = Logic(ViewFile, SettingsMember);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, AcceleratorKeysStatement),
            "browser accelerator keys are not turned off as a step of the WebView2 configuration, "
                + "so F5 reloads the editor and the diagram is gone");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, ScriptDialogsStatement),
            "default script dialogs are not turned off as a step of the WebView2 configuration");
    }

    /// <summary>
    /// The editor's explicit save must reach the disk. Recording it in a field
    /// is what made Ctrl+S a no-op for the entire life of the tool.
    /// </summary>
    [Fact]
    public void ExplicitSaveRequest_ReachesTheDisk()
    {
        string logic = Logic(ViewFile, SaveRequestMember);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, SaveStatement),
            "handling the editor's save request does not perform a save, so Ctrl+S writes nothing");
    }

    /// <summary>
    /// The shell honours <c>CanClose()</c>. Returning true unconditionally is
    /// how a tab full of unsaved work closed without a word.
    /// </summary>
    [Fact]
    public void ClosingTheTool_AsksAboutUnsavedWork()
    {
        string logic = Logic(ViewFile, CanCloseMember);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, ConfirmStatement),
            "CanClose() does not go through the unsaved-changes prompt, so closing the tool "
                + "throws the diagram away in silence");
    }

    /// <summary>
    /// A draft left by a run that did not finish must be offered where the user
    /// meets the document again: on opening it.
    /// </summary>
    /// <remarks>
    /// Found by a manual pass. The recovery was offered only from
    /// <c>Initialize</c>, for a document handed over in the tool context. The tool
    /// opens empty and the file arrives through Open or Recent, so the prompt
    /// never fired: the draft sat on disk while the user reopened the saved
    /// version and saw nothing.
    /// </remarks>
    [Fact]
    public void OpeningADocument_OffersTheDraftLeftBehind()
    {
        string logic = Logic(ViewFile, OpenDocumentMember);

        Assert.True(ViewSource.IsStatementOfTheMethodBody(logic, DraftRecoveryStatement),
            "opening a document does not offer the draft a previous run left for it, so work "
                + "kept on disk is never given back");
    }

    /// <summary>
    /// A Discard answer throws the work away, so its draft goes once the document is really
    /// left: never before the new one is read, so a cancelled dialog keeps it.
    /// </summary>
    [Fact]
    public void LeavingADocumentAfterDiscard_RemovesItsDraft()
    {
        const string discard = "DiscardAbandonedDraft(abandonsEdits, abandonedPath);";
        const string openFile = "if (!TryOpenFile(path)) return;";
        const string readTemplate = "var xml = template.TryRead();";

        string open = Logic(ViewFile, OpenDocumentMember);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, discard),
            "opening another file after Discard keeps the draft of the discarded diagram");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, openFile), "the file is no longer read first");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(open, DraftRecoveryStatement),
            "opening a document does not offer the draft left for it");
        Assert.True(
            open.IndexOf(openFile, StringComparison.Ordinal) < open.IndexOf(discard, StringComparison.Ordinal)
                && open.IndexOf(discard, StringComparison.Ordinal)
                    < open.IndexOf(DraftRecoveryStatement, StringComparison.Ordinal),
            "the draft must go after the file is read and before a recovery is offered");

        string template = Logic(ViewFile, ApplyTemplateMember);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(template, discard),
            "applying a template after Discard keeps the draft of the discarded diagram");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(template, readTemplate), "the template is no longer read first");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(template, PersistDraftStatement),
            "applying a template does not write its draft");
        Assert.True(
            template.IndexOf(readTemplate, StringComparison.Ordinal) < template.IndexOf(discard, StringComparison.Ordinal)
                && template.IndexOf(discard, StringComparison.Ordinal)
                    < template.IndexOf(PersistDraftStatement, StringComparison.Ordinal),
            "the draft must go after the template is read and before the new one is written");
    }

    /// <summary>
    /// Any entry point that marks the document dirty without waiting for a
    /// draw.io autosave event must write its recovery draft immediately.
    /// </summary>
    [Fact]
    public void DirtyEntryPoints_PersistARecoveryDraftImmediately()
    {
        string initializeLogic = Logic(ViewFile, InitializeMember);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(initializeLogic, DraftRecoveryStatement),
            "Initialize does not offer recovery of a draft left behind");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(initializeLogic, PersistDraftStatement),
            "Initialize does not persist a recovery draft when opened with unsaved content");
        Assert.True(
            initializeLogic.IndexOf(DraftRecoveryStatement, StringComparison.Ordinal)
                < initializeLogic.IndexOf(PersistDraftStatement, StringComparison.Ordinal),
            "Initialize must offer recovery of any older draft before writing the current one");

        string applyTemplateLogic = Logic(ViewFile, ApplyTemplateMember);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(applyTemplateLogic, PersistDraftStatement),
            "ApplyTemplate does not persist a recovery draft after opening an unsaved template");

        string mergeScanLogic = Logic(ViewFile, MergeScanMember);
        Assert.True(ViewSource.IsStatementOfTheMethodBody(mergeScanLogic, PersistDraftStatement),
            "MergeScanIntoDocument does not persist a recovery draft after merging a scan");
    }

    /// <summary>
    /// File dialog filters are user-facing text: they belong in the locale
    /// catalogue, not in three different English spellings across three views.
    /// </summary>
    [Fact]
    public void ToolViews_DeclareNoHardcodedFileDialogFilter()
    {
        string toolsDirectory = Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools");

        Assert.True(Directory.Exists(toolsDirectory),
            $"Tool views directory not found: {toolsDirectory}");

        foreach (string file in Directory.EnumerateFiles(toolsDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            // File dialog filters must come from the locale catalogue.
            string code = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(file));
            Assert.DoesNotMatch(LiteralFilterAssignment, code);
        }
    }

    private static string Logic(string relativePath, string signature)
    {
        return ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(ReadAppSource(relativePath)), signature);
    }

    private static string ReadAppSource(string relativePath)
    {
        string full = Path.Combine(
            ViewSource.RepoRoot(),
            "src",
            "Heimdall.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar));

        Assert.True(File.Exists(full), $"Source not found: {full}");
        return File.ReadAllText(full);
    }
}
