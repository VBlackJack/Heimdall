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
using Heimdall.Core.Localization;

namespace Heimdall.Core.Tests.Localization;

/// <summary>
/// <see cref="LocalizedText"/>: a text that is rendered again in the language of the moment.
/// </summary>
public sealed class LocalizedTextTests : IDisposable
{
    private readonly string _localesPath;

    public LocalizedTextTests()
    {
        _localesPath = Path.Combine(Path.GetTempPath(), "Heimdall.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_localesPath);
        File.WriteAllText(Path.Combine(_localesPath, "en.json"), "{\"StatusReady\":\"Ready\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(_localesPath, "fr.json"), "{\"StatusReady\":\"Pr\u00eat\"}", new UTF8Encoding(false));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_localesPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public async Task Value_FollowsALanguageSwitch()
    {
        LocalizationManager manager = new();
        await manager.LoadAsync(_localesPath, "en");
        LocalizedText text = new(() => manager["StatusReady"]);
        Assert.Equal("Ready", text.Value);

        await manager.SwitchLocaleAsync("fr");

        Assert.Equal("Pr\u00eat", text.Value);
        Assert.Equal("Pr\u00eat", text.ToString());
    }

    [Fact]
    public void Construction_RendersImmediately()
    {
        int renderings = 0;

        _ = new LocalizedText(() =>
        {
            renderings++;
            return "text";
        });

        Assert.Equal(1, renderings);
    }

    [Fact]
    public void Construction_LetsAFormatExceptionThrough()
    {
        Assert.Throws<FormatException>(() => new LocalizedText(() => throw new FormatException("bad template")));
    }

    [Fact]
    public void Value_GivesTheLastGoodText_WhenALaterRenderingCannotBeFormatted()
    {
        string current = "first";
        bool broken = false;
        LocalizedText text = new(() => broken ? throw new FormatException("bad template") : current);
        current = "second";
        Assert.Equal("second", text.Value);

        broken = true;

        Assert.Equal("second", text.Value);
        Assert.Equal("second", text.ToString());
    }

    [Fact]
    public void Value_DoesNotSwallowAnotherException()
    {
        bool broken = false;
        LocalizedText text = new(() => broken ? throw new InvalidOperationException("boom") : "text");

        broken = true;

        Assert.Throws<InvalidOperationException>(() => text.Value);
    }

    [Fact]
    public void Fixed_NeverChanges()
    {
        LocalizedText text = LocalizedText.Fixed("192.0.2.1");

        Assert.Equal("192.0.2.1", text.Value);
        Assert.Equal("192.0.2.1", text.Value);
        Assert.Equal("192.0.2.1", text.ToString());
    }

    [Fact]
    public void ANullRecipeOrText_IsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new LocalizedText(null!));
        Assert.Throws<ArgumentNullException>(() => new LocalizedText(() => null!));
        Assert.Throws<ArgumentNullException>(() => LocalizedText.Fixed(null!));
    }
}
