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
using System.Text;
using Heimdall.App.Services.Handlers;

namespace Heimdall.App.Tests;

/// <summary>
/// What the Plink retry gate knows about a key file: certainly not a PuTTY key, or no verdict.
/// </summary>
public sealed class PlinkKeyFileFormatTests : IDisposable
{
    private const string PuttyHeader = "PuTTY-User-Key-File-3: ssh-ed25519\r\nEncryption: none\r\n";
    private const string OpenSshHeader = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n";

    private readonly string _directory;

    public PlinkKeyFileFormatTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"heimdall-keyfmt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary directory is not worth failing a test over.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    [Fact]
    public void AnOpenSshKey_IsKnownNotToBePutty()
    {
        Assert.True(PlinkKeyFileFormat.IsKnownNotPutty(Write(Encoding.ASCII.GetBytes(OpenSshHeader))));
    }

    [Fact]
    public void APuttyKey_IsNotKnownNotToBePutty()
    {
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Write(Encoding.ASCII.GetBytes(PuttyHeader))));
    }

    [Fact]
    public void APuttyKeyAfterAByteOrderMark_IsNotKnownNotToBePutty()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] body = [.. bom, .. Encoding.ASCII.GetBytes(PuttyHeader)];

        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Write(body)));
    }

    [Fact]
    public void AnEmptyFile_GivesNoVerdict()
    {
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Write([])));
    }

    [Fact]
    public void AFileShorterThanTheHeader_GivesNoVerdict()
    {
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Write(Encoding.ASCII.GetBytes("PuTTY-User"))));
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Write(Encoding.ASCII.GetBytes("short"))));
    }

    [Fact]
    public void AMissingFile_GivesNoVerdict()
    {
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(Path.Combine(_directory, "absent.key")));
    }

    [Fact]
    public void ADirectory_GivesNoVerdict()
    {
        Assert.False(PlinkKeyFileFormat.IsKnownNotPutty(_directory));
    }

    private string Write(byte[] content)
    {
        string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".key");
        File.WriteAllBytes(path, content);
        return path;
    }
}
