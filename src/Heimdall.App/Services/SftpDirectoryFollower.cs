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

/// <summary>
/// Takes an SFTP pane to the directory its shell reports. A shell reports at every prompt, so the
/// pane moves only when the directory changes: the latest one after a quiet delay, one listing at a
/// time, and never back over a folder the user browsed to since. Used on the UI thread.
/// </summary>
internal sealed class SftpDirectoryFollower
{
    internal static readonly TimeSpan QuietDelay = TimeSpan.FromMilliseconds(300);

    private readonly Func<string?> _currentPath;
    private readonly Func<string, Task<bool>> _navigate;
    private readonly Func<TimeSpan, Task> _delay;
    private string? _pending;
    private string? _lastFollowed;
    private int _generation;
    private bool _running;
    private bool _stopped;

    /// <param name="currentPath">The folder the pane shows.</param>
    /// <param name="navigate">Lists a folder; false when another listing held the pane.</param>
    /// <param name="delay">The wait, replaced by tests.</param>
    internal SftpDirectoryFollower(
        Func<string?> currentPath,
        Func<string, Task<bool>> navigate,
        Func<TimeSpan, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(currentPath);
        ArgumentNullException.ThrowIfNull(navigate);
        _currentPath = currentPath;
        _navigate = navigate;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The navigation loop in hand, completed when there is nothing left to follow.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    internal void Follow(string path)
    {
        if (_stopped || string.IsNullOrEmpty(path))
        {
            return;
        }

        _pending = path;
        if (!_running)
        {
            Running = RunAsync();
        }
    }

    /// <summary>Forgets what was followed and what waits: the follow toggle changed.</summary>
    internal void Reset()
    {
        _generation++;
        _pending = null;
        _lastFollowed = null;
    }

    internal void Stop()
    {
        _stopped = true;
        Reset();
    }

    // No ConfigureAwait(false): the pane is read and driven on the caller's UI thread.
    private async Task RunAsync()
    {
        _running = true;
        try
        {
            while (_pending is { } path)
            {
                await _delay(QuietDelay);
                if (!string.Equals(_pending, path, StringComparison.Ordinal))
                {
                    continue;
                }

                _pending = null;
                if (string.Equals(path, _lastFollowed, StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(path, _currentPath(), StringComparison.Ordinal))
                {
                    _lastFollowed = path;
                    continue;
                }

                int generation = _generation;
                bool ran = await _navigate(path);
                if (generation != _generation)
                {
                    continue;
                }

                if (ran)
                {
                    _lastFollowed = path;
                }
                else
                {
                    // Busy: tried again, unless a newer directory arrived meanwhile.
                    _pending ??= path;
                }
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Debug(
                $"EmbeddedSFTP follow-current-directory navigation failed ({ex.GetType().Name}).");
        }
        finally
        {
            _running = false;
        }
    }
}
