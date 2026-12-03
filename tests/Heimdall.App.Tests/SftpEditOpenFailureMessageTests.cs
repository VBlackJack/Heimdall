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
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The SFTP "Edit" open failure shows a fixed localized sentence: the exception message can carry
/// a remote path or a library text in English, so it never reaches the status line.
/// </summary>
public sealed class SftpEditOpenFailureMessageTests
{
    private const string Key = "SftpStatusEditOpenFailed";

    [Fact]
    public void TheEditOpenFailure_NeverPutsTheExceptionMessageOnTheStatusLine()
    {
        // Read raw: the blanked reader drops the key literal this test is about.
        string logic = Regex.Replace(
            File.ReadAllText(
                Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs")),
            @"\s+",
            " ");

        const char Quote = (char)34;

        Assert.DoesNotContain(Key + Quote + ", ex.Message", logic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheEditOpenSentence_HasNoPlaceholderToFill(string language)
    {
        string path = Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        string sentence = document.RootElement.GetProperty(Key).GetString()!;

        Assert.False(sentence.Contains((char)123), "the sentence must not carry a placeholder");
    }
}
