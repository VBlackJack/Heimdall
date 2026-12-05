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

using System.IO;
using System.Net.Sockets;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// What the user reads when a tunnel could not be opened: a fixed sentence in their language,
/// never the text of the exception that ended the opening.
/// </summary>
/// <remarks>
/// The tunnel manager used to copy the exception message into the result, and only a result
/// that carried a locale key was rewritten before display. A host key refusal showed its host,
/// port and both fingerprints in English, a socket error showed the operating system's wording,
/// and an unclassified failure showed whatever the library said. Every test here runs the real
/// classification and the real localizer, against the shipped catalogues.
/// </remarks>
public sealed class TunnelFailureUserTextTests
{
    private const string LeakedHost = "secret-gw.internal.example";
    private const string StoredFingerprint = "SHA256:storedStoredStoredStored";
    private const string PresentedFingerprint = "SHA256:presentedPresentedPresented";

    public static TheoryData<string, Exception, string> FailuresTheTunnelUsedToCallUnknown => new()
    {
        { "timeout", new SshOperationTimeoutException("Socket read operation has timed out after 30000 milliseconds."), "ErrorSshNetworkTimedOutNoHost" },
        { "proxy", new ProxyException("SOCKS4: Connection rejected."), "ErrorSshForwardingFailed" },
        { "passphrase", new SshPassPhraseNullOrEmptyException("Private key is encrypted but passphrase is empty."), "ErrorSshPassphraseRequired" },
        { "io-timeout", new IOException("Unable to read data.", new SocketException((int)SocketError.TimedOut)), "ErrorSshNetworkTimedOutNoHost" },
        { "reset", new SocketException((int)SocketError.ConnectionReset), "ErrorSshNetworkResetNoHost" },
        { "unreachable", new SocketException((int)SocketError.NetworkUnreachable), "ErrorSshNetworkUnreachable" },
    };

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheThreeHostlessNetworkSentences_AreAuthoredInEveryCatalogueWithoutAPlaceholder(string language)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(language);

        foreach (string key in new[]
                 {
                     SshLocalizationKeys.ErrorSshNetworkRefusedNoHost,
                     SshLocalizationKeys.ErrorSshNetworkResetNoHost,
                     SshLocalizationKeys.ErrorSshNetworkTimedOutNoHost
                 })
        {
            Assert.True(localizer.HasKey(key), key);
            Assert.DoesNotContain('{', localizer[key]);
            Assert.DoesNotContain("(s)", localizer[key], StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    public async Task ASocketRefused_ReachesTheUserAsTheHostlessRefusedSentence(string language)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(language);

        TunnelResult result = BuildAndLocalize(
            new SocketException((int)SocketError.ConnectionRefused),
            localizer);

        Assert.Equal(SshFailureCode.NetworkRefused, result.FailureCode);
        Assert.Equal(localizer[SshLocalizationKeys.ErrorSshNetworkRefusedNoHost], result.ErrorMessage);
        Assert.NotEqual(localizer[SshLocalizationKeys.ErrorConnectionFailed], result.ErrorMessage);
    }

    // The new keys exist beside the ones that take the host; those stay untouched, and a refused
    // socket keeps the generic sentence on the exception path.
    [Fact]
    public async Task TheHostlessKeys_AreNotTheKeysThatTakeAHost()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");

        Assert.NotEqual(localizer["ErrorSshNetworkRefused"], localizer[SshLocalizationKeys.ErrorSshNetworkRefusedNoHost]);
        Assert.Contains("{0}", localizer["ErrorSshNetworkRefused"], StringComparison.Ordinal);
        Assert.Contains("{0}", localizer["ErrorSshNetworkReset"], StringComparison.Ordinal);
        Assert.Contains("{0}", localizer["ErrorSshNetworkTimedOut"], StringComparison.Ordinal);
        Assert.Equal(
            localizer[SshLocalizationKeys.ErrorConnectionFailed],
            TunnelFailureMessageResolver.DescribeException(
                new SocketException((int)SocketError.ConnectionRefused),
                localizer));
    }

    [Theory]
    [MemberData(nameof(FailuresTheTunnelUsedToCallUnknown))]
    public async Task AFailureTheTunnelUsedToCallUnknown_ReachesTheUserAsItsFixedSentence(
        string name,
        Exception failure,
        string expectedKey)
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");

        foreach (bool isChained in new[] { false, true })
        {
            TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(failure, () => { }, isChained);
            TunnelResult result = TunnelFailureMessageResolver.Localize(built, localizer);

            Assert.True(built.DescribeByFailureCode, name);
            Assert.Null(built.ErrorMessage);
            Assert.Equal(localizer[expectedKey], result.ErrorMessage);
            Assert.DoesNotContain(failure.Message, result.ErrorMessage!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnUnclassifiedException_ReachesTheUserAsTheGenericSentence_NotItsText()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");
        InvalidOperationException failure = new($"cannot reach {LeakedHost}:2222 as ops");

        TunnelResult result = BuildAndLocalize(failure, localizer);

        Assert.Equal(localizer[SshLocalizationKeys.ErrorConnectionFailed], result.ErrorMessage);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProxyException_NeverShowsItsText()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");

        TunnelResult result = BuildAndLocalize(
            new ProxyException($"proxy at {LeakedHost} refused"),
            localizer);

        Assert.Equal(localizer["ErrorSshForwardingFailed"], result.ErrorMessage);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APortAlreadyInUse_ReachesTheUserAsTheFixedPortSentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");

        TunnelResult result = BuildAndLocalize(
            new SocketException((int)SocketError.AddressAlreadyInUse),
            localizer);

        Assert.Equal(SshFailureCode.PortInUse, result.FailureCode);
        Assert.Equal(localizer["ErrorSshPortInUse"], result.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHostKeyMismatch_IsTheBuilderSentenceWithBothFingerprints_NeverTheExceptionText(bool wrapped)
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");
        Exception failure = Rejection(StoredFingerprint, PresentedFingerprint);
        if (wrapped)
        {
            failure = new SshConnectionException("Connection refused", failure);
        }

        TunnelResult result = BuildAndLocalize(failure, localizer);

        Assert.Equal(SshFailureCode.HostKeyMismatch, result.FailureCode);
        Assert.Equal(
            SshFailureMessageBuilder.HostKeyMismatch(localizer, StoredFingerprint, PresentedFingerprint),
            result.ErrorMessage);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain(":2222", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain(Rejection(StoredFingerprint, PresentedFingerprint).Message, result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, PresentedFingerprint)]
    [InlineData(StoredFingerprint, null)]
    [InlineData(" ", PresentedFingerprint)]
    public async Task AHostKeyMismatchMissingAFingerprint_ShowsNoFingerprint(string? stored, string? presented)
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        HostKeyRejectedException rejection = new(
            LeakedHost,
            2222,
            "ssh-ed25519",
            presented ?? string.Empty,
            stored,
            HostKeyRejectionReason.Mismatch);

        TunnelResult result = BuildAndLocalize(rejection, localizer);

        Assert.Equal(SshFailureCode.HostKeyMismatch, result.FailureCode);
        Assert.Equal(localizer["ErrorSshHostKeyMismatch"], result.ErrorMessage);
        Assert.DoesNotContain("SHA256", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARejectedHostKey_ReachesTheUserAsTheCancelledSentence_WithoutHostOrPort()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        HostKeyRejectedException rejection = new(
            LeakedHost,
            2222,
            "ssh-ed25519",
            PresentedFingerprint,
            null);

        TunnelResult result = BuildAndLocalize(rejection, localizer);

        Assert.Equal(localizer["ErrorSshCancelled"], result.ErrorMessage);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain(PresentedFingerprint, result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HostKeyRejectionReason.Revoked, "ErrorSshHostKeyRevoked")]
    [InlineData(HostKeyRejectionReason.CertificateInvalid, "ErrorSshHostCertificateInvalid")]
    public async Task ARevokedOrInvalidHostKey_ReachesTheUserAsItsFixedSentence(
        HostKeyRejectionReason reason,
        string expectedKey)
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");
        HostKeyRejectedException rejection = new(
            LeakedHost,
            2222,
            "ssh-ed25519",
            PresentedFingerprint,
            StoredFingerprint,
            reason);

        TunnelResult result = BuildAndLocalize(rejection, localizer);

        Assert.Equal(localizer[expectedKey], result.ErrorMessage);
        Assert.DoesNotContain(LeakedHost, result.ErrorMessage!, StringComparison.Ordinal);
    }

    // The one deliberate relay: the refusal sentence the server's methods produced.
    [Fact]
    public async Task ARefusedSignIn_KeepsTheRelayedRefusalSentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");

        TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(
            new SshAuthenticationException("Permission denied (publickey,password)."),
            () => { },
            isChained: false);
        TunnelResult result = TunnelFailureMessageResolver.Localize(built, localizer);

        Assert.False(built.DescribeByFailureCode);
        Assert.Equal(SshFailureCode.AuthRejected, result.FailureCode);
        Assert.Equal("Permission denied (publickey,password).", result.ErrorMessage);
    }

    [Fact]
    public async Task ARefusedSignIn_HasControlCharactersOfTheServerTextSanitized()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");

        TunnelResult result = BuildAndLocalize(
            new SshAuthenticationException("Permission denied\r\n\u001b[31m(password).\u202E"),
            localizer);

        Assert.Equal(ServerPromptText.Sanitize("Permission denied\r\n\u001b[31m(password).\u202E"), result.ErrorMessage);
        Assert.DoesNotContain('\n', result.ErrorMessage!);
        Assert.DoesNotContain('\u001b', result.ErrorMessage!);
        Assert.DoesNotContain('\u202E', result.ErrorMessage!);
    }

    [Fact]
    public async Task ARefusedSignInWhoseTextIsEmptyAfterSanitizing_IsTheFixedRejectionSentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");

        TunnelResult result = BuildAndLocalize(new SshAuthenticationException("\u200B\u202E"), localizer);

        Assert.Equal(SshFailureCode.AuthRejected, result.FailureCode);
        Assert.Equal(localizer["ErrorSshAuthRejected"], result.ErrorMessage);
    }

    // A caller that has appended its own sentences must not see them overwritten by a second
    // localization of the same result.
    [Fact]
    public async Task LocalizingTwice_DoesNotOverwriteWhatTheCallerAppended()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        TunnelResult once = BuildAndLocalize(new SocketException((int)SocketError.ConnectionReset), localizer);
        TunnelResult appended = once with { ErrorMessage = once.ErrorMessage + " Extra sentence." };

        TunnelResult twice = TunnelFailureMessageResolver.Localize(appended, localizer);

        Assert.False(once.DescribeByFailureCode);
        Assert.Equal(appended.ErrorMessage, twice.ErrorMessage);
    }

    [Fact]
    public async Task ACancelledOpening_StillCarriesItsLocaleKeySentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("fr");

        TunnelResult result = BuildAndLocalize(new OperationCanceledException(), localizer);

        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain("was cancelled", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResultWithAMessageKeyAndTheFlag_GetsTheMessageKeySentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        TunnelResult both = new(false, null, null, SshFailureCode.NetworkRefused)
        {
            MessageKey = SshLocalizationKeys.ErrorSshCancelled,
            DescribeByFailureCode = true
        };

        TunnelResult result = TunnelFailureMessageResolver.Localize(both, localizer);

        Assert.Equal(localizer[SshLocalizationKeys.ErrorSshCancelled], result.ErrorMessage);
    }

    [Fact]
    public async Task ASuccessfulResult_IsLeftUntouched()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        TunnelResult success = new(true, null, null, null) { DescribeByFailureCode = true };

        Assert.Same(success, TunnelFailureMessageResolver.Localize(success, localizer));
    }

    // The manual tunnel and tool paths still compose over the localized sentence the same way.
    [Fact]
    public async Task ARefusedSignInRelay_StaysFirstWhenTheAgentObservationIsAppended()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        TunnelResult result = BuildAndLocalize(
            new SshAuthenticationException("Permission denied (password)."),
            localizer);

        string? composed = SshAuthFailureMessageComposer.AppendAgentObservation(
            localizer,
            result.ErrorMessage,
            [new SshConnectionParams { Host = "gw.example.test", Username = "ops" }],
            agentIdentityCountAtDial: 0);

        Assert.StartsWith("Permission denied (password).", composed, StringComparison.Ordinal);
        Assert.True(composed!.Length > "Permission denied (password).".Length);
    }

    // Tool gateway path (L7): a parent hop that refuses the connection reaches the exception
    // that the tool shows as the fixed hostless sentence, not as the operating system's text.
    [Fact]
    public async Task AToolGatewayParentThatRefusesTheConnection_ThrowsTheHostlessSentence()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        using ClosedLoopbackPort closed = new();
        SshConnectionParams parent = new()
        {
            Host = "127.0.0.1",
            Port = closed.Port,
            Username = "audit",
            Password = "synthetic"
        };
        SshConnectionParams target = new()
        {
            Host = "127.0.0.2",
            Port = 22,
            Username = "audit",
            Password = "synthetic"
        };
        HostKeyTrustService trust = new(new HostKeyStore());
        trust.TrustForSession(parent.Host, parent.Port, "synthetic", "ssh-ed25519");
        trust.TrustForSession(target.Host, target.Port, "synthetic", "ssh-ed25519");

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ToolGatewayConnector.ConnectCoreAsync(
                [parent, target],
                trust,
                localizer,
                keepAliveSeconds: 30,
                CancellationToken.None));

        Assert.Equal(localizer[SshLocalizationKeys.ErrorSshNetworkRefusedNoHost], error.Message);
        Assert.DoesNotContain("127.0.0.1", error.Message, StringComparison.Ordinal);
    }

    private static TunnelResult BuildAndLocalize(Exception failure, LocalizationManager localizer)
    {
        TunnelResult built = TunnelManager.ClassifyAndBuildFailureResult(failure, () => { }, isChained: false);
        return TunnelFailureMessageResolver.Localize(built, localizer);
    }

    private static HostKeyRejectedException Rejection(string stored, string presented) =>
        new(LeakedHost, 2222, "ssh-ed25519", presented, stored);

    private static async Task<LocalizationManager> CreateLocalizerAsync(string language)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), language);
        return localizer;
    }
}
