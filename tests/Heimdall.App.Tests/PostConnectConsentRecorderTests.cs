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
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.SessionDiagnostics;

namespace Heimdall.App.Tests;

// What the recorder, the sentence and the failure stage say about post-connect commands that an
// attempt which may not ask could not have confirmed.
public sealed class PostConnectConsentRecorderTests
{
    private static async Task<LocalizationManager> LoadEnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    // Mutant: PostConnectConsentNeeded is left out of AnyNeeded.
    [Fact]
    public void TheConsentFlag_IsAQuestionTheAttemptCouldNotAsk()
    {
        BackgroundPromptRecorder recorder = new() { PostConnectConsentNeeded = true };

        Assert.True(recorder.AnyNeeded);
    }

    // Mutant: the steps hint is added to AnyNeeded.
    [Fact]
    public void TheStepsHint_IsNotAQuestionYet()
    {
        BackgroundPromptRecorder recorder = new() { PostConnectStepsPending = true };

        Assert.False(recorder.AnyNeeded);
        Assert.False(recorder.PostConnectConsentNeeded);
    }

    // Mutant: the refuser answers true, or does not record the need.
    [Fact]
    public async Task TheConsentRefuser_RecordsTheNeedAndRefuses()
    {
        BackgroundPromptRecorder recorder = new();

        bool answer = await BackgroundPrompts.PostConnectConsent(recorder)();

        Assert.False(answer);
        Assert.True(recorder.PostConnectConsentNeeded);
        Assert.False(recorder.PostConnectStepsPending);
    }

    // Mutants: the sentence is missing; it outranks the remote forward sentence.
    [Fact]
    public async Task TheNeedSentence_NamesThePostConnectCommandsAndYieldsToTheRemoteForward()
    {
        LocalizationManager localizer = await LoadEnglishAsync();
        BackgroundPromptRecorder recorder = new() { PostConnectConsentNeeded = true };

        string? sentence = BackgroundPrompts.DescribeNeed(recorder, localizer, "web01");

        Assert.Equal(localizer.Format(BackgroundPrompts.PostConnectNeedKey, "web01"), sentence);
        Assert.Contains("web01", sentence, StringComparison.Ordinal);
        Assert.Contains("post-connect", sentence, StringComparison.Ordinal);

        recorder.RemoteForwardNeeded = true;
        Assert.Equal(
            localizer.Format(BackgroundPrompts.RemoteForwardNeedKey, "web01"),
            BackgroundPrompts.DescribeNeed(recorder, localizer, "web01"));
    }

    // Mutants: no dedicated stage; the stage wins over a sign-in, an agent confirmation or a
    // remote forward the same attempt also recorded.
    [Fact]
    public void TheFailureStage_IsPostConnectOnlyWhenNothingMoreSpecificWaits()
    {
        BackgroundPromptRecorder recorder = new() { PostConnectConsentNeeded = true };
        Assert.Equal(SessionFailureStage.SshPostConnect, BackgroundPrompts.Diagnose(recorder, "m").Stage);

        recorder.RemoteForwardNeeded = true;
        Assert.Equal(SessionFailureStage.SshRemoteForward, BackgroundPrompts.Diagnose(recorder, "m").Stage);

        BackgroundPromptRecorder signIn = new() { PostConnectConsentNeeded = true, SignInNeeded = true };
        Assert.Equal(SessionFailureStage.SshAuth, BackgroundPrompts.Diagnose(signIn, "m").Stage);

        BackgroundPromptRecorder agent = new() { PostConnectConsentNeeded = true, AgentConfirmNeeded = true };
        Assert.Equal(SessionFailureStage.SshAuth, BackgroundPrompts.Diagnose(agent, "m").Stage);

        BackgroundPromptRecorder hostKey = new() { PostConnectConsentNeeded = true, HostKeyChanged = true };
        Assert.Equal(SessionFailureStage.SshHostKey, BackgroundPrompts.Diagnose(hostKey, "m").Stage);
    }
}
