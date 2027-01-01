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
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A delete scope reads a folder once, so the kind of an entry can be out of date by the time it
/// is deleted. The real <see cref="SftpClient"/> and listed entries run here; only the session
/// below them is scripted.
/// </summary>
public sealed class SftpDeleteScopeStaleKindTests
{
    private const uint DirectoryMode = 0x41ED; // 040755
    private const uint LinkMode = 0xA1FF; // 0120777

    [Fact]
    public async Task AListedFolderThatBecameALink_IsRemovedWithoutATrailingSlash()
    {
        using var server = new ScriptedSftp(("first", DirectoryMode), ("second", DirectoryMode));
        var runner = new RecordingRunner();
        using SftpBrowser browser = Connected(server, runner);
        IRemoteDeleteScope scope = browser.OpenDeleteScope();
        await scope.DeleteAsync("/srv/first");

        server.SetMode("second", LinkMode);
        await scope.DeleteAsync("/srv/second");

        // Without the slash, "rm -r" removes a link and never what it points to.
        Assert.Equal(
            ["env LC_ALL=C rm -r -- '/srv/first'", "env LC_ALL=C rm -r -- '/srv/second'"],
            runner.Commands);
        Assert.Equal(1, server.ListingCount);
        Assert.Empty(server.Removed);
    }

    [Fact]
    public async Task AListedLinkThatBecameAFolder_IsNeverRemovedRecursively()
    {
        using var server = new ScriptedSftp(("first", DirectoryMode), ("second", LinkMode));
        var runner = new RecordingRunner();
        using SftpBrowser browser = Connected(server, runner);
        IRemoteDeleteScope scope = browser.OpenDeleteScope();
        await scope.DeleteAsync("/srv/first");

        server.SetMode("second", DirectoryMode);
        server.RemoveFailure = new SshException("Failure");
        await Assert.ThrowsAsync<SshException>(() => scope.DeleteAsync("/srv/second"));

        Assert.Equal(["env LC_ALL=C rm -r -- '/srv/first'"], runner.Commands);
        Assert.Equal(["/srv/second"], server.Removed);
        Assert.Equal(1, server.ListingCount);
    }

    internal static SftpBrowser Connected(ScriptedSftp server, ISftpExecCommandRunner runner)
    {
        var browser = new SftpBrowser(runner);
        typeof(SftpBrowser)
            .GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(browser, server.Client);
        return browser;
    }

    internal sealed class RecordingRunner : ISftpExecCommandRunner
    {
        public List<string> Commands { get; } = [];

        public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
        {
            Commands.Add(command);
            return Task.FromResult(new SftpExecResult(0, string.Empty));
        }
    }

    /// <summary>A connected client whose session holds one folder, "/srv".</summary>
    internal sealed class ScriptedSftp : IDisposable
    {
        private readonly Dictionary<string, uint> _entries;
        private bool _listingSent;

        public ScriptedSftp(params (string Name, uint Mode)[] entries)
        {
            _entries = entries.ToDictionary(entry => entry.Name, entry => entry.Mode, StringComparer.Ordinal);
            Assembly library = typeof(SftpClient).Assembly;
            Type factoryType = Internal(library, "Renci.SshNet.IServiceFactory");
            object sftp = Proxy(Internal(library, "Renci.SshNet.Sftp.ISftpSession"), Answer);
            object session = Proxy(Internal(library, "Renci.SshNet.ISession"), (name, _) =>
                name == "get_IsConnected" ? true : null);
            object factory = Proxy(factoryType, (name, _) => name switch
            {
                "CreateSession" => session,
                "CreateSftpSession" => sftp,
                _ => null,
            });

            ConstructorInfo constructor = typeof(SftpClient).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(ConnectionInfo), typeof(bool), factoryType])!;
            var info = new ConnectionInfo("host.invalid", "user", new PasswordAuthenticationMethod("user", "unused"));
            Client = (SftpClient)constructor.Invoke([info, false, factory]);
            Client.Connect();
        }

        public SftpClient Client { get; }

        public int ListingCount { get; private set; }

        public List<string> Removed { get; } = [];

        public Exception? RemoveFailure { get; set; }

        public void SetMode(string name, uint mode) => _entries[name] = mode;

        public void Dispose() => Client.Dispose();

        private object? Answer(string name, object?[]? args)
        {
            switch (name)
            {
                case "get_IsOpen":
                    return true;
                case "GetCanonicalPath":
                    return args![0];
                case "RequestOpenDir":
                    ListingCount++;
                    _listingSent = false;
                    return new byte[] { 1 };
                case "RequestReadDir":
                    if (_listingSent)
                    {
                        return null;
                    }

                    _listingSent = true;
                    return _entries
                        .Select(entry => new KeyValuePair<string, SftpFileAttributes>(entry.Key, Attributes(entry.Value)))
                        .ToArray();
                case "RequestRemove":
                    Removed.Add((string)args![0]!);
                    return RemoveFailure is null ? null : throw RemoveFailure;
                default:
                    return null;
            }
        }

        private static SftpFileAttributes Attributes(uint mode)
        {
            ConstructorInfo constructor = typeof(SftpFileAttributes)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Single(candidate => candidate.GetParameters().Length == 7);
            return (SftpFileAttributes)constructor.Invoke(
                [DateTime.UnixEpoch, DateTime.UnixEpoch, 0L, 0, 0, mode, null]);
        }

        private static Type Internal(Assembly library, string name)
            => library.GetType(name, throwOnError: true)!;

        private static object Proxy(Type interfaceType, Func<string, object?[]?, object?> answer)
        {
            object proxy = DispatchProxy.Create(interfaceType, typeof(ScriptedProxy));
            ((ScriptedProxy)proxy).Answer = answer;
            return proxy;
        }
    }

    // Not sealed: DispatchProxy derives from it.
    public class ScriptedProxy : DispatchProxy
    {
        public Func<string, object?[]?, object?> Answer { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? answer = Answer(targetMethod!.Name, args);
            Type returnType = targetMethod.ReturnType;
            return answer is null && returnType.IsValueType && returnType != typeof(void)
                ? Activator.CreateInstance(returnType)
                : answer;
        }
    }
}
