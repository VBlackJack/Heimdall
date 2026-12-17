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

using System.Text.Json;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Tests;

public sealed class AppSettingsTerminalCopyOnSelectTests
{
    [Fact]
    public void TerminalCopyOnSelect_DefaultsToDisabled()
    {
        AppSettings settings = new();

        Assert.False(settings.TerminalCopyOnSelect);
    }

    [Fact]
    public void ASettingsDocumentWithoutTheKey_DeserializesToDisabled()
    {
        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>("{}");

        Assert.NotNull(settings);
        Assert.False(settings.TerminalCopyOnSelect);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TerminalCopyOnSelect_SurvivesASerializationRoundTrip(bool value)
    {
        string json = JsonSerializer.Serialize(new AppSettings { TerminalCopyOnSelect = value });

        AppSettings? roundTripped = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(value, roundTripped.TerminalCopyOnSelect);
    }
}
