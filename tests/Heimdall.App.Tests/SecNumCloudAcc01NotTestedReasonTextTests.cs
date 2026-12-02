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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The ACC-01 evidence line of a service that was not tested says the real reason for the three
/// reasons that used to fall through to the "unexpected reason" text.
/// </summary>
public sealed class SecNumCloudAcc01NotTestedReasonTextTests
{
    private const string UnexpectedEn = "the check failed for an unexpected reason";

    public static TheoryData<CredCheckNotTestedReason, string> DedicatedEnglishTexts => new()
    {
        { CredCheckNotTestedReason.NoAuthenticationRequired, "the service does not require authentication" },
        { CredCheckNotTestedReason.PasswordNotSent, "the service asks for a password, which this check does not send" },
        { CredCheckNotTestedReason.AuthMethodNotOffered, "the server does not offer the authentication method this check uses" },
    };

    public static TheoryData<string, CredCheckNotTestedReason> EveryLanguageAndReason
    {
        get
        {
            var data = new TheoryData<string, CredCheckNotTestedReason>();
            foreach (string language in new[] { "en", "fr", "es" })
            {
                data.Add(language, CredCheckNotTestedReason.NoAuthenticationRequired);
                data.Add(language, CredCheckNotTestedReason.PasswordNotSent);
                data.Add(language, CredCheckNotTestedReason.AuthMethodNotOffered);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(DedicatedEnglishTexts))]
    public async Task TheEvidence_GivesTheDedicatedReason_NotTheUnexpectedText(CredCheckNotTestedReason reason, string sentence)
    {
        string detail = await EvidenceDetailAsync("en", reason);

        Assert.Equal($"Port 22: credentials not tested, {sentence}", detail);
        Assert.DoesNotContain(UnexpectedEn, detail, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EveryLanguageAndReason))]
    public async Task TheDedicatedReason_IsTranslated_AndDiffersFromTheUnexpectedText(string language, CredCheckNotTestedReason reason)
    {
        string detail = await EvidenceDetailAsync(language, reason);
        string unexpected = await EvidenceDetailAsync(language, CredCheckNotTestedReason.Unexpected);

        Assert.NotEqual(unexpected, detail);
        Assert.DoesNotContain("AuditAcc01NotTestedReason", detail, StringComparison.Ordinal);
    }

    private static async Task<string> EvidenceDetailAsync(string language, CredCheckNotTestedReason reason)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), language);
        var engine = new SecNumCloudAuditEngine(localizer.GetString, localizer);

        MethodInfo method = typeof(SecNumCloudAuditEngine).GetMethod(
            "NotTestedEvidence", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = CredCheckResult.NotTested(reason, null, stopsPort: false);
        var evidence = (AuditEvidence)method.Invoke(engine, ["192.0.2.10", 22, result])!;

        return evidence.Detail;
    }
}
