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

using System.IO;
using System.Text;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.App.Services;

internal sealed record RemoteTextDocument(
    string Text,
    Encoding Encoding,
    ReadOnlyMemory<byte> Preamble)
{
    /// <summary>
    /// True when the bytes were not valid UTF-8 and were read as Latin-1 instead. The editor says
    /// so, and the save writes Latin-1 back.
    /// </summary>
    public bool DecodedWithFallback { get; init; }
}

internal static class RemoteTextFileCodec
{
    private static readonly Encoding Utf32LittleEndian = new UTF32Encoding(
        bigEndian: false,
        byteOrderMark: true,
        throwOnInvalidCharacters: true);

    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(
        bigEndian: true,
        byteOrderMark: true,
        throwOnInvalidCharacters: true);

    private static readonly Encoding Utf8Bom = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: true,
        throwOnInvalidBytes: true);

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly Encoding Utf16LittleEndian = new UnicodeEncoding(
        bigEndian: false,
        byteOrderMark: true,
        throwOnInvalidBytes: true);

    private static readonly Encoding Utf16BigEndian = new UnicodeEncoding(
        bigEndian: true,
        byteOrderMark: true,
        throwOnInvalidBytes: true);

    private static readonly Encoding[] BomEncodings =
    [
        Utf32LittleEndian,
        Utf32BigEndian,
        Utf8Bom,
        Utf16LittleEndian,
        Utf16BigEndian
    ];

    /// <summary>
    /// Latin-1 that throws on a character it has no place for, where the shared instance writes a
    /// question mark. Only the recovered-edit writer uses it.
    /// </summary>
    private static readonly Encoding StrictLatin1 = CreateStrictLatin1();

    internal static async Task<RemoteTextDocument> ReadAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, cancellationToken);
        (Encoding Encoding, int PreambleLength) detected = DetectEncoding(bytes);
        string text;
        bool decodedWithFallback = false;
        try
        {
            text = detected.Encoding.GetString(
                bytes,
                detected.PreambleLength,
                bytes.Length - detected.PreambleLength);
        }
        catch (DecoderFallbackException) when (detected.PreambleLength == 0)
        {
            // No byte order mark and not valid UTF-8: every Latin-1 configuration file with an
            // accent in it. Latin-1 maps every byte, so the file opens; it is written back as
            // Latin-1, and the editor says so. A file WITH a mark that fails its own encoding is
            // still refused: that is corruption, not a legacy encoding.
            text = Encoding.Latin1.GetString(bytes);
            decodedWithFallback = true;
        }

        byte[] preamble = bytes[..detected.PreambleLength];
        Encoding encoding = decodedWithFallback ? Encoding.Latin1 : detected.Encoding;
        return new RemoteTextDocument(text, encoding, preamble) { DecodedWithFallback = decodedWithFallback };
    }

    /// <summary>
    /// Decodes the bytes of a staged copy so that writing the result back with
    /// <see cref="DocumentFor"/> gives exactly the same bytes. Strict decoders only: a copy that does
    /// not survive that round trip (a byte order mark with an invalid tail, an odd-length UTF-16
    /// body, bytes the editor wrote in some other encoding) is read as Latin-1 over every byte,
    /// which maps each byte to one character and back, with no preamble.
    /// </summary>
    /// <param name="bytes">The staged copy.</param>
    /// <param name="text">The decoded text.</param>
    /// <param name="kind">The encoding kind to store.</param>
    /// <param name="preamble">The byte order mark to store, possibly empty.</param>
    /// <param name="decodedWithFallback">True when the bytes were read as Latin-1 because the strict decode did not round trip.</param>
    internal static void DecodeExact(
        byte[] bytes,
        out string text,
        out RecoveredEditEncodingKind kind,
        out ReadOnlyMemory<byte> preamble,
        out bool decodedWithFallback)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        try
        {
            (Encoding Encoding, int PreambleLength) detected = DetectEncoding(bytes);
            string decoded = detected.Encoding.GetString(
                bytes,
                detected.PreambleLength,
                bytes.Length - detected.PreambleLength);
            byte[] candidatePreamble = bytes[..detected.PreambleLength];
            RemoteTextDocument document = new(decoded, detected.Encoding, candidatePreamble);
            RecoveredEditEncodingKind candidateKind = KindOf(document);
            RemoteTextDocument stored = DocumentFor(candidateKind, candidatePreamble);
            byte[] roundTrip = Combine(candidatePreamble, stored.Encoding.GetBytes(decoded));
            if (roundTrip.AsSpan().SequenceEqual(bytes))
            {
                text = decoded;
                kind = candidateKind;
                preamble = candidatePreamble;
                decodedWithFallback = false;
                return;
            }
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException or ArgumentException)
        {
            // Not exact in its own encoding: the Latin-1 reading below is exact by construction.
        }

        text = Encoding.Latin1.GetString(bytes);
        kind = RecoveredEditEncodingKind.Latin1;
        preamble = ReadOnlyMemory<byte>.Empty;
        decodedWithFallback = true;
    }

    /// <summary>The document a Latin-1 file is written with once the user agreed to make it UTF-8.</summary>
    internal static RemoteTextDocument Utf8Document(string text)
        => DocumentFor(RecoveredEditEncodingKind.Utf8, ReadOnlyMemory<byte>.Empty) with { Text = text };

    /// <summary>
    /// Writes <paramref name="text"/> in the document's encoding. A character that encoding has no
    /// place for throws <see cref="EncoderFallbackException"/> before any file is touched.
    /// </summary>
    internal static async Task WriteAsync(
        string filePath,
        string text,
        RemoteTextDocument document,
        CancellationToken cancellationToken = default)
    {
        byte[] content = StrictCopyOf(document.Encoding).GetBytes(text);
        byte[] bytes = GC.AllocateUninitializedArray<byte>(
            document.Preamble.Length + content.Length);
        document.Preamble.Span.CopyTo(bytes);
        content.CopyTo(bytes, document.Preamble.Length);

        // Staged beside the destination and published by a rename: a direct write that died
        // part way left the user's file truncated.
        string tempPath = AtomicLocalFile.CreateTempPath(filePath);
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
            AtomicLocalFile.Commit(tempPath, filePath);
        }
        catch
        {
            AtomicLocalFile.Rollback(tempPath);
            throw;
        }
    }

    /// <summary>
    /// The closed kind a recovered edit stores for this document. It is read from the codec's own
    /// strict instances and, for an instance this codec did not produce, from the preamble: never
    /// from a code page number, which would accept encodings the editor never produces.
    /// </summary>
    internal static RecoveredEditEncodingKind KindOf(RemoteTextDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.DecodedWithFallback || ReferenceEquals(document.Encoding, Encoding.Latin1))
        {
            return RecoveredEditEncodingKind.Latin1;
        }

        (Encoding Instance, RecoveredEditEncodingKind Kind)[] known =
        [
            (Utf32LittleEndian, RecoveredEditEncodingKind.Utf32LittleEndian),
            (Utf32BigEndian, RecoveredEditEncodingKind.Utf32BigEndian),
            (Utf8Bom, RecoveredEditEncodingKind.Utf8Bom),
            (Utf16LittleEndian, RecoveredEditEncodingKind.Utf16LittleEndian),
            (Utf16BigEndian, RecoveredEditEncodingKind.Utf16BigEndian),
            (Utf8NoBom, RecoveredEditEncodingKind.Utf8)
        ];

        foreach ((Encoding instance, RecoveredEditEncodingKind kind) in known)
        {
            if (ReferenceEquals(document.Encoding, instance))
            {
                return kind;
            }
        }

        foreach ((Encoding instance, RecoveredEditEncodingKind kind) in known)
        {
            byte[] preamble = instance.GetPreamble();
            if (preamble.Length > 0 && document.Preamble.Span.SequenceEqual(preamble))
            {
                return kind;
            }
        }

        return RecoveredEditEncodingKind.Utf8;
    }

    /// <summary>
    /// The bytes of a copy of <paramref name="text"/> kept beside a file's working copy: in the
    /// document's own encoding with its own preamble, and in UTF-8 with a byte order mark when the
    /// text cannot be written in that encoding (a character the file's encoding has no place for).
    /// </summary>
    internal static byte[] EncodeForRecoveredCopy(string text, RemoteTextDocument document)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(document);

        try
        {
            return Combine(document.Preamble.Span, StrictCopyOf(document.Encoding).GetBytes(text));
        }
        catch (EncoderFallbackException)
        {
            UTF8Encoding utf8WithMark = new(encoderShouldEmitUTF8Identifier: true);
            return Combine(utf8WithMark.GetPreamble(), utf8WithMark.GetBytes(text));
        }
    }

    /// <summary>
    /// The document a recovered edit is written back with: the strict instance of the stored
    /// encoding kind and the stored byte order mark. A character the encoding has no place for
    /// throws <see cref="EncoderFallbackException"/> when written, never becomes a question mark.
    /// </summary>
    /// <param name="kind">The stored encoding kind.</param>
    /// <param name="preamble">The stored byte order mark, possibly empty.</param>
    internal static RemoteTextDocument DocumentFor(RecoveredEditEncodingKind kind, ReadOnlyMemory<byte> preamble)
    {
        Encoding encoding = kind switch
        {
            RecoveredEditEncodingKind.Utf8Bom => Utf8Bom,
            RecoveredEditEncodingKind.Utf16LittleEndian => Utf16LittleEndian,
            RecoveredEditEncodingKind.Utf16BigEndian => Utf16BigEndian,
            RecoveredEditEncodingKind.Utf32LittleEndian => Utf32LittleEndian,
            RecoveredEditEncodingKind.Utf32BigEndian => Utf32BigEndian,
            RecoveredEditEncodingKind.Latin1 => StrictLatin1,
            _ => Utf8NoBom
        };

        return new RemoteTextDocument(string.Empty, encoding, preamble)
        {
            DecodedWithFallback = kind == RecoveredEditEncodingKind.Latin1
        };
    }

    private static Encoding CreateStrictLatin1() => StrictCopyOf(Encoding.Latin1);

    // Latin-1 would otherwise turn every character it has no place for into a question mark and
    // write a different text.
    private static Encoding StrictCopyOf(Encoding encoding)
    {
        Encoding strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    private static byte[] Combine(ReadOnlySpan<byte> preamble, byte[] content)
    {
        byte[] bytes = new byte[preamble.Length + content.Length];
        preamble.CopyTo(bytes);
        content.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static (Encoding Encoding, int PreambleLength) DetectEncoding(byte[] bytes)
    {
        foreach (Encoding encoding in BomEncodings)
        {
            byte[] preamble = encoding.GetPreamble();
            if (bytes.AsSpan().StartsWith(preamble))
            {
                return (encoding, preamble.Length);
            }
        }

        return (Utf8NoBom, 0);
    }
}
