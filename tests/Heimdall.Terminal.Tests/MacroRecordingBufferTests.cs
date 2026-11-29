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
using Heimdall.Core.Models;
using Heimdall.Terminal.Macros;

namespace Heimdall.Terminal.Tests;

public sealed class MacroRecordingBufferTests
{
    private const string SudoPrompt = "[sudo] password for admin: ";
    private const string ShellPrompt = "admin@host:~$ ";

    [Fact]
    public void InputTypedAtASudoPrompt_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt(SudoPrompt);

        buffer.Add(Bytes("s3cret\r"));

        Assert.Empty(buffer.Stop());
    }

    [Fact]
    public void APromptSplitAcrossChunks_WithColourAndARedraw_IsStillDetected()
    {
        MacroRecordingBuffer buffer = new();
        buffer.Start();

        buffer.ObserveOutput(Bytes("Last login\r\nold text\r\u001b[1;31m[sudo] pass"));
        buffer.ObserveOutput(Bytes("word for admin\u001b[0m: "));
        buffer.Add(Bytes("s3cret\r"));

        Assert.Empty(buffer.Stop());
    }

    [Theory]
    [InlineData("user@host's password: ")]
    [InlineData("Enter passphrase for key '/home/u/.ssh/id_ed25519': ")]
    [InlineData("Mot de passe : ")]
    [InlineData("Enter passphrase (empty for no passphrase): ")]
    [InlineData("Enter PEM pass phrase:")]
    [InlineData("[sudo] Mot de passe de u : ")]
    [InlineData("[sudo] password for u: ")]
    public void CommonPasswordPrompts_AreDetected(string prompt)
    {
        MacroRecordingBuffer buffer = StartedAt(prompt);

        buffer.Add(Bytes("hunter2\r"));

        Assert.Empty(buffer.Stop());
    }

    [Fact]
    public void CharactersEchoedAfterThePrompt_DoNotEndTheSkip()
    {
        MacroRecordingBuffer buffer = StartedAt(SudoPrompt);

        buffer.Add(Bytes("s"));
        buffer.ObserveOutput(Bytes("*"));
        buffer.Add(Bytes("3"));
        buffer.ObserveOutput(Bytes("*"));
        buffer.Add(Bytes("cret"));

        Assert.Empty(buffer.Stop());
    }

    [Fact]
    public void TheCommandAfterTheSubmittedPassword_IsRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt(SudoPrompt);

        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n"));
        buffer.ObserveOutput(Bytes(ShellPrompt));
        buffer.Add(Bytes("ls\r"));

        Assert.Equal(["ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void ControlC_EndsTheSkip()
    {
        MacroRecordingBuffer buffer = StartedAt(SudoPrompt);

        buffer.Add(Bytes("\u0003"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("ls\r"));

        Assert.Equal(["ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void InputAtAnOrdinaryPrompt_IsRecordedWithItsDelays()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("ls\r"));
        buffer.ObserveOutput(Bytes("ls\r\nfile\r\n" + ShellPrompt));
        Thread.Sleep(40);
        buffer.Add(Bytes("pwd\r"));

        List<MacroEntry> entries = buffer.Stop();
        Assert.Equal(["ls\r", "pwd\r"], Inputs(entries));
        Assert.True(entries[1].DelayMs >= 20, $"Delay was {entries[1].DelayMs} ms.");
    }

    [Fact]
    public void TypeaheadBeforeAPromptIsDrawn_IsDroppedWhenThePromptAsksForAPassword()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void ARetypedPassword_AfterFlushedTypeahead_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt("u@h:~$ ");

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n[sudo] password for u: "));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n"));
        buffer.ObserveOutput(Bytes("u@h:~$ "));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void APasswordRetypedAfterARejectedOne_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt("u@h:~$ ");

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n[sudo] password for u: "));
        buffer.Add(Bytes("wrong\r"));
        buffer.ObserveOutput(Bytes("\r\nSorry, try again.\r\n[sudo] password for u: "));
        buffer.Add(Bytes("s3cret\r"));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void TypeaheadEchoedOneCharacterAtATime_IsNotCommittedBeforeThePrompt()
    {
        MacroRecordingBuffer buffer = StartedAt("u@h:~$ ");

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n"));
        buffer.Add(Bytes("s"));
        buffer.ObserveOutput(Bytes("s"));
        buffer.Add(Bytes("3"));
        buffer.ObserveOutput(Bytes("3"));
        buffer.Add(Bytes("cret"));
        buffer.ObserveOutput(Bytes("cret"));
        buffer.Add(Bytes("\r"));
        buffer.ObserveOutput(Bytes("\r\n[sudo] password for u: "));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void APromptStillBeingDrawn_DoesNotCommitHeldInput()
    {
        MacroRecordingBuffer buffer = StartedAt("u@h:~$ ");

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n[sudo] pass"));
        buffer.ObserveOutput(Bytes("word for u: "));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void ARestOfThePasswordTypedAfterHeldInput_IsDroppedToo()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));
        buffer.ObserveOutput(Bytes("*"));
        buffer.Add(Bytes("cret\r"));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void TypeaheadBeforeAPromptIsDrawn_IsKeptWhenTheOutputIsOrdinary()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("ls\r"));
        buffer.Add(Bytes("pwd\r"));
        buffer.ObserveOutput(Bytes("ls\r\nfile\r\n" + ShellPrompt));

        Assert.Equal(["ls\r", "pwd\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void StoppingWhileInputIsHeld_DropsIt()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void APromptAtTheEndOfAVeryLongLine_IsDetected()
    {
        MacroRecordingBuffer buffer = new();
        buffer.Start();

        buffer.ObserveOutput(Bytes(new string('x', 10_000) + " " + SudoPrompt));
        buffer.Add(Bytes("s3cret\r"));

        Assert.Empty(buffer.Stop());
    }

    [Fact]
    public void InputBeforeStart_AndAfterStop_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = new();

        buffer.Add(Bytes("ls\r"));
        buffer.Start();
        buffer.Add(Bytes("pwd\r"));
        List<MacroEntry> entries = buffer.Stop();
        buffer.Add(Bytes("whoami\r"));

        Assert.Equal(["pwd\r"], Inputs(entries));
    }

    private static MacroRecordingBuffer StartedAt(string screenText)
    {
        MacroRecordingBuffer buffer = new();
        buffer.ObserveOutput(Bytes(screenText));
        buffer.Start();
        return buffer;
    }

    private static string[] Inputs(List<MacroEntry> entries) => [.. entries.Select(entry => entry.Input)];

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
