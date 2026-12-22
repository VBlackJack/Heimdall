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

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// A rotation gives the new key the restrictions of the old one, or writes nothing: the deployment runs
/// against a scripted server that answers the listing and records what it was asked to write.
/// </summary>
public sealed class SshKeyRotationRestrictionsTests
{
    private const string Primary = "primary";
    private const string Secondary = "secondary";

    private static readonly string OldKey = NewKeyLine("old");
    private static readonly string NewKey = NewKeyLine("new");

    private static string NewKeyLine(string comment) =>
        SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static string Identity(string line) => string.Join(' ', line.Split(' ')[..2]);

    [Theory]
    [InlineData("from=\"10.0.0.0/8\"")]
    [InlineData("restrict,no-pty,permitopen=\"db:5432\",permitlisten=\"8080\",environment=\"A=b c\"")]
    [InlineData("from=\"command=x\"")]
    public async Task TheRestrictionsOfTheOldKey_AreWrittenInFrontOfTheNewOne(string options)
    {
        var server = new ScriptedServer { [Primary] = $"{options} {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.True(result.Deployment.Success);
        Assert.Equal($"{options} {NewKey}", server.WrittenLine);
        Assert.Equal(options, result.CopiedOptions);
        Assert.True(result.OldKeyChecked);
    }

    [Fact]
    public async Task AnOldKeyOnlyInTheSecondFile_StillHandsOverItsRestrictions()
    {
        var server = new ScriptedServer { [Primary] = "# nothing\n", [Secondary] = $"restrict {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.True(result.Deployment.Success);
        Assert.Equal($"restrict {NewKey}", server.WrittenLine);
    }

    [Fact]
    public async Task AnOldKeyInNeitherFile_DeploysAsBefore()
    {
        var server = new ScriptedServer { [Primary] = $"no-pty {NewKeyLine("someone else")}\n# from=\"a\" {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.True(result.Deployment.Success);
        Assert.Equal(NewKey, server.WrittenLine);
        Assert.Empty(result.CopiedOptions);
        Assert.True(result.OldKeyChecked);
    }

    [Theory]
    [InlineData("command=\"/bin/backup\"", SshKeyRestrictionRefusal.ForcedCommandOrCertificate)]
    [InlineData("no-pty,COMMAND=\"/bin/backup\"", SshKeyRestrictionRefusal.ForcedCommandOrCertificate)]
    [InlineData("cert-authority", SshKeyRestrictionRefusal.ForcedCommandOrCertificate)]
    [InlineData("principals=\"root\"", SshKeyRestrictionRefusal.ForcedCommandOrCertificate)]
    [InlineData("environment=\"A=\\\"b\\\"\"", SshKeyRestrictionRefusal.UnusableOptions)]
    [InlineData("from=\"a\u0007\"", SshKeyRestrictionRefusal.UnusableOptions)]
    [InlineData("expiry-time=\"soon\"", SshKeyRestrictionRefusal.UnusableOptions)]
    [InlineData("expiry-time=\"20200101\"", SshKeyRestrictionRefusal.Expired)]
    public async Task OptionsThatCannotBeCarriedOver_RefuseBeforeAnyWrite(string options, SshKeyRestrictionRefusal refusal)
    {
        var server = new ScriptedServer { [Primary] = $"{options} {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        AssertRefused(server, result, refusal);
    }

    [Fact]
    public async Task OptionsOverTheLengthLimit_RefuseBeforeAnyWrite()
    {
        string options = $"from=\"{new string('a', SshAuthorizedKeysService.MaxOptionsLength)}\"";
        var server = new ScriptedServer { [Primary] = $"{options} {OldKey}\n" };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.UnusableOptions);
    }

    [Theory]
    [InlineData("restrict ", "")]
    [InlineData("from=\"a\" ", "from=\"b\" ")]
    public async Task TwoLinesWithDifferentOptions_RefuseBeforeAnyWrite(string first, string second)
    {
        var server = new ScriptedServer { [Primary] = $"{first}{OldKey}\n", [Secondary] = $"{second}{OldKey}\n" };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.ConflictingOptions);
    }

    [Fact]
    public async Task ALineThatHoldsTheOldKeyButCannotBeRead_IsNotTakenForAbsent()
    {
        var server = new ScriptedServer { [Primary] = $"from=\"10.0.0.1\", restrict {OldKey}\n" };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.UnreadableKeyLine);
    }

    [Theory]
    [InlineData("SYMLINK")]
    [InlineData("UNREADABLE")]
    [InlineData("TRUNCATED")]
    public async Task ASecondFileThatCannotBeRead_RefusesBeforeAnyWrite(string note)
    {
        var server = new ScriptedServer { [Primary] = $"{OldKey}\n", SecondaryNote = note };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.FileNotRead);
    }

    [Fact]
    public async Task ASymbolicLinkAsTheFirstFile_RefusesBeforeAnyWrite()
    {
        var server = new ScriptedServer { PrimaryIsSymlink = true };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.FileNotRead);
    }

    [Fact]
    public async Task AnAnswerWithoutTheListingMarkers_StopsBeforeTheDeployment()
    {
        var server = new ScriptedServer { ForcedCommandOutput = "Backup only.\n" };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.ListingNotAnswered);
    }

    [Theory]
    [InlineData("expiry-time=\"20991231\"", false)]
    [InlineData("verify-required", true)]
    [InlineData("no-touch-required", true)]
    public async Task ExpiryAndHardwareOptions_AreCopiedAndReported(string options, bool hardwareLost)
    {
        var server = new ScriptedServer { [Primary] = $"{options} {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.Equal($"{options} {NewKey}", server.WrittenLine);
        Assert.Equal(hardwareLost, result.HardwareProtectionLost);
        Assert.Equal(options.StartsWith("expiry", StringComparison.Ordinal) ? new DateTime(2099, 12, 31) : null, result.ExpiresOn);
    }

    [Fact]
    public async Task AKeyAlreadyOnTheServer_ClaimsNoCopy()
    {
        var server = new ScriptedServer
        {
            [Primary] = $"restrict,expiry-time=\"20991231\" {OldKey}\n",
            AlreadyPresent = true
        };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.True(result.Deployment.AlreadyInstalled);
        Assert.Empty(result.CopiedOptions);
        Assert.Null(result.ExpiresOn);
    }

    // A time without a suffix is in the server's zone: it has passed everywhere only twelve hours later.
    [Theory]
    [InlineData(-6, "", SshKeyRestrictionRefusal.None)]
    [InlineData(-13, "", SshKeyRestrictionRefusal.Expired)]
    [InlineData(-6, "Z", SshKeyRestrictionRefusal.Expired)]
    public async Task AnExpiryTime_IsRefusedOnlyWhenItHasPassed(int hours, string suffix, SshKeyRestrictionRefusal refusal)
    {
        string time = DateTime.UtcNow.AddHours(hours).ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var server = new ScriptedServer { [Primary] = $"expiry-time=\"{time}{suffix}\" {OldKey}\n" };

        SshKeyRotationDeployResult result = await server.DeployAsync();

        Assert.Equal(refusal, result.Refusal);
    }

    [Fact]
    public async Task OptionsWithUndecodableBytes_RefuseBeforeAnyWrite()
    {
        var server = new ScriptedServer { [Primary] = $"environment=\"A=\uFFFD\" {OldKey}\n" };

        AssertRefused(server, await server.DeployAsync(), SshKeyRestrictionRefusal.UnusableOptions);
    }

    private static void AssertRefused(ScriptedServer server, SshKeyRotationDeployResult result, SshKeyRestrictionRefusal refusal)
    {
        Assert.Null(server.WrittenLine);
        Assert.Equal(1, server.Commands);
        Assert.False(result.Deployment.Success);
        Assert.Equal(refusal, result.Refusal);
    }

    private sealed class ScriptedServer
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

        public string this[string file]
        {
            set => _files[file] = value;
        }

        public string? SecondaryNote { get; init; }

        public bool PrimaryIsSymlink { get; init; }

        public bool AlreadyPresent { get; init; }

        public string? ForcedCommandOutput { get; init; }

        public int Commands { get; private set; }

        public string? WrittenLine { get; private set; }

        public Task<SshKeyRotationDeployResult> DeployAsync() =>
            SshKeyRotator.DeployOnConnectionAsync(RunAsync, Identity(OldKey), NewKey, CancellationToken.None);

        private Task<(int? ExitStatus, string Output, string Error)> RunAsync(string command, CancellationToken ct)
        {
            Commands++;
            if (ForcedCommandOutput is not null)
            {
                return Answer(0, ForcedCommandOutput);
            }

            Match listing = Regex.Match(command, SshAuthorizedKeysService.FileSectionMarker + "_([0-9A-F]+)");
            if (listing.Success)
            {
                return Answer(PrimaryIsSymlink ? 1 : 0, List(listing.Groups[1].Value));
            }

            Match payload = Regex.Match(command, "^key=\\$\\(printf '%s' '([^']+)'");
            WrittenLine = Encoding.UTF8.GetString(Convert.FromBase64String(payload.Groups[1].Value));
            string answer = AlreadyPresent ? SshAuthorizedKeysService.KeyExistsMarker : SshAuthorizedKeysService.KeyAddedMarker;
            return Answer(0, answer + "\n");
        }

        private string List(string nonce)
        {
            if (PrimaryIsSymlink)
            {
                return $"{SshAuthorizedKeysService.SymlinkRefusedMarker}_{nonce}\n";
            }

            string marker = $"{SshAuthorizedKeysService.FileSectionMarker}_{nonce}";
            var output = new StringBuilder($"{marker} 0\n{_files.GetValueOrDefault(Primary)}\n");
            if (SecondaryNote == "SYMLINK")
            {
                output.Append($"{marker} 1 SYMLINK\n");
            }
            else if (SecondaryNote is not null)
            {
                output.Append($"{marker} 1\n{marker} 1 {SecondaryNote}\n\n");
            }
            else if (_files.TryGetValue(Secondary, out string? second))
            {
                output.Append($"{marker} 1\n{second}\n");
            }

            return output.ToString();
        }

        private static Task<(int? ExitStatus, string Output, string Error)> Answer(int exit, string output) =>
            Task.FromResult<(int?, string, string)>((exit, output, string.Empty));
    }
}
