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
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.App.Views;

namespace Heimdall.App.Tests;

/// <summary>
/// How the recovery of unsaved inline edits reaches the file panes: the container fills it into
/// the session manager as a property, the manager hands it to every file view it builds, and the
/// session coordinator points its notice at the main status line. A link missing from this chain
/// leaves a pane exactly as it was before the recovery existed, which is silent.
/// </summary>
/// <remarks>
/// The constructor of the session manager is pinned, so the recovery is a property like the
/// terminal size hints. The hand-overs that exist only as statements are read from source with
/// comments and literals blanked, and each anchor is carried through the statement predicate.
/// </remarks>
public sealed class InlineEditRecoveryWiringTests
{
    [Fact]
    public void TheSessionManager_TakesTheRecoveryAsASettableProperty_NeverAsAConstructorParameter()
    {
        PropertyInfo? property = typeof(EmbeddedSessionManager).GetProperty(
            nameof(EmbeddedSessionManager.EditRecovery),
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotNull(property);
        Assert.Equal(typeof(InlineEditRecovery), property.PropertyType);
        Assert.NotNull(property.SetMethod);

        ConstructorInfo constructor = Assert.Single(typeof(EmbeddedSessionManager).GetConstructors());
        Assert.DoesNotContain(
            constructor.GetParameters(),
            parameter => parameter.ParameterType == typeof(InlineEditRecovery));
    }

    [Fact]
    public void TheFileView_IsATeardownTarget_SoTheSplitServiceAndTheExitPathCanReachIt()
    {
        Assert.True(typeof(IInlineEditTeardownTarget).IsAssignableFrom(typeof(EmbeddedSftpView)));
    }

    [Fact]
    public void TheManager_HandsItsRecoveryToEveryFileViewItCreates()
    {
        string createSftpView = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "EmbeddedSessionManager.cs"),
            "EmbeddedSftpView CreateSftpView("));

        SourceStatements.AssertStatementChain(createSftpView, Flatten("view.EditRecovery = EditRecovery;"));
    }

    [Fact]
    public void TheContainer_FillsTheRecoveryIntoTheManagerItBuilds()
    {
        string configureServices = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void ConfigureServices("));

        SourceStatements.AssertStatementChain(
            configureServices,
            Flatten("services.AddSingleton<IEmbeddedSessionManager>(sp =>"),
            Flatten("manager.EditRecovery = sp.GetRequiredService<InlineEditRecovery>();"));
    }

    [Fact]
    public void TheContainer_RegistersTheStoreOverTheResolvedDataRoot_AndTheRecoveryOverIt()
    {
        string configureServices = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void ConfigureServices("));

        SourceStatements.AssertStatementChain(
            configureServices,
            Flatten("services.AddSingleton(_ => new RecoveredEditStore(dataRoot));"));
        SourceStatements.AssertStatementChain(
            configureServices,
            Flatten("services.AddSingleton(sp => new InlineEditRecovery(sp.GetRequiredService<RecoveredEditStore>(),"));
    }

    [Fact]
    public void TheCoordinator_PointsTheNoticeAtTheMainStatusLine_WhereItWiresTheSizeHints()
    {
        string constructor = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private SessionCoordinator("));

        SourceStatements.AssertStatementChain(
            constructor,
            Flatten("if (_embeddedSessionManager is EmbeddedSessionManager concreteSessionManager)"),
            Flatten("if (concreteSessionManager.EditRecovery is { } editRecovery)"),
            Flatten("editRecovery.SetStatusText = text => _main.StatusText = text;"));
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
