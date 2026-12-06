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

using Heimdall.Ssh;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The classifier against the stderr tails the bundled Plink 0.83 printed in batch mode in a live
/// measurement (correct and wrong -pwfile, refused key, passphrase key, second factor).
/// </summary>
public sealed class PlinkBatchModeTailClassifierTests
{
    private const string UsernameLine = "Using username \"someone\".";
    private const string BatchClosingLine = "FATAL ERROR: Cannot answer interactive prompts in batch mode";

    [Fact]
    public void ARefusedKeyThenTheBatchClosingLine_IsKeyRejected()
    {
        Assert.Equal(
            SshFailureCode.KeyRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [UsernameLine, "Server refused our key", BatchClosingLine]));
    }

    [Fact]
    public void AccessDeniedThenTheBatchClosingLine_IsAuthRejected()
    {
        Assert.Equal(
            SshFailureCode.AuthRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [UsernameLine, "Access denied", BatchClosingLine]));
    }

    [Fact]
    public void APassphraseKeyTail_IsTheBatchClosingLineAlone_AndIsKeyboardInteractiveNoPassword()
    {
        Assert.Equal(
            SshFailureCode.KeyboardInteractiveNoPassword,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure([UsernameLine, BatchClosingLine]));
    }

    [Fact]
    public void ASecondFactorWithoutAStoredAnswer_IsKeyboardInteractiveNoPassword()
    {
        Assert.Equal(
            SshFailureCode.KeyboardInteractiveNoPassword,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [UsernameLine, "Further authentication required", BatchClosingLine]));
    }

    [Fact]
    public void AWrongStoredPassword_IsPasswordRejected_AndAccessDeniedBeforeItDoesNotWiden()
    {
        Assert.Equal(
            SshFailureCode.PasswordRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [UsernameLine, "Access denied", "FATAL ERROR: Configured password was not accepted"]));
        Assert.Equal(
            SshFailureCode.PasswordRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                ["FATAL ERROR: Configured password was not accepted"]));
    }

    [Fact]
    public void TheConfiguredPasswordLine_IsNotAGateWhenSessionOutputFollowsIt()
    {
        Assert.Null(
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                ["FATAL ERROR: Configured password was not accepted", "FATAL ERROR: Network error: Connection reset by peer"]));
    }

    [Fact]
    public void TheSuccessTailsOfASecondFactor_AreNotAnAuthenticationFailure()
    {
        Assert.Null(
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure([UsernameLine, "Further authentication required"]));
        Assert.Null(
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [
                    UsernameLine,
                    "Further authentication required",
                    "Keyboard-interactive authentication prompts from server:",
                    "End of keyboard-interactive prompts from server",
                ]));
    }
}
