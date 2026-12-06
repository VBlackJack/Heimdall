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

using Heimdall.App.ViewModels;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// Root is used only where the application handed the gate the user's setting, and an external
/// editor save reads that setting again at every save, whatever was agreed when the file opened.
/// </summary>
public sealed class SftpSudoGateUnwiredAndLiveSettingTests
{
    private const string EditedPath = "/etc/app.conf";

    [Fact]
    public async Task AGateWithNoModeProvider_IsNeverAndRefusesWithoutAsking()
    {
        int questions = 0;
        SftpSudoFallbackGate gate = new(_ =>
        {
            Interlocked.Increment(ref questions);
            return Task.FromResult(true);
        });

        SftpSudoDecision decision = await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.ExternalEditorSave, EditedPath),
            Scope());

        Assert.Equal(SftpSudoFallbackMode.Never, gate.Mode);
        Assert.Equal(SftpSudoDecision.RefusedBySetting, decision);
        Assert.Equal(0, questions);
    }

    [Fact]
    public async Task AGateWhoseProviderIsRemoved_ReturnsToNever()
    {
        SftpSudoFallbackGate gate = new(_ => Task.FromResult(true));
        gate.SetModeProvider(() => SftpSudoFallbackMode.Automatic);
        Assert.Equal(SftpSudoFallbackMode.Automatic, gate.Mode);

        gate.SetModeProvider(null);

        Assert.Equal(SftpSudoDecision.RefusedBySetting, await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.ExternalEditorSave, EditedPath), Scope()));
    }

    [Fact]
    public async Task ASettingThatBecomesNever_RefusesASaveOfAScopeThatWasAlreadyAnswered()
    {
        SftpSudoFallbackMode mode = SftpSudoFallbackMode.Ask;
        SftpSudoFallbackGate gate = new(_ => Task.FromResult(true));
        gate.SetModeProvider(() => mode);
        SftpSudoConsentScope scope = Scope();

        SftpSudoDecision atOpen = await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.EditOpen, EditedPath), scope);
        Assert.Equal(SftpSudoDecision.AllowedAfterQuestion, atOpen);

        mode = SftpSudoFallbackMode.Never;
        SftpSudoDecision atSave = await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.ExternalEditorSave, EditedPath), scope);

        Assert.Equal(SftpSudoDecision.RefusedBySetting, atSave);
    }

    [Fact]
    public async Task ASettingThatMovesFromAutomaticToAsk_AsksOnceAtTheSaveAndThenReusesTheAnswer()
    {
        SftpSudoFallbackMode mode = SftpSudoFallbackMode.Automatic;
        int questions = 0;
        SftpSudoFallbackGate gate = new(_ =>
        {
            Interlocked.Increment(ref questions);
            return Task.FromResult(true);
        });
        gate.SetModeProvider(() => mode);
        SftpSudoConsentScope scope = Scope();

        Assert.Equal(
            SftpSudoDecision.Allowed,
            await gate.DecideAsync(new SftpSudoRequest(SftpRootActKind.EditOpen, EditedPath), scope));

        mode = SftpSudoFallbackMode.Ask;
        SftpSudoDecision first = await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.ExternalEditorSave, EditedPath), scope);
        SftpSudoDecision second = await gate.DecideAsync(
            new SftpSudoRequest(SftpRootActKind.ExternalEditorSave, EditedPath), scope);

        Assert.Equal(SftpSudoDecision.AllowedAfterQuestion, first);
        Assert.Equal(SftpSudoDecision.Allowed, second);
        Assert.Equal(1, questions);
    }

    private static SftpSudoConsentScope Scope()
        => new(SftpRootActKind.EditOpen, SftpSudoScopeKind.EditSession);
}
