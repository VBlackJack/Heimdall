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

using System;
using System.IO;
using System.Text.RegularExpressions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// A Citrix session that ends has to reach the tab and the connection state machine, not only
/// the view's own text. Source guards: the view cannot be built without a desktop.
/// </summary>
public sealed class CitrixEndedSessionStatusTests
{
    [Fact]
    public void TheView_SaysWhenItsRunningStateChanges()
    {
        string update = Method("Views", "EmbeddedCitrixView.xaml.cs", "private void UpdateStatus(bool isRunning)");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(update, "bool changed = _statusRunning != isRunning;"));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(update, "if (changed)"));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            ViewSource.HandlerBody(update, "if (changed)"), "RunningChanged?.Invoke(isRunning);"));
    }

    [Fact]
    public void TheWiring_WritesTheTabStatus_AndMovesTheStateMachine()
    {
        string wire = Method("Services", "EmbeddedSessionManager.cs", "private void WireCitrixView(");

        Assert.True(ViewSource.IsStatementOfTheMethodBody(wire, "view.RunningChanged += (running) =>"));
        string handler = ViewSource.HandlerBody(wire, "view.RunningChanged +=");
        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            handler,
            "_connectionSm.TryTransition( view.OwningPane?.ServerId ?? sessionTab.ServerId, "
                + "running ? ConnectionState.Connected : ConnectionState.Disconnected);"));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            handler,
            "string status = running ? SessionStatusTokens.Connected : SessionStatusTokens.Disconnected;"));
        Assert.True(ViewSource.IsStatementOfTheMethodBody(
            handler, "WriteHostStatus(sessionTab, view.OwningPane, status);"));
    }

    // One space for any run of white space, so a statement reads the same however it is wrapped.
    private static string Method(string folder, string file, string signature)
    {
        string logic = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", folder, file)));
        return Regex.Replace(ViewSource.HandlerBody(logic, signature), @"\s+", " ");
    }
}
