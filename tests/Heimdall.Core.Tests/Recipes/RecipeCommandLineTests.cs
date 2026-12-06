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
using Heimdall.Core.Recipes;

namespace Heimdall.Core.Tests.Recipes;

/// <summary>The command line of a recipe process must read back, through the Windows parser, as exactly the given arguments.</summary>
public sealed class RecipeCommandLineTests
{
    private const string ProgramWithSpaces = @"C:\Program Files\Some Tool\tool.exe";

    [Theory]
    [InlineData("a b")]
    [InlineData("\"q\"")]
    [InlineData("x\\")]
    [InlineData("\\\\\"")]
    [InlineData("")]
    [InlineData("a\\b c")]
    [InlineData("a b\\")]
    [InlineData("a b\\\\")]
    [InlineData("plain")]
    [InlineData("tab\there")]
    public void AnArgument_ReadsBackThroughTheWindowsParser_Unchanged(string argument)
    {
        string[] expected = [ProgramWithSpaces, "first", argument, "last"];

        string line = RecipeCommandLine.Build(ProgramWithSpaces, ["first", argument, "last"]);

        Assert.Equal(expected, ParseWithWindows(line));
    }

    [Fact]
    public void TheProgramPathIsTheFirstToken_AlwaysInQuotes()
    {
        Assert.Equal("\"C:\\tools\\a.exe\" /x", RecipeCommandLine.Build(@"C:\tools\a.exe", ["/x"]));
    }

    [Fact]
    public void NoArgument_GivesTheQuotedProgramAlone()
    {
        Assert.Equal("\"C:\\tools\\a.exe\"", RecipeCommandLine.Build(@"C:\tools\a.exe", []));
    }

    [Fact]
    public void AnArgumentWithANulCharacter_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => RecipeCommandLine.Build(@"C:\tools\a.exe", ["a\0b"]));
    }

    private static string[] ParseWithWindows(string commandLine)
    {
        IntPtr list = CommandLineToArgvW(commandLine, out int count);
        Assert.NotEqual(IntPtr.Zero, list);
        try
        {
            string[] result = new string[count];
            for (int i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size))!;

            return result;
        }
        finally
        {
            _ = LocalFree(list);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
