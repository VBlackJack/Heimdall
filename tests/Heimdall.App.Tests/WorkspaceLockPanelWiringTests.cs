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

// The panel tests attach the panel themselves, and the creators of the dialogs need a running main
// window. Read from source: without the call a dialog stays readable over the locked workspace.
public sealed class WorkspaceLockPanelWiringTests
{
    [Theory]
    [InlineData("Task<string?> ShowBulkEditPasswordAsync(", "BulkPwd_Form", "string? result = ")]
    [InlineData("Task<ServerDialogResult?> ShowServerDialogAsync(", "DlgSrv_Form", "ServerDialogResult? result = ")]
    [InlineData("Task<GatewayDialogResult?> ShowGatewayDialogAsync(", "GatewayForm", "GatewayDialogResult? result = ")]
    public void TheCreatorAttachesTheLockPanelBeforeShowingTheDialog(
        string signature, string form, string showStatement)
    {
        string creator = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "WpfDialogService.cs"), signature);

        string fromAttach = SourceStatements.AssertStatementChain(
            creator, $"dialog.LockPanel.Attach(dialog.{form}, GetOwnerWindow()?.DataContext);");
        string fromShow = SourceStatements.AssertStatementChain(
            creator, showStatement + "dialog.ShowDialog()");

        Assert.True(fromAttach.Length > fromShow.Length, "The panel is attached after the dialog closed.");
    }
}
