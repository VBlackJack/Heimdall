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

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using ICSharpCode.AvalonEdit;

namespace Heimdall.App.Tests;

/// <summary>
/// Runs a Notes view without its markup, which needs the application: only the fields the
/// exercised member reads are set.
/// </summary>
internal static class NotesToolViewTestHost
{
    internal static NotesToolView BuildBareView(NotesToolViewModel vm)
    {
        var view = (NotesToolView)RuntimeHelpers.GetUninitializedObject(typeof(NotesToolView));
        SetField(view, "_vm", vm);
        SetField(view, "_saveTimer", new DispatcherTimer());
        SetField(view, "Editor", new TextEditor());
        return view;
    }

    internal static void SetField(NotesToolView view, string name, object value) =>
        typeof(NotesToolView)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(view, value);

    internal static void RunOnStaDispatcher(Func<Task> body)
    {
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });

            Dispatcher.Run();
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
