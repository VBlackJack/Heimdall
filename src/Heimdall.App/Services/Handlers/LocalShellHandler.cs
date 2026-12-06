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
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Handles local shell connection logic.
/// </summary>
internal sealed class LocalShellHandler : IProtocolHandler
{
    private readonly ConnectionStateMachine _connectionSm;
    private readonly LocalizationManager _localizer;

    public LocalShellHandler(
        ConnectionStateMachine connectionSm,
        LocalizationManager localizer)
    {
        _connectionSm = connectionSm;
        _localizer = localizer;
    }

    public string Protocol => "LOCAL";

    /// <summary>
    /// Launches a local shell session (PowerShell, cmd, bash, etc.) via ConPTY.
    /// </summary>
    public async Task<ConnectionResult> ConnectAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
    {
        ArgumentNullException.ThrowIfNull(server);

        _connectionSm.TryTransition(server.Id, ConnectionState.ValidatingConfig);
        _connectionSm.TryTransition(server.Id, ConnectionState.LaunchingLocal);

        string executable = ResolveShellExecutable(
            server.LocalShellExecutable ?? AppConstants.DefaultLocalShellExecutable);
        string arguments = server.LocalShellArguments ?? string.Empty;

        // A Windows path cannot hold a quote, so one here is a profile trying to close the
        // quoted program token and append its own command. The session refuses it too, but
        // the elevation wrappers embed the executable inside their argument string, where
        // that refusal would not reach it.
        if (executable.Contains('\"', StringComparison.Ordinal))
        {
            Core.Logging.FileLogger.Warn(
                "Local shell executable contains a quote character; refusing to launch.");
            string quoteMessage = _localizer["ErrorLocalShellLaunchFailed"];
            _connectionSm.SetError(server.Id, quoteMessage);
            return new ConnectionResult(false, quoteMessage, null);
        }

        if (IsPowerShellExecutable(executable))
        {
            string policyPrefix = string.Empty;
            if (!string.Equals(settings.PowerShellExecutionPolicy, "Default", StringComparison.OrdinalIgnoreCase) &&
                InputValidator.IsValidExecutionPolicy(settings.PowerShellExecutionPolicy))
            {
                policyPrefix = $"-ExecutionPolicy {settings.PowerShellExecutionPolicy}";
            }

            string noLogo = string.Empty;
            if (!arguments.Contains("-NoLogo", StringComparison.OrdinalIgnoreCase))
            {
                noLogo = "-NoLogo";
            }

            string prefix = string.Join(" ", new[] { policyPrefix, noLogo }.Where(s => !string.IsNullOrEmpty(s)));
            if (!string.IsNullOrEmpty(prefix))
            {
                arguments = string.IsNullOrWhiteSpace(arguments) ? prefix : $"{prefix} {arguments}";
            }
        }

        bool hasCustomShell = !string.IsNullOrWhiteSpace(server.LocalShellExecutable);
        string workingDir = !string.IsNullOrWhiteSpace(server.LocalShellWorkingDirectory) &&
                         Directory.Exists(server.LocalShellWorkingDirectory)
            ? server.LocalShellWorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        ElevationMode elevationMode = server.EffectiveElevationMode;
        string originalExe = executable;
        string originalArgs = arguments;
        bool usedGsudo = false;

        if (elevationMode == ElevationMode.Runas)
        {
            return LaunchExternalElevated(server, executable, arguments, workingDir);
        }

        if (elevationMode is ElevationMode.Auto or ElevationMode.Gsudo)
        {
            string? elevationWrapper = ResolveElevationWrapper();
            if (elevationWrapper is not null)
            {
                string directFlag = Path.GetFileNameWithoutExtension(elevationWrapper)
                    .Equals("gsudo", StringComparison.OrdinalIgnoreCase) ? "--direct " : string.Empty;
                string quotedExe = $"\"{executable}\"";
                arguments = string.IsNullOrWhiteSpace(arguments)
                    ? $"{directFlag}{quotedExe}"
                    : $"{directFlag}{quotedExe} {arguments}";
                executable = elevationWrapper;
                usedGsudo = true;
                string wrapperName = Path.GetFileNameWithoutExtension(elevationWrapper)
                    .Equals("gsudo", StringComparison.OrdinalIgnoreCase) ? "gsudo" : "sudo";
                Core.Logging.FileLogger.Info($"Elevation via {wrapperName}; mode=elevated");
            }
            else if (elevationMode == ElevationMode.Gsudo)
            {
                Core.Logging.FileLogger.Warn("gsudo mode requested but gsudo not found.");
                string message = _localizer["ErrorLocalShellGsudoNotFound"];
                _connectionSm.SetError(server.Id, message);
                return new ConnectionResult(
                    false,
                    message,
                    null);
            }
            else
            {
                Core.Logging.FileLogger.Warn(
                    "Elevation requested but neither gsudo nor sudo found. Running without elevation.");
            }
        }

        Core.Logging.FileLogger.Info($"Launching local shell: custom shell: {hasCustomShell}; mode=local-shell; cwd={workingDir}");

        Heimdall.Terminal.ITerminalSession session;
        if (Heimdall.Terminal.ConPty.ConPtySession.IsAvailable)
        {
            session = new Heimdall.Terminal.ConPty.ConPtySession();
        }
        else
        {
            session = new Heimdall.Terminal.PipeModeSession();
        }

        session.EnvironmentVariables = BuildContextEnvironment(server);

        try
        {
            await session.StartAsync(
                    executable,
                    arguments,
                    workingDirectory: workingDir,
                    cancellationToken: ct)
                .ConfigureAwait(false);
            Core.Logging.FileLogger.Info(
                $"Local shell started: PID={session.ProcessId} via {(session is Heimdall.Terminal.ConPty.ConPtySession ? "ConPTY" : "PipeMode")}");
        }
        catch (Exception ex) when (usedGsudo && elevationMode == ElevationMode.Auto)
        {
            session.Dispose();
            Core.Logging.FileLogger.Warn(
                $"gsudo elevation failed ({ex.GetType().Name} HResult 0x{ex.HResult:X8}), falling back to external elevated window");
            return LaunchExternalElevated(server, originalExe, originalArgs, workingDir);
        }
        catch (Exception ex)
        {
            session.Dispose();
            Core.Logging.FileLogger.Error($"Local shell launch failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
            string message = _localizer["ErrorLocalShellLaunchFailed"];
            _connectionSm.SetError(server.Id, message);
            return new ConnectionResult(false, message, null);
        }

        _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
        return new ConnectionResult(
            true,
            null,
            new LocalShellBundle(
                session,
                workingDir,
                executable,
                server.LocalShellElevated,
                server.SessionLoggingOverride));
    }

    /// <summary>
    /// Launches an elevated shell in a separate window via ShellExecute "runas" verb.
    /// </summary>
    private ConnectionResult LaunchExternalElevated(
        ServerProfileDto server,
        string executable,
        string arguments,
        string workingDir)
    {
        bool hasCustomShell = !string.IsNullOrWhiteSpace(server.LocalShellExecutable);
        Core.Logging.FileLogger.Info(
            $"Launching external elevated shell via runas: custom shell: {hasCustomShell}; mode=elevated; cwd={workingDir}");

        try
        {
            System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = workingDir
            };

            System.Diagnostics.Process? process = System.Diagnostics.Process.Start(psi);
            if (process is null)
            {
                string message = _localizer["ErrorLocalShellElevatedStartFailed"];
                _connectionSm.SetError(server.Id, message);
                return new ConnectionResult(false, message, null);
            }

            Core.Logging.FileLogger.Info($"External elevated shell started: PID={process.Id}");

            _connectionSm.TryTransition(server.Id, ConnectionState.Connected);
            return new ConnectionResult(
                true,
                null,
                new LocalShellBundle(
                    null,
                    workingDir,
                    executable,
                    true,
                    server.SessionLoggingOverride,
                    ExternalProcessId: process.Id));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Core.Logging.FileLogger.Info("User cancelled elevation prompt");
            string message = _localizer["ErrorLocalShellElevationCancelled"];
            _connectionSm.SetError(server.Id, message);
            return new ConnectionResult(false, message, null);
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Error($"External elevated shell launch failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
            string message = _localizer["ErrorLocalShellElevatedStartFailed"];
            _connectionSm.SetError(server.Id, message);
            return new ConnectionResult(false, message, null);
        }
    }

    /// <summary>
    /// Finds an elevation wrapper (gsudo or Windows 11 sudo) for running local shells as Administrator.
    /// </summary>
    private static string? ResolveElevationWrapper()
    {
        string bundledPath = Path.Combine(AppContext.BaseDirectory, AppConstants.EmbeddedToolsSubdir, "gsudo.exe");
        if (File.Exists(bundledPath))
        {
            return bundledPath;
        }

        try
        {
            string? gsudoPath = ConnectionHelpers.FindInPath("gsudo.exe");
            if (gsudoPath is not null)
            {
                return gsudoPath;
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"[LocalShellHandler] gsudo PATH lookup: {ex.Message}");
        }

        try
        {
            string? sudoPath = ConnectionHelpers.FindInPath("sudo.exe");
            if (sudoPath is not null)
            {
                return sudoPath;
            }
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"[LocalShellHandler] sudo PATH lookup: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// Turns a shell name into a full path so the launch does not depend on the process
    /// search order.
    /// </summary>
    /// <remarks>
    /// The session hands the command line to CreateProcessW with no application name, and
    /// that search order begins with the directory of the running executable and the parent
    /// process's current directory. A bare "powershell.exe" therefore prefers anything of
    /// that name sitting next to Heimdall.exe. Resolving here uses the system directory for
    /// Windows PowerShell and PATH for everything else; a name found nowhere is passed
    /// through unchanged so the failure stays the operator's clear "not found".
    /// </remarks>
    internal static string ResolveShellExecutable(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            executable = AppConstants.DefaultLocalShellExecutable;
        }

        string candidate = executable.Trim();

        // Anything carrying a directory is already the operator's explicit choice.
        if (Path.IsPathRooted(candidate)
            || candidate.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || candidate.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return candidate;
        }

        if (string.Equals(candidate, AppConstants.DefaultLocalShellExecutable, StringComparison.OrdinalIgnoreCase))
        {
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string windowsPowerShell = Path.Combine(
                system32, AppConstants.WindowsPowerShellSystemRelativePath);
            if (File.Exists(windowsPowerShell))
            {
                return windowsPowerShell;
            }
        }

        try
        {
            // PATH only: unlike the CreateProcessW search order, this never reaches the
            // application directory or the current directory.
            return ConnectionHelpers.FindInPath(candidate) ?? candidate;
        }
        catch (Exception ex)
        {
            Core.Logging.FileLogger.Warn($"[LocalShellHandler] Shell PATH lookup: {ex.Message}");
            return candidate;
        }
    }

    internal static bool IsPowerShellExecutable(string executable)
    {
        string executableName = Path.GetFileNameWithoutExtension(executable);
        return string.Equals(executableName, "powershell", StringComparison.OrdinalIgnoreCase)
            || string.Equals(executableName, "pwsh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a dictionary of HEIMDALL_* environment variables from the server profile.
    /// </summary>
    // internal for test coverage of the user-facing HEIMDALL_* env contract
    internal static Dictionary<string, string>? BuildContextEnvironment(ServerProfileDto server)
    {
        Dictionary<string, string> env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(server.RemoteServer))
        {
            env["HEIMDALL_HOST"] = server.RemoteServer;
        }

        if (!string.IsNullOrWhiteSpace(server.DisplayName))
        {
            env["HEIMDALL_NAME"] = server.DisplayName;
        }

        if (server.RemotePort > 0)
        {
            env["HEIMDALL_PORT"] = server.RemotePort.ToString();
        }

        if (!string.IsNullOrWhiteSpace(server.SshUsername))
        {
            env["HEIMDALL_USER"] = server.SshUsername;
        }
        else if (!string.IsNullOrWhiteSpace(server.RdpUsername))
        {
            env["HEIMDALL_USER"] = server.RdpUsername;
        }

        if (!string.IsNullOrWhiteSpace(server.ConnectionType))
        {
            env["HEIMDALL_TYPE"] = server.ConnectionType;
        }

        if (!string.IsNullOrWhiteSpace(server.Group))
        {
            env["HEIMDALL_GROUP"] = server.Group;
        }

        if (!string.IsNullOrWhiteSpace(server.Environment))
        {
            env["HEIMDALL_ENV"] = server.Environment;
        }

        return env.Count > 0 ? env : null;
    }
}
