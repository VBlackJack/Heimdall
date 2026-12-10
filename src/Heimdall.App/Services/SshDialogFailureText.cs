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

using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// The sentence a key-management dialog shows when an operation throws: a classified
/// connection, authentication or host-key failure in the user's language, or a fixed sentence
/// for anything else. Never the exception's own message, which is library text in English and
/// can name a host, a path or an account.
/// </summary>
public static class SshDialogFailureText
{
    /// <summary>Returns the localized sentence for an exception caught by a dialog.</summary>
    /// <param name="ex">The caught exception.</param>
    /// <param name="localizer">The active catalogue.</param>
    /// <param name="targetHost">
    /// The host the dialog talks to, or null when the dialog spans several hosts: the network
    /// failures that name a host then fall back to the plain connection failure sentence.
    /// </param>
    public static string Describe(Exception ex, LocalizationManager localizer, string? targetHost)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(localizer);

        return Describe(FailureClassifier.Classify(ex), localizer, targetHost);
    }

    /// <summary>
    /// Returns the localized sentence for a failure a service already classified, or the plain
    /// connection failure sentence when the service kept none.
    /// </summary>
    public static string ForConnectionFailure(SshFailureInfo? failure, LocalizationManager localizer, string? targetHost)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return failure is null
            ? localizer[SshDialogLocaleKeys.ConnectionFailed]
            : Describe(failure, localizer, targetHost);
    }

    /// <summary>Returns the localized sentence for a classified failure.</summary>
    public static string Describe(SshFailureInfo failure, LocalizationManager localizer, string? targetHost)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(localizer);

        switch (failure.Code)
        {
            // Their message is the exception's own text, handed to a template as its argument.
            case SshFailureCode.Unknown:
            case SshFailureCode.KeyFileNotFound:
                return localizer[SshDialogLocaleKeys.OperationFailed];

            case SshFailureCode.NetworkRefused or SshFailureCode.NetworkTimedOut or SshFailureCode.NetworkReset
                when string.IsNullOrWhiteSpace(targetHost):
                return localizer[SshDialogLocaleKeys.ConnectionFailed];

            default:
                return SshFailureLocalizer.Localize(failure, localizer, targetHost ?? string.Empty).Message;
        }
    }

    /// <summary>The fixed sentence for a failure that carries a remote or library message.</summary>
    public static string Fixed(LocalizationManager localizer, bool connectionFailed)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer[connectionFailed ? SshDialogLocaleKeys.ConnectionFailed : SshDialogLocaleKeys.OperationFailed];
    }

    /// <summary>
    /// The log line detail for a caught exception: its types, codes and top frame, never its text.
    /// </summary>
    public static string LogDetail(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ExceptionLogText.Describe(ex);
    }
}

/// <summary>Locale keys of <see cref="SshDialogFailureText"/>.</summary>
internal static class SshDialogLocaleKeys
{
    internal const string OperationFailed = "SshDialogOperationFailed";

    internal const string ConnectionFailed = "ErrorConnectionFailed";
}
