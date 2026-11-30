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

using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// Stopping a recording by hand consults the empty-recording decision before it opens an export.
/// Read from source because the view needs a desktop to construct.
/// </summary>
public sealed class RecordCastEmptyGuardSourceTests
{
    private const string Signature = "private void OnRecordCastClick(object sender, System.Windows.RoutedEventArgs e)";
    private const string Guard = "if (!LastCastRecordingStore.HasEventsToExport(recorder))";
    private const string Export = "_ = SaveCastRecordingAsync(recorder);";

    // Mutant: the guard block removed (an empty recording opens an export).
    [Fact]
    public void AnEmptyRecording_LeavesTheClickHandlerBeforeTheExport()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSshView.MacrosAndLog.cs"),
            Signature);

        SourceStatements.AssertStatementChain(logic, Guard, "return;");
        SourceStatements.AssertStatementChain(logic, Export);
        Assert.True(
            logic.IndexOf(Guard, StringComparison.Ordinal) < logic.IndexOf(Export, StringComparison.Ordinal),
            "The empty-recording guard must come before the export.");
    }
}
