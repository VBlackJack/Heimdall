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
using Heimdall.Sftp;

namespace Heimdall.App.Services;

/// <summary>
/// Copies one local file through a temporary file beside the target, so the target is either the
/// complete new content or what it was before.
/// </summary>
internal static class LocalFileCopy
{
    /// <summary>Copies a file, replacing an existing target only when asked to.</summary>
    public static void Copy(string sourcePath, string targetPath, bool overwrite)
    {
        string tempPath = AtomicLocalFile.CreateTempPath(targetPath);
        try
        {
            File.Copy(sourcePath, tempPath);
            if (overwrite && File.Exists(targetPath))
            {
                AtomicLocalFile.Replace(tempPath, targetPath);
            }
            else
            {
                AtomicLocalFile.Commit(tempPath, targetPath, overwrite: false);
            }
        }
        catch
        {
            Discard(tempPath);
            throw;
        }
    }

    private static void Discard(string tempPath)
    {
        // The staged file takes the source's attributes, and a read-only one cannot be deleted.
        if (File.Exists(tempPath))
        {
            File.SetAttributes(tempPath, FileAttributes.Normal);
        }

        AtomicLocalFile.Rollback(tempPath);
    }
}
