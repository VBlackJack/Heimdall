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
using Heimdall.TestSupport;

namespace Heimdall.App.UiTests.Infrastructure;

/// <summary>
/// This test process is isolated from the user's product.
/// </summary>
/// <remarks>
/// The reference to <see cref="ProductIsolation"/> is what makes this project stop compiling if
/// tests/Directory.Build.targets no longer includes the file.
/// </remarks>
public sealed class ProductIsolationTests
{
    [Fact]
    public void TheTestProcess_IsIsolated_BeforeAnyTestRuns()
    {
        Assert.True(Heimdall.App.App.SuppressProductLifecycle);
        Assert.Equal(ProductIsolation.DataRoot, ApplicationDataPathResolver.Resolve());
    }
}
