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

namespace Heimdall.Core.Localization;

/// <summary>
/// A translated text that keeps the way it was built, so that it can be built again after the
/// language changes.
/// </summary>
/// <remarks>
/// <para>A text already on screen, or already stored in a result, does not follow a language change
/// if only the finished string is kept: it has to be written again in the new language. This keeps
/// the recipe instead, and renders it at each read.</para>
/// <para>The first rendering happens at construction, so that a recipe that cannot be rendered
/// fails where the text is produced, as a plain string would, and not later in whatever reads it,
/// for example a language refresh.</para>
/// <para>A recipe must capture values, not objects that change afterwards: it has to say the same
/// thing about the same event each time.</para>
/// </remarks>
public sealed class LocalizedText
{
    private readonly Func<string> _render;
    private string _lastGood;

    /// <summary>
    /// Keeps <paramref name="render"/> and renders it once; any exception it throws goes through.
    /// </summary>
    /// <param name="render">Builds the text in the current language.</param>
    /// <exception cref="ArgumentNullException">The recipe or the text it gives is null.</exception>
    public LocalizedText(Func<string> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _lastGood = Render();
    }

    /// <summary>
    /// The text in the current language. When the recipe now throws <see cref="FormatException"/>,
    /// which a broken template of the new language does, the last good text is given instead: a
    /// text in the previous language is better than a failed refresh.
    /// </summary>
    public string Value
    {
        get
        {
            try
            {
                _lastGood = Render();
            }
            catch (FormatException)
            {
                // The last good text stays.
            }

            return _lastGood;
        }
    }

    /// <summary>A text that is not a translation, and therefore never changes.</summary>
    /// <param name="text">The text to give at each read.</param>
    /// <exception cref="ArgumentNullException">The text is null.</exception>
    public static LocalizedText Fixed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new LocalizedText(() => text);
    }

    /// <inheritdoc cref="Value"/>
    public override string ToString() => Value;

    private string Render()
    {
        string text = _render();
        ArgumentNullException.ThrowIfNull(text);
        return text;
    }
}
