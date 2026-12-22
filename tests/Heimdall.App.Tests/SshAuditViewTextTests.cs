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

using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>What the SSH audit tools show must come from the locale files.</summary>
public sealed class SshAuditViewTextTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("es")]
    public async Task EveryKeyRating_HasItsOwnTextInEveryLanguage(string locale)
    {
        LocalizationManager localizer = await LoadLocalizerAsync(locale);
        string[] keys = Enum.GetValues<SecurityRating>().Select(SshKeyAuditView.RatingTextKey).ToArray();

        Assert.All(keys, key => Assert.True(localizer.HasKey(key), $"{locale}: '{key}'"));
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
