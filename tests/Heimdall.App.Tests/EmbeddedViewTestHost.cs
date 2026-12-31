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
using System.Runtime.ExceptionServices;

namespace Heimdall.App.Tests;

/// <summary>Builds an embedded session view on its own STA thread under a real application.</summary>
internal static class EmbeddedViewTestHost
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run<TView>(Action<TView> action)
        where TView : new()
    {
        Exception? captured = null;
        Thread thread = new Thread(() =>
        {
            try
            {
                App application = new App();
                application.InitializeComponent();
                try
                {
                    action(new TView());
                }
                finally
                {
                    application.Shutdown();
                    application.Dispatcher.InvokeShutdown();
                    ResetApplicationSingleton();
                }
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    public static object? Invoke<TView>(TView view, string name, params object?[] arguments)
    {
        MethodInfo? method = typeof(TView).GetMethod(name, PrivateInstance);
        Assert.NotNull(method);
        return method.Invoke(view, arguments);
    }

    public static void Set<TView>(TView view, string name, object? value)
    {
        FieldInfo? field = typeof(TView).GetField(name, PrivateInstance);
        Assert.NotNull(field);
        field.SetValue(view, value);
    }

    private static void ResetApplicationSingleton()
    {
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(System.Windows.Application).GetField("_appInstance", flags)!.SetValue(null, null);
        typeof(System.Windows.Application).GetField("_appCreatedInThisAppDomain", flags)!.SetValue(null, false);
        typeof(System.Windows.Application).GetField("_isShuttingDown", flags)!.SetValue(null, false);
    }
}
