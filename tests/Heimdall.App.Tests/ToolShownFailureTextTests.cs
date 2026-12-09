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
using System.Runtime.InteropServices;
using Heimdall.App.Services;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The toolbox lines that report a failure which can carry a path the user did not choose, or
/// key or account material, describe the failure in the user's language and never repeat the
/// exception's own text.
/// </summary>
public sealed class ToolShownFailureTextTests
{
    // The text of a temporary file the application wrote itself, under the user's profile.
    private const string SeededMessage = "Access to the path 'C:\\Users\\someone\\AppData\\Roaming\\Heimdall\\config.json.tmp' is denied.";

    private const string PathLeakFragmentUser = "someone";

    private const string PathLeakFragmentFile = "config.json";

    // ERROR_SHARING_VIOLATION as an HRESULT.
    private const int SharingViolationHResult = unchecked((int)0x80070020);

    // E_FAIL: a failure with no file meaning.
    private const int UnrelatedHResult = unchecked((int)0x80004005);

    private const string InUseKeyName = "FileFailureInUse";

    private const string AccessDeniedKeyName = "FileFailureAccessDenied";

    private const string OtherKeyName = "FileFailureOther";

    private const string FleetFailedKeyName = "ToolSshServerAuditFleetFailed";

    private const string BaselineSaveFailedKeyName = "ToolSshServerAuditFleetBaselineSaveFailed";

    private const string FleetComplianceKeyName = "ToolSshAuditFleetError";

    private const string KbClearKeyName = "ToolNetMapErrorKbClearFailed";

    private const string DeployKeyName = "ToolSshKeyGenDeployFailed";

    private const string WebViewUnavailableKeyName = "ToolDiagramWebViewUnavailable";

    private const string WebViewNotFoundKeyName = "ErrorWebView2NotFound";

    // By name: this project holds no reference to the WebView2 assembly, the application does.
    private const string WebViewRuntimeNotFoundTypeName =
        "Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException, Microsoft.Web.WebView2.Core";

    public static TheoryData<string, string> FileTemplateCases() => new()
    {
        { nameof(SshServerAuditView.DescribeFleetFailure), FleetFailedKeyName },
        { nameof(SshServerAuditView.DescribeBaselineSaveFailure), BaselineSaveFailedKeyName },
        { nameof(SshKeyAuditView.DescribeFleetComplianceFailure), FleetComplianceKeyName },
        { nameof(NetworkCartographyView.DescribeKbClearFailure), KbClearKeyName },
    };

    [Theory]
    [MemberData(nameof(FileTemplateCases))]
    public async Task AFileInUseFailure_FillsTheTemplateWithTheInUseSentence_AndNamesNoPath(
        string describer,
        string templateKey)
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new IOException(SeededMessage, SharingViolationHResult);

        string text = Describe(describer, ex, localizer);

        Assert.Equal(localizer.Format(templateKey, localizer[InUseKeyName]), text);
        AssertNoLeak(text, ex);
    }

    [Theory]
    [MemberData(nameof(FileTemplateCases))]
    public async Task AnUnknownFailure_FillsTheTemplateWithItsTypeAndHResult(string describer, string templateKey)
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new InvalidOperationException(SeededMessage);

        string text = Describe(describer, ex, localizer);

        string detail = localizer.Format(OtherKeyName, $"{nameof(InvalidOperationException)} 0x{ex.HResult:X8}");
        Assert.Equal(localizer.Format(templateKey, detail), text);
        Assert.Contains("0x80131509", text, StringComparison.Ordinal);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task TheBaselineSaveSentence_InFrench_CarriesItsAccents()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("fr");
        var ex = new IOException(SeededMessage, SharingViolationHResult);

        string text = SshServerAuditView.DescribeBaselineSaveFailure(ex, localizer);

        Assert.Contains("termin\u00e9", text, StringComparison.Ordinal);
        Assert.Contains("r\u00e9f\u00e9rence", text, StringComparison.Ordinal);
        Assert.Contains("utilis\u00e9", text, StringComparison.Ordinal);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task TheFleetFailureSentence_InFrench_CarriesItsAccents()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("fr");

        string text = SshServerAuditView.DescribeFleetFailure(new UnauthorizedAccessException(SeededMessage), localizer);

        Assert.StartsWith("\u00c9chec de l'audit du parc", text, StringComparison.Ordinal);
        Assert.Contains("refus\u00e9", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeployFailure_FillsTheDeployTemplateWithTheSshSentence_AndNamesNoPath()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new IOException(SeededMessage, SharingViolationHResult);

        string text = SshKeyAuditView.DescribeDeployFailure(ex, localizer);

        Assert.Equal(
            localizer.Format(DeployKeyName, SshDialogFailureText.Describe(ex, localizer, null)),
            text);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task TheWebViewRuntimeMissing_GivesTheInstallSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();

        var ex = (Exception)Activator.CreateInstance(
            Type.GetType(WebViewRuntimeNotFoundTypeName, throwOnError: true)!,
            SeededMessage)!;

        string text = DiagramEditorView.DescribeInitFailure(ex, localizer);

        Assert.Equal(localizer[WebViewNotFoundKeyName], text);
    }

    [Fact]
    public async Task AnInitFailureThatIsAFileFailure_GivesTheFileSentenceAlone()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new UnauthorizedAccessException(SeededMessage);

        string text = DiagramEditorView.DescribeInitFailure(ex, localizer);

        Assert.Equal(localizer[AccessDeniedKeyName], text);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task AnInitFailureWithNoFileMeaning_GivesTheUnavailableSentence()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var ex = new COMException(SeededMessage, UnrelatedHResult);

        string text = DiagramEditorView.DescribeInitFailure(ex, localizer);

        Assert.Equal(localizer[WebViewUnavailableKeyName], text);
        Assert.Contains("diagram editor", text, StringComparison.Ordinal);
        AssertNoLeak(text, ex);
    }

    [Fact]
    public async Task TheUnavailableSentence_InFrench_NamesTheDiagramEditorWithItsAccents()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync("fr");
        var ex = new COMException(SeededMessage, UnrelatedHResult);

        string text = DiagramEditorView.DescribeInitFailure(ex, localizer);

        Assert.Contains("l'\u00e9diteur de diagrammes", text, StringComparison.Ordinal);
        Assert.Contains("initialis\u00e9", text, StringComparison.Ordinal);
    }

    private static string Describe(string describer, Exception ex, LocalizationManager localizer) => describer switch
    {
        nameof(SshServerAuditView.DescribeFleetFailure) => SshServerAuditView.DescribeFleetFailure(ex, localizer),
        nameof(SshServerAuditView.DescribeBaselineSaveFailure) => SshServerAuditView.DescribeBaselineSaveFailure(ex, localizer),
        nameof(SshKeyAuditView.DescribeFleetComplianceFailure) => SshKeyAuditView.DescribeFleetComplianceFailure(ex, localizer),
        nameof(NetworkCartographyView.DescribeKbClearFailure) => NetworkCartographyView.DescribeKbClearFailure(ex, localizer),
        _ => throw new ArgumentOutOfRangeException(nameof(describer), describer, null),
    };

    private static void AssertNoLeak(string text, Exception ex)
    {
        Assert.DoesNotContain(ex.Message, text, StringComparison.Ordinal);
        Assert.DoesNotContain(PathLeakFragmentUser, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PathLeakFragmentFile, text, StringComparison.OrdinalIgnoreCase);
    }
}
