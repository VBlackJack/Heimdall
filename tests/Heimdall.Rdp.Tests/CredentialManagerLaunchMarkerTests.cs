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

using Heimdall.Rdp;

namespace Heimdall.Rdp.Tests;

/// <summary>
/// Pins the ownership marker's live-launch semantics: a Heimdall entry that a launch still
/// in flight depends on must not be reclaimed by the next launch to the same host.
/// </summary>
public sealed class CredentialManagerLaunchMarkerTests
{
    private const int OwningProcessId = 4242;

    private static readonly DateTime WriteInstant =
        new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WriteDomainCredential_TwoLaunchesToTheSameHostWithTwoAccounts_RefusesTheSecond()
    {
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);

        bool first = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "admin",
            "pw-a",
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(OwningProcessId, WriteInstant),
            store.Probe,
            store.Write,
            OwningProcessId,
            WriteInstant,
            out DomainCredentialWriteOutcome firstOutcome,
            out _);
        bool second = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "svc",
            "pw-b",
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
                OwningProcessId,
                WriteInstant.AddSeconds(3)),
            store.Probe,
            store.Write,
            OwningProcessId,
            WriteInstant.AddSeconds(3),
            out DomainCredentialWriteOutcome secondOutcome,
            out string? error);

        Assert.True(first);
        Assert.Equal(DomainCredentialWriteOutcome.Written, firstOutcome);
        Assert.True(second);
        Assert.Null(error);
        Assert.Equal(DomainCredentialWriteOutcome.LaunchInFlightForAnotherAccount, secondOutcome);
        Assert.Equal("admin", store.UserName);
        Assert.Equal("pw-a", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_EntryOwnedByALiveLaunchForTheSameAccount_KeepsItAndLaunches()
    {
        string firstMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Assert.Equal(
            DomainCredentialWriteOutcome.Written,
            Stage(store, "admin", "pw-a", firstMarker, WriteInstant));

        bool result = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "ADMIN",
            "pw-a",
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
                OwningProcessId,
                WriteInstant.AddSeconds(3)),
            store.Probe,
            store.Write,
            OwningProcessId,
            WriteInstant.AddSeconds(3),
            out DomainCredentialWriteOutcome outcome,
            out string? error);

        Assert.True(result);
        Assert.Equal(DomainCredentialWriteOutcome.ExistingEntryKept, outcome);
        Assert.Null(error);
        Assert.Equal(firstMarker, store.Comment);
        Assert.Equal("admin", store.UserName);
        Assert.Equal("pw-a", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_SameAccountWithAnotherPassword_IsRefused()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Stage(store, "admin", "pw-a", firstMarker, WriteInstant);

        DomainCredentialWriteOutcome outcome = Stage(
            store,
            "admin",
            "pw-b",
            MarkerAt(WriteInstant.AddSeconds(3)),
            WriteInstant.AddSeconds(3));

        Assert.Equal(DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword, outcome);
        Assert.Equal(firstMarker, store.Comment);
        Assert.Equal("admin", store.UserName);
        Assert.Equal("pw-a", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_LiveEntryWithoutARecordedSecret_IsRefused()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(firstMarker, "admin", "pw-a");

        DomainCredentialWriteOutcome outcome = Stage(
            store,
            "admin",
            "pw-a",
            MarkerAt(WriteInstant.AddSeconds(3)),
            WriteInstant.AddSeconds(3));

        Assert.Equal(DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword, outcome);
        Assert.Equal(firstMarker, store.Comment);
        Assert.Equal("pw-a", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_FailedWrite_DoesNotRecordTheSecret()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);

        Assert.False(CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "admin",
            "pw-a",
            firstMarker,
            store.Probe,
            (string _, string _, string _, uint _, uint _, string? _, out string? error) =>
            {
                error = "write failed";
                return false;
            },
            OwningProcessId,
            WriteInstant,
            out _,
            out _));

        Assert.Equal(
            DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Fact]
    public void DeleteCredential_DeletedEntry_ForgetsTheRecordedSecret()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Stage(store, "admin", "pw-a", firstMarker, WriteInstant);

        Assert.True(Delete(store, firstMarker, new(true, 0)));

        Assert.Equal(
            DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Heimdall:RDP:someone-else")]
    public void DeleteCredential_EntryMissingOrReplaced_ForgetsTheRecordedSecret(string? currentComment)
    {
        string firstMarker = MarkerAt(WriteInstant);
        Stage(new FakeCredentialStore(null, null, null), "admin", "pw-a", firstMarker, WriteInstant);

        Assert.True(Delete(
            new FakeCredentialStore(currentComment, "admin", "pw-a"),
            firstMarker,
            new(true, 0)));

        Assert.Equal(
            DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Fact]
    public void DeleteCredential_FailedDeletion_KeepsTheRecordedSecret()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Stage(store, "admin", "pw-a", firstMarker, WriteInstant);

        Assert.False(Delete(store, firstMarker, new(false, 5)));

        Assert.Equal(
            DomainCredentialWriteOutcome.ExistingEntryKept,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Fact]
    public void SweepStaleOwnedCredentials_DeletedEntry_ForgetsTheRecordedSecret()
    {
        string firstMarker = MarkerAt(WriteInstant);
        Stage(new FakeCredentialStore(null, null, null), "admin", "pw-a", firstMarker, WriteInstant);

        int deleted = CredentialManagerHelper.SweepStaleOwnedCredentials(
            WriteInstant + CredentialManagerHelper.LiveLaunchMarkerWindow + TimeSpan.FromSeconds(1),
            (string _, out IReadOnlyList<CredentialManagerHelper.StoredCredentialSummary> credentials, out int errorCode) =>
            {
                credentials =
                [
                    new("TERMSRV/srv01", CredentialManagerHelper.CredTypeDomainPassword, firstMarker),
                ];
                errorCode = 0;
                return true;
            },
            (_, _) => new CredentialManagerHelper.CredentialDeleteResult(true, 0),
            warn: null,
            probeCredential: (_, _) => new(true, true, true, null));

        Assert.Equal(1, deleted);
        Assert.Equal(
            DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Fact]
    public void WriteDomainCredential_ReplacedEntry_ForgetsTheRecordedSecret()
    {
        string firstMarker = MarkerAt(WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Stage(store, "admin", "pw-a", firstMarker, WriteInstant);
        DateTime later = WriteInstant +
            CredentialManagerHelper.LiveLaunchMarkerWindow +
            TimeSpan.FromSeconds(1);

        Assert.Equal(
            DomainCredentialWriteOutcome.Written,
            Stage(store, "admin", "pw-b", MarkerAt(later), later));

        Assert.Equal(
            DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword,
            StageAgainstLiveEntry(firstMarker, "pw-a"));
    }

    [Fact]
    public void WriteDomainCredential_AfterTheFirstEntryIsDeleted_WritesTheOtherPassword()
    {
        string firstMarker = MarkerAt(WriteInstant);
        string secondMarker = MarkerAt(WriteInstant.AddSeconds(3));
        FakeCredentialStore store = new FakeCredentialStore(null, null, null);
        Stage(store, "admin", "pw-a", firstMarker, WriteInstant);
        Assert.True(Delete(store, firstMarker, new(true, 0)));

        DomainCredentialWriteOutcome outcome = Stage(
            store,
            "admin",
            "pw-b",
            secondMarker,
            WriteInstant.AddSeconds(3));

        Assert.Equal(DomainCredentialWriteOutcome.Written, outcome);
        Assert.Equal(secondMarker, store.Comment);
        Assert.Equal("pw-b", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_EntryOwnedByALiveLaunchWithAnUnreadableAccount_IsRefused()
    {
        string firstMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(firstMarker, null, "pw-a");

        bool result = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "admin",
            "pw-b",
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
                OwningProcessId,
                WriteInstant.AddSeconds(3)),
            store.Probe,
            store.Write,
            OwningProcessId,
            WriteInstant.AddSeconds(3),
            out DomainCredentialWriteOutcome outcome,
            out _);

        Assert.True(result);
        Assert.Equal(DomainCredentialWriteOutcome.LaunchInFlightForAnotherAccount, outcome);
        Assert.Equal(firstMarker, store.Comment);
        Assert.Equal("pw-a", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_EntryOlderThanTheLiveWindow_IsReclaimed()
    {
        string staleMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(staleMarker, "admin", "pw-a");
        DateTime now = WriteInstant +
            CredentialManagerHelper.LiveLaunchMarkerWindow +
            TimeSpan.FromSeconds(1);
        string currentMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            now);

        bool result = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "svc",
            "pw-b",
            currentMarker,
            store.Probe,
            store.Write,
            OwningProcessId,
            now,
            out DomainCredentialWriteOutcome outcome,
            out string? error);

        Assert.True(result);
        Assert.Equal(DomainCredentialWriteOutcome.Written, outcome);
        Assert.Null(error);
        Assert.Equal(currentMarker, store.Comment);
        Assert.Equal("svc", store.UserName);
        Assert.Equal("pw-b", store.Secret);
    }

    [Fact]
    public void WriteDomainCredential_EntryFromAnotherProcess_IsReclaimed()
    {
        string otherProcessMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId + 1,
            WriteInstant);
        FakeCredentialStore store = new FakeCredentialStore(otherProcessMarker, "admin", "pw-a");
        string currentMarker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant.AddSeconds(3));

        bool result = CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            "svc",
            "pw-b",
            currentMarker,
            store.Probe,
            store.Write,
            OwningProcessId,
            WriteInstant.AddSeconds(3),
            out DomainCredentialWriteOutcome outcome,
            out string? error);

        Assert.True(result);
        Assert.Equal(DomainCredentialWriteOutcome.Written, outcome);
        Assert.Equal(currentMarker, store.Comment);
        Assert.Equal("svc", store.UserName);
    }

    [Fact]
    public void CreateDomainCredentialOwnershipMarker_CarriesTheProcessAndTheWriteInstant()
    {
        string marker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant);

        Assert.StartsWith(CredentialManagerHelper.DomainCredentialOwnershipPrefix, marker);
        Assert.True(
            CredentialManagerHelper.IsLiveLaunchMarker(
                marker,
                OwningProcessId,
                WriteInstant.AddSeconds(1)));
        Assert.NotEqual(
            marker,
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
                OwningProcessId,
                WriteInstant));
    }

    [Theory]
    [InlineData("Heimdall:RDP:deadbeef")]
    [InlineData("Heimdall:RDP:")]
    [InlineData("Heimdall:RDP:notanumber:0:x")]
    [InlineData("Heimdall:RDP:4242:notaninstant:x")]
    [InlineData("Heimdall:RDP:4242:-1:x")]
    [InlineData("SomeoneElse:4242:0:x")]
    [InlineData(null)]
    public void IsLiveLaunchMarker_UnparsableOrForeignMarkers_AreReclaimable(string? marker)
    {
        Assert.False(
            CredentialManagerHelper.IsLiveLaunchMarker(marker, OwningProcessId, WriteInstant));
    }

    [Fact]
    public void IsLiveLaunchMarker_MarkerWrittenInTheFuture_IsReclaimable()
    {
        string marker = CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(
            OwningProcessId,
            WriteInstant.AddMinutes(5));

        Assert.False(
            CredentialManagerHelper.IsLiveLaunchMarker(marker, OwningProcessId, WriteInstant));
    }

    private static string MarkerAt(DateTime instant)
        => CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(OwningProcessId, instant);

    private static DomainCredentialWriteOutcome Stage(
        FakeCredentialStore store,
        string userName,
        string password,
        string marker,
        DateTime now)
    {
        Assert.True(CredentialManagerHelper.WriteDomainCredential(
            "TERMSRV/srv01",
            userName,
            password,
            marker,
            store.Probe,
            store.Write,
            OwningProcessId,
            now,
            out DomainCredentialWriteOutcome outcome,
            out _));
        return outcome;
    }

    /// <summary>Stages a second launch while an entry carrying the given marker is shown as live.</summary>
    private static DomainCredentialWriteOutcome StageAgainstLiveEntry(string liveMarker, string password)
        => Stage(
            new FakeCredentialStore(liveMarker, "admin", password),
            "admin",
            password,
            MarkerAt(WriteInstant.AddSeconds(3)),
            WriteInstant.AddSeconds(3));

    private static bool Delete(
        FakeCredentialStore store,
        string marker,
        CredentialManagerHelper.CredentialDeleteResult result)
        => CredentialManagerHelper.DeleteCredential(
            "TERMSRV/srv01",
            marker,
            store.Probe,
            (_, _) =>
            {
                if (result.Success)
                {
                    store.Remove();
                }

                return result;
            },
            out _,
            out _);

    /// <summary>
    /// Minimal stand-in for one Credential Manager target: it answers the probe with the
    /// comment it currently holds, and a write replaces all three stored fields.
    /// </summary>
    private sealed class FakeCredentialStore(string? comment, string? userName, string? secret)
    {
        public string? Comment { get; private set; } = comment;

        public string? UserName { get; private set; } = userName;

        public string? Secret { get; private set; } = secret;

        public void Remove()
        {
            Comment = null;
            UserName = null;
            Secret = null;
        }

        public CredentialManagerHelper.CredentialProbeResult Probe(string target, string marker)
        {
            if (Comment is null)
            {
                return new CredentialManagerHelper.CredentialProbeResult(true, false, false, null);
            }

            return new CredentialManagerHelper.CredentialProbeResult(
                true,
                true,
                Comment.StartsWith(marker, StringComparison.Ordinal),
                null,
                Comment,
                UserName);
        }

        public bool Write(
            string target,
            string userName,
            string secret,
            uint credentialType,
            uint credentialPersist,
            string? comment,
            out string? error)
        {
            UserName = userName;
            Secret = secret;
            Comment = comment;
            error = null;
            return true;
        }
    }
}
