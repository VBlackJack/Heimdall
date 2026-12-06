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

/// <summary>
/// Every diagnostic code the parser can raise reaches the import preview as a sentence, never as the name
/// of the enum member, and a diagnostic from an included file names that file.
/// </summary>
public sealed class ImportOpenSshConfigDiagnosticMessagesTests
{
    private const string Context = "ctx-marker";

    public static TheoryData<OpenSshDiagnosticCode> AllCodes()
    {
        var data = new TheoryData<OpenSshDiagnosticCode>();
        foreach (var code in Enum.GetValues<OpenSshDiagnosticCode>())
        {
            data.Add(code);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllCodes))]
    public async Task EveryDiagnosticCode_IsShownAsASentence_NotAsItsEnumName(OpenSshDiagnosticCode code)
    {
        await using var fixture = await ViewModelFixture.CreateAsync();

        await fixture.ViewModel.InitializeAsync(Result(new OpenSshImportDiagnostic(OpenSshDiagnosticLevel.Warning, 4, code, Context)));

        var diagnostic = Assert.Single(fixture.ViewModel.Diagnostics);
        Assert.DoesNotContain(code.ToString(), diagnostic.Message, StringComparison.Ordinal);
        Assert.StartsWith("Line 4: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message["Line 4: ".Length..]));
    }

    [Fact]
    public async Task ADiagnosticFromAnIncludedFile_NamesTheFileAndNotItsFolder()
    {
        await using var fixture = await ViewModelFixture.CreateAsync();
        var sourceFile = Path.Combine(Path.GetTempPath(), "private-folder-name", "conf.d", "a.conf");

        await fixture.ViewModel.InitializeAsync(Result(new OpenSshImportDiagnostic(
            OpenSshDiagnosticLevel.Warning,
            7,
            OpenSshDiagnosticCode.IncludeRefused,
            Context,
            sourceFile)));

        var diagnostic = Assert.Single(fixture.ViewModel.Diagnostics);
        Assert.StartsWith("a.conf, line 7: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-folder-name", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(Context, diagnostic.Message, StringComparison.Ordinal);
    }

    private static OpenSshParseResult Result(OpenSshImportDiagnostic diagnostic)
    {
        return new OpenSshParseResult(
        [
            new OpenSshImportCandidate { Alias = "prod", HostName = "prod.example.com", SourceLineNumber = 1 }
        ],
        [diagnostic]);
    }

    private sealed class ViewModelFixture : IAsyncDisposable
    {
        private readonly string _rootPath;

        private ViewModelFixture(string rootPath, ImportOpenSshConfigDialogViewModel viewModel)
        {
            _rootPath = rootPath;
            ViewModel = viewModel;
        }

        public ImportOpenSshConfigDialogViewModel ViewModel { get; }

        public static async Task<ViewModelFixture> CreateAsync()
        {
            var rootPath = Path.Combine(Path.GetTempPath(), "heimdall-l6-diag-messages-tests", Guid.NewGuid().ToString("N"));
            var configManager = new ConfigManager(rootPath);
            await configManager.InitializeAsync();
            var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
            return new ViewModelFixture(
                rootPath,
                new ImportOpenSshConfigDialogViewModel(localizer, new OpenSshConfigImporter(configManager)));
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                Directory.Delete(_rootPath, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }
}
