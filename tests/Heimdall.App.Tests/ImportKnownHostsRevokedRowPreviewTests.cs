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

using System.Security.Cryptography;
using System.Text;
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// A row whose key the import would refuse as revoked is not offered as new: the preview classifies it with the
/// import's own revoked check, the dialog shows it as revoked with a reason, it cannot be ticked, and the
/// summary counts it apart from the conflicts.
/// </summary>
public sealed class ImportKnownHostsRevokedRowPreviewTests
{
    private const string Rsa = "ssh-rsa";

    [Fact]
    public async Task Preview_AHashedRowWhoseKeyIsRevoked_IsRevokedNotNew()
    {
        var (importer, store) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(1));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [RawHashed(HashedTokenOf("[server.example]:2222"), 1, 1)],
            []));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(KnownHostsCandidateStatus.Revoked, row.Status);
    }

    [Fact]
    public async Task Preview_APlainRowWhoseKeyIsRevokedOnItsPort_IsRevokedAndTheSameKeyOnAnotherPortIsNew()
    {
        var (importer, store) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(1));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("server.example", 2222, 1, 1), Raw("server.example", 22, 1, 2)],
            []));

        Assert.Equal(KnownHostsCandidateStatus.Revoked, preview.Rows.Single(row => row.Candidate.Port == 2222).Status);
        Assert.Equal(KnownHostsCandidateStatus.New, preview.Rows.Single(row => row.Candidate.Port == 22).Status);
    }

    [Fact]
    public async Task Preview_ARowWithAnUnrevokedKey_StaysNew()
    {
        var (importer, store) = Create();
        store.AddRevokedKey("[server.example]:2222", Fp(9));

        var preview = await importer.BuildPreviewAsync(new KnownHostsParseResult(
            [Raw("server.example", 2222, 1, 1)],
            []));

        Assert.Equal(KnownHostsCandidateStatus.New, Assert.Single(preview.Rows).Status);
    }

    [Fact]
    public async Task Import_ARevokedRow_IsSkippedAsAConflictAndNothingIsStored()
    {
        var config = new InMemoryConfigManager();
        var store = new HostKeyStore();
        var importer = new KnownHostsImporter(config, new HostKeyTrustService(store));
        store.AddRevokedKey("[server.example]:2222", Fp(1));
        var merged = false;
        config.BeforeMergeTrustedHostKeys = () => merged = true;

        var outcome = await importer.ImportSelectedAsync([Candidate("server.example", 2222, 1, 1)]);

        Assert.Equal(0, outcome.Imported);
        Assert.Equal(1, outcome.SkippedConflict);
        Assert.Empty(store.GetAllEntries());
        Assert.False(merged);
    }

    [Fact]
    public async Task Dialog_ARevokedRow_ShowsItsOwnLabelAndReasonAndCannotBeTicked()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [PreviewRow("server.example", 1, KnownHostsCandidateStatus.Revoked)],
            []));

        var item = Assert.Single(viewModel.Items);
        Assert.Equal(localizer["StatusKnownHostRevoked"], item.StatusDisplay);
        Assert.NotEqual(localizer["StatusKnownHostConflict"], item.StatusDisplay);
        Assert.Equal(localizer["NotesKnownHostRevoked"], item.Notes);
        Assert.False(item.IsSelectable);
        Assert.False(item.IsSelected);
        Assert.False(viewModel.HasSelectableItems);
        Assert.False(viewModel.CanConfirm);
    }

    [Fact]
    public async Task Dialog_TheSummary_CountsARevokedRowApartFromTheConflicts()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [
                PreviewRow("fresh.example", 1, KnownHostsCandidateStatus.New),
                PreviewRow("revoked.example", 2, KnownHostsCandidateStatus.Revoked)
            ],
            []));

        Assert.Contains("1 revoked", viewModel.SummaryText, StringComparison.Ordinal);
        Assert.Contains("0 conflicting", viewModel.SummaryText, StringComparison.Ordinal);
        Assert.Contains("1 new", viewModel.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dialog_TheSummary_WithoutARevokedRowKeepsItsUsualWording()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var viewModel = new ImportKnownHostsDialogViewModel(
            new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyStore()),
            localizer);

        await viewModel.InitializeAsync(new KnownHostsImportPreview(
            [PreviewRow("fresh.example", 1, KnownHostsCandidateStatus.New)],
            []));

        Assert.DoesNotContain("revoked", viewModel.SummaryText, StringComparison.Ordinal);
    }

    private static (KnownHostsImporter Importer, HostKeyStore Store) Create()
    {
        var store = new HostKeyStore();
        return (new KnownHostsImporter(new InMemoryConfigManager(), new HostKeyTrustService(store)), store);
    }

    private static byte[] Blob(byte seed) => [seed, seed, (byte)(seed + 1)];

    private static string Fp(byte seed) => HostKeyFormats.ComputeSha256Fingerprint(Blob(seed));

    private static KnownHostsRawEntry Raw(string host, int port, byte seed, int line)
        => new()
        {
            Host = host,
            Port = port,
            KeyType = Rsa,
            Base64Key = Blob(seed),
            SourceLineNumber = line
        };

    private static KnownHostsRawEntry RawHashed(string token, byte seed, int line)
        => new()
        {
            Host = token,
            Port = 22,
            IsHashedHost = true,
            KeyType = Rsa,
            Base64Key = Blob(seed),
            SourceLineNumber = line
        };

    private static KnownHostsImportCandidate Candidate(string host, int port, byte seed, int line)
        => new()
        {
            Host = host,
            Port = port,
            Fingerprint = Fp(seed),
            Algorithm = Rsa,
            PublicKeyBase64 = Convert.ToBase64String(Blob(seed)),
            SourceLineNumber = line
        };

    private static KnownHostsPreviewRow PreviewRow(string host, byte seed, KnownHostsCandidateStatus status)
        => new(Candidate(host, 22, seed, 1), status, null);

    private static string HashedTokenOf(string text)
    {
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }
}
