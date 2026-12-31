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
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The notice of a file restored from its backup comes after both documents have been read: a
/// damaged inventory is only found by reading it, and the notice is shown once.
/// </summary>
public sealed class StartupRecoveryNoticeOrderSourceTests
{
    [Fact]
    public void TheInventoryIsRead_BeforeTheRecoveredDocumentsAreReported()
    {
        const string InventoryRead = "await configManager.LoadServersAsync();";
        const string Notice = "if (configManager is ConfigManager concreteConfig";
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "App.xaml.cs"));
        string startup = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(source),
            "protected override async void OnStartup(StartupEventArgs e)");
        string tryScope = SourceStatements.AssertStatementChain(startup, "try");

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(tryScope, InventoryRead),
            "The inventory is not read as a step of the startup.");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(tryScope, Notice));
        Assert.True(
            tryScope.IndexOf(InventoryRead, StringComparison.Ordinal)
                < tryScope.IndexOf(Notice, StringComparison.Ordinal),
            "The recovery notice is shown before the inventory has been read.");
    }
}
