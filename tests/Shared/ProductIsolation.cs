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
using System.Runtime.CompilerServices;
using Heimdall.Core.Configuration;

namespace Heimdall.TestSupport;

/// <summary>
/// Isolates a test process that references the application from the user's product: the startup
/// is switched off and the data directory is a temporary one.
/// </summary>
/// <remarks>
/// <para><b>Why a module initializer.</b> It runs before any code of the test assembly, so no test
/// can build the application earlier. WPF queues the startup in the application's constructor, and
/// the first test that pumps a dispatcher would run it on the user's data folder.</para>
/// <para><b>Why both halves.</b> The switch stops the startup. The redirected root covers any code
/// that resolves the data folder without the startup, and it cannot be cleared since the resolver
/// has no reset.</para>
/// <para>Static state is not inherited by the real executable an end-to-end test launches.</para>
/// </remarks>
internal static class ProductIsolation
{
    private const string DataRootPrefix = "Heimdall.TestDataRoot.";

    /// <summary>The data root of this test process. The path is computed, not created.</summary>
    internal static string DataRoot { get; } =
        Path.Combine(Path.GetTempPath(), DataRootPrefix + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Switches the startup off and redirects the data root. Nothing is caught here: a process
    /// that could not be isolated must run no test. No thread is started either, since joining one
    /// from a module initializer hangs the test host.
    /// </summary>
    [ModuleInitializer]
    internal static void Arm()
    {
        Heimdall.App.App.SuppressProductLifecycle = true;
        ApplicationDataPathResolver.UseDataRoot(DataRoot);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveDataRoot();
    }

    private static void RemoveDataRoot()
    {
        try
        {
            if (Directory.Exists(DataRoot))
            {
                Directory.Delete(DataRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a left-over folder in the temp folder costs nothing, while an unhandled
            // exception at process exit would crash the test host.
        }
    }
}
