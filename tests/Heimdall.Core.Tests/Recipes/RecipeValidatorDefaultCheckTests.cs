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

using Heimdall.Core.Recipes;

namespace Heimdall.Core.Tests.Recipes;

/// <summary>What the validator does with the default value of a field.</summary>
public sealed class RecipeValidatorDefaultCheckTests
{
    [Theory]
    [InlineData("([")]
    [InlineData("a{2,1}")]
    public void AnInvalidPatternBesideADefault_IsRefusedAndNeverThrows(string pattern)
    {
        Recipe recipe = RecipeWith(RecipeTestData.Input("x", RecipeInputType.String, defaultValue: "a") with { Pattern = pattern }, 1);

        RecipeError error = Assert.Single(RecipeValidator.Validate(recipe));

        Assert.Equal(RecipeErrorCode.InvalidPattern, error.Code);
    }

    private static Recipe RecipeWith(RecipeInput input, int placements)
        => RecipeTestData.With(
            [input],
            [.. Enumerable.Range(0, placements).Select(_ => RecipeArgument.Bare("-v={in:x}"))]);
}
