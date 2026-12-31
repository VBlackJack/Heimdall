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
/// A tree of remote entries behind a real <see cref="SftpBrowser"/> and <see cref="SftpClient"/>:
/// only the session below them is scripted. Recursive delete commands are recorded, never run.
/// </summary>
internal sealed class ScriptedSftpTree : IDisposable, ISftpExecCommandRunner
{
    private const uint DirectoryMode = 0x41ED; // 040755
    private const uint FileMode = 0x81A4; // 0100644
    private const uint LinkMode = 0xA1FF; // 0120777

    private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _openFolders = [];
    private readonly HashSet<int> _listed = [];
    private readonly SftpClient _client;
    private int _nextHandle;

    public ScriptedSftpTree()
    {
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
        ConnectionInfo info = new("host.invalid", "user", new PasswordAuthenticationMethod("user", "unused"));
        _client = (SftpClient)constructor.Invoke([info, false, factory]);
        _client.Connect();

        Browser = new SftpBrowser(this);
        typeof(SftpBrowser)
            .GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Browser, _client);
    }

    public SftpBrowser Browser { get; }

    /// <summary>The exec commands sent, which is where a recursive delete would show.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>Paths the server refuses to remove.</summary>
    public HashSet<string> Refused { get; } = new(StringComparer.Ordinal);

    /// <summary>Fails a removal with what this returns for its path, or lets it run on null.</summary>
    public Func<string, Exception?>? RemovalFailure { get; set; }

    /// <summary>What the server resolves a link path to when asked for its canonical form.</summary>
    public Dictionary<string, string> LinkTargets { get; } = new(StringComparer.Ordinal);

    /// <summary>Hook run after an entry has been removed.</summary>
    public Action<string>? Removed { get; set; }

    public void AddDirectory(string path) => _nodes[path] = new Node(DirectoryMode, 0, DateTime.UnixEpoch);

    public void AddFile(string path, long size = 0, DateTime? modified = null)
        => _nodes[path] = new Node(FileMode, size, modified ?? DateTime.UnixEpoch);

    public void AddLink(string path) => _nodes[path] = new Node(LinkMode, 0, DateTime.UnixEpoch);

    public bool Exists(string path) => _nodes.ContainsKey(path);

    public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
    {
        Commands.Add(command);
        return Task.FromResult(new SftpExecResult(0, string.Empty));
    }

    public void Dispose()
    {
        Browser.Dispose();
        _client.Dispose();
    }

    private object? Answer(string name, object?[]? args)
    {
        switch (name)
        {
            case "get_IsOpen":
                return true;
            case "GetCanonicalPath":
                return LinkTargets.GetValueOrDefault((string)args![0]!, (string)args[0]!);
            case "RequestLStat":
                return _nodes.TryGetValue((string)args![0]!, out Node? found)
                    ? Attributes(found)
                    : throw new SftpPathNotFoundException("missing");
            case "RequestOpenDir":
                _openFolders[++_nextHandle] = ((string)args![0]!).TrimEnd('/');
                return BitConverter.GetBytes(_nextHandle);
            case "RequestReadDir":
                int handle = BitConverter.ToInt32((byte[])args![0]!);
                return _listed.Add(handle) ? Children(_openFolders[handle]) : null;
            case "RequestRemove":
                Remove((string)args![0]!);
                return null;
            case "RequestRmDir":
                string folder = (string)args![0]!;
                if (Children(folder).Length > 0)
                {
                    throw new SshException("Failure");
                }

                Remove(folder);
                return null;
            default:
                return null;
        }
    }

    private void Remove(string path)
    {
        if (Refused.Contains(path))
        {
            throw new SftpPermissionDeniedException("denied");
        }

        if (RemovalFailure?.Invoke(path) is { } failure)
        {
            throw failure;
        }

        _nodes.Remove(path);
        Removed?.Invoke(path);
    }

    private KeyValuePair<string, SftpFileAttributes>[] Children(string folder)
        => _nodes
            .Where(node => node.Key.StartsWith(folder + "/", StringComparison.Ordinal)
                && node.Key.LastIndexOf('/') == folder.Length)
            .Select(node => new KeyValuePair<string, SftpFileAttributes>(
                node.Key[(folder.Length + 1)..],
                Attributes(node.Value)))
            .ToArray();

    private static SftpFileAttributes Attributes(Node node)
    {
        ConstructorInfo constructor = typeof(SftpFileAttributes)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(candidate => candidate.GetParameters().Length == 7);
        return (SftpFileAttributes)constructor.Invoke(
            [node.Modified, node.Modified, node.Size, 0, 0, node.Mode, null]);
    }

    private static Type Internal(Assembly library, string name)
        => library.GetType(name, throwOnError: true)!;

    private static object Proxy(Type interfaceType, Func<string, object?[]?, object?> answer)
    {
        object proxy = DispatchProxy.Create(interfaceType, typeof(ScriptedProxy));
        ((ScriptedProxy)proxy).Answer = answer;
        return proxy;
    }

    private sealed record Node(uint Mode, long Size, DateTime Modified);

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
