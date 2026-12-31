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
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Settings;
using Heimdall.Core.Certificates;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// The settings panel that lists and forgets the pinned FTPS certificates.
/// </summary>
public sealed class TrustedFtpsCertificatesSettingsViewModelTests : IDisposable
{
    private readonly string _rootPath = Directory.CreateTempSubdirectory("heimdall-ftps-pins-").FullName;

    public void Dispose() => Directory.Delete(_rootPath, recursive: true);

    [Fact]
    public async Task Forgetting_RemovesEverySpellingFromTheSettingsAndTheStore()
    {
        ConfigManager configManager = await ConfigWithAsync(
            "FTP.Example.test:21",
            "ftp.example.test:21",
            "other.example.test:990");
        FtpsCertificateStore store = await LoadStoreAsync(configManager);
        var dialog = ConfirmRecorder.Create(answer: true, out ConfirmRecorder recorder);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, configManager, dialog);
        vm.Refresh();
        TrustedWebCertificateRowViewModel row = vm.Rows.Single(candidate => candidate.Endpoint == "ftp.example.test:21");

        await vm.ForgetCommand.ExecuteAsync(row);

        Assert.Contains("SHA256:AA", recorder.Message, StringComparison.Ordinal);
        Assert.Contains("ftp.example.test:21", recorder.Message, StringComparison.Ordinal);
        Assert.Null(store.GetEntry("ftp.example.test", 21));
        Assert.Null(store.GetSessionEntry("ftp.example.test", 21));
        Assert.Equal(["other.example.test:990"], vm.Rows.Select(candidate => candidate.Endpoint));
        AppSettings reloaded = await new ConfigManager(_rootPath).LoadSettingsAsync();
        Assert.Equal(["other.example.test:990"], reloaded.TrustedFtpsCertificates.Keys);
    }

    [Fact]
    public async Task Declining_KeepsThePin()
    {
        ConfigManager configManager = await ConfigWithAsync("[fe80::1]:990");
        FtpsCertificateStore store = await LoadStoreAsync(configManager);
        var dialog = ConfirmRecorder.Create(answer: false, out _);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, configManager, dialog);
        vm.Refresh();

        await vm.ForgetCommand.ExecuteAsync(vm.Rows.Single());

        Assert.NotNull(store.GetEntry("fe80::1", 990));
        AppSettings reloaded = await new ConfigManager(_rootPath).LoadSettingsAsync();
        Assert.Single(reloaded.TrustedFtpsCertificates);
    }

    [Fact]
    public async Task AFailedSave_KeepsThePinAndSaysSo()
    {
        ConfigManager configManager = await ConfigWithAsync("ftp.example.test:21");
        FtpsCertificateStore store = await LoadStoreAsync(configManager);
        var dialog = ConfirmRecorder.Create(answer: true, out _);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, configManager, dialog);
        vm.Refresh();
        string settingsPath = Path.Combine(_rootPath, "config", "settings.json");
        Assert.True(File.Exists(settingsPath), "the settings file is not where the test locks it");

        using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await vm.ForgetCommand.ExecuteAsync(vm.Rows.Single());
        }

        Assert.NotNull(store.GetEntry("ftp.example.test", 21));
        Assert.Single(vm.Rows);
        Assert.Contains("could not be saved", vm.StatusMessage, StringComparison.Ordinal);
    }

    // Another server trusted during the failing write rebuilds the rows without the pin.
    [Fact]
    public async Task AFailedSave_AfterTheRowsWereRebuilt_ShowsThePinAgain()
    {
        ConfigManager configManager = await ConfigWithAsync("ftp.example.test:21");
        FtpsCertificateStore store = await LoadStoreAsync(configManager);
        IConfigManager failing = AfterMergeConfig.Create(configManager, () =>
        {
            store.Trust("other.example.test", 990, Entry("SHA256:BB"));
            return Task.FromException(new IOException("not written"));
        });
        var dialog = ConfirmRecorder.Create(answer: true, out _);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, failing, dialog);
        vm.Refresh();

        await vm.ForgetCommand.ExecuteAsync(vm.Rows.Single());

        Assert.Equal(
            ["ftp.example.test:21", "other.example.test:990"],
            vm.Rows.Select(row => row.Endpoint));
        Assert.Contains("could not be saved", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APinTakenWhileThePanelIsOpen_AppearsWithoutARefresh()
    {
        ConfigManager configManager = await ConfigWithAsync();
        var store = new FtpsCertificateStore();
        var dialog = ConfirmRecorder.Create(answer: true, out _);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, configManager, dialog);
        vm.Refresh();
        Assert.True(vm.IsEmptyStateVisible);

        store.Trust("ftp.example.test", 21, Entry("SHA256:AA"));

        Assert.Equal(["ftp.example.test:21"], vm.Rows.Select(row => row.Endpoint));
        Assert.False(vm.IsEmptyStateVisible);
    }

    // A connection to the server checks its certificate between the settings write and the end of
    // the revocation: the metadata write it raises must not put the pin back.
    [Fact]
    public async Task APinRefreshedWhileItIsBeingForgotten_StaysForgotten()
    {
        ConfigManager configManager = await ConfigWithAsync("ftp.example.test:21");
        FtpsCertificateStore store = await LoadStoreAsync(configManager);
        Task persisted = Task.CompletedTask;
        store.CertificateTrusted += (key, entry) =>
            persisted = App.PersistTrustedFtpsCertificateEntryAsync(configManager, key, entry, store);
        IConfigManager refreshing = AfterMergeConfig.Create(configManager, async () =>
        {
            store.RefreshLastSeen("ftp.example.test", 21);
            await persisted;
        });
        var dialog = ConfirmRecorder.Create(answer: true, out _);
        TrustedFtpsCertificatesSettingsViewModel vm = await CreateAsync(store, refreshing, dialog);
        vm.Refresh();

        await vm.ForgetCommand.ExecuteAsync(vm.Rows.Single());

        Assert.Null(store.GetEntry("ftp.example.test", 21));
        AppSettings reloaded = await new ConfigManager(_rootPath).LoadSettingsAsync();
        Assert.Empty(reloaded.TrustedFtpsCertificates);
    }

    // A metadata write raised before the pin was forgotten, and run after it.
    [Fact]
    public async Task ALateMetadataWrite_DoesNotBringAForgottenPinBack()
    {
        ConfigManager configManager = await ConfigWithAsync();
        var store = new FtpsCertificateStore();

        await App.PersistTrustedFtpsCertificateEntryAsync(
            configManager, "ftp.example.test:21", Entry("SHA256:AA"), store);

        AppSettings reloaded = await new ConfigManager(_rootPath).LoadSettingsAsync();
        Assert.Empty(reloaded.TrustedFtpsCertificates);
    }

    // The messages that send the user to this panel name the tab as the screen does.
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task FtpsMessages_NameTheSettingsTabAsTheScreenDoes(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);

        foreach (string key in new[]
        {
            "ErrorFtpsCertificateMismatch",
            "ErrorFtpsSessionCertificateMismatch",
            "ErrorFtpsSessionCertificateInvalid",
            "ErrorFtpsPinnedCertificateInvalid",
        })
        {
            Assert.Contains(localizer["TabSettings"], localizer[key], StringComparison.Ordinal);
        }
    }

    private async Task<ConfigManager> ConfigWithAsync(params string[] keys)
    {
        var configManager = new ConfigManager(_rootPath);
        await configManager.InitializeAsync();
        await configManager.MergeSettingAsync(settings =>
        {
            foreach (string key in keys)
            {
                settings.TrustedFtpsCertificates[key] = Entry("SHA256:AA");
            }
        });
        return configManager;
    }

    private static async Task<FtpsCertificateStore> LoadStoreAsync(ConfigManager configManager)
    {
        AppSettings settings = await configManager.LoadSettingsAsync();
        var store = new FtpsCertificateStore();
        store.LoadEntriesFromConfig(settings.TrustedFtpsCertificates);
        return store;
    }

    private static async Task<TrustedFtpsCertificatesSettingsViewModel> CreateAsync(
        FtpsCertificateStore store,
        IConfigManager configManager,
        IDialogService dialog)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return new TrustedFtpsCertificatesSettingsViewModel(
            store,
            configManager,
            localizer,
            dialog,
            new FakeUiDispatcher());
    }

    private static FtpsCertificateEntry Entry(string fingerprint) => new(
        fingerprint,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        "CN=ftp",
        "CN=ftp",
        DateTimeOffset.UtcNow.AddDays(-1),
        DateTimeOffset.UtcNow.AddYears(1),
        FtpsCertificateSource.UserConfirmed);

    /// <summary>A configuration manager that runs a hook once a settings merge has been written.</summary>
    public class AfterMergeConfig : DispatchProxy
    {
        private IConfigManager _inner = null!;
        private Func<Task> _afterMerge = null!;

        internal static IConfigManager Create(IConfigManager inner, Func<Task> afterMerge)
        {
            IConfigManager proxy = Create<IConfigManager, AfterMergeConfig>();
            var hook = (AfterMergeConfig)(object)proxy;
            hook._inner = inner;
            hook._afterMerge = afterMerge;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result = targetMethod!.Invoke(_inner, args);
            return targetMethod.Name == nameof(IConfigManager.MergeSettingAsync)
                ? RunAfterAsync((Task)result!)
                : result;
        }

        private async Task RunAfterAsync(Task merge)
        {
            await merge;
            await _afterMerge();
        }
    }

    /// <summary>A dialog service that answers one confirmation and keeps what it was asked.</summary>
    public class ConfirmRecorder : DispatchProxy
    {
        private bool _answer;

        internal string Message { get; private set; } = string.Empty;

        internal static IDialogService Create(bool answer, out ConfirmRecorder recorder)
        {
            IDialogService proxy = Create<IDialogService, ConfirmRecorder>();
            recorder = (ConfirmRecorder)(object)proxy;
            recorder._answer = answer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowConfirmAsync))
            {
                Message = (string)args![1]!;
                return Task.FromResult(_answer);
            }

            throw new InvalidOperationException($"Unexpected dialog call: {targetMethod?.Name}");
        }
    }
}
