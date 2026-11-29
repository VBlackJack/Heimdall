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
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// Where a user reads what a profile with a remote forward would do: the list the connect-time
/// question shows and the notice of the session dialog.
/// </summary>
public sealed class RemoteForwardTrustSurfaceTests
{
    private static readonly IReadOnlyDictionary<string, string> NoTitles =
        new Dictionary<string, string>(StringComparer.Ordinal);

    [Fact]
    public async Task Describe_ForwardOnlyProfile_ListsTheForwardRow()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = 2222, RemoteLocalPort = 8080 };

        string text = ExecutionTrustDescriber.Describe(profile, NoTitles, localizer);

        Assert.Equal(localizer.Format("ServerDialogExecutionTrustRemoteForward", 2222, 8080), text);
        Assert.Contains("2222", text, StringComparison.Ordinal);
        Assert.Contains("8080", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Describe_ForwardWithoutLocalPort_NamesTheBindPortAsTheTarget()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        ServerProfileDto profile = new() { ConnectionType = "SSH", RemoteBindPort = 2222 };

        string text = ExecutionTrustDescriber.Describe(profile, NoTitles, localizer);

        Assert.Equal(localizer.Format("ServerDialogExecutionTrustRemoteForward", 2222, 2222), text);
    }

    [Fact]
    public async Task Describe_NoForward_ListsNoForwardRow()
    {
        LocalizationManager localizer = await CreateLocalizerAsync();
        ServerProfileDto profile = new() { ConnectionType = "SSH", SshStartupCommand = "id" };

        string text = ExecutionTrustDescriber.Describe(profile, NoTitles, localizer);

        Assert.DoesNotContain(
            localizer.Format("ServerDialogExecutionTrustRemoteForward", 0, 0),
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Dialog_ImportedForwardOnlyProfile_ShowsTheTrustNoticeAndStaysUntrustedOnSave()
    {
        ServerDialogViewModel viewModel = ServerDialogViewModel.FromDto(
            new ServerProfileDto
            {
                Id = "srv-1",
                DisplayName = "Imported",
                ConnectionType = "SSH",
                RemoteServer = "10.0.0.1",
                RemoteBindPort = 2222,
                RemoteLocalPort = 8080,
                ExecutionConfirmed = false
            });

        viewModel.DisplayName = "Renamed";

        Assert.True(viewModel.ShowExecutionTrustNotice);
        Assert.False(viewModel.ToDto().ExecutionConfirmed);
    }

    [Fact]
    public void Dialog_ConfirmedForwardProfile_ShowsNoNotice()
    {
        ServerDialogViewModel viewModel = ServerDialogViewModel.FromDto(
            new ServerProfileDto
            {
                Id = "srv-1",
                DisplayName = "Mine",
                ConnectionType = "SSH",
                RemoteServer = "10.0.0.1",
                RemoteBindPort = 2222,
                ExecutionConfirmed = true
            });

        Assert.False(viewModel.ShowExecutionTrustNotice);
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }
}
