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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views.Tools;

namespace Heimdall.App.Tests;

/// <summary>
/// Every tool view that writes its texts from code writes them again when the language changes
/// while it is open, and lets go of the localizer when it closes.
/// </summary>
/// <remarks>
/// The views are read as source, so that a new tool is held to the rule without being listed.
/// </remarks>
public sealed class ToolViewLanguageSubscriptionGuardTests
{
    // The number of views that wrote their texts from code when this guard was written. A lower
    // count means the guard no longer finds what it reads.
    private const int MinimumViewsRead = 41;

    // Same purpose for the views that hold a route selector.
    private const int MinimumRouteSelectorViews = 17;

    [Fact]
    public void EveryViewThatWritesItsTexts_WritesThemAgainOnALanguageChange()
    {
        string directory = Path.Combine(ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools");
        List<string> failures = [];
        int read = 0;
        int withRouteSelector = 0;

        foreach (string path in Directory.EnumerateFiles(directory, "*View.xaml.cs").Order(StringComparer.Ordinal))
        {
            string logic = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(path));
            if (!logic.Contains("void ApplyLocalization(", StringComparison.Ordinal))
            {
                continue;
            }

            read++;
            string file = Path.GetFileName(path);

            if (!logic.Contains("LocaleChanged += OnLocaleChanged;", StringComparison.Ordinal))
            {
                failures.Add($"{file}: does not listen for a language change");
            }

            // Looked for in Dispose: Initialize also unsubscribes, before it subscribes again.
            const string dispose = "public void Dispose()";
            if (!logic.Contains(dispose, StringComparison.Ordinal)
                || !ViewSource.HandlerBody(logic, dispose)
                    .Contains("LocaleChanged -= OnLocaleChanged;", StringComparison.Ordinal))
            {
                failures.Add($"{file}: never stops listening for a language change");
            }

            const string handler = "private void OnLocaleChanged(";
            if (!logic.Contains(handler, StringComparison.Ordinal)
                || !ReachesApplyLocalization(ViewSource.HandlerBody(logic, handler)))
            {
                failures.Add($"{file}: a language change does not reach ApplyLocalization");
            }

            if (HoldsARouteSelector(file))
            {
                withRouteSelector++;
                if (!logic.Contains("_routeSelector?.Relocalize();", StringComparison.Ordinal))
                {
                    failures.Add($"{file}: the route selector keeps the labels of the previous language");
                }
            }
        }

        Assert.True(read >= MinimumViewsRead, $"Only {read} views were read.");
        Assert.True(
            withRouteSelector >= MinimumRouteSelectorViews,
            $"Only {withRouteSelector} views were found with a route selector.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Called in the handler, or posted by it to the view's dispatcher, by name or as a step of
    /// a posted block.
    /// </summary>
    private static bool ReachesApplyLocalization(string handler) =>
        ViewSource.IsStatementOfTheMethodBody(handler, "ApplyLocalization();")
        || ViewSource.IsStatementOfTheMethodBody(handler, "Dispatcher.BeginInvoke(ApplyLocalization);")
        || PostsABlockThatCallsIt(handler);

    private static bool PostsABlockThatCallsIt(string handler)
    {
        const string posted = "Dispatcher.BeginInvoke(() =>";
        if (!ViewSource.IsStatementOfTheMethodBody(handler, posted))
        {
            return false;
        }

        string fromPost = handler[handler.IndexOf(posted, StringComparison.Ordinal)..];
        return fromPost[posted.Length..].TrimStart().StartsWith('{')
            && ViewSource.IsStatementOfTheMethodBody(FirstBlock(fromPost), "ApplyLocalization();");
    }

    /// <summary>The text up to the brace that closes the first one opened.</summary>
    private static string FirstBlock(string logic)
    {
        int depth = 0;
        for (int index = logic.IndexOf('{'); index < logic.Length; index++)
        {
            depth += logic[index] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return logic[..(index + 1)];
            }
        }

        return logic;
    }

    /// <summary>Asked of the compiled view, which declares the selector it keeps as a field.</summary>
    private static bool HoldsARouteSelector(string file)
    {
        string name = "Heimdall.App.Views.Tools." + file[..^".xaml.cs".Length];
        Type view = typeof(GatewayRouteSelector).Assembly.GetType(name, throwOnError: true)!;
        return view.GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Any(field => field.FieldType == typeof(GatewayRouteSelector));
    }
}
