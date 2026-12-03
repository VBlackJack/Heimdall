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

using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Heimdall.Core.Terminal;

namespace Heimdall.Terminal;

/// <summary>
/// Raw TCP terminal session with minimal Telnet IAC negotiation.
/// Implements <see cref="ITerminalSession"/> so it can be rendered in
/// the same WebView2 + xterm.js infrastructure used by SSH pipe mode.
/// </summary>
public sealed class TelnetSession : ITerminalSession
{
    private const byte IAC = 255;
    private const byte WILL = 251;
    private const byte WONT = 252;
    private const byte DO = 253;
    private const byte DONT = 254;
    private const byte SB = 250;
    private const byte SE = 240;
    private const byte NAWS = 31;
    private const byte ECHO = 1;
    private const byte SGA = 3;
    private const byte TTYPE = 24;
    private const byte TTYPE_IS = 0;
    private const byte TTYPE_SEND = 1;

    /// <summary>Terminal type reported to the peer in reply to SB TTYPE SEND (RFC 1091); xterm.js emulates it.</summary>
    internal const string TerminalTypeName = "xterm-256color";

    private const int CleanExitCode = 0;
    private const int AbnormalExitCode = 1;

    /// <summary>
    /// Idle time before the first TCP keepalive probe. Without keepalive a session whose path died
    /// silently (a NAT or firewall dropped its state) stays "connected" until the user types.
    /// </summary>
    internal const int KeepAliveTimeSeconds = 60;

    /// <summary>Delay between two unanswered TCP keepalive probes.</summary>
    internal const int KeepAliveIntervalSeconds = 10;

    /// <summary>
    /// Most bytes kept from one subnegotiation. Nothing reads the payload today; the cap only stops
    /// a peer that never sends IAC SE from growing it for the life of the session.
    /// </summary>
    internal const int MaxSubnegotiationBytes = 1024;

    private enum TelnetParserState
    {
        Data,
        Iac,
        IacVerb,
        IacSb,
        IacSbData,
        IacSbIac
    }

    private readonly string _host;
    private readonly int _port;
    private readonly int _connectTimeoutMs;
    private readonly List<byte> _sbBuffer = new List<byte>();

    private TcpClient? _client;
    private Stream? _stream;
    private Task? _readLoop;
    private Task? _writeLoop;

    /// <summary>
    /// Every byte bound for the peer, in order: user keystrokes, negotiation replies, size reports.
    /// One reader (<see cref="WriteLoop"/>) drains it, so two producers can never interleave inside
    /// one frame and a caller on the UI thread never waits on the socket.
    /// </summary>
    private Channel<byte[]>? _outbound;
    private CancellationTokenSource? _cts;
    private TelnetParserState _parserState;
    private byte _pendingVerb;
    private byte _sbOption;
    private bool _disposed;
    private bool _isRunning;
    private volatile bool _intentionalClose;
    private bool _nawsNegotiated;

    /// <summary>Options already refused, so a repeated request is not answered again (RFC 854).</summary>
    private readonly HashSet<(byte Verb, byte Option)> _refused = new();

    /// <summary>Options this side enabled (answered WILL), so a repeated DO is not acknowledged again.</summary>
    private readonly HashSet<byte> _localEnabled = new();

    /// <summary>Options the peer enabled and we accepted (answered DO), so a repeated WILL is not acknowledged again.</summary>
    private readonly HashSet<byte> _remoteEnabled = new();
    private int _columns;
    private int _rows;

    // The read loop starts inside StartAsync, before any caller can subscribe: the gate keeps
    // the banner for the first subscriber and the latch tells a late one the peer already closed.
    private readonly OutputReplayGate _output = new(nameof(TelnetSession));
    private readonly ExitLatch<int> _exit = new(nameof(TelnetSession));

    public event Action<ReadOnlyMemory<byte>>? DataReceived
    {
        add => _output.AddMemory(value);
        remove => _output.RemoveMemory(value);
    }

    public event Action<int>? ProcessExited
    {
        add => _exit.Add(value);
        remove => _exit.Remove(value);
    }

    public bool IsRunning => !_disposed && _isRunning;
    public int? ProcessId => null;
    public Dictionary<string, string>? EnvironmentVariables { get; set; }

    public TelnetSession(string host, int port, int connectTimeoutMs = 15000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _host = host;
        _port = port > 0 ? port : 23;
        _connectTimeoutMs = connectTimeoutMs;
    }

    /// <summary>
    /// Opens a TCP connection to the remote Telnet host and starts the read loop.
    /// The <paramref name="executable"/> and <paramref name="arguments"/> parameters
    /// are ignored - host and port are provided via the constructor.
    /// </summary>
    public async Task StartAsync(
        string executable, string arguments,
        int columns = 80, int rows = 24,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TelnetSession));
        if (_client is not null) throw new InvalidOperationException("Session already started.");

        cancellationToken.ThrowIfCancellationRequested();

        _columns = columns;
        _rows = rows;
        _intentionalClose = false;
        ResetParser();
        _cts = new CancellationTokenSource();

        _client = new TcpClient();
        try
        {
            using CancellationTokenSource connectTimeout =
                CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, cancellationToken);
            connectTimeout.CancelAfter(TimeSpan.FromMilliseconds(_connectTimeoutMs));
            await _client.ConnectAsync(_host, _port, connectTimeout.Token).ConfigureAwait(false);
            ApplyKeepAlive(_client.Client);
            BeginIo(_client.GetStream());
        }
        catch
        {
            CleanupFailedStart();
            throw;
        }
    }

    /// <summary>
    /// Test seam: runs the session over <paramref name="stream"/> instead of a TCP connection, so a
    /// test controls when a write completes.
    /// </summary>
    internal void StartOnStream(Stream stream, int columns = 80, int rows = 24)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (_disposed) throw new ObjectDisposedException(nameof(TelnetSession));
        if (_stream is not null) throw new InvalidOperationException("Session already started.");

        _columns = columns;
        _rows = rows;
        _intentionalClose = false;
        ResetParser();
        _cts = new CancellationTokenSource();
        BeginIo(stream);
    }

    /// <summary>The connected socket, for the test that reads back the options set on it.</summary>
    internal Socket? ConnectedSocket => _client?.Client;

    private void BeginIo(Stream stream)
    {
        CancellationToken token = _cts!.Token;
        _stream = stream;
        _outbound = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _isRunning = true;
        _writeLoop = Task.Run(() => WriteLoop(stream, _outbound.Reader, token), token);
        _readLoop = Task.Run(() => ReadLoop(token), token);
    }

    /// <summary>
    /// Turns on TCP keepalive so a silently dead path is noticed by the read loop within
    /// <c>KeepAliveTimeSeconds + retries * KeepAliveIntervalSeconds</c> instead of never.
    /// </summary>
    private static void ApplyKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveTimeSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveIntervalSeconds);
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException or ObjectDisposedException)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] Keepalive: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        Enqueue(data);
    }

    /// <summary>
    /// Queues bytes for the write loop. Never blocks: the channel is unbounded and the caller is
    /// often the UI thread. Once the loop has failed or the session is closed the channel is
    /// completed and the bytes are dropped.
    /// </summary>
    private void Enqueue(ReadOnlySpan<byte> data)
    {
        if (_disposed || data.IsEmpty) return;
        _outbound?.Writer.TryWrite(data.ToArray());
    }

    /// <summary>
    /// The only writer to the peer. Ends on cancellation, on channel completion, or on the first
    /// failed write (the read loop reports the dead connection).
    /// </summary>
    private async Task WriteLoop(Stream stream, ChannelReader<byte[]> reader, CancellationToken ct)
    {
        try
        {
            await foreach (byte[] chunk in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await stream.WriteAsync(chunk, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* Expected on session dispose */ }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] Write: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
            _outbound?.Writer.TryComplete();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Encodes <paramref name="text"/> as UTF-8. Prefer the byte overload for
    /// escape sequences and binary payloads.
    /// </remarks>
    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Sends a Telnet NAWS subnegotiation if the remote side accepted NAWS.
    /// Otherwise this is a no-op - raw TCP has no resize signaling.
    /// </summary>
    public void Resize(int columns, int rows)
    {
        _columns = columns;
        _rows = rows;

        if (!_nawsNegotiated || _stream is null || _disposed) return;

        SendNawsSubnegotiation(columns, rows);
    }

    public void Kill()
    {
        if (_disposed) return;
        _intentionalClose = true;
        CloseConnection();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _intentionalClose = true;

        // No subscriber will consume output still waiting for a first one.
        _output.Release();
        _cts?.Cancel();
        CloseConnection();

        try { _stream?.Dispose(); } catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] Dispose stream: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
        try { _client?.Dispose(); } catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] Dispose client: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
        _stream = null;
        _client = null;
        ResetParser();
        _cts?.Dispose();
        _cts = null;
    }

    private void CleanupFailedStart()
    {
        _cts?.Cancel();
        CloseConnection();

        try { _stream?.Dispose(); } catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] CleanupFailedStart stream: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
        try { _client?.Dispose(); } catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] CleanupFailedStart client: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
        _stream = null;
        _client = null;
        _isRunning = false;
        ResetParser();
        _cts?.Dispose();
        _cts = null;
        _readLoop = null;
        _writeLoop = null;
        _outbound = null;
    }

    private void CloseConnection()
    {
        try
        {
            _isRunning = false;
            _outbound?.Writer.TryComplete();
            _stream?.Close();
            _client?.Close();
        }
        catch (Exception ex) { Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] CloseConnection: {ex.GetType().Name} HResult=0x{ex.HResult:X8}"); }
    }

    /// <summary>
    /// Background read loop that receives data from the TCP stream,
    /// strips Telnet IAC sequences, and raises <see cref="DataReceived"/>
    /// for application data.
    /// </summary>
    private async Task ReadLoop(CancellationToken ct)
    {
        byte[] buffer = new byte[4096];
        // A FIN from the peer (bytesRead == 0) is an orderly close, for instance after the user typed
        // "exit": it ends the session cleanly. Only a failed read (reset, abort) is an abnormal end.
        bool readFailed = false;
        try
        {
            while (!ct.IsCancellationRequested && _stream is not null)
            {
                int bytesRead = await _stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (bytesRead <= 0) break;

                ProcessIncoming(buffer.AsSpan(0, bytesRead));
            }
        }
        catch (OperationCanceledException) { /* Expected on session dispose */ }
        catch (Exception ex)
        {
            readFailed = true;
            Heimdall.Core.Logging.FileLogger.Warn($"[TelnetSession] ReadLoop: {ex.GetType().Name} HResult=0x{ex.HResult:X8}");
        }

        _isRunning = false;
        int exitCode = readFailed && !_intentionalClose && !ct.IsCancellationRequested
            ? AbnormalExitCode
            : CleanExitCode;
        _exit.Fire(exitCode);
    }

    /// <summary>
    /// Parses incoming data, handling Telnet IAC commands inline and
    /// forwarding application data via <see cref="DataReceived"/>.
    /// </summary>
    private void ProcessIncoming(ReadOnlySpan<byte> data)
    {
        List<byte> appData = new List<byte>(data.Length);

        for (int i = 0; i < data.Length; i++)
        {
            byte value = data[i];

            switch (_parserState)
            {
                case TelnetParserState.Data:
                    ProcessDataByte(value, appData);
                    break;

                case TelnetParserState.Iac:
                    ProcessIacByte(value, appData);
                    break;

                case TelnetParserState.IacVerb:
                    ProcessIacVerbOption(value);
                    break;

                case TelnetParserState.IacSb:
                    _sbOption = value;
                    _sbBuffer.Clear();
                    _parserState = TelnetParserState.IacSbData;
                    break;

                case TelnetParserState.IacSbData:
                    ProcessSubnegotiationDataByte(value);
                    break;

                case TelnetParserState.IacSbIac:
                    ProcessSubnegotiationIacByte(value);
                    break;
            }
        }

        EmitBufferedData(appData);
    }

    private void ProcessDataByte(byte value, List<byte> appData)
    {
        if (value == IAC)
        {
            EmitBufferedData(appData);
            _parserState = TelnetParserState.Iac;
            return;
        }

        appData.Add(value);
    }

    private void ProcessIacByte(byte value, List<byte> appData)
    {
        switch (value)
        {
            case IAC:
                appData.Add(IAC);
                _parserState = TelnetParserState.Data;
                break;

            case DO:
            case DONT:
            case WILL:
            case WONT:
                _pendingVerb = value;
                _parserState = TelnetParserState.IacVerb;
                break;

            case SB:
                _parserState = TelnetParserState.IacSb;
                break;

            default:
                if (IsTelnetCommand(value))
                {
                    _parserState = TelnetParserState.Data;
                    return;
                }

                appData.Add(value);
                _parserState = TelnetParserState.Data;
                break;
        }
    }

    private void ProcessIacVerbOption(byte option)
    {
        switch (_pendingVerb)
        {
            case DO:
                HandleDo(option);
                break;

            case WILL:
                HandleWill(option);
                break;

            case DONT:
                HandleDont(option);
                break;

            case WONT:
                HandleWont(option);
                break;
        }

        _pendingVerb = 0;
        _parserState = TelnetParserState.Data;
    }

    private void ProcessSubnegotiationDataByte(byte value)
    {
        if (value == IAC)
        {
            _parserState = TelnetParserState.IacSbIac;
            return;
        }

        AppendSubnegotiationByte(value);
    }

    private void AppendSubnegotiationByte(byte value)
    {
        if (_sbBuffer.Count < MaxSubnegotiationBytes)
        {
            _sbBuffer.Add(value);
        }
    }

    private void ProcessSubnegotiationIacByte(byte value)
    {
        if (value == SE)
        {
            CompleteSubnegotiation();
            _parserState = TelnetParserState.Data;
            return;
        }

        if (value == IAC)
        {
            AppendSubnegotiationByte(IAC);
        }

        _parserState = TelnetParserState.IacSbData;
    }

    private static bool IsTelnetCommand(byte value)
    {
        return value is >= SE and <= DONT;
    }

    private void CompleteSubnegotiation()
    {
        // RFC 1091: the terminal type is sent only when the peer asks for it with SB TTYPE SEND.
        if (_sbOption == TTYPE && _localEnabled.Contains(TTYPE) && _sbBuffer.Count > 0 && _sbBuffer[0] == TTYPE_SEND)
        {
            SendTerminalType();
        }

        _sbOption = 0;
        _sbBuffer.Clear();
    }

    private void ResetParser()
    {
        _parserState = TelnetParserState.Data;
        _pendingVerb = 0;
        _sbOption = 0;
        _sbBuffer.Clear();
        _nawsNegotiated = false;
        _refused.Clear();
        _localEnabled.Clear();
        _remoteEnabled.Clear();
    }

    private void EmitBufferedData(List<byte> data)
    {
        if (data.Count == 0) return;

        EmitData(data.ToArray());
        data.Clear();
    }

    private void HandleDo(byte option)
    {
        if (option == NAWS)
        {
            // Accept NAWS - we can report window size. A DO for an option already enabled is not
            // acknowledged again (RFC 854), or two peers can bounce it back and forth forever.
            if (_nawsNegotiated)
            {
                return;
            }

            SendCommand(WILL, NAWS);
            _nawsNegotiated = true;
            SendNawsSubnegotiation(_columns, _rows);
        }
        else if (option is SGA or TTYPE)
        {
            // Suppress-go-ahead and terminal type are harmless to offer. Same rule as NAWS: a DO for
            // an option already enabled is not acknowledged again.
            if (_localEnabled.Add(option))
            {
                SendCommand(WILL, option);
            }
        }
        else
        {
            // Refuse everything else, once.
            RefuseOnce(WONT, option);
        }
    }

    private void HandleDont(byte option)
    {
        // The peer withdrew NAWS: stop sending sizes it asked not to receive, and confirm it.
        if (option == NAWS && _nawsNegotiated)
        {
            _nawsNegotiated = false;
            SendCommand(WONT, NAWS);
        }
        else if (option is SGA or TTYPE && _localEnabled.Remove(option))
        {
            SendCommand(WONT, option);
        }
    }

    private void HandleWill(byte option)
    {
        if (option is ECHO or SGA)
        {
            // The server echoes what the user types and stays in character mode. Refusing ECHO makes
            // telnetd stop echoing (typed text invisible); refusing SGA pushes it to line mode.
            // Heimdall never echoes locally: xterm.js only renders what the server sends back.
            if (_remoteEnabled.Add(option))
            {
                SendCommand(DO, option);
            }

            return;
        }

        // Refuse all other server-side options, once.
        RefuseOnce(DONT, option);
    }

    private void HandleWont(byte option)
    {
        // The peer withdrew an option we accepted: confirm it.
        if (_remoteEnabled.Remove(option))
        {
            SendCommand(DONT, option);
        }
    }

    private void SendTerminalType()
    {
        Enqueue(BuildTerminalTypeFrame(TerminalTypeName));
    }

    /// <summary>IAC SB TTYPE IS &lt;name&gt; IAC SE (RFC 1091).</summary>
    internal static byte[] BuildTerminalTypeFrame(string terminalType)
    {
        byte[] name = Encoding.ASCII.GetBytes(terminalType);
        List<byte> frame = new List<byte>(name.Length + 6) { IAC, SB, TTYPE, TTYPE_IS };
        frame.AddRange(name);
        frame.Add(IAC);
        frame.Add(SE);
        return frame.ToArray();
    }

    private void RefuseOnce(byte verb, byte option)
    {
        if (_refused.Add((verb, option)))
        {
            SendCommand(verb, option);
        }
    }

    private void SendCommand(byte command, byte option)
    {
        Enqueue(stackalloc byte[] { IAC, command, option });
    }

    private void SendNawsSubnegotiation(int columns, int rows)
    {
        Enqueue(BuildNawsFrame(columns, rows));
    }

    /// <summary>
    /// IAC SB NAWS &lt;width-hi&gt; &lt;width-lo&gt; &lt;height-hi&gt; &lt;height-lo&gt; IAC SE, with every
    /// 255 in the size doubled as RFC 1073 requires. Unescaped, a 255-column window sent IAC and
    /// the peer read the rest of the frame as a command.
    /// </summary>
    internal static byte[] BuildNawsFrame(int columns, int rows)
    {
        int width = Math.Clamp(columns, 0, ushort.MaxValue);
        int height = Math.Clamp(rows, 0, ushort.MaxValue);
        List<byte> frame = new List<byte>(13) { IAC, SB, NAWS };
        foreach (byte value in new[] { (byte)(width >> 8), (byte)(width & 0xFF), (byte)(height >> 8), (byte)(height & 0xFF) })
        {
            frame.Add(value);
            if (value == IAC)
            {
                frame.Add(IAC);
            }
        }

        frame.Add(IAC);
        frame.Add(SE);
        return frame.ToArray();
    }

    private void EmitData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        byte[] copy = data.ToArray();
        _output.Deliver(copy);
    }
}
