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

using System.Globalization;
using System.IO;
using Heimdall.App.Converters;
using Heimdall.App.Localization;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>
/// The name of a hop row, read through the shared localization source: the tests that initialize
/// it run apart from the others.
/// </summary>
[Collection("Session failure stage localization")]
public sealed class HopAccessibleRowNameLanguageTests
{
    [Fact]
    public async Task TracerouteRowName_WordsTheStatusFromTheRawValue()
    {
        await UseLanguageAsync("fr");
        try
        {
            object name = new HopAccessibleRowNameConverter().Convert(
                [LocalizationSource.Instance["A11yTracerouteHopRow"], 1, "10.0.0.1", HopStatus.Timeout],
                typeof(string),
                null!,
                CultureInfo.InvariantCulture);

            Assert.Equal("Saut 1, adresse 10.0.0.1, D\u00e9lai d\u00e9pass\u00e9", name);
        }
        finally
        {
            await UseLanguageAsync("en");
        }
    }

    private static async Task UseLanguageAsync(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        LocalizationSource.Instance.Initialize(localizer);
    }
}
