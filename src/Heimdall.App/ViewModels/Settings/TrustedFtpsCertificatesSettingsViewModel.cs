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

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Certificates;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Sftp;

namespace Heimdall.App.ViewModels.Settings;

/// <summary>
/// Settings panel listing the pinned FTPS certificates, and forgetting one.
/// </summary>
/// <remarks>
/// A changed FTPS certificate is refused without a prompt, so this is the only way to accept a
/// renewed one short of editing settings.json. The pin leaves memory before the settings are
/// written, so that a connection checking the certificate meanwhile cannot write it back, and it
/// returns to memory when that write fails.
/// </remarks>
public sealed partial class TrustedFtpsCertificatesSettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>Visual severity passed to the confirmation: forgetting is destructive.</summary>
    private const string ConfirmSeverityWarning = "warning";

    /// <summary>Characters of a fingerprint shown in the grid before it is elided.</summary>
    private const int FingerprintDisplayLength = 26;

    private readonly FtpsCertificateStore _store;
    private readonly IConfigManager _configManager;
    private readonly LocalizationManager _localizer;
    private readonly IDialogService _dialogService;
    private readonly IUiDispatcher _dispatcher;
    private bool _disposed;

    [ObservableProperty]
    private TrustedWebCertificateRowViewModel? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;

    /// <summary>Initializes a new instance.</summary>
    public TrustedFtpsCertificatesSettingsViewModel(
        FtpsCertificateStore store,
        IConfigManager configManager,
        LocalizationManager localizer,
        IDialogService dialogService,
        IUiDispatcher dispatcher)
    {
        _store = store;
        _configManager = configManager;
        _localizer = localizer;
        _dialogService = dialogService;
        _dispatcher = dispatcher;

        _store.CertificateTrusted += OnTrustChanged;
        _localizer.LocaleChanged += OnLocaleChanged;
    }

    /// <summary>The rows the grid shows.</summary>
    public ObservableCollection<TrustedWebCertificateRowViewModel> Rows { get; } = [];

    /// <summary>Whether any certificate is pinned at all.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>Whether the "nothing is trusted" panel replaces the grid.</summary>
    public bool IsEmptyStateVisible => !HasRows;

    /// <summary>Whether the status line under the grid has anything to say.</summary>
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    /// <summary>Rebuilds every row from the trust store.</summary>
    [RelayCommand]
    public void Refresh()
    {
        RebuildRows();
        StatusMessage = string.Empty;
    }

    /// <summary>Forgets one certificate, once the user has confirmed it.</summary>
    [RelayCommand]
    private async Task ForgetAsync(TrustedWebCertificateRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        bool confirmed;
        try
        {
            confirmed = await _dialogService.ShowConfirmAsync(
                _localizer["DialogTrustedFtpsCertificateForgetTitle"],
                _localizer.Format("DialogTrustedFtpsCertificateForgetMessage", row.Endpoint, row.Fingerprint),
                ConfirmSeverityWarning,
                _localizer["DialogTrustedWebCertificateForgetConfirm"],
                _localizer["DialogTrustedWebCertificateForgetDecline"]).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // A confirmation that could not be shown is not a yes.
            FileLogger.Warn("Trusted FTPS certificates: the confirmation could not be shown, so the entry was kept", ex);
            StatusMessage = _localizer.Format("ToastTrustedWebCertificateForgetFailed", ex.Message);
            return;
        }

        if (!confirmed)
        {
            return;
        }

        try
        {
            await RevokeAsync(row.Key).ConfigureAwait(true);
            RebuildRows();
            StatusMessage = _localizer.Format("ToastTrustedWebCertificateForgotten", row.Endpoint);
        }
        catch (Exception ex)
        {
            FileLogger.Warn("FTPS certificate revocation was not saved", ex);
            // The rows may have been rebuilt during the write, while the pin was out of the store.
            RebuildRows();
            StatusMessage = _localizer.Format("ToastTrustedWebCertificateSaveFailed", ex.Message);
        }
    }

    /// <summary>Forgets the row the grid has selected, so Delete can be bound to it.</summary>
    [RelayCommand]
    private Task ForgetSelectedAsync() => ForgetAsync(SelectedRow);

    private async Task RevokeAsync(string key)
    {
        FtpsCertificateEntry? forgotten = null;
        if (FtpsCertificateStore.TryParseKey(key, out string host, out int port))
        {
            forgotten = _store.GetEntry(host, port);
            _store.Remove(host, port);
        }

        try
        {
            // Settings written before the host was lower-cased may hold the same pin under
            // another spelling, which the next start would fold back into the store.
            await _configManager.MergeSettingAsync(settings =>
            {
                foreach (string stored in settings.TrustedFtpsCertificates.Keys
                    .Where(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
                    .ToList())
                {
                    settings.TrustedFtpsCertificates.Remove(stored);
                }
            }).ConfigureAwait(true);
        }
        catch
        {
            // Not saved, so still trusted at the next start: the panel must keep showing it.
            // A certificate trusted while the write was failing is the newer answer.
            if (forgotten is not null && _store.GetEntry(host, port) is null)
            {
                _store.LoadEntriesFromConfig([KeyValuePair.Create(key, forgotten)]);
            }

            throw;
        }
    }

    private void RebuildRows()
    {
        Rows.Clear();
        foreach ((string key, FtpsCertificateEntry entry) in _store.GetAllEntries()
            .OrderBy(pin => pin.Key, StringComparer.OrdinalIgnoreCase))
        {
            Rows.Add(new TrustedWebCertificateRowViewModel(
                key,
                entry,
                Describe(entry.Subject),
                Describe(entry.Issuer),
                entry.FirstSeen.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                entry.LastSeen.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                FingerprintDisplayLength));
        }

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(IsEmptyStateVisible));
    }

    private string Describe(string? value)
        => string.IsNullOrWhiteSpace(value) || value == "(unknown)"
            ? _localizer["LblTrustedRdpCertificateFieldUnknown"]
            : value;

    /// <summary>A server trusted from a session while the panel is open appears without a refresh.</summary>
    private void OnTrustChanged(string key, FtpsCertificateEntry entry) => _dispatcher.Invoke(RebuildRows);

    private void OnLocaleChanged(string locale) => _dispatcher.Invoke(RebuildRows);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _store.CertificateTrusted -= OnTrustChanged;
        _localizer.LocaleChanged -= OnLocaleChanged;
    }
}
