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
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.Core.Configuration;
using Heimdall.TestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// A test of this assembly cannot start the product on the user's data.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class ProductIsolationGuardTests
{
    private const string OnStartupMember = "protected override async void OnStartup(StartupEventArgs e)";
    private const string SwitchCondition = "if (SuppressProductLifecycle)";
    private const string StartupOpening = "{base.OnStartup(e);if(SuppressProductLifecycle){return;}";

    // This file spells the refused forms as samples, and the shared file is the one that arms.
    private static readonly string[] ExemptFileNames =
    [
        "ProductIsolationGuardTests.cs",
        "ProductIsolation.cs",
    ];

    // Switching the startup back on, or moving the data root. The one accepted call is the
    // relative path the resolver refuses.
    private static readonly Regex UndoingForms = new(
        @"SuppressProductLifecycle\s*=\s*false|\bUseDataRoot\s*\((?!\s*""relative""\s*\))",
        RegexOptions.CultureInvariant);

    [Fact]
    public void TheTestProcess_IsIsolated_BeforeAnyTestRuns()
    {
        AssertIsolated();
    }

    [Fact]
    public void BuildingTheApplicationAndPumping_WithoutTouchingTheSwitch_DoesNotStartTheProduct()
    {
        // These come first so that, with the protection removed, the test fails here instead of
        // starting the application.
        AssertIsolated();
        AssertStartupHonoursTheSwitch();

        RunOnStaThread(() =>
        {
            Assert.Null(Application.Current);
            App application = new();
            try
            {
                application.InitializeComponent();
                ShutdownMode shutdownMode = application.ShutdownMode;
                int startupCount = 0;
                application.Startup += (_, _) => startupCount++;

                DispatcherFrame frame = new();
                _ = application.Dispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);

                // The event is raised by the base startup, so the override really ran.
                Assert.Equal(1, startupCount);
                Assert.Null(application.Services);
                // The product startup switches to explicit shutdown before anything else.
                Assert.Equal(shutdownMode, application.ShutdownMode);
                // No splash.
                Assert.Empty(application.Windows);
            }
            finally
            {
                ResetApplicationSingleton();
            }
        });
    }

    [Fact]
    public void NoTestUndoesTheIsolation()
    {
        string root = ViewSource.RepoRoot();
        string tests = Path.Combine(root, "tests");
        List<string> walked = TestSourceFiles(tests);

        // A walk that stopped at the top folder, or found nothing, must not pass.
        Assert.Contains(
            Path.Combine(tests, "Heimdall.App.Tests", "Views", "EmbeddedRdp", "ViewSource.cs"),
            walked);

        List<string> offenders = [];
        foreach (string path in walked)
        {
            if (ExemptFileNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            // The whole text and not line by line: a statement can be split over two lines.
            string text = File.ReadAllText(path);
            foreach (Match match in UndoingForms.Matches(text))
            {
                int number = text.AsSpan(0, match.Index).Count('\n') + 1;
                offenders.Add($"{Path.GetRelativePath(root, path)}:{number}: {match.Value}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "These lines undo the isolation of the test process:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("App.SuppressProductLifecycle = false;", true)]
    [InlineData("Heimdall.App.App.SuppressProductLifecycle=false;", true)]
    [InlineData("App.SuppressProductLifecycle =\r\n    false;", true)]
    [InlineData("ApplicationDataPathResolver.UseDataRoot(folder);", true)]
    [InlineData("ApplicationDataPathResolver.UseDataRoot(\"C:\\\\data\");", true)]
    [InlineData("ApplicationDataPathResolver.UseDataRoot(\r\n    folder);", true)]
    [InlineData("App.SuppressProductLifecycle = true;", false)]
    [InlineData("App.SuppressProductLifecycle = suppressedBefore;", false)]
    [InlineData("ApplicationDataPathResolver.UseDataRoot(\"relative\")", false)]
    public void TheRule_RefusesWhatUndoesTheIsolation(string source, bool refused)
    {
        Assert.Equal(refused, UndoingForms.IsMatch(source));
    }

    private static void AssertIsolated()
    {
        Assert.True(App.SuppressProductLifecycle, "The product startup is not switched off.");

        string real = ApplicationDataPathResolver.ResolveFromLocalApplicationData(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        string resolved = ApplicationDataPathResolver.Resolve();

        Assert.False(
            string.Equals(real, resolved, StringComparison.OrdinalIgnoreCase),
            "The data root is the user's own.");
        Assert.Equal(ProductIsolation.DataRoot, resolved);
        Assert.Equal(
            Path.Combine(ProductIsolation.DataRoot, ApplicationDataPathResolver.TwinShellFolderName),
            ApplicationDataPathResolver.ResolveTwinShellDirectory());
    }

    private static void AssertStartupHonoursTheSwitch()
    {
        // Read from the source: without the check, building the application would start the
        // product, and the caller must fail without doing that.
        string startup = Logic("App.xaml.cs", OnStartupMember);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(startup, SwitchCondition),
            "OnStartup does not consult the switch.");

        string compact = string.Concat(
            startup.SkipWhile(c => c != '{').Where(c => !char.IsWhiteSpace(c)));
        Assert.StartsWith(StartupOpening, compact, StringComparison.Ordinal);
    }

    /// <summary>One method of an App source file, with comments and literals blanked.</summary>
    private static string Logic(string relativePath, string signature)
        => ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(ReadAppSource(relativePath)), signature);

    private static string ReadAppSource(string relativePath)
    {
        string full = Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", relativePath);
        Assert.True(File.Exists(full), $"Source not found: {full}");
        return File.ReadAllText(full);
    }

    /// <summary>
    /// The test sources. Build output folders are pruned, not filtered afterwards: they are huge.
    /// </summary>
    private static List<string> TestSourceFiles(string directory)
    {
        List<string> files = [.. Directory.EnumerateFiles(directory, "*.cs")];
        foreach (string child in Directory.EnumerateDirectories(directory))
        {
            string name = Path.GetFileName(child);
            if (string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            files.AddRange(TestSourceFiles(child));
        }

        return files;
    }

    private static void ResetApplicationSingleton()
    {
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(Application).GetField("_appInstance", flags)!.SetValue(null, null);
        typeof(Application).GetField("_appCreatedInThisAppDomain", flags)!.SetValue(null, false);
        typeof(Application).GetField("_isShuttingDown", flags)!.SetValue(null, false);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }
}
