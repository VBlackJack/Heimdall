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
using Renci.SshNet;

namespace Heimdall.Ssh;

/// <summary>Execution phases of a guided SSH key rotation.</summary>
public enum SshKeyRotationPhase
{
    Generating,
    Deploying,
    Verifying,
    SavingProfile,
    RemovingOldKey,
    Completed,
    PartialSuccess,
    Failed
}

/// <summary>Structured error categories returned by <see cref="SshKeyRotator"/> steps.</summary>
public enum SshKeyRotationErrorCode
{
    None,
    InvalidParameters,
    VerificationFailed,
    SymlinkRefused,
    InvariantFailed,
    RemoteCommandFailed,
    ConnectionFailed,
    KeyNotFound,
    NoAwk,
    NoRemoteResult,

    /// <summary>The old key is out of <c>authorized_keys</c> but <c>authorized_keys2</c> still holds it.</summary>
    OldKeyStillInSecondFile
}

/// <summary>Outcome of verifying a newly deployed SSH key or removing an old key.</summary>
public sealed record SshKeyRotationStepResult(
    bool Success,
    string? ErrorMessage = null,
    SshKeyRotationErrorCode ErrorCode = SshKeyRotationErrorCode.None,
    int? ExitStatus = null)
{
    /// <summary>The classified failure behind a <see cref="SshKeyRotationErrorCode.ConnectionFailed"/>, when one was caught.</summary>
    public SshFailureInfo? Failure { get; init; }
}

/// <summary>
/// Safe transactional primitives for guided SSH key rotation:
/// isolated new-key-only verification (<see cref="SshConnectionParams.DisableAgentAuthentication"/> = true)
/// and atomic, symlink-safe, invariant-guarded removal of the replaced key from <c>~/.ssh/authorized_keys</c>.
/// </summary>
public static class SshKeyRotator
{
    internal const string VerifyOkMarker = "HEIMDALL_ROTATE_VERIFY_OK";
    internal const string OldKeyRemovedMarker = "HEIMDALL_OLD_KEY_REMOVED";
    internal const string SymlinkRefusedMarker = "HEIMDALL_AK_SYMLINK";
    internal const string InvariantFailedMarker = "HEIMDALL_ROTATE_INVARIANT_FAILED";
    internal const string StillInSecondFileMarker = "HEIMDALL_ROTATE_STILL_IN_AK2";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Builds a POSIX-sh command that atomically removes <paramref name="validatedOldPublicKeyLine"/>
    /// from <c>~/.ssh/authorized_keys</c> ONLY if:
    /// 1) <c>authorized_keys</c> is not a symlink,
    /// 2) a temporary file is staged in <c>$HOME/.ssh</c> with mode 600, and
    /// 3) the staged file is non-empty AND still contains <paramref name="validatedNewPublicKeyLine"/>.
    /// </summary>
    internal static string BuildRemoveOldKeyCommand(
        string validatedOldPublicKeyLine,
        string validatedNewPublicKeyLine)
    {
        if (!TryExtractKeyIdentity(validatedOldPublicKeyLine, out string oldIdentity)
            || !TryExtractKeyIdentity(validatedNewPublicKeyLine, out string newIdentity))
        {
            throw new ArgumentException("Both old and new public keys must be valid OpenSSH public key lines.");
        }

        if (string.Equals(oldIdentity, newIdentity, StringComparison.Ordinal))
        {
            throw new ArgumentException("Old and new public keys must be distinct.");
        }

        string newB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(newIdentity));
        string[] oldParts = oldIdentity.Split(' ', 2);

        // Guard on the staged file: it must be non-empty and still hold the new key on a non-comment line.
        string newKeyGuard =
            $"new_id=$(printf '%s' '{newB64}' | base64 -d) || {{ rm -f \"$tmp\"; exit 1; }}; " +
            "if ! { [ -s \"$tmp\" ] && (grep -Ev '^[[:space:]]*(#|$)' \"$tmp\" | grep -Fq -- \"$new_id\"); }; then " +
            $"rm -f \"$tmp\"; echo {InvariantFailedMarker}; exit 1; fi; ";

        return AuthorizedKeysRemovalScript.Build(
            oldParts[0],
            oldParts[1],
            exactRawLine: null,
            newKeyGuard + BuildSecondFileCheck(oldParts[1]),
            SymlinkRefusedMarker,
            OldKeyRemovedMarker);
    }

    /// <summary>
    /// Installs the new public key of a rotation with the restrictions of the old one, read on the same
    /// connection. Nothing is written when they cannot be read and carried over exactly.
    /// </summary>
    public static async Task<SshKeyRotationDeployResult> DeployNewKeyAsync(
        SshConnectionParams connectionParams,
        string? oldPublicKeyLine,
        string newPublicKeyLine,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connectionParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!TryExtractKeyIdentity(oldPublicKeyLine, out string oldIdentity))
        {
            // Without the old public key there is no line to look for.
            return new SshKeyRotationDeployResult(
                await SshPublicKeyDeployer.DeployAsync(connectionParams, newPublicKeyLine, hostKeyStore, verifier, ct)
                    .ConfigureAwait(false));
        }

        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(newPublicKeyLine, out string normalizedNewKey))
        {
            return new SshKeyRotationDeployResult(new SshPublicKeyDeployResult(
                false,
                false,
                "Invalid OpenSSH public key line.",
                SshPublicKeyDeployErrorCode.InvalidPublicKey));
        }

        try
        {
            using var client = await SshAuthorizedKeysService
                .OpenConnectedClientAsync(connectionParams, hostKeyStore, verifier, ct)
                .ConfigureAwait(false);
            return await DeployOnConnectionAsync(
                    (command, token) => SshAuthorizedKeysService.RunCommandOnClientAsync(client, command, token),
                    oldIdentity,
                    normalizedNewKey,
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshKeyRotationDeployResult(new SshPublicKeyDeployResult(
                false,
                false,
                ex.Message,
                SshPublicKeyDeployErrorCode.Exception)
            {
                Failure = FailureClassifier.Classify(ex, connectionParams)
            });
        }
    }

    // The part of the deployment that runs on the open connection.
    internal static async Task<SshKeyRotationDeployResult> DeployOnConnectionAsync(
        Func<string, CancellationToken, Task<(int? ExitStatus, string Output, string Error)>> run,
        string oldIdentity,
        string newPublicKeyLine,
        CancellationToken ct)
    {
        string nonce = SshAuthorizedKeysService.NewListNonce();
        var (listExit, listOutput, listError) = await run(
                SshAuthorizedKeysService.BuildListCommand(AuthorizedKeysFileSet.Default, nonce), ct)
            .ConfigureAwait(false);
        SshKeyRestrictionScan scan = SshKeyRestrictionScan.FromListing(
            listExit, listOutput, listError, nonce, oldIdentity, DateTimeOffset.UtcNow);
        if (scan.Refusal != SshKeyRestrictionRefusal.None)
        {
            return new SshKeyRotationDeployResult(new SshPublicKeyDeployResult(false, false), scan.Refusal);
        }

        ct.ThrowIfCancellationRequested();
        var (exit, output, error) = await run(
                SshAuthorizedKeysService.BuildAddKeyCommand(newPublicKeyLine, scan.Options), ct)
            .ConfigureAwait(false);
        SshPublicKeyDeployResult deployment = ToDeployResult(exit, output, error);

        // A line that was already there is left as it is: nothing was copied onto it.
        bool written = !deployment.AlreadyInstalled;
        return new SshKeyRotationDeployResult(deployment)
        {
            CopiedOptions = written ? scan.Options : string.Empty,
            ExpiresOn = written ? scan.ExpiresOn : null,
            HardwareProtectionLost = scan.HardwareProtectionLost,
            OldKeyChecked = true
        };
    }

    private static SshPublicKeyDeployResult ToDeployResult(int? exitStatus, string output, string error)
    {
        SshAuthorizedKeysMutationResult added = SshAuthorizedKeysService.ParseAddResponse(exitStatus, output, error);
        if (added.Success)
        {
            return new SshPublicKeyDeployResult(true, added.AlreadyPresent);
        }

        SshPublicKeyDeployErrorCode code = added.ErrorCode == SshAuthorizedKeysErrorCode.SymlinkRefused
            ? SshPublicKeyDeployErrorCode.SymlinkRefused
            : exitStatus == 0
                ? SshPublicKeyDeployErrorCode.ConfirmationMissing
                : SshPublicKeyDeployErrorCode.RemoteCommandFailed;
        return new SshPublicKeyDeployResult(false, false, added.ErrorMessage, code, exitStatus);
    }

    // Reads only. A server that also reads authorized_keys2 would still accept the old key from there, and
    // that file is left as it is: its lines are not this rotation's to rewrite.
    private static string BuildSecondFileCheck(string oldKeyBlob)
    {
        string blob = Convert.ToBase64String(Encoding.UTF8.GetBytes(oldKeyBlob));
        return
            $"ak2=\"$HOME/{AuthorizedKeysFileResolver.DefaultSecondaryPath}\"; " +
            "if [ ! -L \"$ak2\" ] && [ -f \"$ak2\" ]; then " +
            $"old_blob=$(printf '%s' '{blob}' | base64 -d); " +
            "if grep -Ev '^[[:space:]]*(#|$)' \"$ak2\" | grep -Fq -- \"$old_blob\"; then " +
            $"echo {StillInSecondFileMarker}; fi; fi; ";
    }

    /// <summary>
    /// The same check on its own, for the removal that stops at "not found" because the old key was only
    /// ever in <c>authorized_keys2</c>.
    /// </summary>
    internal static string BuildSecondFileCheckCommand(string oldPublicKeyLine)
    {
        if (!TryExtractKeyIdentity(oldPublicKeyLine, out string identity))
        {
            throw new ArgumentException("The old public key must be a valid OpenSSH public key line.");
        }

        string script = BuildSecondFileCheck(identity.Split(' ')[1]);
        return $"printf '%s' '{Convert.ToBase64String(Encoding.UTF8.GetBytes(script))}' | base64 -d | sh";
    }

    internal static SshKeyRotationStepResult ApplySecondFileCheck(SshKeyRotationStepResult removal, string output) =>
        removal.ErrorCode == SshKeyRotationErrorCode.KeyNotFound
        && output.Contains(StillInSecondFileMarker, StringComparison.Ordinal)
            ? StillInSecondFile()
            : removal;

    private static SshKeyRotationStepResult StillInSecondFile() => new(
        false,
        "The old key is still in authorized_keys2.",
        SshKeyRotationErrorCode.OldKeyStillInSecondFile);

    internal static bool TryExtractKeyIdentity(string? publicKeyLine, out string identity)
    {
        identity = string.Empty;
        if (!SshPublicKeyDeployer.TryValidatePublicKeyLine(publicKeyLine, out var normalized))
        {
            return false;
        }

        var parts = normalized.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        identity = $"{parts[0]} {parts[1]}";
        return true;
    }

    /// <summary>
    /// Builds strict isolated connection parameters for verifying the newly generated private key
    /// without any password, keyboard-interactive, certificate, or SSH agent fallback.
    /// </summary>
    public static SshConnectionParams BuildIsolatedVerificationParams(
        SshConnectionParams baseParams,
        string newPrivateKeyPath,
        string? newKeyPassphrase)
    {
        ArgumentNullException.ThrowIfNull(baseParams);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPrivateKeyPath);

        return new SshConnectionParams
        {
            Host = baseParams.Host,
            Port = baseParams.Port,
            LogicalHost = baseParams.LogicalHost,
            LogicalPort = baseParams.LogicalPort,
            Username = baseParams.Username,
            KeyPath = newPrivateKeyPath,
            CertificatePath = null,
            Password = null,
            KeyPassphrase = string.IsNullOrEmpty(newKeyPassphrase) ? null : newKeyPassphrase,
            UseLegacyPasswordAsKeyPassphrase = false,
            DisableAgentAuthentication = true,
            AgentKeyFingerprint = null,
            CryptoPolicy = baseParams.CryptoPolicy,
            ProxyType = baseParams.ProxyType,
            ProxyHost = baseParams.ProxyHost,
            ProxyPort = baseParams.ProxyPort,
            ProxyUsername = baseParams.ProxyUsername,
            ProxyPassword = baseParams.ProxyPassword,
            ConnectTimeout = baseParams.ConnectTimeout,
            AuthenticationTimeout = TimeSpan.FromSeconds(30),
            KeyboardInteractiveResponder = null
        };
    }

    /// <summary>
    /// Verifies that the target server accepts authentication with ONLY the new private key.
    /// </summary>
    public static async Task<SshKeyRotationStepResult> VerifyNewKeyAsync(
        SshConnectionParams isolatedNewKeyParams,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(isolatedNewKeyParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        if (!isolatedNewKeyParams.DisableAgentAuthentication
            || !string.IsNullOrEmpty(isolatedNewKeyParams.Password))
        {
            return new SshKeyRotationStepResult(
                false,
                "Verification parameters must disable agent and password fallback.",
                SshKeyRotationErrorCode.InvalidParameters);
        }

        try
        {
            var pinned = await SshConnectionFactory.ResolveHostKeyAsync(
                    isolatedNewKeyParams,
                    hostKeyStore,
                    verifier,
                    ct)
                .ConfigureAwait(false);

            using var client = SshConnectionFactory.CreateSshClient(isolatedNewKeyParams);
            SshConnectionFactory.AttachPinnedHostKeyVerification(client, isolatedNewKeyParams, pinned);

            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    client,
                    isolatedNewKeyParams,
                    token => SshConnectionFactory.ConnectWithCancellationAsync(client, token),
                    ct)
                .ConfigureAwait(false);

            using var cmd = client.CreateCommand($"echo {VerifyOkMarker}");
            cmd.CommandTimeout = CommandTimeout;
            var ar = cmd.BeginExecute();
            using var reg = ct.Register(static state =>
            {
                try { ((SshCommand)state!).CancelAsync(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }, cmd);
            string output = await Task<string>.Factory.FromAsync(ar, cmd.EndExecute).ConfigureAwait(false);

            if (cmd.ExitStatus == 0 && output.Contains(VerifyOkMarker, StringComparison.Ordinal))
            {
                return new SshKeyRotationStepResult(true);
            }

            return new SshKeyRotationStepResult(
                false,
                $"New-key verification failed (exit {cmd.ExitStatus}).",
                SshKeyRotationErrorCode.VerificationFailed,
                cmd.ExitStatus);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshKeyRotationStepResult(false, ex.Message, SshKeyRotationErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, isolatedNewKeyParams)
            };
        }
    }

    /// <summary>
    /// Connects using the verified new key and atomically removes the old public key from
    /// <c>~/.ssh/authorized_keys</c>, preserving all other keys and refusing to empty the file.
    /// </summary>
    public static async Task<SshKeyRotationStepResult> RemoveOldKeyAsync(
        SshConnectionParams isolatedNewKeyParams,
        string oldPublicKeyLine,
        string newPublicKeyLine,
        HostKeyStore hostKeyStore,
        IHostKeyVerifier verifier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(isolatedNewKeyParams);
        ArgumentNullException.ThrowIfNull(hostKeyStore);
        ArgumentNullException.ThrowIfNull(verifier);

        string commandText;
        try
        {
            commandText = BuildRemoveOldKeyCommand(oldPublicKeyLine, newPublicKeyLine);
        }
        catch (ArgumentException ex)
        {
            return new SshKeyRotationStepResult(false, ex.Message, SshKeyRotationErrorCode.InvalidParameters);
        }

        try
        {
            var pinned = await SshConnectionFactory.ResolveHostKeyAsync(
                    isolatedNewKeyParams,
                    hostKeyStore,
                    verifier,
                    ct)
                .ConfigureAwait(false);

            using var client = SshConnectionFactory.CreateSshClient(isolatedNewKeyParams);
            SshConnectionFactory.AttachPinnedHostKeyVerification(client, isolatedNewKeyParams, pinned);

            await SshConnectionFactory.ConnectWithTransportBoundAsync(
                    client,
                    isolatedNewKeyParams,
                    token => SshConnectionFactory.ConnectWithCancellationAsync(client, token),
                    ct)
                .ConfigureAwait(false);

            using var cmd = client.CreateCommand(commandText);
            cmd.CommandTimeout = CommandTimeout;
            var ar = cmd.BeginExecute();
            using var reg = ct.Register(static state =>
            {
                try { ((SshCommand)state!).CancelAsync(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }, cmd);
            string output = await Task<string>.Factory.FromAsync(ar, cmd.EndExecute).ConfigureAwait(false);

            SshKeyRotationStepResult removal = ParseRemoveOldKeyResponse(cmd.ExitStatus, output, cmd.Error ?? string.Empty);
            if (removal.ErrorCode != SshKeyRotationErrorCode.KeyNotFound)
            {
                return removal;
            }

            var (_, secondFile, _) = await SshAuthorizedKeysService
                .RunCommandOnClientAsync(client, BuildSecondFileCheckCommand(oldPublicKeyLine), ct)
                .ConfigureAwait(false);
            return ApplySecondFileCheck(removal, secondFile);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SshKeyRotationStepResult(false, ex.Message, SshKeyRotationErrorCode.ConnectionFailed)
            {
                Failure = FailureClassifier.Classify(ex, isolatedNewKeyParams)
            };
        }
    }

    internal static SshKeyRotationStepResult ParseRemoveOldKeyResponse(int? exitStatus, string output, string error)
    {
        if (output.Contains(SymlinkRefusedMarker, StringComparison.Ordinal))
        {
            return new SshKeyRotationStepResult(
                false,
                "Remote authorized_keys is a symbolic link; left untouched.",
                SshKeyRotationErrorCode.SymlinkRefused);
        }

        if (output.Contains(AuthorizedKeysRemovalScript.NoAwkMarker, StringComparison.Ordinal))
        {
            return new SshKeyRotationStepResult(
                false,
                "awk is not available on the remote host; authorized_keys was left untouched.",
                SshKeyRotationErrorCode.NoAwk);
        }

        if (output.Contains(AuthorizedKeysRemovalScript.KeyNotFoundMarker, StringComparison.Ordinal))
        {
            return new SshKeyRotationStepResult(
                false,
                "The old key was not found in remote authorized_keys; nothing was removed.",
                SshKeyRotationErrorCode.KeyNotFound);
        }

        if (output.Contains(InvariantFailedMarker, StringComparison.Ordinal))
        {
            return new SshKeyRotationStepResult(
                false,
                "Safety check failed: new key not confirmed in staged authorized_keys.",
                SshKeyRotationErrorCode.InvariantFailed);
        }

        if (exitStatus == 0 && output.Contains(OldKeyRemovedMarker, StringComparison.Ordinal))
        {
            return output.Contains(StillInSecondFileMarker, StringComparison.Ordinal)
                ? StillInSecondFile()
                : new SshKeyRotationStepResult(true);
        }

        if (exitStatus == 0)
        {
            // The remote shell ran nothing useful (for example base64 is missing): exit 0, no marker.
            return new SshKeyRotationStepResult(
                false,
                "The remote shell returned no result; nothing was removed.",
                SshKeyRotationErrorCode.NoRemoteResult,
                exitStatus);
        }

        string err = string.IsNullOrWhiteSpace(error)
            ? $"Old-key removal exited with status {exitStatus}."
            : error.Trim();
        return new SshKeyRotationStepResult(
            false,
            err,
            SshKeyRotationErrorCode.RemoteCommandFailed,
            exitStatus);
    }
}
