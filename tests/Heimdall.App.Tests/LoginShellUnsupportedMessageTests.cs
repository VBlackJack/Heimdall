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
using System.Text.Json;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>A fish login shell is explained to the user and stops a sudo batch instead of being retried.</summary>
public sealed class LoginShellUnsupportedMessageTests
{
    private const string Key = "SftpErrorLoginShellUnsupported";

    [Fact]
    public async Task DescribeTransferError_NamesTheLoginShellRefusal()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        EmbeddedSftpViewModel viewModel = new(new FakeUiDispatcher());
        typeof(EmbeddedSftpViewModel)
            .GetField("_localizer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, localizer);

        string message = viewModel.DescribeTransferError(new RemoteLoginShellUnsupportedException());

        Assert.Equal(localizer.GetString(Key), message);
        Assert.NotEqual(Key, message);
    }

    [Fact]
    public void TheRefusalStopsASudoBatchAndIsNotAPermissionError()
    {
        RemoteLoginShellUnsupportedException refusal = new();
        SudoBatchGuard guard = new();

        guard.Record(refusal);

        Assert.True(SudoBatchGuard.IsBatchFatal(refusal));
        Assert.True(guard.IsStopped);
        Assert.False(guard.StoppedOnAuthentication);
        Assert.False(EmbeddedSftpViewModel.IsPermissionDenied(refusal));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public void TheKeyExistsInEveryLanguage(string language)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "locales", language + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));

        Assert.True(document.RootElement.TryGetProperty(Key, out JsonElement value));
        Assert.False(string.IsNullOrWhiteSpace(value.GetString()));
    }
}
