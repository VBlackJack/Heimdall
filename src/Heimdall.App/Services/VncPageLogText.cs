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

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Heimdall.App.Services;

/// <summary>
/// What the application log keeps of the messages the VNC page sends: a level that is one of a
/// known few, lengths, and the numbers and flags of a disconnect, never a text.
/// </summary>
/// <remarks>
/// The page relays what noVNC and the remote server say: console lines that can hold the URL it
/// connects to, the reason of a refused sign-in, the desktop name, the text of a failure. All of
/// it is remote text, which can name a host, an account or a value.
/// </remarks>
internal static class VncPageLogText
{
    private const string OtherLevel = "other";

    private const string UnreadableDetailFormat = "VNC disconnect detail: unreadable payload, length={0}";

    private static readonly string[] KnownLevels = ["error", "warn", "info", "log", "debug"];

    // The members of a disconnect detail whose values are flags or numbers that name no one.
    private static readonly string[] StructuredDetailKeys = ["clean", "wasClean", "code"];

    /// <summary>The level of a console line when it is a known one, otherwise "other".</summary>
    internal static string Level(string? raw) =>
        Array.IndexOf(KnownLevels, raw) >= 0 ? raw! : OtherLevel;

    // What the bundled rfb.js writes when the socket closes ("Failed when connecting: Connection
    // closed (code: 1006)" or "Failed while connected: ..."): the start of the line is the
    // library's own fixed wording and the close code is up to five digits. Anything after the
    // digits (the server's reason) is never read.
    private static readonly Regex SocketClosedLine = new(
        @"^Failed (?<phase>when connecting|while connected): (?:Connection closed \(code: (?<code>[0-9]{1,5})[,)])?",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// The log line of a console message of the page ("level:text"): the level and the length of
    /// the text. When the text is the library's socket failure line, the phase (fixed wording of
    /// ours) and the close code (digits only) are added; nothing else of the text is copied.
    /// </summary>
    internal static string ConsoleLine(string payload, out string level)
    {
        int separator = payload.IndexOf(':', StringComparison.Ordinal);
        string rawLevel = separator > 0 ? payload[..separator] : string.Empty;
        string text = separator >= 0 ? payload[(separator + 1)..] : payload;
        level = Level(rawLevel);
        string line = string.Format(CultureInfo.InvariantCulture, "VNC console [{0}]: length={1}", level, text.Length);

        Match closed = SocketClosedLine.Match(text);
        if (!closed.Success)
        {
            return line;
        }

        string phase = closed.Groups["phase"].Value == "when connecting" ? "connecting" : "connected";
        line += " phase=" + phase;
        if (closed.Groups["code"].Success)
        {
            line += " code=" + closed.Groups["code"].Value;
        }

        return line;
    }

    /// <summary>
    /// The log line of a disconnect detail (a JSON object): its flags and numbers from a short
    /// list of members, and how many members were left out. A payload that does not parse as an
    /// object gives a fixed line with its length.
    /// </summary>
    internal static string DisconnectDetailLine(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return string.Format(CultureInfo.InvariantCulture, UnreadableDetailFormat, payload.Length);
            }

            List<string> parts = [];
            int total = 0;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                total++;
                if (Array.IndexOf(StructuredDetailKeys, property.Name) < 0)
                {
                    continue;
                }

                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        parts.Add(property.Name + "=" + (property.Value.ValueKind == JsonValueKind.True ? "true" : "false"));
                        break;
                    case JsonValueKind.Number when property.Value.TryGetInt64(out long number):
                        parts.Add(property.Name + "=" + number.ToString(CultureInfo.InvariantCulture));
                        break;
                    default:
                        break;
                }
            }

            parts.Add("omitted=" + (total - parts.Count).ToString(CultureInfo.InvariantCulture));
            return "VNC disconnect detail: " + string.Join(' ', parts);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // A lone surrogate in the text makes the parser throw ArgumentException, and an
            // escaped one in a member name makes reading the name throw InvalidOperationException.
            return string.Format(CultureInfo.InvariantCulture, UnreadableDetailFormat, payload.Length);
        }
    }

    /// <summary>
    /// The log line of an error message of the page: the session as <c>LogIdentity.Session</c>
    /// wrote it, and the length of the message.
    /// </summary>
    internal static string ErrorLine(string sessionLabel, string message) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "VNC error for {0}: length={1}",
            sessionLabel,
            message.Length);

    /// <summary>
    /// The log line of a refused sign-in: the resource key chosen for it. The reason the server
    /// gives is shown to the user and never written here.
    /// </summary>
    internal static string SecurityFailureLine(string messageKey) =>
        string.Format(CultureInfo.InvariantCulture, "VNC server refused the sign-in ({0})", messageKey);
}
