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
using System.Runtime.Versioning;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// The last-key rule of authorized_keys2 in the dialogs and in the service wiring: by default the keys of
/// authorized_keys count for it, the reverse does not hold.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
[SupportedOSPlatform("windows")]
public sealed class SshLastKeyScopeOfTheSecondaryFileTests : IDisposable
{
    private const string Primary = AuthorizedKeysFileResolver.DefaultPrimaryPath;
    private const string Secondary = AuthorizedKeysFileResolver.DefaultSecondaryPath;
    private const string Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly CredentialProtectorStateScope _scope = new(HmacIntegrity.GenerateRawKey());

    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-ak-secondary-scope-" + Guid.NewGuid().ToString("N"));

    public SshLastKeyScopeOfTheSecondaryFileTests()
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
    public async Task TheSecondaryFileKey_IsNotTheLastKey_WhenThePrimaryHoldsAKey()
    {
        var (viewModel, dialog) = await CreateDialogAsync();
        var secondary = DialogEntry(Secondary);
        viewModel.Entries.Add(DialogEntry(Primary));
        viewModel.Entries.Add(secondary);
        viewModel.SelectedEntry = secondary;

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Contains(Fingerprint, dialog.LastConfirmMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("authorized_keys2", dialog.LastConfirmMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("last remaining", dialog.LastConfirmMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ThePrimaryFileKey_IsStillTheLastKeyOfItsFile_WhenOnlyTheSecondaryHoldsAnother()
    {
        var (viewModel, dialog) = await CreateDialogAsync();
        var primary = DialogEntry(Primary);
        viewModel.Entries.Add(primary);
        viewModel.Entries.Add(DialogEntry(Secondary));
        viewModel.SelectedEntry = primary;

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Contains("last remaining", dialog.LastConfirmMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("authorized_keys2", dialog.LastConfirmMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFleetLastKeyRule_ForTheSecondaryFile_CountsThePrimaryToo()
    {
        var counts = new Dictionary<string, int> { [Primary] = 2, [Secondary] = 1 };

        var (vm, dialog, revokeCalls) = await BuildFleetAsync(counts, Primary, Secondary);
        Assert.Equal(2, vm.Matches.Count);
        Assert.Equal(2, vm.Matches[0].TotalKeysOnHost);
        Assert.Equal(3, vm.Matches[1].TotalKeysOnHost);
        foreach (SshFleetKeyRow row in vm.Matches)
        {
            row.IsSelected = true;
        }

        vm.NotifySelectionChanged();
        await vm.RevokeSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Equal([false], revokeCalls);
    }

    [Fact]
    public async Task TheFleetLastKeyRule_WarnsForThePrimaryGroupAndNotForTheSecondaryAlone()
    {
        var counts = new Dictionary<string, int> { [Primary] = 1, [Secondary] = 1 };

        var (alone, aloneDialog, aloneCalls) = await BuildFleetAsync(counts, Primary, Secondary);
        alone.Matches.Single(static r => r.Entry.SourceFile == Secondary).IsSelected = true;
        alone.NotifySelectionChanged();
        await alone.RevokeSelectedCommand.ExecuteAsync(null);
        Assert.Equal(1, aloneDialog.ConfirmCallCount);
        Assert.Equal([false], aloneCalls);

        var (both, bothDialog, bothCalls) = await BuildFleetAsync(counts, Primary, Secondary);
        foreach (SshFleetKeyRow row in both.Matches)
        {
            row.IsSelected = true;
        }

        both.NotifySelectionChanged();
        await both.RevokeSelectedCommand.ExecuteAsync(null);
        Assert.Equal(2, bothDialog.ConfirmCallCount);
        Assert.Equal([true], bothCalls);
    }

    [Fact]
    public void BothRemovalMethods_AskTheServiceForTheFilesInTheLastKeyScope()
    {
        string logic = SourceStatements.Logic("src", "Heimdall.Ssh", "SshAuthorizedKeysService.cs");
        const string Statement = "IReadOnlyList<string>? others = OtherFilesInLastKeyScope(files, authorizedKeysFile);";

        string fleetMethod = SourceStatements.Method(logic, "public static async Task<SshAuthorizedKeysMutationResult> RemoveKeyAsync(");
        SourceStatements.AssertStatementChain(fleetMethod, "try", "if (authorizedKeysFile is not null)", Statement);

        string dialogMethod = SourceStatements.Method(
            logic,
            "public static async Task<(SshAuthorizedKeysMutationResult Mutation, SshAuthorizedKeysListResult? List)> RemoveKeyAndListAsync(");
        SourceStatements.AssertStatementChain(dialogMethod, "try", "if (authorizedKeysFile is not null)", Statement);
    }

    private static AuthorizedKeyEntry DialogEntry(string sourceFile) =>
        new(1, string.Empty, "ssh-ed25519", "AAAAC3NzaC1lZDI1NTE5AAAAIA", Fingerprint, "ops@host", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA ops@host")
        {
            SourceFile = sourceFile
        };

    private static async Task<(SshAuthorizedKeysDialogViewModel ViewModel, SessionCoordinatorPreMountTests.FakeDialogService Dialog)> CreateDialogAsync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = false };
        var services = new ServiceCollection();
        services.AddSingleton<IDialogService>(dialog);
        var target = new ServerProfileDto
        {
            Id = "srv-1",
            DisplayName = "App1",
            ConnectionType = "SSH",
            RemoteServer = "app1.internal",
            SshPort = 22
        };

        var viewModel = new SshAuthorizedKeysDialogViewModel(
            services.BuildServiceProvider(),
            target,
            new AppSettings(),
            localizer);
        return (viewModel, dialog);
    }

    // One host in the default configuration, the same key matched in each of the given files.
    private async Task<(SshFleetAuthorizedKeysDialogViewModel Vm, SessionCoordinatorPreMountTests.FakeDialogService Dialog, List<bool> RevokeCalls)> BuildFleetAsync(
        IReadOnlyDictionary<string, int> countsByFile,
        params string[] matchedFiles)
    {
        var config = new ConfigManager(_rootDir);
        await config.InitializeAsync();
        await config.SaveServersAsync(
        [
            new ServerProfileDto { Id = "srv-1", DisplayName = "App1", ConnectionType = "SSH", RemoteServer = "app1.internal", SshPort = 22 }
        ]);

        var kp = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "compromised");
        AuthorizedKeyEntry[] entries = matchedFiles
            .Select(file => SshAuthorizedKeysService.ParseLines(kp.PublicKeyOpenSsh)[0] with { SourceFile = file })
            .ToArray();
        int total = countsByFile.Values.Sum();
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = true };
        var revokeCalls = new List<bool>();

        var vm = new SshFleetAuthorizedKeysDialogViewModel(
            services: null,
            config,
            new LocalizationManager(),
            initialQuery: kp.Fingerprint,
            dialogService: dialog,
            scanOverride: (targets, _, _) =>
            {
                IReadOnlyList<SshFleetAuthorizedKeysHostResult> results =
                [
                    new(targets[0].ServerId, targets[0].DisplayName, "app1.internal", 22, entries, total, true)
                    {
                        FilesSource = AuthorizedKeysFileSource.Default,
                        KeyCountsByFile = countsByFile
                    }
                ];
                return Task.FromResult(results);
            },
            revokeOverride: (selections, allowLast, _) =>
            {
                revokeCalls.Add(allowLast);
                IReadOnlyList<SshFleetKeyRevocationResult> results = selections
                    .Select(s => new SshFleetKeyRevocationResult(
                        s.Target.ServerId,
                        s.Target.DisplayName,
                        s.Target.ConnectionParams.Host,
                        s.Target.ConnectionParams.Port,
                        s.Entry,
                        new SshAuthorizedKeysMutationResult(true)))
                    .ToList();
                return Task.FromResult(results);
            });

        await vm.ScanFleetCommand.ExecuteAsync(null);
        return (vm, dialog, revokeCalls);
    }
}
