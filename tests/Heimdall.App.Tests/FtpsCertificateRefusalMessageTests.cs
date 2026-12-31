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
using Heimdall.Core.Localization;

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
}
