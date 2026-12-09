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
using Heimdall.App.Services;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// A search that matches tools of a pack the user turned off says how many, so the user does not
/// conclude the tool does not exist. A tool of a pack the organisation forbids stays invisible,
/// including through that count.
/// </summary>
/// <remarks>
/// Not covered: the hint row itself on the Tools tab, which is built as WPF elements.
/// </remarks>
public sealed class TurnedOffPackSearchHintTests
{
    private const string SharedLabelFragment = "palettetool";
    private const string PortScanQuery = "portscan";
    private const string PortScanId = "PORTSCAN";
    private const string BannerId = "BANNER";
    private const string SnmpId = "SNMPWALK";
    private const string HashId = "HASH";
    private const string PingId = "PING";
    private const int ThreeAuditTools = 3;

    private static readonly Func<string, string> Identity = key => key;

    private static ToolAvailability CreateAvailability(bool auditForbiddenByPolicy, bool auditTurnedOffByUser)
    {
        ToolPackPolicy policy = auditForbiddenByPolicy
            ? new ToolPackPolicy(name => name == ToolPackPolicy.ValueNameFor(ToolPack.Audit)
                ? ToolPackPolicy.ForbiddenValue
                : ToolPackPolicy.NoRestrictionValue)
            : new ToolPackPolicy(_ => null);
        AppSettings settings = new()
        {
            DisabledToolPacks = auditTurnedOffByUser ? [nameof(ToolPack.Audit)] : [],
            RecipesPackMigrated = true,
        };
        return new ToolAvailability(new ToolRegistry(), policy, () => settings, _ => { });
    }

    private static List<ToolDescriptor> Tools(params string[] ids)
    {
        ToolRegistry registry = new();
        return [.. ids.Select(id => registry.GetById(id)!)];
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }

    [Fact]
    public void OneMatchInATurnedOffPackCountsOne()
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId, HashId), PortScanQuery, Identity);

        Assert.Equal(1, count);
    }

    [Fact]
    public void ThreeMatchesInATurnedOffPackCountThree()
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId, BannerId, SnmpId, HashId, PingId), SharedLabelFragment, Identity);

        Assert.Equal(ThreeAuditTools, count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AForbiddenPackIsNeverCounted_EvenWhenTheUserAlsoTurnedItOff(bool alsoTurnedOffByUser)
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: true, auditTurnedOffByUser: alsoTurnedOffByUser);
        Assert.Equal(ToolAvailabilityState.ForbiddenByPolicy, availability.GetState(PortScanId));

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId, BannerId, SnmpId, HashId), SharedLabelFragment, Identity);

        Assert.Equal(0, count);
    }

    [Fact]
    public void ASearchThatMatchesOnlyListedToolsCountsNothing()
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(HashId, PingId), SharedLabelFragment, Identity);

        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AnEmptySearchCountsNothing(string? search)
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId, BannerId, HashId), search, Identity);

        Assert.Equal(0, count);
    }

    [Fact]
    public void ASearchThatMatchesNothingCountsNothing()
    {
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);

        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId, BannerId, HashId), "qqqqqqqq", Identity);

        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("en", 1, "1 more result in a tool pack that is turned off. Turn packs on in Settings.")]
    [InlineData("en", 3, "3 more results in tool packs that are turned off. Turn packs on in Settings.")]
    [InlineData("fr", 1, "1 résultat de plus dans un pack d'outils désactivé. Activez les packs dans les Paramètres.")]
    [InlineData("fr", 3, "3 résultats de plus dans des packs d'outils désactivés. Activez les packs dans les Paramètres.")]
    [InlineData("es", 1, "1 resultado más en un paquete de herramientas desactivado. Active los paquetes en Ajustes.")]
    [InlineData("es", 3, "3 resultados más en paquetes de herramientas desactivados. Active los paquetes en Ajustes.")]
    public async Task TheHintIsWordedByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, ToolsTabPopulationService.DescribeTurnedOffHint(localizer, count));
    }

    [Fact]
    public async Task TheHintNamesNoTool()
    {
        LocalizationManager localizer = await CreateLocalizerAsync("en");
        ToolAvailability availability = CreateAvailability(auditForbiddenByPolicy: false, auditTurnedOffByUser: true);
        int count = ToolsTabPopulationService.CountTurnedOffMatches(
            availability, Tools(PortScanId), PortScanQuery, localizer.GetString);

        string hint = ToolsTabPopulationService.DescribeTurnedOffHint(localizer, count);

        Assert.DoesNotContain(PortScanQuery, hint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(localizer.GetString("PaletteToolPortScan"), hint, StringComparison.OrdinalIgnoreCase);
    }
}
