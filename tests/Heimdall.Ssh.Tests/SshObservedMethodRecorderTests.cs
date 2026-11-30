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


using System.Text;
using Heimdall.Core.Security;
using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The wrappers that report to the connection's recorder mark themselves as run before the
/// library is asked to sign in, so a method that already ran is never counted as a fallback.
/// </summary>
public sealed class SshObservedMethodRecorderTests
{
    [Fact]
    public void ThePasswordMethod_IsMarkedAsRun_BeforeTheLibraryIsCalled()
    {
        SshAuthenticationRecorder recorder = new();
        var method = new SshConnectionFactory.ObservedPasswordAuthenticationMethod(
            "user", "secret", new KeyboardInteractiveObservation(), recorder);
        recorder.Track(method);
        Assert.True(recorder.HasUntriedMethod);

        Assert.ThrowsAny<Exception>(() => method.Authenticate(null!));

        Assert.False(recorder.HasUntriedMethod);
    }

    [Fact]
    public void TheKeyboardInteractiveMethod_IsMarkedAsRun_BeforeTheLibraryIsCalled()
    {
        SshAuthenticationRecorder recorder = new();
        var method = new SshConnectionFactory.ObservedKeyboardInteractiveAuthenticationMethod("user", recorder);
        recorder.Track(method);
        Assert.True(recorder.HasUntriedMethod);

        Assert.ThrowsAny<Exception>(() => method.Authenticate(null!));

        Assert.False(recorder.HasUntriedMethod);
    }

    [Fact]
    public void TheKeyFileMethod_IsMarkedAsRun_BeforeTheLibraryIsCalled()
    {
        var pair = SshKeyPairGenerator.Generate(
            SshKeyAlgorithm.Ed25519, comment: null, passphrase: null, format: SshPrivateKeyFormat.OpenSsh);
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(pair.PrivateKey));
        using PrivateKeyFile keyFile = new(stream);
        SshAuthenticationRecorder recorder = new();
        var method = new SshConnectionFactory.ObservedPrivateKeyAuthenticationMethod("user", keyFile, recorder);
        recorder.Track(method);
        Assert.True(recorder.HasUntriedMethod);

        Assert.ThrowsAny<Exception>(() => method.Authenticate(null!));

        Assert.False(recorder.HasUntriedMethod);
    }
}
