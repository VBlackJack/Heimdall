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

using System.Runtime.ExceptionServices;
using Renci.SshNet;

namespace Heimdall.Ssh.Agents;

/// <summary>
/// The SSH.NET public key method over the agent's keys, which moves on when the user declines
/// a signing confirmation instead of ending the connection.
/// </summary>
/// <remarks>
/// SSH.NET's own method lets the decline exception travel out of the connection, so one
/// refused key ended every later key and every other sign-in method. This method moves on
/// instead (the key file and the password already ran, as the agent method is added last): the declined key is recorded in the <see cref="SshAgentDeclineLedger"/>,
/// the attempt sources stop offering it, and the library is asked again with what is left.
/// Nothing is signed without a confirmation: a key the user declined is never offered again in
/// the same connection, and the decline stays on the parameter set's
/// <see cref="SshAgentSigningObservation"/> so no retry outside this method signs it either.
/// </remarks>
internal sealed class SshAgentAuthenticationMethod : PrivateKeyAuthenticationMethod
{
    private readonly IReadOnlyList<IPrivateKeySource> _sources;
    private readonly SshAgentDeclineLedger _ledger;
    private readonly SshAuthenticationRecorder _recorder;
    private readonly string _host;
    private readonly int _port;

    public SshAgentAuthenticationMethod(
        string username,
        IPrivateKeySource[] sources,
        SshAgentDeclineLedger ledger,
        SshAuthenticationRecorder recorder,
        string host,
        int port)
        : base(username, sources)
    {
        _sources = sources;
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _host = host;
        _port = port;
    }

    public override AuthenticationResult Authenticate(Session session) =>
        Authenticate(
            () => base.Authenticate(session),
            () => AllowedAuthentications,
            () => _sources.Any(source => source.HostKeyAlgorithms.Count > 0),
            _ledger,
            _recorder,
            _host,
            _port);

    /// <summary>
    /// Runs one sign-in pass at a time until the server answers, nothing is left to offer, or
    /// the user has declined everything.
    /// </summary>
    /// <param name="signIn">One pass of the library's method over the attempts still offered.</param>
    /// <param name="readAllowed">The methods the server said can continue after the last pass.</param>
    /// <param name="attemptsLeft">Whether any attempt is still offered.</param>
    /// <param name="ledger">The declines of this connection.</param>
    /// <param name="recorder">What the connection's other methods have done.</param>
    /// <param name="host">The host named in the log, with <paramref name="port"/>.</param>
    /// <param name="port">The port named in the log.</param>
    /// <returns>The result of the last pass, or a failure when nothing could be offered.</returns>
    /// <remarks>
    /// Never calls <paramref name="signIn"/> with nothing left to offer: the library would
    /// answer a pass over no algorithm with an authentication failure that blames the server.
    /// A decline that ends the last attempt is rethrown unchanged when no other method of the
    /// profile can still run, so the caller keeps reporting the decline; otherwise the
    /// connection moves on to that method with a failure.
    /// </remarks>
    internal static AuthenticationResult Authenticate(
        Func<AuthenticationResult> signIn,
        Func<string[]?> readAllowed,
        Func<bool> attemptsLeft,
        SshAgentDeclineLedger ledger,
        SshAuthenticationRecorder recorder,
        string host,
        int port)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(readAllowed);
        ArgumentNullException.ThrowIfNull(attemptsLeft);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(recorder);

        while (true)
        {
            if (!attemptsLeft())
            {
                return Exhausted(ledger, recorder, host, port);
            }

            // The server has said it will not take a public key: signing would ask the user
            // to confirm a key the server is going to refuse to look at.
            if (!recorder.PublicKeyAllowed)
            {
                Core.Logging.FileLogger.Debug(
                    $"SSH agent signing skipped for {host}:{port}: the server no longer offers public keys");
                return AuthenticationResult.Failure;
            }

            int consumedBefore = ledger.ConsumedThrough;
            try
            {
                AuthenticationResult result = signIn();
                if (result != AuthenticationResult.Success)
                {
                    recorder.RecordAllowed(readAllowed());
                }

                return result;
            }
            catch (SshAgentSigningDeclinedException declined) when (ledger.ConsumedThrough > consumedBefore)
            {
                // Only a decline that spent an attempt moves on: one that did not would
                // be asked again by the very next pass.
                Core.Logging.FileLogger.Debug(
                    attemptsLeft() || recorder.HasUntriedMethod
                        ? $"SSH agent signing declined for {host}:{port} key {declined.Fingerprint}; trying the next method"
                        : $"SSH agent signing declined for {host}:{port} key {declined.Fingerprint}");
            }
            catch (SshAgentRefusedException) when (ledger.ConsumedThrough > consumedBefore)
            {
                // The agent said no by itself: it moves on exactly like a decline, but is
                // never a decline, so nothing downstream blocks a retry because of it.
                Core.Logging.FileLogger.Debug(
                    attemptsLeft() || recorder.HasUntriedMethod
                        ? $"SSH agent refused to sign for {host}:{port}; trying the next method"
                        : $"SSH agent refused to sign for {host}:{port}");
            }
        }
    }

    private static AuthenticationResult Exhausted(
        SshAgentDeclineLedger ledger,
        SshAuthenticationRecorder recorder,
        string host,
        int port)
    {
        SshAgentSigningDeclinedException? declined = ledger.LastDecline;
        if (declined is not null && !recorder.HasUntriedMethod)
        {
            Core.Logging.FileLogger.Debug(
                $"SSH agent keys all declined for {host}:{port}; no other method is left");
            ExceptionDispatchInfo.Capture(declined).Throw();
        }

        SshAgentRefusedException? refused = ledger.LastRefusal;
        if (refused is not null && !recorder.HasUntriedMethod)
        {
            Core.Logging.FileLogger.Debug(
                $"SSH agent refused every key for {host}:{port}; no other method is left");
            ExceptionDispatchInfo.Capture(refused).Throw();
        }

        return AuthenticationResult.Failure;
    }
}
