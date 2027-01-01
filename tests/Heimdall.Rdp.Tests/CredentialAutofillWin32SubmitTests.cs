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
        => OnWrittenPrompt((edit, confirmation, laterScan) =>
        {
            EnableWindow(confirmation, true);

            Assert.True(laterScan());
            Assert.Equal(TypedText, ReadText(edit));
        });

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

    private const string TypedText = "typed";

    // A prompt whose confirmation was disabled when the password went in, then retyped by the user.
    private static void OnWrittenPrompt(Action<IntPtr, IntPtr, Func<bool>> assert)
    {
        IntPtr dialog = Create("Static", string.Empty, WsPopup, IntPtr.Zero);
        try
        {
            IntPtr edit = Create("Edit", string.Empty, WsChild | EsPassword, dialog);
            IntPtr confirmation = Create("Button", "OK", WsChild | WsDisabled, dialog);
            Create("Button", "Cancel", WsChild, dialog);
            CredentialAutofill.WindowInfo info = new(dialog, string.Empty, "Static", Environment.ProcessId, string.Empty);
            CredentialAutofill.PromptFillState state = new();

            Assert.False(Invoke("TryInjectPasswordViaWin32", info, state));
            Assert.True(state.PasswordWritten);
            Assert.True(SetWindowText(edit, TypedText));

            assert(edit, confirmation, () => Invoke("InjectPassword", info, state));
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
            return Invoke("TryInjectPasswordViaWin32", info, new CredentialAutofill.PromptFillState());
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
