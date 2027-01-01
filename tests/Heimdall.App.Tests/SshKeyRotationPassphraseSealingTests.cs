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

// The idle lock can fire during a key rotation, and sealing then throws. Sealed at save time, that
// happened with the new key already on the server, and the run deleted the key files. Read from
// source for the same reason as the wiring tests of the dialog.
public sealed class SshKeyRotationPassphraseSealingTests
{
    private const string RotationStart = "bool newKeyReferenced = false;";

    [Fact]
    public void TheNewPassphraseIsSealedBeforeTheKeyPairIsGenerated()
    {
        string start = SourceStatements.Method(
            Logic("SshKeyRotationDialogViewModel.cs"), "private async Task StartRotationAsync()");

        string fromSealing = SourceStatements.AssertStatementChain(
            start, RotationStart, "string? sealedNewKeyPassphrase = string.IsNullOrEmpty(newKeyPassphrase)");
        string fromGeneration = SourceStatements.AssertStatementChain(
            start, RotationStart, "GeneratedSshKeyPair pair = await Task.Run(");

        Assert.True(fromSealing.Length > fromGeneration.Length, "The passphrase is sealed too late.");
        Assert.DoesNotContain("Protect(", Logic("SshKeyRotationDialogViewModel.Steps.cs"), StringComparison.Ordinal);
    }

    private static string Logic(string file)
        => SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Dialogs", file);
}
