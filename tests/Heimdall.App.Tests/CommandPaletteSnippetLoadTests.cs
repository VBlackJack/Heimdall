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

using System.Reflection;
using Heimdall.App.ViewModels.CommandPalette;
using Heimdall.Core.Localization;
using Microsoft.Extensions.DependencyInjection;
using TwinShell.Core.Interfaces;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// Reading and decoding the command library stays off the thread that opens the palette, and an
/// older read never replaces a newer one.
/// </summary>
public sealed class CommandPaletteSnippetLoadTests
{
    [Fact]
    public async Task TheLibrary_IsDecodedAwayFromTheOpeningThread()
    {
        LocalizationManager localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("en");
        StaDispatcherRunner.Run(async () =>
        {
            int openingThread = Environment.CurrentManagedThreadId;
            int decodingThread = openingThread;

            IEnumerable<ActionModel> Decode()
            {
                decodingThread = Environment.CurrentManagedThreadId;
                yield return new ActionModel { Title = "decoded" };
            }

            CommandPaletteViewModel palette = CreatePalette(localizer, () => Task.FromResult(Decode()));

            await RefreshAsync(palette);

            Assert.Equal("decoded", Assert.Single(palette.Snippets).Title);
            Assert.NotEqual(openingThread, decodingThread);
        });
    }

    [Fact]
    public async Task AnOlderReadThatEndsLast_DoesNotReplaceTheNewerOne()
    {
        LocalizationManager localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("en");
        TaskCompletionSource firstReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IEnumerable<ActionModel>> firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        CommandPaletteViewModel palette = CreatePalette(localizer, () =>
        {
            if (Interlocked.Increment(ref reads) > 1)
            {
                return Task.FromResult<IEnumerable<ActionModel>>([new ActionModel { Title = "newer" }]);
            }

            firstReadStarted.SetResult();
            return firstRead.Task;
        });

        Task older = RefreshAsync(palette);
        await firstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await RefreshAsync(palette);
        firstRead.SetResult([new ActionModel { Title = "older" }]);
        await older;

        Assert.Equal("newer", Assert.Single(palette.Snippets).Title);
    }

    private static Task RefreshAsync(CommandPaletteViewModel palette)
        => (Task)typeof(CommandPaletteViewModel)
            .GetMethod("RefreshSnippetCacheAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(palette, null)!;

    private static CommandPaletteViewModel CreatePalette(
        LocalizationManager localizer,
        Func<Task<IEnumerable<ActionModel>>> read)
    {
        ServiceCollection services = new();
        services.AddScoped(_ =>
        {
            IActionService actions = DispatchProxy.Create<IActionService, ReadingActionService>();
            ((ReadingActionService)(object)actions).Read = read;
            return actions;
        });
        return new CommandPaletteViewModel(
            null!, localizer, null!, null!, null!, null!, null!, null!,
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
    }

    /// <summary>An action service that only answers the read the palette makes.</summary>
    public class ReadingActionService : DispatchProxy
    {
        public Func<Task<IEnumerable<ActionModel>>> Read { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IActionService.GetAllActionsAsync)
                ? Read()
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
