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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A server with <c>MaxSessions 1</c> refuses the channel of a command on the shared client. The
/// real <see cref="SshClient"/> and command run here; only the session below them is scripted.
/// </summary>
public sealed class SharedSshExecRefusedChannelTests
{
    private const string Command = "true";

    [Fact]
    public async Task ARefusedChannel_FallsBackToADedicatedConnection()
    {
        using var server = new ScriptedSession(new SshException("Failed to open a channel after 1 attempts."));
        var fallback = new RecordingRunner();
        var runner = new SharedSshClientExecCommandRunner(() => server.Client, fallback);

        SftpExecResult result = await runner.ExecuteAsync(Command, CancellationToken.None);

        Assert.Equal(0, result.ExitStatus);
        Assert.Equal([Command], fallback.Commands);
    }

    [Fact]
    public async Task AFallbackThatLosesItsConnection_DoesNotRunTheCommandAgain()
    {
        using var server = new ScriptedSession(new SshException("Failed to open a channel after 1 attempts."));
        var lost = new SshConnectionException("lost");
        var fallback = new RecordingRunner { Failure = lost };
        var runner = new SharedSshClientExecCommandRunner(() => server.Client, fallback);

        SshConnectionException thrown = await Assert.ThrowsAsync<SshConnectionException>(
            () => runner.ExecuteAsync(Command, CancellationToken.None));

        Assert.Same(lost, thrown);
        Assert.Equal([Command], fallback.Commands);
    }

    [Fact]
    public async Task AFailureOfAMoreSpecificKind_IsNotRunAgain()
    {
        using var server = new ScriptedSession(new SshAuthenticationException("refused"));
        var fallback = new RecordingRunner();
        var runner = new SharedSshClientExecCommandRunner(() => server.Client, fallback);

        await Assert.ThrowsAsync<SshAuthenticationException>(
            () => runner.ExecuteAsync(Command, CancellationToken.None));

        Assert.Empty(fallback.Commands);
    }

    [Fact]
    public async Task AFailureThatDroppedTheSharedClient_IsNotRunAgain()
    {
        using var server = new ScriptedSession(new SshException("broken")) { DisconnectsOnOpen = true };
        var fallback = new RecordingRunner();
        var runner = new SharedSshClientExecCommandRunner(() => server.Client, fallback);

        await Assert.ThrowsAsync<SshException>(() => runner.ExecuteAsync(Command, CancellationToken.None));

        Assert.Empty(fallback.Commands);
    }

    private sealed class RecordingRunner : ISftpExecCommandRunner
    {
        public List<string> Commands { get; } = [];

        public Exception? Failure { get; init; }

        public Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
        {
            Commands.Add(command);
            if (Failure is not null)
            {
                return Task.FromException<SftpExecResult>(Failure);
            }

            return Task.FromResult(new SftpExecResult(0, string.Empty));
        }
    }

    /// <summary>A connected client whose session refuses to open a channel with the given failure.</summary>
    private sealed class ScriptedSession : IDisposable
    {
        private readonly Exception _openFailure;
        private bool _connected = true;

        public ScriptedSession(Exception openFailure)
        {
            _openFailure = openFailure;
            Assembly library = typeof(SshClient).Assembly;
            Type factoryType = Internal(library, "Renci.SshNet.IServiceFactory");
            object channel = Proxy(Internal(library, "Renci.SshNet.Channels.IChannelSession"), (name, _) =>
                name == "Open" ? Fail() : null);
            object session = Proxy(Internal(library, "Renci.SshNet.ISession"), (name, _) => name switch
            {
                "get_IsConnected" => _connected,
                "CreateChannelSession" => channel,
                _ => null,
            });
            object factory = Proxy(factoryType, (name, _) => name == "CreateSession" ? session : null);

            ConstructorInfo constructor = typeof(SshClient).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(ConnectionInfo), typeof(bool), factoryType])!;
            var info = new ConnectionInfo("host.invalid", "user", new PasswordAuthenticationMethod("user", "unused"));
            Client = (SshClient)constructor.Invoke([info, false, factory]);
            Client.Connect();
        }

        public SshClient Client { get; }

        public bool DisconnectsOnOpen { get; init; }

        public void Dispose() => Client.Dispose();

        private object Fail()
        {
            _connected = !DisconnectsOnOpen;
            throw _openFailure;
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
