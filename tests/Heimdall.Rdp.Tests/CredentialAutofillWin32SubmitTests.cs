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

using System.Reflection;
using System.Runtime.InteropServices;

namespace Heimdall.Rdp.Tests;

/// <summary>
/// The Win32 path of the credential autofill presses a button only when the dialog has it enabled.
/// The dialog is built of real controls that are never shown.
/// </summary>
public sealed class CredentialAutofillWin32SubmitTests
{
    private const uint WsPopup = 0x80000000;
    private const uint WsChild = 0x40000000;
    private const uint WsDisabled = 0x08000000;
    private const uint EsPassword = 0x0020;
    private const uint BsAutoCheckBox = 0x0003;
    private const uint BmGetCheck = 0x00F0;

    [Fact]
    public void ADisabledConfirmationButton_IsNotReportedAsPressed()
        => Assert.False(Submit(("OK", WsDisabled)));

    // The prompt may still be drawing itself: the next scan looks again instead of giving up.
    [Fact]
    public void OnlyDisabledButtonsWithNoKnownLabel_WaitForTheNextScan()
        => Assert.False(Submit(("Zzz", WsDisabled)));

    // A prompt normally keeps Cancel enabled: a known confirmation that is not yet enabled is
    // still waited for.
    [Fact]
    public void ADisabledConfirmationButtonBesideAnEnabledCancel_WaitsForTheNextScan()
        => Assert.False(Submit(("OK", WsDisabled), ("Cancel", 0)));

    [Fact]
    public void AnEnabledUnknownButton_Stops()
        => Assert.Throws<UnrecognizedCredentialConfirmationException>(() => Submit(("Zzz", 0)));

    [Fact]
    public void AnEnabledConfirmationButton_IsPressed()
        => Assert.True(Submit(("OK", 0)));

    // The prompt stays the user's to complete: a later scan leaves what is in the field alone.
    [Fact]
    public void ALaterScanOfAPromptStillDisabled_DoesNotRewriteTheField()
        => OnWrittenPrompt((edit, _, laterScan) =>
        {
            Assert.False(laterScan());
            Assert.Equal(TypedText, ReadText(edit));
        });

    [Fact]
    public void ALaterScanOfAPromptNowEnabled_PressesWithoutRewritingTheField()
        => OnWrittenPrompt(
            (edit, confirmation, laterScan) =>
            {
                EnableWindow(confirmation, true);

                Assert.True(laterScan());
                Assert.True(IsChecked(confirmation));
                Assert.Equal(SavedText, ReadText(edit));
            },
            retype: false);

    // The user may be half way through typing: pressing then is a failed logon, which counts
    // towards account lockout.
    [Fact]
    public void ALaterScanAfterUserInput_PressesNothingAndStops()
    {
        uint tick = 100;
        OnWrittenPrompt(
            (edit, confirmation, laterScan) =>
            {
                tick++;
                EnableWindow(confirmation, true);

                Assert.Throws<UnrecognizedCredentialConfirmationException>(() => laterScan());
                Assert.False(IsChecked(confirmation));
                Assert.Equal(TypedText, ReadText(edit));
            },
            readTick: () => tick);
    }

    [Fact]
    public void ALaterScanAfterUserInput_StopsEvenWhileStillDisabled()
    {
        uint tick = 100;
        OnWrittenPrompt(
            (_, _, laterScan) =>
            {
                tick++;

                Assert.Throws<UnrecognizedCredentialConfirmationException>(() => laterScan());
            },
            readTick: () => tick);
    }

    // The tick read when the password went in, then on the later scan.
    [Theory]
    [InlineData(null, 100u)]
    [InlineData(100u, null)]
    [InlineData(null, null)]
    public void AnInputTickThatCannotBeRead_CountsAsInput(uint? atWrite, uint? later)
    {
        uint? tick = atWrite;
        OnWrittenPrompt(
            (_, confirmation, laterScan) =>
            {
                tick = later;
                EnableWindow(confirmation, true);

                Assert.Throws<UnrecognizedCredentialConfirmationException>(() => laterScan());
                Assert.False(IsChecked(confirmation));
            },
            readTick: () => tick);
    }

    // Looking for the button takes time: input that arrives meanwhile still holds the press back.
    // The Win32 path on its own: UI Automation does not list the buttons of a window never shown.
    [Fact]
    public void TheWin32Path_ChecksForInputJustBeforeThePress()
        => OnWrittenPrompt(
            (_, confirmation, _) =>
            {
                EnableWindow(confirmation, true);
                Action beforePress = () => throw new UnrecognizedCredentialConfirmationException();

                TargetInvocationException thrown = Assert.Throws<TargetInvocationException>(() =>
                    typeof(CredentialAutofill)
                        .GetMethod("TryPressConfirmationViaWin32", BindingFlags.Static | BindingFlags.NonPublic)!
                        .Invoke(null, [InfoFor(GetParent(confirmation)), beforePress]));

                Assert.IsType<UnrecognizedCredentialConfirmationException>(thrown.InnerException);
                Assert.False(IsChecked(confirmation));
            },
            retype: false);

    // A confirmation that never becomes pressable ends the watch instead of holding it to its end.
    [Fact]
    public void APromptThatStaysDisabled_IsLeftToTheUserAfterAFewScans()
        => OnWrittenPrompt((_, _, laterScan) =>
            Assert.Throws<UnrecognizedCredentialConfirmationException>(() =>
            {
                for (var scan = 0; scan < 100; scan++)
                {
                    Assert.False(laterScan());
                }
            }));

    // The first scan can reach the Win32 path after UI Automation has already written: what is left
    // of that scan must not write again, nor forget what it saw before the first write.
    [Fact]
    public void TheRestOfAScanThatWrote_NeitherRewritesNorPressesAfterInput()
    {
        uint tick = 100;
        OnWrittenPrompt(
            (edit, confirmation, restOfScan) =>
            {
                tick++;
                EnableWindow(confirmation, true);

                Assert.Throws<UnrecognizedCredentialConfirmationException>(() => restOfScan());
                Assert.False(IsChecked(confirmation));
                Assert.Equal(TypedText, ReadText(edit));
            },
            readTick: () => tick,
            resumeWith: "TryInjectPasswordViaWin32");
    }

    [Fact]
    public void TheRestOfAScanThatWrote_PressesWithoutRewritingWhenNothingWasTyped()
        => OnWrittenPrompt(
            (edit, confirmation, restOfScan) =>
            {
                EnableWindow(confirmation, true);

                Assert.True(restOfScan());
                Assert.True(IsChecked(confirmation));
                Assert.Equal(TypedText, ReadText(edit));
            },
            resumeWith: "TryInjectPasswordViaWin32");

    // A character typed between the write and the press is part of what would be submitted.
    [Fact]
    public void TheFirstScanPress_IsHeldBackByInputSinceTheWrite()
    {
        IntPtr dialog = Create("Static", string.Empty, WsPopup, IntPtr.Zero);
        try
        {
            IntPtr edit = Create("Edit", string.Empty, WsChild | EsPassword, dialog);
            IntPtr confirmation = Create("Button", "OK", WsChild | BsAutoCheckBox, dialog);
            uint tick = 100;
            CredentialAutofill.PromptFillState state = new(() => tick++);

            Assert.Throws<UnrecognizedCredentialConfirmationException>(
                () => Invoke("TryInjectPasswordViaWin32", InfoFor(dialog), state));
            Assert.False(IsChecked(confirmation));
            Assert.Equal(SavedText, ReadText(edit));
        }
        finally
        {
            DestroyWindow(dialog);
        }
    }

    private const string SavedText = "x";
    private const string TypedText = "typed";

    private static CredentialAutofill.WindowInfo InfoFor(IntPtr dialog)
        => new(dialog, string.Empty, "Static", Environment.ProcessId, string.Empty);

    // A prompt whose confirmation was disabled when the password went in, then retyped by the user
    // unless told otherwise. No input is seen unless the test moves the tick: the real one would
    // follow whoever is at the machine.
    private static void OnWrittenPrompt(
        Action<IntPtr, IntPtr, Func<bool>> assert,
        bool retype = true,
        Func<uint?>? readTick = null,
        string resumeWith = "InjectPassword")
    {
        IntPtr dialog = Create("Static", string.Empty, WsPopup, IntPtr.Zero);
        try
        {
            IntPtr edit = Create("Edit", string.Empty, WsChild | EsPassword, dialog);
            IntPtr confirmation = Create("Button", "OK", WsChild | WsDisabled | BsAutoCheckBox, dialog);
            Create("Button", "Cancel", WsChild, dialog);
            CredentialAutofill.WindowInfo info = InfoFor(dialog);
            CredentialAutofill.PromptFillState state = new(readTick ?? (() => 100u));

            Assert.False(Invoke("TryInjectPasswordViaWin32", info, state));
            Assert.True(state.PasswordWritten);
            if (retype)
            {
                Assert.True(SetWindowText(edit, TypedText));
            }

            assert(edit, confirmation, () => Invoke(resumeWith, info, state));
        }
        finally
        {
            DestroyWindow(dialog);
        }
    }

    private static bool Invoke(
        string methodName,
        CredentialAutofill.WindowInfo info,
        CredentialAutofill.PromptFillState state)
    {
        MethodInfo method = typeof(CredentialAutofill).GetMethod(
            methodName, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(methodName + " not found.");
        try
        {
            return (bool)method.Invoke(null, [info, "x".ToCharArray(), state])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    private static bool IsChecked(IntPtr button)
        => SendMessage(button, BmGetCheck, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;

    private static string ReadText(IntPtr handle)
    {
        var text = new System.Text.StringBuilder(64);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    private static bool Submit(params (string Label, uint Style)[] buttons)
    {
        IntPtr dialog = Create("Static", string.Empty, WsPopup, IntPtr.Zero);
        try
        {
            Create("Edit", string.Empty, WsChild | EsPassword, dialog);
            foreach ((string label, uint style) in buttons)
            {
                Create("Button", label, WsChild | style, dialog);
            }

            CredentialAutofill.WindowInfo info = new(dialog, string.Empty, "Static", Environment.ProcessId, string.Empty);
            return Invoke("TryInjectPasswordViaWin32", info, new CredentialAutofill.PromptFillState(() => 100u));
        }
        finally
        {
            DestroyWindow(dialog);
        }
    }

    private static IntPtr Create(string className, string text, uint style, IntPtr parent)
    {
        IntPtr handle = CreateWindowEx(
            0, className, text, style, 0, 0, 10, 10, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, handle);
        return handle;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(IntPtr handle, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowTextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowText(IntPtr handle, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr handle, System.Text.StringBuilder text, int capacity);
}
