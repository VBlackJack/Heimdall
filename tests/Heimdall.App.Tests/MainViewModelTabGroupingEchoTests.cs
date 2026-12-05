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

using System.Collections.Concurrent;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using TestHarness = Heimdall.App.Tests.SessionCoordinatorPreMountTests.TestHarness;

namespace Heimdall.App.Tests;

/// <summary>
/// A quick second toggle of the tab grouping preference against the echo of the first save.
/// </summary>
/// <remarks>
/// Producers: <c>MainViewModel.PersistTabGroupingPreferenceAsync</c> saves each toggle, the
/// config manager raises <c>SettingsChanged</c> after every save, and
/// <c>MainViewModel.OnSettingsChanged</c> posts <c>ApplyTabGroupingPreference</c> to the UI
/// dispatcher. The fake dispatcher holds those posts so the test decides when each echo lands.
/// </remarks>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class MainViewModelTabGroupingEchoTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose() => _scope.Dispose();

    [Fact]
    public async Task GroupTabsByFolder_ToggledOnThenOffBeforeTheFirstEcho_EndsOffInTheUiAndInTheStore()
    {
        IConfigManager? config = null;
        using TestHarness harness = TestHarness.Create(profileLookupFactory: manager =>
        {
            config = manager;
            return null!;
        });
        Assert.NotNull(config);
        ConcurrentQueue<Action> held = HoldPostedActions(harness);

        harness.Main.Connection.GroupTabsByFolder = true;
        harness.Main.Connection.GroupTabsByFolder = false;

        await WaitUntilStoreAsync(config, settings => !settings.GroupSessionTabsByFolder);
        await WaitForPostsAsync(held, minimum: 2);

        // Delivered in the order the saves completed, both after the second toggle.
        DrainInOrder(held);

        Assert.False(harness.Main.Connection.GroupTabsByFolder);
        Assert.False((await config.LoadSettingsAsync()).GroupSessionTabsByFolder);
    }

    private static ConcurrentQueue<Action> HoldPostedActions(TestHarness harness)
    {
        ConcurrentQueue<Action> held = new();
        harness.Dispatcher.InvokeAsyncActionHandler = held.Enqueue;
        return held;
    }

    private static void DrainInOrder(ConcurrentQueue<Action> held)
    {
        while (held.TryDequeue(out Action? action))
        {
            action();
        }
    }

    private static async Task WaitForPostsAsync(ConcurrentQueue<Action> held, int minimum)
    {
        using CancellationTokenSource timeout = new(TestTimeout);
        while (held.Count < minimum)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task WaitUntilStoreAsync(IConfigManager config, Func<AppSettings, bool> predicate)
    {
        using CancellationTokenSource timeout = new(TestTimeout);
        while (!predicate(await config.LoadSettingsAsync()))
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
