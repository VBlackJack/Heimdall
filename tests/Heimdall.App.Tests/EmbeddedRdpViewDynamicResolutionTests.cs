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

using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Tests;

/// <summary>
/// An embedded pane resizes its remote desktop according to the value in effect for the profile:
/// the global one when the profile follows the global defaults, its own one otherwise.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class EmbeddedRdpViewDynamicResolutionTests
{
    [Theory]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, false)]
    public void DynamicUpdates_FollowTheValueInEffect(
        bool useGlobalDefaults,
        bool profileValue,
        bool globalValue,
        bool expected)
    {
        EmbeddedViewTestHost.Run<EmbeddedRdpView>(view =>
        {
            ServerProfileDto server = new()
            {
                Id = "rdp-resize",
                DisplayName = "resize",
                ConnectionType = "RDP",
                RemoteServer = "rdp.example.com",
                RdpUseGlobalDefaults = useGlobalDefaults,
                RdpDynamicResolution = profileValue
            };

            view.InitializeSession(
                server,
                new SessionTabViewModel(),
                new AppSettings { RdpDefaultDynamicResolution = globalValue });

            Assert.Equal(expected, EmbeddedViewTestHost.Invoke(view, "ShouldUseDynamicResolutionUpdates"));
        });
    }
}
