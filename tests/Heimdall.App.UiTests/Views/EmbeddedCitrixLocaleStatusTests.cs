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

using System.Reflection;
using Heimdall.App.UiTests.Infrastructure;
using Heimdall.App.Views;
using Heimdall.Core.Localization;

namespace Heimdall.App.UiTests.Views;

/// <summary>
/// A locale change on an embedded Citrix view re-applies the view's last running state rather
/// than inferring liveness from the session-event disconnect latch.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class EmbeddedCitrixLocaleStatusTests
{
    [StaFact]
    public void OnLocaleChanged_WhenSessionIsNotRunning_KeepsTerminateDisabled()
    {
        bool terminateEnabled = true;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedCitrixView view = new();
            SetPrivateField(view, "_localizer", new LocalizationManager());

            InvokePrivateMethod(view, "UpdateStatus", false);
            InvokePrivateMethod(view, "OnLocaleChanged", "en");

            terminateEnabled = view.TerminateButton.IsEnabled;
        });

        Assert.False(terminateEnabled);
    }

    [StaFact]
    public void OnLocaleChanged_WhenSessionIsRunning_KeepsTerminateEnabled()
    {
        bool terminateEnabled = false;

        WpfTestHost.Invoke(() =>
        {
            using EmbeddedCitrixView view = new();
            SetPrivateField(view, "_localizer", new LocalizationManager());

            InvokePrivateMethod(view, "UpdateStatus", true);
            InvokePrivateMethod(view, "OnLocaleChanged", "en");

            terminateEnabled = view.TerminateButton.IsEnabled;
        });

        Assert.True(terminateEnabled);
    }

    private static void SetPrivateField(object target, string fieldName, object value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Field {fieldName} not found.");
        field.SetValue(target, value);
    }

    private static void InvokePrivateMethod(object target, string methodName, params object?[] args)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Method {methodName} not found.");
        method.Invoke(target, args);
    }
}
