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

using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Heimdall.Core.Logging;
using Heimdall.Rdp;

namespace Heimdall.Rdp.Tests;

/// <summary>
/// Which broker prompt an external client's watcher may fill: one that names the host as a whole
/// name and whose direct owner is the watched client, or the named session surface.
/// </summary>
[Collection("CredentialAutofillLogging")]
public sealed class CredentialAutofillPromptOwnerTests : IDisposable
{
    private const int ClientProcessId = 5000;
    private const int OtherClientProcessId = 6000;
    private const int BrokerProcessId = 2001;
    private const string Host = "server01.corp.local";
    private const string HostTitle = "Windows Security - " + Host;

    private static readonly IntPtr ClientWindow = new(0xC100);
    private static readonly IntPtr ClientOtherWindow = new(0xC200);
    private static readonly IntPtr OtherClientWindow = new(0xD100);
    private static readonly IntPtr SurfaceA = new(0xA000);
    private static readonly IntPtr SurfaceB = new(0xB000);

    private readonly string _tempDir;

    public CredentialAutofillPromptOwnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Heimdall.Rdp.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        FileLogger.Initialize(_tempDir, flushIntervalMs: 60000);
        FileLogger.SetEnabled(true);
    }

    public void Dispose()
    {
        FileLogger.Flush();
        FileLogger.SetEnabled(true);
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void Select_HostNamedAndOwnedByTheClient_IsAccepted()
    {
        var result = Select(Host, [Prompt(0x1001, HostTitle, ClientWindow)]);

        Assert.Equal(new IntPtr(0x1001), result?.Handle);
    }

    [Fact]
    public void Select_OwnedByAnotherProcess_IsRefused()
    {
        var result = Select(Host, [Prompt(0x1001, HostTitle, OtherClientWindow)]);

        Assert.Null(result);
    }

    [Fact]
    public void Select_NoOwnerYet_IsRefusedThenAcceptedOnceTheOwnerIsSet()
    {
        var first = Select(Host, [Prompt(0x1001, HostTitle, IntPtr.Zero)]);
        var second = Select(Host, [Prompt(0x1001, HostTitle, ClientWindow)]);

        Assert.Null(first);
        Assert.Equal(new IntPtr(0x1001), second?.Handle);
    }

    [Fact]
    public void Select_ForeignPromptListedFirst_ChoosesTheOwnOne()
    {
        var result = Select(
            Host,
            [Prompt(0x1001, HostTitle, OtherClientWindow), Prompt(0x1002, HostTitle, ClientWindow)]);

        Assert.Equal(new IntPtr(0x1002), result?.Handle);
    }

    [Fact]
    public void Select_PromptNotNamingTheWholeHostListedFirst_ChoosesTheOwnOne()
    {
        var result = Select(
            "srv1",
            [
                Prompt(0x1001, "Enter credentials for srv10", ClientWindow),
                Prompt(0x1002, "Enter credentials for srv1", ClientWindow),
            ]);

        Assert.Equal(new IntPtr(0x1002), result?.Handle);
    }

    [Fact]
    public void Select_SurfaceNamed_AcceptsOnlyThatSurface()
    {
        var own = SelectForSurface(Prompt(0x1001, HostTitle, SurfaceA));
        var other = SelectForSurface(Prompt(0x1001, HostTitle, SurfaceB));
        var sameProcess = SelectForSurface(Prompt(0x1001, HostTitle, ClientWindow));
        var unowned = SelectForSurface(Prompt(0x1001, HostTitle, IntPtr.Zero));

        Assert.Equal(new IntPtr(0x1001), own?.Handle);
        Assert.Null(other);
        Assert.Null(sameProcess);
        Assert.Null(unowned);
    }

    [Theory]
    [InlineData("win", "Windows Security")]
    [InlineData("it", "Windows Security")]
    [InlineData("win", "S\u00e9curit\u00e9 Windows")]
    [InlineData("it", "S\u00e9curit\u00e9 Windows")]
    [InlineData("windows", "Windows Security")]
    [InlineData("security", "Windows Security")]
    [InlineData("srv1", "Enter credentials for srv10")]
    [InlineData("rds", "Enter credentials for rds-gw")]
    [InlineData("10.0.0.1", "Enter credentials for 10.0.0.10")]
    public void Select_HostOnlyPartOfAnotherWord_IsRefused(string host, string title)
    {
        var result = Select(host, [Prompt(0x1001, title, ClientWindow)]);

        Assert.Null(result);
    }

    [Fact]
    public void Select_OwnerProcessUnknown_IsRefused()
    {
        var result = CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor(Host),
            candidates: [Prompt(0x1001, HostTitle, ClientWindow)],
            scan: 1,
            targetHost: Host,
            isCredentialBroker: _ => true,
            resolveOwnerProcessId: _ => 0);

        Assert.Null(result);
        Assert.Equal("owner-unknown", Assert.Single(ReadDiagnostics().Reasons));
    }

    [Fact]
    public void Select_SurfaceNamedAndNoOwner_IsReportedAsOwnerUnknown()
    {
        var result = SelectForSurface(Prompt(0x1001, HostTitle, IntPtr.Zero));

        Assert.Null(result);
        Assert.Equal("owner-unknown", Assert.Single(ReadDiagnostics().Reasons));
    }

    // Created and never shown: a window of the test process is all the lookup needs.
    [Fact]
    public void GetOwnerProcessId_NamesTheProcessOfALiveWindowAndNoneForADeadOne()
    {
        var window = new System.Windows.Forms.NativeWindow();
        window.CreateHandle(new System.Windows.Forms.CreateParams());
        var handle = window.Handle;
        int live;
        try
        {
            live = CredentialAutofill.GetOwnerProcessId(handle);
        }
        finally
        {
            window.DestroyHandle();
        }

        Assert.Equal(Environment.ProcessId, live);
        Assert.Equal(0, CredentialAutofill.GetOwnerProcessId(handle));
    }

    // No resolver given: a handle that is no window has no readable process.
    [Fact]
    public void Select_DefaultResolverOnADeadHandle_IsRefused()
    {
        var result = CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor(Host),
            candidates: [Prompt(0x1001, HostTitle, new IntPtr(-7))],
            scan: 1,
            targetHost: Host,
            isCredentialBroker: _ => true);

        Assert.Null(result);
    }

    // With no surface, "owned by this process" would accept any other embedded session's prompt.
    [Fact]
    public void Select_NoSurfaceAndWatchedProcessIsTheCurrentOne_IsRefused()
    {
        var result = CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: Environment.ProcessId,
            hostHintPattern: PatternFor(Host),
            candidates: [Prompt(0x1001, HostTitle, ClientWindow)],
            scan: 1,
            targetHost: Host,
            isCredentialBroker: _ => true,
            resolveOwnerProcessId: _ => Environment.ProcessId);

        Assert.Null(result);
        Assert.Equal("no-session-surface", Assert.Single(ReadDiagnostics().Reasons));
    }

    [Fact]
    public void Select_OwnerLookupThrows_IsReportedAndNothingIsSelected()
    {
        var result = CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor(Host),
            candidates: [Prompt(0x1001, HostTitle, ClientWindow)],
            scan: 1,
            targetHost: Host,
            isCredentialBroker: _ => true,
            resolveOwnerProcessId: _ => throw new InvalidOperationException("lookup"));

        Assert.Null(result);
        Assert.Equal("broker-enumeration-failed", ReadDiagnostics().Outcome);
    }

    // A caller that hands over a pattern and no host keeps today's rule on the title.
    [Fact]
    public void Select_PatternWithoutTargetHost_AddsNoHostRule()
    {
        var result = CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor("srv1"),
            candidates: [Prompt(0x1001, "Enter credentials for srv10", ClientWindow)],
            scan: 1,
            isCredentialBroker: _ => true,
            resolveOwnerProcessId: ResolveOwner);

        Assert.Equal(new IntPtr(0x1001), result?.Handle);
    }

    [Theory]
    [InlineData("Enter credentials for " + Host, Host)]
    [InlineData(HostTitle, Host)]
    [InlineData("Credentials for SERVER01.Corp.Local.", Host)]
    [InlineData("Enter credentials for server01.", "server01")]
    [InlineData("Enter credentials for [::1]", "[::1]")]
    [InlineData("Enter credentials for [::1]:3389", "::1")]
    [InlineData("Enter credentials for fe80::1", "fe80::1")]
    [InlineData("Credentials for fe80::1: retry", "fe80::1")]
    [InlineData("Enter credentials for server01:3389", "server01")]
    [InlineData("Enter credentials for srv10 or srv1", "srv1")]
    // A host that merely contains a generic word keeps its name.
    [InlineData("Enter credentials for credentialsrv", "credentialsrv")]
    [InlineData("Windows Security - mstsc.corp.local", "mstsc.corp.local")]
    public void TitleNamesHost_WholeName_IsFound(string title, string host)
    {
        Assert.True(CredentialAutofill.TitleNamesHost(title, host));
    }

    [Theory]
    [InlineData("Windows Security", "win")]
    [InlineData("Windows Security", "it")]
    [InlineData("Windows Security", "sec")]
    [InlineData("Windows Security", "windows")]
    [InlineData("Windows Security", "security")]
    [InlineData("S\u00e9curit\u00e9 de Windows", "de")]
    [InlineData("S\u00e9curit\u00e9 Windows", "windows")]
    [InlineData("Enter credentials for srv10", "srv1")]
    [InlineData("Enter credentials for rds-gw", "rds")]
    [InlineData("Enter credentials for rds_gw", "rds")]
    [InlineData("Enter credentials for 10.0.0.10", "10.0.0.1")]
    [InlineData("Enter credentials for srv1.corp.local", "srv1")]
    [InlineData("Enter credentials for a.srv1", "srv1")]
    [InlineData("Enter credentials for fe80::1:2", "fe80::1")]
    [InlineData("Enter credentials for 2001::1", "::1")]
    // What is left of "credentials" once the generic stem is taken out is not a host.
    [InlineData("Enter credentials for x", "s")]
    [InlineData("Enter credentials for x", "credential")]
    [InlineData("Enter credentials for x", "credentials")]
    [InlineData("Introduzca sus credenciales", "credenciales")]
    [InlineData("Anmeldeinformationen eingeben", "anmeldeinformationen")]
    // An accented letter, precomposed or as a letter and its mark, continues the name.
    [InlineData("Enter credentials for srv1\u00e9", "srv1")]
    [InlineData("Enter credentials for cafe\u0301", "cafe")]
    [InlineData("Enter credentials for fe80::1:2", "1:2")]
    [InlineData("Enter credentials for x", "")]
    [InlineData("Enter credentials for x", "   ")]
    [InlineData("Enter credentials for x", null)]
    public void TitleNamesHost_PartOfAnotherWordOrGenericWord_IsNotFound(string title, string? host)
    {
        Assert.False(CredentialAutofill.TitleNamesHost(title, host));
    }

    [Theory]
    [InlineData("Enter credentials for srv10", 0xC100, "no-match", "host-name-not-whole")]
    [InlineData("Enter credentials for srv1", 0, "no-match-broker-owner", "owner-unknown")]
    [InlineData("Enter credentials for srv1", 0xD100, "no-match-broker-owner", "owned-by-another-process")]
    [InlineData("Enter credentials for srv1", 0xC100, "matched-broker-host-title", "host-title-match")]
    public void Select_Diagnostics_NameTheRuleThatDecided(string title, int owner, string outcome, string reason)
    {
        Select("srv1", [Prompt(0x1001, title, new IntPtr(owner))]);

        var diagnostics = ReadDiagnostics();
        Assert.Equal(outcome, diagnostics.Outcome);
        Assert.Equal(reason, Assert.Single(diagnostics.Reasons));
    }

    [Fact]
    public void Select_Diagnostics_OtherSurfaceHasItsOwnReason()
    {
        SelectForSurface(Prompt(0x1001, HostTitle, SurfaceB));

        var diagnostics = ReadDiagnostics();
        Assert.Equal("no-match-broker-owner", diagnostics.Outcome);
        Assert.Equal("not-owned-by-session-surface", Assert.Single(diagnostics.Reasons));
    }

    // The window title is logged as it always was; nothing else on any line may name the host.
    [Fact]
    public void Select_Refusals_AddNoHostToTheLog()
    {
        Select(Host, [Prompt(0x1001, HostTitle, OtherClientWindow)]);

        FileLogger.Flush();
        var titleField = "\"title\":" + JsonSerializer.Serialize(HostTitle);
        Assert.All(
            ReadLogLines(),
            line => Assert.DoesNotContain(
                Host,
                line.Replace(titleField, string.Empty, StringComparison.Ordinal),
                StringComparison.OrdinalIgnoreCase));
    }

    private static CredentialAutofill.WindowInfo Prompt(int handle, string title, IntPtr owner) =>
        new(new IntPtr(handle), title, "Credential Dialog Xaml Host", BrokerProcessId, "CredentialUIBroker", owner);

    private static Regex PatternFor(string host) => new(Regex.Escape(host), RegexOptions.IgnoreCase);

    private static int ResolveOwner(IntPtr owner)
    {
        if (owner == ClientWindow || owner == ClientOtherWindow)
        {
            return ClientProcessId;
        }

        return owner == OtherClientWindow ? OtherClientProcessId : 0;
    }

    private static CredentialAutofill.WindowInfo? Select(
        string host,
        IReadOnlyList<CredentialAutofill.WindowInfo> candidates) =>
        CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor(host),
            candidates: candidates,
            scan: 1,
            targetHost: host,
            isCredentialBroker: _ => true,
            resolveOwnerProcessId: ResolveOwner);

    // The owner resolves to the watched process, so only the surface rule can refuse it.
    private static CredentialAutofill.WindowInfo? SelectForSurface(CredentialAutofill.WindowInfo prompt) =>
        CredentialAutofill.SelectCredentialDialogTarget(
            mstscProcessId: ClientProcessId,
            hostHintPattern: PatternFor(Host),
            candidates: [prompt],
            scan: 1,
            targetHost: Host,
            isCredentialBroker: _ => true,
            sessionSurfaceHandle: SurfaceA,
            isOwnedBySurface: (owner, surface) => owner == surface,
            resolveOwnerProcessId: _ => ClientProcessId);

    private (string Outcome, List<string> Reasons) ReadDiagnostics()
    {
        const string Marker = "CredentialAutofillBrokerMatch ";
        FileLogger.Flush();
        var line = Assert.Single(ReadLogLines(), l => l.Contains(Marker, StringComparison.Ordinal));
        using var document = JsonDocument.Parse(line[(line.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length)..]);
        var root = document.RootElement;
        return (
            root.GetProperty("outcome").GetString()!,
            root.GetProperty("candidates").EnumerateArray()
                .Select(candidate => candidate.GetProperty("reason").GetString()!)
                .ToList());
    }

    private string[] ReadLogLines()
    {
        var logFile = Directory.GetFiles(_tempDir, "heimdall_*.log").Single();
        return File.ReadAllLines(logFile);
    }
}
