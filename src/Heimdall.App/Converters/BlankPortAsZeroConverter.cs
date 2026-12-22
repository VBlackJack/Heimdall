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

using System.Globalization;
using System.Windows.Data;

namespace Heimdall.App.Converters;

/// <summary>
/// Binds an optional port, where 0 means none, to a text box. An emptied box is 0; without this
/// the binding refuses the empty text and the port that was just erased stays saved.
/// The source's 0 comes straight back to the box, so the converter remembers that the box was
/// empty and leaves it so: rewriting "0" under the caret would turn a retyped 1080 into 10800.
/// That memory is per box, hence x:Shared="False" on the resource.
/// </summary>
public sealed class BlankPortAsZeroConverter : IValueConverter
{
    private bool _emptied;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => _emptied && value is 0 ? string.Empty : System.Convert.ToString(value, culture);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        _emptied = value is string text && string.IsNullOrWhiteSpace(text);
        return _emptied ? 0 : value;
    }
}
