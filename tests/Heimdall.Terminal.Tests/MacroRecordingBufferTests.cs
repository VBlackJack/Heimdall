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
    private const string SudoPrompt = "[sudo] password for u: ";
    private const string ShellPrompt = "u@h:~$ ";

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
        buffer.ObserveOutput(Bytes("Last login\r\nold text\r\u001b[1;31m[sudo] pass"));
        buffer.ObserveOutput(Bytes("word for u\u001b[0m: "));
        buffer.Start();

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
        buffer.ObserveOutput(Bytes(new string('x', 10_000) + " " + SudoPrompt));
        buffer.Start();

        buffer.Add(Bytes("s3cret\r"));

        Assert.Empty(buffer.Stop());
    }

    [Fact]
    public void InputBeforeStart_AndAfterStop_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = new();
        buffer.ObserveOutput(Bytes(ShellPrompt));

        buffer.Add(Bytes("ls\r"));
        buffer.Start();
        buffer.Add(Bytes("pwd\r"));
        List<MacroEntry> entries = buffer.Stop();
        buffer.Add(Bytes("whoami\r"));

        Assert.Equal(["pwd\r"], Inputs(entries));
    }

    [Fact]
    public void ARetypedPassword_AfterFlushedTypeahead_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n"));
        buffer.ObserveOutput(Bytes(ShellPrompt));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void APasswordRetypedAfterARejectedOne_IsNotRecorded()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));
        buffer.Add(Bytes("wrong\r"));
        buffer.ObserveOutput(Bytes("\r\nSorry, try again.\r\n" + SudoPrompt));
        buffer.Add(Bytes("s3cret\r"));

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
    public void TypeaheadBeforeAPromptIsDrawn_IsDroppedWhenThePromptAsksForAPassword()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));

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
    public void ControlC_EndsTheSkip()
    {
        MacroRecordingBuffer buffer = StartedAt(SudoPrompt);

        buffer.Add(Bytes("\u0003"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("ls\r"));

        Assert.Equal(["ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T09c_ATaintedHold_IsNotReleasedByThePromptEcho()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("file\r\n" + ShellPrompt + "s3cret"));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void AHalfTypedLine_IsRecordedAtTheNextPrompt_AndTheShellIsIdleAgain()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sleep 1\r"));
        buffer.Add(Bytes("ls"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("\r"));
        buffer.ObserveOutput(Bytes("\r\nf\r\n" + ShellPrompt));
        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["sleep 1\r", "ls", "\r", "sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void AHalfTypedLine_EchoedAfterThePrompt_IsReleased()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sleep 1\r"));
        buffer.Add(Bytes("ls"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt + "ls"));

        Assert.Equal(["sleep 1\r", "ls"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T01_ASlowEchoOfTheTypeahead_DoesNotCommitIt()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        foreach (string character in new[] { "s", "3", "c", "r", "e", "t", "\r" })
        {
            buffer.Add(Bytes(character));
        }

        buffer.ObserveOutput(Bytes("s3cret"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T02_ABackspaceInTheEcho_DoesNotCommitTheTypeahead()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        foreach (string character in new[] { "s", "3", "\u007f", "x", "\r" })
        {
            buffer.Add(Bytes(character));
        }

        buffer.ObserveOutput(Bytes("s3\b \bx"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Theory]
    [InlineData("u@passbolt:~$ ")]
    [InlineData("u@compass:~$ ")]
    public void T03_AHostNameThatContainsPass_StillEndsTheWait(string shellPrompt)
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sleep 5\r"));
        buffer.Add(Bytes("pwd\r"));
        buffer.ObserveOutput(Bytes("\r\n" + shellPrompt));

        Assert.Equal(["sleep 5\r", "pwd\r"], Inputs(buffer.Stop()));
    }

    [Theory]
    [InlineData("Password: $ ")]
    [InlineData("pass$ ")]
    [InlineData("Enter PIN # ")]
    public void T04_APasswordPromptThatLooksLikeAShellPrompt_DoesNotEndTheWait(string line)
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("cmd\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n" + line));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));

        Assert.Equal(["cmd\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T05_AnOutputLineWithoutATrailingBlank_IsNotAShellPrompt()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("cmd\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\nTotal 5$"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));

        Assert.Equal(["cmd\r"], Inputs(buffer.Stop()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T06_AReplPrompt_TaintsTheHold_ButANonShellPromptNeverReleasesInput(bool withPinPrompt)
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("python3\r"));
        if (withPinPrompt)
        {
            buffer.Add(Bytes("1234\r"));
            buffer.ObserveOutput(Bytes("\r\nEnter PIN: "));
        }
        else
        {
            buffer.Add(Bytes("1+1\r"));
            buffer.ObserveOutput(Bytes("\r\n>>> "));
            buffer.ObserveOutput(Bytes("\r\n2\r\n>>> "));
            buffer.Add(Bytes("exit()\r"));
        }

        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));

        Assert.Equal(["python3\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T07_EveryHeldLine_IsReleasedAtItsOwnPrompt_AndTheSecretIsDropped()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("make\r"));
        buffer.Add(Bytes("sudo make install\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\nok\r\n" + ShellPrompt));
        buffer.ObserveOutput(Bytes("sudo make install"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["make\r", "sudo make install\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T08_AfterAReleaseThatEndedWithEnter_TheHoldContinues()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("make\r"));
        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("sudo ls\r\n" + SudoPrompt));

        Assert.Equal(["make\r", "sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T09_AfterASubmittedPassword_ARetypedOneIsDropped_AndTheTaintNeverClears()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("file\r\n" + ShellPrompt));
        buffer.Add(Bytes("ls\r"));

        Assert.Equal(["sudo ls\r", "ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T10_ControlC_EndsTheLatch()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));
        buffer.Add(Bytes("s3c"));
        buffer.Add(Bytes("\u0003"));
        buffer.ObserveOutput(Bytes("^C\r\n" + ShellPrompt));
        buffer.Add(Bytes("pwd\r"));

        Assert.Equal(["sudo ls\r", "pwd\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T10b_AShellPrompt_NeverEndsTheLatch()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("pwd"));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T11_APromptAfterAControlSequenceOnlyChunk_IsStillAPasswordPrompt()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\u001b[?2004l"));
        buffer.ObserveOutput(Bytes(SudoPrompt));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));

        Assert.Equal(["sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T12_ALineThatIsNotAPrompt_TaintsTheHold()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("make && sudo make install\r"));
        buffer.ObserveOutput(Bytes("\r\n[ 45%"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["make && sudo make install\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T13_StartingOnAnUnrecognisedLine_DropsWhatWasTypedThere_ThenRecordsAtThePrompt()
    {
        MacroRecordingBuffer buffer = StartedAt("Enter PIN: ");

        buffer.Add(Bytes("1234\r"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt));
        buffer.Add(Bytes("ls\r"));

        Assert.Equal(["ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T14_APromptWithTheEchoOfTheLine_ReleasesIt_AndTheNextPromptEndsTheHold()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("sleep 1\r"));
        buffer.Add(Bytes("ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + ShellPrompt + "ls"));
        buffer.ObserveOutput(Bytes("\r\nfile\r\n" + ShellPrompt));
        buffer.Add(Bytes("sudo ls\r"));
        buffer.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["sleep 1\r", "ls\r", "sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T15_APromptFollowedByTextThatIsNotTheHeldLine_ReleasesNothing()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("cat notes.md; sudo ls\r"));
        buffer.Add(Bytes("s3cret\r"));
        buffer.ObserveOutput(Bytes("\r\n# Title"));
        buffer.ObserveOutput(Bytes(" x\r\n" + SudoPrompt));

        Assert.Equal(["cat notes.md; sudo ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void T16_PercentIsAPromptCharacterOnlyWhenTheRecordingStartedOnOne()
    {
        MacroRecordingBuffer zsh = StartedAt("host% ");
        zsh.Add(Bytes("make\r"));
        zsh.Add(Bytes("ls\r"));
        zsh.ObserveOutput(Bytes("\r\nok\r\nhost% "));

        MacroRecordingBuffer bash = StartedAt(ShellPrompt);
        bash.Add(Bytes("make\r"));
        bash.Add(Bytes("s3cret\r"));
        bash.ObserveOutput(Bytes("\r\n 45% "));
        bash.ObserveOutput(Bytes("\r\n" + SudoPrompt));

        Assert.Equal(["make\r", "ls\r"], Inputs(zsh.Stop()));
        Assert.Equal(["make\r"], Inputs(bash.Stop()));
    }

    [Fact]
    public void T17_AnIdleInputWithTwoLines_IsSplitAtTheFirstEnter()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("ls\rs3cret\r"));
        buffer.ObserveOutput(Bytes("ls\r\nf\r\n" + SudoPrompt));

        Assert.Equal(["ls\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void AnUnrecognisedPrompt_NeverRecordsTheHeldInput_NotByUnrelatedOutputEither()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("custom\r"));
        buffer.Add(Bytes("pwd\r"));
        buffer.ObserveOutput(Bytes("[host] "));
        buffer.ObserveOutput(Bytes("\r\n/home/u\r\n[host] "));
        Thread.Sleep(50);
        buffer.ObserveOutput(Bytes("more output"));

        Assert.Equal(["custom\r"], Inputs(buffer.Stop()));
    }

    [Fact]
    public void ABracketedPaste_IsNotSplitAtItsEnter()
    {
        MacroRecordingBuffer buffer = StartedAt(ShellPrompt);

        buffer.Add(Bytes("\u001b[200~ls\rpwd\r\u001b[201~"));

        Assert.Equal(["\u001b[200~ls\rpwd\r\u001b[201~"], Inputs(buffer.Stop()));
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
