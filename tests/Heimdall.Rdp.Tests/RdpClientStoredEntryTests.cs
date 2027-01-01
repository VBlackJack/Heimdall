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
/// Pins which stored entry the client is taken to find: the names, their order, and whose entry
/// each one is. No test here reads the real Windows store.
/// </summary>
public sealed class RdpClientStoredEntryTests
{
    private const string Host = "srv01";
    private const uint Generic = 1;
    private const uint DomainPassword = 2;
    private const uint DomainExtended = 6;
    private const string ServiceTarget = "TERMSRV/srv01";
    private const string ExtendedTarget = "{28bfc32f-10f6-4738-98d1-1ac061df716a}:target=srv01";

    private static readonly DateTime OldInstant = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FindEntryForRdpClient_NothingStored_ReportsNone()
    {
        FakeStore store = new FakeStore();

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.None, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_NothingStored_LooksUpTheExactNamesInTheClientOrder()
    {
        FakeStore store = new FakeStore();

        store.Find();

        Assert.Equal(
            [
                (ServiceTarget, Generic),
                (ExtendedTarget, DomainExtended),
                (ServiceTarget, DomainPassword),
                (Host, Generic),
                (Host, DomainPassword)
            ],
            store.Lookups);
    }

    [Theory]
    [InlineData(ServiceTarget, Generic)]
    [InlineData(ExtendedTarget, DomainExtended)]
    [InlineData(ServiceTarget, DomainPassword)]
    [InlineData(Host, Generic)]
    [InlineData(Host, DomainPassword)]
    public void FindEntryForRdpClient_OneEntrySavedByTheUser_IsFoundUnderEachName(string target, uint type)
    {
        FakeStore store = new FakeStore();
        store.Add(target, type, comment: null);

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.SavedOutsideHeimdall, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_GenericUserEntryBesideAStagedOne_ReportsSavedOutsideHeimdall()
    {
        FakeStore store = new FakeStore();
        store.Add(ServiceTarget, Generic, "saved by hand");
        store.Add(ServiceTarget, DomainPassword, CredentialManagerHelper.CreateDomainCredentialOwnershipMarker());

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.SavedOutsideHeimdall, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_StagedEntryBesideABareHostEntry_ReportsStagedByHeimdall()
    {
        FakeStore store = new FakeStore();
        store.Add(ServiceTarget, DomainPassword, CredentialManagerHelper.CreateDomainCredentialOwnershipMarker());
        store.Add(Host, Generic, comment: null);

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.StagedByHeimdall, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_StagedEntryWithAnOldMarker_StillReportsStagedByHeimdall()
    {
        FakeStore store = new FakeStore();
        store.Add(
            ServiceTarget,
            DomainPassword,
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(Environment.ProcessId, OldInstant));

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.StagedByHeimdall, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_StagedEntryOfAnotherProcess_StillReportsStagedByHeimdall()
    {
        FakeStore store = new FakeStore();
        store.Add(
            ServiceTarget,
            DomainPassword,
            CredentialManagerHelper.CreateDomainCredentialOwnershipMarker(Environment.ProcessId + 1, DateTime.UtcNow));

        RdpClientStoredEntry entry = store.Find();

        Assert.Equal(RdpClientStoredEntry.StagedByHeimdall, entry);
    }

    [Fact]
    public void FindEntryForRdpClient_CompleteOwnershipMarker_ReportsStagedByHeimdall()
    {
        FakeStore store = new FakeStore();
        store.Add(ServiceTarget, DomainPassword, CredentialManagerHelper.CreateDomainCredentialOwnershipMarker());

        Assert.Equal(RdpClientStoredEntry.StagedByHeimdall, store.Find());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("saved by hand")]
    [InlineData("about Heimdall:RDP:")]
    public void FindEntryForRdpClient_AnyOtherComment_ReportsSavedOutsideHeimdall(string? comment)
    {
        FakeStore store = new FakeStore();
        store.Add(ServiceTarget, DomainPassword, comment);

        Assert.Equal(RdpClientStoredEntry.SavedOutsideHeimdall, store.Find());
    }

    [Theory]
    [InlineData(ServiceTarget, Generic)]
    [InlineData(ExtendedTarget, DomainExtended)]
    [InlineData(Host, Generic)]
    public void FindEntryForRdpClient_AnotherNameCannotBeRead_GoesOn(string target, uint type)
    {
        FakeStore store = new FakeStore();
        store.Fail(target, type);
        store.Add(Host, DomainPassword, comment: null);

        Assert.Equal(RdpClientStoredEntry.SavedOutsideHeimdall, store.Find());
    }

    [Theory]
    [InlineData(Host, Generic)]
    [InlineData(Host, DomainPassword)]
    public void FindEntryForRdpClient_StagedNameCannotBeRead_TrustsNothingAfterIt(string target, uint type)
    {
        FakeStore store = new FakeStore();
        store.Fail(ServiceTarget, DomainPassword);
        store.Add(target, type, comment: null);

        Assert.Equal(RdpClientStoredEntry.None, store.Find());
    }

    [Theory]
    [InlineData(ServiceTarget, Generic)]
    [InlineData(ExtendedTarget, DomainExtended)]
    public void FindEntryForRdpClient_StagedNameCannotBeRead_StillReportsAnEntryBeforeIt(string target, uint type)
    {
        FakeStore store = new FakeStore();
        store.Fail(ServiceTarget, DomainPassword);
        store.Add(target, type, comment: null);

        Assert.Equal(RdpClientStoredEntry.SavedOutsideHeimdall, store.Find());
    }

    [Fact]
    public void FindEntryForRdpClient_AnEntryIsRead_FreesIt()
    {
        FakeStore store = new FakeStore();
        store.Add(Host, DomainPassword, comment: null);

        store.Find();

        Assert.Equal([(Host, DomainPassword)], store.Freed);
    }

    /// <summary>
    /// Stands for the Windows store behind the native read, free and comment seams, so the
    /// helper's own probe decides what each entry is.
    /// </summary>
    private sealed class FakeStore
    {
        private const int ErrorNoSuchLogonSession = 1312;

        private readonly Dictionary<(string, uint), string?> _entries = [];
        private readonly HashSet<(string, uint)> _failures = [];

        public List<(string, uint)> Lookups { get; } = [];

        public List<(string, uint)> Freed { get; } = [];

        public void Add(string target, uint type, string? comment) => _entries[(target, type)] = comment;

        public void Fail(string target, uint type) => _failures.Add((target, type));

        public RdpClientStoredEntry Find()
            => CredentialManagerHelper.FindEntryForRdpClient(Host, Read, Free, ReadComment);

        // A pointer is the one-based position of its lookup: never zero, and it says which entry.
        private bool Read(string target, uint type, out IntPtr credentialPointer, out int errorCode)
        {
            Lookups.Add((target, type));
            bool found = !_failures.Contains((target, type)) && _entries.ContainsKey((target, type));
            credentialPointer = found ? new IntPtr(Lookups.Count) : IntPtr.Zero;
            errorCode = found ? 0
                : _failures.Contains((target, type)) ? ErrorNoSuchLogonSession
                : CredentialManagerHelper.ErrorNotFound;
            return found;
        }

        private void Free(IntPtr credentialPointer) => Freed.Add(Lookups[(int)credentialPointer - 1]);

        private string? ReadComment(IntPtr credentialPointer) => _entries[Lookups[(int)credentialPointer - 1]];
    }
}
