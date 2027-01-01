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

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Updates;

namespace Heimdall.App.ViewModels;

/// <summary>
/// Drives the non-modal "update available" banner. Performs a throttled startup
/// check and exposes the banner actions. A copy the installer did not register is
/// told about a newer release and pointed at its page, without an install action.
/// </summary>
public partial class UpdateBannerViewModel : ObservableObject
{
    private readonly IUpdateService _updateService;
    private readonly IConfigManager _configManager;
    private readonly IAppVersionProvider _appVersionProvider;
    private readonly IBrowserLauncher _browserLauncher;
    private readonly IUpdateInstallFlow _installFlow;
    private readonly IDialogService _dialogService;
    private readonly LocalizationManager _localizer;
    private readonly IUpdateOutcomeStore _outcomeStore;

    private HeimdallVersion? _candidateVersion;
    private string _releaseUrl = string.Empty;

    // The update found by the startup check; drives the download-and-install action.
    // Null when the offered release cannot be installed in place.
    private UpdateInfo? _availableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstallOffered))]
    private bool _canInstall;

    [ObservableProperty]
    private bool _isBannerVisible;

    [ObservableProperty]
    private string _bannerVersionText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(LaterCommand))]
    [NotifyCanExecuteChangedFor(nameof(SkipVersionCommand))]
    private bool _isInstalling;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    private string _bannerStatusText = string.Empty;

    // The key and argument behind BannerStatusText, so a language switch can re-format
    // it. Set imperatively, the text did not re-localize live: the settings screen's
    // twin was cleared on a locale change and this one was left in the old language.
    private string? _bannerStatusKey;
    private string? _bannerStatusArgument;

    /// <summary>True when a status message should be shown under the banner text.</summary>
    public bool HasBannerStatus => !string.IsNullOrEmpty(BannerStatusText);

    partial void OnBannerStatusTextChanged(string value) =>
        OnPropertyChanged(nameof(HasBannerStatus));

    /// <summary>
    /// True while the main window is fullscreen. The banner lives in its own layout row,
    /// so one that arrived after the user went fullscreen inserted a bar into a session
    /// that was meant to fill the screen and resized the live surface under it.
    /// </summary>
    [ObservableProperty]
    private bool _isSuppressedByFullscreen;

    /// <summary>What the view binds: visible, and not suppressed by fullscreen.</summary>
    public bool IsBannerShown => IsBannerVisible && !IsSuppressedByFullscreen;

    partial void OnIsBannerVisibleChanged(bool value) => OnPropertyChanged(nameof(IsBannerShown));

    partial void OnIsSuppressedByFullscreenChanged(bool value) => OnPropertyChanged(nameof(IsBannerShown));

    /// <summary>Sets the status from its key, remembering both so it can be re-localized.</summary>
    private void SetBannerStatus(string? key, string? argument = null)
    {
        _bannerStatusKey = key;
        _bannerStatusArgument = argument;
        BannerStatusText = key is null
            ? string.Empty
            : argument is null ? _localizer.Format(key) : _localizer.Format(key, argument);
    }

    /// <summary>Re-formats the status in the current language.</summary>
    internal void RefreshLocalization() => SetBannerStatus(_bannerStatusKey, _bannerStatusArgument);

    /// <summary>
    /// True when the banner is reporting what a previous update attempt did, rather than
    /// offering a new version.
    /// </summary>
    /// <remarks>
    /// The banner's offer affordances - the version line, Download and install, View
    /// release, Skip this version - all hang off <see cref="IsBannerVisible"/>. Showing an
    /// outcome without this flag would leave "a new version is available:" followed by
    /// nothing, above buttons that have no version to act on.
    /// </remarks>
    [ObservableProperty]
    private bool _isOutcomeNotice;

    /// <summary>True when the banner is offering an update, which is its ordinary use.</summary>
    public bool IsUpdateOffer => !IsOutcomeNotice;

    partial void OnIsOutcomeNoticeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsUpdateOffer));
        OnPropertyChanged(nameof(IsInstallOffered));
    }

    /// <summary>True when the offered release can be installed from the banner.</summary>
    public bool IsInstallOffered => IsUpdateOffer && CanInstall;

    public UpdateBannerViewModel(
        IUpdateService updateService,
        IConfigManager configManager,
        IAppVersionProvider appVersionProvider,
        IBrowserLauncher browserLauncher,
        IUpdateInstallFlow installFlow,
        IDialogService dialogService,
        LocalizationManager localizer,
        IUpdateOutcomeStore outcomeStore)
    {
        _updateService = updateService;
        _configManager = configManager;
        _appVersionProvider = appVersionProvider;
        _browserLauncher = browserLauncher;
        _installFlow = installFlow;
        _dialogService = dialogService;
        _localizer = localizer;
        _outcomeStore = outcomeStore;
    }

    /// <summary>
    /// Reports what the previous update attempt did, if anything, and clears the record.
    /// </summary>
    /// <remarks>
    /// A separate entry point rather than a branch inside
    /// <see cref="CheckOnStartupAsync"/>, and that is not a matter of taste. That method
    /// returns early when update checks are disabled, and again inside a throttle window
    /// whose default is a day. A relaunch minutes after a failed update lands squarely in
    /// the throttle, so a reader placed there would be silent in exactly the case it
    /// exists for.
    /// <para>
    /// It says nothing at all unless the version really did not move. Telling someone
    /// their update failed while they are looking at the new version would cost more
    /// confidence than the silence this replaces.
    /// </para>
    /// </remarks>
    public Task ReportPreviousAttemptAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        PendingUpdateOutcome? pending = _outcomeStore.TryTakePending();
        UpdateRelaunchOutcome outcome = UpdateOutcomeClassifier.Classify(
            pending?.Attempt,
            pending?.Failure,
            _appVersionProvider.Current);

        if (outcome is UpdateRelaunchOutcome.None or UpdateRelaunchOutcome.Succeeded)
        {
            return Task.CompletedTask;
        }

        Core.Logging.FileLogger.Warn(
            $"[Updates] previous attempt did not apply: outcome={outcome} "
            + $"attempted={pending?.Attempt.AttemptedVersion} "
            + $"running={_appVersionProvider.Current?.ToString()} "
            + $"stage={pending?.Failure?.Stage} exitCode={pending?.Failure?.InstallerExitCode}");

        string? key = UpdateRelaunchOutcomeText.StatusKey(outcome);
        if (key is null)
        {
            return Task.CompletedTask;
        }

        SetBannerStatus(key, pending?.Attempt.AttemptedVersion ?? string.Empty);
        IsOutcomeNotice = true;
        IsBannerVisible = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs a throttled background update check at startup and shows the banner
    /// when a non-skipped newer version is available. Usually a no-op (throttled).
    /// </summary>
    public async Task CheckOnStartupAsync(CancellationToken cancellationToken)
    {
        var settings = await _configManager.LoadSettingsAsync();
        if (!settings.UpdateCheckEnabled)
        {
            return;
        }

        if (IsWithinThrottleWindow(settings.UpdateLastCheckUtc, settings.UpdateCheckIntervalHours))
        {
            return;
        }

        var current = _appVersionProvider.Current;
        if (current is null)
        {
            return;
        }

        // The source is pinned, never read from settings: see UpdateSource.
        var result = await _updateService.CheckForUpdatesAsync(
            current.Value,
            UpdateSource.RepositoryOwner,
            UpdateSource.RepositoryName,
            cancellationToken);

        if (result.Status == UpdateCheckStatus.CheckFailed)
        {
            // An offline launch retries next time. Not because every other cause is
            // transient - SourceNotFound covers a 451 that this client's own classifier calls
            // permanent - but because one GET per launch reaches nobody and costs nothing, and
            // a cause that is permanent today may not be tomorrow.
            //
            // A spent quota is the exception, and retrying makes it worse. The unauthenticated
            // GitHub quota is counted per ADDRESS, so an office behind one address shares a
            // single bucket; checking again on every launch while the quota reads zero keeps
            // that bucket pinned and is how the secondary limit gets tripped. Stamping the
            // check falls back to the ordinary check interval instead.
            //
            // Two costs, stated rather than hidden. That interval is UpdateCheckIntervalHours,
            // 24 hours by default but settable down to 1, and usually longer than the reset the
            // source quoted; honouring the quoted time needs a stored resume-at value, a
            // settings field and a migration, and waiting too long is the safe side of that.
            // And the backoff only reaches a quota this client RECOGNISED: GitHub's secondary
            // limit can answer 403 with neither a spent X-RateLimit-Remaining nor a Retry-After,
            // which reads as AccessDenied and still retries every launch. Adding AccessDenied to
            // this condition would close that, and would also back off a corporate proxy's 403
            // and a 401, delaying recovery once the rule is fixed; it is a costed option on the
            // update and security-fix notification path, not a change to make unattended.
            if (result.Failure == UpdateCheckFailure.RateLimited)
            {
                await PersistLastCheckAsync();
            }

            return;
        }

        await PersistLastCheckAsync();

        // A release that only lacks its installer or checksum stays silent for an installed
        // copy: publication is often still under way, and the next check offers it.
        UpdateInfo? installable = result.Status == UpdateCheckStatus.UpdateAvailable ? result.Update : null;
        ReleaseRef? manualOnly =
            result.Status == UpdateCheckStatus.UpdateNotInstallable && result.IsCopyNotInstalled
                ? result.Release
                : null;
        if ((installable?.Version ?? manualOnly?.Version) is not { } version
            || IsSkipped(version, settings.UpdateSkippedVersion))
        {
            return;
        }

        _candidateVersion = version;
        _releaseUrl = installable?.ReleaseUrl ?? manualOnly!.HtmlUrl;
        _availableUpdate = installable;
        CanInstall = installable is not null;
        // Plain fields: no generated notification, so bound controls must be told explicitly.
        DownloadAndInstallCommand.NotifyCanExecuteChanged();
        ViewReleaseCommand.NotifyCanExecuteChanged();
        BannerVersionText = version.ToString();

        // An offer, whatever the banner was showing before. The outcome notice set by
        // ReportPreviousAttemptAsync was never reset, so an update found right after a
        // failed attempt showed the failure text and a Dismiss button, with every offer
        // affordance collapsed: the offer for the very version that failed was swallowed.
        IsOutcomeNotice = false;
        if (installable is null)
        {
            SetBannerStatus("SettingsUpdateStatusNotInstallable", version.ToString());
        }
        else
        {
            SetBannerStatus(null);
        }

        IsBannerVisible = true;
    }

    /// <summary>
    /// The same throttled check, repeated while the application runs. Does nothing while the
    /// banner is showing or an install is running, so a periodic pass never replaces what the
    /// user is looking at.
    /// </summary>
    public Task RecheckAsync(CancellationToken cancellationToken)
        => IsBannerVisible || IsInstalling
            ? Task.CompletedTask
            : CheckOnStartupAsync(cancellationToken);

    private bool CanDownloadAndInstall() => !IsInstalling && _availableUpdate is not null;

    /// <summary>
    /// Whether the user asked to skip this version. Compared as versions, because the
    /// type's equality is numeric and a comparison of spellings would offer a skipped
    /// version again the day either side gains a leading 'v'.
    /// </summary>
    internal static bool IsSkipped(HeimdallVersion version, string? skippedVersion) =>
        HeimdallVersion.TryParse(skippedVersion, out HeimdallVersion skipped)
            ? skipped == version
            : string.Equals(version.ToString(), skippedVersion, StringComparison.Ordinal);

    /// <summary>
    /// Downloads the verified installer for the banner's update and launches the relauncher via
    /// the shared install flow; the app shuts down on success. Stays open on failure.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall), IncludeCancelCommand = true)]
    private async Task DownloadAndInstallAsync(CancellationToken cancellationToken)
    {
        var update = _availableUpdate;
        if (update is null)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmAsync(
            _localizer["SettingsUpdateConfirmTitle"],
            _localizer.Format("SettingsUpdateConfirmMessage", update.Version.ToString()));
        if (!confirmed)
        {
            return;
        }

        IsInstalling = true;
        DownloadProgress = 0;
        SetBannerStatus("SettingsUpdateStatusDownloading");
        try
        {
            var progress = new Progress<double>(p => DownloadProgress = p);
            var outcome = await _installFlow.RunAsync(update, progress, cancellationToken);

            // The same meaning as the settings screen gives a null key: nothing to say,
            // leave the status alone. The two surfaces used to read the shared mapper's
            // null differently.
            var key = UpdateInstallOutcomeText.StatusKey(outcome);
            if (key is not null)
            {
                SetBannerStatus(key);
            }
        }
        finally
        {
            IsInstalling = false;
        }
    }

    /// <summary>The same predicate as the settings screen's View release button.</summary>
    private bool CanViewRelease() => !string.IsNullOrWhiteSpace(_releaseUrl);

    [RelayCommand(CanExecute = nameof(CanViewRelease))]
    private void ViewRelease() => _browserLauncher.Open(_releaseUrl);

    private bool CanDismissBanner() => !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanDismissBanner))]
    private void Later()
    {
        IsBannerVisible = false;

        // Back to a neutral state, so a later offer is an offer.
        if (IsOutcomeNotice)
        {
            IsOutcomeNotice = false;
            SetBannerStatus(null);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDismissBanner))]
    private async Task SkipVersionAsync()
    {
        if (_candidateVersion is { } version)
        {
            var skipped = version.ToString();
            await _configManager.MergeSettingAsync(s => s.UpdateSkippedVersion = skipped);
        }

        IsBannerVisible = false;
    }

    private async Task PersistLastCheckAsync()
    {
        var nowUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        await _configManager.MergeSettingAsync(s => s.UpdateLastCheckUtc = nowUtc);
    }

    private static bool IsWithinThrottleWindow(string? lastCheckUtc, int intervalHours)
    {
        if (string.IsNullOrWhiteSpace(lastCheckUtc))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(
                lastCheckUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var last))
        {
            return false;
        }

        return (DateTimeOffset.UtcNow - last).TotalHours < intervalHours;
    }
}
