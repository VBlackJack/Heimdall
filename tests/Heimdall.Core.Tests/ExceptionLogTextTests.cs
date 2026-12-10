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

using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

/// <summary>
/// The line the log keeps for an exception: its types, codes and top frame, never a word of the
/// exception's own text.
/// </summary>
public sealed class ExceptionLogTextTests
{
    private const string SecretMessage = "secret-message-text";
    private const string SecretData = "secret-data-text";
    private const string SecretSource = "secret-source-text";
    private const string SecretHelpLink = "secret-help-link-text";
    private const string SecretFileName = @"C:\secret-dir\secret-file.txt";
    private const string StackFrameMarker = "   at ";
    private const int DepthCap = 5;
    private const int ExceptionCap = 10;
    private const int DeepChainLength = 8;
    private const int WideAggregateWidth = 12;

    [Fact]
    public void AnExceptionThatWasNeverThrown_IsItsTypeAndItsHResultOnly()
    {
        string text = ExceptionLogText.Describe(new InvalidOperationException(SecretMessage));

        Assert.Equal("InvalidOperationException HResult=0x80131509", text);
    }

    [Fact]
    public void NoFreeTextOfTheExceptionIsEverRead()
    {
        InvalidOperationException ex = new(SecretMessage)
        {
            Source = SecretSource,
            HelpLink = SecretHelpLink,
        };
        ex.Data["key"] = SecretData;
        ex.Data[SecretData] = "value";

        string text = ExceptionLogText.Describe(ex);
        string withStack = ExceptionLogText.DescribeWithStack(ex);

        foreach (string secret in new[] { SecretMessage, SecretData, SecretSource, SecretHelpLink })
        {
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain(secret, withStack);
        }
    }

    [Fact]
    public void AFileNotFoundException_NeverWritesItsFileNameOrItsPath()
    {
        FileNotFoundException ex = new(SecretMessage, SecretFileName);

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains("FileNotFoundException", text);
        Assert.DoesNotContain("secret-dir", text);
        Assert.DoesNotContain("secret-file", text);
        Assert.DoesNotContain(SecretMessage, text);
    }

    [Fact]
    public void AWin32Exception_CarriesItsNativeErrorCode()
    {
        string text = ExceptionLogText.Describe(new Win32Exception(5, SecretMessage));

        Assert.Contains("Win32Exception", text);
        Assert.Contains("win32=5", text);
        Assert.DoesNotContain(SecretMessage, text);
    }

    [Fact]
    public void ASocketException_CarriesItsSocketErrorNameAndNotAWin32Code()
    {
        string text = ExceptionLogText.Describe(new SocketException((int)SocketError.ConnectionRefused));

        Assert.Contains("SocketException", text);
        Assert.Contains("socket=ConnectionRefused", text);
        Assert.DoesNotContain("win32=", text);
    }

    [Fact]
    public void AnHttpRequestException_CarriesItsErrorAndItsStatusCode()
    {
        HttpRequestException ex = new(HttpRequestError.ConnectionError, SecretMessage, null, HttpStatusCode.NotFound);

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains("http=ConnectionError", text);
        Assert.Contains("status=404", text);
        Assert.DoesNotContain(SecretMessage, text);
    }

    [Fact]
    public void AJsonException_CarriesItsLineAndColumnButNotItsPath()
    {
        JsonException ex = new(SecretMessage, SecretFileName, 3, 7);

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains("line=3", text);
        Assert.Contains("col=7", text);
        Assert.DoesNotContain("secret-dir", text);
        Assert.DoesNotContain(SecretMessage, text);
    }

    [Fact]
    public void ATopFrame_IsTheDeclaringTypeAndTheMethodWithNoFileLineOrArgument()
    {
        Exception ex = ThrowFromNamedMethod();

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains($"at {nameof(ExceptionLogTextTests)}.{nameof(ThrowFromNamedMethod)}", text);
        Assert.DoesNotContain(".cs", text);
        Assert.DoesNotContain("line ", text);
        Assert.DoesNotContain("(", text);
        Assert.DoesNotContain(Environment.NewLine, text);
    }

    [Fact]
    public void TheInnerChain_IsDescribedOnTheSameLine()
    {
        Exception ex = BuildChain(3);

        string text = ExceptionLogText.Describe(ex);

        Assert.Equal(3, CountOccurrences(text, nameof(InvalidOperationException)));
        Assert.DoesNotContain("not shown", text);
        Assert.DoesNotContain(Environment.NewLine, text);
    }

    [Fact]
    public void ADeepChain_IsCappedAtTheDepthAndSaysHowManyWereNotShown()
    {
        string text = ExceptionLogText.Describe(BuildChain(DeepChainLength));

        Assert.Equal(DepthCap, CountOccurrences(text, nameof(InvalidOperationException)));
        Assert.Contains($"{DeepChainLength - DepthCap} more not shown", text);
    }

    [Fact]
    public void AWideAggregate_IsCappedAtTheExceptionCountAndSaysHowManyWereNotShown()
    {
        AggregateException ex = new(Enumerable.Range(0, WideAggregateWidth).Select(_ => (Exception)new TimeoutException(SecretMessage)));

        string text = ExceptionLogText.Describe(ex);

        int total = 1 + WideAggregateWidth;
        Assert.Equal(ExceptionCap - 1, CountOccurrences(text, nameof(TimeoutException)));
        Assert.Contains(nameof(AggregateException), text);
        Assert.Contains($"{total - ExceptionCap} more not shown", text);
        Assert.DoesNotContain(SecretMessage, text);
    }

    [Fact]
    public void DescribeWithStack_AddsTheStackOfEachExceptionAndStillNoText()
    {
        Exception ex = ThrowNested();

        string text = ExceptionLogText.DescribeWithStack(ex);

        Assert.Contains(StackFrameMarker, text);
        Assert.Contains(nameof(ThrowNested), text);
        Assert.Contains(nameof(InvalidOperationException), text);
        Assert.Contains(nameof(ApplicationException), text);
        Assert.DoesNotContain(SecretMessage, text);
        Assert.DoesNotContain("inner-" + SecretMessage, text);
    }

    [Fact]
    public async Task AnAsyncMethod_IsNamedByItsSourceMethodAndItsOutermostType()
    {
        Exception ex = await CaptureFromAsyncAsync();

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains($"at {nameof(ExceptionLogTextTests)}.{nameof(CaptureFromAsyncAsync)}", text);
        Assert.DoesNotContain("MoveNext", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void ALambda_IsNamedByTheMethodThatHoldsIt()
    {
        string text = ExceptionLogText.Describe(CaptureFromLambda());

        Assert.Contains($"at {nameof(ExceptionLogTextTests)}.{nameof(CaptureFromLambda)}", text);
        Assert.DoesNotContain("DisplayClass", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void AMethodOfANestedClass_IsNamedByTheWholeChainOfTypes()
    {
        string text = ExceptionLogText.Describe(CaptureNested(() => new NestedThrower().Throw()));

        Assert.Contains(
            $"at {nameof(ExceptionLogTextTests)}.{nameof(NestedThrower)}.{nameof(NestedThrower.Throw)}",
            text);
    }

    [Fact]
    public async Task AnAsyncMethodOfANestedClass_ShowsTheNestedClass()
    {
        Exception ex = await Assert.ThrowsAnyAsync<Exception>(() => new NestedThrower().ThrowAsync());

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains(
            $"at {nameof(ExceptionLogTextTests)}.{nameof(NestedThrower)}.{nameof(NestedThrower.ThrowAsync)}",
            text);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("MoveNext", text);
    }

    [Fact]
    public void ALambdaInANestedClass_ShowsTheNestedClassAndTheMethodThatHoldsIt()
    {
        Exception ex = Assert.ThrowsAny<Exception>(() => new NestedThrower().ThrowFromLambda());

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains(
            $"at {nameof(ExceptionLogTextTests)}.{nameof(NestedThrower)}.{nameof(NestedThrower.ThrowFromLambda)}",
            text);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("DisplayClass", text);
    }

    private static Exception CaptureNested(Action action) => Assert.ThrowsAny<Exception>(action);

    private sealed class NestedThrower
    {
        public void Throw() => throw new InvalidOperationException(SecretMessage);

        public async Task ThrowAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException(SecretMessage);
        }

        public void ThrowFromLambda()
        {
            Action thrower = () => throw new InvalidOperationException(SecretMessage);
            thrower();
        }
    }

    [Fact]
    public void ALocalFunction_IsNamedByTheMethodThatHoldsIt()
    {
        string text = ExceptionLogText.Describe(CaptureFromLocalFunction());

        Assert.Contains($"at {nameof(ExceptionLogTextTests)}.{nameof(CaptureFromLocalFunction)}", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void AFrameworkThrow_AlsoNamesTheFirstFrameOfTheApplication()
    {
        string text = ExceptionLogText.Describe(CaptureFrameworkThrow());

        Assert.Contains(nameof(FormatException), text);
        Assert.Contains($" via {nameof(ExceptionLogTextTests)}.{nameof(CaptureFrameworkThrow)}", text);
    }

    [Fact]
    public void AnApplicationTopFrame_HasNoViaPart()
    {
        string text = ExceptionLogText.Describe(ThrowFromNamedMethod());

        Assert.DoesNotContain(" via ", text);
    }

    [Fact]
    public void ADynamicMethodFrame_NeverMakesTheDescriptionThrow()
    {
        DynamicMethod method = new("DynamicThrower", typeof(void), Type.EmptyTypes);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldstr, SecretMessage);
        il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
        il.Emit(OpCodes.Throw);
        Action thrower = (Action)method.CreateDelegate(typeof(Action));
        Exception ex = Assert.ThrowsAny<Exception>(thrower);

        string text = string.Empty;
        string withStack = string.Empty;
        Exception? failure = Record.Exception(() =>
        {
            text = ExceptionLogText.Describe(ex);
            withStack = ExceptionLogText.DescribeWithStack(ex);
        });

        Assert.Null(failure);
        Assert.Contains(nameof(InvalidOperationException), text);
        Assert.DoesNotContain(SecretMessage, withStack);
    }

    [Fact]
    public void AConfigurationSchemaVersionException_CarriesBothVersionsButNotItsNamesOrPath()
    {
        ConfigurationSchemaVersionException ex = new(SecretMessage, SecretFileName, 7, 5);

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains("found=7", text);
        Assert.Contains("supported=5", text);
        Assert.DoesNotContain(SecretMessage, text);
        Assert.DoesNotContain("secret-dir", text);
    }

    [Fact]
    public void AConfigurationValidationException_CarriesTheCountOfItsErrorsNeverTheirText()
    {
        ConfigurationValidationException ex = new("settings", new[] { SecretMessage, SecretData, SecretSource });

        string text = ExceptionLogText.Describe(ex);

        Assert.Contains("errors=3", text);
        Assert.DoesNotContain(SecretMessage, text);
        Assert.DoesNotContain(SecretData, text);
        Assert.DoesNotContain(SecretSource, text);
    }

    [Fact]
    public void TheStackIsBuiltFromFramesNeverFromTheRawText()
    {
        InjectedStackException ex = new();
        ExceptionDispatchInfo.SetRemoteStackTrace(ex, "   at " + SecretData + ".Injected()");

        string text = ExceptionLogText.DescribeWithStack(ex);

        Assert.Contains(nameof(InjectedStackException), text);
        Assert.DoesNotContain(SecretData, text);
        Assert.DoesNotContain(SecretFileName, text);
    }

    [Fact]
    public void TheStackFramesCarryTheFileNameWithoutItsFolder()
    {
        string text = ExceptionLogText.DescribeWithStack(ThrowNested());

        Assert.Contains(nameof(ThrowNested), text);
        Assert.Contains(nameof(ExceptionLogTextTests) + ".cs", text);
        Assert.DoesNotContain(@"\", text);
        Assert.DoesNotContain("--- End of stack trace", text);
    }

    [Fact]
    public async Task AnAsyncStack_ReadsAsTheSourceMethods()
    {
        Exception ex = await CaptureFromAsyncAsync();

        string text = ExceptionLogText.DescribeWithStack(ex);

        Assert.Contains($"   at {nameof(ExceptionLogTextTests)}.{nameof(CaptureFromAsyncAsync)}", text);
        Assert.DoesNotContain("MoveNext", text);
    }

    [Fact]
    public void ANullException_NeverThrows()
    {
        Assert.Null(Record.Exception(() => ExceptionLogText.Describe(null!)));
        Assert.Null(Record.Exception(() => ExceptionLogText.DescribeWithStack(null!)));
    }

    [Fact]
    public void AnExceptionWhoseStackThrows_NeverMakesTheDescriptionThrow()
    {
        StackThrowingException ex = new();

        string described = string.Empty;
        string withStack = string.Empty;
        Exception? failure = Record.Exception(() =>
        {
            described = ExceptionLogText.Describe(ex);
            withStack = ExceptionLogText.DescribeWithStack(ex);
        });

        Assert.Null(failure);
        Assert.Contains(nameof(StackThrowingException), described);
        Assert.Contains(nameof(StackThrowingException), withStack);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception ThrowFromNamedMethod()
    {
        try
        {
            throw new InvalidOperationException(SecretMessage);
        }
        catch (InvalidOperationException caught)
        {
            return caught;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<Exception> CaptureFromAsyncAsync()
    {
        await Task.Yield();
        try
        {
            throw new InvalidOperationException(SecretMessage);
        }
        catch (InvalidOperationException caught)
        {
            return caught;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception CaptureFromLambda()
    {
        string captured = SecretMessage;
        Func<Exception> thrower = () =>
        {
            try
            {
                throw new InvalidOperationException(captured);
            }
            catch (InvalidOperationException caught)
            {
                return caught;
            }
        };

        return thrower();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception CaptureFromLocalFunction()
    {
        return Local();

        static Exception Local()
        {
            try
            {
                throw new InvalidOperationException(SecretMessage);
            }
            catch (InvalidOperationException caught)
            {
                return caught;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception CaptureFrameworkThrow()
    {
        try
        {
            return new InvalidOperationException(int.Parse("not-a-number-" + SecretMessage, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        }
        catch (FormatException caught)
        {
            return caught;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception ThrowNested()
    {
        try
        {
            try
            {
                throw new InvalidOperationException("inner-" + SecretMessage);
            }
            catch (InvalidOperationException inner)
            {
                throw new ApplicationException(SecretMessage, inner);
            }
        }
        catch (ApplicationException caught)
        {
            return caught;
        }
    }

    private static Exception BuildChain(int length)
    {
        Exception current = new InvalidOperationException(SecretMessage);
        for (int index = 1; index < length; index++)
        {
            current = new InvalidOperationException(SecretMessage, current);
        }

        return current;
    }

    private static int CountOccurrences(string text, string pattern)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(pattern, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += pattern.Length;
        }

        return count;
    }

    private sealed class StackThrowingException : Exception
    {
        public override string? StackTrace => throw new InvalidOperationException("stack unavailable");
    }

    private sealed class InjectedStackException : Exception
    {
        public override string? StackTrace => "   at " + SecretFileName + ".Overridden()";
    }
}
