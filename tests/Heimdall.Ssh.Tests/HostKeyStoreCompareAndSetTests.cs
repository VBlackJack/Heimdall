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

using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

public class HostKeyStoreCompareAndSetTests
{
    private const string Host = "host.example.com";
    private const int Port = 22;
    private const string Ed25519 = "ssh-ed25519";

    private static HostKeyEntry Entry(string fingerprint)
    {
        var now = DateTimeOffset.UtcNow;
        return new HostKeyEntry(fingerprint, now, now, Ed25519, HostKeySource.UserConfirmed);
    }

    [Fact]
    public void TryRefreshAdditionalEntry_WhileTheEntryIsUnchanged_ReplacesItAndRaisesTrusted()
    {
        var store = new HostKeyStore();
        store.TrustAdditionalAlgorithm(Host, Port, "SHA256:old", Ed25519, HostKeySource.UserConfirmed);
        var current = store.GetAdditionalEntry(Host, Port, Ed25519)!;
        var raised = new List<string>();
        store.AdditionalKeyTrusted += (key, _) => raised.Add(key);

        var swapped = store.TryRefreshAdditionalEntry(
            Host, Port, Ed25519, current, current with { LastSeen = current.LastSeen.AddMinutes(1) });

        Assert.True(swapped);
        Assert.Equal(current.LastSeen.AddMinutes(1), store.GetAdditionalEntry(Host, Port, Ed25519)!.LastSeen);
        Assert.Equal([$"{Host}:{Port}|{Ed25519}"], raised);
    }

    [Fact]
    public void TryRefreshAdditionalEntry_AfterTheEntryWasRemoved_WritesNothingBack()
    {
        var store = new HostKeyStore();
        store.TrustAdditionalAlgorithm(Host, Port, "SHA256:old", Ed25519, HostKeySource.UserConfirmed);
        var stale = store.GetAdditionalEntry(Host, Port, Ed25519)!;
        store.RemoveAdditionalAlgorithms($"{Host}:{Port}");
        var raised = new List<string>();
        store.AdditionalKeyTrusted += (key, _) => raised.Add(key);

        var swapped = store.TryRefreshAdditionalEntry(
            Host, Port, Ed25519, stale, stale with { LastSeen = stale.LastSeen.AddMinutes(1) });

        Assert.False(swapped);
        Assert.Null(store.GetAdditionalEntry(Host, Port, Ed25519));
        Assert.Empty(raised);
    }

    [Fact]
    public void TryRefreshAdditionalEntry_AfterTheEntryWasReplaced_KeepsTheNewerEntry()
    {
        var store = new HostKeyStore();
        store.TrustAdditionalAlgorithm(Host, Port, "SHA256:old", Ed25519, HostKeySource.UserConfirmed);
        var stale = store.GetAdditionalEntry(Host, Port, Ed25519)!;
        store.TrustAdditionalAlgorithm(Host, Port, "SHA256:newer", Ed25519, HostKeySource.UserConfirmed);

        var swapped = store.TryRefreshAdditionalEntry(
            Host, Port, Ed25519, stale, stale with { LastSeen = stale.LastSeen.AddMinutes(1) });

        Assert.False(swapped);
        Assert.Equal("SHA256:newer", store.GetAdditionalEntry(Host, Port, Ed25519)!.Fingerprint);
    }

    [Fact]
    public void TryRefreshEntry_WhileTheEntryIsUnchanged_ReplacesItAndRaisesTheEvent()
    {
        var store = new HostKeyStore();
        var current = Entry("SHA256:old");
        store.TrustEntry(Host, Port, current);
        var events = new List<string>();
        store.HostKeyEvent += (key, _, _) => events.Add(key);

        var swapped = store.TryRefreshEntry(
            $"{Host}:{Port}", current, current with { LastSeen = current.LastSeen.AddMinutes(1) }, raiseEvent: true);

        Assert.True(swapped);
        Assert.Equal(current.LastSeen.AddMinutes(1), store.GetEntry(Host, Port)!.LastSeen);
        Assert.Equal([$"{Host}:{Port}"], events);
    }

    [Fact]
    public void TryRefreshEntry_AfterAnotherKeyWasAccepted_DoesNotOverwriteIt()
    {
        var store = new HostKeyStore();
        var stale = Entry("SHA256:old");
        store.TrustEntry(Host, Port, stale);
        store.TrustEntry(Host, Port, Entry("SHA256:accepted"));

        var swapped = store.TryRefreshEntry(
            $"{Host}:{Port}", stale, stale with { LastSeen = stale.LastSeen.AddMinutes(1) }, raiseEvent: true);

        Assert.False(swapped);
        Assert.Equal("SHA256:accepted", store.GetFingerprint(Host, Port));
    }

    [Fact]
    public void TryRefreshEntry_AfterTheEntryWasRemoved_WritesNothingBack()
    {
        var store = new HostKeyStore();
        var stale = Entry("SHA256:old");
        store.TrustEntry(Host, Port, stale);
        store.Remove(Host, Port);

        var swapped = store.TryRefreshEntry(
            $"{Host}:{Port}", stale, stale with { LastSeen = stale.LastSeen.AddMinutes(1) }, raiseEvent: true);

        Assert.False(swapped);
        Assert.Null(store.GetEntry(Host, Port));
    }
}
