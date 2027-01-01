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

using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>A shell reports its directory at every prompt; the pane moves only when it changes.</summary>
public sealed class SftpDirectoryFollowerTests
{
    private readonly List<string> _navigations = [];
    private readonly Queue<bool> _ran = new();
    private readonly List<TaskCompletionSource> _waits = [];
    private string _current = "/home";

    [Fact]
    public async Task SeveralQuickDirectories_GiveOneNavigationToTheLast()
    {
        SftpDirectoryFollower follower = Create();

        follower.Follow("/a");
        follower.Follow("/b");
        follower.Follow("/c");
        await Settle(follower);

        Assert.Equal(["/c"], _navigations);
    }

    [Fact]
    public async Task ABusyPane_IsAskedAgain()
    {
        SftpDirectoryFollower follower = Create();
        _ran.Enqueue(false);

        follower.Follow("/a");
        await Settle(follower);

        Assert.Equal(["/a", "/a"], _navigations);
    }

    [Fact]
    public async Task ANewerDirectory_ReplacesABusyOne()
    {
        SftpDirectoryFollower? follower = null;
        follower = new SftpDirectoryFollower(
            () => _current,
            path =>
            {
                _navigations.Add(path);
                if (path != "/a")
                {
                    return Task.FromResult(true);
                }

                follower!.Follow("/b");
                return Task.FromResult(false);
            },
            Wait);

        follower.Follow("/a");
        await Settle(follower);

        Assert.Equal(["/a", "/b"], _navigations);
    }

    [Fact]
    public async Task AnUnchangedDirectory_DoesNotPullThePaneBack()
    {
        SftpDirectoryFollower follower = Create();
        follower.Follow("/a");
        await Settle(follower);

        _current = "/elsewhere";
        follower.Follow("/a");
        await Settle(follower);

        Assert.Equal(["/a"], _navigations);
    }

    [Fact]
    public async Task TheDirectoryAlreadyShown_IsNotListed_NorLater()
    {
        SftpDirectoryFollower follower = Create();
        follower.Follow("/home");
        await Settle(follower);

        _current = "/elsewhere";
        follower.Follow("/home");
        await Settle(follower);

        Assert.Empty(_navigations);
    }

    [Fact]
    public async Task TogglingFollow_AllowsTheSameDirectoryAgain()
    {
        SftpDirectoryFollower follower = Create();
        follower.Follow("/a");
        await Settle(follower);

        _current = "/elsewhere";
        follower.Reset();
        follower.Follow("/a");
        await Settle(follower);

        Assert.Equal(["/a", "/a"], _navigations);
    }

    [Fact]
    public async Task NothingRuns_AfterTheViewStops()
    {
        SftpDirectoryFollower follower = Create();

        follower.Follow("/a");
        follower.Stop();
        follower.Follow("/b");
        await Settle(follower);

        Assert.Empty(_navigations);
    }

    private SftpDirectoryFollower Create() => new(
        () => _current,
        path =>
        {
            _navigations.Add(path);
            bool ran = !_ran.TryDequeue(out bool scripted) || scripted;
            if (ran)
            {
                _current = path;
            }

            return Task.FromResult(ran);
        },
        Wait);

    private Task Wait(TimeSpan delay)
    {
        TaskCompletionSource wait = new();
        _waits.Add(wait);
        return wait.Task;
    }

    // Ends every quiet delay as it is asked for, until the follower has nothing left to do.
    private async Task Settle(SftpDirectoryFollower follower)
    {
        for (int round = 0; round < 20 && !follower.Running.IsCompleted; round++)
        {
            foreach (TaskCompletionSource wait in _waits.ToArray())
            {
                wait.TrySetResult();
            }

            await Task.Yield();
        }

        await follower.Running.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
