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
using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>
/// Boundary tests for the Include guards of <see cref="OpenSshConfigParser.ParseFile"/>. The limits are
/// written as literals on purpose: a test that reads the production constant moves with it and proves nothing.
/// File-level reparse filters (a symbolic link as the included file itself) need a privilege a plain test run
/// does not have and are not covered here; directory junctions, which need none, are.
/// </summary>
public sealed class OpenSshConfigIncludeGuardTests : IDisposable
{
    private const int TwoMebibytes = 2 * 1024 * 1024;

    private readonly List<string> _directories = [];
    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        // A junction is removed on its own first: a recursive delete must never follow it.
        foreach (var junction in _junctions)
        {
            try
            {
                Directory.Delete(junction, recursive: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        foreach (var directory in _directories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    [Fact]
    public void ParseFile_IncludeDepthFour_IsExpandedAndItsOwnIncludeIsPassedThrough()
    {
        var root = NewDirectory();
        for (var level = 0; level <= 5; level++)
        {
            var include = level < 5 ? $"Include f{level + 1}.conf\n" : string.Empty;
            File.WriteAllText(
                Path.Combine(root, $"f{level}.conf"),
                include + $"Host h{level}\n    HostName 10.0.0.{level}\n");
        }

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "f0.conf"), root);

        Assert.Equal(["h0", "h1", "h2", "h3", "h4"], result.Candidates.Select(c => c.Alias).OrderBy(a => a, StringComparer.Ordinal).ToArray());
        var passedThrough = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeDirectiveIgnored);
        Assert.Equal("f5.conf", passedThrough.Context);
        Assert.Equal(1, passedThrough.LineNumber);
        Assert.Equal("f4.conf", Path.GetFileName(passedThrough.SourceFile));
    }

    [Fact]
    public void ParseFile_ThirtyTwoIncludedFiles_AreAllAccepted()
    {
        var root = WriteNumberedFiles(32);

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal(32, result.Candidates.Count);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
    }

    [Fact]
    public void ParseFile_TheThirtyThirdIncludedFile_IsRefusedAndReported()
    {
        var root = WriteNumberedFiles(33);

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal(32, result.Candidates.Count);
        Assert.DoesNotContain(result.Candidates, c => c.Alias == "n33");
        var refused = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, refused.Level);
        Assert.Equal(1, refused.LineNumber);
        Assert.Equal("conf.d/*.conf", refused.Context);
        Assert.Null(refused.SourceFile);
    }

    [Fact]
    public void ParseFile_RootAndIncludeTotallingTwoMebibytes_AreAccepted()
    {
        var root = NewDirectory();
        var half = TwoMebibytes / 2;
        File.WriteAllText(
            Path.Combine(root, "config"),
            PadTo("Include inc.conf\nHost rootbig\n    HostName 10.0.0.1\n", half),
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(root, "inc.conf"),
            PadTo("Host incbig\n    HostName 10.0.0.2\n", TwoMebibytes - half),
            new UTF8Encoding(false));

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal(["incbig", "rootbig"], result.Candidates.Select(c => c.Alias).OrderBy(a => a, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
    }

    [Fact]
    public void ParseFile_RootAndIncludeOneByteOverTwoMebibytes_RefusesTheInclude()
    {
        var root = NewDirectory();
        var half = TwoMebibytes / 2;
        File.WriteAllText(
            Path.Combine(root, "config"),
            PadTo("Include inc.conf\nHost rootbig\n    HostName 10.0.0.1\n", half),
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(root, "inc.conf"),
            PadTo("Host incbig\n    HostName 10.0.0.2\n", TwoMebibytes - half + 1),
            new UTF8Encoding(false));

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal("rootbig", Assert.Single(result.Candidates).Alias);
        var refused = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
        Assert.Equal("inc.conf", refused.Context);
    }

    [Fact]
    public void ParseFile_RootLargerThanTwoMebibytes_Throws()
    {
        var root = NewDirectory();
        File.WriteAllText(
            Path.Combine(root, "config"),
            PadTo("Host big\n    HostName 10.0.0.1\n", TwoMebibytes + 1),
            new UTF8Encoding(false));

        Assert.Throws<IOException>(() => OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root));
    }

    [Fact]
    public void ParseFile_IncludeThroughARealDirectory_IsExpanded()
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "real"));
        File.WriteAllText(Path.Combine(root, "real", "r.conf"), "Host realhost\n    HostName 10.0.0.1\n");
        File.WriteAllText(Path.Combine(root, "config"), "Include real/*.conf\n");

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal("realhost", Assert.Single(result.Candidates).Alias);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
    }

    [Fact]
    public void ParseFile_IncludeThroughAJunctionUnderTheRoot_IsRefused()
    {
        var root = NewDirectory();
        var outside = NewDirectory();
        File.WriteAllText(Path.Combine(outside, "o.conf"), "Host escaped\n    HostName 10.9.9.1\n");
        CreateJunction(Path.Combine(root, "linked"), outside);
        File.WriteAllText(Path.Combine(root, "config"), "Include linked/*.conf\n");

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Empty(result.Candidates);
        var refused = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
        Assert.Equal("linked/*.conf", refused.Context);
    }

    [Fact]
    public void ParseFile_IncludeBelowAJunctionAncestor_IsRefused()
    {
        var root = NewDirectory();
        var outside = NewDirectory();
        Directory.CreateDirectory(Path.Combine(outside, "sub"));
        File.WriteAllText(Path.Combine(outside, "sub", "s.conf"), "Host escapedsub\n    HostName 10.9.9.2\n");
        CreateJunction(Path.Combine(root, "linked"), outside);
        File.WriteAllText(Path.Combine(root, "config"), "Include linked/sub/*.conf\n");

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Empty(result.Candidates);
        Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
    }

    [Theory]
    [InlineData("//server/share/x.conf")]
    [InlineData("../outside.conf")]
    public void ParseFile_IncludeOfANetworkPathOrOutsideTheRoot_IsRefusedAndReported(string pattern)
    {
        var root = NewDirectory();
        File.WriteAllText(Path.Combine(root, "config"), $"# first\nInclude {pattern}\nHost safe\n    HostName 10.0.0.1\n");

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        Assert.Equal("safe", Assert.Single(result.Candidates).Alias);
        var refused = Assert.Single(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.IncludeRefused);
        Assert.Equal(OpenSshDiagnosticLevel.Warning, refused.Level);
        Assert.Equal(2, refused.LineNumber);
        Assert.Equal(pattern, refused.Context);
    }

    [Theory]
    [InlineData("missing/*.conf")]
    [InlineData("present/*.nomatch")]
    public void ParseFile_IncludeThatMatchesNothing_IsReportedAsInformation(string pattern)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "present"));
        File.WriteAllText(Path.Combine(root, "config"), $"Include {pattern}\n");

        var result = OpenSshConfigParser.ParseFile(Path.Combine(root, "config"), root);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(OpenSshDiagnosticCode.IncludeNoMatch, diagnostic.Code);
        Assert.Equal(OpenSshDiagnosticLevel.Info, diagnostic.Level);
        Assert.Equal(pattern, diagnostic.Context);
    }

    private string WriteNumberedFiles(int count)
    {
        var root = NewDirectory();
        var confDirectory = Path.Combine(root, "conf.d");
        Directory.CreateDirectory(confDirectory);
        for (var number = 1; number <= count; number++)
        {
            var name = number.ToString("D2", CultureInfo.InvariantCulture);
            File.WriteAllText(
                Path.Combine(confDirectory, $"f{name}.conf"),
                $"Host n{name}\n    HostName 10.0.1.{number}\n");
        }

        File.WriteAllText(Path.Combine(root, "config"), "Include conf.d/*.conf\n");
        return root;
    }

    private string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "heimdall-l6-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directories.Add(path);
        return path;
    }

    /// <summary>Pads ASCII content with one trailing comment line so the file is exactly this many bytes.</summary>
    private static string PadTo(string content, int totalBytes)
    {
        var padding = totalBytes - content.Length;
        Assert.True(padding >= 2, "The content is already larger than the requested size.");
        return content + "#" + new string('x', padding - 1);
    }

    private void CreateJunction(string link, string target)
    {
        // Directory.CreateSymbolicLink needs developer mode or elevation; a junction does not, which
        // is exactly why it is the reachable form of this defect.
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;

        process.WaitForExit(30_000);
        Assert.True(Directory.Exists(link), $"Could not create a junction at {link}.");
        _junctions.Add(link);
    }
}
