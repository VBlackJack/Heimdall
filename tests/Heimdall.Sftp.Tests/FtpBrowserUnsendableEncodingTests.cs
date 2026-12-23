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

using System.Net;
using System.Text;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A server that does not announce UTF8 leaves the client in ASCII, where every other character is
/// sent as "?". A path holding one must be refused before anything is sent, or it acts on its twin.
/// </summary>
public sealed class FtpBrowserUnsendableEncodingTests
{
    private const string Accented = "\u00E9";
    private const string AccentedFile = "/d/\u00E9.txt";
    private const string TwinFile = "/d/?.txt";
    private const string PlainFile = "/d/a.txt";
    private const string AccentedFolder = "/d/\u00E9";
    private const string TwinFolder = "/d/?";

    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    public enum Operation
    {
        Delete,
        Download,
        Upload,
        CreateFolder,
        RenameFrom,
        RenameTo,
        RemoveCopiedTree,
        Open,
        ChangeDirectory,
    }

    public static TheoryData<Operation, bool> Operations()
    {
        TheoryData<Operation, bool> data = [];
        foreach (Operation operation in Enum.GetValues<Operation>())
        {
            data.Add(operation, false);
            data.Add(operation, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task WithoutUtf8_AnAccentedName_IsRefused_AndNothingIsSent(Operation operation, bool mlsd)
    {
        using ScriptedFtpServer server = Server(
            mlsd, omitUtf8: true, PlainFile, AccentedFile, TwinFile, TwinFolder + "/x.txt", AccentedFolder + "/x.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        using LocalFiles local = new();
        int before = server.Commands.Count;

        RemoteNameRefusedException refusal = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => RunAsync(browser, operation, local).WaitAsync(Backstop));

        Assert.Equal(RemoteNameRefusalReason.NameNotSendable, refusal.Reason);
        bool folder = operation is Operation.CreateFolder or Operation.Open or Operation.ChangeDirectory;
        Assert.Equal(folder ? Accented : Accented + ".txt", refusal.EntryName);
        Assert.Equal(before, server.Commands.Count);
        Assert.True(server.Exists(PlainFile));
        Assert.True(server.Exists(TwinFile));
        Assert.True(server.Exists(TwinFolder + "/x.txt"));
        Assert.False(File.Exists(local.Target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutUtf8_AnAccentedParent_IsTheNameReported(bool mlsd)
    {
        using ScriptedFtpServer server = Server(mlsd, omitUtf8: true, AccentedFolder + "/a.txt", TwinFolder + "/a.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        RemoteNameRefusedException delete = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync(AccentedFolder + "/a.txt").WaitAsync(Backstop));
        RemoteNameRefusedException open = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.ListDirectoryAsync(AccentedFolder + "/sub").WaitAsync(Backstop));

        Assert.Equal(Accented, delete.EntryName);
        Assert.Equal(Accented, open.EntryName);
        Assert.Equal(before, server.Commands.Count);
        Assert.True(server.Exists(TwinFolder + "/a.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutUtf8_PlainFolders_StillOpen(bool mlsd)
    {
        using ScriptedFtpServer server = Server(mlsd, omitUtf8: true, PlainFile);
        using FtpBrowser browser = await ConnectAsync(server);

        Assert.Single(await browser.ListDirectoryAsync("/").WaitAsync(Backstop));
        Assert.Single(await browser.ListDirectoryAsync("/d").WaitAsync(Backstop));
        await browser.ChangeDirectoryAsync("/d").WaitAsync(Backstop);
        Assert.Single(await browser.ListDirectoryAsync(null).WaitAsync(Backstop));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutUtf8_ARealQuestionMarkName_CanStillBeDeleted(bool mlsd)
    {
        using ScriptedFtpServer server = Server(mlsd, omitUtf8: true, TwinFile);
        using FtpBrowser browser = await ConnectAsync(server);

        await browser.DeleteAsync(TwinFile).WaitAsync(Backstop);

        Assert.False(server.Exists(TwinFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutUtf8_ARealNameListedTwice_IsStillRefused(bool mlsd)
    {
        // The two bytes of the accented name are each read as "?".
        using ScriptedFtpServer server = Server(mlsd, omitUtf8: true, "/d/??.txt", AccentedFile);
        using FtpBrowser browser = await ConnectAsync(server);

        RemoteNameRefusedException refusal = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.DeleteAsync("/d/??.txt").WaitAsync(Backstop));

        Assert.Equal(RemoteNameRefusalReason.RepeatedName, refusal.Reason);
        Assert.True(server.Exists("/d/??.txt"));
        Assert.True(server.Exists(AccentedFile));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task WithUtf8_TheSameOperation_ReachesTheAccentedName(Operation operation, bool mlsd)
    {
        List<string> files = [PlainFile, TwinFile, TwinFolder + "/x.txt"];
        if (operation is not (Operation.Upload or Operation.RenameTo or Operation.CreateFolder))
        {
            files.Add(AccentedFile);
            files.Add(AccentedFolder + "/x.txt");
        }

        using ScriptedFtpServer server = Server(mlsd, omitUtf8: false, [.. files]);
        using FtpBrowser browser = await ConnectAsync(server);
        using LocalFiles local = new();

        await RunAsync(browser, operation, local).WaitAsync(Backstop);

        Assert.True(server.Exists(TwinFile));
        Assert.True(server.Exists(TwinFolder + "/x.txt"));
        switch (operation)
        {
            case Operation.Delete:
                Assert.False(server.Exists(AccentedFile));
                break;
            case Operation.Download:
                Assert.True(File.Exists(local.Target));
                Assert.Contains("RETR " + AccentedFile, server.Commands);
                break;
            case Operation.Upload:
                Assert.True(server.Exists(AccentedFile));
                break;
            case Operation.CreateFolder:
                Assert.True(server.Exists(AccentedFolder));
                break;
            case Operation.RenameFrom:
                Assert.False(server.Exists(AccentedFile));
                Assert.True(server.Exists("/d/new.txt"));
                break;
            case Operation.RenameTo:
                Assert.False(server.Exists(PlainFile));
                Assert.True(server.Exists(AccentedFile));
                break;
            case Operation.RemoveCopiedTree:
                Assert.False(server.Exists(PlainFile));
                Assert.False(server.Exists(AccentedFile));
                break;
            case Operation.Open:
                Assert.Contains((mlsd ? "MLSD " : "LIST ") + AccentedFolder, server.Commands);
                break;
            case Operation.ChangeDirectory:
                Assert.Equal(AccentedFolder, browser.CurrentDirectory);
                break;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFolderBelowANameEndingInASpace_StillOpens(bool mlsd, bool omitUtf8)
    {
        using ScriptedFtpServer server = Server(mlsd, omitUtf8, "/d/data /sub/inside.txt", "/d/data/sub/other.txt");
        using FtpBrowser browser = await ConnectAsync(server);

        IReadOnlyList<SftpFileInfo> entries = await browser.ListDirectoryAsync("/d/data /sub").WaitAsync(Backstop);
        await browser.ChangeDirectoryAsync("/d/data /sub").WaitAsync(Backstop);

        Assert.Equal("inside.txt", Assert.Single(entries).Name);
        Assert.Equal("/d/data /sub", browser.CurrentDirectory);
    }

    [Theory]
    [InlineData(false, "/d/data ", "data ")]
    [InlineData(true, "/d/data ", "data ")]
    [InlineData(false, "/d/100%", "100%")]
    [InlineData(true, "/d/100%", "100%")]
    [InlineData(false, "/d/a;b", "a;b")]
    [InlineData(true, "/d/a;b", "a;b")]
    [InlineData(false, "/d/a\\b", "a\\b")]
    [InlineData(true, "/d/a\\b", "a\\b")]
    public async Task AFolderThatWouldNotBeSentAsWritten_IsNotOpened(bool mlsd, string path, string name)
    {
        using ScriptedFtpServer server = Server(mlsd, omitUtf8: false, "/d/data/a.txt", path + "/b.txt");
        using FtpBrowser browser = await ConnectAsync(server);
        int before = server.Commands.Count;

        RemoteNameRefusedException open = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.ListDirectoryAsync(path).WaitAsync(Backstop));
        RemoteNameRefusedException change = await Assert.ThrowsAsync<RemoteNameRefusedException>(
            () => browser.ChangeDirectoryAsync(path).WaitAsync(Backstop));

        Assert.Equal(RemoteNameRefusalReason.NameNotSendable, open.Reason);
        Assert.Equal(name, open.EntryName);
        Assert.Equal(name, change.EntryName);
        Assert.Equal(before, server.Commands.Count);
        Assert.Equal("/", browser.CurrentDirectory);
    }

    [Fact]
    public void SurvivesEncoding_WithNoEncoding_LeavesTheCommandToFail()
        => Assert.True(FtpBrowser.SurvivesEncoding(null, AccentedFile));

    [Fact]
    public void SurvivesEncoding_InAscii_KeepsOnlyAsciiText()
    {
        Assert.True(FtpBrowser.SurvivesEncoding(Encoding.ASCII, TwinFile));
        Assert.False(FtpBrowser.SurvivesEncoding(Encoding.ASCII, AccentedFile));
    }

    [Fact]
    public void SurvivesEncoding_InUtf8_LosesOnlyWhatCannotBeWritten()
    {
        Assert.True(FtpBrowser.SurvivesEncoding(Encoding.UTF8, AccentedFile));
        Assert.True(FtpBrowser.SurvivesEncoding(Encoding.UTF8, "/d/e\u0301.txt"));
        Assert.True(FtpBrowser.SurvivesEncoding(Encoding.UTF8, "/d/\uFFFD.txt"));

        // Built here: an attribute argument could not carry an unpaired surrogate.
        Assert.False(FtpBrowser.SurvivesEncoding(Encoding.UTF8, "/d/" + (char)0xD800 + ".txt"));
    }

    private static Task RunAsync(FtpBrowser browser, Operation operation, LocalFiles local) => operation switch
    {
        Operation.Delete => browser.DeleteAsync(AccentedFile),
        Operation.Download => browser.DownloadFileAsync(AccentedFile, local.Target),
        Operation.Upload => browser.UploadFileAsync(local.Source, AccentedFile),
        Operation.CreateFolder => browser.CreateDirectoryAsync(AccentedFolder),
        Operation.RenameFrom => browser.RenameAsync(AccentedFile, "/d/new.txt"),
        Operation.RenameTo => browser.RenameAsync(PlainFile, AccentedFile),
        Operation.RemoveCopiedTree => browser.DeleteCopiedTreeAsync([PlainFile, AccentedFile], []),
        Operation.Open => browser.ListDirectoryAsync(AccentedFolder),
        Operation.ChangeDirectory => browser.ChangeDirectoryAsync(AccentedFolder),
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    private static ScriptedFtpServer Server(bool mlsd, bool omitUtf8, params string[] files)
    {
        ScriptedFtpServer server = new(new ScriptedFtpOptions { AdvertiseMlsd = mlsd, OmitUtf8 = omitUtf8 });
        foreach (string file in files)
        {
            server.AddFile(file);
        }

        return server;
    }

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }

    /// <summary>A file to upload and a free path to download to, both removed when disposed.</summary>
    private sealed class LocalFiles : IDisposable
    {
        public string Source { get; } = Path.GetTempFileName();

        public string Target => Source + ".download";

        public void Dispose()
        {
            File.Delete(Source);
            File.Delete(Target);
        }
    }
}
