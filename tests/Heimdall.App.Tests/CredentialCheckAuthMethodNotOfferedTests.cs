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
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Security;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// An SSH server that offers no password login (keyboard-interactive or public key only) never saw
/// the credential: it is not tested, neither refused nor accepted, and the port is not stopped.
/// </summary>
public class CredentialCheckAuthMethodNotOfferedTests
{
    [Theory]
    [InlineData("No suitable authentication method found to complete authentication (keyboard-interactive).")]
    [InlineData("No suitable authentication method found to complete authentication (publickey,keyboard-interactive).")]
    [InlineData("No suitable authentication method found to complete authentication (publickey).")]
    public void AServerThatOffersNoPasswordLogin_IsNotTested_AndDoesNotStopThePort(string message)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshAuthenticationException(message), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.AuthMethodNotOffered, result.Reason);
        Assert.False(result.StopsPort);
        Assert.Null(result.Cause);
    }

    [Fact]
    public void AServerThatOffersNoPasswordLogin_IsNotTested_EvenWhenWrappedByAnotherException()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new AggregateException(new SshAuthenticationException("No suitable authentication method found (keyboard-interactive).")),
            beforeCredential: false);

        Assert.Equal(CredCheckNotTestedReason.AuthMethodNotOffered, result.Reason);
    }

    [Fact]
    public void ARefusedPassword_StaysARejection()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshAuthenticationException("Permission denied (password,keyboard-interactive)."), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.Rejected, result.Outcome);
    }

    [Fact]
    public void TheDetail_NamesTheServiceAndSaysNothingWasTested()
    {
        var scanner = new DefaultCredentialScanner(gateway: null, hostKeyTrust: null, localize: key => key + "|{0}");
        MethodInfo detail = typeof(DefaultCredentialScanner).GetMethod(
            "NotTestedDetail", BindingFlags.Instance | BindingFlags.NonPublic)!;
        CredCheckResult check = CredCheckResult.NotTested(CredCheckNotTestedReason.AuthMethodNotOffered, null, stopsPort: false);

        var text = (string)detail.Invoke(scanner, ["SSH", check])!;

        Assert.Equal(DefaultCredentialScanner.AuthMethodNotOfferedDetailKey + "|SSH", text);
    }

    [Fact]
    public void TheDetailKey_ExistsInEveryLanguage_WithTheSamePlaceholders()
    {
        string key = DefaultCredentialScanner.AuthMethodNotOfferedDetailKey;
        string en = Text("en", key);

        Assert.Equal(Placeholders(en), Placeholders(Text("fr", key)));
        Assert.Equal(Placeholders(en), Placeholders(Text("es", key)));
        Assert.Equal("{0}", Placeholders(en));
    }

    private static string Text(string language, string key)
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json")));
        Assert.True(catalogue.RootElement.TryGetProperty(key, out JsonElement value), $"{key} is missing from {language}.json");
        return value.GetString()!;
    }

    private static string Placeholders(string text)
        => string.Join(",", Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Distinct().Order());
}
