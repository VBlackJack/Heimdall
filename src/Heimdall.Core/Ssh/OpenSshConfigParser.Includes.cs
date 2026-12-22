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

using System.Text;

namespace Heimdall.Core.Ssh;

public static partial class OpenSshConfigParser
{
    internal const int MaxIncludeDepth = 4;
    internal const int MaxIncludedFiles = 32;
    internal const int MaxTotalExpandedBytes = 2 * 1024 * 1024;
    internal const string IncludeScopeResetMarker = "\x1E__HEIMDALL_INCLUDE_SCOPE_RESET__";

    /// <summary>
    /// Reads and parses an OpenSSH config file from disk, safely expanding top-level and
    /// <c>Host *</c> <c>Include</c> directives (including glob patterns such as <c>config.d/*.conf</c>)
    /// with depth, file-count, size, ancestor-symlink, UNC/traversal, and cycle guards.
    /// </summary>
    public static OpenSshParseResult ParseFile(
        string configFilePath,
        string? userProfileOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);

        var fullRootFile = Path.GetFullPath(configFilePath);
        var rootDir = Path.GetDirectoryName(fullRootFile) ?? Directory.GetCurrentDirectory();
        var userProfile = string.IsNullOrWhiteSpace(userProfileOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userProfileOverride;

        var expanded = new StringBuilder();
        var state = new IncludeExpansionState(rootDir, userProfile) { CancellationToken = cancellationToken };
        ExpandFileRecursive(fullRootFile, depth: 0, state, expanded, isRoot: true, site: null);

        // The merged text ends with a newline, so the parser sees one trailing empty line.
        state.Origins.Add(state.Origins.Count > 0 ? state.Origins[^1] : new LineOrigin(null, 1));

        var parsed = Parse(expanded.ToString(), cancellationToken);
        return new OpenSshParseResult(parsed.Candidates, RemapDiagnostics(parsed.Diagnostics, state));
    }

    /// <summary>
    /// Maps each diagnostic raised on the merged text back to the file and line it came from,
    /// then appends the diagnostics raised while expanding Include directives.
    /// </summary>
    private static List<OpenSshImportDiagnostic> RemapDiagnostics(
        IReadOnlyList<OpenSshImportDiagnostic> parsedDiagnostics,
        IncludeExpansionState state)
    {
        var origins = state.Origins;
        var remapped = new List<OpenSshImportDiagnostic>(parsedDiagnostics.Count + state.IncludeDiagnostics.Count);
        foreach (var diagnostic in parsedDiagnostics)
        {
            var originIndex = diagnostic.LineNumber - 1;
            remapped.Add(originIndex >= 0 && originIndex < origins.Count
                ? diagnostic with { LineNumber = origins[originIndex].Line, SourceFile = origins[originIndex].File }
                : diagnostic);
        }

        remapped.AddRange(state.IncludeDiagnostics.Take(MaxDiagnostics));
        if (state.IncludeDiagnostics.Count > MaxDiagnostics)
        {
            remapped.Add(new OpenSshImportDiagnostic(
                OpenSshDiagnosticLevel.Warning,
                state.IncludeDiagnostics[MaxDiagnostics].LineNumber,
                OpenSshDiagnosticCode.DiagnosticLimitReached,
                SourceFile: state.IncludeDiagnostics[MaxDiagnostics].SourceFile));
        }
        return remapped;
    }

    private static void AppendOutputLine(
        StringBuilder output,
        IncludeExpansionState state,
        string text,
        LineOrigin origin)
    {
        output.Append(text).Append('\n');
        state.Origins.Add(origin);
    }

    private static void ExpandFileRecursive(
        string filePath,
        int depth,
        IncludeExpansionState state,
        StringBuilder output,
        bool isRoot,
        IncludeSite? site)
    {
        var canonical = Path.GetFullPath(filePath);
        if (!state.ActiveStack.Add(canonical))
        {
            return;
        }

        try
        {
            if (isRoot)
            {
                var rootInfo = new FileInfo(canonical);
                if (!rootInfo.Exists)
                {
                    throw new FileNotFoundException("OpenSSH config file not found.", canonical);
                }

                if (rootInfo.Length > MaxTotalExpandedBytes)
                {
                    throw new IOException($"OpenSSH config file exceeds maximum size of {MaxTotalExpandedBytes} bytes.");
                }
            }
            else
            {
                if (!File.Exists(canonical))
                {
                    return;
                }

                if (IsReparsePoint(canonical))
                {
                    state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                    return;
                }

                var info = new FileInfo(canonical);
                if (info.Length > MaxTotalExpandedBytes || state.TotalBytes + info.Length > MaxTotalExpandedBytes)
                {
                    state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                    return;
                }

                if (state.IncludedFileCount >= MaxIncludedFiles)
                {
                    state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                    return;
                }

                state.IncludedFileCount++;
            }

            var rawText = File.ReadAllText(canonical, Encoding.UTF8);
            var byteCount = Encoding.UTF8.GetByteCount(rawText);
            if (state.TotalBytes + byteCount > MaxTotalExpandedBytes)
            {
                if (isRoot)
                {
                    throw new IOException($"OpenSSH config file exceeds maximum size of {MaxTotalExpandedBytes} bytes.");
                }

                state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                return;
            }

            state.TotalBytes += byteCount;

            var currentDir = Path.GetDirectoryName(canonical) ?? state.RootDirectory;
            var lines = rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            var fileOrigin = isRoot ? null : canonical;
            var inMatchBlock = false;
            var inSpecificHostBlock = false;
            var inGlobalWildcardBlock = false;

            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                state.CancellationToken.ThrowIfCancellationRequested();
                var line = lines[lineIndex];
                var lineOrigin = new LineOrigin(fileOrigin, lineIndex + 1);
                var trimmed = StripComments(line).Trim();
                if (trimmed.Length > 0 && TrySplitDirective(trimmed, out var directive, out var value, out var wasQuoted))
                {
                    if (directive.Equals("match", StringComparison.OrdinalIgnoreCase))
                    {
                        inMatchBlock = true;
                        inSpecificHostBlock = false;
                        inGlobalWildcardBlock = false;
                        AppendOutputLine(output, state, line, lineOrigin);
                        continue;
                    }

                    if (directive.Equals("host", StringComparison.OrdinalIgnoreCase))
                    {
                        inMatchBlock = false;
                        var hostTokens = SplitHostPatterns(value, wasQuoted);
                        var isGlobalWildcard = hostTokens.Count == 1 && hostTokens[0] == "*";
                        inSpecificHostBlock = !isGlobalWildcard;
                        inGlobalWildcardBlock = isGlobalWildcard;
                        AppendOutputLine(output, state, line, lineOrigin);
                        continue;
                    }

                    if (directive.Equals("include", StringComparison.OrdinalIgnoreCase))
                    {
                        // Conditional Include inside Match or specific Host blocks (or beyond max depth)
                        // is passed through untouched so the parser emits IncludeDirectiveIgnored cleanly
                        // without corrupting Host/Match block scoping.
                        if (inMatchBlock || inSpecificHostBlock || depth >= MaxIncludeDepth)
                        {
                            AppendOutputLine(output, state, line, lineOrigin);
                            continue;
                        }

                        var capReached = false;
                        foreach (var pattern in SplitTokens(value))
                        {
                            state.CancellationToken.ThrowIfCancellationRequested();
                            var includeSite = new IncludeSite(fileOrigin, lineIndex + 1, pattern);
                            if (state.IncludedFileCount >= MaxIncludedFiles)
                            {
                                state.ReportInclude(includeSite, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                                capReached = true;
                                break;
                            }

                            foreach (var includedFile in ResolveIncludePattern(pattern, currentDir, state, includeSite))
                            {
                                if (state.IncludedFileCount >= MaxIncludedFiles)
                                {
                                    state.ReportInclude(includeSite, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
                                    capReached = true;
                                    break;
                                }

                                ExpandFileRecursive(includedFile, depth + 1, state, output, isRoot: false, includeSite);

                                // Isolate trailing Host/Match blocks after EACH included file so neither
                                // sibling files in a glob/multi-pattern Include nor subsequent lines in
                                // the parent file inherit a leaked Host/Match block. The synthetic line
                                // takes the origin of the Include line that caused it.
                                AppendOutputLine(
                                    output,
                                    state,
                                    inGlobalWildcardBlock ? "Host *" : IncludeScopeResetMarker,
                                    lineOrigin);
                            }

                            if (capReached)
                            {
                                break;
                            }
                        }

                        continue;
                    }
                }

                AppendOutputLine(output, state, line, lineOrigin);
            }
        }
        catch (IOException) when (!isRoot)
        {
            // Per OpenSSH ssh_config(5), unreadable or missing optional includes are ignored.
        }
        catch (UnauthorizedAccessException) when (!isRoot)
        {
            // Per OpenSSH ssh_config(5), unreadable optional includes are ignored.
        }
        finally
        {
            state.ActiveStack.Remove(canonical);
        }
    }

    private static IReadOnlyList<string> ResolveIncludePattern(
        string rawPattern,
        string currentDir,
        IncludeExpansionState state,
        IncludeSite site)
    {
        if (string.IsNullOrWhiteSpace(rawPattern))
        {
            return [];
        }

        var pattern = rawPattern.Trim().Trim('"');
        if (pattern.Length == 0)
        {
            return [];
        }

        // Normalize slashes before any UNC/device/root checks so //server/share cannot bypass \\ checks.
        var normalizedInput = pattern.Replace('/', Path.DirectorySeparatorChar);
        if (normalizedInput.StartsWith(@"\\", StringComparison.Ordinal)
            || normalizedInput.StartsWith(@"//", StringComparison.Ordinal))
        {
            return Refused(state, site);
        }

        bool isExplicitHome = normalizedInput.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        string expandedPattern;
        string allowedRoot;

        if (isExplicitHome)
        {
            if (string.IsNullOrWhiteSpace(state.UserProfile))
            {
                return Refused(state, site);
            }

            expandedPattern = Path.Combine(state.UserProfile, normalizedInput[2..]);
            allowedRoot = state.UserProfile;
        }
        else if (Path.IsPathRooted(normalizedInput))
        {
            if (!Path.IsPathFullyQualified(normalizedInput))
            {
                return Refused(state, site);
            }

            expandedPattern = normalizedInput;
            allowedRoot = IsUnderDirectory(normalizedInput, state.RootDirectory)
                ? state.RootDirectory
                : !string.IsNullOrWhiteSpace(state.UserProfile) && IsUnderDirectory(normalizedInput, state.UserProfile)
                    ? state.UserProfile
                    : string.Empty;

            if (string.IsNullOrEmpty(allowedRoot))
            {
                return Refused(state, site);
            }
        }
        else
        {
            expandedPattern = Path.Combine(currentDir, normalizedInput);
            allowedRoot = state.RootDirectory;
        }

        // Split into parent directory + leaf glob pattern (supports * and ? on file name).
        string? dirPart;
        string filePattern;
        try
        {
            dirPart = Path.GetDirectoryName(expandedPattern);
            filePattern = Path.GetFileName(expandedPattern);
        }
        catch (ArgumentException)
        {
            return Refused(state, site);
        }

        if (string.IsNullOrWhiteSpace(dirPart)
            || string.IsNullOrWhiteSpace(filePattern)
            || dirPart.Contains('*', StringComparison.Ordinal)
            || dirPart.Contains('?', StringComparison.Ordinal))
        {
            return Refused(state, site);
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(dirPart);
        }
        catch (Exception)
        {
            return Refused(state, site);
        }

        if (!IsUnderDirectory(fullDir, allowedRoot))
        {
            return Refused(state, site);
        }

        if (!Directory.Exists(fullDir))
        {
            state.ReportInclude(site, OpenSshDiagnosticLevel.Info, OpenSshDiagnosticCode.IncludeNoMatch);
            return [];
        }

        if (HasReparsePointAncestor(fullDir, allowedRoot))
        {
            return Refused(state, site);
        }

        try
        {
            var matches = Directory.EnumerateFiles(fullDir, filePattern, SearchOption.TopDirectoryOnly).ToList();
            var accepted = matches
                .Where(static candidate => !IsReparsePoint(candidate))
                .OrderBy(static candidate => candidate, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (accepted.Count < matches.Count)
            {
                state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
            }
            else if (accepted.Count == 0)
            {
                state.ReportInclude(site, OpenSshDiagnosticLevel.Info, OpenSshDiagnosticCode.IncludeNoMatch);
            }

            return accepted;
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> Refused(IncludeExpansionState state, IncludeSite site)
    {
        state.ReportInclude(site, OpenSshDiagnosticLevel.Warning, OpenSshDiagnosticCode.IncludeRefused);
        return [];
    }

    private static bool HasReparsePointAncestor(string directoryPath, string allowedRoot)
    {
        var canonicalRoot = Path.GetFullPath(allowedRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        while (!string.IsNullOrEmpty(current))
        {
            if (IsReparsePoint(current))
            {
                return true;
            }

            if (string.Equals(current, canonicalRoot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return false;
    }

    private static bool IsUnderDirectory(string candidatePath, string allowedRoot)
    {
        if (string.IsNullOrWhiteSpace(allowedRoot))
        {
            return false;
        }

        string root;
        string target;
        try
        {
            root = Path.GetFullPath(allowedRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            target = Path.GetFullPath(candidatePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return false;
        }

        if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The file (null for the root file) and 1-based line a merged output line came from.</summary>
    private readonly record struct LineOrigin(string? File, int Line);

    /// <summary>The Include line (and the pattern on it) that pulled a file into the expansion.</summary>
    private sealed record IncludeSite(string? File, int Line, string Pattern);

    private sealed class IncludeExpansionState(string rootDirectory, string userProfile)
    {
        public string RootDirectory { get; } = Path.GetFullPath(rootDirectory);
        public string UserProfile { get; } = userProfile;
        public HashSet<string> ActiveStack { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int IncludedFileCount { get; set; }
        public long TotalBytes { get; set; }

        /// <summary>One entry per line of the merged text, in order.</summary>
        public List<LineOrigin> Origins { get; } = [];

        public CancellationToken CancellationToken { get; init; }

        /// <summary>Diagnostics about Include directives, kept out of the line-oriented parser.</summary>
        public List<OpenSshImportDiagnostic> IncludeDiagnostics { get; } = [];

        private readonly HashSet<OpenSshImportDiagnostic> _reported = [];

        public void ReportInclude(IncludeSite? site, OpenSshDiagnosticLevel level, OpenSshDiagnosticCode code)
        {
            if (site is null)
            {
                return;
            }

            var diagnostic = new OpenSshImportDiagnostic(level, site.Line, code, site.Pattern, site.File);
            if (_reported.Add(diagnostic))
            {
                IncludeDiagnostics.Add(diagnostic);
            }
        }
    }
}
