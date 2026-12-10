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

namespace Heimdall.Core.Updates;

/// <summary>
/// Tags the integrity failures of an update download with a fixed reason, so the log can say
/// which one happened without reading the exception's message.
/// </summary>
/// <remarks>
/// The exceptions stay plain <see cref="InvalidOperationException"/>: callers and tests catch
/// that type. The reason travels in <see cref="Exception.Data"/> under <see cref="ReasonKey"/>.
/// </remarks>
public static class UpdateVerificationFailures
{
    /// <summary>The <see cref="Exception.Data"/> key that holds the reason.</summary>
    public const string ReasonKey = "Heimdall.UpdateVerificationReason";

    /// <summary>The release publishes no SHA-256 checksum for the installer.</summary>
    public const string ChecksumMissing = "checksum-missing";

    /// <summary>The downloaded installer does not hash to the published checksum.</summary>
    public const string ChecksumMismatch = "checksum-mismatch";

    /// <summary>An <see cref="InvalidOperationException"/> carrying <paramref name="reason"/>.</summary>
    /// <param name="message">What the caller sees; it is never written to the log.</param>
    /// <param name="reason">One of the reason constants of this class.</param>
    public static InvalidOperationException Tagged(string message, string reason)
    {
        InvalidOperationException failure = new(message);
        failure.Data[ReasonKey] = reason;
        return failure;
    }

    /// <summary>The reason an exception was tagged with, or null.</summary>
    /// <param name="failure">The exception to read.</param>
    public static string? ReasonOf(Exception failure) =>
        failure.Data.Contains(ReasonKey) ? failure.Data[ReasonKey] as string : null;
}
