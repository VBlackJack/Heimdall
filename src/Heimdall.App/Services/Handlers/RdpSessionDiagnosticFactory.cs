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

using Heimdall.App.Views.EmbeddedRdp;
using Heimdall.Core.SessionDiagnostics;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// Maps RDP pre-launch failures to the shared session diagnostic contract.
/// </summary>
internal static class RdpSessionDiagnosticFactory
{
    internal static SessionDiagnostic CreateTunnelFailure(string? detail)
    {
        return new SessionDiagnostic(
            SessionFailureStage.RdpTunnel,
            "SessionFailureStageRdpTunnel",
            null,
            detail);
    }

    internal static SessionDiagnostic FromCredentialWriteFailure(string? detail)
    {
        return new SessionDiagnostic(
            SessionFailureStage.RdpCredentialWrite,
            "SessionFailureStageRdpCredentialWrite",
            TryExtractWin32Error(detail),
            detail);
    }

    /// <summary>
    /// Maps an .rdp file write failure to its diagnostic.
    /// </summary>
    /// <param name="ex">The failure.</param>
    /// <param name="format">
    /// Formats a locale key with its arguments. When given, the detail is the neutral sentence of
    /// <see cref="RdpFailureDetail"/> instead of the exception text, which can carry a gateway host
    /// or a temporary path with the Windows user name.
    /// </param>
    internal static SessionDiagnostic FromRdpFileWriteException(
        Exception ex,
        Func<string, object[], string>? format = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return new SessionDiagnostic(
            SessionFailureStage.RdpFileWrite,
            "SessionFailureStageRdpFileWrite",
            null,
            DetailOf(ex, format));
    }

    /// <summary>
    /// Maps an external client launch failure to its diagnostic; see
    /// <see cref="FromRdpFileWriteException"/> for <paramref name="format"/>.
    /// </summary>
    internal static SessionDiagnostic FromMstscLaunchException(
        Exception ex,
        Func<string, object[], string>? format = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return new SessionDiagnostic(
            SessionFailureStage.RdpLaunch,
            "SessionFailureStageRdpLaunch",
            null,
            DetailOf(ex, format));
    }

    /// <summary>
    /// Maps any other pre-launch failure to its diagnostic; see
    /// <see cref="FromRdpFileWriteException"/> for <paramref name="format"/>.
    /// </summary>
    internal static SessionDiagnostic FromGenericException(
        Exception ex,
        Func<string, object[], string>? format = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return new SessionDiagnostic(
            SessionFailureStage.GenericFailure,
            "SessionFailureStageGeneric",
            null,
            DetailOf(ex, format));
    }

    private static string DetailOf(Exception ex, Func<string, object[], string>? format) =>
        format is null ? ex.Message : RdpFailureDetail.For(ex, format);

    private static int? TryExtractWin32Error(string? detail)
    {
        const string prefix = "WIN32_ERROR_";

        if (string.IsNullOrWhiteSpace(detail) ||
            !detail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return int.TryParse(detail[prefix.Length..], out var value) ? value : null;
    }
}
