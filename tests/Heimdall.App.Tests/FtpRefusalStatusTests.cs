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

using System.Net;
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Heimdall.Sftp.Tests;

namespace Heimdall.App.Tests;

/// <summary>The pane says why a name was refused, and shows what a failed folder delete left.</summary>
public sealed class FtpRefusalStatusTests
{
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("en", RemoteNameRefusalReason.NameNotSendable, "SftpErrorNameNotSendable")]
    [InlineData("fr", RemoteNameRefusalReason.RepeatedName, "SftpErrorNameRepeated")]
    [InlineData("es", RemoteNameRefusalReason.DestinationInsideSource, "SftpErrorDestinationInsideSource")]
    [InlineData("en", RemoteNameRefusalReason.EntryChanged, "SftpErrorEntryNoLongerAFile")]
    public async Task EachReason_HasItsOwnSentence(string locale, RemoteNameRefusalReason reason, string key)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync(locale);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(localizer: localizer);

        string sentence = viewModel.DescribeTransferError(new RemoteNameRefusedException(reason, "data "));

        Assert.Equal(localizer.Format(key, "data "), sentence);
        Assert.NotEqual(key, localizer[key]);
    }

    [Theory]
    [InlineData("/parent/target/sub/50%.txt", "SftpErrorNameNotSendable", "50%.txt")]
    [InlineData(null, "SftpDeleteFailedEntry", "target")]
    public async Task AFailedFolderDelete_SaysWhy_AndRefreshesThePane(string? odd, string key, string name)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            AdvertiseMlsd = true,
            RefusedRmd = new HashSet<string>(StringComparer.Ordinal) { "/parent/target" }
        });
        server.AddFile("/parent/target/first.txt");
        if (odd is not null)
        {
            server.AddFile(odd);
        }

        using FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(
            browser, localizer: localizer, dialogService: DispatchProxy.Create<IDialogService, ConfirmingProxy>());
        int before = server.Commands.Count;

        await viewModel.DeleteEntriesAsync([SftpTestKit.Directory("/parent/target")]).WaitAsync(Backstop);

        Assert.Equal(localizer.Format(key, name), viewModel.StatusText);
        Assert.True(viewModel.IsErrorStatus);
        Assert.Contains("MLSD /", server.Commands.Skip(before).Where(static line => line is "MLSD /"));
    }

    public class ConfirmingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.ReturnType == typeof(Task<bool>)
                ? Task.FromResult(true)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
