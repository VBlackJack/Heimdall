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
using FluentAssertions;
using Heimdall.App.Services;
using TwinShell.Core.Constants;
using TwinShell.Core.Enums;
using TwinShell.Core.Models;
using TwinShell.Core.Services;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins the opt-in rule that keeps a leading dash and <c>..</c> out of the parameters that name
/// a key file or an account inside a fixed command.
/// </summary>
/// <remarks>
/// <para>
/// A key name goes after <c>~/.ssh/</c> and a user name before <c>@</c>, so a leading dash is read
/// as an option of the tool and <c>..</c> leaves the directory the pattern chose. The rule is a
/// flag on the parameter and not a blanket one on every text parameter, because dozens of shipped
/// parameters legitimately start with a dash.
/// </para>
/// <para>
/// The seed files are read through the same reader the application uses, so a flag missing from a
/// file, or one the reader drops, fails here.
/// </para>
/// </remarks>
public sealed class CommandGeneratorOptionOrTraversalTests
{
    /// <summary>The seed parameters that opt in, by action id and parameter name.</summary>
    public static TheoryData<string, string> FlaggedSeedParameters => new()
    {
        { "ssh-copy-id-install-key", "keyName" },
        { "ssh-copy-id-install-key", "user" },
        { "ssh-show-authorized-keys", "username" },
        { "ssh-keygen-generate-key", "keyName" },
    };

    [Theory]
    [MemberData(nameof(FlaggedSeedParameters))]
    public async Task AFlaggedSeedParameter_CarriesTheFlag(string actionId, string parameterName)
    {
        var template = await SeedTemplateAsync(actionId);

        template.Parameters.Single(p => p.Name == parameterName).RefuseOptionOrTraversal.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(FlaggedSeedParameters))]
    public async Task ALeadingDash_IsRefusedOnBothValidationPaths(string actionId, string parameterName)
    {
        var template = await SeedTemplateAsync(actionId);

        AssertRefused(template, parameterName, "-x");
        AssertRefused(template, parameterName, "  -oProxyCommand=calc");
    }

    [Theory]
    [MemberData(nameof(FlaggedSeedParameters))]
    public async Task ADoubleDot_IsRefusedOnBothValidationPaths(string actionId, string parameterName)
    {
        var template = await SeedTemplateAsync(actionId);

        AssertRefused(template, parameterName, "a/../b");
        AssertRefused(template, parameterName, "..");
    }

    [Theory]
    [MemberData(nameof(FlaggedSeedParameters))]
    public async Task OrdinaryNames_AreStillAccepted(string actionId, string parameterName)
    {
        var template = await SeedTemplateAsync(actionId);

        foreach (string value in new[] { "deploy", "id_ed25519", "ops-key", "my.key", "a-b.c" })
        {
            Dictionary<string, string> values = ValuesFor(template, parameterName, value);

            CreateService().ValidateParameters(template, values, out List<string> errors).Should().BeTrue(
                $"'{value}' is an ordinary name; errors: {string.Join(", ", errors)}");
            System.Action generate = () => CreateService().GenerateCommand(template, values);
            generate.Should().NotThrow();
        }
    }

    [Fact]
    public void TheSameValues_AreAcceptedOnAParameterThatDidNotOptIn()
    {
        var template = LinuxTemplate("echo {v}", new TemplateParameter { Name = "v", Label = "Value", Required = true });

        foreach (string value in new[] { "-x", "a/../b" })
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["v"] = value };

            CreateService().ValidateParameters(template, values, out List<string> errors).Should().BeTrue(
                $"'{value}' is only refused where the parameter asks for it; errors: {string.Join(", ", errors)}");
            System.Action generate = () => CreateService().GenerateCommand(template, values);
            generate.Should().NotThrow();
        }
    }

    [Fact]
    public void AChoiceIsExemptWhateverItsFlag()
    {
        var parameter = new TemplateParameter
        {
            Name = "mode",
            Label = "Mode",
            Type = TemplateParameter.ChoiceTypeName,
            Required = true,
            AllowedValues = ["-a", "plain"],
            RefuseOptionOrTraversal = true
        };
        var template = LinuxTemplate("tool {mode}", parameter);
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["mode"] = "-a" };

        CreateService().ValidateParameters(template, values, out List<string> errors).Should().BeTrue(
            $"membership of the offered set decides a choice; errors: {string.Join(", ", errors)}");
        System.Action generate = () => CreateService().GenerateCommand(template, values);
        generate.Should().NotThrow();
    }

    [Fact]
    public void AValueTheFlagRefuses_IsReportedWithItsOwnMessage()
    {
        var template = LinuxTemplate(
            "cat ~/.ssh/{k}",
            new TemplateParameter { Name = "k", Label = "Key", Required = true, RefuseOptionOrTraversal = true });
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "-x" };

        CreateService().ValidateParameters(template, values, out List<string> errors);

        errors.Should().Equal(MessageKeys.ValidationParameterOptionOrTraversal);
    }

    private static void AssertRefused(CommandTemplate template, string parameterName, string value)
    {
        Dictionary<string, string> values = ValuesFor(template, parameterName, value);

        CreateService().ValidateParameters(template, values, out List<string> errors).Should().BeFalse(
            $"'{value}' must be refused for {parameterName} by ValidateParameters");
        errors.Should().Contain(MessageKeys.ValidationParameterOptionOrTraversal);

        System.Action generate = () => CreateService().GenerateCommand(template, values);
        generate.Should().Throw<InvalidOperationException>(
            $"'{value}' must be refused for {parameterName} by GenerateCommand")
            .WithMessage(MessageKeys.ValidationParameterOptionOrTraversal);
    }

    /// <summary>A value for every parameter: the seed default or a neutral one, and the probe for the one under test.</summary>
    private static Dictionary<string, string> ValuesFor(CommandTemplate template, string parameterName, string probe)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (TemplateParameter parameter in template.Parameters)
        {
            values[parameter.Name] = parameter.Name == parameterName
                ? probe
                : parameter.IsChoice
                    ? parameter.AllowedValues![0]
                    : parameter.Type.ToLowerInvariant() switch
                    {
                        "int" or "integer" or "number" => string.IsNullOrWhiteSpace(parameter.DefaultValue) ? "22" : parameter.DefaultValue,
                        "hostname" => "srv01",
                        _ => string.IsNullOrWhiteSpace(parameter.DefaultValue) ? "ops" : parameter.DefaultValue
                    };
        }

        return values;
    }

    private static async Task<CommandTemplate> SeedTemplateAsync(string actionId)
    {
        string file = Path.Combine(CommandGeneratorServiceTests.FindSeedActionsDirectory(), actionId + ".json");
        List<ActionModel> actions = await TwinShellBootstrapper.ReadSeedActionsAsync([file]);

        return actions.Single().LinuxCommandTemplate
            ?? throw new InvalidOperationException($"{actionId} has no Linux template.");
    }

    private static CommandTemplate LinuxTemplate(string pattern, params TemplateParameter[] parameters) =>
        new()
        {
            Id = "linux-template",
            Name = "Linux template",
            Platform = Platform.Linux,
            CommandPattern = pattern,
            Parameters = [.. parameters]
        };

    private static CommandGeneratorService CreateService() =>
        new(new FakeTwinShellLocalizationService());
}
