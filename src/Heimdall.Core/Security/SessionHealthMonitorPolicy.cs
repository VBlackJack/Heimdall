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

using System.Globalization;
using Microsoft.Win32;

namespace Heimdall.Core.Security;

/// <summary>
/// The organisation veto on the background reachability probes, read from the machine policy key.
/// </summary>
/// <remarks>
/// <para>Only a DWORD equal to 0 forbids. Anything else that is not the DWORD 1 is ignored, with
/// one warning, so a typo in a policy file never silently turns the feature off.</para>
/// <para>The value is read once, on first use, and kept: a change needs a restart. Only the
/// per-machine hive is read, because the per-user hive is writable by the user the veto
/// constrains.</para>
/// <para>This is a convenience for administrators, not a security boundary.</para>
/// </remarks>
public sealed class SessionHealthMonitorPolicy
{
    /// <summary>The machine policy key, under the per-machine hive.</summary>
    public const string PolicyKeyPath = SftpSudoFallbackPolicy.PolicyKeyPath;

    /// <summary>The DWORD value: 0 forbids the probes, 1 sets no restriction.</summary>
    public const string PolicyValueName = "SessionHealthMonitor";

    /// <summary>The value that forbids the probes.</summary>
    public const int ForbiddenValue = 0;

    /// <summary>The value that sets no restriction.</summary>
    public const int NoRestrictionValue = 1;

    private readonly Lazy<bool> _forbidden;

    /// <param name="readPolicyValue">
    /// Yields the raw registry value, whatever its type, or null when it is absent; the machine
    /// registry by default.
    /// </param>
    public SessionHealthMonitorPolicy(Func<object?>? readPolicyValue = null)
    {
        Func<object?> read = readPolicyValue ?? ReadMachinePolicyValue;
        _forbidden = new Lazy<bool>(() => ParseForbidden(read()), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Whether the organisation forbids the background probes.</summary>
    public bool IsForbidden => _forbidden.Value;

    private static bool ParseForbidden(object? raw)
    {
        switch (raw)
        {
            case null:
            case int and NoRestrictionValue:
                return false;
            case int and ForbiddenValue:
                return true;
            default:
                // The content of a value of another type is never written: only what it is.
                string found = raw is int number
                    ? number.ToString(CultureInfo.InvariantCulture)
                    : raw.GetType().Name;
                Logging.FileLogger.Warn(
                    $"Session health monitor policy value {PolicyValueName} ignored: "
                    + $"expected a REG_DWORD of {ForbiddenValue} or {NoRestrictionValue}, found {found}");
                return false;
        }
    }

    private static object? ReadMachinePolicyValue()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, writable: false);
            return key?.GetValue(PolicyValueName);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Logging.FileLogger.Warn("Session health monitor policy unreadable", ex);
            return null;
        }
    }
}
