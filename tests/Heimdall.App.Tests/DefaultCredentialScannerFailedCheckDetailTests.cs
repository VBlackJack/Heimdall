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
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// The detail of a check that failed outside the service exchange never repeats the exception
/// message: it can carry the whole remote command line, and with it the tested password.
/// </summary>
public class DefaultCredentialScannerFailedCheckDetailTests
{
    [Fact]
    public void ACommandTimeout_UsesTheGatewayTimedOutSentence_WithoutTheCommandLine()
    {
        var ex = new SshOperationTimeoutException("Command 'mysql -h db --password='s3cret'' has timed out.");

        string detail = DefaultCredentialScanner.FailedCheckDetail(ex, "MySQL", key => key + "|{0}");

        Assert.Equal(DefaultCredentialScanner.GatewayTimedOutDetailKey + "|MySQL", detail);
        Assert.DoesNotContain("s3cret", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("--password", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AnyOtherFailure_UsesTheCheckFailedSentence_WithTheTypeNameOnly()
    {
        var ex = new InvalidOperationException("--password='s3cret'");

        string detail = DefaultCredentialScanner.FailedCheckDetail(ex, "MySQL", key => key + "|{0}|{1}");

        Assert.Equal(DefaultCredentialScanner.CheckFailedDetailKey + "|MySQL|" + nameof(InvalidOperationException), detail);
        Assert.DoesNotContain("s3cret", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("--password", detail, StringComparison.Ordinal);
    }
}
