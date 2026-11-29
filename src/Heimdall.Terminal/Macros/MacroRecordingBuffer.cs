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

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Models;
using Heimdall.Terminal.Logging;

namespace Heimdall.Terminal.Macros;

/// <summary>
/// Collects what a user types while a macro is recorded, and leaves out what is typed at a
/// password prompt. The remote shell switches echo off without telling the client, so the only
/// signal available is the prompt text itself: when the line being written ends with a password
/// prompt, the typed input is dropped until it is submitted or cancelled.
/// </summary>
/// <remarks>
/// Output arrives on the transport thread and input on the UI thread, so every member takes the
/// same lock. Input typed after a line terminator and before the next partial line of output is
/// held, because the prompt it answers may not have been drawn yet; that output decides whether
/// it is kept. A prompt without a prompt word (a PIN, <c>read -s</c> with a custom text) is not
/// detected.
/// </remarks>
public sealed partial class MacroRecordingBuffer
{
    /// <summary>Longest stretch of the current output line that is kept for prompt detection.</summary>
    public const int MaxLineTailChars = 512;

    private const char CarriageReturn = '\r';
    private const char LineFeed = '\n';
    private const char EndOfText = '\u0003';
    private const char EndOfTransmission = '\u0004';

    private const int PromptRegexTimeoutMilliseconds = 2000;

    private static readonly string[] PartialPromptFragments = ["pass", "mot de", "kennw", "contras"];

    private static readonly string[] PromptWordStarts =
        ["password", "passphrase", "passwort", "kennwort", "contrasena", "contrase\u00F1a", "mot"];

    private readonly object _gate = new();
    private readonly List<MacroEntry> _entries = [];
    private readonly List<MacroEntry> _held = [];
    private readonly Stopwatch _stopwatch = new();
    private readonly StreamingUtf8Decoder _decoder = new();
    private readonly StreamingAnsiStripper _stripper = new();
    private string _lineTail = string.Empty;
    private string _heldEcho = string.Empty;
    private bool _recording;
    private bool _latched;
    private bool _awaitingPrompt;

    /// <summary>Clears the previous recording and begins a new one.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _entries.Clear();
            _held.Clear();
            _heldEcho = string.Empty;
            _latched = false;
            _awaitingPrompt = false;
            _stopwatch.Restart();
            _recording = true;
        }
    }

    /// <summary>
    /// Stops the recording and returns what was captured. Input still held for a prompt that
    /// never came is dropped.
    /// </summary>
    public List<MacroEntry> Stop()
    {
        lock (_gate)
        {
            _recording = false;
            _stopwatch.Stop();
            _held.Clear();
            _heldEcho = string.Empty;
            _latched = false;
            _awaitingPrompt = false;
            return new List<MacroEntry>(_entries);
        }
    }

    /// <summary>Feeds terminal output, which keeps the current line and settles held input.</summary>
    public void ObserveOutput(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            string text = _stripper.Strip(_decoder.DecodeChunk(data));
            AdvanceLineTail(text);

            if (_lineTail.Length == 0)
            {
                return;
            }

            bool endsWithPrompt = EndsWithPasswordPrompt();
            if (_held.Count > 0 && !endsWithPrompt && (IsEchoOfHeldInput() || LooksLikePartialPrompt()))
            {
                // The shell is echoing the typeahead, or a prompt is still being drawn: neither
                // says yet whether the held input answered a password prompt.
                return;
            }

            // A partial line is on screen: either a prompt, which any held input answered, or
            // ordinary output, which it was not an answer to.
            _awaitingPrompt = false;
            if (_held.Count == 0)
            {
                return;
            }

            List<MacroEntry> held = [.. _held];
            _held.Clear();
            _heldEcho = string.Empty;
            if (endsWithPrompt)
            {
                _latched = true;
                LogSkipped();
                foreach (MacroEntry entry in held)
                {
                    DropWhileLatched(entry.Input);
                }
            }
            else
            {
                _entries.AddRange(held);
            }
        }
    }

    /// <summary>Records one input message unless it answers a password prompt.</summary>
    public void Add(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
        {
            return;
        }

        string input = Encoding.UTF8.GetString(data);
        lock (_gate)
        {
            if (!_recording)
            {
                return;
            }

            if (_latched)
            {
                DropWhileLatched(input);
                return;
            }

            // Checked whatever the hold state: a password retyped after a rejected one arrives with
            // the prompt on screen and typeahead already settled.
            if (EndsWithPasswordPrompt())
            {
                _latched = true;
                LogSkipped();
                DropWhileLatched(input);
                return;
            }

            int delayMs = (int)_stopwatch.ElapsedMilliseconds;
            _stopwatch.Restart();
            MacroEntry entry = new() { Input = input, DelayMs = delayMs };

            if (_awaitingPrompt)
            {
                _held.Add(entry);
                NoteHeldEcho(input);
                return;
            }

            _entries.Add(entry);
            if (input.AsSpan().IndexOfAny(CarriageReturn, LineFeed) >= 0)
            {
                _awaitingPrompt = true;
            }
        }
    }

    private void NoteHeldEcho(string input)
    {
        int lastBreak = input.AsSpan().LastIndexOfAny(CarriageReturn, LineFeed);
        string afterBreak = lastBreak >= 0 ? input[(lastBreak + 1)..] : input;
        string printable = new([.. afterBreak.Where(character => !char.IsControl(character))]);
        _heldEcho = lastBreak >= 0 ? printable : _heldEcho + printable;
    }

    private bool IsEchoOfHeldInput() =>
        _heldEcho.StartsWith(_lineTail, StringComparison.Ordinal);

    private bool LooksLikePartialPrompt()
    {
        foreach (string fragment in PartialPromptFragments)
        {
            if (_lineTail.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        int start = _lineTail.Length;
        while (start > 0 && char.IsLetter(_lineTail[start - 1]))
        {
            start--;
        }

        ReadOnlySpan<char> word = _lineTail.AsSpan(start);
        if (word.IsEmpty)
        {
            return false;
        }

        foreach (string promptWord in PromptWordStarts)
        {
            if (promptWord.AsSpan().StartsWith(word, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void DropWhileLatched(string input)
    {
        _stopwatch.Restart();
        if (input.AsSpan().IndexOfAny(CarriageReturn, LineFeed) >= 0
            || input.AsSpan().IndexOfAny(EndOfText, EndOfTransmission) >= 0)
        {
            // The answer was submitted or cancelled. What is typed next may be typeahead for a
            // prompt that has not been drawn yet, so it waits for the next output.
            _latched = false;
            _awaitingPrompt = true;
        }
    }

    private void AdvanceLineTail(string text)
    {
        int lastBreak = text.AsSpan().LastIndexOfAny(CarriageReturn, LineFeed);
        string tail = lastBreak >= 0 ? text[(lastBreak + 1)..] : _lineTail + text;
        _lineTail = tail.Length > MaxLineTailChars ? tail[^MaxLineTailChars..] : tail;
    }

    private bool EndsWithPasswordPrompt()
    {
        if (_lineTail.Length == 0)
        {
            return false;
        }

        try
        {
            return HiddenInputPrompt().IsMatch(_lineTail);
        }
        catch (RegexMatchTimeoutException)
        {
            // Could not tell: leaving a password out of a macro is the safe error.
            return true;
        }
    }

    // A password prompt at the end of the line. Wider than the masking rule, which only needs the
    // common forms: here a missed prompt records a secret, so a prompt word followed by anything
    // up to a final colon counts.
    [GeneratedRegex(
        "(?<![A-Za-z])(?:pass(?:word|[ -]?phrase)|mot de passe|passwort|kennwort|contrase(?:n|\u00F1)a)[^\r\n]{0,160}:[ \t]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        PromptRegexTimeoutMilliseconds)]
    private static partial Regex HiddenInputPrompt();

    private static void LogSkipped()
    {
        Heimdall.Core.Logging.FileLogger.Info("Macro recording skipped input typed at a hidden-input prompt");
    }
}
