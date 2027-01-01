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

namespace Heimdall.Rdp;

/// <summary>
/// A credential prompt was filled and Heimdall does not press its confirmation: none of its buttons
/// is a known one, the known one stayed disabled, or the user gave input after the password went
/// in, before a later scan could press it. Nothing was pressed.
/// </summary>
public sealed class UnrecognizedCredentialConfirmationException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public UnrecognizedCredentialConfirmationException()
        : base("The credential prompt has no recognised confirmation button.")
    {
    }
}
