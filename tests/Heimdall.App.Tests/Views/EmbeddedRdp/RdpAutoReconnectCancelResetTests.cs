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
using Heimdall.App.Views;
using Heimdall.Rdp.ActiveX;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class RdpAutoReconnectCancelResetTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    // A cancel that loses the race leaves the session connected. The flag it raised must not
    // outlive that, or no later drop of the session is ever retried.
    [Fact]
    public void ASessionThatReconnectedDespiteACancel_CanReconnectAutomaticallyAgain()
    {
        RunOnStaThread(() =>
        {
            App application = new App();
            application.InitializeComponent();
            try
            {
                EmbeddedRdpView view = new EmbeddedRdpView();
                using RdpActiveXHost host = new RdpActiveXHost();
                Field("_rdpHost").SetValue(view, host);
                host.CancelAutoReconnect = true;

                typeof(EmbeddedRdpView)
                    .GetMethod("OnRdpAutoReconnected", PrivateInstance)!
                    .Invoke(view, null);

                Assert.False(host.CancelAutoReconnect);
                Field("_rdpHost").SetValue(view, null);
            }
            finally
            {
                application.Shutdown();
                application.Dispatcher.InvokeShutdown();
                ResetApplicationSingleton();
            }
        });
    }

    private static FieldInfo Field(string name)
    {
        FieldInfo? field = typeof(EmbeddedRdpView).GetField(name, PrivateInstance);
        Assert.NotNull(field);
        return field;
    }

    private static void ResetApplicationSingleton()
    {
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(System.Windows.Application).GetField("_appInstance", flags)!.SetValue(null, null);
        typeof(System.Windows.Application).GetField("_appCreatedInThisAppDomain", flags)!.SetValue(null, false);
        typeof(System.Windows.Application).GetField("_isShuttingDown", flags)!.SetValue(null, false);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        Thread thread = new Thread(() =>
        {
            try
            {
                action();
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
}
