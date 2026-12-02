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

using Heimdall.Core.Localization;

namespace Heimdall.App.Services;

/// <summary>
/// The picker the recovered edits dialog saves through: where to write a kept edit. A seam, so that
/// no test opens a real dialog and so that a test can hold the answer back.
/// </summary>
public interface IRecoveredEditFileDialogs
{
    /// <summary>Asks where to write a kept edit; null when the user cancelled.</summary>
    /// <param name="suggestedFileName">The file name offered first.</param>
    Task<string?> PickSaveTargetAsync(string suggestedFileName);
}

/// <summary>The Windows picker behind <see cref="IRecoveredEditFileDialogs"/>.</summary>
public sealed class Win32RecoveredEditFileDialogs : IRecoveredEditFileDialogs
{
    private readonly LocalizationManager _localizer;

    /// <summary>Creates the picker with the localizer that words its title and filter.</summary>
    /// <param name="localizer">The localizer of the current language.</param>
    public Win32RecoveredEditFileDialogs(LocalizationManager localizer)
    {
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
    }

    /// <inheritdoc />
    public Task<string?> PickSaveTargetAsync(string suggestedFileName)
    {
        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            Title = _localizer[RecoveredEditLocaleKeys.SavePickerTitle],
            Filter = _localizer[RecoveredEditLocaleKeys.SavePickerFilter],
            FileName = suggestedFileName,
            OverwritePrompt = true,
        };
        return Task.FromResult(dialog.ShowDialog() == true ? dialog.FileName : null);
    }
}
