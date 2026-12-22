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

using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// A "Detected" line written directly would be overwritten by the earlier wording at the next
/// language change. The gateway writes cannot be reached by a test, so the view is read as source.
/// </summary>
public sealed class SecNumCloudDetectedLineSourceTests
{
    [Fact]
    public void TheDetectedLine_IsOnlyWrittenThroughShowDetected()
    {
        string logic = SourceStatements.Logic(
            "src", "Heimdall.App", "Views", "Tools", "SecNumCloudAuditView.xaml.cs");
        string showDetected = SourceStatements.Method(logic, "private void ShowDetected(");
        string applyLocalization = SourceStatements.Method(logic, "private void ApplyLocalization()");

        SourceStatements.AssertStatementChain(showDetected, "TxtDetected.Text = describe();");

        string elsewhere = logic
            .Replace(showDetected, string.Empty, StringComparison.Ordinal)
            .Replace(applyLocalization, string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("TxtDetected.Text =", elsewhere, StringComparison.Ordinal);
    }
}
