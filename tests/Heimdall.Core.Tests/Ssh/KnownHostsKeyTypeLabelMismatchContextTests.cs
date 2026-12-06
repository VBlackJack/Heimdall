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
/// The refusal diagnostic of a mislabelled line names the label and the type of the key blob, and never
/// echoes an arbitrary blob-supplied string: a type that is not a known one is shown as "unknown".
/// </summary>
public sealed class KnownHostsKeyTypeLabelMismatchContextTests
{
    [Fact]
    public void ABlobNamingAnUnknownTypeUnderAKnownLabel_IsRefusedAndTheContextSaysUnknown()
    {
        var longName = new string('x', 200);

        var result = KnownHostsParser.Parse($"example.com ssh-rsa {Key(longName)}");

        Assert.Empty(result.Entries);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(KnownHostsDiagnosticCode.KeyTypeLabelMismatch, diagnostic.Code);
        Assert.Equal("ssh-rsa / unknown", diagnostic.Context);
        Assert.DoesNotContain(longName, diagnostic.Context, StringComparison.Ordinal);
    }

    private static string Key(string type)
    {
        var name = Encoding.ASCII.GetBytes(type);
        byte[] blob = [0, 0, 0, (byte)name.Length, .. name, 1, 2, 3, 4];
        return Convert.ToBase64String(blob);
    }
}
