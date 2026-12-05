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

using System.Text;
using FluentFTP;
using Heimdall.Sftp;

// Live check: deleting a folder that holds hidden entries on an FTP server that has no MLSD.
// Usage: dotnet run -- <host> <port> <user>   (password in HEIMDALL_LIVE_FTP_PASSWORD)

const string PasswordVariable = "HEIMDALL_LIVE_FTP_PASSWORD";
const int StepTimeoutSeconds = 60;

if (args.Length != 3 || !int.TryParse(args[1], out int port))
{
    Console.Error.WriteLine("Usage: dotnet run -- <host> <port> <user>  (password in " + PasswordVariable + ")");
    return 2;
}

string host = args[0];
string user = args[2];
string? password = Environment.GetEnvironmentVariable(PasswordVariable);
if (string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("Set " + PasswordVariable + " first.");
    return 2;
}

int failures = 0;

void Report(string step, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {step}{(detail.Length > 0 ? ": " + detail : string.Empty)}");
    if (!ok)
    {
        failures++;
    }
}

string baseDir = "/hd-live-" + Guid.NewGuid().ToString("N");
string target = baseDir + "/target";
string control = baseDir + "/control";
string sentinel = baseDir + "/sentinel";

using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(StepTimeoutSeconds * 5));
CancellationToken ct = timeout.Token;

AsyncFtpClient raw = new(host, user, password, port);
raw.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
raw.Config.EncryptionMode = FtpEncryptionMode.None;

try
{
    await raw.Connect(ct);

    // (a) prove MLSD is refused
    FtpReply feat = await raw.Execute("FEAT", ct);
    bool featLacksMlsd = !feat.InfoMessages.Contains("MLST", StringComparison.OrdinalIgnoreCase)
        && !feat.InfoMessages.Contains("MLSD", StringComparison.OrdinalIgnoreCase)
        && !raw.HasFeature(FtpCapability.MLST);
    await raw.Execute("PASV", ct);
    FtpReply mlsd = await raw.Execute("MLSD", ct);
    bool mlsdRefused = mlsd.Code.Length > 0 && mlsd.Code[0] == '5';
    Report("a) MLSD is refused", featLacksMlsd && mlsdRefused, $"FEAT lacks MLST/MLSD={featLacksMlsd}, MLSD reply code={mlsd.Code}");
    if (!(featLacksMlsd && mlsdRefused))
    {
        Console.WriteLine("ABORT: this server supports MLSD; the check would prove nothing.");
        return 1;
    }

    // (b) build the tree
    await raw.CreateDirectory(baseDir, ct);
    await Put(target + "/visible.txt");
    await Put(target + "/.hidden");
    await Put(target + "/.dir/.inner");
    await Put(target + "/sub/.x");
    await Put(control + "/visible.txt");
    await Put(sentinel + "/keep.txt");
    Report("b) tree created", await raw.DirectoryExists(target, ct) && await raw.DirectoryExists(control, ct) && await raw.DirectoryExists(sentinel, ct));

    // (c) a plain LIST hides the dot entries (and a full one shows them)
    FtpListItem[] plain = await raw.GetListing(target, FtpListOption.Auto, ct);
    FtpListItem[] full = await raw.GetListing(target, FtpListOption.AllFiles, ct);
    bool plainHides = plain.All(item => item.Name != ".hidden") && plain.Any(item => item.Name == "visible.txt");
    bool fullShows = full.Any(item => item.Name == ".hidden");
    Report("c) plain LIST hides .hidden", plainHides, $"plain={plain.Length} entries, full={full.Length} entries, full shows .hidden={fullShows}");

    // (d) the real browser
    using FtpBrowser browser = new();
    await browser.ConnectAsync(host, port, user, password, passiveMode: true, useSsl: false, ct).WaitAsync(TimeSpan.FromSeconds(StepTimeoutSeconds), ct);
    await browser.DeleteAsync(target, ct).WaitAsync(TimeSpan.FromSeconds(StepTimeoutSeconds), ct);
    Report("d1) FtpBrowser.DeleteAsync(target with hidden entries) returned", true);
    await browser.DeleteAsync(control, ct).WaitAsync(TimeSpan.FromSeconds(StepTimeoutSeconds), ct);
    Report("d2) FtpBrowser.DeleteAsync(visible-only control) returned", true);

    // (e) outcome
    Report("e1) target is gone", !await raw.DirectoryExists(target, ct));
    Report("e2) control is gone", !await raw.DirectoryExists(control, ct));
    Report("e3) sentinel folder and its file are intact", await raw.FileExists(sentinel + "/keep.txt", ct));
    Report("e4) parent folder is intact", await raw.DirectoryExists(baseDir, ct));
}
catch (Exception ex)
{
    Report("unexpected failure", false, ex.GetType().Name);
}
finally
{
    try
    {
        if (raw.IsConnected && await raw.DirectoryExists(baseDir, CancellationToken.None))
        {
            await raw.DeleteDirectory(baseDir, FtpListOption.Recursive | FtpListOption.AllFiles, CancellationToken.None);
        }

        Console.WriteLine("cleanup: test folder removed");
    }
    catch (Exception ex)
    {
        Console.WriteLine("cleanup failed: " + ex.GetType().Name);
    }

    raw.Dispose();
}

Console.WriteLine(failures == 0 ? "RESULT: PASS" : $"RESULT: FAIL ({failures} step(s))");
return failures == 0 ? 0 : 1;

async Task Put(string path)
{
    await raw.UploadBytes(Encoding.ASCII.GetBytes("x"), path, FtpRemoteExists.Overwrite, true, null, ct);
}
