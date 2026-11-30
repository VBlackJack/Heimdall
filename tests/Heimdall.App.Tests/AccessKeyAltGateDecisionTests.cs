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

using System.Windows.Input;
using Heimdall.App.Behaviors;

namespace Heimdall.App.Tests;

public sealed class AccessKeyAltGateDecisionTests
{
    [Theory]
    [InlineData("d")]
    [InlineData("D")]
    [InlineData("1")]
    public void PlainCharacter_FromTheWindow_IsSwallowed(string text)
    {
        Assert.True(AccessKeyAltGateBehavior.ShouldSwallow(text, "", ModifierKeys.None, true));
        Assert.True(AccessKeyAltGateBehavior.ShouldSwallow(text, null, ModifierKeys.Shift, true));
    }

    [Fact]
    public void AltCombination_CarriedAsSystemText_IsNotSwallowed()
    {
        Assert.False(AccessKeyAltGateBehavior.ShouldSwallow("", "d", ModifierKeys.Alt, true));
        Assert.False(AccessKeyAltGateBehavior.ShouldSwallow(null, "d", ModifierKeys.Alt, true));
    }

    [Fact]
    public void AltHeldWithText_IsNotSwallowed()
    {
        Assert.False(AccessKeyAltGateBehavior.ShouldSwallow("d", "", ModifierKeys.Alt, true));
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\u001b")]
    public void EnterAndEscape_AreNotSwallowed(string text)
    {
        Assert.False(AccessKeyAltGateBehavior.ShouldSwallow(text, "", ModifierKeys.None, true));
    }

    [Fact]
    public void CharacterFromAPopupOrMenu_IsNotSwallowed()
    {
        Assert.False(AccessKeyAltGateBehavior.ShouldSwallow("d", "", ModifierKeys.None, false));
    }

    [Fact]
    public void AltGr_ReportedAsControlPlusAlt_IsAPlainCharacter()
    {
        Assert.True(AccessKeyAltGateBehavior.ShouldSwallow("d", "", ModifierKeys.Control | ModifierKeys.Alt, true));
    }
}
