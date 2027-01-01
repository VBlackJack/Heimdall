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
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Dialogs;
using TwinShell.Core.Constants;
using TwinShell.Core.Enums;
using TwinShell.Core.Services;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that the limits on an action's lists never cost the operator what they typed.
/// </summary>
public sealed class CommandLibraryDuplicateLimitTests
{
    // Six shipped actions hold more than ten examples over their three lists: duplicating one
    // failed after the dialog had closed, and the edited text was lost.
    [Fact]
    public async Task EveryShippedAction_CanBeDuplicated()
    {
        string[] files = Directory.GetFiles(CommandGeneratorServiceTests.FindSeedActionsDirectory(), "*.json")
            .Where(file => !Path.GetFileName(file).StartsWith('_'))
            .ToArray();
        List<ActionModel> shipped = await TwinShellBootstrapper.ReadSeedActionsAsync(files);
        var service = new ActionService(
            new ActionServiceTests.RecordingActionRepository(), new FakeTwinShellLocalizationService());
        var refused = new List<string>();

        foreach (ActionModel action in shipped)
        {
            try
            {
                await service.CreateActionAsync(
                    CommandActionDialogViewModel.AsCopyOf(action, "Copy").ToAction());
            }
            catch (ArgumentException)
            {
                refused.Add(action.Id);
            }
        }

        Assert.NotEmpty(shipped);
        Assert.Empty(refused);
    }

    [Theory]
    [InlineData(Platform.Both)]
    [InlineData(Platform.Windows)]
    [InlineData(Platform.Linux)]
    public void TheDialog_RefusesAnExampleListOverTheLimit_WhileItIsOpen(Platform list)
    {
        CommandActionDialogViewModel vm = FilledDialog();
        for (int index = 0; index <= ValidationConstants.MaxActionExamplesCount; index++)
        {
            vm.Examples.Add(new ExampleEntryVm { Command = "echo", Platform = list });
        }

        vm.ValidateCommand.Execute(null);

        Assert.False(string.IsNullOrEmpty(vm.ValidationError));
    }

    [Fact]
    public void TheDialog_RefusesTooManyTags_WhileItIsOpen()
    {
        CommandActionDialogViewModel vm = FilledDialog();
        vm.Tags = string.Join(", ", Enumerable.Range(0, ValidationConstants.MaxActionTagsCount + 1).Select(i => "t" + i));

        vm.ValidateCommand.Execute(null);

        Assert.False(string.IsNullOrEmpty(vm.ValidationError));
    }

    [Fact]
    public void TheDialog_RefusesTooManyLinks_WhileItIsOpen()
    {
        CommandActionDialogViewModel vm = FilledDialog();
        for (int index = 0; index <= ValidationConstants.MaxActionLinksCount; index++)
        {
            vm.Links.Add(new LinkEntryVm { Title = "Doc", Url = "https://example.com/" + index });
        }

        vm.ValidateCommand.Execute(null);

        Assert.False(string.IsNullOrEmpty(vm.ValidationError));
    }

    // Positive control: every list full is accepted.
    [Fact]
    public void TheDialog_AcceptsEveryListAtItsLimit()
    {
        CommandActionDialogViewModel vm = FilledDialog();
        foreach (Platform list in new[] { Platform.Both, Platform.Windows, Platform.Linux })
        {
            for (int index = 0; index < ValidationConstants.MaxActionExamplesCount; index++)
            {
                vm.Examples.Add(new ExampleEntryVm { Command = "echo", Platform = list });
            }
        }

        vm.ValidateCommand.Execute(null);

        Assert.True(string.IsNullOrEmpty(vm.ValidationError), vm.ValidationError);
    }

    private static CommandActionDialogViewModel FilledDialog()
        => new() { Title = "Title", Category = "Ops", LinuxPattern = "ls" };
}
