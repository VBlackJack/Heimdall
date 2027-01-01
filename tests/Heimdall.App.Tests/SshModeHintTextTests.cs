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
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>What the profile editor says differs between the SSH modes.</summary>
public sealed class SshModeHintTextTests
{
    // Native OpenSSH runs the command in place of a shell, so the tab closes when it ends.
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheStartupCommandHint_SaysWhatNativeOpenSshDoesWithTheCommand(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        string hint = localizer["ServerDialogSshStartupCommandHint"];

        Assert.Contains("OpenSSH", hint, StringComparison.Ordinal);
        Assert.Contains("; exec $SHELL -l", hint, StringComparison.Ordinal);
    }
}
