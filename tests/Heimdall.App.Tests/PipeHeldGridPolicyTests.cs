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
using Heimdall.App.Services;
using Heimdall.Ssh;
using Heimdall.Terminal;

namespace Heimdall.App.Tests;

/// <summary>
/// The grid is held at the launch size only for an SSH tab over a started pipe-mode session.
/// </summary>
public sealed class PipeHeldGridPolicyTests
{
    private const int LaunchColumns = 103;
    private const int LaunchRows = 39;

    private static PipeModeSession StartedPipeSession(int columns, int rows)
    {
        PipeModeSession session = new();
        typeof(PipeModeSession).GetProperty(nameof(PipeModeSession.LaunchColumns))!.SetValue(session, columns);
        typeof(PipeModeSession).GetProperty(nameof(PipeModeSession.LaunchRows))!.SetValue(session, rows);
        return session;
    }

    [Fact]
    public void AnSshTabOverAStartedPipeSession_IsHeldAtTheLaunchSize()
    {
        using PipeModeSession session = StartedPipeSession(LaunchColumns, LaunchRows);

        TerminalSize? held = PipeHeldGridPolicy.Resolve(session, "SSH");

        held.Should().Be(new TerminalSize(LaunchColumns, LaunchRows));
    }

    [Theory]
    [InlineData("LOCAL")]
    [InlineData("WINRM")]
    [InlineData("RDP")]
    [InlineData("")]
    [InlineData(null)]
    public void ATabThatIsNotSsh_IsNeverHeld(string? connectionType)
    {
        using PipeModeSession session = StartedPipeSession(LaunchColumns, LaunchRows);

        PipeHeldGridPolicy.Resolve(session, connectionType).Should().BeNull();
    }

    [Fact]
    public void ASessionThatCanFollowAResize_IsNeverHeld()
    {
        using SshShellSession session = new();

        PipeHeldGridPolicy.Resolve(session, "SSH").Should().BeNull();
        PipeHeldGridPolicy.Resolve(null, "SSH").Should().BeNull();
    }

    [Fact]
    public void APipeSessionThatNeverStarted_HasNoLaunchSizeToHold()
    {
        using PipeModeSession session = new();

        PipeHeldGridPolicy.Resolve(session, "SSH").Should().BeNull();
    }

    [Theory]
    [InlineData(0, 24)]
    [InlineData(80, 0)]
    [InlineData(-1, 24)]
    [InlineData(TerminalSize.MaxColumns + 1, 24)]
    [InlineData(80, TerminalSize.MaxRows + 1)]
    public void ALaunchSizeOutsideTheBoundsThePageAccepts_IsNotHeld(int columns, int rows)
    {
        using PipeModeSession session = StartedPipeSession(columns, rows);

        PipeHeldGridPolicy.Resolve(session, "SSH").Should().BeNull();
    }

    [Fact]
    public void ALaunchSizeUpToTheHostLimits_IsHeld()
    {
        using PipeModeSession session = StartedPipeSession(TerminalSize.MaxColumns, TerminalSize.MaxRows);

        PipeHeldGridPolicy.Resolve(session, "SSH").Should().Be(new TerminalSize(TerminalSize.MaxColumns, TerminalSize.MaxRows));
    }

    [Fact]
    public void AnUnusableLaunchSize_IsReportedForTheLogOnlyForAnSshPipeSession()
    {
        using PipeModeSession tooWide = StartedPipeSession(TerminalSize.MaxColumns + 1, LaunchRows);
        using PipeModeSession fine = StartedPipeSession(LaunchColumns, LaunchRows);
        using PipeModeSession neverStarted = new();

        PipeHeldGridPolicy.HasUnusableLaunchSize(tooWide, "SSH").Should().BeTrue();
        PipeHeldGridPolicy.HasUnusableLaunchSize(tooWide, "LOCAL").Should().BeFalse();
        PipeHeldGridPolicy.HasUnusableLaunchSize(fine, "SSH").Should().BeFalse();
        PipeHeldGridPolicy.HasUnusableLaunchSize(neverStarted, "SSH").Should().BeFalse();
        PipeHeldGridPolicy.HasUnusableLaunchSize(null, "SSH").Should().BeFalse();
    }

    [Fact]
    public void TheMessageCarriesColumnsThenRows()
    {
        PipeHeldGridPolicy.BuildMessage(new TerminalSize(LaunchColumns, LaunchRows))
            .Should().Be("hold-grid:103,39");
    }
}
