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
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>
/// A known_hosts line whose key-type label disagrees with the type its key blob names is refused with a
/// visible diagnostic; a correctly labelled line is still read.
/// </summary>
public sealed class KnownHostsKeyTypeLabelMismatchTests
{
    private const string Ed25519 = "ssh-ed25519";
    private const string Rsa = "ssh-rsa";

    [Fact]
    public void AnEd25519BlobLabelledAsRsa_IsRefusedWithTheMismatchDiagnostic()
    {
        var result = KnownHostsParser.Parse($"example.com {Rsa} {Key(Ed25519)}");

        Assert.Empty(result.Entries);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(KnownHostsDiagnosticCode.KeyTypeLabelMismatch, diagnostic.Code);
        Assert.Equal(KnownHostsDiagnosticLevel.Warning, diagnostic.Level);
        Assert.Equal(1, diagnostic.SourceLineNumber);
        Assert.Equal($"{Rsa} / {Ed25519}", diagnostic.Context);
    }

    [Fact]
    public void AMislabelledHashedLine_IsRefusedToo()
    {
        var token = "|1|AQIDBAUGBwgJCgsMDQ4PEBESExQ=|AQIDBAUGBwgJCgsMDQ4PEBESExQ=";

        var result = KnownHostsParser.Parse($"{token} {Rsa} {Key(Ed25519)}");

        Assert.Empty(result.Entries);
        Assert.Equal(KnownHostsDiagnosticCode.KeyTypeLabelMismatch, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ACorrectlyLabelledLine_IsStillImported()
    {
        var result = KnownHostsParser.Parse($"example.com {Ed25519} {Key(Ed25519)}\nother.test {Rsa} {Key(Rsa)}");

        Assert.Equal(2, result.Entries.Count);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ABlobThatNamesNoReadableType_IsLeftToTheOtherChecks()
    {
        var result = KnownHostsParser.Parse($"example.com {Rsa} {Convert.ToBase64String(new byte[] { 1, 2, 3 })}");

        Assert.Single(result.Entries);
        Assert.Empty(result.Diagnostics);
    }

    private static string Key(string type)
    {
        var name = Encoding.ASCII.GetBytes(type);
        byte[] blob = [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, 4];
        return Convert.ToBase64String(blob);
    }
}
