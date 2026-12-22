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

using Heimdall.Core.Ssh;
using Renci.SshNet.Security;

namespace Heimdall.Ssh.Agents;

/// <summary>
/// SSH.NET host algorithm that delegates signing to an SSH agent key.
/// </summary>
internal sealed class SshAgentHostAlgorithm : HostAlgorithm
{
    private readonly ISshAgentKey _key;
    private readonly SshAgentSignFlags _signFlags;
    private readonly Action<ISshAgentKey>? _onSigned;
    private readonly Action<ISshAgentKey>? _onBeforeSign;
    private readonly Func<ISshAgentKey, bool>? _confirmSign;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly SshAgentDeclineLedger? _declineLedger;
    private readonly int _attemptIndex;

    public SshAgentHostAlgorithm(
        string algorithmName,
        ISshAgentKey key,
        SshAgentSignFlags signFlags = SshAgentSignFlags.None,
        Action<ISshAgentKey>? onSigned = null,
        Action<ISshAgentKey>? onBeforeSign = null,
        Func<ISshAgentKey, bool>? confirmSign = null,
        string? targetHost = null,
        int targetPort = 22,
        SshAgentDeclineLedger? declineLedger = null,
        int attemptIndex = 0)
        : base(algorithmName)
    {
        _key = key ?? throw new ArgumentNullException(nameof(key));
        _signFlags = signFlags;
        _onSigned = onSigned;
        _onBeforeSign = onBeforeSign;
        _confirmSign = confirmSign;
        _targetHost = targetHost ?? string.Empty;
        _targetPort = targetPort;
        _declineLedger = declineLedger;
        _attemptIndex = attemptIndex;
    }

    public override byte[] Data => _key.PublicKeyBlob;

    public override byte[] Sign(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (_confirmSign is not null && !_confirmSign(_key))
        {
            string fp = SshAgentKeyFingerprints.Compute(_key.PublicKeyBlob);
            var declined = new SshAgentSigningDeclinedException(_targetHost, _targetPort, fp);

            // Recorded before the exception travels: the method that moves on reads the ledger
            // to know which attempts are spent, and the parameter set's observation must hold
            // the decline even when nothing catches this exception.
            _declineLedger?.RecordDecline(_attemptIndex, fp, declined);
            throw declined;
        }

        _onBeforeSign?.Invoke(_key);
        byte[] signature;
        try
        {
            signature = SignWithAgent(data);
        }
        catch (SshAgentRefusedException refused) when (_declineLedger is not null)
        {
            // The agent's own refusal spends the attempt like a decline, so the method that
            // moves on can tell it made progress; it is never reported as a decline.
            _declineLedger.RecordRefusal(
                _attemptIndex,
                SshAgentKeyFingerprints.Compute(_key.PublicKeyBlob),
                refused);
            throw;
        }

        _onSigned?.Invoke(_key);
        return signature;
    }

    public override bool VerifySignature(byte[] data, byte[] signature) => false;

    private byte[] SignWithAgent(byte[] data)
    {
        CancellationToken cancellationToken = SshAgentSignCancellation.Current;
        if (_key is ICancellableSshAgentKey cancellable && cancellationToken.CanBeCanceled)
        {
            int timeout = _key.IsSecurityKey
                ? ISshAgentKey.SecurityKeySignTimeoutMilliseconds
                : ISshAgentKey.SignTimeoutMilliseconds;
            return cancellable.Sign(data, _signFlags, timeout, cancellationToken);
        }

        return _key.IsSecurityKey
            ? _key.Sign(data, _signFlags, ISshAgentKey.SecurityKeySignTimeoutMilliseconds)
            : _key.Sign(data, _signFlags);
    }
}
