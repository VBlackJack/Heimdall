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

using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

public sealed class SshFleetAuthorizedKeysScopeTests
{
    private static string NewKeyLine(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static SshFleetAuthorizedKeysTarget Target(string id)
        => new(id, "Host-" + id, new SshConnectionParams { Host = id + ".example", Username = "ops" });

    private sealed class RejectingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
            => Task.FromResult(HostKeyDecision.Reject);
    }

    private static async Task<IReadOnlyList<SshFleetAuthorizedKeysHostResult>> ScanAsync(
        SshFleetAuthorizedKeysTarget target,
        SshAuthorizedKeysListResult list)
        => await SshFleetAuthorizedKeysService.ScanFleetAsync(
            [target],
            query: null,
            new HostKeyStore(),
            new RejectingVerifier(),
            listRunner: (_, _) => Task.FromResult(list));

    [Fact]
    public async Task ScanFleet_CarriesTheInspectedFilesTheirSourceAndTheKeyCountPerFile()
    {
        var first = SshAuthorizedKeysService.ParseLines(NewKeyLine("a"))[0];
        var second = SshAuthorizedKeysService.ParseLines(NewKeyLine("b"))[0] with { SourceFile = ".ssh/authorized_keys2" };
        var third = SshAuthorizedKeysService.ParseLines(NewKeyLine("c"))[0] with { SourceFile = ".ssh/authorized_keys2" };
        var list = new SshAuthorizedKeysListResult(true, [first, second, third])
        {
            InspectedFiles = [".ssh/authorized_keys", ".ssh/authorized_keys2"],
            FilesSource = AuthorizedKeysFileSource.Effective,
            NotInspected = ["extra/keys"]
        };

        var results = await ScanAsync(Target("s1"), list);

        var host = Assert.Single(results);
        Assert.Equal([".ssh/authorized_keys", ".ssh/authorized_keys2"], host.InspectedFiles);
        Assert.Equal(AuthorizedKeysFileSource.Effective, host.FilesSource);
        Assert.Equal(["extra/keys"], host.NotInspected);
        Assert.Equal(1, host.KeyCountsByFile[".ssh/authorized_keys"]);
        Assert.Equal(2, host.KeyCountsByFile[".ssh/authorized_keys2"]);
        Assert.Equal(3, host.TotalKeyCount);
    }

    [Fact]
    public async Task ScanFleet_AHostThatFailedClaimsNoInspectedFile()
    {
        var failed = new SshAuthorizedKeysListResult(false, [], "down", SshAuthorizedKeysErrorCode.ConnectionFailed);

        var results = await ScanAsync(Target("s1"), failed);

        Assert.False(results[0].Success);
        Assert.Empty(results[0].InspectedFiles);
    }

    [Fact]
    public async Task Reports_NameTheFilesInspectedAndTheFileOfEachKey()
    {
        var entry = SshAuthorizedKeysService.ParseLines(NewKeyLine("a"))[0] with { SourceFile = ".ssh/authorized_keys2" };
        var list = new SshAuthorizedKeysListResult(true, [entry])
        {
            InspectedFiles = [".ssh/authorized_keys", ".ssh/authorized_keys2"],
            FilesSource = AuthorizedKeysFileSource.Effective,
            NotInspected = ["extra/keys"]
        };
        var results = await ScanAsync(Target("s1"), list);

        string csv = SshFleetAuthorizedKeysService.FormatCsvReport(results);
        string[] lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.EndsWith(",File,FilesInspected,FilesSource", lines[0], StringComparison.Ordinal);
        Assert.Contains("~/.ssh/authorized_keys2", lines[1], StringComparison.Ordinal);
        Assert.Contains("~/.ssh/authorized_keys; ~/.ssh/authorized_keys2 (not inspected: ~/extra/keys)", lines[1], StringComparison.Ordinal);
        Assert.EndsWith("Effective\"", lines[1], StringComparison.Ordinal);

        string md = SshFleetAuthorizedKeysService.FormatMarkdownReport(results);
        Assert.Contains("| Server | Endpoint | File | Line |", md, StringComparison.Ordinal);
        Assert.Contains("`~/.ssh/authorized_keys2`", md, StringComparison.Ordinal);
        Assert.Contains("Files inspected per host:", md, StringComparison.Ordinal);
        Assert.Contains("~/.ssh/authorized_keys; ~/.ssh/authorized_keys2", md, StringComparison.Ordinal);
        Assert.Contains("(Effective)", md, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_TheSameLineInTwoFilesRunsTwice_AndTheSameLineInTheSameFileRunsOnce()
    {
        string line = NewKeyLine("shared");
        var inFirst = SshAuthorizedKeysService.ParseLines(line)[0];
        var inSecond = inFirst with { SourceFile = ".ssh/authorized_keys2" };
        var target = Target("s1");
        var files = new List<string>();

        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(target, inFirst), (target, inSecond), (target, inFirst)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (_, entry, _, _) =>
            {
                lock (files)
                {
                    files.Add(entry.SourceFile);
                }

                return Task.FromResult(new SshAuthorizedKeysMutationResult(true));
            });

        Assert.Equal(3, results.Count);
        Assert.Equal(2, files.Count);
        Assert.Contains(".ssh/authorized_keys", files);
        Assert.Contains(".ssh/authorized_keys2", files);
        Assert.All(results, r => Assert.True(r.Mutation.Success));
    }
}
