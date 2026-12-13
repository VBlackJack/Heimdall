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
/// Production <see cref="IApplicationLifecycle"/> that shuts the WPF application down on the
/// UI thread.
/// </summary>
internal sealed class ApplicationLifecycle : IApplicationLifecycle
{
    /// <inheritdoc />
    public async Task<bool> ConfirmExitAsync()
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        if (application?.MainWindow is not Heimdall.App.MainWindow window)
        {
            return true;
        }

        return await application.Dispatcher.InvokeAsync(() => window.ConfirmExitForShutdownAsync()).Task.Unwrap();
    }

    /// <inheritdoc />
    public void AbandonExit()
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        if (application?.MainWindow is not Heimdall.App.MainWindow window)
        {
            return;
        }

        application.Dispatcher.Invoke(window.AbandonExitForShutdown);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The update install used to skip straight to <see cref="RequestShutdown"/>, whose
    /// shutting-down flag makes the main window's close pass return before it saves
    /// anything: a user who edited settings and installed from the same screen came
    /// back to their edits gone, the tree collapsed and the window moved.
    /// </remarks>
    public async Task PersistStateAsync()
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        if (application?.MainWindow is not Heimdall.App.MainWindow window)
        {
            return;
        }

        await application.Dispatcher.InvokeAsync(() => window.PersistStateForShutdownAsync()).Task.Unwrap();
    }

    public void RequestShutdown()
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        application?.Dispatcher.Invoke(() => RunShutdownSequence(
            () =>
            {
                if (application is Heimdall.App.App app)
                {
                    app.IsShuttingDown = true;
                }
            },
            application.Shutdown));
    }

    internal static void RunShutdownSequence(Action markShutdownConfirmed, Action requestShutdown)
    {
        ArgumentNullException.ThrowIfNull(markShutdownConfirmed);
        ArgumentNullException.ThrowIfNull(requestShutdown);

        markShutdownConfirmed();
        requestShutdown();
    }
}
