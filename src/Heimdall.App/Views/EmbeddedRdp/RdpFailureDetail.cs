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
using System.Runtime.InteropServices;
using Heimdall.Rdp;

namespace Heimdall.App.Views.EmbeddedRdp;

/// <summary>
/// A failure whose message Heimdall wrote itself, already localized, and safe to show as is.
/// </summary>
internal sealed class RdpLocalizedFailureException : InvalidOperationException
{
    /// <summary>Creates the exception from a sentence already in the user's language.</summary>
    public RdpLocalizedFailureException(string localizedMessage)
        : base(localizedMessage)
    {
    }
}

/// <summary>
/// The fixed sentence the session header and its tooltip show after a failure, chosen by the
/// kind of failure. The exception text is never shown: it can carry a host, a gateway, a path or
/// library English, and the log already holds the type and HResult.
/// </summary>
internal static class RdpFailureDetail
{
    /// <summary>The ActiveX control returned a COM error; the argument is its HResult in hex.</summary>
    internal const string ControlErrorKey = "RdpFailureDetailControlError";

    /// <summary>An operation ran out of time.</summary>
    internal const string TimeoutKey = "RdpFailureDetailTimeout";

    /// <summary>Windows refused access to something the session needs.</summary>
    internal const string AccessDeniedKey = "RdpFailureDetailAccessDenied";

    /// <summary>The gateway attestation failed; the argument is the step that failed.</summary>
    internal const string GatewayStepKey = "RdpFailureDetailGatewayStep";

    /// <summary>Any other failure; the arguments are the exception type name and its HResult.</summary>
    internal const string OtherKey = "RdpFailureDetailOther";

    /// <summary>
    /// The sentence to show for <paramref name="exception"/>.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <param name="format">Formats a locale key with its arguments.</param>
    internal static string For(Exception exception, Func<string, object[], string> format)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(format);

        return exception switch
        {
            RdpLocalizedFailureException localized => localized.Message,
            RdpGatewayAttestationException gateway => format(GatewayStepKey, [gateway.Step.ToString()]),
            COMException => format(ControlErrorKey, [Hex(exception.HResult)]),
            TimeoutException => format(TimeoutKey, []),
            UnauthorizedAccessException => format(AccessDeniedKey, []),
            _ => format(OtherKey, [exception.GetType().Name, Hex(exception.HResult)]),
        };
    }

    private static string Hex(int hresult) => hresult.ToString("X8", CultureInfo.InvariantCulture);
}
