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
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// A failure the services classify (they catch it and return it with the connection failure code)
/// reaches the user as the localized sentence of its own kind, and a refusal that carries no exit
/// status reads as a refusal, not as an anonymous failure.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class SshKeyDialogServiceFailureFormattingTests : IDisposable
{
    private const string Host = "app1.internal";
    private const string RawText = "RAW-LIBRARY-TEXT-C:\\Users\\someone\\id_ed25519";

    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-ssh-dialog-svc-" + Guid.NewGuid().ToString("N"));

    public SshKeyDialogServiceFailureFormattingTests()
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

    private static SshFailureInfo HostKeyChanged() =>
        new(SshFailureCode.HostKeyMismatch, RawText, true);

    private static SshFailureInfo Refused() =>
        FailureClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused));

    private static SshFailureInfo KeyRejected() =>
        new(SshFailureCode.KeyRejected, RawText, true);

    // ---- single-host dialog ----

    [Fact]
    public async Task TheSingleHostDialog_ANetworkFailureNamesTheHost()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateSingle(localizer);

        string text = FormatSingle(vm, SshAuthorizedKeysErrorCode.ConnectionFailed, null, Refused());

        Assert.Equal(localizer.Format("ErrorSshNetworkRefused", Host), text);
    }

    [Fact]
    public async Task TheSingleHostDialog_AChangedHostKeyIsNotACollapsedConnectionFailure()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateSingle(localizer);

        string text = FormatSingle(vm, SshAuthorizedKeysErrorCode.ConnectionFailed, null, HostKeyChanged());

        Assert.Equal(localizer["ErrorSshHostKeyMismatch"], text);
        Assert.DoesNotContain("RAW-LIBRARY-TEXT", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSingleHostDialog_AConnectionFailureWithoutAClassificationIsThePlainSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateSingle(localizer);

        string text = FormatSingle(vm, SshAuthorizedKeysErrorCode.ConnectionFailed, null, null);

        Assert.Equal(localizer["ErrorConnectionFailed"], text);
    }

    [Fact]
    public async Task TheSingleHostDialog_ARefusalWithoutAnExitStatusReadsAsARefusal()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateSingle(localizer);

        string text = FormatSingle(vm, SshAuthorizedKeysErrorCode.RemoteCommandFailed, null, null);

        Assert.Equal(localizer["SshAuthKeysErrRemoteRefused"], text);
        Assert.NotEqual(localizer["SshDialogOperationFailed"], text);
    }

    [Fact]
    public async Task TheSingleHostDialog_APrimaryFileThatWasNotInspectedSaysNothingWasChanged()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateSingle(localizer);

        string text = FormatSingle(vm, SshAuthorizedKeysErrorCode.RemoteCommandFailed, null, null, primaryFileNotInspected: true);

        Assert.Equal(localizer["SshAuthKeysErrPrimaryNotInspected"], text);
    }

    // ---- fleet dialog ----

    [Fact]
    public async Task TheFleetDialog_AChangedHostKeyShowsItsOwnSentenceOnTheRow()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = await RevokeAndReadRowAsync(
            localizer,
            new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: RawText,
                ErrorCode: SshAuthorizedKeysErrorCode.ConnectionFailed)
            {
                Failure = HostKeyChanged()
            });

        Assert.Equal(localizer["ErrorSshHostKeyMismatch"], text);
    }

    [Fact]
    public async Task TheFleetDialog_DisabledFilesShowTheirOwnSentenceOnTheRow()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = await RevokeAndReadRowAsync(
            localizer,
            new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: RawText,
                ErrorCode: SshAuthorizedKeysErrorCode.FilesDisabled));

        Assert.Equal(localizer["SshAuthKeysErrFilesDisabled"], text);
    }

    [Fact]
    public async Task TheFleetDialog_ARefusalWithoutAnExitStatusReadsAsARefusal()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = await RevokeAndReadRowAsync(
            localizer,
            new SshAuthorizedKeysMutationResult(
                false,
                ErrorMessage: RawText,
                ErrorCode: SshAuthorizedKeysErrorCode.RemoteCommandFailed));

        Assert.Equal(localizer["SshAuthKeysErrRemoteRefused"], text);
    }

    // ---- rotation dialog ----

    [Fact]
    public async Task TheRotation_AVerifyThatTheServerRefusedSaysTheOldKeyWasLeftUnchanged()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateRotation(localizer);

        string text = FormatRotation(vm, ConnectionFailedStep(KeyRejected()), verifyStep: true);

        Assert.Equal(
            localizer["SshKeyRotateErrVerifyFailed"] + " " + localizer["SshKeyRotateOldKeyUnchanged"],
            text);
    }

    [Fact]
    public async Task TheRotation_ANetworkFailureAtVerifyKeepsItsOwnSentenceAndTheOldKeyClause()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateRotation(localizer);

        string text = FormatRotation(vm, ConnectionFailedStep(Refused()), verifyStep: true);

        Assert.Equal(
            localizer.Format("ErrorSshNetworkRefused", Host) + " " + localizer["SshKeyRotateOldKeyUnchanged"],
            text);
    }

    [Fact]
    public async Task TheRotation_AFailureAfterTheVerifyDoesNotClaimTheOldKeyIsUnchanged()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateRotation(localizer);

        string text = FormatRotation(vm, ConnectionFailedStep(Refused()), verifyStep: false);

        Assert.Equal(localizer.Format("ErrorSshNetworkRefused", Host), text);
        Assert.DoesNotContain(localizer["SshKeyRotateOldKeyUnchanged"], text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRotation_ARefusalWithoutAnExitStatusReadsAsARefusal()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var vm = CreateRotation(localizer);

        string text = FormatRotation(
            vm,
            new SshKeyRotationStepResult(false, RawText, SshKeyRotationErrorCode.RemoteCommandFailed),
            verifyStep: false);

        Assert.Equal(localizer["SshAuthKeysErrRemoteRefused"], text);
    }

    // ---- helper ----

    [Fact]
    public async Task AFileNotFoundExceptionWithAPath_GivesTheFixedSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = SshDialogFailureText.Describe(
            new FileNotFoundException("Could not find file " + RawText, RawText),
            localizer,
            Host);

        Assert.Equal(localizer["SshDialogOperationFailed"], text);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AKeyFileNotFoundFailure_GivesTheFixedSentence_NotTheTemplateWithThePath()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var failure = new SshFailureInfo(SshFailureCode.KeyFileNotFound, RawText, true);

        string text = SshDialogFailureText.Describe(failure, localizer, Host);

        Assert.Equal(localizer["SshDialogOperationFailed"], text);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
    }

    // ---- log statements ----

    [Theory]
    [InlineData("SshAuthorizedKeysDialogViewModel.cs", "private async Task RunWithConnectionAsync(")]
    [InlineData("SshFleetAuthorizedKeysDialogViewModel.cs", "public async Task ScanFleetAsync()")]
    [InlineData("SshFleetAuthorizedKeysDialogViewModel.cs", "public async Task RevokeSelectedAsync()")]
    [InlineData("SshKeyRotationDialogViewModel.cs", "private async Task StartRotationAsync()")]
    public void TheCatchBlock_LogsTypeAndHResultOnly(string fileName, string signature)
    {
        string path = Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "Dialogs", fileName);
        string raw = File.ReadAllText(path);
        string block = CatchBlock(ViewSource.HandlerBody(raw, signature));
        string logicBlock = CatchBlock(ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(raw), signature));

        // The warning is the first step of the block (carried through the statement predicate)...
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logicBlock, "FileLogger.Warn("),
            "The catch block does not log through FileLogger.Warn as one of its own statements.");

        // ...and its text holds the detail helper and no other part of the exception.
        Assert.True(LogStatement.IsMatch(block), "The warning does not carry only the type and HResult detail.");
        Assert.DoesNotContain("{ex}", block, StringComparison.Ordinal);
        Assert.DoesNotContain("ex.ToString", block, StringComparison.Ordinal);
        Assert.DoesNotContain("InnerException", block, StringComparison.Ordinal);
        Assert.DoesNotContain("ErrorMessage", block, StringComparison.Ordinal);
    }

    private static readonly Regex LogStatement = new(
        @"^\s*\{\s*FileLogger\.Warn\(\$""[^""{}]*\{SshDialogFailureText\.LogDetail\(ex\)\}""\);",
        RegexOptions.Singleline);

    private static string CatchBlock(string method)
    {
        Match header = Regex.Match(method, @"catch \(Exception ex\)\s*\{");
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

    // ---- construction ----

    private static ServerProfileDto Target() => new()
    {
        Id = "srv-1",
        DisplayName = "App1",
        ConnectionType = "SSH",
        RemoteServer = Host,
        SshPort = 22
    };

    private static SshAuthorizedKeysDialogViewModel CreateSingle(LocalizationManager localizer) =>
        new(new ServiceCollection().BuildServiceProvider(), Target(), new AppSettings(), localizer);

    private static SshKeyRotationDialogViewModel CreateRotation(LocalizationManager localizer) =>
        new(new ServiceCollection().BuildServiceProvider(), Target(), new AppSettings(), localizer);

    private static SshKeyRotationStepResult ConnectionFailedStep(SshFailureInfo failure) =>
        new(false, RawText, SshKeyRotationErrorCode.ConnectionFailed) { Failure = failure };

    private static string FormatSingle(
        SshAuthorizedKeysDialogViewModel vm,
        SshAuthorizedKeysErrorCode code,
        int? exitStatus,
        SshFailureInfo? failure,
        bool primaryFileNotInspected = false)
    {
        MethodInfo method = typeof(SshAuthorizedKeysDialogViewModel).GetMethod(
            "FormatError",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (string)method.Invoke(vm, [code, exitStatus, failure, primaryFileNotInspected])!;
    }

    private static string FormatRotation(SshKeyRotationDialogViewModel vm, SshKeyRotationStepResult result, bool verifyStep)
    {
        MethodInfo method = typeof(SshKeyRotationDialogViewModel).GetMethod(
            "FormatRotationStepError",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (string)method.Invoke(vm, [result, verifyStep])!;
    }

    private async Task<string> RevokeAndReadRowAsync(LocalizationManager localizer, SshAuthorizedKeysMutationResult mutation)
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync([Target()]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        var entry = SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0];
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };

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
                    new(targets[0].ServerId, targets[0].DisplayName, Host, 22, [entry], 2, true)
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
                        mutation))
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

        return Assert.Single(vm.Matches).StatusText;
    }
}
