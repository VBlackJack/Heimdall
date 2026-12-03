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
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The SFTP "Edit" open failure shows a fixed localized sentence: the exception message can carry
/// a remote path, an editor path or a library text in English, so none of it reaches the status
/// line or the log.
/// </summary>
/// <remarks>
/// The view needs a desktop to run, so the site is read from source through the blanking reader
/// and <see cref="ViewSource.IsStatementOfTheMethodBody"/>; the literals are blanked, so the keys
/// themselves are pinned by the locale test below.
/// </remarks>
public sealed class SftpEditOpenFailureMessageTests
{
    private const string MethodSignature = "private async Task EditFileCoreAsync(";

    private const string FinalCatch = "catch (Exception ex) {";

    private const string LaunchCatch = "catch (ExternalEditorLaunchException ex) {";

    private const string RoutedStatement =
        "ShowError((ex is SudoEditFileTooLargeException or EditorWorkingDirectoryUnprotectedException "
        + "or PrivilegedTransferRefusedException or SftpSudoNotRunException or SudoBatchStoppedException "
        + "or RemoteLoginShellUnsupportedException or UnauthorizedAccessException "
        + "or SftpPermissionDeniedException || EmbeddedSftpViewModel.IsLocalDiskFull(ex)) "
        + "? _viewModel.DescribeTransferError(ex, logUnrecognised: false) : L( ));";

    [Fact]
    public void TheFinalCatch_ShowsTheRoutedOrFixedSentenceAndNothingElse()
    {
        string block = FinalCatchBlock();

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(block, RoutedStatement),
            "the status line is the routed description or the fixed sentence, never the exception text");
    }

    [Fact]
    public void TheFinalCatch_NeverReadsTheExceptionText()
    {
        string block = FinalCatchBlock();

        Assert.DoesNotContain(".Message", block, StringComparison.Ordinal);
        Assert.DoesNotContain(".ToString(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("InnerException", block, StringComparison.Ordinal);
        Assert.DoesNotContain("LF(", block, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFinalCatch_ReadRaw_NeverReadsTheExceptionTextEvenInALogHole()
    {
        // Interpolation holes are blanked by the logic reader, so the log line is read raw.
        string raw = ViewSource.HandlerBody(
            File.ReadAllText(
                Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs")),
            MethodSignature);
        string block = raw[raw.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal)..];

        Assert.DoesNotContain(".Message", block, StringComparison.Ordinal);
        Assert.DoesNotContain(".ToString(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("InnerException", block, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFinalCatch_LogsTheFailureAsAStepOfTheCatch()
    {
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(FinalCatchBlock(), "Core.Logging.FileLogger.Warn("),
            "the failure is logged (type and HResult only) as a step of the catch");
    }

    [Fact]
    public void TheEditorLaunchFailure_HasItsOwnFixedSentenceAndLogsNoText()
    {
        string method = Method();
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(method, LaunchCatch),
            "the external editor launch failure has its own catch");

        string block = method[method.IndexOf(LaunchCatch, StringComparison.Ordinal)..];

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(block, "ShowError(L( ));"),
            "the launch failure shows one fixed sentence");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(block, "Core.Logging.FileLogger.Warn("),
            "the launch failure is logged");
        Assert.DoesNotContain(".Message", block, StringComparison.Ordinal);
        Assert.DoesNotContain("EditorPath", block, StringComparison.Ordinal);
        Assert.DoesNotContain("LF(", block, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SftpStatusEditOpenFailed")]
    [InlineData("SftpErrorExternalEditorLaunchFailedNoPath")]
    public void TheFixedSentences_AreNotEmptyHaveNoPlaceholderAndDifferPerLanguage(string key)
    {
        string[] sentences = new[] { "en", "fr", "es" }.Select(language => Sentence(language, key)).ToArray();

        foreach (string sentence in sentences)
        {
            Assert.False(string.IsNullOrWhiteSpace(sentence), "the sentence is not empty");
            Assert.False(sentence.Contains((char)123), "the sentence must not carry a placeholder");
        }

        Assert.Equal(3, sentences.Distinct(StringComparer.Ordinal).Count());
    }

    private static string Sentence(string language, string key)
    {
        string path = Path.Combine(ViewSource.RepoRoot(), "locales", language + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty(key).GetString()!;
    }

    private static string Method()
        => Regex.Replace(
            SourceStatements.Method(
                SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"),
                MethodSignature),
            @"\s+",
            " ");

    private static string FinalCatchBlock()
    {
        string method = Method();
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(method, FinalCatch),
            "the method ends with a catch-all that reports the failure");

        return method[method.LastIndexOf(FinalCatch, StringComparison.Ordinal)..];
    }
}
