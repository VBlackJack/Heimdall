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

namespace Heimdall.App.Services;

/// <summary>Locale keys of the known_hosts import picker.</summary>
public static class KnownHostsImportPickerLocaleKeys
{
    /// <summary>Title of the Open dialog.</summary>
    public const string Title = "TrustedHostKeysImportPickerTitle";

    /// <summary>Filter of the Open dialog.</summary>
    public const string Filter = "TrustedHostKeysImportPickerFilter";
}

/// <summary>
/// The picker Settings > Import known_hosts asks the file through. A seam, so that no test opens a
/// real dialog.
/// </summary>
public interface IKnownHostsImportFileDialogs
{
    /// <summary>Asks which known_hosts file to import; null when the user cancelled.</summary>
    /// <param name="defaultFilePath">The OpenSSH known_hosts path the picker starts on when it exists.</param>
    string? PickImportFile(string defaultFilePath);
}

/// <summary>The Windows Open dialog behind <see cref="IKnownHostsImportFileDialogs"/>.</summary>
public sealed class Win32KnownHostsImportFileDialogs : IKnownHostsImportFileDialogs
{
    private readonly LocalizationManager _localizer;

    /// <summary>Creates the picker with the localizer that words its title and filter.</summary>
    /// <param name="localizer">The localizer of the current language.</param>
    public Win32KnownHostsImportFileDialogs(LocalizationManager localizer)
    {
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
    }

    /// <inheritdoc />
    public string? PickImportFile(string defaultFilePath)
    {
        Microsoft.Win32.OpenFileDialog dialog = new()
        {
            Title = _localizer[KnownHostsImportPickerLocaleKeys.Title],
            Filter = _localizer[KnownHostsImportPickerLocaleKeys.Filter],
            CheckFileExists = true,
            Multiselect = false,
        };

        if (File.Exists(defaultFilePath))
        {
            dialog.FileName = defaultFilePath;
        }
        else
        {
            string? directory = Path.GetDirectoryName(defaultFilePath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                dialog.InitialDirectory = directory;
            }
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

/// <summary>
/// A picker that never asks and answers with the default file: for a caller that supplies its own import
/// delegate and has no file to choose.
/// </summary>
internal sealed class DefaultKnownHostsImportFileDialogs : IKnownHostsImportFileDialogs
{
    /// <inheritdoc />
    public string? PickImportFile(string defaultFilePath) => defaultFilePath;
}
