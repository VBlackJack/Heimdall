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
/// signal available is the text on screen.
/// </summary>
/// <remarks>
/// <para>Output arrives on the transport thread and input on the UI thread, so every member takes
/// the same lock.</para>
/// <para>Three states. <b>Idle</b>: the shell is waiting at its prompt, input is recorded at once,
/// up to and including its first Enter; the rest of the input is held. <b>Hold</b>: a command is
/// running, typed input is held. A held line is recorded only when a fresh shell prompt is drawn
/// (one line per prompt, so a line typed ahead for a program that asks for a secret is never
/// released by the prompt of the command before it); a line on screen that is not a shell prompt
/// taints the hold, and a tainted hold drops what it holds at the next prompt. <b>Latched</b>: a
/// password prompt is on screen, input is dropped until Enter, Ctrl+C or Ctrl+D. Nothing ever
/// commits held input on a timer.</para>
/// <para>A shell prompt is a line ending in <c>$</c>, <c>#</c> or the heavy right-pointing
/// angle, then blanks, with no password word on it; <c>%</c> and <c>&gt;</c> count only when the
/// line on screen at the start of the recording ended with that character. A prompt that is not
/// recognised (a right-hand prompt, another ending) leaves the hold in place: nothing typed after
/// the first Enter is recorded. That is the intended fail-closed behaviour.</para>
/// </remarks>
public sealed partial class MacroRecordingBuffer
{
    /// <summary>Longest stretch of the current output line that is kept for prompt detection.</summary>
    public const int MaxLineTailChars = 512;

    private const char CarriageReturn = '\r';
    private const char LineFeed = '\n';
    private const char EndOfText = '\u0003';
    private const char EndOfTransmission = '\u0004';
    private const char HeavyAngle = '\u276F';
    private const int MaxPromptBlanks = 8;
    private const int PromptRegexTimeoutMilliseconds = 2000;
    private const string BracketedPasteStart = "\u001b[200~";
    private const string BracketedPasteEnd = "\u001b[201~";

    private readonly object _gate = new();
    private readonly List<MacroEntry> _entries = [];
    private readonly List<MacroEntry> _held = [];
    private readonly HashSet<char> _learnedPromptChars = [];
    private readonly Stopwatch _stopwatch = new();
    private readonly StreamingUtf8Decoder _decoder = new();
    private readonly StreamingAnsiStripper _stripper = new();
    private string _lineTail = string.Empty;
    private bool _recording;
    private Mode _mode = Mode.Idle;
    private bool _tainted;
    private bool _lineSinceHold;

    private enum Mode
    {
        Idle,
        Hold,
        Latched,
    }

    /// <summary>Clears the previous recording and begins a new one.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _entries.Clear();
            _held.Clear();
            _learnedPromptChars.Clear();
            _stopwatch.Restart();
            _recording = true;

            if (EndsWithPromptCharacter(_lineTail, out char promptCharacter, includeLearnable: true)
                && !HasPasswordWord(_lineTail))
            {
                if (promptCharacter is '%' or '>')
                {
                    _learnedPromptChars.Add(promptCharacter);
                }

                _mode = Mode.Idle;
                return;
            }

            BeginHold(tainted: true);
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
            _mode = Mode.Idle;
            _tainted = false;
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

            if (_mode != Mode.Hold)
            {
                return;
            }

            if (text.AsSpan().IndexOfAny(CarriageReturn, LineFeed) >= 0)
            {
                _lineSinceHold = true;
            }

            if (_lineTail.Length == 0)
            {
                return;
            }

            if (EndsWithPasswordPrompt())
            {
                LatchAndDropHeld();
                return;
            }

            if (!_lineSinceHold)
            {
                return;
            }

            if (EndsWithPromptCharacter(_lineTail, out _, includeLearnable: false) && !HasPasswordWord(_lineTail))
            {
                OnShellPrompt();
                return;
            }

            if (TryPromptWithEcho(out string prompt, out string echo)
                && !HasPasswordWord(prompt)
                && IsPrefixOfFirstHeldLine(echo))
            {
                if (_tainted)
                {
                    // Echo of typeahead proves nothing about a hold that saw a non-prompt line.
                    _held.Clear();
                    BeginHold(tainted: false);
                    return;
                }

                ReleaseFirstHeldLine();
                return;
            }

            _tainted = true;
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

            if (_mode == Mode.Latched)
            {
                DropWhileLatched(input);
                return;
            }

            // Checked whatever the state: a password retyped after a rejected one arrives with
            // the prompt on screen.
            if (EndsWithPasswordPrompt())
            {
                LatchAndDropHeld();
                DropWhileLatched(input);
                return;
            }

            int delayMs = (int)_stopwatch.ElapsedMilliseconds;
            _stopwatch.Restart();

            if (_mode == Mode.Hold)
            {
                _held.Add(new MacroEntry { Input = input, DelayMs = delayMs });
                return;
            }

            int cut = FirstLineEndExclusive(input);
            if (cut < 0)
            {
                _entries.Add(new MacroEntry { Input = input, DelayMs = delayMs });
                return;
            }

            _entries.Add(new MacroEntry { Input = input[..cut], DelayMs = delayMs });
            BeginHold(tainted: false);
            if (cut < input.Length)
            {
                _held.Add(new MacroEntry { Input = input[cut..], DelayMs = 0 });
            }
        }
    }

    private static int FirstLineEndExclusive(string input)
    {
        if (input.StartsWith(BracketedPasteStart, StringComparison.Ordinal)
            && input.Contains(BracketedPasteEnd, StringComparison.Ordinal))
        {
            // A paste is one gesture: it is not split at an Enter it contains.
            return input.AsSpan().IndexOfAny(CarriageReturn, LineFeed) >= 0 ? input.Length : -1;
        }

        int index = input.AsSpan().IndexOfAny(CarriageReturn, LineFeed);
        if (index < 0)
        {
            return -1;
        }

        int cut = index + 1;
        if (input[index] == CarriageReturn && cut < input.Length && input[cut] == LineFeed)
        {
            cut++;
        }

        return cut;
    }

    private void BeginHold(bool tainted)
    {
        _mode = Mode.Hold;
        _tainted = tainted;
        _lineSinceHold = false;
    }

    private void LatchAndDropHeld()
    {
        _mode = Mode.Latched;
        LogSkipped();
        List<MacroEntry> dropped = [.. _held];
        _held.Clear();
        foreach (MacroEntry entry in dropped)
        {
            DropWhileLatched(entry.Input);
        }
    }

    private void DropWhileLatched(string input)
    {
        _stopwatch.Restart();
        if (input.AsSpan().IndexOfAny(CarriageReturn, LineFeed) >= 0
            || input.AsSpan().IndexOfAny(EndOfText, EndOfTransmission) >= 0)
        {
            // The answer was submitted or cancelled. The prompt that follows may be a rejection
            // and a new request, so what comes next is held and tainted.
            BeginHold(tainted: true);
        }
    }

    private void OnShellPrompt()
    {
        if (_tainted)
        {
            _held.Clear();
            _mode = Mode.Idle;
            return;
        }

        if (_held.Count == 0)
        {
            _mode = Mode.Idle;
            return;
        }

        ReleaseFirstHeldLine();
    }

    private void ReleaseFirstHeldLine()
    {
        // The held entries up to and including the first Enter are recorded; the rest stays held.
        List<MacroEntry> released = [];
        while (_held.Count > 0)
        {
            MacroEntry next = _held[0];
            int cut = FirstLineEndExclusive(next.Input);
            if (cut < 0)
            {
                released.Add(next);
                _held.RemoveAt(0);
                continue;
            }

            released.Add(new MacroEntry { Input = next.Input[..cut], DelayMs = next.DelayMs });
            if (cut < next.Input.Length)
            {
                _held[0] = new MacroEntry { Input = next.Input[cut..], DelayMs = 0 };
            }
            else
            {
                _held.RemoveAt(0);
            }

            _entries.AddRange(released);
            BeginHold(tainted: false);
            return;
        }

        // No Enter among what was held: a half-typed line was typed at this prompt. It is
        // recorded, and the shell is waiting at its prompt again.
        _entries.AddRange(released);
        _mode = Mode.Idle;
    }

    private bool IsPrefixOfFirstHeldLine(string echo)
    {
        if (echo.Length == 0 || _held.Count == 0)
        {
            return false;
        }

        StringBuilder line = new();
        foreach (MacroEntry entry in _held)
        {
            int cut = FirstLineEndExclusive(entry.Input);
            string part = cut < 0 ? entry.Input : entry.Input[..cut];
            line.Append(part);
            if (cut >= 0)
            {
                return LineStartsWith(line.ToString().TrimEnd(CarriageReturn, LineFeed), echo);
            }
        }

        // A half-typed line: compare against what has been typed so far.
        return LineStartsWith(line.ToString(), echo);
    }

    private static bool LineStartsWith(string text, string echo) =>
        text.All(character => !char.IsControl(character))
        && text.StartsWith(echo, StringComparison.Ordinal);

    private bool TryPromptWithEcho(out string prompt, out string echo)
    {
        for (int index = 0; index < _lineTail.Length; index++)
        {
            if (!IsPromptCharacter(_lineTail[index], includeLearnable: false)
                || index + 1 >= _lineTail.Length
                || !IsBlank(_lineTail[index + 1]))
            {
                continue;
            }

            int end = index + 1;
            while (end < _lineTail.Length && IsBlank(_lineTail[end]) && end - index <= MaxPromptBlanks)
            {
                end++;
            }

            if (end < _lineTail.Length && !IsBlank(_lineTail[end]))
            {
                prompt = _lineTail[..end];
                echo = _lineTail[end..];
                return true;
            }
        }

        prompt = string.Empty;
        echo = string.Empty;
        return false;
    }

    private void AdvanceLineTail(string text)
    {
        int lastBreak = text.AsSpan().LastIndexOfAny(CarriageReturn, LineFeed);
        string tail = lastBreak >= 0 ? text[(lastBreak + 1)..] : _lineTail + text;
        _lineTail = tail.Length > MaxLineTailChars ? tail[^MaxLineTailChars..] : tail;
    }

    private static bool IsBlank(char character) => character is ' ' or '\t';

    private bool IsPromptCharacter(char character, bool includeLearnable) =>
        character is '$' or '#' or HeavyAngle
        || (character is '%' or '>' && (includeLearnable || _learnedPromptChars.Contains(character)));

    /// <summary>Whether the line ends with a prompt character followed by one to eight blanks.</summary>
    private bool EndsWithPromptCharacter(string line, out char promptCharacter, bool includeLearnable)
    {
        promptCharacter = '\0';
        int end = line.Length;
        while (end > 0 && IsBlank(line[end - 1]))
        {
            end--;
        }

        int blanks = line.Length - end;
        if (end == 0 || blanks < 1 || blanks > MaxPromptBlanks)
        {
            return false;
        }

        promptCharacter = line[end - 1];
        return IsPromptCharacter(promptCharacter, includeLearnable);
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

    private static bool HasPasswordWord(string line)
    {
        try
        {
            return PasswordWord().IsMatch(line);
        }
        catch (RegexMatchTimeoutException)
        {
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

    // A password word anywhere on the line, bounded on both sides so a host named "passbolt" or
    // "compass" is not one: such a line asks for a secret whatever its last character is.
    [GeneratedRegex(
        "(?<![A-Za-z])(?:password|passwort|pass[ -]?phrase|passcode|pass|mot de passe|kennwort|contrase(?:n|\u00F1)a|pin)(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        PromptRegexTimeoutMilliseconds)]
    private static partial Regex PasswordWord();

    private static void LogSkipped()
    {
        Heimdall.Core.Logging.FileLogger.Info("Macro recording skipped input typed at a hidden-input prompt");
    }
}
