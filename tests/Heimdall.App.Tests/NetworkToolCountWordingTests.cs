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
using Heimdall.App.ViewModels.ToolsTab;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Network;

namespace Heimdall.App.Tests;

/// <summary>
/// The network and miscellaneous tools word their counts by their number in the shell's
/// language: French takes the singular for 0 and 1, English and Spanish for 1 only.
/// </summary>
public sealed class NetworkToolCountWordingTests
{
    [Theory]
    [InlineData("en", 1, "1 entry")]
    [InlineData("en", 3, "3 entries")]
    [InlineData("fr", 0, "0 entrée")]
    [InlineData("fr", 1, "1 entrée")]
    [InlineData("fr", 3, "3 entrées")]
    [InlineData("es", 1, "1 entrada")]
    [InlineData("es", 3, "3 entradas")]
    public async Task ArpMonitor_WordsTheEntryTotalByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, ArpMonitorViewModel.DescribeTotal(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "1 OID retrieved")]
    [InlineData("en", 3, "3 OIDs retrieved")]
    [InlineData("fr", 0, "0 OID récupéré")]
    [InlineData("fr", 1, "1 OID récupéré")]
    [InlineData("fr", 3, "3 OID récupérés")]
    [InlineData("es", 1, "1 OID obtenido")]
    [InlineData("es", 3, "3 OID obtenidos")]
    public async Task SnmpWalker_WordsTheRetrievedOidCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SnmpWalkerViewModel.DescribeProgress(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "No answer from the SNMP agent (1 OID retrieved before it went silent).")]
    [InlineData("en", 3, "No answer from the SNMP agent (3 OIDs retrieved before it went silent).")]
    [InlineData("fr", 0, "Aucune réponse de l'agent SNMP (0 OID récupéré avant le silence).")]
    [InlineData("fr", 1, "Aucune réponse de l'agent SNMP (1 OID récupéré avant le silence).")]
    [InlineData("fr", 3, "Aucune réponse de l'agent SNMP (3 OID récupérés avant le silence).")]
    [InlineData("es", 1, "Sin respuesta del agente SNMP (1 OID obtenido antes de que dejara de responder).")]
    public async Task SnmpWalker_WordsTheTimeoutOidCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, SnmpWalkerViewModel.DescribeTimeout(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, 1, 1, 3, "1 open, 1 blocked, 1 timeout (3 total)")]
    [InlineData("en", 4, 2, 0, 6, "4 open, 2 blocked, 0 timeout (6 total)")]
    [InlineData("fr", 1, 1, 1, 3, "1 ouvert, 1 bloqué, 1 timeout (3 total)")]
    [InlineData("fr", 0, 0, 2, 2, "0 ouvert, 0 bloqué, 2 timeout (2 total)")]
    [InlineData("fr", 4, 2, 0, 6, "4 ouverts, 2 bloqués, 0 timeout (6 total)")]
    [InlineData("es", 1, 1, 1, 3, "1 abierto, 1 bloqueado, 1 tiempo agotado (3 en total)")]
    [InlineData("es", 4, 2, 0, 6, "4 abiertos, 2 bloqueados, 0 tiempo agotado (6 en total)")]
    public async Task FirewallTester_WordsEachCountOfTheSummaryByItsNumber(
        string locale, int open, int closed, int timeout, int total, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(
            expected,
            FirewallTesterViewModel.DescribeSummary(localizer, new FwProbeSummary(open, closed, timeout, total)));
    }

    [Theory]
    [InlineData("en", 1, "1 sent")]
    [InlineData("en", 3, "3 sent")]
    [InlineData("fr", 0, "0 envoyé")]
    [InlineData("fr", 1, "1 envoyé")]
    [InlineData("fr", 3, "3 envoyés")]
    [InlineData("es", 1, "1 enviado")]
    [InlineData("es", 3, "3 enviados")]
    public async Task PingTool_WordsTheSentCountByItsNumber(string locale, int sent, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, PingToolView.DescribeSentCount(localizer, sent));
    }

    [Theory]
    [InlineData("en", 1, 1, "Ping complete: 1 sent, 1 received, {0}% loss")]
    [InlineData("en", 4, 3, "Ping complete: 4 sent, 3 received, {0}% loss")]
    [InlineData("fr", 0, 0, "Ping terminé : 0 envoyé, 0 reçu, {0}% de perte")]
    [InlineData("fr", 1, 1, "Ping terminé : 1 envoyé, 1 reçu, {0}% de perte")]
    [InlineData("fr", 4, 3, "Ping terminé : 4 envoyés, 3 reçus, {0}% de perte")]
    [InlineData("es", 1, 1, "Ping completo: 1 enviado, 1 recibido, {0}% de pérdida")]
    [InlineData("es", 4, 3, "Ping completo: 4 enviados, 3 recibidos, {0}% de pérdida")]
    public async Task PingTool_WordsTheSentAndReceivedCountsOfTheSummaryByTheirNumber(
        string locale, int sent, int received, string expectedTemplate)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);
        const double loss = 25;
        string lossText = $"{loss:F1}";

        Assert.Equal(
            expectedTemplate.Replace("{0}", lossText, StringComparison.Ordinal),
            PingToolView.DescribeComplete(localizer, sent, received, loss));
    }

    [Theory]
    [InlineData("en", 1, "Trace complete - 1 hop")]
    [InlineData("en", 8, "Trace complete - 8 hops")]
    [InlineData("fr", 0, "Trace terminée - 0 saut")]
    [InlineData("fr", 1, "Trace terminée - 1 saut")]
    [InlineData("fr", 8, "Trace terminée - 8 sauts")]
    [InlineData("es", 1, "Trazado completo - 1 salto")]
    [InlineData("es", 8, "Trazado completo - 8 saltos")]
    public async Task Traceroute_WordsTheHopCountByItsNumber(string locale, int hops, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, TracerouteViewModel.DescribeComplete(localizer, hops));
    }

    [Theory]
    [InlineData("en", 1, "1 entry parsed.")]
    [InlineData("en", 3, "3 entries parsed.")]
    [InlineData("fr", 0, "0 entrée analysée.")]
    [InlineData("fr", 1, "1 entrée analysée.")]
    [InlineData("fr", 3, "3 entrées analysées.")]
    [InlineData("es", 1, "1 entrada interpretada.")]
    [InlineData("es", 3, "3 entradas interpretadas.")]
    public async Task CronJob_WordsTheParsedEntryCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CronJobViewModel.DescribeParsed(localizer, count));
    }

    [Theory]
    [InlineData("en", 1, "1 scheduled task found.")]
    [InlineData("en", 3, "3 scheduled tasks found.")]
    [InlineData("fr", 0, "0 tâche planifiée trouvée.")]
    [InlineData("fr", 1, "1 tâche planifiée trouvée.")]
    [InlineData("fr", 3, "3 tâches planifiées trouvées.")]
    [InlineData("es", 1, "1 tarea programada encontrada.")]
    [InlineData("es", 3, "3 tareas programadas encontradas.")]
    public async Task CronJob_WordsTheScheduledTaskCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CronJobViewModel.DescribeTasks(localizer, count));
    }

    [Theory]
    [InlineData("en", "1", "Runs every minute")]
    [InlineData("en", "5", "Runs every 5 minutes")]
    [InlineData("fr", "1", "S'exécute chaque minute")]
    [InlineData("fr", "15", "S'exécute toutes les 15 minutes")]
    [InlineData("es", "1", "Se ejecuta cada minuto")]
    [InlineData("es", "10", "Se ejecuta cada 10 minutos")]
    public async Task CrontabBuilder_WordsTheMinuteIntervalByItsNumber(string locale, string interval, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, CrontabBuilderView.DescribeEveryNMin(localizer, interval));
    }

    [Theory]
    [InlineData("en", 1, "1 tool")]
    [InlineData("en", 12, "12 tools")]
    [InlineData("fr", 0, "0 outil")]
    [InlineData("fr", 1, "1 outil")]
    [InlineData("fr", 12, "12 outils")]
    [InlineData("es", 1, "1 herramienta")]
    [InlineData("es", 12, "12 herramientas")]
    public async Task ToolsTab_WordsTheVisibleToolCountByItsNumber(string locale, int count, string expected)
    {
        LocalizationManager localizer = await CreateLocalizerAsync(locale);

        Assert.Equal(expected, ToolsTabViewModel.DescribeToolCount(localizer, count));
    }

    private static async Task<LocalizationManager> CreateLocalizerAsync(string locale)
    {
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), locale);
        return localizer;
    }
}
