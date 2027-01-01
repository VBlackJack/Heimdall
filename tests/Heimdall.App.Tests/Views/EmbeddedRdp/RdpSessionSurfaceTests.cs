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
using System.Windows;
using Heimdall.App.Services;
using Heimdall.App.Views;
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.Configuration;
using Heimdall.Rdp.ActiveX;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class RdpSessionSurfaceTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private const string ConnectMember = "private void RunConnectAttempt(int attempt)";

    // Cancelling during the certificate check shows the reconnect overlay before the question is
    // withdrawn. The native surface paints over WPF, so giving it back would cover the overlay.
    [Fact]
    public void WithdrawingTheCertificateQuestionLeavesTheReconnectOverlayUncovered()
    {
        WithView(view =>
        {
            Element(view, "ReconnectOverlay").Visibility = Visibility.Visible;
            Element(view, "FormsHost").Visibility = Visibility.Collapsed;

            Invoke(view, "HideCertificatePrompt");

            Assert.Equal(Visibility.Collapsed, Element(view, "FormsHost").Visibility);
        });
    }

    // A tab laid out after a fullscreen toggle decides the scaling of a picked size again.
    [Fact]
    public void LayingThePaneOutAgainRestoresTheScalingOfAPickedSize()
    {
        WithView(view =>
        {
            using RdpActiveXHost host = new RdpActiveXHost();
            host.InitialSmartSizing = false;
            Set(view, "_rdpHost", host);
            Set(view, "_server", new ServerProfileDto
            {
                RdpDynamicResolution = false,
                RdpResolutionMode = RdpResolutionMode.Fixed,
                RdpFixedWidth = 1600,
                RdpFixedHeight = 900
            });
            Set(view, "_sessionResolutionPick", new ResolutionChoice(ResolutionChoiceKind.Fixed, 1600, 900));

            Invoke(
                view,
                "OnSurfaceContainerSizeChanged",
                view,
                RuntimeHelpers.GetUninitializedObject(typeof(SizeChangedEventArgs)));

            Assert.True(host.InitialSmartSizing);
            Set(view, "_rdpHost", null);
        });
    }

    // Project rule: a log line never tells whether a password is stored.
    [Fact]
    public void TheConnectLogLinesDoNotMentionAPassword()
        => Assert.DoesNotMatch("\"EmbeddedRDP [^\"]*password", ViewSource.HandlerBody(ConnectMember));

    // The user has to type when the saved password is withheld: the longer watchdog stage
    // that the automatic sign-in arms has to be armed for them too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWithheldRefusedPasswordArmsTheCredentialWaitStage(bool awaitingTypedSignIn)
    {
        WithView(view =>
        {
            Invoke(view, "WaitForTypedSignIn", awaitingTypedSignIn);

            FieldInfo? field = typeof(EmbeddedRdpView)
                .GetField("_watchdogCredentialWaitActive", PrivateInstance);
            Assert.NotNull(field);
            Assert.Equal(awaitingTypedSignIn, field.GetValue(view));
        });
    }

    // The prompt of a gateway profile can be the gateway's, and the saved secret is the
    // target's: nothing watches for it. The longer stage is armed by the connect attempt, once,
    // so the starter leaves the watchdog alone.
    [Fact]
    public void AGatewayProfileStartsNoPromptWatcher()
    {
        WithView(view =>
        {
            Set(view, "_server", new ServerProfileDto
            {
                RemoteServer = "gateway.invalid",
                RdpGateway = "gateway.invalid"
            });
            CancellationTokenSource earlier = new CancellationTokenSource();
            CancellationToken earlierToken = earlier.Token;
            Set(view, "_autofillCts", earlier);
            FieldInfo state = Field("_autofillState");
            state.SetValue(view, Enum.Parse(state.FieldType, "TimedOut"));

            try
            {
                Invoke(view, "StartCredentialAutofill", "placeholder", "gateway.invalid");

                Assert.True(earlierToken.IsCancellationRequested);
                Assert.Null(Field("_autofillCts").GetValue(view));
                Assert.Null(Field("_autofillRetryContext").GetValue(view));
                Assert.Equal(false, Field("_autofillAttemptInFlight").GetValue(view));
                Assert.Equal(false, Field("_watchdogCredentialWaitActive").GetValue(view));
                Assert.Equal("None", state.GetValue(view)?.ToString());
            }
            finally
            {
                // A watcher started by mistake must not outlive the test.
                Invoke(view, "CancelAutofill");
            }
        });
    }

    private static FieldInfo Field(string name)
    {
        FieldInfo? field = typeof(EmbeddedRdpView).GetField(name, PrivateInstance);
        Assert.NotNull(field);
        return field;
    }

    private static FrameworkElement Element(EmbeddedRdpView view, string name)
        => Assert.IsAssignableFrom<FrameworkElement>(view.FindName(name));

    private static void Invoke(EmbeddedRdpView view, string name, params object?[] arguments)
    {
        MethodInfo? method = typeof(EmbeddedRdpView).GetMethod(name, PrivateInstance);
        Assert.NotNull(method);
        method.Invoke(view, arguments);
    }

    private static void Set(EmbeddedRdpView view, string name, object? value)
    {
        FieldInfo? field = typeof(EmbeddedRdpView).GetField(name, PrivateInstance);
        Assert.NotNull(field);
        field.SetValue(view, value);
    }

    private static void WithView(Action<EmbeddedRdpView> action) => RunOnStaThread(() =>
    {
        App application = new App();
        application.InitializeComponent();
        try
        {
            action(new EmbeddedRdpView());
        }
        finally
        {
            application.Shutdown();
            application.Dispatcher.InvokeShutdown();
            ResetApplicationSingleton();
        }
    });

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
