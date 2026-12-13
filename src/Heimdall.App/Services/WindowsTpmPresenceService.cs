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

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;

namespace Heimdall.App.Services;

/// <summary>
/// TPM 2.0 presence detector using the Windows TPM Base Services API (<c>Tbsi_GetDeviceInfo</c>
/// in <c>tbs.dll</c>), which returns language-neutral status and version codes, with the
/// legacy <c>tpmtool.exe</c> path retained only as a fallback when <c>tbs.dll</c> is unavailable.
/// This gates enrollment only; it does not attest a specific credential.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTpmPresenceService : ITpmPresenceService
{
    /// <summary>Executable that reports the TPM device information.</summary>
    internal const string TpmToolExecutableName = "tpmtool.exe";

    /// <summary>TBS status code indicating success.</summary>
    internal const uint TBS_SUCCESS = 0;

    /// <summary>TPM device version reported for TPM 2.0 hardware.</summary>
    internal const uint TPM_VERSION_20 = 2;

    /// <summary>TBS status code indicating that no TPM device is present.</summary>
    internal const uint TBS_E_TPM_NOT_FOUND = 0x8028400F;

    /// <summary>The one verb the fallback presence check needs.</summary>
    private const string TpmToolDeviceInformationArguments = "getdeviceinformation";

    private readonly Func<(uint Result, uint Version)> _probe;

    /// <summary>Creates a TPM presence service backed by <c>Tbsi_GetDeviceInfo</c>.</summary>
    public WindowsTpmPresenceService()
        : this(ProbeTbsDeviceInfo)
    {
    }

    /// <summary>Creates a TPM presence service with an injected TBS probe for testing.</summary>
    internal WindowsTpmPresenceService(Func<(uint Result, uint Version)> probe)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <summary>
    /// Builds the start info for the fallback TPM presence probe.
    /// </summary>
    internal static ProcessStartInfo CreateTpmToolStartInfo()
    {
        return new ProcessStartInfo
        {
            FileName = SystemExecutablePath.InSystemDirectory(TpmToolExecutableName),
            Arguments = TpmToolDeviceInformationArguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = SystemExecutablePath.SystemDirectory
        };
    }

    /// <inheritdoc />
    public async Task<bool> IsTpm2PresentAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            (uint result, uint version) = _probe();
            if (result == TBS_SUCCESS)
            {
                bool present = version == TPM_VERSION_20;
                FileLogger.Info($"WindowsTpmPresenceService: Tbsi_GetDeviceInfo returned version {version} (TPM 2.0 present={present}).");
                return present;
            }

            if (result == TBS_E_TPM_NOT_FOUND)
            {
                FileLogger.Info("WindowsTpmPresenceService: Tbsi_GetDeviceInfo reported no TPM present (TBS_E_TPM_NOT_FOUND).");
                return false;
            }

            FileLogger.Warn($"WindowsTpmPresenceService: Tbsi_GetDeviceInfo failed with status 0x{result:X8}.");
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            FileLogger.Warn("WindowsTpmPresenceService: tbs.dll unavailable, falling back to tpmtool.exe", ex);
            return await ProbeWithTpmToolAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FileLogger.Warn("WindowsTpmPresenceService: TPM presence check failed", ex);
            return false;
        }
    }

    private static (uint Result, uint Version) ProbeTbsDeviceInfo()
    {
        TPM_DEVICE_INFO info = default;
        uint size = (uint)Marshal.SizeOf<TPM_DEVICE_INFO>();
        uint result = Tbsi_GetDeviceInfo(size, ref info);
        return (result, info.TpmVersion);
    }

    private static async Task<bool> ProbeWithTpmToolAsync(CancellationToken ct)
    {
        try
        {
            using var process = new Process { StartInfo = CreateTpmToolStartInfo() };

            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);

            var normalized = output.ToLowerInvariant();
            var hasTpm2 = normalized.Contains("2.0", StringComparison.Ordinal);
            var reportsPresent = normalized.Contains("true", StringComparison.Ordinal) ||
                normalized.Contains("vrai", StringComparison.Ordinal);
            bool present = process.ExitCode == 0 && hasTpm2 && reportsPresent;
            FileLogger.Info($"WindowsTpmPresenceService: tpmtool fallback returned {present}.");
            return present;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FileLogger.Warn("WindowsTpmPresenceService: tpmtool fallback failed", ex);
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TPM_DEVICE_INFO
    {
        public uint StructVersion;
        public uint TpmVersion;
        public uint TpmInterfaceType;
        public uint TpmImpRevision;
    }

    [DllImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Tbsi_GetDeviceInfo(uint size, ref TPM_DEVICE_INFO info);
}
