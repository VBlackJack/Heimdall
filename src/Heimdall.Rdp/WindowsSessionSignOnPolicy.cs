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

using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Heimdall.Rdp;

/// <summary>
/// Says whether a machine policy may let the RDP client sign in with the Windows session's own
/// account, without a stored entry and without asking.
/// </summary>
/// <remarks>
/// <para>Any of the values, present and not the DWORD 0, counts. The server lists under them are
/// not read: the answer errs towards "may apply", which only leaves the client as it was.</para>
/// <para>Unlike the other policy readers the values are read at each call, because it is cheap
/// and a policy can arrive while the program runs. Only the per-machine hive is read.</para>
/// </remarks>
public sealed class WindowsSessionSignOnPolicy
{
    /// <summary>The machine policy key, under the per-machine hive.</summary>
    public const string PolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\CredentialsDelegation";

    private const int DisabledValue = 0;

    private static readonly string[] ValueNames =
    [
        "AllowDefaultCredentials",
        "AllowDefCredentialsWhenNTLMOnly",
        "RestrictedRemoteAdministration"
    ];

    private readonly Func<string, object?> _readPolicyValue;

    /// <param name="readPolicyValue">
    /// Yields the raw registry value of a name, whatever its type, or null when it is absent; the
    /// machine registry by default.
    /// </param>
    public WindowsSessionSignOnPolicy(Func<string, object?>? readPolicyValue = null)
    {
        _readPolicyValue = readPolicyValue ?? ReadMachinePolicyValue;
    }

    /// <summary>Whether such a policy may apply. An unreadable key counts as one.</summary>
    public bool MayApply()
    {
        try
        {
            return ValueNames.Any(name => _readPolicyValue(name) is not (null or DisabledValue));
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static object? ReadMachinePolicyValue(string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, writable: false);
        return key?.GetValue(valueName);
    }
}
