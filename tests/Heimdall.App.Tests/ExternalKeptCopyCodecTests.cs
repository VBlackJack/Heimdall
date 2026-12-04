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

using Heimdall.App.Services;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The decoding of a staged external-editor copy for the recovered-edits store: whatever the
/// editor wrote, the text and encoding the store keeps write back to exactly the same bytes.
/// </summary>
public sealed class ExternalKeptCopyCodecTests
{
    [Theory]
    [InlineData("68 C3 A9 6C 6C 6F", false, RecoveredEditEncodingKind.Utf8)]
    [InlineData("EF BB BF 68 C3 A9", false, RecoveredEditEncodingKind.Utf8Bom)]
    [InlineData("FF FE 68 00 E9 00", false, RecoveredEditEncodingKind.Utf16LittleEndian)]
    [InlineData("FE FF 00 68 00 E9", false, RecoveredEditEncodingKind.Utf16BigEndian)]
    [InlineData("FF FE 00 00 68 00 00 00", false, RecoveredEditEncodingKind.Utf32LittleEndian)]
    [InlineData("63 61 66 E9", true, RecoveredEditEncodingKind.Latin1)]
    [InlineData("EF BB BF 68 FF FE", true, RecoveredEditEncodingKind.Latin1)]
    [InlineData("FF FE 68 00 E9", true, RecoveredEditEncodingKind.Latin1)]
    [InlineData("00 00 00", false, RecoveredEditEncodingKind.Utf8)]
    [InlineData("", false, RecoveredEditEncodingKind.Utf8)]
    public void WhateverTheEditorWrote_TheKeptTextWritesBackToTheSameBytes(
        string hex,
        bool expectedFallback,
        RecoveredEditEncodingKind expectedKind)
    {
        byte[] original = Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal));

        RemoteTextFileCodec.DecodeExact(
            original,
            out string text,
            out RecoveredEditEncodingKind kind,
            out ReadOnlyMemory<byte> preamble,
            out bool fallback);

        RemoteTextDocument document = RemoteTextFileCodec.DocumentFor(kind, preamble);
        byte[] restored = [.. preamble.ToArray(), .. document.Encoding.GetBytes(text)];
        Assert.Equal(original, restored);
        Assert.Equal(expectedFallback, fallback);
        Assert.Equal(expectedKind, kind);
    }
}
