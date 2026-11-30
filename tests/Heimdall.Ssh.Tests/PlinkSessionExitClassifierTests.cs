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
/// A plink session that ended is an authentication failure only when its last stderr line says so.
/// </summary>
public sealed class PlinkSessionExitClassifierTests
{
    private const string UsernameLine = "Using username \"someone\".";
    private const string NoSupportedLine =
        "FATAL ERROR: No supported authentication methods available (server sent: publickey,password)";
    private const string KeyRefusedLine = "Server refused our key";
    private const string AccessDeniedLine = "Access denied";
    private const string NetworkErrorLine = "FATAL ERROR: Network error: Connection reset by peer";

    // Plink 0.83 prints the server's disconnect on three lines; the last is the server's own text.
    private static readonly string[] TooManyThreeLines =
    [
        "FATAL ERROR: Remote side sent disconnect message",
        "type 2 (protocol error):",
        "\"Too many authentication failures\"",
    ];

    [Fact]
    public void TheSingleLineNoSupportedForm_IsNoSupportedAuth()
    {
        Assert.Equal(
            SshFailureCode.NoSupportedAuth,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure([UsernameLine, NoSupportedLine]));
    }

    [Fact]
    public void TheBatchModeForm_IsKeyboardInteractiveNoPassword()
    {
        Assert.Equal(
            SshFailureCode.KeyboardInteractiveNoPassword,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                ["FATAL ERROR: Cannot answer interactive prompts in batch mode"]));
    }

    [Fact]
    public void TheThreeLineDisconnectForm_IsTooManyAuthFailures_WithoutRequiringFatalErrorOnTheLastLine()
    {
        Assert.Equal(
            SshFailureCode.TooManyAuthFailures,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(TooManyThreeLines));
    }

    [Fact]
    public void ARefusedPassword_IsAuthRejected()
    {
        Assert.Equal(
            SshFailureCode.AuthRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [UsernameLine, AccessDeniedLine, AccessDeniedLine, NoSupportedLine]));
    }

    [Fact]
    public void ARefusedKey_IsKeyRejected()
    {
        Assert.Equal(
            SshFailureCode.KeyRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure([UsernameLine, KeyRefusedLine, NoSupportedLine]));
    }

    [Fact]
    public void ASignatureRefusedDespiteAcceptingTheKey_IsKeyRejected()
    {
        Assert.Equal(
            SshFailureCode.KeyRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                ["Server refused public-key signature despite accepting key!", .. TooManyThreeLines]));
    }

    [Fact]
    public void ARefusedKeyThenARefusedPassword_IsTheNewestCause_NotTheMostSpecificRule()
    {
        Assert.Equal(
            SshFailureCode.AuthRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [KeyRefusedLine, AccessDeniedLine, .. TooManyThreeLines]));
    }

    [Fact]
    public void ARefusedPasswordThenARefusedKey_IsTheNewestCause()
    {
        Assert.Equal(
            SshFailureCode.KeyRejected,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [AccessDeniedLine, KeyRefusedLine, NoSupportedLine]));
    }

    [Fact]
    public void AnAuthenticationLineThatIsNotTheLastOne_IsNoFailure()
    {
        Assert.Null(
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [AccessDeniedLine, NoSupportedLine, NetworkErrorLine]));
        Assert.Null(
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(
                [KeyRefusedLine, "Access denied", "Last login: Mon Jan  1 00:00:00 2026"]));
    }

    [Theory]
    [InlineData("FATAL ERROR: Network error: Connection refused")]
    [InlineData("FATAL ERROR: Network error: Connection timed out")]
    [InlineData("Remote side unexpectedly closed network connection")]
    [InlineData("WARNING - POTENTIAL SECURITY BREACH!")]
    public void AnotherLastLine_IsNoFailure(string lastLine)
    {
        Assert.Null(PlinkSessionExitClassifier.ClassifyAuthenticationFailure([UsernameLine, AccessDeniedLine, lastLine]));
    }

    [Fact]
    public void AnEmptyOrBlankTail_IsNoFailure()
    {
        Assert.Null(PlinkSessionExitClassifier.ClassifyAuthenticationFailure([]));
        Assert.Null(PlinkSessionExitClassifier.ClassifyAuthenticationFailure(["", "   "]));
    }

    [Fact]
    public void BlankLinesAfterTheClosingLine_DoNotHideIt()
    {
        Assert.Equal(
            SshFailureCode.NoSupportedAuth,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure([NoSupportedLine, "", "  "]));
    }

    [Fact]
    public void TheClosingSentence_IsMatchedIgnoringCase()
    {
        Assert.Equal(
            SshFailureCode.NoSupportedAuth,
            PlinkSessionExitClassifier.ClassifyAuthenticationFailure(["no supported AUTHENTICATION methods available"]));
    }

    [Fact]
    public void ANullTail_IsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => PlinkSessionExitClassifier.ClassifyAuthenticationFailure(null!));
    }

    [Theory]
    [InlineData(SshFailureCode.AuthRejected)]
    [InlineData(SshFailureCode.KeyRejected)]
    [InlineData(SshFailureCode.PasswordRejected)]
    [InlineData(SshFailureCode.NoSupportedAuth)]
    [InlineData(SshFailureCode.PassphraseRejected)]
    [InlineData(SshFailureCode.KeyFileInvalid)]
    [InlineData(SshFailureCode.TooManyAuthFailures)]
    [InlineData(SshFailureCode.KeyboardInteractiveNoPassword)]
    public void ASignInFailureCode_IsAnAuthenticationFailureCode(SshFailureCode code)
    {
        Assert.True(PlinkSessionExitClassifier.IsAuthenticationFailureCode(code));
    }

    [Theory]
    [InlineData(SshFailureCode.Unknown)]
    [InlineData(SshFailureCode.NetworkRefused)]
    [InlineData(SshFailureCode.NetworkTimedOut)]
    [InlineData(SshFailureCode.NetworkReset)]
    [InlineData(SshFailureCode.HostKeyMismatch)]
    [InlineData(SshFailureCode.SessionDisconnected)]
    public void ANonSignInFailureCode_IsNotAnAuthenticationFailureCode(SshFailureCode code)
    {
        Assert.False(PlinkSessionExitClassifier.IsAuthenticationFailureCode(code));
    }
}
