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
using System.Windows.Threading;
using Heimdall.App.Views;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The health panel stops saying that it retries, and stops showing readings, once the session it
/// was polling has ended.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class EmbeddedSshViewHealthSessionEndTests
{
    // No localizer in this view: a text is its locale key.
    private const string NoAnswerKey = "HealthPanelNoAnswer";
    private const string SessionEndedKey = "HealthPanelSessionEnded";

    [Fact]
    public void ADisconnectAfterATimedOutReading_NoLongerSaysItRetries()
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            OpenPanelWithATimedOutReading(view);

            Disconnect(view);
            Pump(view);

            AssertEveryReadingShows(view, SessionEndedKey);
        });
    }

    [Fact]
    public void ATimeoutReportedWhileTheSessionEnds_DoesNotBringTheRetryTextBack()
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            OpenPanelWithATimedOutReading(view);

            // Queued behind the disconnect, as a report raised on the pool thread just before
            // the monitor stopped would be.
            Disconnect(view);
            EmbeddedViewTestHost.Invoke(view, "OnHealthReadingTimedOut");
            Pump(view);

            AssertEveryReadingShows(view, SessionEndedKey);
        });
    }

    private static void OpenPanelWithATimedOutReading(EmbeddedSshView view)
    {
        EmbeddedViewTestHost.Set(view, "_healthPanelVisible", true);
        EmbeddedViewTestHost.Set(view, "_healthMonitor", new ServerHealthMonitor());
        EmbeddedViewTestHost.Invoke(view, "OnHealthReadingTimedOut");
        Pump(view);
        AssertEveryReadingShows(view, NoAnswerKey);
    }

    private static void Disconnect(EmbeddedSshView view)
    {
        MethodInfo? method = typeof(EmbeddedSshView).GetMethod(
            "OnDisconnected",
            BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(SshSessionDisconnectInfo)]);
        Assert.NotNull(method);
        method.Invoke(view, [new SshSessionDisconnectInfo(Message: null, Failure: null, IsClean: true)]);
    }

    private static void Pump(EmbeddedSshView view) =>
        view.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);

    private static void AssertEveryReadingShows(EmbeddedSshView view, string text)
    {
        Assert.Equal(text, view.CpuPercentText.Text);
        Assert.Equal(text, view.RamDetailText.Text);
        Assert.Equal(text, view.DiskDetailText.Text);
    }
}
