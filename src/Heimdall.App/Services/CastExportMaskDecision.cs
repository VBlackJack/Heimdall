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

namespace Heimdall.App.Services;

/// <summary>What the user decided when asked how to export a .cast recording.</summary>
public enum CastExportMaskChoice
{
    /// <summary>Export with detected secrets redacted.</summary>
    Mask,

    /// <summary>Export the recording as captured, secrets included. Only an explicit pick lands here.</summary>
    Unmasked,

    /// <summary>Do not export; the recording is discarded.</summary>
    Cancel
}

/// <summary>
/// Owns the answers offered when a .cast recording is exported and maps the index the dialog
/// returns back to a decision. Anything that is not an explicit pick of one of the two export
/// answers (Escape, window close, the cancel button, an unexpected index) is a cancel, so an
/// export can never go out unmasked by accident.
/// </summary>
public static class CastExportMaskDecision
{
    /// <summary>Index of the "Mask secrets" answer; also the default button.</summary>
    public const int MaskIndex = 0;

    /// <summary>Index of the "Export unmasked" answer.</summary>
    public const int UnmaskedIndex = 1;

    /// <summary>The answers in display order, localized through <paramref name="localize"/>.</summary>
    public static IReadOnlyList<string> Choices(Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(localize);
        return
        [
            localize("CastRecordMaskChoiceMask"),
            localize("CastRecordMaskChoiceUnmasked")
        ];
    }

    /// <summary>Maps the index returned by the choice dialog to a decision.</summary>
    public static CastExportMaskChoice FromChoice(int? selectedIndex) => selectedIndex switch
    {
        MaskIndex => CastExportMaskChoice.Mask,
        UnmaskedIndex => CastExportMaskChoice.Unmasked,
        _ => CastExportMaskChoice.Cancel
    };
}
