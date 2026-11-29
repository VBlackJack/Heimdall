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

namespace Heimdall.App.Tests;

/// <summary>
/// The rotation dialog hands the order of the rotation to the workflow, persists the absolute
/// path of the new key, and deletes the new key files only when nothing references them.
/// </summary>
/// <remarks>
/// Read from source because the dialog view-model needs a service provider and a desktop to run.
/// Each anchor goes through the statement predicate, so a call folded behind a false term does
/// not keep these green.
/// </remarks>
public sealed class SshKeyRotationDialogWiringTests
{
    private const string StartSignature = "private async Task StartRotationAsync()";

    private static string Start() => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", "SshKeyRotationDialogViewModel.cs"),
        StartSignature);

    /// <summary>The try block that runs the rotation, from its keyword (the path checks above it have their own).</summary>
    private static string RotationTry(string start)
    {
        int after = start.IndexOf("bool newKeyReferenced = false;", StringComparison.Ordinal);
        Assert.True(after >= 0, "The rotation flag is not declared.");
        return start[start.IndexOf("try", after, StringComparison.Ordinal)..];
    }

    private static string Steps() => SourceStatements.Logic(
        "src", "Heimdall.App", "ViewModels", "Dialogs", "SshKeyRotationDialogViewModel.Steps.cs");

    [Fact]
    public void TheDialogRunsTheWorkflowInsteadOfOrderingTheStepsItself()
    {
        string start = Start();

        string rotation = RotationTry(start);
        SourceStatements.AssertStatementChain(rotation, "var workflow = new SshKeyRotationWorkflow(steps);");
        SourceStatements.AssertStatementChain(rotation, "SshKeyRotationOutcome outcome = await workflow.RunAsync(");
        Assert.DoesNotContain("SshKeyRotator.RemoveOldKeyAsync", start, StringComparison.Ordinal);
        Assert.DoesNotContain("MutateServersAsync", start, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNewKeyFilesAreDeletedOnlyWhenNothingReferencesThem()
    {
        string start = Start();

        string rotation = RotationTry(start);
        SourceStatements.AssertStatementChain(rotation, "newKeyReferenced = outcome.NewKeyReferenced;");
        SourceStatements.AssertStatementChain(
            rotation[rotation.IndexOf("finally", StringComparison.Ordinal)..],
            "if (wroteNewKeyFiles && !newKeyReferenced)");
    }

    [Fact]
    public void TheAbsolutePathOfTheNewKeyIsWrittenVerifiedAndPersisted()
    {
        string start = Start();
        string steps = Steps();

        Assert.Contains("SshKeyFileWriter.WritePrivateKey(fullNewPrivatePath,", start, StringComparison.Ordinal);
        Assert.DoesNotContain("WritePrivateKey(privateKeyPath", start, StringComparison.Ordinal);
        Assert.Contains("context.FullNewPrivatePath,", steps, StringComparison.Ordinal);
        Assert.Contains("profile.SshKeyPath = context.FullNewPrivatePath;", steps, StringComparison.Ordinal);
        Assert.Contains("gateway.KeyPath = context.FullNewPrivatePath;", steps, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDefaultAnswerOfThePromptKeepsTheOldKey()
    {
        string ask = SourceStatements.Method(Steps(), "public async Task<bool> AskUpdateOtherUsersAsync(SshKeyOtherUsers users)");

        Assert.Contains("private const int KeepChoiceIndex = 0;", Steps(), StringComparison.Ordinal);
        Assert.Contains("private const int UpdateChoiceIndex = 1;", Steps(), StringComparison.Ordinal);
        Assert.Contains("KeepChoiceIndex,", ask, StringComparison.Ordinal);
        Assert.Contains("users.CanUpdate && picked == UpdateChoiceIndex", ask, StringComparison.Ordinal);
    }
}
