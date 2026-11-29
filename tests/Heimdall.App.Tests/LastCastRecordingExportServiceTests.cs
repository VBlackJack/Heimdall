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
using Heimdall.Core.Localization;
using Xunit;
using static Heimdall.App.Tests.MaskedCopyTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// "Export the last recording": the kept recording goes through the masked export prompt, and
/// cancelling it keeps the recording.
/// </summary>
public sealed class LastCastRecordingExportServiceTests
{
    /// <summary>Answers the choice prompt with <see cref="Answer"/> and records what it was asked.</summary>
    public class ChoiceRecordingDialog : DispatchProxy
    {
        public int? Answer { get; set; }

        public List<(string Message, int DefaultIndex)> Prompts { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowChoiceAsync) && args is not null)
            {
                Prompts.Add(((string)args[1]!, (int)args[3]!));
                return Task.FromResult(Answer);
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private sealed record Rig(
        LastCastRecordingExportService Service,
        LastCastRecordingStore Store,
        ChoiceRecordingDialog Dialog,
        LocalizationManager Localizer,
        List<string> Statuses);

    private static async Task<Rig> CreateAsync(int? answer, bool keepOne = true)
    {
        LocalizationManager localizer = await LocalizerAsync();
        IDialogService proxy = DispatchProxy.Create<IDialogService, ChoiceRecordingDialog>();
        var dialog = (ChoiceRecordingDialog)(object)proxy;
        dialog.Answer = answer;
        var store = new LastCastRecordingStore();
        if (keepOne)
        {
            store.Keep(LastCastRecordingStoreTests.Stopped(), "web-01");
        }

        var statuses = new List<string>();
        var service = new LastCastRecordingExportService(proxy, localizer, store, statuses.Add);
        return new Rig(service, store, dialog, localizer, statuses);
    }

    [Fact]
    public async Task TheExportPrompt_DefaultsToMasking_AndUsesTheKeptRecordingMessage()
    {
        Rig rig = await CreateAsync(answer: null);

        await rig.Service.StartAsync();

        (string message, int defaultIndex) = Assert.Single(rig.Dialog.Prompts);
        Assert.Equal(CastExportMaskDecision.MaskIndex, defaultIndex);
        Assert.Equal(rig.Localizer["CastKeptPromptMessage"], message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(7)]
    public async Task CancellingThePrompt_KeepsTheRecording_AndSaysSo(int? answer)
    {
        Rig rig = await CreateAsync(answer);
        KeptCastRecording kept = rig.Store.Current!;

        await rig.Service.StartAsync();

        Assert.Same(kept, rig.Store.Current);
        Assert.Equal(rig.Localizer["CastKeptExportCancelled"], Assert.Single(rig.Statuses));
        Assert.True(rig.Service.CanRun());
    }

    [Fact]
    public async Task WithNothingKept_ThereIsNothingToRun_AndNoPromptIsShown()
    {
        Rig rig = await CreateAsync(answer: CastExportMaskDecision.MaskIndex, keepOne: false);

        Assert.False(rig.Service.CanRun());
        await rig.Service.StartAsync();

        Assert.Empty(rig.Dialog.Prompts);
        Assert.Empty(rig.Statuses);
    }
}
