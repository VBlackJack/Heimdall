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

using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

// The idle lock can fire while a dialog is open. Sealing a typed password then throws, so the
// view model has to refuse the save and keep the form, never let the exception out.
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class WorkspaceLockDialogSaveTests : IDisposable
{
    private const string TypedPassword = "TypedWhileAway1!";

    private readonly CredentialProtectorStateScope _scope = new();

    public WorkspaceLockDialogSaveTests()
    {
        // A vault that is configured and has no key: the locked state.
        CredentialProtector.SetVaultEnabled(true);
    }

    public void Dispose() => _scope.Dispose();

    [Fact]
    public void ServerDialog_LockedVault_RefusesTheSaveAndKeepsTheFields()
    {
        ServerDialogViewModel viewModel = new()
        {
            DisplayName = "Server",
            RemoteServer = "server.example.test",
            ConnectionType = "RDP",
            RdpPassword = TypedPassword
        };

        Assert.Null(viewModel.TryBuildForSave());

        Assert.Equal("DialogSaveWorkspaceLocked", viewModel.ValidationError);
        Assert.Equal(TypedPassword, viewModel.RdpPassword);
        Assert.Equal("Server", viewModel.DisplayName);
    }

    [Fact]
    public void GatewayDialog_LockedVault_RefusesTheSaveAndKeepsTheFields()
    {
        GatewayDialogViewModel viewModel = new()
        {
            Name = "Gateway",
            Host = "gateway.example.test",
            User = "user",
            Password = TypedPassword
        };

        Assert.Null(viewModel.TryBuildForSave());

        Assert.Equal("DialogSaveWorkspaceLocked", viewModel.ValidationError);
        Assert.Equal(TypedPassword, viewModel.Password);
    }
}
