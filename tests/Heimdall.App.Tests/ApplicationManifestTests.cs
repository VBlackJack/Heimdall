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
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Heimdall.App.Tests;

/// <summary>
/// The embedded remote desktop control delay-loads TaskDialogIndirect, which only exists in
/// version 6 of the common controls. Without an application manifest the process binds version
/// 5.82 and dies with 0xc06d007f when the control shows a task dialog.
/// </summary>
public sealed class ApplicationManifestTests
{
    private const string ControlsAssemblyName = "Microsoft.Windows.Common-Controls";
    private const string ControlsVersion = "6.0.0.0";
    private const string ControlsPublicKeyToken = "6595b64144ccf1df";
    private const string ManifestFileName = "app.manifest";
    private const string ExecutableFileName = "Heimdall.exe";

    private const uint LoadLibraryAsDataFile = 0x2;
    private const uint LoadLibraryAsImageResource = 0x20;
    private const int ManifestResourceId = 1;
    private const int ManifestResourceType = 24;

    [Fact]
    public void TheManifestFile_DeclaresCommonControlsVersion6_AndNothingThatChangesDpiOrCompatibility()
    {
        string path = Path.Combine(RepositoryRoot(), "src", "Heimdall.App", ManifestFileName);
        XDocument manifest = XDocument.Load(path);

        AssertCommonControlsDependency(manifest);

        XElement level = Assert.Single(manifest.Descendants(), e => e.Name.LocalName == "requestedExecutionLevel");
        Assert.Equal("asInvoker", (string?)level.Attribute("level"));

        // Two deliberate decisions are pinned here. No DPI element: WPF decides its own DPI
        // awareness and a manifest element would change it. No compatibility section: it would
        // change what native components see of the OS version, which is a separate change.
        string[] forbidden = ["dpiAware", "dpiAwareness", "compatibility"];
        Assert.DoesNotContain(manifest.Descendants(), e => forbidden.Contains(e.Name.LocalName));
    }

    [Fact]
    public void TheProject_ReferencesTheManifest()
    {
        string path = Path.Combine(RepositoryRoot(), "src", "Heimdall.App", "Heimdall.App.csproj");
        XDocument project = XDocument.Load(path);

        XElement element = Assert.Single(project.Descendants("ApplicationManifest"));

        Assert.Equal(ManifestFileName, element.Value.Trim());
    }

    [Fact]
    public void TheBuiltExecutable_CarriesTheManifest()
    {
        string executable = Path.Combine(AppContext.BaseDirectory, ExecutableFileName);
        Assert.True(File.Exists(executable), $"The built application was not found next to the tests: {executable}");

        byte[] bytes = ReadManifestResource(executable);
        using MemoryStream stream = new(bytes);
        XDocument manifest = XDocument.Load(stream);

        AssertCommonControlsDependency(manifest);
    }

    private static void AssertCommonControlsDependency(XDocument manifest)
    {
        XElement dependency = Assert.Single(
            manifest.Descendants()
                .Where(e => e.Name.LocalName == "dependentAssembly")
                .SelectMany(e => e.Elements()),
            e => e.Name.LocalName == "assemblyIdentity"
                && (string?)e.Attribute("name") == ControlsAssemblyName);

        Assert.Equal(ControlsVersion, (string?)dependency.Attribute("version"));
        Assert.Equal(ControlsPublicKeyToken, (string?)dependency.Attribute("publicKeyToken"));
    }

    private static byte[] ReadManifestResource(string executable)
    {
        IntPtr module = LoadLibraryEx(executable, IntPtr.Zero, LoadLibraryAsDataFile | LoadLibraryAsImageResource);
        Assert.True(module != IntPtr.Zero, $"The executable could not be loaded as a resource image: {executable}");

        try
        {
            IntPtr resource = FindResource(module, new IntPtr(ManifestResourceId), new IntPtr(ManifestResourceType));
            Assert.True(resource != IntPtr.Zero, "The executable has no embedded application manifest.");

            uint size = SizeofResource(module, resource);
            IntPtr loaded = LoadResource(module, resource);
            IntPtr locked = LockResource(loaded);
            Assert.True(size > 0 && locked != IntPtr.Zero, "The embedded application manifest could not be read.");

            byte[] bytes = new byte[size];
            Marshal.Copy(locked, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadLibraryExW")]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindResourceW")]
    private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LockResource(IntPtr resource);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(IntPtr module, IntPtr resource);

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Heimdall.slnx")))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        throw new DirectoryNotFoundException($"Cannot find repository root from {AppContext.BaseDirectory}.");
    }
}
