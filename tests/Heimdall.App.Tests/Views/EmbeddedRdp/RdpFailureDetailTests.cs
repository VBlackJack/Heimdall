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
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.Localization;
using Heimdall.Rdp;

namespace Heimdall.App.Tests.Views.EmbeddedRdp;

/// <summary>
/// RDP-5: the session header and its tooltip used to show the exception text after a failure.
/// They now show a fixed sentence chosen by the kind of failure. The formatter below returns the
/// key and its arguments, which pins the choice without a localizer.
/// </summary>
public sealed class RdpFailureDetailTests
{
    private const string LeakedText = "secret-host.internal.example:3389 gateway-detail C:\\Users\\someone";

    private static string Pin(string key, object[] args) =>
        args.Length == 0 ? key : $"{key}|{string.Join("|", args)}";

    public static TheoryData<Exception, string> Cases() => new()
    {
        { new COMException(LeakedText, unchecked((int)0x80004005)), $"{RdpFailureDetail.ControlErrorKey}|80004005" },
        { new TimeoutException(LeakedText), RdpFailureDetail.TimeoutKey },
        { new UnauthorizedAccessException(LeakedText), RdpFailureDetail.AccessDeniedKey },
        { new InvalidOperationException(LeakedText), $"{RdpFailureDetail.OtherKey}|InvalidOperationException|80131509" },
        {
            new RdpGatewayAttestationException("gw.secret.example", RdpGatewayAttestationStep.SettingsReadBack),
            $"{RdpFailureDetail.GatewayStepKey}|SettingsReadBack"
        },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void EachKindOfFailure_GetsItsFixedSentence_AndNeverTheExceptionText(Exception exception, string expected)
    {
        string detail = RdpFailureDetail.For(exception, Pin);

        Assert.Equal(expected, detail);
        Assert.DoesNotContain("secret", detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASentenceHeimdallWroteItself_IsShownAsIs()
    {
        string detail = RdpFailureDetail.For(new RdpLocalizedFailureException("Already localized."), Pin);

        Assert.Equal("Already localized.", detail);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task EverySentence_ResolvesInEachLanguage(string language)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), language);

        foreach (string key in new[]
        {
            RdpFailureDetail.ControlErrorKey,
            RdpFailureDetail.TimeoutKey,
            RdpFailureDetail.AccessDeniedKey,
            RdpFailureDetail.GatewayStepKey,
            RdpFailureDetail.OtherKey,
        })
        {
            Assert.NotEqual(key, localizer[key]);
            Assert.False(string.IsNullOrWhiteSpace(localizer[key]));
        }
    }

    [Fact]
    public void TheViewShowsNoExceptionMessage()
    {
        string source = ViewSource.Code();

        Assert.Empty(Regex.Matches(source, @"\bex\w*\.Message\b"));
        Assert.Contains("RdpFailureDetail.For(", source, StringComparison.Ordinal);
    }
}
