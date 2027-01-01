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

namespace Heimdall.App.Services;

/// <summary>
/// Seam abstracting every impure dependency of <see cref="UpdateInstaller"/> (environment,
/// filesystem, process launching) so the orchestration is unit-testable without side effects.
/// </summary>
internal interface IUpdateInstallerHost
{
    /// <summary>Path of the currently running executable, or null when unknown.</summary>
    string? ExecutablePath { get; }

    /// <summary>Identifier of the current process.</summary>
    int ProcessId { get; }

    /// <summary>
    /// Start time of the current process as a Windows FILETIME in UTC, which tells it apart
    /// from an unrelated process that later receives the same id.
    /// </summary>
    long ProcessStartTimeUtc { get; }

    /// <summary>Creates a unique relauncher script path inside the restrictive staging directory.</summary>
    string CreateScriptPath(string stagingDirectory);

    /// <summary>Creates a unique temporary path for the relauncher transcript (.log).</summary>
    string CreateLogPath();

    /// <summary>Where the relauncher records what went wrong, when something does.</summary>
    string CreateFailureRecordPath();

    /// <summary>
    /// The file this session's error stream is pointed at, or null when it is not a file.
    /// </summary>
    /// <remarks>
    /// The application has no console of its own, so its error stream goes nowhere unless the
    /// session was started through something that redirected it. When it was, that file is where
    /// the runtime writes the repeating frame cycle of a stack overflow - the only account such a
    /// crash leaves, since no handler runs and no dump is written on a machine whose error
    /// reporting is disabled by policy. Reported here so the relauncher can hand the same file to
    /// the session that replaces this one; null whenever there is nothing to preserve, which is
    /// the ordinary case.
    /// </remarks>
    string? ResolveStandardErrorFilePath();

    /// <summary>
    /// The data directory this process was started on with <c>--data-dir</c>, or null when it
    /// runs on the ordinary profile.
    /// </summary>
    string? OverriddenDataRoot { get; }

    /// <summary>Resolves the absolute path of the PowerShell host the relauncher runs under.</summary>
    string ResolvePowerShellExecutable();

    /// <summary>Probes whether the directory is writable (elevation probe).</summary>
    bool IsDirectoryWritable(string directory);

    /// <summary>Writes text with a restrictive ACL applied atomically at file creation.</summary>
    void WriteProtectedText(string path, string content);

    /// <summary>Checks a file against an expected SHA-256 digest.</summary>
    bool VerifySha256(string path, string expectedSha256);

    /// <summary>Starts a detached, hidden process; returns true when it started.</summary>
    bool StartDetached(string fileName, string arguments);
}
