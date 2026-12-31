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

using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.Services.Macros;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// A macro that stops on an expect timeout says so in the header and leaves the session status
/// alone: the session is as alive as it was.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class EmbeddedSshViewMacroTimeoutStatusTests
{
    [Theory]
    [InlineData(SessionStatusTokens.Connected)]
    [InlineData(SessionStatusTokens.RemoteSessionHandedOff)]
    public void AnAbortingExpectTimeout_KeepsTheSessionStatus(string status)
    {
        EmbeddedViewTestHost.Run<EmbeddedSshView>(view =>
        {
            SessionTabViewModel tab = new() { Status = status };
            EmbeddedViewTestHost.Set(view, "_sessionTab", tab);

            EmbeddedViewTestHost.Invoke(
                view,
                "OnMacroExpectTimedOut",
                new MacroEntry { ExpectPattern = "$", ExpectOnTimeout = ExpectTimeoutAction.Abort },
                MacroExpectWaitResult.TimedOut(1000));
            view.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);

            Assert.Equal(status, tab.Status);
            Assert.NotEmpty(view.StatusTextBlock.Text);
        });
    }
}
