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

using FluentAssertions;
using TwinShell.Infrastructure.Services;

namespace TwinShell.Infrastructure.Tests;

/// <summary>
/// Which login goes to the server with the access token.
/// </summary>
/// <remarks>
/// The commit author name was always sent, so a login written in the repository URL was ignored
/// and a server that checks the login refused a right token.
/// </remarks>
public sealed class GitSyncServiceLoginTests
{
    [Theory]
    [InlineData("jdoe", "Jane Doe", "jdoe")]
    [InlineData(null, "Jane Doe", "Jane Doe")]
    [InlineData("", "Jane Doe", "Jane Doe")]
    [InlineData(null, null, "git")]
    public void TheLoginOfTheUrlWins_ThenTheAuthorName(string? fromUrl, string? authorName, string expected)
        => GitSyncService.ChooseLogin(fromUrl, authorName).Should().Be(expected);
}
