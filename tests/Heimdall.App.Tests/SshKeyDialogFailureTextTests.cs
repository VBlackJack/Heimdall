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
using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The key-management dialogs show a fixed localized sentence when an operation fails, never the
/// exception's own English text, and log the exception type and HResult only.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class SshKeyDialogFailureTextTests : IDisposable
{
    private const string RawText = "RAW-LIBRARY-TEXT-C:\\Users\\someone\\secret-host";

    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-ssh-dialog-failure-" + Guid.NewGuid().ToString("N"));

    public SshKeyDialogFailureTextTests()
    {
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        _scope.Dispose();
        try
        {
            if (Directory.Exists(_rootDir))
            {
                Directory.Delete(_rootDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AnUnclassifiedException_BecomesTheFixedSentence_NotItsOwnText()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = SshDialogFailureText.Describe(new InvalidOperationException(RawText), localizer, "app1.internal");

        Assert.Equal(localizer["SshDialogOperationFailed"], text);
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
        Assert.NotEqual("SshDialogOperationFailed", text);
    }

    [Fact]
    public async Task ARefusedConnection_IsClassifiedAndNamesTheHost()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var refused = new SocketException((int)SocketError.ConnectionRefused);

        string text = SshDialogFailureText.Describe(refused, localizer, "app1.internal");

        Assert.Equal(localizer.Format("ErrorSshNetworkRefused", "app1.internal"), text);
    }

    [Fact]
    public async Task ARefusedConnection_WithoutAHost_FallsBackToTheConnectionFailureSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var refused = new SocketException((int)SocketError.ConnectionRefused);

        string text = SshDialogFailureText.Describe(refused, localizer, targetHost: null);

        Assert.Equal(localizer["ErrorConnectionFailed"], text);
    }

    [Fact]
    public async Task TheFleetScan_ThatThrows_ShowsTheFixedSentence()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 }
        ]);
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            localizer,
            scanOverride: (_, _, _) => throw new InvalidOperationException(RawText));

        await vm.ScanFleetCommand.ExecuteAsync(null);

        Assert.True(vm.IsStatusError);
        Assert.Equal(localizer["SshDialogOperationFailed"], vm.StatusMessage);
    }

    [Fact]
    public async Task TheFleetRevocation_ThatFailsToConnect_ShowsTheLocalizedSentenceOnTheRow()
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            localizer,
            initialQuery: kp.Fingerprint,
            dialogService: dialog,
            scanOverride: (targets, _, _) =>
            {
                IReadOnlyList<SshFleetAuthorizedKeysHostResult> results =
                [
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, [entry], 2, true)
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, _, _) =>
            {
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        s.Target.ConnectionParams.Host,
                        s.Target.ConnectionParams.Port,
                        s.Entry,
                        new SshAuthorizedKeysMutationResult(
                            false,
                            ErrorMessage: RawText,
                            ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        foreach (var row in vm.Matches)
        {
            row.IsSelected = true;
        }

        vm.NotifySelectionChanged();
        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        var kept = Assert.Single(vm.Matches);
        Assert.Equal(localizer["ErrorConnectionFailed"], kept.StatusText);
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", kept.StatusText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "SshAuthorizedKeysDialogViewModel.cs",
        "private async Task RunWithConnectionAsync(",
        1,
        "ReportStatus(SshDialogFailureText.Describe(ex, _localizer, _target.RemoteServer), isError: true);")]
    [InlineData(
        "SshFleetAuthorizedKeysDialogViewModel.cs",
        "public async Task ScanFleetAsync()",
        1,
        "ReportStatus(SshDialogFailureText.Describe(ex, _localizer, targetHost: null), isError: true);")]
    [InlineData(
        "SshFleetAuthorizedKeysDialogViewModel.cs",
        "public async Task RevokeSelectedAsync()",
        1,
        "ReportStatus(SshDialogFailureText.Describe(ex, _localizer, targetHost: null), isError: true);")]
    [InlineData(
        "SshKeyRotationDialogViewModel.cs",
        "private async Task StartRotationAsync()",
        1,
        "ReportError(SshDialogFailureText.Describe(ex, _localizer, _target.RemoteServer));")]
    public void TheDialogCatchBlock_ShowsTheFixedSentenceNotTheExceptionText(
        string fileName,
        string signature,
        int expectedBlocks,
        string statement)
    {
        string logic = SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", fileName);
        string method = SourceStatements.Method(logic, signature);

        string block = ExceptionCatchBlock(method);
        Assert.Equal(expectedBlocks, System.Text.RegularExpressions.Regex.Matches(method, @"catch \(Exception ex\)\s*\{").Count);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(block, statement),
            "The catch block does not show the fixed sentence as one of its own statements.");
    }

    [Theory]
    [InlineData("SshAuthorizedKeysDialogViewModel.cs")]
    [InlineData("SshFleetAuthorizedKeysDialogViewModel.cs")]
    [InlineData("SshKeyRotationDialogViewModel.cs")]
    public void TheDialogs_NeverReadTheExceptionMessage(string fileName)
    {
        // The literal blanking of the logic hides an interpolated log line, so the raw text is read.
        string raw = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "Dialogs", fileName));

        Assert.DoesNotContain("ex.Message", raw, StringComparison.Ordinal);
    }

    private static string ExceptionCatchBlock(string method)
    {
        var header = System.Text.RegularExpressions.Regex.Match(method, @"catch \(Exception ex\)\s*\{");
        Assert.True(header.Success, "The method has no unfiltered catch (Exception ex) block.");

        int open = header.Index + header.Length - 1;
        int depth = 0;
        for (int index = open; index < method.Length; index++)
        {
            if (method[index] == '{')
            {
                depth++;
            }
            else if (method[index] == '}' && --depth == 0)
            {
                return method[open..(index + 1)];
            }
        }

        throw new InvalidOperationException("The catch block is not closed.");
    }

    [Fact]
    public void TheLogDetail_IsTheTypeAndHResultOnly()
    {
        string detail = SshDialogFailureText.LogDetail(new InvalidOperationException(RawText));

        Assert.Equal("InvalidOperationException HResult=0x80131509", detail);
    }

    [Fact]
    public void TheDefaultArmsOfTheErrorFormatters_NeverReturnTheRemoteOrLibraryMessage()
    {
        string single = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", "SshAuthorizedKeysDialogViewModel.cs"),
            "private string FormatError(");
        string fleet = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", "SshFleetAuthorizedKeysDialogViewModel.cs"),
            "private string FormatRevocationError(");
        string rotation = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", "SshKeyRotationDialogViewModel.cs"),
            "private string FormatRotationStepFailure(");

        foreach (string method in new[] { single, fleet, rotation })
        {
            Assert.DoesNotContain("ErrorMessage", method, StringComparison.Ordinal);
            Assert.DoesNotContain("rawMessage", method, StringComparison.Ordinal);
            Assert.Contains("SshDialogFailureText.Fixed(_localizer, connectionFailed: false)", method, StringComparison.Ordinal);
        }
    }
}
