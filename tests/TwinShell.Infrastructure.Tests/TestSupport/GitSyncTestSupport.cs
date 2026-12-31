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

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LibGit2Sharp;
using Microsoft.Extensions.Logging.Abstractions;
using TwinShell.Core.Interfaces;
using TwinShell.Core.Models;
using TwinShell.Infrastructure.Services;
using Fixture = TwinShell.Infrastructure.Tests.GitSyncServiceCancellationTests.GitRepositoryFixture;

namespace TwinShell.Infrastructure.Tests;

/// <summary>A sync service over the test repositories, under a localizer that echoes its input.</summary>
internal static class GitSyncTestSupport
{
    internal const string ArgumentSeparator = "|";

    internal static UserSettings Settings(Fixture fixture) => new()
    {
        GitRepositoryPath = fixture.LocalPath,
        GitRemoteUrl = fixture.BarePath,
        GitBranch = fixture.BranchName,
        GitUserName = "TwinShell Tests",
        GitUserEmail = "twinshell-tests@example.local",
        GitAutoPush = true,
    };

    internal static GitSyncService Create(UserSettings settings, ISyncService syncService)
        => new(
            new GitSyncServiceCancellationTests.FakeSettingsService(settings),
            NullLogger<GitSyncService>.Instance,
            new EchoLocalization(),
            new GitSyncServiceCancellationTests.SingleServiceScopeFactory(syncService));

    /// <summary>An export that writes one file of fixed content, so a second run changes nothing.</summary>
    internal static GitSyncServiceCancellationTests.ControllableSyncService ExportingSyncService()
        => new()
        {
            ExportHandler = (string folder, CancellationToken _) =>
            {
                File.WriteAllText(Path.Combine(folder, "library.json"), "the library");
                return Task.FromResult(new SyncExportResult { Success = true, ActionsExported = 1 });
            }
        };

    internal static string Tip(string repositoryPath, string branch)
    {
        using Repository repository = new(repositoryPath);
        return repository.Branches[branch].Tip.Sha;
    }

    internal static void SetOrigin(Fixture fixture, string url)
    {
        using Repository repository = new(fixture.LocalPath);
        repository.Network.Remotes.Update("origin", remote => remote.Url = url);
    }

    internal sealed class EchoLocalization : ILocalizationService
    {
        public CultureInfo CurrentCulture => CultureInfo.InvariantCulture;

        public CultureInfo[] SupportedCultures => [CultureInfo.InvariantCulture];

        public event EventHandler? LanguageChanged;

        public void ChangeLanguage(CultureInfo culture) => LanguageChanged?.Invoke(this, EventArgs.Empty);

        public void ChangeLanguage(string cultureCode) => LanguageChanged?.Invoke(this, EventArgs.Empty);

        public string GetString(string key) => key;

        public string GetFormattedString(string key, params object[] args)
            => string.Join(
                ArgumentSeparator,
                args.Select(arg => Convert.ToString(arg, CultureInfo.InvariantCulture)).Prepend(key));
    }
}

/// <summary>
/// A smart HTTP Git server on the loopback that advertises one branch and refuses every push of
/// it, the way a protected branch or a pre-receive hook answers. It counts what it is asked.
/// </summary>
internal sealed class RefusingGitServer : IDisposable
{
    internal const string Reason = "protected branch hook declined";

    private readonly HttpListener _listener = new();
    private readonly string _branch;
    private readonly string _advertisedTip;
    private int _requests;

    internal RefusingGitServer(string branch, string advertisedTip)
    {
        _branch = branch;
        _advertisedTip = advertisedTip;

        int port;
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Url = $"http://localhost:{port}/library.git";
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _ = ServeAsync();
    }

    internal string Url { get; }

    internal int Requests => Volatile.Read(ref _requests);

    private async Task ServeAsync()
    {
        try
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context = await _listener.GetContextAsync();
                Interlocked.Increment(ref _requests);
                await AnswerAsync(context);
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            // Disposed: nothing more to serve.
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        string path = context.Request.Url!.AbsolutePath;
        string body;
        if (path.EndsWith("/info/refs", StringComparison.Ordinal)
            && context.Request.QueryString["service"] == "git-receive-pack")
        {
            context.Response.ContentType = "application/x-git-receive-pack-advertisement";
            body = Line("# service=git-receive-pack\n") + "0000"
                + Line($"{_advertisedTip} refs/heads/{_branch}\0report-status delete-refs\n") + "0000";
        }
        else if (path.EndsWith("/git-receive-pack", StringComparison.Ordinal))
        {
            await context.Request.InputStream.CopyToAsync(Stream.Null);
            context.Response.ContentType = "application/x-git-receive-pack-result";
            body = Line("unpack ok\n") + Line($"ng refs/heads/{_branch} {Reason}\n") + "0000";
        }
        else
        {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            body = string.Empty;
        }

        byte[] bytes = Encoding.ASCII.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private static string Line(string payload)
        => (payload.Length + 4).ToString("x4", CultureInfo.InvariantCulture) + payload;

    public void Dispose() => _listener.Close();
}
