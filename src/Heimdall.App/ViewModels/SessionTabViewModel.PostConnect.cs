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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Heimdall.App.ViewModels;

public partial class SessionTabViewModel
{
    [ObservableProperty]
    private bool _isPostConnectRunning;

    [ObservableProperty]
    private string _postConnectProgressText = string.Empty;

    [ObservableProperty]
    private string _postConnectTooltip = string.Empty;

    private Action? _cancelPostConnectAction;

    // Several panes of one tab can each run a sequence; they share the tab's indicator. UI thread only.
    private readonly List<Action> _postConnectRuns = [];

    public void SetPostConnectState(bool isRunning, string progressText, string tooltip, Action? cancelAction = null)
    {
        IsPostConnectRunning = isRunning;
        PostConnectProgressText = progressText;
        PostConnectTooltip = tooltip;
        _cancelPostConnectAction = cancelAction;
        CancelPostConnectCommand.NotifyCanExecuteChanged();
    }

    public void ClearPostConnectState()
    {
        SetPostConnectState(false, string.Empty, string.Empty, null);
    }

    /// <summary>Adds a sequence to those the indicator and its Cancel button stand for.</summary>
    internal void BeginPostConnectRun(Action cancel) => _postConnectRuns.Add(cancel);

    /// <summary>Removes a sequence.</summary>
    /// <returns>True when it was the last one, so the indicator has nothing left to show.</returns>
    internal bool EndPostConnectRun(Action cancel)
        => _postConnectRuns.Remove(cancel) && _postConnectRuns.Count == 0;

    partial void OnIsPostConnectRunningChanged(bool value)
    {
        CancelPostConnectCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCancelPostConnect))]
    private void CancelPostConnect()
    {
        Action?[] cancels = _postConnectRuns.Count > 0 ? [.. _postConnectRuns] : [_cancelPostConnectAction];
        foreach (Action? cancel in cancels)
        {
            try
            {
                cancel?.Invoke();
            }
            catch (ObjectDisposedException)
            {
                // The post-connect sequence may have completed after CanExecute was evaluated.
            }
        }
    }

    private bool CanCancelPostConnect() => IsPostConnectRunning && _cancelPostConnectAction is not null;
}
