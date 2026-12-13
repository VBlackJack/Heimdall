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
using Heimdall.App.Tests.Fakes;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A change the Markdown editor still holds for one note never lands in another: the note is
/// flushed before it is left, and a change made under a replaced content is dropped.
/// </summary>
public sealed class NotesEditorPendingChangeTests
{
    private const string SolutionFile = "Heimdall.slnx";
    private const string AlphaLoaded = "# Alpha\nalpha";
    private const string AlphaTypedLate = "# Alpha\nalpha typed just before the switch";
    private const string BetaLoaded = "# Beta\nbeta";

    [Fact]
    public async Task OpenOtherNote_FlushesTheEditorIntoTheFirstNote_BeforeTheSecondLoads()
    {
        (FakeNotesStorage storage, NotesToolViewModel vm, string alpha, string beta) = await OpenAlphaAsync();
        string? openWhenFlushed = null;
        vm.PendingEditorFlush = () =>
        {
            // What the editor answers to the flush: the text typed inside its debounce window.
            openWhenFlushed = vm.CurrentNotePath;
            vm.TryApplyEditorMarkdown(AlphaTypedLate);
            return Task.CompletedTask;
        };

        await vm.OpenNoteCommand.ExecuteAsync(beta);

        Assert.Equal(alpha, openWhenFlushed);
        Assert.Equal(AlphaTypedLate, await storage.LoadNoteAsync(alpha));
        Assert.Equal(BetaLoaded, await storage.LoadNoteAsync(beta));
        Assert.Equal(beta, vm.CurrentNotePath);
        Assert.Equal(BetaLoaded, vm.CurrentMarkdown);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task AFlushThatThrows_DoesNotStopTheSwitch()
    {
        (_, NotesToolViewModel vm, _, string beta) = await OpenAlphaAsync();
        vm.PendingEditorFlush = () => throw new InvalidOperationException("editor gone");

        await vm.OpenNoteCommand.ExecuteAsync(beta);

        Assert.Equal(beta, vm.CurrentNotePath);
    }

    [Fact]
    public void AChangeWithAStaleRevision_IsNotTaken()
    {
        MilkdownMessageGate gate = new();
        long alphaRevision = gate.NextRevision();
        long betaRevision = gate.NextRevision();

        Assert.False(gate.IsCurrent(alphaRevision));
        Assert.True(gate.IsCurrent(betaRevision));
    }

    [Fact]
    public void AChangeWithoutARevision_IsNotTaken()
    {
        MilkdownMessageGate gate = new();
        gate.NextRevision();

        Assert.False(gate.IsCurrent(null));
    }

    [Fact]
    public async Task AFlush_EndsWhenTheEditorAnswersItsRequestId_AndNotBefore()
    {
        MilkdownMessageGate gate = new();
        (long requestId, Task<bool> answered) = gate.BeginFlush();

        Assert.False(gate.CompleteFlush(requestId + 1));
        Assert.False(gate.CompleteFlush(null));
        Assert.False(answered.IsCompleted);

        Assert.True(gate.CompleteFlush(requestId));
        Assert.True(await answered);
        Assert.False(gate.CompleteFlush(requestId));
    }

    [Fact]
    public async Task AnUnansweredFlush_EndsFalse_WhenAbandoned()
    {
        MilkdownMessageGate gate = new();
        (long first, Task<bool> firstAnswered) = gate.BeginFlush();
        (_, Task<bool> secondAnswered) = gate.BeginFlush();

        gate.Abandon(first);
        gate.AbandonAll();

        Assert.False(await firstAnswered);
        Assert.False(await secondAnswered);
    }

    [Fact]
    public void TheFlushWait_IsBounded()
    {
        Assert.True(MilkdownEditorControl.FlushTimeout > TimeSpan.Zero);
        Assert.True(MilkdownEditorControl.FlushTimeout <= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void TheShippedMilkdownBundle_CarriesTheFlushAndRevisionProtocol()
    {
        string bundlePath = Path.Combine(
            RepositoryRoot(), "src", "Heimdall.App", "Assets", "milkdown", "index.html");
        Assert.True(File.Exists(bundlePath), $"Missing shipped Milkdown bundle: {bundlePath}");

        string bundle = File.ReadAllText(bundlePath);
        Assert.Contains("case\"flush\":", bundle, StringComparison.Ordinal);
        Assert.Contains(".requestId=", bundle, StringComparison.Ordinal);
        Assert.Contains(".revision=", bundle, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, SolutionFile)))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException(
            $"Cannot find repository root containing {SolutionFile} from test binary directory: {AppContext.BaseDirectory}");
    }

    private static async Task<(FakeNotesStorage Storage, NotesToolViewModel Vm, string Alpha, string Beta)> OpenAlphaAsync()
    {
        var storage = new FakeNotesStorage(
            Path.Combine(Path.GetTempPath(), $"heimdall-notes-fake-{Guid.NewGuid():N}"),
            new FakeNoteSeed("alpha.md", AlphaLoaded),
            new FakeNoteSeed("beta.md", BetaLoaded));
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var vm = new NotesToolViewModel(storage, localizer, new FakeUiDispatcher());
        await vm.InitializeAsync();
        string[] paths = storage.Paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        await vm.ReloadAsync(paths[0]);
        return (storage, vm, paths[0], paths[1]);
    }
}
