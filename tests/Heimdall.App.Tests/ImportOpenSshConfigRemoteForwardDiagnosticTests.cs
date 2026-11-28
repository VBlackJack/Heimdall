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
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

public sealed class ImportOpenSshConfigRemoteForwardDiagnosticTests
{
    [Theory]
    [InlineData(OpenSshDiagnosticCode.RemoteForwardNotImported, OpenSshDiagnosticLevel.Warning)]
    [InlineData(OpenSshDiagnosticCode.RemoteForwardExtraIgnored, OpenSshDiagnosticLevel.Info)]
    public async Task RemoteForwardDiagnostics_AreLocalizedAndCarryTheirContext(
        OpenSshDiagnosticCode code,
        OpenSshDiagnosticLevel level)
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "heimdall-remote-forward-diag-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var configManager = new ConfigManager(rootPath);
            await configManager.InitializeAsync();
            var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
            var viewModel = new ImportOpenSshConfigDialogViewModel(localizer, new OpenSshConfigImporter(configManager));

            await viewModel.InitializeAsync(new OpenSshParseResult(
            [
                new OpenSshImportCandidate { Alias = "prod", HostName = "prod.example.com", SourceLineNumber = 1 }
            ],
            [
                new OpenSshImportDiagnostic(level, 3, code, "prod: 9000 db.internal:5432")
            ]));

            var diagnostic = Assert.Single(viewModel.Diagnostics);
            Assert.Equal(level == OpenSshDiagnosticLevel.Warning, diagnostic.IsWarning);
            Assert.Contains("prod: 9000 db.internal:5432", diagnostic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(code.ToString(), diagnostic.Message, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(rootPath, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }
}
