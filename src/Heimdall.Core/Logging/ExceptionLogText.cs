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
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Heimdall.Core.Configuration;

namespace Heimdall.Core.Logging;

/// <summary>
/// What the application log keeps of an exception: its types, a few numeric or enumerated codes
/// and the method it was thrown from, never any of its free text.
/// </summary>
/// <remarks>
/// <para>The text of an exception is written by whoever threw it: the library, the operating
/// system or the remote server. It can name a host, a path, an account or a secret, and the
/// log is the one file a user sends when reporting a failure. So this never reads
/// <see cref="Exception.Message"/>, <see cref="Exception.Data"/>, <see cref="Exception.Source"/>,
/// <see cref="Exception.HelpLink"/>, a file name or any other member that holds free text.</para>
/// <para>For each exception of the chain the line carries the short type name, the HResult, the
/// codes of the types that have safe ones (the native code of a <see cref="Win32Exception"/>, the
/// error of a <see cref="SocketException"/>, the error and status of an
/// <see cref="HttpRequestException"/>, the line and column of a <see cref="JsonException"/>, never
/// its path) and the top stack frame as the chain of declaring types (compiler-generated ones skipped) and the source method (the method
/// of an async method, a lambda or a local function, not its generated member), with no file, no
/// line and no argument. When that frame is not the application's own (a namespace starting with
/// <c>Heimdall.</c> or <c>TwinShell.</c>) the first frame that is follows, after <c>via</c>. The
/// configuration exceptions add their schema versions or the count of their errors. Database
/// codes are not read: this assembly cannot see their type.</para>
/// <para>The stack of the detailed form is rebuilt from the frames of the exception, each as type,
/// method, and file name with line when the symbols are there; the raw stack text, which a getter
/// or a remote stack trace could fill with anything, is never copied.</para>
/// <para>The chain, an <see cref="AggregateException"/> included, is cut at
/// <see cref="MaxChainDepth"/> levels and <see cref="MaxExceptionsShown"/> exceptions, and the
/// line says how many were left out. Neither method ever throws.</para>
/// </remarks>
public static class ExceptionLogText
{
    /// <summary>How many levels of the inner-exception chain are described.</summary>
    internal const int MaxChainDepth = 5;

    /// <summary>How many exceptions are described in all, over every branch of the chain.</summary>
    internal const int MaxExceptionsShown = 10;

    private const string Unavailable = "exception details unavailable";

    private const string NoStack = "";

    private const string EntrySeparator = "; inner: ";

    private const string NotShownFormat = "; {0} more not shown";

    private const string HResultFormat = "{0} HResult=0x{1:X8}";

    private const string FrameFormat = " at {0}";

    private const string ViaFormat = " via {0}";

    private const string SchemaVersionFormat = " found={0} supported={1}";

    private const string ErrorCountFormat = " errors={0}";

    private const string StackLinePrefix = "   at ";

    private const string StackFileSeparator = " in ";

    private const string StackLineFormat = ":line {0}";

    private const string AsyncStateMachineMethod = "MoveNext";

    private static readonly string[] OwnNamespacePrefixes = ["Heimdall.", "TwinShell."];

    private const string Win32CodeFormat = " win32={0}";

    private const string SocketCodeFormat = " socket={0}";

    private const string HttpErrorFormat = " http={0}";

    private const string HttpStatusFormat = " status={0}";

    private const string JsonPositionFormat = " line={0} col={1}";

    /// <summary>
    /// The one-line description of an exception and of its inner chain: types, codes and top
    /// frame, no stack and no text.
    /// </summary>
    public static string Describe(Exception ex) => Render(ex, withStack: false);

    /// <summary>
    /// The same description, followed under each exception by its stack trace. The stack holds
    /// method names and source locations, which the log writer masks like every other path.
    /// </summary>
    public static string DescribeWithStack(Exception ex) => Render(ex, withStack: true);

    private static string Render(Exception? ex, bool withStack)
    {
        if (ex is null)
        {
            return Unavailable;
        }

        try
        {
            StringBuilder text = new();
            int shown = 0;
            int notShown = 0;
            HashSet<Exception> seen = new(ReferenceEqualityComparer.Instance);
            Stack<(Exception Exception, int Depth)> pending = new();
            pending.Push((ex, 0));

            while (pending.Count > 0)
            {
                (Exception current, int depth) = pending.Pop();
                if (!seen.Add(current))
                {
                    continue;
                }

                if (depth < MaxChainDepth && shown < MaxExceptionsShown)
                {
                    if (shown > 0)
                    {
                        text.Append(EntrySeparator);
                    }

                    text.Append(DescribeOne(current));
                    if (withStack)
                    {
                        text.Append(StackOf(current));
                    }

                    shown++;
                }
                else
                {
                    notShown++;
                }

                PushInnerExceptions(pending, current, depth + 1);
            }

            if (notShown > 0)
            {
                text.Append(string.Format(CultureInfo.InvariantCulture, NotShownFormat, notShown));
            }

            return text.ToString();
        }
        catch (Exception)
        {
            // A failure to describe a failure must never become a second one.
            return Unavailable;
        }
    }

    // Pushed in reverse so that the first inner exception is described first.
    private static void PushInnerExceptions(Stack<(Exception Exception, int Depth)> pending, Exception current, int depth)
    {
        try
        {
            if (current is AggregateException aggregate)
            {
                IReadOnlyList<Exception> inner = aggregate.InnerExceptions;
                for (int index = inner.Count - 1; index >= 0; index--)
                {
                    pending.Push((inner[index], depth));
                }
            }
            else if (current.InnerException is { } single)
            {
                pending.Push((single, depth));
            }
        }
        catch (Exception)
        {
            // The branch is left out; the description of the rest stands.
        }
    }

    private static string DescribeOne(Exception ex)
    {
        StringBuilder entry = new();
        entry.Append(string.Format(
            CultureInfo.InvariantCulture,
            HResultFormat,
            ex.GetType().Name,
            unchecked((uint)ex.HResult)));
        entry.Append(CodesOf(ex));
        entry.Append(TopFrameOf(ex));
        return entry.ToString();
    }

    private static string CodesOf(Exception ex)
    {
        switch (ex)
        {
            case SocketException socket:
                return string.Format(CultureInfo.InvariantCulture, SocketCodeFormat, socket.SocketErrorCode);
            case Win32Exception win32:
                return string.Format(CultureInfo.InvariantCulture, Win32CodeFormat, win32.NativeErrorCode);
            case HttpRequestException http:
                string codes = string.Format(CultureInfo.InvariantCulture, HttpErrorFormat, http.HttpRequestError);
                return http.StatusCode is { } status
                    ? codes + string.Format(CultureInfo.InvariantCulture, HttpStatusFormat, (int)status)
                    : codes;
            case JsonException json when json.LineNumber is { } line && json.BytePositionInLine is { } column:
                return string.Format(CultureInfo.InvariantCulture, JsonPositionFormat, line, column);
            case ConfigurationSchemaVersionException schema:
                return string.Format(CultureInfo.InvariantCulture, SchemaVersionFormat, schema.FoundVersion, schema.SupportedVersion);
            case ConfigurationValidationException validation:
                return string.Format(CultureInfo.InvariantCulture, ErrorCountFormat, validation.Errors.Count);
            default:
                return string.Empty;
        }
    }

    // The top frame, and when it is not ours (a framework or library frame) the first frame that
    // is, so a failure deep in a library still says which of our methods called it.
    private static string TopFrameOf(Exception ex)
    {
        try
        {
            StackTrace trace = new(ex, fNeedFileInfo: false);
            MethodBase? top = FrameMethod(trace, 0);
            if (top is null)
            {
                return string.Empty;
            }

            string text = string.Format(CultureInfo.InvariantCulture, FrameFormat, FrameName(top));
            if (IsOurs(top))
            {
                return text;
            }

            for (int index = 1; index < trace.FrameCount; index++)
            {
                MethodBase? candidate = FrameMethod(trace, index);
                if (candidate is not null && IsOurs(candidate))
                {
                    return text + string.Format(CultureInfo.InvariantCulture, ViaFormat, FrameName(candidate));
                }
            }

            return text;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    // The stack as lines built from the frames of the exception, never from its StackTrace text,
    // which a getter or a remote stack trace could fill with anything. Each line is the type and
    // method, with the file name (no folder) and line when the symbols are there.
    private static string StackOf(Exception ex)
    {
        try
        {
            StackTrace trace = new(ex, fNeedFileInfo: true);
            StringBuilder lines = new();
            for (int index = 0; index < trace.FrameCount; index++)
            {
                StackFrame? frame = trace.GetFrame(index);
                MethodBase? method = frame?.GetMethod();
                if (frame is null || method is null)
                {
                    continue;
                }

                lines.Append(Environment.NewLine).Append(StackLinePrefix).Append(FrameName(method));
                string? file = SafeFileName(frame);
                if (!string.IsNullOrEmpty(file))
                {
                    lines.Append(StackFileSeparator).Append(file);
                    int line = frame.GetFileLineNumber();
                    if (line > 0)
                    {
                        lines.Append(string.Format(CultureInfo.InvariantCulture, StackLineFormat, line));
                    }
                }
            }

            return lines.ToString();
        }
        catch (Exception)
        {
            return NoStack;
        }
    }

    private static string? SafeFileName(StackFrame frame)
    {
        try
        {
            string? path = frame.GetFileName();
            return string.IsNullOrEmpty(path) ? null : Path.GetFileName(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static MethodBase? FrameMethod(StackTrace trace, int index)
    {
        try
        {
            return trace.GetFrame(index)?.GetMethod();
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The chain of declaring types and the source method. An async method, a lambda and a local
    // function are generated members of compiler-made nested types, whose own names say nothing:
    // those are skipped, and every real type around them stays, so a method of a nested class
    // reads Outer.Nested.Method.
    private static string FrameName(MethodBase method)
    {
        string name = SourceMethodName(method);
        List<string> types = [];
        for (Type? type = method.DeclaringType; type is not null; type = type.DeclaringType)
        {
            if (!IsCompilerGenerated(type))
            {
                types.Insert(0, type.Name);
            }
        }

        types.Add(name);
        return string.Join('.', types);
    }

    private static bool IsCompilerGenerated(Type type) =>
        type.Name.StartsWith('<')
        || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false);

    private static Type? OutermostType(MethodBase method)
    {
        Type? type = method.DeclaringType;
        while (type?.DeclaringType is { } parent)
        {
            type = parent;
        }

        return type;
    }

    private static string SourceMethodName(MethodBase method)
    {
        string name = method.Name;
        if (name == AsyncStateMachineMethod
            && method.DeclaringType is { } stateMachine
            && TryBracketedName(stateMachine.Name, out string asyncName))
        {
            return asyncName;
        }

        return TryBracketedName(name, out string sourceName) ? sourceName : name;
    }

    // "<LoadAsync>d__0" and "<Lam>b__0_0" and "<Outer>g__Local|0_0" name their source member between
    // the angle brackets; "<>c" names nothing.
    private static bool TryBracketedName(string generated, out string source)
    {
        source = string.Empty;
        if (generated.Length < 3 || generated[0] != '<')
        {
            return false;
        }

        int close = generated.IndexOf('>', StringComparison.Ordinal);
        if (close < 2)
        {
            return false;
        }

        source = generated[1..close];
        return true;
    }

    private static bool IsOurs(MethodBase method)
    {
        string? space = OutermostType(method)?.Namespace;
        return space is not null
            && OwnNamespacePrefixes.Any(prefix => space.StartsWith(prefix, StringComparison.Ordinal));
    }
}
