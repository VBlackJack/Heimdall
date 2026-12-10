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
using Heimdall.App.Services;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;
using Heimdall.Core.Logging;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// What the application log keeps of the messages the VNC page sends, through the real
/// <see cref="EmbeddedVncView.HandlePageMessage"/> and the real log file. No window is shown and
/// no browser engine runs.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedVncLogTextTests : IDisposable
{
    private const string Secret = "payroll-db01.contoso.example svc-payroll token=abc123";

    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-vnc-log-{Guid.NewGuid():N}");

    public EmbeddedVncLogTextTests()
    {
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [StaFact]
    public void AConsoleLine_IsLoggedWithItsLevelAndLengthOnly()
    {
        string log = LogAfter("console:error:connecting to ws://" + Secret);

        Assert.Contains("VNC console [error]: length=", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void ASocketClosedConsoleLine_KeepsTheCloseCode()
    {
        string log = LogAfter("console:error:Failed when connecting: Connection closed (code: 1006, reason: " + Secret + ")");

        Assert.Contains("phase=connecting code=1006", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void AnUnknownConsoleLevel_IsLoggedAsOther()
    {
        string log = LogAfter("console:" + Secret + ":text");

        Assert.Contains("VNC console [other]: length=4", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void ADisconnectDetail_IsLoggedAsItsFlagsAndNumbers()
    {
        string log = LogAfter("disconnect-detail:{\"clean\":false,\"code\":1006,\"reason\":\"" + Secret + "\"}");

        Assert.Contains("VNC disconnect detail: clean=false code=1006 omitted=1", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void AMalformedDisconnectDetail_IsLoggedAsAFixedLine()
    {
        string payload = "{\"reason\":\"" + Secret;

        string log = LogAfter("disconnect-detail:" + payload);

        Assert.Contains($"VNC disconnect detail: unreadable payload, length={payload.Length}", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void AnError_IsLoggedWithTheShortSessionIdAndTheLength()
    {
        string message = "connect to " + Secret + " failed";

        string log = LogAfter("error:" + message);

        Assert.Contains($"VNC error for {LogIdentity.Session("s1")}: length={message.Length}", log, StringComparison.Ordinal);
        AssertNoSecret(log);
    }

    [StaFact]
    public void ASecurityFailure_IsLoggedWithItsKeyOnly_WhetherOrNotAPasswordWasSent()
    {
        string before = LogAfter("security-failure:{\"afterPassword\":false,\"reason\":\"" + Secret + "\"}");
        string after = LogAfter("security-failure:{\"afterPassword\":true,\"reason\":\"" + Secret + "\"}");

        Assert.Contains("VNC server refused the sign-in (ErrorVncSecurityRefusedReason)", before, StringComparison.Ordinal);
        Assert.Contains("VNC server refused the sign-in (ErrorVncPasswordRejected)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("ErrorVncSecurityRefusedReason", after, StringComparison.Ordinal);
        AssertNoSecret(before);
        AssertNoSecret(after);
    }

    [StaFact]
    public void ADesktopName_IsNotLogged()
    {
        string log = LogAfter("desktop-name:" + Secret);

        AssertNoSecret(log);
    }

    // What the log gained since the previous call: the file only grows, so each assertion looks at
    // the lines its own message wrote.
    private int _seen;

    private string LogAfter(string message)
    {
        WpfTestHost.Invoke(() =>
        {
            using EmbeddedVncView view = Build();
            view.HandlePageMessage(message);
        });

        FileLogger.Flush();
        string all = string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
        string added = all[_seen..];
        _seen = all.Length;
        return added;
    }

    private static void AssertNoSecret(string text)
    {
        foreach (string part in new[] { "contoso", "payroll", "svc-payroll", "token=abc" })
        {
            Assert.DoesNotContain(part, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A view as InitializeSessionAsync leaves it, without the WebView2 it starts.</summary>
    private static EmbeddedVncView Build()
    {
        EmbeddedVncView view = new();
        view.PageMessageSink = _ => { };
        SetPrivateField(view, "_session", new VncSessionResult("s1", "127.0.0.1", 5901));
        SetPrivateField(view, "_passwordFlow", new VncPasswordFlow(null, null));
        return view;
    }

    private static void SetPrivateField(object target, string fieldName, object value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Field {fieldName} not found.");
        field.SetValue(target, value);
    }
}
