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

using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The real adapter between SSH.NET's shell stream and the session forwards the library's failure
/// event: the one place the dropped-transport fix reads the library, which nothing else covers
/// without a live server.
/// </summary>
public sealed class SshShellStreamAdapterSignalTests
{
    [Fact]
    public void ALibraryFailure_ReachesASubscriberWithTheSameException()
    {
        SshNetShellStreamProbe probe = new();
        List<Exception> received = [];
        probe.TransportFailed += received.Add;
        SshConnectionException failure = new("lost", DisconnectReason.ConnectionLost);

        probe.RaiseLibraryFailure(failure);

        Assert.Same(failure, Assert.Single(received));
    }

    [Fact]
    public void OnlyTheFirstFailureIsForwarded()
    {
        SshNetShellStreamProbe probe = new();
        List<Exception> received = [];
        probe.TransportFailed += received.Add;
        SshConnectionException first = new("first", DisconnectReason.ConnectionLost);

        probe.RaiseLibraryFailure(first);
        probe.RaiseLibraryFailure(new SshConnectionException("second", DisconnectReason.ConnectionLost));

        Assert.Same(first, Assert.Single(received));
    }

    [Fact]
    public void ASubscriberAddedAfterTheFailure_IsGivenItAtOnce()
    {
        SshNetShellStreamProbe probe = new();
        SshConnectionException failure = new("lost", DisconnectReason.ConnectionLost);
        probe.RaiseLibraryFailure(failure);
        List<Exception> received = [];

        probe.TransportFailed += received.Add;

        Assert.Same(failure, Assert.Single(received));
    }

    [Fact]
    public void ASubscriberThatThrows_NeverLetsTheExceptionReachTheLibraryThread()
    {
        SshNetShellStreamProbe probe = new();
        probe.TransportFailed += _ => throw new InvalidOperationException("subscriber failure");

        Exception? escaped = Record.Exception(
            () => probe.RaiseLibraryFailure(new SshConnectionException("lost", DisconnectReason.ConnectionLost)));

        Assert.Null(escaped);
    }
}
