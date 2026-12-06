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
using System.Runtime.CompilerServices;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The session's real SSH.NET adapter, built over a <see cref="ShellStream"/> that was never
/// connected, so a test can raise the library's own failure event on it and watch the adapter
/// forward it. The adapter is never read, written or disposed: it only relays the event.
/// </summary>
internal sealed class SshNetShellStreamProbe : ISshShellStreamSignals
{
    private const string AdapterTypeName = "SshNetShellStream";
    private const string FailureEventField = "ErrorOccurred";

    private readonly ShellStream _inner;
    private readonly ISshShellStreamSignals _adapter;

    public SshNetShellStreamProbe()
    {
        _inner = (ShellStream)RuntimeHelpers.GetUninitializedObject(typeof(ShellStream));
        Type? adapterType = typeof(SshShellSession).GetNestedType(AdapterTypeName, BindingFlags.NonPublic);
        Assert.NotNull(adapterType);
        _adapter = Assert.IsAssignableFrom<ISshShellStreamSignals>(Activator.CreateInstance(adapterType!, _inner));
    }

    public event Action<Exception>? TransportFailed
    {
        add => _adapter.TransportFailed += value;
        remove => _adapter.TransportFailed -= value;
    }

    /// <summary>Raises the library's failure event on the wrapped stream, as its listener thread does.</summary>
    public void RaiseLibraryFailure(Exception failure)
    {
        FieldInfo? field = typeof(ShellStream).GetField(FailureEventField, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        EventHandler<ExceptionEventArgs>? handlers = (EventHandler<ExceptionEventArgs>?)field!.GetValue(_inner);
        handlers?.Invoke(_inner, new ExceptionEventArgs(failure));
    }
}
