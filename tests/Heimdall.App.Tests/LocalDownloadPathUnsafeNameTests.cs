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
using Heimdall.App.ViewModels;

namespace Heimdall.App.Tests;

public sealed class LocalDownloadPathUnsafeNameTests
{
    [Theory]
    [InlineData("a:b")]
    [InlineData("msg:2,S")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("foo.")]
    [InlineData("foo ")]
    [InlineData("aux.c")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    public void TryResolveContained_NameWindowsCannotStoreSafely_IsRefused(string fileName)
    {
        string targetFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        bool resolved = LocalDownloadPath.TryResolveContained(targetFolder, fileName, out string localPath);

        Assert.False(resolved);
        Assert.Equal(string.Empty, localPath);
    }

    [Theory]
    [InlineData("report.txt")]
    [InlineData(".bashrc")]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    public void TryResolveContained_OrdinaryName_IsAllowed(string fileName)
    {
        string targetFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        bool resolved = LocalDownloadPath.TryResolveContained(targetFolder, fileName, out string localPath);

        Assert.True(resolved);
        Assert.Equal(Path.GetFullPath(Path.Combine(targetFolder, fileName)), localPath);
    }
}
