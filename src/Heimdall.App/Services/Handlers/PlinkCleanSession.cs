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

using Heimdall.Core.Logging;
using Heimdall.Ssh.Plink;
using Microsoft.Win32;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Creates the temporary PuTTY saved session a tunnel Plink loads with <c>-load</c>, so that no
/// value of the user's "Default Settings" (or of a saved session named like the gateway) reaches it.
/// </summary>
/// <remarks>
/// <para><c>-load</c> replaces "Default Settings" entirely: a value missing from the loaded session
/// falls back to PuTTY's compiled-in default. This session therefore never reads "Default Settings"
/// and writes explicitly, as a safe value, every setting that could expose the tunnel or forward
/// something the profile did not ask for.</para>
/// <para><c>HostName</c> is never written: a session without it is not launchable, which keeps it
/// off the Windows jump list and out of any launcher that lists saved sessions. The name carries
/// the size-session prefix, so the startup janitor and the PuTTY import already handle it.</para>
/// </remarks>
internal static class PlinkCleanSession
{
    /// <summary>The values written to every clean session, with the kind PuTTY stores them in.</summary>
    internal static IReadOnlyList<PuttyRegistryValue> SafeValues { get; } =
    [
        new("LocalPortAcceptAll", 0, RegistryValueKind.DWord),
        new("RemotePortAcceptAll", 0, RegistryValueKind.DWord),
        new("AgentFwd", 0, RegistryValueKind.DWord),
        new("X11Forward", 0, RegistryValueKind.DWord),
        new("PortForwardings", string.Empty, RegistryValueKind.String),
        new("ProxyMethod", 0, RegistryValueKind.DWord),
        new("RemoteCommand", string.Empty, RegistryValueKind.String),
        new("LogType", 0, RegistryValueKind.DWord),
        new("ConnectionSharing", 0, RegistryValueKind.DWord),
        new("GssapiFwd", 0, RegistryValueKind.DWord),
        new("SshManualHostKeys", string.Empty, RegistryValueKind.String),
        new("AuthGSSAPIKEX", 0, RegistryValueKind.DWord)
    ];

    /// <summary>PuTTY's configuration value for the keep-alive interval, whole minutes.</summary>
    private const string PingIntervalMinutesValueName = "PingInterval";

    /// <summary>PuTTY's configuration value for the keep-alive interval, remaining seconds.</summary>
    private const string PingIntervalSecondsValueName = "PingIntervalSecs";

    /// <summary>
    /// The values written to the clean session of the pre-authentication host key probe: the safe
    /// set (which already turns GSSAPI key exchange off) plus GSSAPI authentication turned off. plink
    /// has no command-line switch for either, and a GSSAPI key exchange sends no host key, so the
    /// probe's manual key would never be checked and Kerberos could authenticate before the key is
    /// trusted.
    /// </summary>
    internal static IReadOnlyList<PuttyRegistryValue> ProbeValues { get; } =
    [
        .. SafeValues,
        new("AuthGSSAPI", 0, RegistryValueKind.DWord)
    ];

    /// <summary>
    /// The values that make a loaded session send keep-alives every
    /// <paramref name="intervalSeconds"/> seconds. PuTTY adds minutes and seconds, and sends none
    /// when both are absent.
    /// </summary>
    internal static IReadOnlyList<PuttyRegistryValue> KeepAliveValues(int intervalSeconds) =>
    [
        new(PingIntervalMinutesValueName, 0, RegistryValueKind.DWord),
        new(PingIntervalSecondsValueName, intervalSeconds, RegistryValueKind.DWord)
    ];

    /// <summary>
    /// Creates a clean session and returns its name, or <see langword="null"/> when the registry
    /// refused any step. A key left half written is removed before returning.
    /// </summary>
    /// <param name="registry">The PuTTY session store.</param>
    /// <param name="warn">Receives the warning when the session cannot be created.</param>
    internal static string? TryCreate(IPuttySessionRegistry registry, Action<string>? warn = null) =>
        TryCreate(registry, SafeValues, warn);

    /// <summary>
    /// Creates a clean session holding exactly <paramref name="values"/> and returns its name, or
    /// <see langword="null"/> when the registry refused any step.
    /// </summary>
    /// <param name="registry">The PuTTY session store.</param>
    /// <param name="values">The values to write, such as <see cref="SafeValues"/> or <see cref="ProbeValues"/>.</param>
    /// <param name="warn">Receives the warning when the session cannot be created.</param>
    internal static string? TryCreate(
        IPuttySessionRegistry registry,
        IReadOnlyList<PuttyRegistryValue> values,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(values);
        warn ??= FileLogger.Warn;

        string sessionName = PlinkSizeSessionNaming.CreateName();
        try
        {
            registry.WriteSession(sessionName, values);
            FileLogger.Info($"[{nameof(PlinkCleanSession)}] Created Plink clean session {sessionName}");
            return sessionName;
        }
        catch (Exception ex)
        {
            warn($"[{nameof(PlinkCleanSession)}] Could not create the Plink clean session: {ex.GetType().Name} 0x{ex.HResult:X8}");
            Delete(registry, sessionName, warn);
            return null;
        }
    }

    /// <summary>
    /// Deletes a clean session, logging rather than throwing: the connection result must not
    /// change because a leftover could not be removed, and the startup janitor collects it later.
    /// </summary>
    internal static void Delete(IPuttySessionRegistry registry, string sessionName, Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        warn ??= FileLogger.Warn;

        try
        {
            registry.DeleteSession(sessionName);
        }
        catch (Exception ex)
        {
            warn($"[{nameof(PlinkCleanSession)}] Could not delete the Plink clean session {sessionName}: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }
}
