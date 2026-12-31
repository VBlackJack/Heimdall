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
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Certificates;
using Heimdall.Core.Localization;
using Heimdall.Core.StateMachine;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// A refused FTPS certificate has to say where the stored one is removed.
/// </summary>
public sealed class FtpsCertificateRefusalMessageTests
{
    [Theory]
    [InlineData("en", "ErrorFtpsCertificateMismatch")]
    [InlineData("fr", "ErrorFtpsCertificateMismatch")]
    [InlineData("es", "ErrorFtpsCertificateMismatch")]
    [InlineData("en", "ErrorFtpsPinnedCertificateInvalid")]
    [InlineData("fr", "ErrorFtpsPinnedCertificateInvalid")]
    [InlineData("es", "ErrorFtpsPinnedCertificateInvalid")]
    public async Task TheRefusal_NamesTheSettingsPageThatRemovesTheCertificate(string locale, string key)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        string page = $"{localizer["SettingsTabSecurity"]} > {localizer["SettingsSecuritySubTabFtpsCertificates"]}";

        Assert.Contains(page, localizer[key], StringComparison.Ordinal);
    }

    /// <remarks>
    /// A certificate trusted for one session is held in memory only, so the Settings page cannot
    /// list it and only a restart drops it.
    /// </remarks>
    [Theory]
    [InlineData("en", "restart Heimdall")]
    [InlineData("fr", "red\u00e9marrez Heimdall")]
    [InlineData("es", "reinicie Heimdall")]
    public async Task AChangedCertificateAfterASessionTrust_SaysToRestartAndNotToUseSettings(
        string locale,
        string restart)
    {
        var localizer = await LoadAsync(locale);
        var store = new FtpsCertificateStore();
        var browser = new FtpBrowser(store, new TrustOnceVerifier());
        using var trusted = CreateCertificate(DateTimeOffset.UtcNow.AddDays(30));
        using var replacement = CreateCertificate(DateTimeOffset.UtcNow.AddDays(30));
        Assert.True(Validate(browser, trusted));

        var refusal = Assert.Throws<FtpsCertificateRejectedException>(() => Validate(browser, replacement));
        string message = BuildMessage(localizer, store, refusal);

        Assert.Contains(restart, message, StringComparison.Ordinal);
        Assert.DoesNotContain(SettingsPage(localizer), message, StringComparison.Ordinal);
        Assert.Contains(refusal.PresentedFingerprint, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "restart Heimdall")]
    [InlineData("fr", "red\u00e9marrez Heimdall")]
    [InlineData("es", "reinicie Heimdall")]
    public async Task AnExpiredCertificateTrustedForTheSession_SaysToRestartAndNotToUseSettings(
        string locale,
        string restart)
    {
        var localizer = await LoadAsync(locale);
        var store = new FtpsCertificateStore();
        var browser = new FtpBrowser(store, new TrustOnceVerifier());
        using var expired = CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1));
        Assert.True(Validate(browser, expired));

        var refusal = Assert.Throws<FtpsCertificateRejectedException>(() => Validate(browser, expired));
        string message = BuildMessage(localizer, store, refusal);

        Assert.Contains(restart, message, StringComparison.Ordinal);
        Assert.DoesNotContain(SettingsPage(localizer), message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChangedStoredCertificate_StillNamesTheSettingsPage()
    {
        var localizer = await LoadAsync("en");
        var store = new FtpsCertificateStore();
        var browser = new FtpBrowser(store, new TrustOnceVerifier());
        using var trusted = CreateCertificate(DateTimeOffset.UtcNow.AddDays(30));
        using var replacement = CreateCertificate(DateTimeOffset.UtcNow.AddDays(30));
        Assert.True(Validate(browser, trusted, SslPolicyErrors.None));

        var refusal = Assert.Throws<FtpsCertificateRejectedException>(() => Validate(browser, replacement));

        Assert.Contains(SettingsPage(localizer), BuildMessage(localizer, store, refusal), StringComparison.Ordinal);
    }

    /// <remarks>
    /// Only a certificate Windows trusts is stored silently; any other one meets the first-use prompt.
    /// </remarks>
    [Theory]
    [InlineData("en", "without asking; otherwise it will ask you")]
    [InlineData("fr", "sans rien demander ; sinon il vous posera la question")]
    [InlineData("es", "sin preguntar; si no, le preguntar\u00e1")]
    public async Task TheForgetConfirmation_StatesBothOutcomesOfTheNextConnection(string locale, string outcomes)
    {
        var localizer = await LoadAsync(locale);

        Assert.Contains(outcomes, localizer["DialogTrustedFtpsCertificateForgetMessage"], StringComparison.Ordinal);
    }

    private static async Task<LocalizationManager> LoadAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }

    private static string SettingsPage(LocalizationManager localizer)
        => $"{localizer["SettingsTabSecurity"]} > {localizer["SettingsSecuritySubTabFtpsCertificates"]}";

    private static bool Validate(
        FtpBrowser browser,
        X509Certificate2 certificate,
        SslPolicyErrors policyErrors = SslPolicyErrors.RemoteCertificateChainErrors)
        => browser.ValidateServerCertificate(
            "ftps.example.com",
            21,
            certificate,
            chain: null,
            policyErrors,
            policyErrorMessage: null);

    private static string BuildMessage(
        LocalizationManager localizer,
        FtpsCertificateStore store,
        FtpsCertificateRejectedException refusal)
    {
        var handler = new FtpHandler(new ConnectionStateMachine(), localizer, store, new TrustOnceVerifier());
        MethodInfo build = typeof(FtpHandler).GetMethod(
            "BuildCertificateRejectedMessage",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (string)build.Invoke(handler, [refusal])!;
    }

    private static X509Certificate2 CreateCertificate(DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=ftps.example.com",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(notAfter.AddDays(-30), notAfter);
    }

    private sealed class TrustOnceVerifier : IFtpsCertificateVerifier
    {
        public Task<FtpsCertificateDecision> VerifyAsync(FtpsCertificatePrompt prompt, CancellationToken ct)
            => Task.FromResult(FtpsCertificateDecision.TrustOnce);
    }
}
