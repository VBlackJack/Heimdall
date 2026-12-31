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

using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace TwinShell.Persistence.Seeding;

/// <summary>
/// A content hash of the shipped seed files: their names and bytes, in ordinal name order.
/// </summary>
/// <remarks>
/// The name is part of the hash so that renaming a file is a change, and each name and body
/// is length-prefixed so that moving bytes from one file to the next is one too.
/// </remarks>
public static class SeedCatalogueHash
{
    /// <summary>
    /// How many seed files are read at once. An installer rewrites them all, and a scanner that
    /// inspects each new file on open makes a one-by-one read of the set take seconds.
    /// </summary>
    private const int MaxParallelReads = 8;

    /// <summary>
    /// Returns the lower-case hexadecimal SHA-256 of <paramref name="filePaths"/>.
    /// </summary>
    /// <param name="filePaths">The seed files; their order does not matter.</param>
    public static string Compute(IEnumerable<string> filePaths)
        => Compute(filePaths, File.ReadAllBytes);

    /// <summary>
    /// Returns the hash of <paramref name="filePaths"/> reading each file through
    /// <paramref name="readAllBytes"/>, which is how a test counts the reads. It is called from
    /// several threads at once.
    /// </summary>
    public static string Compute(IEnumerable<string> filePaths, Func<string, byte[]> readAllBytes)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(readAllBytes);

        string[] ordered = filePaths.OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
        byte[][] bodies = ReadAll(ordered, readAllBytes);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int index = 0; index < ordered.Length; index++)
        {
            AppendBlock(hash, Encoding.UTF8.GetBytes(Path.GetFileName(ordered[index])));
            AppendBlock(hash, bodies[index]);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static byte[][] ReadAll(string[] paths, Func<string, byte[]> readAllBytes)
    {
        byte[][] bodies = new byte[paths.Length][];
        try
        {
            Parallel.For(
                0,
                paths.Length,
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads },
                index => bodies[index] = readAllBytes(paths[index]));
        }
        catch (AggregateException ex)
        {
            // Callers catch the reader's own exception types, as a one-by-one read threw them.
            ExceptionDispatchInfo.Throw(ex.InnerExceptions[0]);
        }

        return bodies;
    }

    private static void AppendBlock(IncrementalHash hash, byte[] block)
    {
        hash.AppendData(BitConverter.GetBytes((long)block.Length));
        hash.AppendData(block);
    }
}
