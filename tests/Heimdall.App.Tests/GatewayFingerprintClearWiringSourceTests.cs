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
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the start-up wiring that forgets a gateway's host key fingerprint when the last trusted
/// key of its host and port is removed. The wiring lives in the application start-up method, which
/// needs a desktop to run, so it is read from source: both removal events reach the handler, the
/// handler clears only when no plain trusted key is left, and the clear is the coalescer call.
/// </summary>
public sealed class GatewayFingerprintClearWiringSourceTests
{
    private const string HandlerSignature = "void ForgetGatewayFingerprintWhenUntrusted(string key)";

    private const string WiringEnd = "hostKeyStore.KeyRemoved += ForgetGatewayFingerprintWhenUntrusted;";

    // The start-up file as a whole defeats the literal blanking (other code in it), so only the
    // wiring, from the handler's signature to its last subscription, is cut out and blanked.
    private static string StartupLogic()
    {
        string source = File.ReadAllText(
            Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "App.xaml.cs"));
        int start = source.IndexOf(HandlerSignature, StringComparison.Ordinal);
        Assert.True(start >= 0, "The wiring handler is missing from App.xaml.cs.");
        int end = source.IndexOf(WiringEnd, start, StringComparison.Ordinal);
        Assert.True(end >= 0, "The wiring subscriptions are missing from App.xaml.cs.");
        string blanked = ViewSource.WithoutCommentsAndLiterals(source[start..(end + WiringEnd.Length)]);
        return System.Text.RegularExpressions.Regex.Replace(blanked, @"\s+", " ");
    }

    [Fact]
    public void BothRemovalEventsReachTheHandler()
    {
        string logic = StartupLogic();

        // The subscriptions are statements of the start-up method; the cut-out text is wrapped in a
        // block so each one is carried through the statement predicate.
        string block = "{ " + logic + " }";
        SourceStatements.AssertStatementChain(
            block,
            "hostKeyTrustService.EntryRemoved += ForgetGatewayFingerprintWhenUntrusted;");
        SourceStatements.AssertStatementChain(
            block,
            "hostKeyStore.KeyRemoved += ForgetGatewayFingerprintWhenUntrusted;");
    }

    [Fact]
    public void TheClearHappensOnlyWhenNoPlainKeyIsLeft()
    {
        string handler = SourceStatements.Method(StartupLogic(), HandlerSignature);

        string rest = SourceStatements.AssertStatementChain(
            handler,
            "if (HostKeyFormats.TryParseKey(key, out string removedHost, out int removedPort) && hostKeyStore.GetEntry(removedHost, removedPort) is null)",
            "hostKeyPersistence.ClearGatewayFingerprints(key);");

        Assert.StartsWith("hostKeyPersistence.ClearGatewayFingerprints(key);", rest, StringComparison.Ordinal);
    }
}
