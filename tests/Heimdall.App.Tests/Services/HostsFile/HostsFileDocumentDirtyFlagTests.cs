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

using System.Reflection;
using System.Text;
using Heimdall.App.Services.HostsFile;

namespace Heimdall.App.Tests.Services.HostsFile;

/// <summary>
/// The file is compared again when a value written to it changes, and only then.
/// </summary>
public sealed class HostsFileDocumentDirtyFlagTests
{
    private const string Content = "10.0.0.1\talpha\r\n10.0.0.2\tbeta\r\n";

    [Fact]
    public void ALanguageChange_DoesNotCompareTheFileAgain()
    {
        HostsFileDocument document = Load();

        // A row with a problem raises its problem text as well as its display words.
        document.Entries[1].IpAddress = "not-an-address";
        Assert.True(document.IsDirty);

        // From here any comparison would find no difference and drop the flag.
        SetSavedText(document, document.ToText());
        foreach (HostEntry entry in document.Entries)
        {
            entry.RefreshLocalizedTexts();
        }

        Assert.True(document.IsDirty);
    }

    [Theory]
    [InlineData(nameof(HostEntry.Enabled))]
    [InlineData(nameof(HostEntry.IpAddress))]
    [InlineData(nameof(HostEntry.Hostname))]
    [InlineData(nameof(HostEntry.Comment))]
    public void EveryValueWrittenToTheFile_UpdatesTheFlag(string property)
    {
        HostsFileDocument document = Load();
        HostEntry entry = document.Entries[0];
        PropertyInfo value = typeof(HostEntry).GetProperty(property)!;
        object? loaded = value.GetValue(entry);

        value.SetValue(entry, loaded is bool enabled ? !enabled : "10.9.9.9");
        Assert.True(document.IsDirty);

        value.SetValue(entry, loaded);
        Assert.False(document.IsDirty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALanguageChange_LeavesTheFlagAsItWas(bool edited)
    {
        HostsFileDocument document = Load();
        if (edited)
        {
            document.Entries[0].Hostname = "gamma";
        }

        int changes = 0;
        document.IsDirtyChanged += (_, _) => changes++;

        foreach (HostEntry entry in document.Entries)
        {
            entry.RefreshLocalizedTexts();
        }

        Assert.Equal(edited, document.IsDirty);
        Assert.Equal(0, changes);
    }

    private static HostsFileDocument Load() => HostsFileDocument.Parse(Encoding.ASCII.GetBytes(Content));

    private static void SetSavedText(HostsFileDocument document, string text) =>
        typeof(HostsFileDocument)
            .GetField("_savedText", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(document, text);
}
