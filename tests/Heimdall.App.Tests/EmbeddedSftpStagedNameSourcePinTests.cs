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

using System.Text.RegularExpressions;

namespace Heimdall.App.Tests;

/// <summary>
/// The integrated editor stages a remote file under a name Windows accepts, as the external editor
/// does. Read from source: the view cannot be driven without a desktop. What the cleaning does to a
/// name is covered by the tests of the function itself.
/// </summary>
public sealed class EmbeddedSftpStagedNameSourcePinTests
{
    [Fact]
    public void TheInlineOpen_StagesTheFileUnderACleanedName()
    {
        string edit = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"),
            "private async Task EditFileCoreAsync("));

        string staged = Flatten("string localPath = Path.Combine(tempPath, "
            + "Core.Utilities.LocalFileNameSafety.Sanitize(Path.GetFileName(file.Name)));");

        // Plain presence first, for a readable failure; the chain then proves it is a live step.
        Assert.Contains(staged, edit, StringComparison.Ordinal);
        SourceStatements.AssertStatementChain(edit, "try", staged);
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
