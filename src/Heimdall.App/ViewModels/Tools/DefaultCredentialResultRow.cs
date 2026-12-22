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

using System.ComponentModel;
using System.Windows.Media;
using Heimdall.Core.Security;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// One row of the default-credential results. Its texts are written again in place on a language
/// change: new rows would lose the selection.
/// </summary>
internal sealed class DefaultCredentialResultRow : INotifyPropertyChanged
{
    private readonly CredTestResultDto _result;

    public DefaultCredentialResultRow(CredTestResultDto result, string displayPassword, Brush statusBrush)
    {
        _result = result ?? throw new ArgumentNullException(nameof(result));
        DisplayPassword = displayPassword;
        StatusBrush = statusBrush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Service => _result.Service;

    public int Port => _result.Port;

    public string Username => _result.Username;

    public string DisplayPassword { get; }

    public Brush StatusBrush { get; }

    public string StatusText { get; private set; } = string.Empty;

    public string Detail { get; private set; } = string.Empty;

    /// <summary>Writes the status and the detail of the row in the current language.</summary>
    public void Localize(Func<string, string> localize)
    {
        StatusText = DefaultCredentialEngine.StatusToLabel(_result.Status, localize);
        Detail = DefaultCredentialEngine.ResultDetail(_result, localize);

        // An empty name tells the bindings that every property may have changed.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
