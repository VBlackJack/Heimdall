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

using System.Net.Sockets;
using Heimdall.App.Services;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The key deploy (the first connection of a rotation, and the key-deploy tool) shows a localized
/// sentence for a failure it caught, never the exception's own text.
/// </summary>
public sealed class SshPublicKeyDeployErrorFormattingTests
{
    private const string Host = "app1.internal";
    private const string RawText = "RAW-LIBRARY-TEXT-C:\\Users\\someone\\id_ed25519";

    [Fact]
    public async Task ACaughtNetworkFailure_NamesTheHost()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var result = new SshPublicKeyDeployResult(false, false, RawText, SshPublicKeyDeployErrorCode.Exception)
        {
            Failure = FailureClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused))
        };

        string text = SshPublicKeyDeployUiHelper.FormatDeployError(result, localizer, Host);

        Assert.Equal(localizer.Format("ErrorSshNetworkRefused", Host), text);
    }

    [Fact]
    public async Task ACaughtFailureWithoutAClassification_IsThePlainConnectionSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var result = new SshPublicKeyDeployResult(false, false, RawText, SshPublicKeyDeployErrorCode.Exception);

        string text = SshPublicKeyDeployUiHelper.FormatDeployError(result, localizer, Host);

        Assert.Equal(localizer["ErrorConnectionFailed"], text);
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureThatNoArmNames_IsTheFixedSentence_NotItsMessage()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var result = new SshPublicKeyDeployResult(false, false, RawText, SshPublicKeyDeployErrorCode.RemoteCommandFailed);

        string text = SshPublicKeyDeployUiHelper.FormatDeployError(result, localizer, Host);

        Assert.Equal(localizer["SshDialogOperationFailed"], text);
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
    }
}
