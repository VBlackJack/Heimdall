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

using Heimdall.App.Services;
using Heimdall.Core.Security;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// An SSH server that offers no password login is "Not tested" in the row, never an error, and the
/// other pairs of the port are still tried (its verdict does not stop the port).
/// </summary>
public class CredentialCheckAuthMethodNotOfferedRowTests
{
    private const string NoSuitableMethod = "No suitable authentication method found to complete authentication (publickey).";

    private static CredCheckResult Verdict()
        => CredentialCheckFailureClassifier.Classify(new SshAuthenticationException(NoSuitableMethod), beforeCredential: false);

    [Fact]
    public void AServerWithoutPasswordLogin_IsANotSupportedRow_WithItsDetail()
    {
        CredCheckResult verdict = Verdict();
        var scanner = new DefaultCredentialScanner(gateway: null, hostKeyTrust: null, localize: key => key + "|{0}");

        Assert.Equal(CredTestStatus.NotSupported, DefaultCredentialEngine.ToTestStatus(verdict));
        Assert.Equal(DefaultCredentialScanner.AuthMethodNotOfferedDetailKey + "|SSH", scanner.NotTestedDetail("SSH", verdict));
    }

    [Fact]
    public void AServerWithoutPasswordLogin_DoesNotStopThePort_SoTheOtherPairsAreStillTried()
    {
        CredCheckResult verdict = Verdict();

        Assert.Equal(CredCheckNotTestedReason.AuthMethodNotOffered, verdict.Reason);
        Assert.False(verdict.StopsPort);
    }
}
