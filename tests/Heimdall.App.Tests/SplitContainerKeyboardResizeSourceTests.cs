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

namespace Heimdall.App.Tests;

/// <summary>
/// A splitter moved with the arrow keys completes no drag, so the ratio has to be saved from the
/// key release too. The behaviour itself needs a shown window and is covered by the desktop tests.
/// </summary>
public sealed class SplitContainerKeyboardResizeSourceTests
{
    private const string SaveStatement = "SaveSplitterRatio();";

    private static string Logic() =>
        SourceStatements.Logic("src", "Heimdall.App", "Views", "SplitContainerControl.xaml.cs");

    [Fact]
    public void TheSplitterKeyReleaseIsWired()
    {
        SourceStatements.AssertStatementChain(
            SourceStatements.Method(Logic(), "public SplitContainerControl()"),
            "Splitter.KeyUp += OnSplitterKeyUp;");
    }

    [Theory]
    [InlineData("private void OnSplitterKeyUp(object sender, System.Windows.Input.KeyEventArgs e)")]
    [InlineData("private void OnSplitterDragCompleted(")]
    public void KeyboardAndMouseResizeSaveTheRatioTheSameWay(string signature)
    {
        SourceStatements.AssertStatementChain(SourceStatements.Method(Logic(), signature), SaveStatement);
    }
}
