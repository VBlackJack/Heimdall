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
using System.Reflection;
using System.Runtime.InteropServices;
using Heimdall.App.Services;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// A toolbox status line that reports a file failure names the failure in the user's language and
/// never repeats the exception's own text, which can carry a path the user did not choose.
/// </summary>
public sealed class FileFailureTextTests
{
    // A message shaped like the ones the framework writes: it names a path outside the user's input.
    private const string SeededMessage = "Could not access C:\\Users\\someone\\Notes\\secret.md";

    private const string PathLeakFragmentUser = "someone";

    private const string PathLeakFragmentFile = "secret";

    private const string OtherKeyName = "FileFailureOther";

    private const string DiskFullKeyName = "SftpErrorLocalDiskFull";

    private static readonly Dictionary<string, string> KeyByKind = new(StringComparer.Ordinal)
    {
        ["DiskFull"] = DiskFullKeyName,
        ["AccessDenied"] = "FileFailureAccessDenied",
        ["InUse"] = "FileFailureInUse",
        ["NotFound"] = "FileFailureNotFound",
        ["InvalidName"] = "FileFailureInvalidName",
        ["AlreadyExists"] = "FileFailureAlreadyExists",
        ["NetworkUnavailable"] = "FileFailureNetworkUnavailable",
    };

    public static TheoryData<string, Exception> RecognisedCases() => new()
    {
        { "NotFound", new FileNotFoundException(SeededMessage) },
        { "NotFound", new DirectoryNotFoundException(SeededMessage) },
        { "NotFound", new DriveNotFoundException(SeededMessage) },
        { "InvalidName", new PathTooLongException(SeededMessage) },
        { "InvalidName", new IOException(SeededMessage, unchecked((int)0x8007007B)) },
        { "InvalidName", new IOException(SeededMessage, unchecked((int)0x800700A1)) },
        { "InvalidName", new IOException(SeededMessage, unchecked((int)0x800700CE)) },
        { "AlreadyExists", new IOException(SeededMessage, unchecked((int)0x80070050)) },
        { "AlreadyExists", new IOException(SeededMessage, unchecked((int)0x800700B7)) },
        { "NetworkUnavailable", new IOException(SeededMessage, unchecked((int)0x800704CF)) },
        { "AccessDenied", new UnauthorizedAccessException(SeededMessage) },
        { "AccessDenied", new IOException(SeededMessage, unchecked((int)0x80070013)) },
        { "DiskFull", new IOException(SeededMessage, unchecked((int)0x80070070)) },
        { "DiskFull", new IOException(SeededMessage, unchecked((int)0x80070027)) },
        { "InUse", new IOException(SeededMessage, unchecked((int)0x80070020)) },
        { "InUse", new IOException(SeededMessage, unchecked((int)0x80070021)) },
        { "NetworkUnavailable", new IOException(SeededMessage, unchecked((int)0x80070035)) },
        { "NetworkUnavailable", new IOException(SeededMessage, unchecked((int)0x80070040)) },
        { "AccessDenied", new COMException(SeededMessage, unchecked((int)0x80070005)) },
    };

    [Theory]
    [MemberData(nameof(RecognisedCases))]
    public void ARecognisedException_IsClassifiedByItsKind(string kind, Exception ex)
    {
        Assert.Equal(kind, FileFailureText.Classify(ex).ToString());
    }

    [Theory]
    [MemberData(nameof(RecognisedCases))]
    public async Task ARecognisedException_IsDescribedByTheLocalizedSentence_NeverItsOwnText(string kind, Exception ex)
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = FileFailureText.Describe(ex, localizer);

        Assert.Equal(localizer[KeyByKind[kind]], text);
        Assert.NotEqual(KeyByKind[kind], text);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public void ArgumentNull_ArgumentOutOfRange_AndInvalidOperation_AreOther()
    {
        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(new ArgumentNullException("p", SeededMessage)));
        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(new ArgumentOutOfRangeException("p", SeededMessage)));
        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(new InvalidOperationException(SeededMessage)));
    }

    [Fact]
    public async Task APlainArgumentException_IsOtherByDefault_AndNeverLeaksItsText()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new ArgumentException(SeededMessage);

        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(ex));
        string text = FileFailureText.Describe(ex, localizer);

        Assert.Equal(
            localizer.Format(OtherKeyName, $"{nameof(ArgumentException)} 0x{ex.HResult:X8}"),
            text);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task AnArgumentException_IsAnInvalidName_WhenTheCallerSaysSo()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new ArgumentException(SeededMessage);

        Assert.Equal(FileFailureKind.InvalidName, FileFailureText.Classify(ex, argumentMeansInvalidName: true));
        string text = FileFailureText.Describe(ex, localizer, argumentMeansInvalidName: true);

        Assert.Equal(localizer["FileFailureInvalidName"], text);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public void TheArgumentOption_DoesNotTurnOtherArgumentFamiliesIntoAName()
    {
        Assert.Equal(
            FileFailureKind.Other,
            FileFailureText.Classify(new ArgumentNullException("p", SeededMessage), argumentMeansInvalidName: true));
        Assert.Equal(
            FileFailureKind.Other,
            FileFailureText.Classify(new ArgumentOutOfRangeException("p", SeededMessage), argumentMeansInvalidName: true));
    }

    [Fact]
    public void TheArgumentOption_AlsoReachesAnArgumentExceptionBehindAWrapper()
    {
        var ex = new InvalidOperationException(SeededMessage, new ArgumentException(SeededMessage));

        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(ex));
        Assert.Equal(FileFailureKind.InvalidName, FileFailureText.Classify(ex, argumentMeansInvalidName: true));
    }

    [Fact]
    public async Task TheInvalidNameSentence_DoesNotAssertACauseThatCanBeFalse()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        string text = localizer["FileFailureInvalidName"];

        Assert.Equal(
            "This name is not accepted. It may be empty, too long, or contain a character or a sequence that is not allowed.",
            text);
    }

    [Fact]
    public async Task TheNewSentences_InFrench_CarryTheirAccents()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("fr");

        Assert.Equal(
            "Un fichier ou un dossier portant ce nom existe déjà.",
            localizer["FileFailureAlreadyExists"]);
        Assert.Equal(
            "Ce nom n'est pas accepté. Il est peut-être vide, trop long, ou contient un caractère ou une suite de caractères interdits.",
            localizer["FileFailureInvalidName"]);
    }

    [Fact]
    public void ATargetInvocationWrapper_TakesItsInner()
    {
        var ex = new TargetInvocationException(new UnauthorizedAccessException(SeededMessage));

        Assert.Equal(FileFailureKind.AccessDenied, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AnAggregateOfOneInner_TakesThatInner()
    {
        var ex = new AggregateException(new IOException(SeededMessage, unchecked((int)0x80070070)));

        Assert.Equal(FileFailureKind.DiskFull, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AnAggregateOfOneInner_NestedInAnotherAggregate_TakesThatInner()
    {
        var ex = new AggregateException(new AggregateException(new FileNotFoundException(SeededMessage)));

        Assert.Equal(FileFailureKind.NotFound, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AnIOException_InsideAnInvalidOperation_IsClassified()
    {
        var ex = new InvalidOperationException(SeededMessage, new IOException(SeededMessage, unchecked((int)0x80070020)));

        Assert.Equal(FileFailureKind.InUse, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AChainWithinTheLimit_IsFollowedToItsEnd()
    {
        Exception ex = new IOException(SeededMessage, unchecked((int)0x80070070));
        for (int level = 0; level < 3; level++)
        {
            ex = new InvalidOperationException(SeededMessage, ex);
        }

        Assert.Equal(FileFailureKind.DiskFull, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AChainDeeperThanTheLimit_StopsAndGivesOther()
    {
        Exception ex = new IOException(SeededMessage, unchecked((int)0x80070070));
        for (int level = 0; level < 8; level++)
        {
            ex = new InvalidOperationException(SeededMessage, ex);
        }

        Assert.Equal(FileFailureKind.Other, FileFailureText.Classify(ex));
    }

    [Fact]
    public void AWrapperThatClassifies_IsNotOverriddenByItsInner()
    {
        var wrapper = new UnauthorizedAccessException(SeededMessage, new FileNotFoundException(SeededMessage));

        Assert.Equal(FileFailureKind.AccessDenied, FileFailureText.Classify(wrapper));
    }

    [Fact]
    public void ANotFoundType_WithAnInnerAccessDenied_StaysNotFound()
    {
        var ex = new FileNotFoundException(SeededMessage, new UnauthorizedAccessException(SeededMessage));

        Assert.Equal(FileFailureKind.NotFound, FileFailureText.Classify(ex));
    }

    [Fact]
    public void ACancellation_IsRecognised_AlsoInsideAnAggregateOfCancellationsOnly()
    {
        Assert.True(FileFailureText.IsCancellation(new OperationCanceledException()));
        Assert.True(FileFailureText.IsCancellation(new TaskCanceledException()));
        Assert.True(FileFailureText.IsCancellation(
            new AggregateException(new TaskCanceledException(), new OperationCanceledException())));
    }

    [Fact]
    public void ANonCancellation_IsNotRecognised_AlsoInsideAMixedAggregate()
    {
        Assert.False(FileFailureText.IsCancellation(new IOException(SeededMessage)));
        Assert.False(FileFailureText.IsCancellation(
            new AggregateException(new OperationCanceledException(), new IOException(SeededMessage))));
    }

    [Fact]
    public async Task AnUnclassifiedException_NamesItsTypeAndHResult_NeverItsMessage()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new InvalidOperationException(SeededMessage);

        string text = FileFailureText.Describe(ex, localizer);

        string expected = localizer.Format(
            OtherKeyName,
            $"{nameof(InvalidOperationException)} 0x{ex.HResult:X8}");
        Assert.Equal(expected, text);
        Assert.Contains(nameof(InvalidOperationException), text, StringComparison.Ordinal);
        Assert.Contains("0x80131509", text, StringComparison.Ordinal);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task TheAccessDeniedSentence_InFrench_CarriesItsAccents()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("fr");

        string text = FileFailureText.Describe(new UnauthorizedAccessException(SeededMessage), localizer);

        Assert.Contains("refus\u00e9", text, StringComparison.Ordinal);
        Assert.Contains("l'acc\u00e8s", text, StringComparison.Ordinal);
        Assert.Contains("V\u00e9rifiez", text, StringComparison.Ordinal);
        AssertNoLeak(text, new UnauthorizedAccessException(SeededMessage));
    }

    private static void AssertNoLeak(string text, Exception ex)
    {
        Assert.DoesNotContain(ex.Message, text, StringComparison.Ordinal);
        Assert.DoesNotContain(PathLeakFragmentUser, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PathLeakFragmentFile, text, StringComparison.OrdinalIgnoreCase);
    }
}
