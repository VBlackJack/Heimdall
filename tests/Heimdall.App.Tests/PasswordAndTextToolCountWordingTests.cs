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
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Temporal;

namespace Heimdall.App.Tests;

/// <summary>
/// The password and text tools word their counts by their number in the shell's language:
/// French takes the singular for 0 and 1, English and Spanish for 1 only.
/// </summary>
public sealed class PasswordAndTextToolCountWordingTests
{
    [Theory]
    [InlineData("en", 1, "Encoded 1 byte")]
    [InlineData("en", 3, "Encoded 3 bytes")]
    [InlineData("fr", 0, "0 octet encodé")]
    [InlineData("fr", 1, "1 octet encodé")]
    [InlineData("fr", 3, "3 octets encodés")]
    [InlineData("es", 1, "Codificado 1 byte")]
    [InlineData("es", 3, "Codificados 3 bytes")]
    public async Task Base64_WordsTheEncodedByteCountByItsNumber(string locale, long bytes, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, Base64ToolViewModel.DescribeEncoded(localizer, bytes));
    }

    [Theory]
    [InlineData("en", 1, "Decoded 1 byte")]
    [InlineData("en", 3, "Decoded 3 bytes")]
    [InlineData("fr", 0, "0 octet décodé")]
    [InlineData("fr", 3, "3 octets décodés")]
    [InlineData("es", 1, "Decodificado 1 byte")]
    public async Task Base64_WordsTheDecodedByteCountByItsNumber(string locale, long bytes, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, Base64ToolViewModel.DescribeDecoded(localizer, bytes));
    }

    [Theory]
    [InlineData("en", 1, "File loaded: a.bin (1 byte)")]
    [InlineData("en", 2048, "File loaded: a.bin (2048 bytes)")]
    [InlineData("fr", 0, "Fichier chargé : a.bin (0 octet)")]
    [InlineData("fr", 2, "Fichier chargé : a.bin (2 octets)")]
    [InlineData("es", 1, "Archivo cargado: a.bin (1 byte)")]
    public async Task Base64_WordsTheLoadedFileSizeByItsNumber(string locale, long bytes, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, Base64ToolViewModel.DescribeFileLoaded(localizer, "a.bin", bytes));
    }

    [Theory]
    [InlineData("en", 1, "1 byte")]
    [InlineData("en", 3, "3 bytes")]
    [InlineData("fr", 0, "0 octet")]
    [InlineData("fr", 1, "1 octet")]
    [InlineData("fr", 3, "3 octets")]
    [InlineData("es", 1, "1 byte")]
    public async Task HashGenerator_WordsTheByteCountByItsNumber(string locale, int bytes, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, HashGeneratorViewModel.DescribeByteLength(localizer, bytes));
    }

    /// <remarks>
    /// The bit count is the byte count times eight, so it is 8 or more whenever the bytes are 1
    /// or more and takes the plural in every language: only the byte count needs a singular. A
    /// computed HMAC is never empty, so the French 0 bytes line is not reachable in the tool.
    /// </remarks>
    [Theory]
    [InlineData("en", 1, "1 byte (8 bits)")]
    [InlineData("en", 32, "32 bytes (256 bits)")]
    [InlineData("fr", 1, "1 octet (8 bits)")]
    [InlineData("fr", 32, "32 octets (256 bits)")]
    [InlineData("es", 1, "1 byte (8 bits)")]
    public async Task HmacGenerator_WordsTheByteCountByItsNumber(string locale, int bytes, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, HmacGeneratorViewModel.DescribeByteLength(localizer, bytes));
    }

    [Theory]
    [InlineData("en", 1, "Prettified (1 character)", "Minified (1 character)")]
    [InlineData("en", 7, "Prettified (7 characters)", "Minified (7 characters)")]
    [InlineData("fr", 0, "Embelli (0 caractère)", "Minifié (0 caractère)")]
    [InlineData("fr", 1, "Embelli (1 caractère)", "Minifié (1 caractère)")]
    [InlineData("fr", 7, "Embelli (7 caractères)", "Minifié (7 caractères)")]
    [InlineData("es", 1, "Formateado (1 carácter)", "Minificado (1 carácter)")]
    public async Task JsonFormatter_WordsTheCharacterCountByItsNumber(
        string locale, int length, string prettified, string minified)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(prettified, JsonFormatterViewModel.DescribePrettified(localizer, length));
        Assert.Equal(minified, JsonFormatterViewModel.DescribeMinified(localizer, length));
    }

    [Theory]
    [InlineData("en", 1, 2, 3, "+1 addition, -2 deletions, 3 unchanged")]
    [InlineData("en", 2, 1, 1, "+2 additions, -1 deletion, 1 unchanged")]
    [InlineData("fr", 1, 0, 1, "+1 ajout, -0 suppression, 1 inchangée")]
    [InlineData("fr", 2, 2, 2, "+2 ajouts, -2 suppressions, 2 inchangées")]
    [InlineData("es", 1, 1, 1, "+1 añadido, -1 eliminado, 1 sin cambios")]
    public async Task TextDiff_WordsEachCountOfTheStatsLineByItsNumber(
        string locale, int added, int removed, int unchanged, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, TextDiffViewModel.DescribeStats(localizer, added, removed, unchanged));
    }

    [Theory]
    [InlineData("en", 1, "Diff complete: 1 line")]
    [InlineData("en", 4, "Diff complete: 4 lines")]
    [InlineData("fr", 0, "Diff terminé : 0 ligne")]
    [InlineData("fr", 4, "Diff terminé : 4 lignes")]
    [InlineData("es", 1, "Comparación completa: 1 línea")]
    public async Task TextDiff_WordsTheLineCountByItsNumber(string locale, int lines, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, TextDiffViewModel.DescribeDone(localizer, lines));
    }

    [Theory]
    [InlineData("en", RelativeTimeUnit.Days, 1, true, "1 day ago")]
    [InlineData("en", RelativeTimeUnit.Days, 2, true, "2 days ago")]
    [InlineData("en", RelativeTimeUnit.Hours, 1, false, "in 1 hour")]
    [InlineData("en", RelativeTimeUnit.Seconds, 1, false, "in 1 second")]
    [InlineData("en", RelativeTimeUnit.Minutes, 1, true, "1 minute ago")]
    [InlineData("en", RelativeTimeUnit.Months, 1, true, "1 month ago")]
    [InlineData("en", RelativeTimeUnit.Years, 1, false, "in 1 year")]
    [InlineData("fr", RelativeTimeUnit.Days, 1, true, "il y a 1 jour")]
    [InlineData("fr", RelativeTimeUnit.Days, 0, true, "il y a 0 jour")]
    [InlineData("fr", RelativeTimeUnit.Hours, 1, false, "dans 1 heure")]
    [InlineData("fr", RelativeTimeUnit.Hours, 5, false, "dans 5 heures")]
    [InlineData("fr", RelativeTimeUnit.Years, 1, true, "il y a 1 an")]
    [InlineData("es", RelativeTimeUnit.Days, 1, true, "hace 1 día")]
    [InlineData("es", RelativeTimeUnit.Hours, 1, false, "en 1 hora")]
    [InlineData("es", RelativeTimeUnit.Hours, 3, false, "en 3 horas")]
    public async Task DateTimeConverter_WordsTheRelativeTimeByItsNumber(
        string locale, RelativeTimeUnit unit, int value, bool isPast, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            DateTimeConverterViewModel.DescribeRelative(localizer, new RelativeDuration(unit, value, isPast)));
    }

    [Theory]
    [InlineData("en", 12, 1, 2, 60, "Set to 12 characters with 1 digit and 2 specials, to guarantee 60 bits.")]
    [InlineData("en", 1, 0, 1, 60, "Set to 1 character with 0 digits and 1 special, to guarantee 60 bits.")]
    [InlineData("fr", 12, 1, 2, 60, "Réglé sur 12 caractères, 1 chiffre et 2 caractères spéciaux, pour garantir 60 bits.")]
    [InlineData("fr", 12, 0, 1, 60, "Réglé sur 12 caractères, 0 chiffre et 1 caractère spécial, pour garantir 60 bits.")]
    [InlineData("es", 12, 1, 1, 60, "Ajustado a 12 caracteres, 1 dígito y 1 carácter especial, para garantizar 60 bits.")]
    public async Task PasswordGenerator_WordsTheSyllableFloorNoticeByItsCounts(
        string locale, int length, int digits, int specials, int floor, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            PasswordGeneratorViewModel.DescribeFloorSetSyllable(localizer, length, digits, specials, floor));
    }

    [Theory]
    [InlineData("en", 1, 1, 2, "Set to 1 word with 1 digit and 2 specials, to guarantee 80 bits.")]
    [InlineData("en", 5, 2, 1, "Set to 5 words with 2 digits and 1 special, to guarantee 80 bits.")]
    [InlineData("fr", 1, 1, 0, "Réglé sur 1 mot, 1 chiffre et 0 caractère spécial, pour garantir 80 bits.")]
    [InlineData("es", 1, 1, 1, "Ajustado a 1 palabra, 1 dígito y 1 carácter especial, para garantizar 80 bits.")]
    public async Task PasswordGenerator_WordsThePassphraseFloorNoticeByItsCounts(
        string locale, int words, int digits, int specials, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            PasswordGeneratorViewModel.DescribeFloorSetPassphrase(localizer, words, digits, specials, 80));
    }

    [Theory]
    [InlineData("en", 1, 1, "Set to 1 digit and 1 special, to guarantee 64 bits.")]
    [InlineData("en", 2, 3, "Set to 2 digits and 3 specials, to guarantee 64 bits.")]
    [InlineData("fr", 1, 1, "Réglé sur 1 chiffre et 1 caractère spécial, pour garantir 64 bits.")]
    [InlineData("fr", 0, 2, "Réglé sur 0 chiffre et 2 caractères spéciaux, pour garantir 64 bits.")]
    [InlineData("es", 1, 1, "Ajustado a 1 dígito y 1 carácter especial, para garantizar 64 bits.")]
    public async Task PasswordGenerator_WordsTheLeetFloorNoticeByItsCounts(
        string locale, int digits, int specials, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, PasswordGeneratorViewModel.DescribeFloorSetLeet(localizer, digits, specials, 64));
    }

    [Theory]
    [InlineData("en", 1, 1, "This length has room for 1 digit and 1 special.")]
    [InlineData("en", 3, 2, "This length has room for 3 digits and 2 specials.")]
    [InlineData("fr", 1, 0, "Cette longueur laisse la place à 1 chiffre et 0 caractère spécial.")]
    [InlineData("fr", 3, 2, "Cette longueur laisse la place à 3 chiffres et 2 caractères spéciaux.")]
    [InlineData("es", 1, 1, "Esta longitud deja sitio para 1 dígito y 1 carácter especial.")]
    public async Task PasswordGenerator_WordsTheCutCountsNoticeByItsCounts(
        string locale, int digits, int specials, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, PasswordGeneratorViewModel.DescribeCountsCut(localizer, digits, specials));
    }

    [Theory]
    [InlineData("en", 1, "Total length: 1 character")]
    [InlineData("en", 24, "Total length: 24 characters")]
    [InlineData("fr", 0, "Longueur totale : 0 caractère")]
    [InlineData("fr", 1, "Longueur totale : 1 caractère")]
    [InlineData("fr", 24, "Longueur totale : 24 caractères")]
    [InlineData("es", 1, "Longitud total: 1 carácter")]
    public async Task PasswordGenerator_WordsTheTotalLengthByItsNumber(string locale, int length, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, PasswordGeneratorView.DescribeTotalLength(localizer, length));
    }

    [Theory]
    [InlineData("en", 1, "1 character (minimum: 12)")]
    [InlineData("en", 9, "9 characters (minimum: 12)")]
    [InlineData("fr", 1, "1 caractère (minimum : 12)")]
    [InlineData("fr", 9, "9 caractères (minimum : 12)")]
    [InlineData("es", 1, "1 carácter (mínimo: 12)")]
    public async Task PasswordAudit_WordsThePasswordLengthByItsNumber(string locale, int length, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        string key = PasswordAuditView.LengthDetailKey(localizer, length);

        Assert.Equal(expected, string.Format(localizer[key], length, 12));
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
