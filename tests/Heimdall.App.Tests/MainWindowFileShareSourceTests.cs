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
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// What the window says about a share that failed, or that other machines cannot reach. The
/// window has no test seam, so its statements are pinned.
/// </summary>
public sealed class MainWindowFileShareSourceTests
{
    private static string Method(string signature) => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "MainWindow.xaml.cs"), signature);

    [Fact]
    public void AClickWhoseShareDoesNotStart_ShowsAnError()
    {
        string click = Method("private async void OnShareFolderClick(");

        SourceStatements.AssertStatementChain(
            click,
            "if (!await _fileShareService.StartAsync(dialog.SelectedPath, vm.CurrentSettings))",
            "_dialogService.ShowError(");
    }

    [Fact]
    public void ARestartThatDoesNotStart_SaysSoOnTheStatusLineOnly()
    {
        string restart = Method("private async Task RestartFileShareForSavedSettingsAsync(");

        SourceStatements.AssertStatementChain(restart, "try", "await _fileShareService.StopAsync();");
        SourceStatements.AssertStatementChain(
            restart,
            "try",
            "if (!await _fileShareService.StartAsync(currentDirectory, vm.CurrentSettings))",
            "vm.StatusText = DescribeFileShareStartFailure(vm);");
        Assert.DoesNotContain("_dialogService", restart, StringComparison.Ordinal);
        Assert.True(
            restart.IndexOf("await _fileShareService.StopAsync();", StringComparison.Ordinal)
                < restart.IndexOf("vm.StatusText = DescribeFileShareStartFailure(vm);", StringComparison.Ordinal),
            "the stop writes its own status, so the failure must come after it");
    }

    [Fact]
    public void ARestartFailure_UsesTheStatusLineText()
    {
        string describe = Method("private string DescribeFileShareStartFailure(");

        SourceStatements.AssertStatementChain(
            describe,
            "return FormatFileShareStartFailure(vm, FileShareStartFailedStatusKey);");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task TheStartFailureStatus_IsOneLineNamingThePortTheReasonAndTheSetting(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        string status = localizer["ToolsSharingStartFailedStatus"];

        Assert.DoesNotContain("\n", status, StringComparison.Ordinal);
        Assert.Contains("{0}", status, StringComparison.Ordinal);
        Assert.Contains("{1}", status, StringComparison.Ordinal);
        Assert.Contains("ephemeralHttpPort", status, StringComparison.Ordinal);
    }

    [Fact]
    public void AShareWithoutHttp_LeavesBeforeAnythingThatNeedsAnAddress()
    {
        string started = Method("private void OnFileShareSharingStarted(");

        SourceStatements.AssertStatementChain(started, "if (e.BaseUrl is null)", "ShowTftpOnlyShare(vm, e);");
        SourceStatements.AssertStatementChain(
            started,
            "if (!_suppressFileShareStartDialog)",
            "try",
            "CopyShareUrlToClipboard(e.BaseUrl);");
        Assert.True(
            started.IndexOf("ShowTftpOnlyShare(vm, e);", StringComparison.Ordinal)
                < started.IndexOf("CopyShareUrlToClipboard(e.BaseUrl);", StringComparison.Ordinal));

        string tftpOnly = Method("private void ShowTftpOnlyShare(");
        Assert.DoesNotContain("CopyShareUrlToClipboard", tftpOnly, StringComparison.Ordinal);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tftpOnly, "Mw_CopyShareUrlButton.Visibility = Visibility.Collapsed;"),
            "the copy button stays on a share that has no address");
    }

    [Fact]
    public void ALocalOnlyShare_ReplacesTheHelpAndTheStatus()
    {
        string started = Method("private void OnFileShareSharingStarted(");

        SourceStatements.AssertStatementChain(
            started,
            "if (e.IsHttpLocalOnly)",
            "vm.StatusText = string.Format(vm.Localize(");
    }
}
