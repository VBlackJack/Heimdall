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

using Heimdall.Core.Configuration;

namespace Heimdall.App.ViewModels;

/// <summary>One folder group present on the strip, with what its label is computed from.</summary>
/// <param name="Key">The group key.</param>
/// <param name="DefaultLabel">The label the group carries when the tree can say nothing more about it.</param>
/// <param name="Info">What the tree knows about the folder, or null for the tools group and a folder the tree no longer holds.</param>
internal readonly record struct SessionTabGroupLabelInput(string Key, string DefaultLabel, SessionTabGroupNameInfo? Info);

/// <summary>The label of a group: the parents drawn before it, then its own name.</summary>
internal readonly record struct SessionTabGroupLabel(string Prefix, string Label);

/// <summary>
/// Works out what each folder group on the strip shows, so that two folders of the same name
/// can be told apart. Pure: no tab, no tree, no UI.
/// </summary>
internal static class SessionTabGroupLabels
{
    /// <summary>What separates the parents from each other and from the folder name.</summary>
    internal const string PathSeparator = " / ";

    /// <summary>The label of every group in <paramref name="groups"/>, by key (compared ignoring case).</summary>
    internal static Dictionary<string, SessionTabGroupLabel> Compute(
        IReadOnlyList<SessionTabGroupLabelInput> groups,
        SessionTabGroupNaming naming)
    {
        ArgumentNullException.ThrowIfNull(groups);

        var depths = new int[groups.Count];
        for (int index = 0; index < groups.Count; index++)
        {
            depths[index] = IsAutomatic(groups[index])
                ? naming == SessionTabGroupNaming.FullPath ? groups[index].Info!.Segments.Count : 1
                : 0;
        }

        if (naming == SessionTabGroupNaming.ParentsWhenAmbiguous)
        {
            ExtendClashingGroups(groups, depths);
        }

        var labels = new Dictionary<string, SessionTabGroupLabel>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < groups.Count; index++)
        {
            labels[groups[index].Key] = LabelOf(groups[index], depths[index]);
        }

        return labels;
    }

    /// <summary>A prefix and a label as one text.</summary>
    internal static string Join(string prefix, string label)
        => string.IsNullOrEmpty(prefix) ? label : prefix + PathSeparator + label;

    // A group the user named, the tools group and a folder the tree no longer holds keep their
    // text whatever the mode: only a folder the tree describes is named from its path.
    private static bool IsAutomatic(SessionTabGroupLabelInput group)
        => group.Info is { CustomName: null, Segments.Count: > 0 };

    private static SessionTabGroupLabel LabelOf(SessionTabGroupLabelInput group, int depth)
    {
        if (group.Info is null)
        {
            return new SessionTabGroupLabel(string.Empty, group.DefaultLabel);
        }

        if (group.Info.CustomName is { } custom)
        {
            return new SessionTabGroupLabel(string.Empty, custom);
        }

        IReadOnlyList<string> segments = group.Info.Segments;
        if (segments.Count == 0)
        {
            return new SessionTabGroupLabel(string.Empty, group.DefaultLabel);
        }

        int first = segments.Count - depth;
        return new SessionTabGroupLabel(
            string.Join(PathSeparator, segments.Skip(first).Take(depth - 1)),
            segments[^1]);
    }

    // Each round, the automatic groups whose whole displayed text equals another group's take one
    // more parent. A round that extends nothing ends it: two equal custom names, or two folders
    // that differ only in case at the top of the tree, would otherwise never settle.
    private static void ExtendClashingGroups(IReadOnlyList<SessionTabGroupLabelInput> groups, int[] depths)
    {
        bool extended = true;
        while (extended)
        {
            extended = false;
            var byText = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < groups.Count; index++)
            {
                SessionTabGroupLabel label = LabelOf(groups[index], depths[index]);
                string text = Join(label.Prefix, label.Label);
                if (!byText.TryGetValue(text, out List<int>? members))
                {
                    members = [];
                    byText[text] = members;
                }

                members.Add(index);
            }

            foreach (List<int> members in byText.Values.Where(members => members.Count > 1))
            {
                foreach (int index in members)
                {
                    if (IsAutomatic(groups[index]) && depths[index] < groups[index].Info!.Segments.Count)
                    {
                        depths[index]++;
                        extended = true;
                    }
                }
            }
        }
    }
}
