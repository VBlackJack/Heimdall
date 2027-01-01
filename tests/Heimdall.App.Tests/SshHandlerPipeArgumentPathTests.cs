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

using System.Runtime.InteropServices;
using Heimdall.App.Services.Handlers;

namespace Heimdall.App.Tests;

/// <summary>
/// The Plink pipe command line is read by Windows argument rules, not by a shell: a dollar sign or
/// a backtick in a path must reach Plink without an added backslash.
/// </summary>
public sealed class SshHandlerPipeArgumentPathTests
{
    [Theory]
    [InlineData(@"C:\Keys\svc$x\id.ppk")]
    [InlineData(@"C:\Keys\a`b\id.ppk")]
    public void BuildPipeModeArguments_KeyPathReachesPlinkWithoutShellEscapes(string keyPath)
    {
        string[] argv = Split(Build(keyPath: keyPath));

        Assert.Equal(keyPath, Collapse(ValueAfter(argv, "-i")));
    }

    // Windows does not collapse a doubled leading pair: it opens no share through four backslashes.
    [Fact]
    public void BuildPipeModeArguments_ShareKeyPathKeepsItsTwoLeadingBackslashes()
    {
        const string path = @"\\nas\keys$\id.ppk";

        string value = ValueAfter(Split(Build(keyPath: path)), "-i");

        Assert.StartsWith(@"\\", value, StringComparison.Ordinal);
        Assert.NotEqual('\\', value[2]);
        Assert.Equal(path[2..], Collapse(value[2..]));
    }

    [Fact]
    public void BuildPipeModeArguments_AgentKeyFilePathReachesPlinkWithoutShellEscapes()
    {
        const string path = @"C:\Temp\u$er\agent.pub";

        string[] argv = Split(Build(agentPublicKeyFilePath: path));

        Assert.Equal(path, Collapse(ValueAfter(argv, "-i")));
    }

    [Fact]
    public void BuildPipeModeArguments_PasswordFilePathReachesPlinkWithoutShellEscapes()
    {
        const string path = @"C:\Temp\u$er\heimdall pw.txt";

        string[] argv = Split(Build(passwordFilePath: path));

        Assert.Equal(path, Collapse(ValueAfter(argv, "-pwfile")));
    }

    private static string Build(
        string? keyPath = null,
        string? agentPublicKeyFilePath = null,
        string? passwordFilePath = null) => SshHandler.BuildPipeModeArguments(
            keyPath,
            compression: false,
            agentForwarding: false,
            x11Forwarding: false,
            port: 22,
            target: "user@example.com",
            hostKeyFingerprint: "SHA256:abc123",
            passwordFilePath: passwordFilePath,
            agentPublicKeyFilePath: agentPublicKeyFilePath);

    private static string ValueAfter(string[] argv, string option) => argv[Array.IndexOf(argv, option) + 1];

    // The builder keeps doubling the backslashes inside a path, which Windows file APIs read as
    // one separator. Only that doubling is undone here, so any other added character still
    // fails the comparison.
    private static string Collapse(string value) => value.Replace(@"\\", @"\", StringComparison.Ordinal);

    private static string[] Split(string arguments)
    {
        nint argv = CommandLineToArgvW("plink.exe " + arguments, out int count);
        Assert.NotEqual(0, argv);
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size))!;
            }

            return result;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
