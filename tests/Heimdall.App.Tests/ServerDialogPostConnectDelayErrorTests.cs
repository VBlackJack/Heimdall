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

namespace Heimdall.App.Tests;

/// <summary>
/// The message about an unreadable post-connect delay goes away with its cause, without waiting
/// for another Save.
/// </summary>
public sealed class ServerDialogPostConnectDelayErrorTests
{
    [Fact]
    public void CorrectingTheDelay_ClearsTheError()
    {
        ServerDialogViewModel viewModel = RefusedProfile();

        viewModel.PostConnectSteps[0].DelayMsText = "200";

        AssertCleared(viewModel);
    }

    [Fact]
    public void RemovingTheFaultyStep_ClearsTheError()
    {
        ServerDialogViewModel viewModel = RefusedProfile();
        viewModel.SelectedPostConnectStep = viewModel.PostConnectSteps[0];

        viewModel.RemovePostConnectStepCommand.Execute(null);

        AssertCleared(viewModel);
    }

    private static ServerDialogViewModel RefusedProfile()
    {
        ServerDialogViewModel viewModel = new()
        {
            IsEditMode = true,
            IsProtocolSelected = true,
            ConnectionType = "SSH",
            DisplayName = "host",
            RemoteServer = "host.example",
            SshUsername = "ops",
            SshPort = 2222,
        };
        viewModel.AddPostConnectStepCommand.Execute(null);
        viewModel.PostConnectSteps[0].DelayMsText = "15x";
        viewModel.ValidateCommand.Execute(null);
        Assert.NotNull(viewModel.PostConnectDelayError);
        return viewModel;
    }

    private static void AssertCleared(ServerDialogViewModel viewModel)
    {
        Assert.Null(viewModel.PostConnectDelayError);
        Assert.Null(viewModel.ValidationError);
        Assert.Equal(0, viewModel.OptionsTabErrorCount);
    }
}
