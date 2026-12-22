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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests.Security;

/// <summary>A text of an audit report given as a recipe is worded again at each read.</summary>
public sealed class AuditTextRecipeTests
{
    [Fact]
    public void ATextGivenAsARecipe_IsWordedAgainAtEachRead()
    {
        string language = "en";
        var chapter = new AuditChapter("C", () => $"{language}:chapter", "ref");
        var check = new AuditCheck("C-01", () => $"{language}:check", "1.1");
        check.SetSummary(() => $"{language}:summary");
        var evidence = new AuditEvidence("host", () => $"{language}:detail", () => $"{language}:raw");

        language = "fr";

        Assert.Equal("fr:chapter", chapter.Name);
        Assert.Equal("fr:check", check.Name);
        Assert.Equal("fr:summary", check.Summary);
        Assert.Equal("fr:detail", evidence.Detail);
        Assert.Equal("fr:raw", evidence.RawData);
        Assert.Equal(("C", "ref", "C-01", "1.1", "host"),
            (chapter.Id, chapter.SecNumCloudRef, check.Id, check.SecNumCloudClause, evidence.Host));
    }

    [Fact]
    public void APlainSummary_ReplacesTheRecipe()
    {
        var check = new AuditCheck("C-01", () => "check", "1.1");
        check.SetSummary(() => "recipe");

        check.Summary = "plain";

        Assert.Equal("plain", check.Summary);
    }

    [Fact]
    public void EvidenceWithoutRawData_HasNone()
    {
        Assert.Empty(new AuditEvidence("host", () => "detail").RawData);
    }
}
