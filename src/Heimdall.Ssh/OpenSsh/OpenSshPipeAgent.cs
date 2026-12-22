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

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;

namespace Heimdall.Ssh.OpenSsh;

/// <summary>
/// Windows OpenSSH Authentication Agent client using the named pipe transport.
/// </summary>
public sealed class OpenSshPipeAgent : IMutableSshAgent
{
    public const string AgentName = "Windows OpenSSH Agent";
    public const string DefaultPipeName = "openssh-ssh-agent";
    internal const string DefaultPipePath = @"\\.\pipe\openssh-ssh-agent";

    private readonly string _pipeName;
    private readonly int _availabilityTimeoutMs;
    private readonly int _requestTimeoutMs;

    // Each refusal category is logged once per process: IsAvailable runs on every SSH connect.
    private static int s_loggedWellKnownAccount;
    private static int s_loggedOtherAccount;
    private static int s_loggedUnreadableOwner;
    private static int s_loggedUnreadableCurrentUser;

    public OpenSshPipeAgent(
        string pipeName = DefaultPipeName,
        int availabilityTimeoutMs = 250,
        int requestTimeoutMs = 5000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(availabilityTimeoutMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestTimeoutMs);

        _pipeName = NormalizePipeName(pipeName);
        _availabilityTimeoutMs = availabilityTimeoutMs;
        _requestTimeoutMs = requestTimeoutMs;
    }

    public string Name => AgentName;

    public bool IsAvailable()
    {
        try
        {
            using var pipe = CreatePipe();
            pipe.Connect(_availabilityTimeoutMs);
            EnsureTrustedServer(pipe);
            return pipe.IsConnected;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<ISshAgentKey> GetIdentities()
    {
        try
        {
            var response = SendRequest(OpenSshAgentProtocol.BuildRequestIdentitiesMessage());
            return OpenSshAgentProtocol.ParseIdentitiesResponse(response, this);
        }
        catch (InvalidOperationException ex)
        {
            Core.Logging.FileLogger.Warn($"OpenSSH agent protocol/parse error ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return [];
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            Core.Logging.FileLogger.Warn($"OpenSSH agent identity request failed ({ex.GetType().Name} HResult=0x{ex.HResult:X8})");
            return [];
        }
    }

    internal byte[] Sign(
        byte[] publicKeyBlob,
        byte[] data,
        SshAgentSignFlags flags,
        int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        var request = OpenSshAgentProtocol.BuildSignRequestMessage(publicKeyBlob, data, flags);
        var response = SendRequestAsync(request, cancellationToken, timeoutMs).GetAwaiter().GetResult();
        return OpenSshAgentProtocol.ParseSignResponse(response);
    }

    public bool AddIdentity(byte[] addIdentityWireMessage)
    {
        ArgumentNullException.ThrowIfNull(addIdentityWireMessage);
        var response = SendRequest(addIdentityWireMessage);
        return OpenSshAgentProtocol.ParseSuccessResponse(response);
    }

    public bool RemoveIdentity(byte[] publicKeyBlob)
    {
        ArgumentNullException.ThrowIfNull(publicKeyBlob);
        var request = OpenSshAgentProtocol.BuildRemoveIdentityMessage(publicKeyBlob);
        var response = SendRequest(request);
        return OpenSshAgentProtocol.ParseSuccessResponse(response);
    }

    public bool RemoveAllIdentities()
    {
        var request = OpenSshAgentProtocol.BuildRemoveAllIdentitiesMessage();
        var response = SendRequest(request);
        return OpenSshAgentProtocol.ParseSuccessResponse(response);
    }

    internal byte[] SendRequest(byte[] request, int? timeoutMs = null)
    {
        return SendRequestAsync(request, CancellationToken.None, timeoutMs).GetAwaiter().GetResult();
    }

    internal async Task<byte[]> SendRequestAsync(byte[] request, CancellationToken cancellationToken, int? timeoutMs = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        int effectiveTimeoutMs = timeoutMs is > 0 ? timeoutMs.Value : _requestTimeoutMs;

        using var pipe = CreatePipe();

        // Connect has its own native timeout (mirrors the previous sync API);
        // the cancellation token still allows caller-side abort.
        await pipe.ConnectAsync(_requestTimeoutMs, cancellationToken).ConfigureAwait(false);

        // Nothing is written before the server identity is known.
        EnsureTrustedServer(pipe);
        pipe.ReadMode = PipeTransmissionMode.Byte;

        // The I/O phase gets a fresh timeout so a slow connect on a loaded
        // CI runner does not eat into the read budget. Each phase therefore
        // has up to effectiveTimeoutMs to complete (extended for FIDO2 touch waits).
        using var ioTimeoutCts = new CancellationTokenSource(effectiveTimeoutMs);
        using var ioLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ioTimeoutCts.Token);
        var ioToken = ioLinkedCts.Token;

        try
        {
            return await ExchangeAsync(pipe, request, ioToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
            when (ioTimeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Our own timer, not the caller: an agent that stays silent is a timeout, never a cancellation.
            throw new TimeoutException($"The OpenSSH agent did not answer within {effectiveTimeoutMs} ms.", ex);
        }
    }

    private static async Task<byte[]> ExchangeAsync(NamedPipeClientStream pipe, byte[] request, CancellationToken ioToken)
    {
        await pipe.WriteAsync(request.AsMemory(), ioToken).ConfigureAwait(false);
        await pipe.FlushAsync(ioToken).ConfigureAwait(false);

        var lengthBytes = new byte[sizeof(uint)];
        await pipe.ReadExactlyAsync(lengthBytes.AsMemory(), ioToken).ConfigureAwait(false);
        var payloadLength = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
        if (payloadLength == 0 || payloadLength > OpenSshAgentProtocol.MaxMessageLength)
        {
            throw new InvalidOperationException($"Invalid OpenSSH agent response length: {payloadLength}.");
        }

        var payload = new byte[(int)payloadLength];
        await pipe.ReadExactlyAsync(payload.AsMemory(), ioToken).ConfigureAwait(false);

        var response = new byte[sizeof(uint) + payload.Length];
        lengthBytes.CopyTo(response.AsSpan(0, sizeof(uint)));
        payload.CopyTo(response.AsSpan(sizeof(uint)));
        return response;
    }

    private NamedPipeClientStream CreatePipe()
    {
        if (!OperatingSystem.IsWindows())
        {
            // The agent pipe only exists on Windows; fail closed elsewhere.
            throw new OpenSshAgentPipeUntrustedException();
        }

        // Identification level: the server can read who connects but cannot impersonate the user.
        // ReadWrite is exactly what the agent pipe DACL grants to authenticated users, and includes READ_CONTROL
        // so the owner can be read after connecting.
        return new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeAccessRights.ReadWrite,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification,
            HandleInheritability.None);
    }

    /// <summary>
    /// Pure policy: only LocalSystem (the Win32 OpenSSH agent service), BUILTIN\Administrators and the current user
    /// may serve the agent pipe.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static bool IsTrustedAgentPipeOwner(SecurityIdentifier owner, SecurityIdentifier currentUser)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(currentUser);

        return owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
            || owner.Equals(currentUser);
    }

    private static void EnsureTrustedServer(NamedPipeClientStream pipe)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new OpenSshAgentPipeUntrustedException();
        }

        SecurityIdentifier? owner = null;
        SecurityIdentifier? currentUser = null;
        try
        {
            owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch (Exception)
        {
            // Any lookup failure refuses: an owner that cannot be read is not trusted.
            owner = null;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            currentUser = identity.User;
        }
        catch (Exception)
        {
            currentUser = null;
        }

        if (owner is not null && currentUser is not null && IsTrustedAgentPipeOwner(owner, currentUser))
        {
            return;
        }

        LogRefusalOnce(owner, currentUser);
        throw new OpenSshAgentPipeUntrustedException();
    }

    [SupportedOSPlatform("windows")]
    private static void LogRefusalOnce(SecurityIdentifier? owner, SecurityIdentifier? currentUser)
    {
        // Category only: never the account name or the SID.
        if (owner is null)
        {
            LogOnce(ref s_loggedUnreadableOwner, "the pipe owner could not be read");
        }
        else if (currentUser is null)
        {
            LogOnce(ref s_loggedUnreadableCurrentUser, "the current user could not be read");
        }
        else if (owner.AccountDomainSid is null)
        {
            LogOnce(ref s_loggedWellKnownAccount, "the pipe is served by a well-known or non-domain account");
        }
        else
        {
            LogOnce(ref s_loggedOtherAccount, "the pipe is served by another account");
        }
    }

    private static void LogOnce(ref int flag, string category)
    {
        if (Interlocked.Exchange(ref flag, 1) == 0)
        {
            Core.Logging.FileLogger.Warn($"OpenSSH agent pipe refused: {category}.");
        }
    }

    private static string NormalizePipeName(string pipeName)
    {
        const string prefix = @"\\.\pipe\";
        return pipeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? pipeName[prefix.Length..]
            : pipeName;
    }
}
