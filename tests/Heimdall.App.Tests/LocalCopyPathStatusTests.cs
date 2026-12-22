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

using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>The message about a busy clipboard does not outlive a copy that then works.</summary>
public sealed class LocalCopyPathStatusTests
{
    [Fact]
    public async Task ACopyThatWorks_PutsTheNormalStatusBack()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        LocalFileBrowserViewModel viewModel = new(scratch.Path, localizer);
        viewModel.ReportCopyPathResult(copied: false);
        Assert.Equal(localizer["PropertiesCopyFailed"], viewModel.StatusText);

        viewModel.ReportCopyPathResult(copied: true);

        Assert.NotEqual(localizer["PropertiesCopyFailed"], viewModel.StatusText);
        Assert.False(viewModel.IsErrorStatus);
    }
}
