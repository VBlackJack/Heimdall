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
using System.Windows;
using System.Windows.Threading;
using Heimdall.App.ViewModels.Tools;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The view is built but never initialized: initializing it opens the user's scan history and
/// knowledge base. Results are handed to its view model as a scan would.
/// </summary>
[Collection(CredentialDialogPasswordDirtyCollection.Name)]
public sealed class NetworkCartographyViewLanguageTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task ALanguageChange_LeavesEveryRowDescribingItsOwnHost()
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        var french = new LocalizationManager();
        await french.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "fr");
        HostScanResult first = CreateHost("192.0.2.1", expired: true);
        HostScanResult second = CreateHost("192.0.2.2", expired: false);
        HostScanResult third = CreateHost("192.0.2.3", expired: false);

        RunOnStaThread(() =>
        {
            App application = CreateApplication();
            NetworkCartographyView? view = null;
            try
            {
                view = new NetworkCartographyView();
                NetworkCartographyViewModel vm = Field<NetworkCartographyViewModel>(view, "_vm");
                SetField(view, "_localizer", localizer);
                // The order the hosts answered in, then the sorted list of the finished scan.
                vm.HostResults = [third, first, second];
                vm.HostResults = [first, second, third];
                var rows = Field<IEnumerable<NetworkCartographyView.CartographyRowViewModel>>(view, "_results");

                localizer.SwitchLocaleAsync("fr").GetAwaiter().GetResult();
                MethodInfo? changed = typeof(NetworkCartographyView).GetMethod("OnLocaleChanged", Private);
                Assert.NotNull(changed);
                changed.Invoke(view, ["fr"]);

                Assert.Equal(
                    [third.IpAddress, first.IpAddress, second.IpAddress],
                    rows.Select(row => row.IpAddress));
                foreach (NetworkCartographyView.CartographyRowViewModel row in rows)
                {
                    HostScanResult host = vm.HostResults.Single(h => h.IpAddress == row.IpAddress);
                    CertificateInfo certificate = host.Services[0].Certificate!;
                    Assert.StartsWith(
                        $"{french["ToolNetMapTipIp"]}: {row.IpAddress}", row.DetailTooltip, StringComparison.Ordinal);
                    Assert.Equal(NetworkCartographyView.DescribeTlsStatus(french, certificate), row.TlsStatus);
                    Assert.Equal(
                        french[certificate.IsExpired ? "ToolNetMapCertExpired" : "ToolNetMapCertValid"],
                        row.CertStatus);
                }
            }
            finally
            {
                view?.Dispose();
                ResetApplicationSingleton(application);
            }
        });
    }

    private static HostScanResult CreateHost(string ipAddress, bool expired)
    {
        var certificate = new CertificateInfo(
            "CN=test", "CN=test", new DateTime(2020, 1, 1), new DateTime(expired ? 2021 : 2090, 1, 1),
            expired, false, "RSA", "SHA256", [], "TLS 1.3", "00");
        return new HostScanResult(
            ipAddress, null, true, 5,
            [new ServiceResult(443, true, "HTTPS", null, null, 1, certificate)],
            null, []);
    }

    private static T Field<T>(NetworkCartographyView view, string name)
    {
        FieldInfo? field = typeof(NetworkCartographyView).GetField(name, Private);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<T>(field.GetValue(view));
    }

    private static void SetField(NetworkCartographyView view, string name, object value)
    {
        FieldInfo? field = typeof(NetworkCartographyView).GetField(name, Private);
        Assert.NotNull(field);
        field.SetValue(view, value);
    }

    private static App CreateApplication()
    {
        Assert.Null(Application.Current);
        App application = new();
        application.InitializeComponent();
        return application;
    }

    private static void ResetApplicationSingleton(App application)
    {
        Assert.Same(application, Application.Current);
        BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        FieldInfo? appInstance = typeof(Application).GetField("_appInstance", flags);
        FieldInfo? appCreated = typeof(Application).GetField("_appCreatedInThisAppDomain", flags);
        FieldInfo? isShuttingDown = typeof(Application).GetField("_isShuttingDown", flags);
        Assert.NotNull(appInstance);
        Assert.NotNull(appCreated);
        Assert.NotNull(isShuttingDown);
        appInstance.SetValue(null, null);
        appCreated.SetValue(null, false);
        isShuttingDown.SetValue(null, false);
        Assert.Null(Application.Current);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA thread did not finish");
        Assert.Null(exception);
    }
}
