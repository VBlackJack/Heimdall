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
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class RdpRefusedPasswordMemoryTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private const int BadCredentialsReason = 2055;

    private const int SocketClosedReason = 264;

    // Stands for the protector: the same clear text seals to a different string every time.
    private static string? Unprotect(string? sealedValue) => sealedValue?.Split(':')[0];

    [Fact]
    public void TheRefusedPasswordIsWithheldOnce()
    {
        RdpRefusedPasswordMemory memory = new();
        memory.Remember("profile", "old:1");

        Assert.True(memory.TakeRefusal("profile", "old:1", Unprotect));
        Assert.False(memory.TakeRefusal("profile", "old:1", Unprotect));
    }

    [Fact]
    public void TheSamePasswordSealedAgainIsStillTheRefusedOne()
    {
        RdpRefusedPasswordMemory memory = new();
        memory.Remember("profile", "old:1");

        Assert.True(memory.TakeRefusal("profile", "old:2", Unprotect));
    }

    [Fact]
    public void ANewPasswordIsSent()
    {
        RdpRefusedPasswordMemory memory = new();
        memory.Remember("profile", "old:1");

        Assert.False(memory.TakeRefusal("profile", "new:1", Unprotect));
    }

    [Fact]
    public void AnotherProfileIsNotConcerned()
    {
        RdpRefusedPasswordMemory memory = new();
        memory.Remember("profile", "old:1");

        Assert.False(memory.TakeRefusal("other", "old:1", Unprotect));
    }

    [Theory]
    [InlineData(BadCredentialsReason, true, true)]
    [InlineData(BadCredentialsReason, false, false)]
    [InlineData(SocketClosedReason, true, false)]
    public void ADisconnectRecordsARefusalOnlyForAStoredPasswordThatWasSentAndRefused(
        int reason,
        bool storedPasswordSent,
        bool expected)
    {
        ServerProfileDto server = new()
        {
            Id = Guid.NewGuid().ToString(),
            RdpPasswordEncrypted = "old:1"
        };

        RunOnStaThread(() =>
        {
            App application = new App();
            application.InitializeComponent();
            try
            {
                EmbeddedRdpView view = new EmbeddedRdpView();
                Set(view, "_server", server);
                Set(view, "_sentStoredPassword", storedPasswordSent ? "old:1" : null);

                typeof(EmbeddedRdpView)
                    .GetMethod("OnRdpDisconnected", PrivateInstance)!
                    .Invoke(view, [reason]);
            }
            finally
            {
                application.Shutdown();
                application.Dispatcher.InvokeShutdown();
                ResetApplicationSingleton();
            }
        });

        Assert.Equal(
            expected,
            RdpRefusedPasswordMemory.Shared.TakeRefusal(server.InventoryProfileId, "old:1", Unprotect));
    }

    private static void Set(EmbeddedRdpView view, string name, object? value)
    {
        FieldInfo? field = typeof(EmbeddedRdpView).GetField(name, PrivateInstance);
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
