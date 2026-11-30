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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// The summary of a scan with defaults and a refused host key is read from the real English
/// catalogue: its first sentence ends before the host key sentence starts.
/// </summary>
public class DefaultCredentialSummarySentenceBreakTests
{
    [Fact]
    public void TheDefaultsSentence_EndsBeforeTheHostKeySentence()
    {
        using JsonDocument catalogue = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(ViewSource.RepoRoot(), "locales", "en.json")));
        string Localize(string key) => catalogue.RootElement.GetProperty(key).GetString()!;
        var results = new List<CredTestResultDto>
        {
            Make("FTP", 21, CredTestStatus.Default, hostKeyRefused: false),
            Make("SSH", 22, CredTestStatus.Error, hostKeyRefused: true),
        };

        string summary = DefaultCredentialEngine.BuildSummaryText(results, Localize);

        Assert.Contains(". SSH", summary, StringComparison.Ordinal);
    }

    private static CredTestResultDto Make(string service, int port, CredTestStatus status, bool hostKeyRefused)
        => new()
        {
            Service = service,
            Port = port,
            Username = "root",
            Password = "root",
            Status = status,
            HostKeyRefused = hostKeyRefused,
        };
}
