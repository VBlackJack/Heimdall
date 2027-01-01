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

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A fact about Windows behaviour: an external editor that is a Windows program, a Windows
/// path, or a file that cannot be deleted while it is open. Skipped on any other system.
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    internal const string SkipReason = "Needs Windows.";

    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = SkipReason;
        }
    }
}

/// <summary>The theory form of <see cref="WindowsFactAttribute"/>.</summary>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = WindowsFactAttribute.SkipReason;
        }
    }
}
