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

using Heimdall.Core.Logging;
using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// The organisation veto on the background probes: which registry values forbid, that the value is
/// read once, and what is said of a value that is ignored.
/// </summary>
[Collection("FileLogger")]
public sealed class SessionHealthMonitorPolicyTests : IDisposable
{
    private const string RecognisableContent = "ContosoSecretContent";
    private const string WarningStart = "Session health monitor policy value SessionHealthMonitor ignored";

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-probe-policy-{Guid.NewGuid():N}");

    public SessionHealthMonitorPolicyTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    public static TheoryData<object?, bool> Values => new()
    {
        { 0, true },
        { null, false },
        { 1, false },
        { 2, false },
        { -1, false },
        { "0", false },
        { 0L, false },
        { new byte[] { 0 }, false },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void OnlyADwordZeroForbids(object? raw, bool forbidden)
        => Assert.Equal(forbidden, new SessionHealthMonitorPolicy(() => raw).IsForbidden);

    [Fact]
    public void ThePolicyIsReadOnceAndKept()
    {
        int reads = 0;
        object? value = 0;
        SessionHealthMonitorPolicy policy = new(() =>
        {
            reads++;
            return value;
        });

        Assert.Equal(0, reads);
        Assert.True(policy.IsForbidden);
        value = 1;
        Assert.True(policy.IsForbidden);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void AValueOfTheWrongTypeIsWarnedOnceByItsTypeAndNotItsContent()
    {
        SessionHealthMonitorPolicy policy = new(() => RecognisableContent);

        Assert.False(policy.IsForbidden);
        Assert.False(policy.IsForbidden);

        string log = ReadLog();
        string line = Assert.Single(Lines(log), l => l.Contains(WarningStart, StringComparison.Ordinal));
        Assert.Contains("[WARN]", line, StringComparison.Ordinal);
        Assert.Contains("found String", line, StringComparison.Ordinal);
        Assert.Contains("REG_DWORD of 0 or 1", line, StringComparison.Ordinal);
        Assert.DoesNotContain(RecognisableContent, log, StringComparison.Ordinal);
    }

    [Fact]
    public void ADwordOutOfRangeIsWarnedWithItsNumber()
    {
        Assert.False(new SessionHealthMonitorPolicy(() => 7).IsForbidden);

        string line = Assert.Single(Lines(ReadLog()), l => l.Contains(WarningStart, StringComparison.Ordinal));
        Assert.Contains("found 7", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    public void AnAbsentOrExpectedValueIsSilent(int? raw)
    {
        object? value = raw;

        _ = new SessionHealthMonitorPolicy(() => value).IsForbidden;

        Assert.DoesNotContain(WarningStart, ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePolicyKeyAndValueNamesAreTheDocumentedOnes()
    {
        Assert.Equal(@"Software\Policies\Heimdall", SessionHealthMonitorPolicy.PolicyKeyPath);
        Assert.Equal("SessionHealthMonitor", SessionHealthMonitorPolicy.PolicyValueName);
    }

    private static string[] Lines(string log) => log.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private string ReadLog()
    {
        FileLogger.Flush();
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
    }
}
