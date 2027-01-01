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

using System.IO;
using System.Security;
using Heimdall.Rdp;

namespace Heimdall.Rdp.Tests;

/// <summary>
/// Pins when a machine policy is taken to let Windows sign in with the session's own account.
/// No test here reads the real registry.
/// </summary>
public sealed class WindowsSessionSignOnPolicyTests
{
    private const string AllowDefault = "AllowDefaultCredentials";

    [Fact]
    public void MayApply_NoValuePresent_IsFalse()
    {
        Assert.False(new WindowsSessionSignOnPolicy(_ => null).MayApply());
    }

    [Theory]
    [InlineData(AllowDefault)]
    [InlineData("AllowDefCredentialsWhenNTLMOnly")]
    [InlineData("RestrictedRemoteAdministration")]
    public void MayApply_OneValueSet_IsTrue(string valueName)
    {
        WindowsSessionSignOnPolicy policy = new(name => name == valueName ? 1 : null);

        Assert.True(policy.MayApply());
    }

    [Fact]
    public void MayApply_ValuesEqualToZero_IsFalse()
    {
        Assert.False(new WindowsSessionSignOnPolicy(_ => 0).MayApply());
    }

    [Fact]
    public void MayApply_ValueOfAnotherType_IsTrue()
    {
        WindowsSessionSignOnPolicy policy = new(name => name == AllowDefault ? "0" : null);

        Assert.True(policy.MayApply());
    }

    [Theory]
    [InlineData(typeof(SecurityException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void MayApply_ValuesUnreadable_IsTrue(Type exceptionType)
    {
        WindowsSessionSignOnPolicy policy = new(_ => throw (Exception)Activator.CreateInstance(exceptionType)!);

        Assert.True(policy.MayApply());
    }

    [Fact]
    public void MayApply_ReadsTheValuesAtEachCall()
    {
        object? stored = null;
        WindowsSessionSignOnPolicy policy = new(_ => stored);
        Assert.False(policy.MayApply());

        stored = 1;

        Assert.True(policy.MayApply());
    }
}
