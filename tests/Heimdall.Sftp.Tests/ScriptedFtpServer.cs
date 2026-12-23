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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Heimdall.Sftp.Tests;

/// <summary>Behaviour switches of a <see cref="ScriptedFtpServer"/>.</summary>
internal sealed record ScriptedFtpOptions
{
    /// <summary>Advertise MLSD in FEAT and answer it (a listing that includes dot-named entries).</summary>
    public bool AdvertiseMlsd { get; init; }

    /// <summary>Leave UTF8 out of FEAT, so the client stays in ASCII.</summary>
    public bool OmitUtf8 { get; init; }

    /// <summary>Whether LIST -a also returns the "." and ".." entries, as many servers do.</summary>
    public bool ListAllReturnsDotEntries { get; init; }

    /// <summary>Folders whose RMD is always refused with 550, whatever they contain.</summary>
    public IReadOnlySet<string> RefusedRmd { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Files whose DELE is always refused with 550.</summary>
    public IReadOnlySet<string> RefusedDele { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The MLSD type fact of a link. The default is a form FluentFTP reports as a link; a
    /// "OS.unix=slink:" value followed by a target is one it drops from the listing.
    /// </summary>
    public string MlsdLinkType { get; init; } = "OS.unix=symlink";

    /// <summary>Whether MLSD also returns the current and parent folder facts, as most servers do.</summary>
    public bool MlsdReturnsCurrentAndParent { get; init; }

    /// <summary>Entries (full paths) that MLSD leaves out while LIST still shows them.</summary>
    public IReadOnlySet<string> HiddenFromMlsd { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// A STOR keeps its file and the session even when the data connection is reset, and is never
    /// answered, as with a cut transfer the server is still ending.
    /// </summary>
    public bool KeepCutUpload { get; init; }

    /// <summary>
    /// With <see cref="KeepCutUpload"/>: the control connection is dropped once the STOR ends, and
    /// every later connection is counted and closed.
    /// </summary>
    public bool DieAfterCutStor { get; init; }

    /// <summary>A STOR stores the file and then answers 552, so the upload fails.</summary>
    public bool RefuseStorCompletion { get; init; }

    /// <summary>How many SIZE commands following a STOR are answered with 500.</summary>
    public int SizeErrorsAfterStor { get; init; }

    /// <summary>Called with each command line right after it is logged and before it is answered.</summary>
    public Action<string>? OnCommand { get; init; }
}

/// <summary>
/// A loopback FTP server with an in-memory tree and a command log. A plain LIST hides the entries whose
/// name starts with a dot, LIST -a shows them, RMD of a non-empty folder answers 550 and MLSD is only
/// offered when asked for. Anything unknown gets 502.
/// </summary>
internal sealed class ScriptedFtpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ScriptedFtpOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _tree = new(StringComparer.Ordinal) { ["/"] = true };
    private readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);
    private readonly List<string> _commands = [];
    private readonly Dictionary<string, string> _contents = new(StringComparer.Ordinal);
    private string? _renameSource;
    private int _pendingSizeErrors;
    private volatile bool _dead;
    private int _refusedConnections;

    public ScriptedFtpServer(ScriptedFtpOptions options)
    {
        _options = options;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    public int Port { get; }

    /// <summary>Connections closed unanswered after the server died.</summary>
    public int RefusedConnections => Volatile.Read(ref _refusedConnections);

    /// <summary>Every command line received, in order, across all connections.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate)
            {
                return [.. _commands];
            }
        }
    }

    public void AddDirectory(string path)
    {
        lock (_gate)
        {
            string current = "/";
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current = current == "/" ? "/" + part : current + "/" + part;
                _tree[current] = true;
            }
        }
    }

    public void AddFile(string path)
    {
        int slash = path.LastIndexOf('/');
        AddDirectory(slash <= 0 ? "/" : path[..slash]);
        lock (_gate)
        {
            _tree[path] = false;
        }
    }

    /// <summary>A file RETR answers with the given text instead of the default one.</summary>
    public void AddFile(string path, string content)
    {
        AddFile(path);
        lock (_gate)
        {
            _contents[path] = content;
        }
    }

    /// <summary>A symbolic link: listed as a link, followed by CWD and listing, removed by DELE.</summary>
    public void AddLink(string path, string target)
    {
        int slash = path.LastIndexOf('/');
        AddDirectory(slash <= 0 ? "/" : path[..slash]);
        lock (_gate)
        {
            _links[path] = target;
        }
    }

    public bool Exists(string path)
    {
        lock (_gate)
        {
            return _tree.ContainsKey(path) || _links.ContainsKey(path);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(ct);
                if (_dead)
                {
                    Interlocked.Increment(ref _refusedConnections);
                    client.Dispose();
                    continue;
                }

                _ = Task.Run(() => ServeAsync(client, ct), ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // The test ended.
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        TcpListener? data = null;
        try
        {
            using (client)
            {
                await using NetworkStream stream = client.GetStream();
                await WriteAsync(stream, "220 scripted ftp ready", ct);
                using StreamReader reader = new(stream, new UTF8Encoding(false), leaveOpen: true);
                string cwd = "/";
                while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct) is { } line)
                {
                    lock (_gate)
                    {
                        _commands.Add(line);
                    }

                    _options.OnCommand?.Invoke(line);

                    string[] parts = line.Split(' ', 2);
                    string command = parts[0].ToUpperInvariant();
                    string argument = parts.Length > 1 ? parts[1] : string.Empty;
                    switch (command)
                    {
                        case "PASV":
                        case "EPSV":
                            data?.Stop();
                            data = new TcpListener(IPAddress.Loopback, 0);
                            data.Start();
                            int dataPort = ((IPEndPoint)data.LocalEndpoint).Port;
                            await WriteAsync(stream, command == "PASV"
                                ? $"227 Entering Passive Mode (127,0,0,1,{dataPort / 256},{dataPort % 256})"
                                : $"229 Entering Extended Passive Mode (|||{dataPort}|)", ct);
                            break;
                        case "LIST":
                        case "MLSD":
                            await ListAsync(stream, command, argument, cwd, data, ct);
                            data = null;
                            break;
                        case "CWD":
                            string target = Resolve(cwd, argument);
                            if (IsDirectory(Follow(target)))
                            {
                                cwd = target;
                                await WriteAsync(stream, "250 ok", ct);
                            }
                            else
                            {
                                await WriteAsync(stream, "550 no such directory", ct);
                            }

                            break;
                        case "RETR":
                            await RetrieveAsync(stream, Follow(Resolve(cwd, argument)), data, ct);
                            data = null;
                            break;
                        case "STOR":
                            await StoreAsync(stream, Resolve(cwd, argument), data, ct);
                            data = null;
                            break;
                        case "QUIT":
                            await WriteAsync(stream, "221 bye", ct);
                            return;
                        default:
                            await WriteAsync(stream, Reply(command, argument, cwd), ct);
                            break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or SocketException)
        {
            // The test ended or the client went away.
        }
        finally
        {
            data?.Stop();
        }
    }

    private async Task StoreAsync(NetworkStream control, string path, TcpListener? data, CancellationToken ct)
    {
        if (data is null)
        {
            await WriteAsync(control, "425 no data connection", ct);
            return;
        }

        await WriteAsync(control, "150 ready", ct);
        using (TcpClient transfer = await data.AcceptTcpClientAsync(ct))
        {
            try
            {
                await transfer.GetStream().CopyToAsync(Stream.Null, ct);
            }
            catch (IOException) when (_options.KeepCutUpload)
            {
                // The client reset the transfer; what arrived is still a file.
            }
        }

        data.Stop();
        AddFile(path);
        lock (_gate)
        {
            _pendingSizeErrors = _options.SizeErrorsAfterStor;
        }

        if (_options.DieAfterCutStor)
        {
            _dead = true;
            throw new IOException("The scripted server drops the session.");
        }

        if (!_options.KeepCutUpload)
        {
            await WriteAsync(control, _options.RefuseStorCompletion ? "552 storage exceeded" : "226 stored", ct);
        }
    }

    private string Reply(string command, string argument, string cwd)
    {
        switch (command)
        {
            case "USER":
                return "331 password required";
            case "PASS":
                return "230 logged in";
            case "SYST":
                return "215 UNIX Type: L8";
            case "FEAT":
                string utf8 = _options.OmitUtf8 ? string.Empty : " UTF8\r\n";
                return _options.AdvertiseMlsd
                    ? "211-Features:\r\n MLST type*;size*;modify*;\r\n MLSD\r\n SIZE\r\n" + utf8 + "211 End"
                    : "211-Features:\r\n SIZE\r\n" + utf8 + "211 End";
            case "PWD":
                return $"257 \"{cwd}\" is current directory.";
            case "OPTS":
            case "TYPE":
            case "NOOP":
                return "200 ok";
            case "SIZE":
                lock (_gate)
                {
                    if (_pendingSizeErrors > 0)
                    {
                        _pendingSizeErrors--;
                        return "500 unknown command";
                    }
                }

                string sized = Resolve(cwd, argument);
                if (!IsFile(sized))
                {
                    return "550 not a file";
                }

                lock (_gate)
                {
                    return "213 " + (_contents.TryGetValue(sized, out string? text) ? Encoding.UTF8.GetByteCount(text) : 3);
                }
            case "MDTM":
                return IsFile(Resolve(cwd, argument)) ? "213 20260101000000" : "550 not a file";
            case "MKD":
                AddDirectory(Resolve(cwd, argument));
                return $"257 \"{Resolve(cwd, argument)}\" created";
            case "DELE":
                return Delete(FollowParent(Resolve(cwd, argument)));
            case "RMD":
                return RemoveDirectory(FollowParent(Resolve(cwd, argument)));
            case "RNFR":
                string source = Resolve(cwd, argument);
                if (!Exists(source))
                {
                    return "550 no such entry";
                }

                _renameSource = source;
                return "350 ready";
            case "RNTO":
                return Rename(Resolve(cwd, argument));
            default:
                return "502 not implemented";
        }
    }

    private string Delete(string path)
    {
        lock (_gate)
        {
            if (!_options.RefusedDele.Contains(path) && _links.Remove(path))
            {
                return "250 deleted";
            }

            if (_options.RefusedDele.Contains(path) || !_tree.TryGetValue(path, out bool isDir) || isDir)
            {
                return "550 cannot delete";
            }

            _tree.Remove(path);
            return "250 deleted";
        }
    }

    private string RemoveDirectory(string path)
    {
        lock (_gate)
        {
            if (_options.RefusedRmd.Contains(path) || !_tree.TryGetValue(path, out bool isDir) || !isDir)
            {
                return "550 cannot remove";
            }

            string prefix = path.TrimEnd('/') + "/";
            if (_tree.Keys.Concat(_links.Keys).Any(key => key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                return "550 directory not empty";
            }

            _tree.Remove(path);
            return "250 removed";
        }
    }

    /// <summary>RNTO as most servers do it: it moves a file or a whole folder, and replaces.</summary>
    private string Rename(string destination)
    {
        lock (_gate)
        {
            if (_renameSource is not { } source)
            {
                return "503 RNFR first";
            }

            _renameSource = null;
            string prefix = source + "/";
            foreach (string key in _tree.Keys.Where(k => k == source || k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                bool isDirectory = _tree[key];
                _tree.Remove(key);
                _tree[destination + key[source.Length..]] = isDirectory;
            }

            return "250 renamed";
        }
    }

    private async Task RetrieveAsync(NetworkStream control, string path, TcpListener? data, CancellationToken ct)
    {
        if (data is null || !IsFile(path))
        {
            data?.Stop();
            await WriteAsync(control, "550 cannot retrieve", ct);
            return;
        }

        await WriteAsync(control, "150 opening data connection", ct);
        using (TcpClient dataClient = await data.AcceptTcpClientAsync(ct))
        {
            await using NetworkStream dataStream = dataClient.GetStream();
            string? content;
            lock (_gate)
            {
                _contents.TryGetValue(path, out content);
            }

            await dataStream.WriteAsync(Encoding.UTF8.GetBytes(content ?? "abc"), ct);
        }

        data.Stop();
        await WriteAsync(control, "226 transfer complete", ct);
    }

    /// <summary>The real location of a path that goes through a link.</summary>
    private string Follow(string path)
    {
        lock (_gate)
        {
            foreach ((string link, string target) in _links)
            {
                if (path == link)
                {
                    return target;
                }

                if (path.StartsWith(link + "/", StringComparison.Ordinal))
                {
                    return target + path[link.Length..];
                }
            }

            return path;
        }
    }

    /// <summary>Follows the links above the last segment only: DELE and RMD act on the entry itself.</summary>
    private string FollowParent(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash <= 0 ? path : Follow(path[..slash]) + path[slash..];
    }

    private async Task ListAsync(NetworkStream control, string command, string argument, string cwd, TcpListener? data, CancellationToken ct)
    {
        if (data is null)
        {
            await WriteAsync(control, "425 use PASV first", ct);
            return;
        }

        // Options come first; what follows is one path, spaces included.
        bool all = false;
        string rest = argument;
        while (rest.StartsWith('-'))
        {
            int space = rest.IndexOf(' ');
            string option = space < 0 ? rest : rest[..space];
            all |= option.Contains('a');
            rest = space < 0 ? string.Empty : rest[(space + 1)..];
        }

        string? pathArgument = rest.Length == 0 ? null : rest;

        string folder = Follow(pathArgument is null ? cwd : Resolve(cwd, pathArgument));
        if (!IsDirectory(folder))
        {
            data.Stop();
            await WriteAsync(control, "550 no such directory", ct);
            return;
        }

        await WriteAsync(control, "150 opening data connection", ct);
        using (TcpClient dataClient = await data.AcceptTcpClientAsync(ct))
        {
            await using NetworkStream dataStream = dataClient.GetStream();
            byte[] payload = Encoding.UTF8.GetBytes(BuildListing(command, folder, all));
            await dataStream.WriteAsync(payload, ct);
        }

        data.Stop();
        await WriteAsync(control, "226 transfer complete", ct);
    }

    private string BuildListing(string command, string folder, bool all)
    {
        StringBuilder text = new();
        bool mlsd = command == "MLSD";
        string prefix = folder.TrimEnd('/') + "/";
        List<KeyValuePair<string, bool>> children;
        List<KeyValuePair<string, string>> links;
        bool IsChild(string key) => key.Length > prefix.Length
            && key.StartsWith(prefix, StringComparison.Ordinal)
            && key.IndexOf('/', prefix.Length) < 0;
        lock (_gate)
        {
            children = [.. _tree.Where(pair => IsChild(pair.Key))];
            links = [.. _links.Where(pair => IsChild(pair.Key))];
        }

        if (!mlsd && all && _options.ListAllReturnsDotEntries)
        {
            text.Append(UnixLine(true, ".")).Append("\r\n").Append(UnixLine(true, "..")).Append("\r\n");
        }

        if (mlsd && _options.MlsdReturnsCurrentAndParent)
        {
            text.Append($"type=cdir;modify=20260101000000; {folder}\r\n")
                .Append("type=pdir;modify=20260101000000; ..\r\n");
        }

        foreach (KeyValuePair<string, bool> child in children)
        {
            string name = child.Key[prefix.Length..];
            if (mlsd ? _options.HiddenFromMlsd.Contains(child.Key) : !all && name.StartsWith('.'))
            {
                continue;
            }

            text.Append(mlsd
                ? string.Create(CultureInfo.InvariantCulture, $"type={(child.Value ? "dir" : "file")};size=3;modify=20260101000000; {name}")
                : UnixLine(child.Value, name)).Append("\r\n");
        }

        foreach ((string path, string target) in links)
        {
            string name = path[prefix.Length..];
            if (mlsd ? _options.HiddenFromMlsd.Contains(path) : !all && name.StartsWith('.'))
            {
                continue;
            }

            text.Append(mlsd
                ? $"type={_options.MlsdLinkType};size=3;modify=20260101000000; {name}"
                : $"lrwxrwxrwx   1 owner group        3 Jan 01  2026 {name} -> {target}").Append("\r\n");
        }

        return text.ToString();
    }

    private static string UnixLine(bool isDirectory, string name)
        => $"{(isDirectory ? "drwxr-xr-x" : "-rw-r--r--")}   1 owner group        3 Jan 01  2026 {name}";

    private bool IsDirectory(string path)
    {
        lock (_gate)
        {
            return _tree.TryGetValue(path, out bool isDir) && isDir;
        }
    }

    private bool IsFile(string path)
    {
        lock (_gate)
        {
            return _tree.TryGetValue(path, out bool isDir) && !isDir;
        }
    }

    private static string Resolve(string cwd, string argument)
    {
        string combined = argument.StartsWith('/') ? argument : cwd.TrimEnd('/') + "/" + argument;
        List<string> stack = [];
        foreach (string part in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
            }
            else if (part != ".")
            {
                stack.Add(part);
            }
        }

        return "/" + string.Join('/', stack);
    }

    private static async Task WriteAsync(NetworkStream stream, string text, CancellationToken ct)
        => await stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"), ct);
}
