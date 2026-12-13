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
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// Guards the generic external-launch fallback sites in EmbeddedWebView so they display a message
/// without an unfilled format placeholder.
/// </summary>
public sealed class EmbeddedWebViewExternalLaunchSourceTests
{
    private const string OpenExternallyClickSignature =
        "private async void OnOpenExternallyClick(object sender, RoutedEventArgs e)";

    private const string OpenExternallyAsyncSignature =
        "private async Task OpenExternallyAsync(WebSessionResult session)";

    private const string CatchAnchor = "catch (Exception ex)";

    private const string NullStartInfoAnchor = "if (startInfo is null)";

    private const string ClickFallbackStatement =
        "StatusTextBlock.Text = Text(\"ErrorWebExternalLaunchFailedGeneric\");";

    private const string AsyncFallbackStatement =
        "StatusTextBlock.Text = Text(errorKey ?? \"ErrorWebExternalLaunchFailedGeneric\");";

    [Fact]
    public void OnOpenExternallyClick_UsesGenericErrorKeyWithoutFormatPlaceholder()
    {
        string body = ReadMethodBody(OpenExternallyClickSignature);
        string catchScope = BlockOf(SourceStatements.AssertStatementChain(body, CatchAnchor));

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(catchScope, ClickFallbackStatement),
            "OnOpenExternallyClick catch block does not display ErrorWebExternalLaunchFailedGeneric.");
    }

    [Fact]
    public void OpenExternallyAsync_UsesGenericErrorKeyWhenStartInfoIsNull()
    {
        string body = ReadMethodBody(OpenExternallyAsyncSignature);
        string nullStartInfoScope = BlockOf(SourceStatements.AssertStatementChain(body, NullStartInfoAnchor));

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(nullStartInfoScope, AsyncFallbackStatement),
            "OpenExternallyAsync null startInfo guard does not fall back to ErrorWebExternalLaunchFailedGeneric.");
    }

    private static string ReadMethodBody(string signature)
    {
        string source = File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedWebView.xaml.cs"));
        return ViewSource.HandlerBody(source, signature);
    }

    private static string BlockOf(string scope)
    {
        int start = scope.IndexOf('{');
        Assert.True(start >= 0, "Expected block opening brace.");
        int depth = 0;
        for (int index = start; index < scope.Length; index++)
        {
            if (scope[index] == '{')
            {
                depth++;
            }
            else if (scope[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return scope[start..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException("Unbalanced block braces.");
    }
}
