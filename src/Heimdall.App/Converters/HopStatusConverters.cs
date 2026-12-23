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
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Heimdall.App.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.Converters;

/// <summary>
/// Maps a <see cref="HopStatus"/> to the corresponding status brush.
/// </summary>
public sealed class HopStatusToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not HopStatus status)
        {
            return DependencyProperty.UnsetValue;
        }

        var resourceKey = status switch
        {
            HopStatus.Destination => "SuccessTextBrush",
            HopStatus.Timeout => "WarningTextBrush",
            _ => "TextSecondaryBrush",
        };

        return Application.Current?.TryFindResource(resourceKey) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Maps a <see cref="HopStatus"/> to the localized status text.
/// </summary>
/// <remarks>
/// As a multi-value converter it takes the status first. The values after it are not read: they
/// are there so that a change to one, a locale string in practice, converts the status again. A
/// binding on the status alone would keep the text of the previous language.
/// </remarks>
public sealed class HopStatusToTextConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => Convert(values is { Length: > 0 } ? values[0] : null, targetType, parameter, culture);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not HopStatus status)
        {
            return string.Empty;
        }

        var key = status switch
        {
            HopStatus.Destination => "ToolTraceStatusDestination",
            HopStatus.Timeout => "ToolTraceStatusTimeout",
            _ => "ToolTraceStatusReply",
        };

        return LocalizationSource.Instance[key];
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Names a hop row from the row format, the hop, the address and the status, in that order. The
/// status is worded here, at each conversion, so that the name follows the language of the format.
/// </summary>
public sealed class HopAccessibleRowNameConverter : IMultiValueConverter
{
    private const int StatusIndex = 3;

    private static readonly HopStatusToTextConverter StatusText = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        object[] worded = [.. values];
        if (worded.Length > StatusIndex)
        {
            worded[StatusIndex] = StatusText.Convert(worded[StatusIndex], typeof(string), parameter, culture);
        }

        return AccessibleRowNameConverter.Format(worded, culture);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
