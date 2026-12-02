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

using Heimdall.App.ViewModels.Session;

namespace Heimdall.App.Tests;

/// <summary>
/// The kept-edit notice reads as its own sentence: after ". " following the connected text,
/// after a single space when the text before it already ends with a period.
/// </summary>
public sealed class SessionCoordinatorConnectedTextSeparatorTests
{
    private const string Connected = "Connected to: srv01";
    private const string Notice = "1 unsaved edit was kept, encrypted, on this computer.";

    [Fact]
    public void TheNotice_FollowsTheConnectedTextAfterAPeriodAndASpace()
        => Assert.Equal(
            "Connected to: srv01. " + Notice,
            SessionCoordinator.ComposeConnectedText(Connected, null, Notice));

    [Fact]
    public void TheNotice_FollowsAWarningThatEndsWithAPeriod_AfterASingleSpace()
        => Assert.Equal(
            "Connected to: srv01 Port forward failed. " + Notice,
            SessionCoordinator.ComposeConnectedText(Connected, "Port forward failed.", Notice));

    [Fact]
    public void TheNotice_FollowsAWarningWithoutAPeriod_AfterAPeriodAndASpace()
        => Assert.Equal(
            "Connected to: srv01 Port forward failed. " + Notice,
            SessionCoordinator.ComposeConnectedText(Connected, "Port forward failed", Notice));

    [Fact]
    public void TheWarning_StillFollowsTheConnectedTextAfterASingleSpace()
        => Assert.Equal(
            "Connected to: srv01 Port forward failed.",
            SessionCoordinator.ComposeConnectedText(Connected, "Port forward failed.", null));
}
