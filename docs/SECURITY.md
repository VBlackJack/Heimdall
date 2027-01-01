# Security Notes

*Also available in French: [fr/SECURITY.md](fr/SECURITY.md).*

This document records known security considerations, limitations, and deliberate
defense-in-depth decisions in Heimdall.

## Reporting a vulnerability

Report a suspected vulnerability through GitHub private vulnerability
reporting: [open a private report](https://github.com/VBlackJack/Heimdall/security/advisories/new).
The report stays visible to you and the maintainer only. Do not file a public
issue for a security problem.

This project publishes no contact address, and mail is not a supported way to
reach the maintainer. Addresses that appear in commit metadata are an artifact
of how Git records authorship, not an invitation: they are not monitored. The
full policy, including where to raise bugs and questions, is in
[SECURITY.md](../SECURITY.md).

## Threat model scope

Heimdall is a single-user desktop application that stores SSH and RDP
credentials locally using DPAPI plus HMAC-SHA256, and manages outbound
connections. It assumes:

- The local Windows user account is trusted. Malware running as the same user
  can observe the app's memory.
- The local disk is trusted. DPAPI-encrypted secrets are bound to the user
  profile.
- The network is untrusted end to end. TOFU host key pinning is the primary
  defense against MITM.

Out of scope: multi-user shared installations, secure boot chain, and supply
chain attacks on SSH.NET or WebView2. Track dependency exposure with
`dotnet list package --vulnerable`.

## Security overview in Settings

The `Settings > Security > Overview` section lists the security-relevant choices of
the Settings screen, one line each, with their state, and flags the documented
insecure ones: NLA off, TFTP sharing on, session transcripts on, the `Bypass` or
`Unrestricted` PowerShell execution policy, the master password on with no idle
auto-lock, update checks off, and the `known_hosts` import at startup on (it
trusts, without a prompt, keys any other program wrote to that file). Strict
server authentication off is reported but not flagged, because it is the
Windows default, which warns and asks. The card reads the pending values and
tags a line that differs from disk as unsaved, so it describes what Save would
keep, not what is running. The rule is one pure type, `SecurityPosture`, under
test; the card does not decide anything itself. It covers settings only: there
is no global WinRM skip-certificate default (that choice is per session) and no
SSH host key policy to report (an unknown or changed key always asks).

## Known limitations

### Credential lifetime in managed memory

`System.String` is immutable and lives on the GC heap. Plaintext credentials
passed to:

- `IMsTscNonScriptable.put_ClearTextPassword` for RDP,
- `PasswordAuthenticationMethod` and `KeyboardInteractiveAuthenticationMethod`
  for SSH.NET,
- `CredentialAutofill.InjectPassword` through `WM_SETTEXT`,

are briefly held as `string` instances before being passed to native code. We
zero the owning `char[]` buffers where possible and null out field references
after handoff, but the GC may retain copies until the next Gen2 collection.
`SecureString` does not provide stronger guarantees on modern Windows.

Mitigation: lock the workstation when not in use. Attackers with local memory
read primitives can scrape credentials from desktop SSH and RDP clients,
including this one.

### Pageant shared-memory DACL

`PageantClient.SendMessage` creates a named file mapping with **two layers of
hardening**:

1. **Self-only DACL** via `SecurityAttributesScope.CreateSelfOnly` - the
   mapping handle is created with an explicit `SECURITY_ATTRIBUTES` whose SDDL
   is `D:P(A;;FA;;;<currentUserSid>)`. It keeps other accounts out. It does not
   keep out other programs of the same Windows account: Windows checks the SID
   of the caller, not the process, and Pageant itself reads the mapping through
   that right.
2. **Cryptographically random mapping name** - 
   `RandomNumberGenerator.GetHexString(16)` provides 64 bits of entropy in the
   mapping name, defeating opportunistic enumeration by a malicious process
   that knows Heimdall's PID. Against a program of the same account, having to
   learn this name is the only obstacle.

The IPC handshake additionally verifies that the Pageant window is owned by a
process whose name is in the trusted whitelist
(`pageant`, `putty`, `plink`, `pscp`, `psftp`, `kitty`, `winscp`,
`keepassxc-proxy`, `keepassxc`) before sending any agent traffic, mitigating
window-class spoofing.

### Credential logging boundaries

RDP, SSH, SFTP, and credential-handling code paths never log usernames,
domains, password presence, password length, passwords, passphrases, or
credential edit-field contents. On the SSH side, a dedicated static logging guard test
enforces that SSH connection paths never interpolate or log usernames.

**One rule names a connection in the log, for every protocol covered (SSH, SFTP, RDP).** A log
line names a connection by the short id of its profile (`profile=3f9a1b2c`, the first 8 hex digits
of the profile's GUID) and of its SSH gateway (`gateway=...`), and the protocol. It never writes the
profile's display name, which is free text that can name a customer, nor the host or the gateway
host. A connection without a saved profile is written `quick connect`, because a quick-connect id is
built from the typed host. An id that is not a GUID (an imported profile keeps the id its file
carried) is written as `#` and the first 8 hex digits of its SHA-256. One helper writes all of this,
`LogIdentity` in `src/Heimdall.Core/Logging`, and a static guard (`ConnectionIdentityLogGuardTests`)
refuses a log call of the SSH, SFTP and RDP libraries, of the application's SSH, SFTP, RDP, tunnel,
Plink, gateway and host-key files, and of the shared connect path that interpolates a display name,
a remote server, an RD Gateway, a host or a `.Host` member. Accepted exceptions: the loopback bind
address and local port of a tunnel name nothing (P3-9), and file and remote paths go through the
path masker below (P3-10).

**The same rule now covers every `FileLogger` call of `src`, not only the files above.** The checked calls
write no profile display name, a scheduled task's server name, a remote server or endpoint, a host
member, the title of a window, a tab or a pane, or a raw server, session, profile or shared source
id, whether it is interpolated, passed as a bare argument or handed to `string.Format` or a localizer
format, and also through a local variable assigned straight from one of them in the same method. The WinRM, web and Citrix
handlers, the server list (single and bulk connect, execution trust, credential provider), the
session coordinator, the split service, the embedded session manager, the session window service,
the tunnels view model, the shared sessions code (provider, source cache, source watcher, import
report), the task scheduler and its view model, the macro player and service, the RDP autofill (it
keeps the window class and the process name, never a foreign window's title, which can carry a
host), the RDP certificate prompt and the working-area clamp follow it. Besides `Profile` and
`Gateway`, `LogIdentity` writes `Session` (a key minted from a GUID profile id reads as the profile
and its 8 hex digit discriminator, so the lines of one tab can be matched, and a companion SFTP
pane's key reads as its SSH tab followed by `sftp=` and its own token; any other key, such as an
imported id that only looks like a minted one, is never decoded and is written as `session=` and
its short form, which cannot be matched with a `profile=` line; a tool tab is `tool tab`, never a
profile or a quick connect; a blank key is `no session`; where the value is a profile id the line
uses `Profile`), `Scope` (`scope=1a2b3c4d`, for the random scope of a prompt), `Identifier`, `ScheduledTask` (`task=1a2b3c4d`, with the profile
only when the task has one: a task without a profile id is not a quick connect), `Source` (one
short form per shared source, `source=1a2b3c4d`) and `Macro` (`macro=1a2b3c4d`). The short form of an id that is not a GUID is the first 8 hex digits
of its unsalted SHA-256: it hides the text, but someone who can guess the id (a host name, a
customer name) can confirm the guess against the log. No line
writes any more the name of a server tree folder, a macro's name, the name, the
path or the watched folder of a shared source, a published Citrix application or the StoreFront
address, the alias of an imported OpenSSH entry, the key of a trusted host key or certificate
entry or the endpoint of a trusted web certificate. `ConnectionIdentityLogGuardTests` enforces the
names and the raw ids listed in the first paragraph over all of `src`; it does not check the
folder, macro, Citrix and OpenSSH names of this paragraph, which the edits above removed and
review keeps out (named exceptions, each with its reason, are listed in the test; there is none
today). The TFTP server of the file server tool still writes the address of the client that asks for a
file (`EphemeralFileServer.cs`, two lines), because that address is the only thing the line is
for. The same file server writes the URL of a refused HTTP request (with its token masked), and
the file share service writes the shared folder and the local address it is published at
(`FileShareService.cs`): both are addresses of the machine's own sharing, written on purpose. The remote side of a VNC session and the `sudo` error output are no longer
written: the embedded VNC view keeps, for a console line of the page, its level (one of a known few,
otherwise `other`) and the length of its text, and, when the line is one of the bundled noVNC
library's failure lines (it starts with "Failed when connecting" or "Failed while connected"), the
phase (`connecting` or `connected`), whatever the failure. The close code, at most five digits, is
added only when the line is "Connection closed (code: ...)": the library writes it only while
connecting, so a close in the middle of a session logs no code. The server's reason after the code
is never read. For a disconnect detail
(the library rarely sends one: it reports the close code in its console line, above), it keeps the
close code and the clean flag when they are numbers or booleans, and how many members were left
out (a payload that is not a JSON object gives a fixed line with its length); for an error, the
short id of the session and the length; for a refused sign-in, the message key, never the server's
reason or the desktop name. The key can itself differ with the failure (a refusal after a sent
password has its own key), so the log does not hide that a password was sent, only the server's
words. The SFTP view model keeps, for a refused `sudo` script, the operation label, the exit
status, the reason when the code recognised one (an entry or path refusal) and the length of the
output, never the output. Its other lines can still name a remote or local path or file name
(deletion, chmod, upload, the start folder restore, the listing fallback): the log's path masker
replaces only the account segment of a path (a remote `/home/<name>`, `/Users/<name>` or
`~<name>` becomes `~`, the current profile folder becomes `%USERPROFILE%` and the account segment of another local
account's `Users` folder becomes `<user>`), and the folders and file
names after it stay. `LogSinkExceptionTextGuardTests` refuses, inside a log call,
`stderr`, `stdout`, the standard streams of a process, `errorText`-like locals, the `Error`,
`StandardError`, `StandardOutput` and `Result` members of `cmd`, `command`, `result`, `response`
and `process`, `failure.Reason`, and the text of a page message. Its limit: a text built into a
local variable of another name and logged through it is not followed, and is reviewed by hand. Not covered
yet: text that reaches the log through a method
parameter, a result, a logging delegate or an `ILogger` argument, which the guard on names does
not follow (the guard on exception text, below, covers the delegates and `ILogger` calls it
lists); file paths of the Citrix launcher and ICA file, and a host held in a local variable of
another name than the guard lists (`host`, `target`, `address`), which is reviewed by hand, as are
the network tools' own targets.

Log lines of the SSH and SFTP libraries, of the SSH host-key probe and resolver, and of the SSH
agent preflight and SFTP connect paths never write the host, the remote port, the user name, a
key fingerprint or the text of an exception: a failure is logged as fixed text with the exception
type, its codes and the method it was thrown from, inner exceptions included. The legacy credential mapping line names the profile by its short id. The application's own SSH, SFTP, tunnel, Plink and known_hosts files (terminal view, SFTP
browser, key and audit tools, known_hosts import: every file of `src/Heimdall.App` whose name says
so) no longer write exception text either, checked by `SshAppLogExceptionTextGuardTests`, and
name a connection only by the rule above. The files where an exception text could carry a
credential, a token, a path or a host no longer write it either: vault dialogs and Windows Hello,
WinRM credential bootstrap and its janitor, the command credential provider, the server list's
credential lookup, the ephemeral file server, the VNC view and proxy, the Citrix view, the default
credential tool, the SSH host key prompt and persistence, and the toolbox (Notes, the diagram
editor, the hosts file editor, the network map, the scanners, the audits and the other tools),
whose lines no longer name a note, a file, a host or an address either, checked by
`TargetedLogExceptionTextGuardTests`. A static guard over these files checks the
names interpolated into each log line; the only ones it lets through are the local loopback bind
address and port of a tunnel. Values passed through a local variable were reviewed by hand.

Log lines of the RDP library (`src/Heimdall.Rdp`) and of the application's RDP files (handler,
embedded view, certificate trust, profile resolver, keyboard hook) never write the text of an
exception either: a failure is logged with the exception type, its codes and the method it was thrown from (inner
exceptions included), never its text, including the credential broker diagnostic, which records
these instead of the message. A static
guard (`RdpLogExceptionTextGuardTests`) checks every log call of these files for `.Message`, a whole
exception, its `ToString` or inner exception, and the logger overloads that append one. RDP connect,
launch, autofill and certificate lines follow the same rule as SSH: the short profile id, never the
display name, the host, the RD Gateway or the `TERMSRV/<host>` credential target. The embedded view's status line and its failure tooltip no longer show the
exception text either: they show a fixed sentence chosen by the kind of failure
(`RdpFailureDetail`: a control error with its HResult, a timeout, an access refusal, the failed
gateway attestation step, or the type and HResult of anything else).

**What the log keeps of an exception.** The text of an exception is written by whoever threw it (a library, the operating system, a remote server) and can name a host, a path, an account or a value. The file logger therefore never writes it from an exception it is given for a handled failure. `Error`, `Warn` and `Debug` with an exception write, for each exception of the chain (inner exceptions and the members of an `AggregateException` included, at most 5 levels and 10 exceptions, with the number left out), its short type name, its HResult, the codes that name no one (`win32=` native error, `socket=` error name, `http=` error and `status=`, `line=` and `col=` of a JSON error, never its path) and the method it was thrown from (declaring type and method name, no file, no line, no argument). When that method is framework code, the first application method that called it follows. `ErrorDetailed` and `WarnDetailed` add the stack of each exception, rebuilt from its frames (type, method, file name without folder, line), never copied as text. An unobserved task exception, which is not a crash, is written with `ErrorDetailed`. `ExceptionLogText` in `src/Heimdall.Core/Logging` does this and never reads `Message`, `Data`, `Source`, `HelpLink` or a file name. The one exception is `FileLogger.Fatal`, used only by the process-level crash handlers (dispatcher, application domain), the startup failure and the last-resort error box: a crash cannot be diagnosed without the text, so that entry keeps the full `ToString()` of the exception, with the account segment of paths masked below. It can still name a host or a value, so a crash entry is to be read before a log is sent. `LogSinkExceptionTextGuardTests` lists the callers of `Fatal` and refuses, in every file of `src`, a log call that reads an exception's text itself (its message, a whole exception in a string, its `ToString`): the exception is passed to the overload instead. The same rule covers the logging delegates of the application (`logWarn`, `logInfo`, `warn`, `logger` and the like, listed by name in the test), the diagnostic helpers of the session log and the NDJSON log, and every `ILogger` call, where the exception may only be the first argument. No per-file ceiling remains: a count must equal its ceiling, so a new site fails the guard. The guard does not follow text that reaches the logger through a field, a parameter of another method or a result returned by another method; a second test refuses the standard streams of a remote command and the page message text inside a log call. Hosts, display names and values that a call site writes itself are covered by the rules above, not by this one.

Log lines also mask the account segment of paths, because a home directory names its owner. Every line passes through one masker in the file logger: the current profile becomes `%USERPROFILE%\...`, the account segment of another `X:\Users\name` (drive, administrative share or UNC form) becomes `<user>`, a path segment equal to the current user name becomes `%USERNAME%`, and a remote `/home/name`, `/Users/name` or `~name` becomes `~`. The rest of the path is kept, and the stack traces and the text of a crash entry are masked the same way. The masker never drops or fails a line. Residuals: URLs such as `sftp://host/home/bob`, custom roots such as `/u01/jdoe`, a OneDrive root outside the profile that carries no user name, and `/root` (not a personal name) are not masked; the operations journal is not covered.

`CredentialAutofill.cs` is the canonical RDP example. Since `1d7c78c`, broker
enumeration diagnostics are emitted as one Debug entry per autofill attempt,
with an Info-level final outcome and Warning-level logging only when
enumeration itself throws. Those diagnostics may include OS window titles,
handles, PIDs, process names, and rejection reasons, but never edit-field
contents. Window titles may contain host-identifying data; for example,
`Enter credentials for server01.corp.local` is supplied by the OS or remote
client and is outside this layer's credential-field policy.

### TunnelManager port allocation race

`TunnelManager.GetEphemeralPort` and `TunnelManager.AllocatePort` bind an OS
ephemeral port, read its number, release it, then return it. Between release
and the actual tunnel bind, another process can claim the same port. Three
mitigations are in place:

1. A double-check in `OpenTunnelAsync` and `OpenChainedTunnelAsync`
   re-validates `IsPortTracked(localPort)` under `_registryLock` and disposes
   the session on collision.
2. `StartForwardedPortWithRetry` wraps the actual `ForwardedPortLocal.Start()`
   and `ForwardedPortDynamic.Start()` calls with a bounded retry (3 attempts,
   50 ms spacing) on `SocketException(AddressAlreadyInUse)` only. Unrelated
   socket errors and non-socket exceptions propagate immediately with no
   retry. This closes the common case where another local process held the
   port transiently.
3. Chained-tunnel intermediate local ports receive the same retry treatment.
   `ForwardedPortRemote.Start()` does not (server-side bind, different race
   surface).

Callers may still observe `SshFailureCode.PortInUse` when the port is
genuinely occupied; retry is safe at any layer.

### Local tunnel endpoints are not authenticated

Every local endpoint a tunnel opens - the local forward, the SOCKS proxy of a
profile with `SocksProxyPort`, and the intermediate forwards of a gateway chain
- listens on a loopback address only (`LoopbackBinding` refuses anything outside
`127.0.0.1`-`127.0.0.254`; a session forward or a profile `LocalForward` may also bind
`::1`, the IPv6 loopback, and nothing else outside that range), and none of them asks who
is connecting. This is the
model of `ssh -L` and `ssh -D`: any process running on the same machine can
connect to these ports for as long as the tunnel is open, and reach what the
gateway reaches with the operator's authenticated session.

On a single-user workstation that is the expected trade-off. On a machine
shared by several users at once, such as a Remote Desktop Session Host used as
a jump box, the other users' processes share the loopback interface. On such a
host, prefer a plain forward to the one destination over a SOCKS proxy, and
close tunnels when the session that needed them ends.

A remote forward (`-R`) is the reverse case: Heimdall asks the server for a
listener on a loopback address and the forward ends on a loopback port of this
machine, but the server decides where it listens. A server with `GatewayPorts yes`
may still bind the port on all interfaces, and Heimdall cannot enforce otherwise;
keep `GatewayPorts` at `no` on servers you use for remote forwards. The new-tunnel
dialog, the hot port forward dialog and the server dialog show a hint to that effect when
a remote forward is being set up.

A tunnel does not outlive what it serves. One whose connection to the gateway
is lost, on any hop, is closed and its port released (`TunnelManager` checks
every 15 seconds and on any SSH client error). A Plink tunnel process is placed
in a Windows job object marked kill-on-close (`PlinkProcessJob`), so it ends
with Heimdall's process however that ends, and a crash no longer leaves an
authenticated forward on loopback with no owner. When the job cannot be set up,
plink runs as before and the reason is logged.

A Plink tunnel keeps the loopback-only promise whatever the user's PuTTY
settings say. The forward is always written with its bind address
(`-L 127.0.0.1:<port>:<host>:<port>`, or the `127.0.0.x` alias of the tunnel),
`-a` and `-x` forbid agent and X11 forwarding, and plink loads a temporary clean
saved session (`-load`) that copies nothing from "Default Settings" and writes
only safe values (`LocalPortAcceptAll`, `AgentFwd`, `X11Forward`,
`PortForwardings`, `ProxyMethod`, `RemoteCommand`, `LogType`, `AuthGSSAPIKEX`
and the other settings that could expose or redirect the tunnel).
`AuthGSSAPIKEX` is forced to 0 because a GSSAPI key exchange sends no host key,
so it would bypass the host key pin (GSSAPI user authentication is left as it
is). If that session cannot be
written to `HKCU\Software\SimonTatham\PuTTY\Sessions`, the tunnel is refused
and plink is not started. The ownership check is exact: a listener on `0.0.0.0`
is never taken for the loopback endpoint, and the tunnel is refused as not
attested. The interactive Plink terminal loads the same clean session, plus the
initial terminal size: nothing from "Default Settings" reaches it either. The
profile's agent forwarding, compression and X11 flags still apply through
`-A`, `-C` and `-X`. If that session cannot be written, the terminal still
starts, without `-load`, at the default size and then reads "Default Settings" as before. Anything else set in PuTTY's "Default Settings" (proxy, key file, user name, keepalives, algorithm preferences, X11 forwarding) no longer applies to this terminal; set it on the profile. Keep-alives follow the SSH keep-alive interval of Heimdall's settings.

The interactive Plink launch passes `-no-antispoof`. The reason was not
recorded when the flag was added (first release); the reconstructed one is that
in pipe mode plink has no console on which to show its "Access granted. Press
Return to begin session." banner and wait for Return, so the session would stall
there. The residual risk is that a server can print a line imitating a local
prompt; the password never goes through that channel, it is handed over with
`-pwfile`.

### SSH host-key trust model

Host-key trust decisions are resolved **before** the real `Connect()` via a
pre-authentication probe (`SshConnectionFactory.ProbeHostKeyAsync` with
`NoneAuthenticationMethod`). The real connection then uses a strict, synchronous
`PinnedFingerprintVerifier` that only accepts the pre-resolved fingerprint, or a
key that a trusted `@cert-authority` vouches for on that host. It applies the
certificate rules again (`HostCertificateRules`): a certificate that is revoked
or not valid is refused even when its key is pinned. SSH.NET's `HostKeyReceived`
callback performs no async work, no UI dispatch, and no
`IHostKeyVerifier.VerifyAsync` call from inside it - this invariant has a
dedicated regression test
(`IHostKeyVerifierIntegrationTests.AttachHostKeyVerification_RejectsInteractiveVerifierSynchronously`).

Production runtime paths require `HostKeyStore` and `IHostKeyVerifier` at the
type level for SSH, SFTP, tunnel, sudo, and remote-edit entry points.
`RejectingHostKeyVerifier.Instance` is the safe fail-closed verifier for
tests or non-interactive contexts; `AutoAcceptHostKeyVerifier.Instance` is
reserved for explicit test flows that need first-use acceptance.
`ToolGatewayConnector` refuses to route tool traffic through a gateway that has
no pinned fingerprint yet, unless a trusted `@cert-authority` rule covers it:
such a gateway is accepted only if it presents a valid certificate of that
authority that names it. Otherwise the user must complete a normal interactive
SSH session first so the host key is captured into `HostKeyStore` via the
confirmed-trust path. The refusal says whether the key is not trusted, revoked,
or its certificate is invalid. The route test of the gateway dialog follows the
same rule.

Trust entries carry metadata (`FirstSeen`, `LastSeen`, `Algorithm`, `Source`,
`PublicKeyBase64`) via `HostKeyEntry`. A single host may pin multiple host-key
algorithms concurrently, and Settings allows revoking a specific algorithm entry
without clearing the others. A known host that presents a key of a type with no
stored entry (the presented key is not revoked and every stored entry has a recognized type)
is a "new key type", not a changed key: the prompt reads like a first use and
names the known types, Reject is the default button, and Accept adds the key as
an additional entry for that type without replacing the primary or forgetting
the other types (`TrustNewAlgorithm`, which classifies again under the current
store state and refuses when the type is already held). A different key of a
type the host already holds is still "host key changed" and still forgets the
host's other key types. A consumer that cannot prompt (background reconnect)
treats a new key type as not trusted. Removing the last plain trusted key of a
host and port also clears the `HostKeyFingerprint` of every gateway with that
host and port, so the next start does not seed it back; saving a gateway edit
keeps the persisted fingerprint (the field is display-only). Known residual: a
`known_hosts` startup sync can import the removed key again if it is still in
that file. Persistence is additive: `trustedHostKeysV2` in
`settings.json` holds the enriched entries; the legacy `trustedHostKeys` string
dictionary (fingerprints only) is also rewritten on every upsert, and the entry
is removed from it on every removal, so that a downgrade still finds the primary
pins.

Host names are compared in a canonical form when a host key is looked up, never
rewritten in the stored data. `WEB01.corp`, `web01.corp` and `web01.corp.` are
one host (ASCII letters are lowercased and one trailing dot is dropped), and so
are the spellings of one IPv6 address (`::1` and `0:0:0:0:0:0:0:1`, with or
without brackets, an IPv4-mapped address folding to its dotted form); a zone id
is kept as written, and an IPv4 spelling that is not a strict dotted quad (leading
zeros, octal, hexadecimal, short forms) is an opaque name, never an address.
Before this, a profile spelled `WEB01.corp` against an imported `known_hosts`
line for `web01.corp` was a first use that Accept would pin, which defeated the
import. A hashed `known_hosts` line is matched against every spelling of the
host (OpenSSH hashes the lowercased name). A revocation wins under any spelling:
the rule and the connection are compared as written, under each spelling and in
canonical form, and the evaluations are OR-ed so a negation pattern can never
lift one. Stored entries are not rewritten or moved: a trusted key found under
another spelling is refreshed where it is stored, and a new host is stored under
the spelling presented. When two spellings of one host hold different keys of
the same type (or a legacy pin of unknown type), the host is a changed key:
`Verify`, the Plink and native OpenSSH decision, the gateway tool connector and
the SFTP shortcut that skips the probe all refuse to proceed on either key,
`FindSpellingConflict` reports the disagreeing key, and accepting a key forgets
every other pin of the host under every spelling. `@cert-authority` patterns
are still matched as written (a CA widens trust, so it is not widened further).
Known residual: the `known_hosts` export finds fully managed host lines by their
stored spelling.

The `known_hosts` import treats one host as one host whatever its spelling. The
preview and the import share one classifier. Two different keys of the same
type for a host (`localhost` and `LOCALHOST.`, with or without brackets) are
both a conflict and nothing is written; a key of another type becomes an
additional pin and never a second primary; a key that differs from a key stored
under another spelling (primary, additional pin, orphan pin or legacy settings
pin of unknown type) is a conflict that names the stored spelling; a revoked key
is never written. A host is added only when nothing is stored for it under any
spelling (`TryImportNew`): the import never goes through the changed-key path,
so it cannot wipe the pins of a host, and a settings row that the store
refuses is withdrawn. A hashed entry is hashed against every plain host of the
file and of the store the way OpenSSH hashes it: another key is a conflict, the
same key is merged into the plain line; the comparison is bounded (4 million
hashes) and past it the hashed rows are conflicts and a warning says so. The
startup sync and the Settings import apply the same rules. Known residuals:
two hashed entries of one host with different keys cannot be told apart at
import; the settings and the store are not written atomically, so a concurrent
trust of the same host under another spelling makes the import refuse that host
(it fails loud, never silently); a crash between the settings merge and its
withdrawal leaves a loud conflict. The Replace choice of the conflict dialog is
an explicit decision and still replaces the key under every spelling.
A key that only a pin under a hashed token with no main key holds (an
unattached hashed pin, left behind when the hashed primary was removed) is not
"already trusted": such a pin never trusts a key on a connection, so the import
must not count it either. The preview shows the key as a refused conflict with a
note to confirm it on the first connection, nothing is written for it, and the
startup sync and the Settings import count it separately (no Keep or Replace
row). A hashed line whose own token holds the pin is refused the same way. No
import path trusts such a key without a connection. A line re-hashed with a new
salt (`ssh-keygen -H`) cannot be correlated with the old token, so it imports as
a new host.

OpenSSH v01 host certificates are parsed (`OpenSshCertificateParser`) and
cryptographically verified (`OpenSshCertificateVerifier`) against
`@cert-authority` and `@revoked` policy entries persisted in `settings.json`
(`trustedCertAuthorities` / `revokedHostKeys`). A CA is trusted only with
explicit consent: it vouches for every host its patterns match and wins over
pinned keys, so a `@cert-authority` line is never loaded silently. It enters
through the known_hosts import dialog, where each rule has its own row (CA rows
are unticked by default with a warning, a stronger one for patterns such as `*`,
and a CA revoked in the same file or in your stored revocation list cannot be ticked), or through a confirmed
add in `Settings > SSH & SFTP > Trusted host keys`. `@revoked` lines can only
narrow trust, so they are applied from `~/.ssh/known_hosts` at every startup and
by the "Import known_hosts" button and the opt-in startup sync, which also count
the CA rules they left out. Verification checks the CA
signature, exact case-insensitive principal matching per OpenSSH
`PROTOCOL.certkeys`, validity window, ECDSA curve and `mpint` encodings, and
rejects unsupported `CriticalOptions`. A valid certificate signed by a trusted
`@cert-authority` is auto-trusted without a TOFU prompt; conversely, an
invalid, expired, or tampered certificate signed by a trusted `@cert-authority`
is hard-rejected with `SshFailureCode.HostCertificateInvalid` and no TOFU
fallback or auto-reconnect. These rules apply to every live connection, so
connecting by IP address to a host whose certificate lists only its name is
rejected too. A certificate that is otherwise valid but names no single host,
because it lists a matching pattern (`*.example.com`) or no principal at all, is
neither auto-trusted nor rejected: the stored key or the TOFU prompt decides, as
for a certificate signed by an unknown CA. `@revoked` entries are enforced fail-closed across
the presented certificate, its signing CA, its subject key fingerprint, hashed
`known_hosts` tokens, and Plink host-key decisions (`SshFailureCode.HostKeyRevoked`,
suppressing prompts and auto-reconnect). A hashed `known_hosts` row hides its port,
so the import refuses it when a `@revoked` rule holding the same key names that host on the same port (or its bare port-22 form), or names a wildcard host or port.

Companion SFTP panes reuse the sibling SSH session's verified host-key trust
(including CA-trusted `HostKeyBlob` pinning) via `PreResolvedHostKeyVerifier`
instead of running a redundant network probe, while still enforcing `@revoked`
checks.

SSH transport cryptography can be hardened globally or per profile via
`SshCryptoPolicy` (`Standard`, `StrictModern` stripping weak SHA-1/CBC/3DES/RC4/Blowfish/DSS/`ssh-rsa`
algorithms, or `LegacyCompatible`). Optional remote-to-local OSC 52 clipboard
writes in the embedded terminal are disabled by default (`TerminalAllowOsc52Clipboard`),
strictly refuse clipboard read queries (`?`), and cap decoded payloads at 128 KiB.
Turning the option off applies to sessions already open; a write is refused while the
workspace is locked, and at most one is made per second. What the terminal page reports
(directory, prompt marks, clipboard) is treated as remote input: a directory is validated
before use, and an unreadable one clears the known directory.

When importing OpenSSH configuration files, `OpenSshConfigParser.ParseFile`
expands recursive `Include` directives (with globbing) under strict security
bounds: hard caps on recursion depth, included file count, and file size; cycle
detection; rejection of `Match`-scoped includes, path traversal outside allowed
roots, ancestor symlinks/reparse points, and UNC paths (both `\\server\share`
and `//server/share`). An `Include` inside a specific `Host` block, or deeper
than 4 levels, is not followed and is reported in the import preview; one inside
a `Match` block is dropped with that block, which the preview reports as
ignored. A refused `Include` and one that matches no file are reported too.

The import resolves settings with OpenSSH's first-match rule: for each keyword the
first value obtained across the matching `Host` blocks in file order wins, a
`Host *` block counting at its position, and the lines before the first `Host`
apply to every host. When the first jump host of a route has its own `ProxyJump`
or `ProxyCommand`, it is imported flat with a warning in the preview, so a missing
parent gateway is never silent. A host whose jump host was not understood or
cannot be applied (a `ProxyCommand`, a cycle, a pattern block, a later `Host`
line) is listed unticked with a warning that names it, because importing it as is
would connect directly, or through another jump host; a jump host set in a `Match`
block is only reported. Ticking everything ticks these hosts too. The parser also
bounds the number of hosts (10,000), of jump hosts per route (32) and of
`LocalForward` lines per host (256), and the length of values, and the preview
says which limit was reached.

On a changed key the prompt defaults to and focuses **Reject**: the Enter
reflex trained by the first-use prompt, where Enter accepts, must not connect
to a host whose key no longer matches the stored one. Accepting the new key or
trusting it for one session takes an explicit click. The FTPS certificate
prompt is a first-use prompt only: a changed FTPS certificate is refused
without a prompt, and trusting a replacement means removing the stored
certificate first, under `Settings > Security > FTPS certificates`. A certificate
trusted for one session is held in memory and is not listed there: restarting
Heimdall drops it. Replacing a key never carries the previous
public key blob over: the entry holds the new fingerprint with the caller's
blob or none, so the known_hosts export can never write back a key the user
just decided against. Accepting a changed key stores the new key under the
plain `host:port` entry and removes every other algorithm pin of that host and
port and every hashed twin of it, so a pin of another key type cannot keep
vouching for the key just replaced; those other key types are asked again, with
the host key changed dialog, the next time the server offers them.

The reachability probe of a web console (`HttpHealthProbe`) does not check the
console's certificate. It asks for the console's root page, never the
configured path, sends no credentials, no cookies and no body, follows no
redirect and bypasses the system proxy; it reads the status line and headers
only and closes the connection rather than drain a body. A forged server can therefore lie about the dot's colour and
nothing else. Trust in a console's certificate is decided in its web tab, by
the pin the user accepts there.

`~/.ssh/known_hosts` import and export are explicit user actions surfaced in
`Settings > SSH & SFTP > Trusted host keys`. Import preserves conflicting
existing entries unless the user explicitly opts into replacement in a
dedicated modal; conflicts are detected through the trust service, which also
matches hashed entries, so a plain line cannot silently shadow a host already
trusted through a hashed one. A hashed token can only match the identical
token: its plain host is unknown, so it is never hashed under the stored
salts. Export writes UTF-8 without a byte order mark, which OpenSSH does not
strip. It keeps verbatim `@cert-authority` and `@revoked` lines, hashed entries,
lines of hosts Heimdall does not know, and any multi-host line whose aliases are
not all managed. The lines of a host Heimdall manages are replaced, whoever
wrote them, by one line per approved key type; the line of a revoked key is
removed. A line stays when Heimdall has no key to write in its place (no stored
public key) and its key is not revoked. A second key of the same type for one
host cannot be written and is counted in the export status.

Embedded SSH terminals support keyboard-interactive authentication, including a private
key followed by a verification code. After host-key verification, recognized password
questions can receive the saved password once. A question that names a one-time code
(one-time, OTP, verification code, token, passcode, and their French, German and Spanish
forms) never receives it, even when its wording also contains "password", as pam_oath's
"One-time password (OATH)" does. Once the server has accepted the `password` method as a
partial success, the saved password is spent for the rest of the attempt, so the second
factor that follows cannot receive it either. An outright refusal of the `password` method
does not spend it: a server with password authentication off still asks for the password
through keyboard-interactive, and gets it.

Other questions open a masked dialog showing the destination and account, even when the
server asks only one question. The server's text is quoted and attributed to the named
server, with a statement that Heimdall never asks for its master password there. Before it
is shown, `ServerPromptText.Sanitize` turns control characters and line or paragraph
separators into one space, drops format characters (bidi overrides, zero-width characters,
byte order marks) and lone surrogates, collapses whitespace and caps the text at 256
characters, so a server cannot open a paragraph of its own or reorder what is read in order
to pose as Heimdall. Responses are used for the current attempt and are not saved to the
profile or vault. Cancelling the dialog aborts authentication and is reported as a
cancellation, with no Plink retry; cancelling the connection closes the dialog.

Reaching the host keeps the normal 15-second connect timeout, which bounds the TCP connect,
the banner and the key exchange. The two-minute bound that leaves time for input applies
only to the authentication waits, from the moment the server's host key has been received.

A rejected interactive answer ends the attempt without an automatic Plink retry. This
avoids submitting another authentication attempt after a refused code. An authentication
refusal does not prove whether the key, password, code or server policy caused it.

This interactive entry applies to the SSH.NET embedded terminal path. SFTP, SSH gateway
creation and diagnostic probes retain their existing non-interactive behavior. Callers
without an interactive responder still answer a first single-question round with the
stored password unless it names a one-time code, and leave unanswered a one-time-code
question and any question asked after the password was used; the refusal that follows is reported as the unanswered
question, not as a rejected password. They therefore must not be treated as supporting
verification-code entry. Agent-forwarding sessions
that use Plink remain a separate authentication path.

An earlier Plink test returned "No supported authentication methods available". That
result is specific to the tested setup, not a general incompatibility with MFA. The
local test environment was found with PAM disabled on 2026-09-09; keyboard-interactive
and its authentication backend must both be enabled for a meaningful MFA test.

The key generator writes both files as UTF-8 without a byte order mark with LF
line endings, and creates the private key through the same restrictive-ACL
writer as the Plink password file, so Win32-OpenSSH does not refuse it as
"permissions too open". The managed VcXsrv keeps host access control on: the
only client Heimdall points at the display is the local one, and `-ac` would
let any host that can reach TCP 6000 read the forwarded windows and the
clipboard.

Plink fallback paths are also fail-closed. `PlinkHostKeyDecider` accepts a
stored fingerprint immediately, otherwise asks an injectable
`IPlinkHostKeyProbe` for the presented key and runs the normal verifier
before launching plink with `-hostkey`. If neither path can resolve a
Heimdall-trusted fingerprint, the operation returns
`SshFailureCode.HostKeyUnavailable` and refuses to fall back to PuTTY/Plink's
own cache. The probe runs plink with a manual host key no server can present, so the connection ends at the key check. plink has no option to turn GSSAPI off, and a GSSAPI key exchange sends no host key, so that manual key would not be checked and, on a domain-joined machine talking to a server that enables it, plink could authenticate with Kerberos during the probe. The probe therefore loads a dedicated clean saved session with `-load` (`PlinkCleanSession.ProbeValues`): the tunnel's safe values (which include `AuthGSSAPIKEX=0`) plus `AuthGSSAPI=0`, and nothing from the user's PuTTY "Default Settings". The session is removed after the run, and the probe does not start when it cannot be created. The parser still refuses a transcript that shows a GSSAPI key exchange.

Reusable tunnel identity includes the remote target, forwarding mode, and a
versioned SHA-256 gateway chain key over length-prefixed IDs, endpoints,
accounts, key paths, encrypted credentials, legacy credential mapping and agent
preference. Connection-affecting configuration edits prevent new acquisitions of
the old tunnel. A display-name-only edit preserves sharing. Existing consumers
keep their authenticated transport until they close it; editing a gateway does
not revoke those sessions. Two tenants exposing `10.0.0.5:3389` through different
bastions do not share a local tunnel.

Network tools resolve the full parent chain from current settings. Every hop
requires an existing trusted fingerprint and pins the authenticating connection.
The final client owns the parent route, including intermediate listeners and key
resources, and releases it on disposal or a failed handshake. Connection work
runs off the UI dispatcher and observes cancellation through the SSH handshake.
Chained tunnels apply the configured SSH keepalive interval at each hop.

Mid-session host-key failures are surfaced as typed security events, not
generic disconnect strings. `SshSessionFailureDispatcher` maps
`HostKeyRejectedException` to `SshSessionSecurityEvent`; the SSH UI blocks
auto-reconnect on host-key mismatch, and SFTP displays a security banner.
`RemoteFileEditor` separately raises `HostKeyRotatedDuringUpload` when a
sudo edit session observes a different host key during auto-upload.

Every verification takes the host and the port, so trust decisions stay scoped
to the correct endpoint; the old byte-array overload `HostKeyStore.Verify(byte[])`
no longer exists.

### RDP server certificate trust

Certificate revocation is acknowledged only after its settings write succeeds. A failed write
leaves the approval and its settings row visible, with an error and the option to retry. Trust
writes are serialized by the application so a delayed snapshot cannot restore a removed entry.
Folder creation and the scheduled task list write only their own field through the same merge,
so neither can write back a copy of the settings read before a revocation landed. An approval
still being written when Heimdall exits is awaited for up to five seconds, before the settings
writer is disposed; a write that overruns is logged and abandoned like the other exit steps.

External RDP launch fails if the temporary `.rdp` file cannot be created with its restricted ACL.
Credential Manager ownership checks and writes/deletes share a process-wide gate, and stale
cleanup rechecks ownership after enumeration. This coordinates Heimdall's own operations;
Windows does not provide conditional credential deletion against changes by unrelated processes.
When a launch of this same process to the same host is still within its live window and staged
the entry for another account, or for an account the entry does not name readably, a second
external launch is refused with a message instead of leaving that entry in place: mstsc would
have read it and signed in as the first account. The same applies to the same account (compared
without case) with another password: the entry names the host without its port, so two machines
behind one address share it, and the second would have received the password of the first. Windows
does not let an application read that password back, so Heimdall keeps in memory a keyed hash of
what it staged, with a key made at each start, until the entry is gone. The hash is never logged or
stored. A second launch with the same account and the same password keeps the entry and proceeds,
as before.

A launch that stages no password is never refused, but it must not meet that entry either: mstsc.exe
looks an entry up by the host alone when it connects, not when it starts, and signs in with the
account it finds, whatever account the `.rdp` file names. With NLA on, Heimdall therefore looks at
the first entry the client would find (`CredentialManagerHelper.FindEntryForRdpClient`) and writes
`prompt for credentials:i:1` in the file when that entry is one of its own, or when there is none
yet, since a later launch could stage one while mstsc.exe waits on its own warning window. An entry
saved outside Heimdall is used silently, as before. Three limits remain:

- When a machine policy lets Windows sign in with the account of the Windows session
  (`AllowDefaultCredentials`, `AllowDefCredentialsWhenNTLMOnly` or `RestrictedRemoteAdministration`
  under `CredentialsDelegation`), the line is written only for an entry that is already there. It
  would otherwise add a question where the policy asks for none. A launch that is still waiting on
  its warning window when a later launch stages an entry is then not protected.
- The same order stays open when the user saved an entry under the bare host name, without `TERMSRV/`:
  no line is written, so that this entry keeps working without a question, but the client looks at
  `TERMSRV/<host>` first and would take the entry staged in the meantime.
- A launch that did stage its password loses its entry after the cleanup delay. If mstsc.exe is still
  waiting on its warning window then, it can meet the entry of a later launch to the same address.
  Answer that window before opening another account on the same address.

With NLA off, mstsc.exe does not use the entry at all.

The watcher that fills the Windows prompt accepts a prompt drawn by `CredentialUIBroker` only when
its title names the host as a whole name, the generic words of the title set aside, and when its
owner window belongs to the client it watches, or to the session's own surface for an embedded
session. On Windows 11 the title of that prompt never names the host, so the watcher leaves the
prompt of an external session to the user.

For a profile that names an RD Gateway, Heimdall does not start this watcher at all, embedded or
external. The prompt can be the gateway's while the saved password is the target server's, and a
prompt drawn inside the watched process is accepted without checking which machine it is for. The
rule also holds when the gateway and the target are the same host. On Windows 11 the gateway's prompt
is drawn by `CredentialUIBroker` in both modes and was already refused; the other case was found in
the code and not reproduced. The rule changes nothing in what the client receives for the target
server: with NLA on and a user name in the profile, the embedded control gets the saved password, or
the `TERMSRV/<host>` entry is staged for mstsc.exe. Without a user name the password reaches neither,
and the user types it. One limit remains, inside Heimdall: when no prompt has an owner window, the
watcher of another embedded session, one without a gateway, can still take the prompt of this one.

Windows keeps exactly **one** RDP server thumbprint per host name. Behind a
single name there is often more than one machine - a pool of domain
controllers, each with its own self-signed RDP certificate. Every connection
may land on a different member, so the stored thumbprint disagrees, Windows
asks again, and accepting overwrites the previous one. The loop never
converges, and it happens with native `mstsc` too: it is a property of
one-thumbprint-per-name storage, not a Heimdall defect.

Heimdall keeps a **set** of approved thumbprints per profile, which is what
makes the loop terminate. Each member of a pool is approved once, and the
profile then stays silent until a machine is rebuilt.

**The check runs only where nothing else checks.** `RdpCertificateGate`
verifies exclusively when the resolved `AuthenticationLevel` is `0`, which is
the level applied when NLA is off and which requires nothing of the server. At
levels 1 and 2 Windows performs its own server-authentication step and shows
its own warning; a second question about the same fact would be one prompt too
many, and a prompt users learn to click through is worse than no prompt. This
also means no connection that has verification today gains a network round
trip.

**With NLA off, the saved password follows the verdict, not the session.** The
session opens whatever the check concluded, except when the user refuses the
certificate. The saved password is another matter: it is sent to the control only
when the user trusted the certificate. In every other case (an unreachable probe,
no certificate offered, a gateway-routed profile, a missing verifier) the session
still opens, the user name stays filled in, a short notice says the password was
not sent, and the user types the password in the session.

**A refused saved password is not sent twice in a row.** When a server refuses
the saved password of an embedded RDP session (disconnect reason 2055), the
next connection of that profile to the same host, account and RD Gateway does
not send it, because each refusal counts toward an account lockout. A notice
says so and the user types the password. It is held back once only, and not at
all when the password, the host, the account or the RD Gateway has changed (a
change of SSH gateway does not count). Heimdall remembers the refusal in memory
only, with the password in its protected form, until the next connection or
until it exits. The log says that the automatic sign-in was skipped, never the
password, the host or the account. External launches through mstsc are not
covered.

**The check is embedded-only.** `RdpCertificateGate` has call sites in
`src/Heimdall.App/Views/EmbeddedRdpView.xaml.cs` and nowhere else. A launch that
resolves to the external client - a profile whose RDP mode is `External`, or a
Force-External launch - starts `mstsc.exe` with no Heimdall-side certificate
check at all. For that reason the generated `.rdp` file does not copy the
embedded level when NLA is off: the embedded control gets
`authentication level:i:0` and relies on `RdpCertificateGate`, while
`RdpFileGenerator` writes `authentication level:i:2` with
`enablecredsspsupport:i:0` (`RdpAuthenticationResolver.ResolveForExternalFile`).
mstsc then checks the server certificate and warns when it cannot authenticate
the server. This is a documented exception to embedded/external parity. The
warning can still be clicked through, and the import reads NLA from
`enablecredsspsupport` only, so the profile still re-imports with NLA off.

The password follows the NLA state, not the file's level. With NLA off
(`RdpAuthenticationResolver.Resolve` gives level 0 and
`RdpAuthenticationSettings.AuthenticatesServer` is false) the handler neither
decrypts the stored password, nor writes the `TERMSRV` credential, nor fills in
the credential prompt: mstsc asks the user, and the launch carries a notice
saying why. Supplying the password there meant signing in to whatever answered
at that name or tunnel endpoint. What did not change: the external path still
has no Heimdall certificate gate. With NLA on (levels 1 and 2) the password is
staged as before, and filled in as before except through an RD Gateway, and it is
mstsc that checks the server.

**The `TERMSRV` credential is session-scoped and swept.** When it is staged, the entry is written
with `CRED_PERSIST_SESSION` and a Heimdall ownership marker, released after the
configurable cleanup delay, and released at once when Heimdall exits with a
cleanup still pending. When the profile keeps the domain in its own field, the
account name is stored as `DOMAIN\user`, so that mstsc finds the entry with the
domain it reads from the `.rdp` file; a user name that already holds `\` or `@`
is stored as it is. What a crash leaves behind is reclaimed by
`CredentialManagerHelper.SweepStaleOwnedCredentials`, which runs at startup and
before every external launch: it enumerates `TERMSRV/*` and deletes the
domain-password entries whose marker is older than the live-launch window,
whatever process wrote them. An entry without a Heimdall marker, or with the
older marker format that carries no timestamp, is never touched.

**Every outcome other than an explicit refusal proceeds.** `RdpCertificateProbe`
opens its own TCP connection, performs the X.224 negotiation, and reads the
certificate offered by the TLS layer. If the endpoint is unreachable, keeps
standard RDP security and offers no certificate at all, or the probe throws,
Heimdall has verified **nothing** and the connection is opened as it would
have been without this feature, except that with NLA off the saved password is
not sent (see above). Refusing on an unverifiable endpoint
would turn a verification step into a new way to fail on a path that worked
before; accepting one as verified would be strictly worse than never having
built any of this.

**Approval is per owner, and per thumbprint.** An owner is either a saved
profile or a destination typed by hand, and the two are kept apart even when
they carry the same identifier: the command palette mints `adhoc-rdp-<host>` for
a typed destination, and a profile imported before that namespace was reserved
can hold the very same string. An approval given for one never silences the
question for the other, and one question never writes trust under both. The
owner is decided by the code that built the connection (the palette and the
server row mark what they mint), never by reading the identifier's shape.
Trusting adds to the set and never replaces it; re-approving a thumbprint keeps
its original timestamp. "Just this once" is held in memory for the run, per
owner, and is never written to disk. Durable entries live in `settings.json`:
`trustedRdpCertificates`, keyed by profile id, and
`trustedRdpCertificatesForTypedDestinations`, keyed by the typed host in lower
case. A typed destination is keyed by its host because that is all the user
typed, and because the server row mints a fresh identifier per launch under
which an approval could never be found again. Each entry carries the
thumbprint, when it was first trusted, and the subject and issuer the probe
read, so the settings screen can name the machine rather than show forty
hexadecimal pairs; a typed destination's row is shown under its host with a
"Quick connect" badge.

**Known limitation, and the reason the set matters.** Nothing guarantees that
the ActiveX control reconnects to the same machine the probe inspected - on a
multi-member pool that is the normal case, not an edge case. The set does not
close that gap: it makes the question converge, it does not authenticate the
session. Heimdall compares only what its own probe read, and the certificate the
ActiveX control actually receives is never compared to anything; at
`AuthenticationLevel` 0 - the only level on which this check runs - the session
that follows requires nothing of the server. Where every member of the pool has
already been approved, whichever one answers presents a certificate the user has
seen; a member that joined after the last approval is accepted with no prompt
and no record. A scheme that approved a *pool* rather than individual
certificates would be worse still, because the machine actually joined could
present a certificate that was never approved, only assumed to belong. That is
why pool-shaped trust was rejected: there is no cryptographic link between two
self-signed certificates from two different machines, and this feature replaces
a Microsoft check that then lets CredSSP credentials through, so it cannot be
more permissive than the check it disables.

### WinRM sign-in

Both WinRM launches run PowerShell with `-NoExit`, which keeps the session interactive.
Before `Enter-PSSession` they define a global `prompt` function that ends the host through
`[Environment]::Exit` the first time a local prompt would be shown: exit code 1 when the
remote session was never entered, 0 once it was. A failed sign-in, an `exit` typed in the
remote session and a dropped connection therefore end the process, instead of leaving a
local prompt in a tab titled with the remote host, where broadcast, the Command Library and
macros would run on this machine. The error stays on screen and the tab shows the session as
ended; WinRM never reconnects on its own after a process exit, so a failed sign-in cannot
loop. The stored-credential launch defines the guard on its `-Command` line before invoking
the script, because the command line is not subject to the execution policy: a script the
policy refuses cannot skip the guard. Limit: under Constrained Language Mode the prompt
function cannot call `[Environment]::Exit`, and the host keeps its default prompt.

An execution policy enforced at machine or user policy scope (for example `AllSigned`)
overrides the `-ExecutionPolicy Bypass` the launch asks for and refuses the unsigned sign-in
script. That refusal is recognized from PowerShell's early output (the `about_Execution_Policies`
help topic, which every host language names untranslated) and explained with a localized
message that offers the current Windows identity, which needs no script.

Stored-credential mode writes two files in the temporary folder through the same
restrictive-ACL writer: the sign-in script and, beside it, a `.blob` file holding the password
protected with DPAPI for the current user. The script reads the blob and deletes it before
anything else, and deletes itself; only the blob's path appears in the script text. That keeps
the secret-derived value out of the Microsoft-Windows-PowerShell/Operational log, where
script-block logging records the full text of every script it runs. Every cleanup path
(launch failure, process exit, kill, dispose) removes both files, and a periodic sweep removes
stale `heimdall_winrm_*` scripts and blobs. A locked vault, a stored password that cannot be
decrypted and a refused protection of the blob are each reported under their own cause.

The reachability preflight (TCP, then TLS for HTTPS) runs on direct connections only. Through
an SSH gateway it would connect to the local end of the tunnel, which accepts every connection
whatever the target does, so it is skipped and the skip is logged; an unreachable target then
shows as the `Enter-PSSession` error.

Import clears `WinRmSkipCertificateCheck` on every imported profile, with or without SSL, as it
clears `ExecutionConfirmed`: whether a host's TLS certificate need not be validated is decided on
the machine that connects, not by whoever wrote the file. The profile dialog, where the setting
is visible, is the only way to turn it back on. The dialog also refuses at save a WinRM username
the sign-in script would refuse, and drops the stored WinRM password when the profile uses the
current Windows identity, since the field that shows and clears it is hidden in that mode.

### SFTP sudo escalation and remote editing

SFTP sudo fallback is deliberately narrow. `EmbeddedSftpViewModel`
escalates only when the server refuses an operation for lack of permission
(`SftpPermissionDeniedException`, or a recursive delete refused for that
reason); generic `SshException("Failure")` messages do not trigger privileged
operations, and neither does a local `UnauthorizedAccessException`: that is
the local file system refusing, and a privileged remote transfer would fail on
the same local path. This trades occasional manual retry prompts for avoiding
sudo actions on non-permission failures.

One refusal that is not the server's goes to the same setting: replacing a file that
belongs to another account. An upload or an inline-editor save over such a file is
refused by Heimdall before anything is written, because a copy written without root would
belong to the connecting account. That refusal, and only that one, is put to the sudo
setting. Under Ask first the question says the file belongs to another account and asks
whether to write it as root while keeping its owner; under Automatic the file is written as
root without a question; under Never the refusal is shown with the line saying root was not
tried. A yes covers every refusal reason of the same transfer job or editor document. The
privileged write copies the replaced file's owner (uid and gid), mode (a setuid or setgid bit
included, so such a file stays setuid with the new content) and extended attributes onto
the new content, and refuses, leaving the file as it was, when it cannot; the message says
so without quoting the server. Whether the SELinux context is kept has not been measured.
A file the connecting account owns is never offered to root because of a security label,
capabilities, extended attributes or an ACL: those refusals stay refusals in every mode.
A file of another account that carries file capabilities stays refused.

Whether a refused operation is run again as root is a setting, **SFTP: retry refused
operations as root** (Settings, SFTP), with three values:

- **Ask first** (the default, also for an upgraded installation): one question per
  action, declining by default, that names the act and the path ("Upload as
  root" / "Do not upload"). A transfer job asks once, its folder walk included;
  a deletion or a permission change of several entries asks once; opening a
  file in an editor asks once and says that the later saves of that editor are
  also written as root. A yes to a listing question turns the pane's **sudo**
  toggle on, so the folder and its refreshes are then listed as root without
  asking again.
- **Automatic (no question)**: the earlier behaviour, root without a question, except a
  delete, which always asks. The security posture card flags this value.
- **Never**: sudo is never called; the server's refusal is shown with a line
  saying root was not tried, and a delete counts the entry as not deleted in
  its summary. The pane's **sudo** toggle is disabled.

Some listings are not started by you and never ask: the first listing when a
pane opens, a folder followed from the terminal's working directory (a path the
server prints), and the refresh that follows an operation. Under Ask first they are
not run as root, the status line says so, and the pane falls back as it does
for any refused listing. The **sudo** toggle only lists folders as root: it
never lets a write skip the question.

An organisation can cap the setting with the DWORD value
`SftpSudoFallbackMax` under `HKLM\Software\Policies\Heimdall` (0 Never, 1 Ask,
2 Automatic). The stricter of the user's choice and the cap applies, the looser
choices are disabled in Settings with a line saying the value is managed, and
the posture card shows the effective value. The value is read once, the first
time it is needed; a change takes effect after a restart.
This is not a security boundary: a user with a shell on the server can run
sudo there directly, and the server's sudoers rules remain the real control.

The sudo password offered is the session's SSH password; it is never typed
again and never written to a log or a command line. Without a stored password
(a key or an agent), the command runs only where sudo needs no password.

A pane that was never given the setting runs **Never**: root is used only where the
application handed the gate the user's choice, so an omission cannot escalate.

Editing a remote file does not overwrite a change made on the server. Both editors record the
size and the modification time of the file before reading it, and read them again before each
save; a difference asks Overwrite, Reload or Cancel (Enter reloads), and no answer means nothing
is sent. A privileged edit reads the stamp with `stat` on the connection that writes, and reads it
again after the write, never derived from the local file. Residuals, stated and not hidden: a
change that keeps the size and the time is not seen; the time is in whole seconds (minutes over
FTP); and a change landing between the check and the write cannot be caught, because SFTP has no
compare-and-swap. A privileged edit also asks the sudo setting again at every save, reusing the
answer given at the open: a setting moved to Never refuses the save, and both privileged editor
connections refuse a fish login shell before any command is sent. A file created as root is
published with mode 0644 by design.

These escalations are not hidden: from the first one, a "root" badge stays in
the pane's toolbar until the pane closes, and its list names the latest
operations attempted as root with their outcome and time; directory listings as
root are counted apart, on one line. The badge starts again from zero when the
pane is rebuilt, for example after a reconnect, and the existence checks of a
rename as root are not counted.

A permission change as root never follows a symbolic link. A directory is
changed from inside it, after checking that it is still the entry that was
listed; a regular file is changed through a hard link made in a private
root-only directory created beside it and removed afterwards. A symbolic link, a
pipe, a socket, a device, or an entry that changed during the check is refused;
to change a link's target, browse to the target. This needs GNU coreutils on the
server, like the privileged transfers, and a folder where root can create that
directory and a hard link; otherwise the change is refused rather than made by a
path that could follow a link. The folders that lead to the entry and a hard link
at its name are handled as described below for the privileged transfers.

In a deletion or a permission change of several entries, a sudo failure that no
later entry can change (password refused or unavailable, account not allowed to
use sudo, sudo or a required tool missing, SSH authentication or host key
refused) stops escalation for the rest of that operation: the remaining entries
are still tried with the session's own rights, and the summary says how many
were not tried as root. The detection reads sudo's English messages. Every sudo
the browser runs is started as `env LC_ALL=C sudo` (the upload exports
`LC_ALL=C` before its sudo calls), so sudo answers in English whatever the
server's language, and a refused password stops the batch there too.

Privileged uploads are staged first: the content goes into a private 0700 directory of the
connecting user under `$TMPDIR` (default `/tmp`), in a 0600 file, and stays there until the
install finishes. A killed connection or a power loss can leave that directory, and the
content, on the server. A staged file whose size differs from the expected one is refused
before any sudo runs, so a read that stopped early is never installed. One sudo call then
installs the file into a private directory beside the destination and renames it over the
target. The install is tried first without a password and with no input; the password is
offered, once, through a pipe that carries only that line, so it can neither reach the file
nor sit unread on sudo's input. The installer refuses a staging directory that is a symbolic
link, is not owned by the caller, or can be written by other accounts, and checks, on the
descriptor it opens, that the staged file is a regular file of the caller with a single link;
the connecting user's own cleanup removes the staging directory, root never does.
Accepted replacements use atomic rename; creation-only transfers publish by an
exclusive hard link (`ln -T`, which refuses a destination that has become a
directory instead of linking inside it). The content is flushed to disk before that commit
and the folder after it, both with `sync -f`. On a server whose `sync` has no such option
(coreutils older than 8.24, such as RHEL 7), only the content is flushed: a power loss just
after the save can still undo it. Cleanup removes only the staging files. Ordinary upload and
download conflict decisions also reach the final commit: an unoccupied target or automatic
rename never authorizes replacement. How each transport creates a new file is described under
"Remote upload commit guarantees" below.

The private directory beside the destination is verified before it is used, with the
same building blocks as the root permission change: root holds the destination's
folder, creates the directory relative to it, enters it, and checks that it belongs
to the account running the script, cannot be written by other accounts, sits in the
held folder on the same device, and is empty; the script then claims it and reaches the
destination through the held folder, which it checks again just before the rename. A
privileged read (download, open for edit) enters its private directory the same way.
A signal ends the script only after its cleanup, which removes only what that run
created. Command search keeps only the absolute entries of `PATH`, in these scripts,
the installer and the root permission change. Where the directory cannot come out
owned by root and unwritable by other accounts (NFS with root squashing, a CIFS or
vfat mount whose fixed owner is not root or whose fixed mode lets others write), the
transfer stops with "Transfer failed.", the log gives the reason, and the empty
directory stays behind. From v2026.072501 to v2026.111501 the scripts entered that
directory without checking it, so an account able to write in the destination's
folder could make a root write or read land elsewhere; earlier versions wrote and
read through the destination's name and followed a symbolic link put there.

Root reaches the folder of an entry it writes, reads, deletes, creates, renames or
changes the permissions of by walking the path from `/`, one folder at a time, holding each
folder before the next step. A symbolic link on the way is followed only when the
link belongs to root or to the account that called sudo, and the folder holding it
belongs to root or to that account and cannot be written by other accounts; its
target is walked the same way, and more than 40 links end the walk. Any other link is
refused, and the message says that a folder above the entry is reached through a link
another account controls: open the folder by its real path instead. A link owned by
another account, such as one unpacked from an archive, is refused even in a closed
folder. A folder whose mode is printed with fewer than three digits is treated as
open; on a folder with a POSIX ACL the mode bits show the ACL mask, and NFSv4 ACLs are not seen. A root
delete removes the entry from the folder it holds, by its last name only, refuses a file
whose name a folder took, and, like the root permission change, needs GNU coreutils on
the server: on BusyBox or BSD it is refused. A root folder creation and a root rename
work the same way, from the held folder, and need GNU coreutils too: a name that is
already taken is reported, never replaced, unless you chose to replace a file. The
checks that look for an existing name before a rename read the path as given (a
`!` in it is escaped); the rename itself does not.

A write, read or permission change of an entry with another hard link is refused
when its folder can be written by an account other than root, the caller and the
entry's owner; the message says so. Hard
links in folders closed to other accounts, such as package files under `/usr`,
keep working.

Limits that remain: an account that can write in the folder can remove the empty work
directory and make the transfer fail.

A file that replaces another keeps its owner, mode and extended attributes, and is
dated by the server with the time of the write: the old modification time is not
kept. An FTP overwrite is dated the same way. A new file written as root belongs to root, with the folder's gid when
the folder is setgid, and gets mode 0644, as `sudo cp` gave it, where the file system
allows it. In a folder with a default ACL, the new file keeps what that ACL gives it
instead. A secret uploaded as a new file is therefore readable by every account until
you change its permissions; the root permission change does that without following a
link.

The privileged connection goes through the same cancellable connect as the other
SFTP connections, so Cancel reaches it during the handshake. Every privileged
command is bounded: `PrivilegedFileTransfer.ControlCommandTimeout` (ten minutes)
for a command with no known payload, plus the payload at 32 KiB/s for a transfer,
so a slow link cannot hold a command forever and a large upload is not cut short
by a fixed bound.

SFTP replacement copies the destination's POSIX GID before restoring the mode,
then verifies both. It sets no timestamp: the server dates the new file with its own
write time. A failed GID change or mismatching read-back refuses publication. Privileged listings use GNU find with NUL-separated
fields; embedded newlines cannot create fictitious rows. The listing starts with
`find -H`, so a symbolic link given as the directory to list is followed, while
links among its children are still reported as links; owners are reported by name
(`%u`, `%g`), or by number for an ID with no name. Unsupported child names are
excluded before any operation can consume them. The command given to sudo is `find`
itself with no variable assignment, so a sudoers rule limited to `find` matches it
and sudo is never asked to set a variable.

`RemoteFileEditor` tracks file-watcher upload tasks per edit session,
propagates cancellation through `CloseEdit` and `Dispose`, and observes
faults synchronously so unhandled background upload exceptions do not reach
the process-wide `UnobservedTaskException` pipeline. Sudo edit sessions
cache the `PinnedFingerprintVerifier` built at open time instead of resolving
host-key trust again on every save. A refusal no retry can change (a permission
refusal, a metadata restore the server refuses, a target it does not support) is
reported once and does not re-arm the retry timer; the next save tries again.

Both editors stage a remote file in a local working folder restricted to the
current user. When that restriction fails, the folder is removed and the open is
refused, rather than staging the file, a root-owned one read through sudo
included, in a folder other accounts on the computer could read.

External-editor opens are serialized and linked to their owner's lifetime. Closing
the owner cancels pending downloads; registration, watcher creation and editor launch
cannot resume after disposal.

### Tool packs machine policy

The built-in tools are grouped in packs (see the Pack column of [TOOLS.md](TOOLS.md)). An
organisation can forbid an optional pack on a machine with one DWORD value per pack, under the
same key as the SFTP cap, `HKLM\Software\Policies\Heimdall`:

| Value | Pack |
|---|---|
| `ToolPackEssentials` | Essentials |
| `ToolPackNetworkDiagnostics` | Network diagnostics |
| `ToolPackAdministration` | Administration |
| `ToolPackAudit` | Audit and reconnaissance |
| `ToolPackRecipes` | Recipes |

- `0` forbids the pack. `1` means no restriction. Any other number, and an absent value,
  means no policy for that pack; `2` is reserved for a later "forced on" and is treated as
  no restriction today. The Core pack has no value: it can never be forbidden.
- A forbidden pack beats the user's choice. Its tools are hidden and refused, and its switch in
  `Settings > Advanced > Tools & integrations > Tool packs` shows off and disabled, with a line
  saying the pack is set by the organisation's policy. The user's own choice stays in the
  settings file, so lifting the policy gives it back.
- Only the per-machine hive is read, because the per-user hive is writable by the user the
  policy constrains. Two readers exist, the tool availability service and the privilege
  launcher's own; each reads the values once, the first time it needs them, so a change needs a
  restart.
- Only a `REG_DWORD` equal to `0` forbids a pack. Any other type or value, and a key that cannot
  be read, means no policy.
- The privilege launcher also refuses to launch while the Audit pack is forbidden, whether it
  was reached from the tool or started with a hand-built command line.

This is a convenience for administrators, **not a security boundary**: the tools stay in the
binary and on disk, and a local administrator can change the policy. It also does not reach
everything that resembles a pack's tools. Known limits:

- The Windows services tool elevates through `runas` to start, stop and restart services. It
  belongs to the Administration pack, not to Audit, so forbidding Audit does not remove that
  elevation path.
- The server context menu sends Wake-on-LAN packets on its own, with or without the Wake-on-LAN
  tool.
- Detected external tools, such as Sysinternals PsExec, are outside the packs.
- Several network diagnostics tools (ping, DNS lookup, WHOIS, HTTP headers, traceroute and the
  certificate inspector) can run their probe on an SSH gateway the user picks, which runs
  commands on a remote host. This is not specific to the Audit pack.

### Reachability probes machine policy

Background reachability probes are off by default: the user turns them on in
`Settings > Advanced > Diagnostics`, the choice then stays, and **Test reachability** in a session's
right-click menu checks one session on demand. Installations that had them on before this default
changed are switched off once. An administrator who wants them on for new users writes
`"sessionHealthProbesEnabled": true` in `config/settings.default.json`; the former key,
`sessionHealthMonitorEnabled`, has no effect.

When they are on, Heimdall colours the dot of each session by opening a connection to its server at
a regular interval (see *Background probes* in
[SETTINGS-FAQ.md](SETTINGS-FAQ.md#background-probes)). On a jump host shared by several people,
every running Heimdall probes its own list of sessions, all day and from one address. Sessions
behind a gateway, and WinRM, Citrix and local shell sessions, are never probed. An organisation can
turn the probes off for the whole machine with one `REG_DWORD` value, `SessionHealthMonitor`, under
the key of the other policies, `HKLM\Software\Policies\Heimdall`:

- `0` forbids the probes for every user of the machine, whatever each one chose. `1`, and an
  absent value, mean no policy.
- Any other number, any other value type (a `REG_SZ` holding `0`, for example) and a key that
  cannot be read also mean no policy. A warning in the log says so, when logging is on.
- The switch in `Settings > Advanced > Diagnostics` then shows off and disabled, with a line
  saying the organisation set it. The user's own choice stays in their settings file, and neither a
  reset to defaults nor a settings import changes it, so lifting the policy gives it back.
- Only the per-machine hive is read, because the per-user hive is writable by the user the policy
  constrains. The value is read once per run: restart Heimdall after a change. Versions that
  predate this policy ignore it.

One line in the log says what applies, at startup and each time one of its values changes:

```
Background reachability probes: off; set by: organisation; interval: 60 s; targets: 0
```

`set by` is `user` (the default included) or `organisation`, and `targets` is how many sessions are probed at each
interval. The line never names a host, a user or a session.

To recognise a probe in a server's or a firewall's log: it opens a connection to the session's own
port, sends nothing, does not authenticate and closes. A web console receives a `GET /` whose
`User-Agent` is `Heimdall-HealthProbe`. On the machine it leaves, the process is `Heimdall.exe`.

This is a convenience for administrators, **not a security boundary**: a local administrator can
change the policy, the log belongs to each user, who can turn it off, and nothing here limits the
connections a user opens. The policy covers the background probes only, not the update check, the
DNS lookup made when a session is selected, or the health panel of an open SSH session.

### Recipes

A recipe (see [TOOLS.md](TOOLS.md#recipes)) is a text file, written by someone
else, that tells Heimdall to run a program already on the computer with a given
list of arguments. Importing one is a trust decision: from then on, running the
tool starts that program with those arguments, with your rights. The Recipes
pack is off by default.

**What protects you.**

- **The import preview is the real barrier.** Before anything is written,
  Heimdall shows the program as the full path it resolved, then every argument
  exactly as written in the file, one per line. Control and invisible
  characters, and every character outside printable ASCII in the program, the
  arguments and the defaults, are shown as `\uXXXX`. Every translation the file
  carries (language, name, description, field labels and field hints) is listed
  too, because the tool shows it instead of the English text when the interface
  is in that language, and so is the hint of every field and the arguments a
  switch adds when it is on and when it is off. For a replacement, each of the
  author, the name, the description, the translations, the output and its
  encoding (and the separator of a table), the way standard error is kept, the
  success exit codes, the timeout and the icon is said to be unchanged or
  changed, on a line of its own, and the line of the fields compares every
  property of every field. This model assumes the preview is read: the other
  rules below are limits on what a file can ask for, not a judgment on what it
  is for.
- **Structural rules.** The program must be a real `.exe` that Heimdall resolves
  itself (the operating system search order is never used), and its final
  location, once links are followed, must lie under the Windows folder, Program
  Files, Program Files (x86) or a folder you added. It is never started through a
  shell: the argument list is passed as is, one token being one argument, with
  no quoting, splitting or joining. No environment variable is expanded. Fixed
  text that holds a network path (two separators in a row, in either form and in
  any mix, so a backslash next to a slash counts), a URL, the system path prefix
  (a separator, two question marks and a separator), a `%`, a leading `@` or a
  character that looks like a plain one is refused at import. A choice or a
  default is held at import to the rule a typed value meets at run time (see
  below), so one that would always be refused is refused with the file. A drive
  root cannot be added as an allowed folder. A typed value is held to a common
  rule (no control character, no look-alike character, no leading space, `-`,
  `/`, `@` or backslash where it starts an argument, no network or device path in
  a `path` field) and to the validation of its type.
- **Allowed roots are checked, not trusted as a whole.** A program under the
  Windows folder, Program Files or Program Files (x86) is refused when a user
  who is not an administrator can change its file or a folder above it (up to
  that root), through its permissions or by owning it (an owner other than the
  system, the administrators or the installer service), or when those
  permissions or that owner cannot be read. A folder you added is trusted as a
  whole and is not checked, but only for what lies outside Windows and Program
  Files: adding a folder that covers part of them does not switch the check off.
  A folder that leads to the root of a drive or to a network location (a mapped
  network drive, a link to a share) is refused when you add it, and its final
  form is never trusted when a program runs.
- **Look-alike characters.** A character that Windows would turn into a plain
  ASCII one for a program that reads its command line in the ANSI code page of
  the machine (a full-width hyphen, a typographic quote, a no-break space) is
  refused in the fixed text and in typed values. The rule follows the ANSI code
  page of the machine, the one a program reads its command line in, so some
  accented capitals and ligatures can be refused in an argument on some machines
  and accepted on others.
- **A seat belt, as a second line only.** A list of names of shells,
  interpreters and proxy executables (`cmd`, `powershell`, `python`, `rundll32`
  and the others listed in [TOOLS.md](TOOLS.md#recipes)) is checked on the file
  name and on the original file name in the version resource. It stops the
  obvious mistake. It is not a boundary (see below).
- **The bytes you accepted.** The SHA-256 of the imported file is recorded. A
  recipe file that was changed afterwards, or dropped into the folder by hand,
  is not loaded.
- **The program you accepted.** The path the program resolved to at import is
  recorded and compared before each run. If the name now leads to another file,
  or to nothing, the run does not start and the recipe has to be imported again.
- **A fresh working folder.** Each run gets a new, empty working folder, removed
  afterwards. It is created under a Heimdall folder in your temporary folder, not
  in the data folder, so a program does not start next to the settings of Heimdall.
- **Bounded runs.** At most 1 MiB of output is kept per stream (2 MiB in all when
  standard error is kept apart), and a run is stopped at the timeout of the
  recipe (60 seconds by default, 600 at most). A run under way is also stopped
  when the pack is turned off or becomes forbidden.
- **The processes the program started.** The program is placed in a Windows job
  object right after it starts, and the job ends the processes it started when
  the run ends. A process the program launched in that very first instant can
  escape the job. If Windows
  refuses to create it (for example when Heimdall itself runs inside a job that
  forbids nesting), only a run that is interrupted (stopped or timed out) kills
  the process tree.
- **An open tab cannot run an old recipe.** A tab keeps the recipe it was opened
  with. Once the recipe is replaced, or removed and imported again, the tab says
  so in its header and refuses to run, and opening the tool opens a new tab
  instead of focusing that one.
- **The pack stays off until it was chosen.** The Recipes pack counts as off until
  the one-time step has run or you turned the switch on and saved, so a step that
  failed or was skipped (a settings file written by a newer Heimdall is never
  written to) does not leave it on. A settings file imported from Settings does
  not turn it on either: a file written by an earlier version leaves it as it
  is, and only a file written by this version where the pack was on turns it
  on, with a line of its own in the confirmation ("Turns the Recipes pack on").
- **The policy.** An organisation can forbid the pack (see below).

**What does not protect you.**

- These rules do not make a recipe safe. A legitimate program can do harm through
  its own arguments: one that deletes, writes, reads or sends what it is told
  to, does so. A program started by a recipe has the rights and the environment
  of Heimdall, and an empty working folder does not keep it from using any other
  folder. Nothing here is a sandbox.
- A recipe can name any file the user can reach, including through a relative
  path with `..`. Nothing confines a program to its run folder.
- The seat belt is a list of names. A copy of an interpreter under another name,
  with a neutral original file name in its version resource, passes it, and so
  does a program that is harmless by name but runs other programs or loads
  plug-ins.
- There is a window between the check of the program and its start: a file
  replaced in that interval is not detected. The comparison made before each run
  is a comparison of paths, so a program replaced in place, at the same path, is
  not detected either. A folder you add to the list is trusted as a whole only
  for programs that lie outside Windows and Program Files: any `.exe` under it
  there can be named by a recipe, while a program under Windows or Program Files
  is always checked, whatever folders you added.
- The permission check of the Windows and Program Files folders reads the
  permission rules and the owner of the file and of each folder above it. An
  untrusted owner is refused whatever the rules say: an OWNER RIGHTS entry,
  which can limit what an owner may do, is deliberately not honoured. It is a
  limit on the obvious case, not a guarantee that nobody else can change the
  file.
- Only the system, the Administrators of the machine and the installer service
  are trusted. A right to write, or an owner, that is any other account makes
  the program refused, the administrators of a domain or a service account
  included, even when an administrator set it up that way on purpose. A deny
  entry of the permission list is not counted, and a conditional entry is read
  as if its condition always held (measured on a test file). Both err on the
  side of refusing.
- The look-alike check asks how the ANSI code page of the machine would write
  each character, and it always refuses the block of half-width and full-width
  forms. On a machine whose ANSI code page uses two bytes for some characters
  (Japanese, Chinese, Korean), it does not see a character whose second byte is
  the byte of a backslash, which a program that reads its command line byte by
  byte may take for one, and the half-width katakana and Hangul of that block
  are refused on every machine. Nothing in this version adapts the rule to those
  code pages.
- The folder rule reads the text of the path, and then the path it leads to once
  links and mapped drives are followed: a mapped network drive, a link to a
  share and a link to a drive root are refused. A folder whose final form cannot
  be resolved (it is missing, its drive is absent) is accepted as written, and
  what it leads to is checked again when a program runs.
- Behavior with some unusual path forms (short 8.3 names, substituted drives) has
  not been verified by a real test, and nothing is promised about it. That ending
  a run also ends the processes the program started was verified by one real
  test with a stock program, and nothing is promised beyond it.
- A table shown by a tool is neutralized when it is copied, whether it is the
  output of a recipe as CSV or JSON or the table of an external tool: a cell
  that starts with `=`, `+`, `-`, `@` or a double quote gets a leading
  apostrophe, so a spreadsheet does not read it as a formula, and a tab or a
  line break inside a cell becomes a space. A value that starts with `-` or `+`
  (a negative number, a time offset, a phone number) is therefore copied with a
  leading apostrophe and pastes as text. Plain text output is copied as it is.
- A recipe is not signed and not reviewed by the project. The author is a text
  the file claims, and Heimdall shows it as unverified. A community catalogue is
  not part of this version: a recipe comes from whoever gives you the file.

**Machine policy.** The value `ToolPackRecipes`, a `REG_DWORD` under
`HKLM\Software\Policies\Heimdall` (the key of the other pack values, see
[Tool packs machine policy](#tool-packs-machine-policy)), set to `0`, forbids
the pack. The pack's switch then shows off and disabled with a line saying it is
set by the organisation's policy; recipe tools are not listed and are refused
when something tries to run them; the **Import a recipe...** button is disabled
and an import is refused. The recipe files already on disk stay where they are.
As for the other packs, this is a convenience for administrators, not a security
boundary.

### Remote upload commit guarantees

Every remote write uploads to a unique temporary path next to the destination
first, so a truncated transfer never lands on the destination. What differs per
protocol is the commit step, and with it the guarantee an existing destination
receives.

SFTP file upload replaces a destination it has observed only through an atomic
rename. `SftpAtomicUpload.CommitRename` first attempts the OpenSSH
`posix-rename@openssh.com` extension, which replaces the destination in a single
server-side operation. A failure is eligible for the plain-rename fallback only
when `SftpBrowser.IsAtomicRenameCapabilityFailure` recognizes a capability error
(`NotSupportedException`, or an `SftpException` carrying
`StatusCode.OperationUnsupported`); every other failure, permission errors
included, propagates unchanged. Once demoted, the destination is probed, and the
fallback runs only when that probe proves the destination absent: a destination
the probe reports as present raises an `InvalidOperationException` and is left
untouched, and a probe that itself fails is propagated rather than assumed.
Heimdall therefore never moves, deletes, or backs up a destination it has
observed, and never opens a window in which such a destination is missing. The
uploaded temporary file is removed by the caller's rollback path.

That guarantee is scoped to what the probe observed, and the fallback is not
transactional. Between a probe reporting the destination absent and the plain
rename that follows, another writer may create that path. The rename then lands
on a target Heimdall never saw, with whatever semantics the server applies to an
existing destination: SFTP leaves that case to the implementation, so a server
may refuse the rename or may overwrite silently. Only the `posix-rename` path is
atomic with respect to such a concurrent creation. A deployment that must exclude
that race needs a server offering the extension.

Creating a new file is a separate commit. A transfer whose conflict check found the
name free, and for which no replacement was consented to, never goes through the
replacing rename. SFTP commits it with the protocol version 3 rename
(`RenameFile` with `isPosix: false`, `SSH_FXP_RENAME`), which the protocol specifies
to fail on an existing name; measured on OpenSSH 10.2p1, it leaves an existing file
intact and publishes onto a free name. A failed rename is classified by a probe
afterwards: an occupied destination becomes a typed collision, and anything else
propagates the rename failure. This needs no exec channel, so it works on accounts
restricted to `internal-sftp`, on Windows OpenSSH and behind SFTP gateways, and it
rests on the server honouring the version 3 semantics. FTP checks the destination
again immediately before moving the uploaded file into place, refuses an occupied
one and never moves it aside; a file created between that check and the move can
still be overwritten, because FTP offers no rename that refuses an existing name.
Pasting between two endpoints keeps the stricter server-side publish described
under "Cross-endpoint clipboard paste".

SFTP remote copy either reserves the destination exclusively or is refused. The
copy runs as a server-side command over an SSH exec channel pinned to the host key
resolved at connect time, and that command is what makes the no-overwrite contract
real: a file is staged then published with a hard link, a directory root is
reserved with `mkdir` without `-p`, and both fail if the destination already
exists. If the command cannot be used, the copy is refused and the reason is
reported; there is no second route.

The SFTP browser's commands on the exec channel are read by the account's login
shell, which may be csh, tcsh or zsh; fish is not supported. They set the C locale with
`env LC_ALL=C` rather than a leading `LC_ALL=C`, the copy and publish scripts run through
`sh -c` with the paths passed as parameters, and a `!` in a path is written so that csh and
tcsh cannot expand it. fish reads a backslash inside single quotes as an escape, so a name
ending in a backslash would break out of the quoting. Before the first such command of a
connection, Heimdall runs a short probe through the login shell, and when the shell is
fish it refuses every operation that sends a quoted path through it: the no-clobber upload
reservation and publish, the metadata check of a replacing upload, server-side copy,
recursive delete over the exec channel, and every sudo operation (held delete, chmod,
mkdir, rename, download, upload, listing). Plain SFTP browsing, upload and download keep
working. A probe that gives no clear answer never refuses anything.

The copy command runs under `umask 077`, so the staging file is private to the account
from its creation until `cp -p` applies the source's mode at the end; a 0600 source
used to be readable by every local user of the server for the whole copy. A
directory root whose `mkdir` fails ends the command at once, so the cleanup of a
failed copy can only remove a tree this command created, never one another client
had just created under the same name. The publish link is `ln -T`, which refuses a
destination that has become a directory instead of linking inside it and reporting
success; an `ln` without `-T` (an older BusyBox) rejects the option, and the copy is
refused.

There used to be one. When the server-side command was unavailable, the copy fell
back to downloading to a local temporary file and republishing through a plain
rename, re-probing the destination only after that rename failed. A server whose
rename silently overwrites the destination therefore succeeded with no exception
and no warning, which meant the documented no-overwrite contract was not honoured
on that path. The fallback has been removed rather than annotated: a copy that
cannot promise the destination is untouched is not performed at all.

Cancelling a copy raises a cancellation, not a refusal. The two are distinct
outcomes and are reported and journaled separately, so "the user stopped this" is
never presented as "this server cannot copy safely".

FTP remote copy is refused, not attempted. The copy contract is that an existing
destination is never overwritten, and FTP cannot honour it: every publish this
client offers reduces to a client-side existence check followed by a plain rename,
and RFC 959 says nothing about what a rename onto an existing destination does, so
a server that silently overwrites is conformant. Previously the FTP copy ran
through the ordinary upload, whose commit replaces an existing destination and
reports success, so any missed pre-check became silent data loss. `CopyAsync` on
the FTP browser now always throws, and the user is pointed at SFTP with a working
server-side copy command, which is the only route that reserves the destination
exclusively. FTP rename, cut and move check the destination and refuse one that
already holds a file or a folder, then issue a plain rename. A small window
remains between that check and the rename: an entry created in it may still be
overwritten. The check also misses a link whose target no longer exists: a
rename to the name of such a link can replace that link.

An FTP delete does not follow a link. A recursive delete sent to a link empties
the folder it points to, so Heimdall reads the kind of each entry in the
listing of its parent. Only an entry listed as a folder is emptied. A link, an
entry of unknown kind or one the listing does not show gets a single DELE and,
if that is refused, a single RMD, which succeeds only on an empty folder. Every
folder below is listed before the first removal, so a name that Heimdall
refuses stops the delete before anything is removed; a removal that the server
itself refuses can still leave the folder partly emptied. On a server without
MLSD, a hidden entry is seen only by the second attempt, after the visible
files are gone. Some servers with MLSD leave links out of it, so a folder can
look empty and still be refused as "not empty". Heimdall then reads `LIST -a`
once and, only when it shows nothing but links, removes each of them with a
DELE alone, then sends the RMD of the folder again. A path that the FTP client
library would change or reject (white space at the end of a name, a backslash,
`%`, `;`, `|`, `..`, a text
direction mark, and any character outside ASCII when the server does not
announce UTF8) is refused for a delete, a rename, a move, an upload, a
download and a new folder, because it could reach another file. A folder is not
opened either when its path would be sent changed. A listing that shows one name
twice refuses the delete. Limits: a link that the server presents as a folder
cannot be told from a folder. From a server that does not announce UTF8, each
byte of a character outside ASCII is read as `?`, so that entry cannot be told
from one really named that way: opening it, a rename, a download or an upload
on it reaches the latter, and the delete of a folder that holds it can stop
halfway.

FTP upload keeps the two-step replacement and is not atomic. FluentFTP exposes no
atomic replace, so `FtpAtomicUpload.CommitRenameAsync` moves an existing
destination to a `.bak` sibling, moves the uploaded temporary file into place,
then deletes the backup. A failed commit restores the backup, and a failed
restore raises an `InvalidOperationException` carrying both the commit and the
restore error. Between the two moves the destination does not exist, so a
concurrent reader can observe a missing file, and a crash or a lost connection
can leave the payload under the `.bak` sibling. A cancellation cannot: it is
honoured before the first move, and once that move has started both run to their
end. The temporary `.part` file of a cancelled upload is removed in up to three
attempts, because a server can answer errors while it ends the transfer, and
closing the pane waits up to three more seconds for that. A server that needs
longer can keep the file. Heimdall does not resume an interrupted commit: a
`<name>.<guid>.bak` sibling left by one is the previous file, to be renamed back
by hand.

Heimdall does now name it. Listing a directory reports each `.bak` sibling it
recognises as its own, once per connection, saying which of two things it is: a
copy whose original is missing from the listing, which holds the only contents
of the file that was being replaced, or a copy whose original is present, which
holds the version that was replaced and should have been deleted afterwards.
The report is only a report. Heimdall does not move the file back, because that
rename would race another client committing a replacement at the same instant -
which is the very situation an orphaned copy suggests - and the user is the one
who can tell the two apart.

FTP replacement also preserves none of the replaced file's metadata. What lands
at the destination is a freshly uploaded file, carrying whatever owner, mode and
timestamps the server assigns a new upload, so the previous file's ownership,
permissions, timestamps, ACLs, extended attributes and capabilities are gone.
FTP exposes no command that would restore them, and Heimdall does not simulate a
preservation it cannot perform. A destination whose access is governed by its own
mode or ACL must not be replaced over FTP; use SFTP, whose replacement path
preserves the complete permission mode and refuses the commit when it cannot.

Before an SFTP replacement writes anything, a probe run over the exec channel reads the
destination's capabilities, extended attributes, ACL and owner, and refuses the
replacement when it holds something an unprivileged upload cannot reproduce. The probe
answers in a fixed order: capabilities, then the owner, then the extended attributes
(security namespace first), then the ACL. A destination that belongs to another account is
therefore reported as such even when it also carries a security label, and that report is
the one the sudo setting may lift (see "SFTP sudo escalation and remote editing"); a
destination the connecting account owns is refused for what it carries, whatever the
setting. Only numeric user ids are compared and nothing is printed. The probe
looks up its tools (`getcap`, `getfattr`, `getfacl`, `stat`, `id`) only in a fixed list
of absolute directories: `/usr/sbin`, `/usr/bin`, `/sbin` and `/bin`, then
`/usr/local/sbin` and `/usr/local/bin` last, so a tool placed there cannot shadow a
system one. It ignores the `PATH` of the remote account (an ordinary user on Debian has
no `sbin` directory on it) and any shell function of that name. A server where one of
the tools is not installed in those directories, such as one without the `attr` or
`acl` packages, is still refused, and the message names the directories searched.

Both facts are reported together. A successful replacement of an existing
destination raises exactly one per-operation `RemoteOperationWarning` on the
session surface, naming the missing atomicity guarantee and the metadata loss in
a single message. It is raised only once the commit move has succeeded: no
warning is due when the destination was absent, when the backup move failed, or
when the commit failed and the backup was restored, because in those cases
nothing was replaced.

### FTP and FTPS transport notices

FTP is implemented on top of FluentFTP `AsyncFtpClient`. `FtpHandler`
validates the target host and port before connect. If TLS is disabled,
`ConnectionResult.Warning` carries a localized non-blocking cleartext warning
to the status surface, for anonymous sessions too: no credential travels then,
but every file still does, in clear. Explicit FTPS sessions get no warning.
The TLS floor is pinned to 1.2 and 1.3. Explicit FTPS enables TLS for the
control channel and FluentFTP `DataConnectionEncryption`, so file transfers
use an encrypted data channel.

The FTPS control-channel certificate is validated and pinned by Heimdall.
On first use, a certificate that is outside its validity period or has a chain
status no pin can override is refused without a prompt and nothing is stored.
A pin the system validated is refused, without a prompt, when its chain's
revocation status can no longer be determined: the one adversary a pin exists
against holds a stolen, since-revoked key and blocks OCSP and CRL. A
self-signed pin the user confirmed never had a checkable status and keeps its
behaviour. A refused pin is reported as such, in different words from a Reject
click. The data channel certificate is checked too since FluentFTP 55.1.0: the
certificate accepted on the control channel is accepted again, and any other
certificate goes through Heimdall's validation callback, which refuses one that
differs from the pin. Up to FluentFTP 54.2.0 the library accepted any
certificate on that channel. Active FTPS sessions still display the persistent
notice written for that older behavior, which says that the data channel
identity is not verified.

### SSH agent identity enumeration

`ISshAgent` implementations (`PageantAgent`, `OpenSshPipeAgent`, plus `gpg-agent`
when enabled with Pageant compatibility) never hold IPC handles across requests.
Every `GetIdentities`, `Sign`, and mutable key-management call opens a new
shared-memory mapping (Pageant) or named-pipe connection (OpenSSH Agent) and
disposes it before returning. Availability probes have a 250 ms timeout; real
requests have a 5 s timeout, except a signing request, which waits up to 30 s
because the agent may be asking its user to confirm. An agent that stays silent
is reported as such (`SshAgentTimeoutException`), never as a cancellation, a
tunnel's auto-reconnect does not retry on it, and cancelling a session, a tunnel
or a tool's gateway connection ends the wait. For probes and key lists,
pipe-not-found, timeout and an untrusted pipe server all return "unavailable"
without raising. User preference between agents is a runtime setting
(`AppSettings.SshAgentPreference`); changes take effect on the next connection
attempt without app restart.

Active agent management (`IMutableSshAgent` via `SshAgentManager`) supports
adding keys (with optional TTL), removing an individual key, and removing all
keys on OpenSSH Agent and Pageant. Private-key wire buffers in
`OpenSshAgentProtocol` and shared-memory views in `PageantClient` are explicitly
zeroed before release, and Pageant's refusal of lifetime constraints is
classified distinctly (`LifetimeNotSupported`) instead of a generic failure.

A session or SSH gateway (`ServerProfileDto.SshAgentKeyFingerprint` / gateway
dialog) can name the one agent key it offers (a `SHA256:` fingerprint). The key
is looked up in the agents Heimdall is set to use before any tunnel or prompt,
with a bounded wait off the calling thread; an agent that does not answer in
time holds nothing that can be offered. A key found in no agent is refused with
no fallback to the other keys. The choice limits agent keys only: it does not
affect a stored password, a key file or keyboard-interactive sign-in. The value
is local to the machine: the shared profile sanitizer drops it, no import
takes it from a file (a JSON Replace with the same destination keeps the one saved
here) and the settings export strips it. With agent forwarding on, the
remote host can still use every key of the agent, whatever key the session
names. On the Plink path (agent forwarding with Pageant, retry after an embedded
client failure) the key is handed to Plink as a one-line public key file, only
when the key is in Pageant, of a type Plink can parse, no key file is configured
and Plink is the bundled build; otherwise the session is refused. A gateway that
names a key is not tried again through Plink after the embedded client is refused.
External PuTTY mode with a chosen key is refused.

`OpenSshPipeAgent.SendRequest` is built on async pipe I/O
(`NamedPipeClientStream` opened with `PipeOptions.Asynchronous`) and a
linked timeout/cancellation token, replacing the best-effort `ReadTimeout`
that `NamedPipeClientStream` silently ignores in some modes.

`OpenSshPipeAgent` opens the pipe at the identification impersonation level, so
the agent can read who connects but cannot act as the user, and it checks who
serves the pipe before it writes anything: the owner of the pipe must be
LocalSystem (the Windows OpenSSH agent service), `BUILTIN\Administrators` or the
current user. Any other owner, or an owner or current user that cannot be read, fails closed: the
agent shows as unavailable and no request is sent. The refusal is logged once per
process, by category only (a well-known or non-domain account, another account,
an unreadable owner or current user), never with an account name.

Opt-in per-signature confirmation (`AppSettings.SshConfirmAgentSigning`) prompts
on the UI thread with target `host:port`, key type, `SHA256:` fingerprint, and
comment before an SSH agent signs a sign-in made by Heimdall's built-in SSH
client, across SSH sessions, SFTP, multi-hop tunnel chains, tool gateways, manual
tunnels, public-key deployment, and key rotation. Connections that run through plink
(every session with agent forwarding on, and the retry through plink after the
built-in client is refused, for a session or for a single SSH gateway that names
no agent key), external
PuTTY or Windows OpenSSH (`ssh.exe`) are signed by the agent without this prompt;
use the agent's own confirmation if it has one. Heimdall tries the key file and
the password before the agent keys. Declining a key moves on to the next agent
key, and to any method of the profile that the server still accepts and that has
not run yet; otherwise the connection fails as a declined signature. A key you
declined is never offered, or asked about, again in that connection (a new
connection asks again). An agent that refuses to sign on its own
(`SSH_AGENT_FAILURE`, `SshAgentRefusedException`) moves on the same way but is
never counted as a decline: it blocks no retry, and with nothing left to try it
is reported as the agent failure it was before. A tunnel's auto-reconnect does not
retry on such a refusal: the tunnel stops and you reconnect it manually. After a refused key, if the
server then rejects the other methods, the retry through plink may ask the agent
for that key again (a key protected by a confirmation prompts again). For a
decline, when nothing else can sign in, the failure is classified as
`SshFailureCode.AgentSigningDeclined` (`SshAgentSigningDeclinedException`), and
so is any authentication refusal that follows a decline. After a decline no retry may sign the declined key without the
prompt: the retry through plink, the plink fallback of a single SSH gateway and
the SFTP password retry are all withheld, and the decline is remembered for the
whole life of the connection settings that saw it (a later attempt does not clear
it). When the server's last answer no longer lists public keys, the prompt is not
shown at all. Known limits: a decline that follows the server's acceptance of the
key can still cost the next key a prompt before the server has said it knows that
key (with one algorithm left the signature is requested first); a wrong password
followed by a decline is reported as the decline; closing the confirmation, or an
unattended attempt, reads as a decline (fail closed); several prompts can outlast
the server's login grace time, which fails the connection safely; skipping the
prompt because the server lists no public keys also lifts the decline that
withheld the plink fallback of a single SSH gateway, so the gap described above
(plink signs without the prompt) is reachable in one more case; a refusal by the
agent itself is not a decline and is not covered here. Every agent key has a 30 s
signing timeout (on Pageant without Win32 `SMTO_ABORTIFHUNG`, so a confirmation or
a touch wait is not aborted early); hardware FIDO2 (`sk-*`) keys and certificates
also display a touch prompt in the status bar. Because SSH.NET `2026.0.1` rejects
`auth-agent@openssh.com` channel opens natively, `-A` agent forwarding remains on
the Plink path rather than using reflection hacks.

### Advisory DNS SSHFP verification

`HostKeyPromptDialog` runs a non-blocking RFC 4255/6594/8709 DNS `SSHFP` lookup
(`SshfpLookupService`, `SshfpMatcher`) using a raw wire codec with EDNS0 DO bit
enabled, connected UDP sockets (with TCP fallback on TC truncation), per-server
timeout failover (1 500 ms per configured DNS server), strict QNAME/QTYPE/QCLASS
and answer-owner validation (following bounded CNAME chains up to 8 hops), and
strict backward-only compression pointer validation (`MaxDnsCompressionHops = 16`).
Lookups can be disabled globally via `AppSettings.SshVerifyHostKeyDnsSshfp`
(`Settings > SSH & SFTP > Trusted host keys`) on air-gapped or split-horizon
networks. The result is advisory only and never auto-trusts a host key. The UI
distinguishes local loopback DNSSEC AD validation, network-resolver AD validation,
unsigned matches, and mismatches. Lookups are skipped whenever the target is
reached through an SSH gateway to prevent split-horizon DNS leaks.

### Guided SSH key rotation, remote `authorized_keys`, KEXINIT probe, recordings, and fleet compliance

- **Fail-closed agent signing confirmation & import sanitization**:
  `SshAgentSignConfirmHelper` uses a fail-closed modal confirmation (`primaryIsDefault: false`,
  returning `false` on dispatcher shutdown) wired across SSH sessions, SFTP,
  manual tunnels, tool gateways (`ToolGatewayConnector` also enforcing `HostKeyStore`,
  `SshCryptoPolicy`, and `@revoked`), public-key deployment, key rotation, and
  remote `authorized_keys` management (built-in SSH client only; plink sessions and the
  plink retry of a single SSH gateway that names no agent key, external PuTTY and `ssh.exe` are signed by
  the agent without it). When the setting is on and a profile uses Plink, external
  PuTTY, native OpenSSH (`ssh.exe`) or agent forwarding, the profile editor shows a
  warning and the connected status repeats it; nothing is refused. The plink retry of
  a single SSH gateway that names no agent key is covered by the documentation only (no per-connection warning).
  `ImportedProfileSanitizer` strips any
  non-`StrictModern` `SshCryptoPolicy` override (`LegacyCompatible` and
  `Standard`) from imported profiles and gateways so an imported file cannot
  silently downgrade a `StrictModern` workstation, and `SettingsImportPreview`
  highlights `SshCryptoPolicy` and `SshConfirmAgentSigning` as sensitive changes. When
  `StrictModern` is active and a session falls back to Plink or external PuTTY,
  Heimdall surfaces an explicit notice stating that Plink/PuTTY does not enforce
  the embedded `StrictModern` algorithm filter.
- **Guided SSH key rotation** (`SshKeyRotator`, `SshKeyRotationDialogViewModel`):
  refuses to overwrite any existing file or the profile's current key path,
  rejects UNC/device paths, deletes newly created key files if rotation fails or
  is cancelled before profile save, verifies the new key in strict isolation
  (`DisableAgentAuthentication = true`, no password/certificate fallback),
  asks what to do with the other saved profiles and SSH gateways that use the same
  old key on the same server and account (move them to the new key, or keep the old
  key on the server; shared read-only entries can only keep it; detection works by
  key path, by the `.pub` file next to the key, or by a pinned agent fingerprint, so a
  profile using an unpinned agent, a copy of the key without its `.pub`, or another
  hostname or IP for the same server is not detected), persists the
  updated profiles and gateways before touching remote `authorized_keys`, and
  removes the old key atomically with the shared removal script described below
  (`mktemp` + `mv -f`, cleaning up `$tmp` on any failure) while refusing symlinks
  (`-L`), replacing the file only when the old key was really found and removed
  (a missing old key is reported, never a success), and enforcing
  `[ -s "$tmp" ] && grep -Fq -- "$new_id" "$tmp"`. Before it installs the new key,
  the rotation reads `~/.ssh/authorized_keys` and `~/.ssh/authorized_keys2` on the
  same connection and copies the options found in front of the old key (`from=`,
  `restrict`, `no-pty`, `expiry-time=` and others) to the new one, so a rotation
  does not widen an access. It stops with nothing changed on the server when the
  options cannot be carried over exactly (unexpected answer of the server; a file
  that is a symbolic link, unreadable or too large; an unreadable line that holds
  the old key; several lines with different options; `command=`, `cert-authority` or
  `principals=`; a backslash, a control character, an excessive length or an
  unreadable date) or when the old key has already expired. Copied options are shown
  in the dialog and never logged. Without a readable old public key (`.pub`), no
  restriction is looked for and the dialog says so. The touch or PIN protection of
  an old hardware key is not carried over, and the dialog says so. An old key that
  is still in `authorized_keys2` after the removal step is reported; the rotation
  never rewrites that file. When the folder of the session still hands out the old
  key, the removal box starts unticked. Known limit: only these two default files
  are read, not another `AuthorizedKeysFile`.
- **Remote `authorized_keys` manager** (`SshAuthorizedKeysService`,
  `SshAuthorizedKeysDialogViewModel`): parses OpenSSH entries with quoted options
  and SHA-256 fingerprints, validates option strings against unquoted whitespace
  or control characters, transfers new lines Base64-encoded to prevent shell
  injection, refuses symlinks (`-L`), appends new keys via `>>` after
  deduplication, removes keys atomically via `mktemp` + `chmod 600` + `mv -f`
  (cleaning up `$tmp` on any failure), and blocks last-key removal by default
  unless explicitly confirmed in the UI. A removal tells the truth: one script,
  shared with the key rotator, is built with no CR or LF, sent Base64-encoded and
  run as `printf '%s' B64 | base64 -d | sh` so the remote login shell does not
  matter; the target travels in the environment of `awk` (never interpolated),
  every line is trimmed like the local parser, kept lines are copied byte for
  byte, and the staged file replaces `authorized_keys` only when `awk` removed at
  least one line. A key that is not there (already removed, or the file changed)
  is reported as "not found" and the file is left untouched; a host without `awk`
  is reported and left untouched; an unusable exact line (empty, or holding a line
  break) is refused instead of falling back to a looser match. Known limits: lines
  whose edges hold non-ASCII whitespace never match (fail closed), and a last line
  without a final newline gets one when the file is rewritten.
  The files it works on are the ones sshd reads for the user. A fixed resolver script
  (nothing interpolated, never `sudo`) runs the plain `sshd -T -C user=...,host=...,addr=...`
  with the session's own values and is trusted only when its `port` matches the
  session's server port; the first `authorizedkeysfile` line is expanded for `%h`, `%u`,
  `%U` and `%%` only, must stay below the user's home, and is limited to four plain
  relative paths (no `.` or `..` segment, no quote, a strict character set). Anything
  else falls back to `~/.ssh/authorized_keys` plus `~/.ssh/authorized_keys2` (a non-root
  `sshd -T` usually fails, as the host keys and the RHEL sshd configuration are root-only,
  so this fallback is the common case for non-root logins), and
  `AuthorizedKeysFile none` refuses additions. New keys go to the first file; a
  symbolic link as the first file is refused as before and a symbolic link as a later
  file, a file that cannot be read and a file larger than 512 KiB are reported as not
  inspected (a symbolic link or unreadable file; a symbolic link is never followed). The
  last-key guard counts the
  other files when the effective configuration was read. In the default fallback it also
  counts the keys of `~/.ssh/authorized_keys` when the key being removed is in
  `~/.ssh/authorized_keys2` (sshd reads both by default); it does not count
  `~/.ssh/authorized_keys2` for a key of `~/.ssh/authorized_keys`, and a configuration
  that names files outside the home stays per file. The server-side guard applies the same
  rule: it refuses unless one of those files is a regular file, not a symbolic link, with
  at least one non-comment line (a symbolic link or unreadable `authorized_keys` does not
  count; in the default fallback a symbolic link as the first file already makes the whole
  listing fail with a symbolic link refusal). Known limits: sshd ignores a file that
  other users can write to or that has the wrong owner (`StrictModes`), which the guard
  still counts, and a server whose real setting names only `authorized_keys2` but could not be
  read is not protected beyond the per-file check. Keys supplied by
  `AuthorizedKeysCommand` are not inspected. When the key is already present with other
  options, replacing it is one atomic script (the removal and the new line share one
  staged file and one `mv -f`); a copy in another file is removed only after that
  succeeded. A line that holds a byte that is not valid UTF-8 can never be matched
  byte for byte: after the exact attempt failed, the UI offers an explicit "remove
  every line with this key" behind a confirmation that names the count, never
  automatically.
- **SSH Server Cryptographic Audit** (`SshKexInitProbe`, `SshServerAuditEngine`):
  reads only the RFC 4253 banner and `SSH_MSG_KEXINIT` packet without
  authenticating, enforcing hard DoS bounds (`MaxPreBannerLines`,
  `MaxBannerBytesTotal`, `MaxKexInitPacketLength = 65 536` bytes), requiring every
  advertised KEX, HostKey, Encryption, and MAC algorithm to be `PostQuantum` or
  `Strong` for `IsAnssiCompliant` and `A+` grading, HTML-encoding all report
  fields, and neutralizing CSV formula prefixes (including batch fleet reports).
  An algorithm missing from Heimdall's tables is rated `Acceptable` (an unknown
  MAC `Weak`) with the note "not in Heimdall's algorithm tables" and an
  `UNKNOWN_ALGORITHMS` information finding, so it still blocks `A+` and the ANSSI
  pass but says why. The RFC 10042 hybrid ML-KEM methods
  (`mlkem768x25519-sha256`, `mlkem768nistp256-sha256`, `mlkem1024nistp384-sha384`)
  are rated post-quantum, and Dropbear's `kexguess2@matt.ucc.asn.au` marker is
  not rated as a key exchange. A server whose banner announces SSH-1 only
  (`SSH-1.x-` other than `SSH-1.99-`) sends no `SSH_MSG_KEXINIT`: the probe stops
  after the banner and the report grades it F with the critical `SSH_PROTO_V1`
  finding instead of showing a probe error. The proposed
  `00-heimdall-hardening.conf` drop-in leaves `chacha20-poly1305@openssh.com` out
  of `Ciphers`, with a comment that says to update OpenSSH (9.6 or later, or a
  distribution build with the strict KEX backport), when the server does not
  offer strict KEX (`kex-strict-s-v00@openssh.com`): otherwise the hardened
  server would still be reported as exposed to Terrapin (CVE-2023-48795). CBC
  ciphers are never kept. In a fleet audit, servers behind the same gateway share
  one gateway connection; adding and removing each probe's local forward on that
  connection is serialized by the gateway's lock (SSH.NET keeps the forwards in an
  unsynchronized list), the probes themselves still run in parallel, and a dropped
  shared connection is replaced and only disposed when the whole fleet audit ends.
- **Session `.cast` v2 recording, ReDoS guard, & OSC 133**: `AsciinemaCastRecorder`
  buffers multi-byte UTF-8 across arbitrary chunk boundaries, enforces a character
  cap, and performs span-aware fail-closed `TextRedactor` secret masking across
  chunk boundaries while preserving original timestamps for unaffected events
  (refusing export if any redaction regex times out). Custom terminal highlight
  rules (`TerminalHighlightRuleDefaults`) reject unsafe ReDoS constructs (nested
  unbounded quantifiers, backreferences `\1..\9`) and bound matching per segment
  (4 096 chars). OSC 133 `last-cmd-output:` WebView2 messages propagate truncation
  state into `MaskedCopyDialogViewModel` and are redacted to length-only in
  diagnostic logs. A recording stopped by a disconnect or a tab close, or stopped
  by hand when its export then fails or is refused by the masking step, is kept by
  `LastCastRecordingStore` for a later "Export the last recording" action: one
  slot, in managed memory only (up to 32 MiB), never written to disk. Secrets
  typed with echo therefore stay in memory, unmasked, until the recording is
  exported, replaced by another one, or the app exits. The export goes through
  the same mask-by-default prompt, and cancelling it keeps the recording. The
  recording content and the session display name are never logged.
- **Offline SSH Fleet Compliance** (`SshFleetComplianceAnalyzer`): performs zero
  network I/O, blocks both `\\` and `//` UNC key paths, bounds local file reads to
  256 KiB, audits OpenSSH keys, FIDO2 (`sk-*`) keys/certs, and PuTTY PPK v2/v3
  files, flags corrupt/unparseable key files and goes on with the scan, and
  neutralizes CSV formula cells. A pinned RSA host key is judged on its size: under
  2048 bits it is reported as too short, from 2048 bits it is not flagged. When the
  stored key does not give its size, a key stored as `ssh-rsa` is reported as a
  legacy algorithm.
- **Proactive SSH user certificate alerts, outbound proxies, `RemoteCommand`/`SetEnv`, and `.cast` replay**:
  `SshCertificateExpiryEvaluator` checks explicit or sibling `-cert.pub` user
  certificates on connect (blocking UNC/device paths, bounded to 64 KiB) and
  surfaces a non-blocking warning when expired or expiring within 30 days.
  Outbound HTTP CONNECT / SOCKS4 / SOCKS5 proxy fields on SSH profiles and
  gateways are validated by `ImportedProfileValidator` and the profile/gateway
  dialogs, preserved across multi-hop tunnels, tool gateways, and companion SFTP
  handoffs, routed through `SshConnectionFactory.BuildConnectionInfo` (including
  pre-auth host-key probes), included in gateway tunnel reuse keys, and stripped
  from shared profiles. `SshProxyPasswordEncrypted` is migrated by
  `VaultMigrationEngine`, stripped on settings export, import, and
  `SshGatewayDto.CloneWithoutSecrets()`, checked during gateway credential
  preflight, wiped from dialog inputs on save, and covered by
  `SensitiveLoggingGuardTests`. `SshStartupCommandPolicy` enforces POSIX
  identifier names and single-quote escaping for `SetEnv`, rejects control
  characters/newlines, integrates with
  `ProfileExecutionTrust.CarriesPostConnectPayload` and `ExecutionTrustDescriber`
  so imported profiles display their startup command and variables visibly and
  never auto-execute until `ExecutionConfirmed` is granted, and is stripped from
  shared profiles. `AsciinemaCastPlayerEngine` parses `.cast` v2 files read-only
  within hard size (`50 MiB`) and event (`500 000`) bounds, and
  `AsciinemaPlayerDialog` hardens its WebView2 host via `WebView2Lockdown.Apply`
  with post-load navigation blocked.
- **Post-Phase-7 SSH hardening & Phase 8 boundaries**: outbound HTTP CONNECT /
  SOCKS proxies fail closed (`SshConnectionFactory.BuildConnectionInfo`) and
  suppress client-side DNS `SSHFP` lookups whenever a proxy is active to prevent
  split-horizon or proxy-bypass DNS leaks. Gateway host-key trust prompts and
  diagnostics enforce `SshCryptoPolicy` and `@revoked` parity through
  `SshSessionDiagnosticFactory`. `SshStartupTrustGate` is not a host-key control:
  it only carries the user's approval of a profile's startup command / `SetEnv`
  (`RemoteCommand`) from `ConnectionService` to `SshHandler` (SSH only, not
  SFTP). Native Windows OpenSSH (`ssh.exe`)
  ConPTY mode decides the host key in Heimdall before launching `ssh.exe`: the
  server key is probed with SSH.NET (no authentication) and judged by the same
  rules as the other modes (revoked keys refused, stored multi-algorithm pin
  compared, certificate checked against the trusted-CA rules, otherwise the
  Heimdall host-key dialog). `ssh.exe` then runs with
  `StrictHostKeyChecking=yes`, `CheckHostIP=no`, `UpdateHostKeys=no`, a fixed
  `HostKeyAlias` and `HostKeyAlgorithms` limited to the decided key type,
  against an ephemeral UTF-8 no-BOM `known_hosts` file protected by an
  owner-only Windows ACL (`AclEnforcer.SetFileAcl`) that holds only the decided
  key(s), never the whole store and never `~/.ssh/known_hosts`. `ssh.exe` never
  asks about host keys and refuses any other key. When the probe fails, the
  host's stored pinned keys that have a key blob are used; a legacy pin without
  a blob refuses the connection. Only `ssh-ed25519`,
  `ecdsa-sha2-nistp256/384/521` and `ssh-rsa` host keys are accepted. The file is
  deleted when the session ends (process exit or tab close) and a janitor sweeps
  leftovers. `HostKeyAlgorithms` also covers the matching certificate algorithms
  when the host presented a certificate. Only a Windows build of OpenSSH is used:
  `ssh -V` must report `OpenSSH_for_Windows`, MSYS, Cygwin and Git builds are
  refused, and `PATH` entries that are not fully qualified are skipped. Under
  `StrictModern`, the KEX, cipher and MAC lists are intersected with what the
  installed `ssh.exe` supports (`ssh -Q`) and an empty intersection refuses the
  launch. `IdentitiesOnly=yes` is added when a key file is given. Key,
  certificate and `known_hosts` paths that contain `%`, `${`, a double quote or
  `\'`, or that end with `\`, are refused because `ssh` would expand or
  mis-tokenize them. `SetEnv` needs OpenSSH 7.8 or later (the launch is refused
  otherwise when variables are set); a value containing a double quote, a single
  quote, a backslash or a control character is not sent and a notice says so,
  and `sshd` ignores variables not listed in its `AcceptEnv`.
  Fleet `authorized_keys` revocation (`SshFleetAuthorizedKeysService`) reuses
  symlink/last-key atomic removal guards and neutralizes CSV formulas on export.
  Revocations are serialized per remote host (normalized host name or IP and port,
  the user left out), not per profile; only identical (profile, line, file) selections run
  once, another user or profile on the same address runs its own removal; DNS aliases and a name versus its IP address are not detected. Fleet scan
  and revoke honor "confirm agent signing": the prompt names the profile's host and
  port (never the loopback end of a tunnel), is bound to the operation's
  cancellation token, and operations run one at a time while it is on. Rows whose
  key was not found stay in the list with the reason.
  `.cast` transcript export passes full redaction spans through `TextRedactor`
  fail-closed (refusing export on rule timeout or truncation). Tunnel
  auto-reconnect (`TunnelReconnectPolicy`) is opt-in per tunnel/preset, bounded
  by configurable retry limits (`TunnelAutoReconnectMaxAttempts`), and fails
  closed without retrying on host-key mismatches, revoked keys, auth
  rejections, agent signing declines, or user cancellations. A background
  reconnect never asks about a host key: it dials with a verifier that refuses
  every key not already trusted, so an unknown or changed key stops it and the
  user opens the tunnel again to review the key. Nor does it ever open a
  keyboard-interactive (sign-in) question or an SSH agent signing
  confirmation: the sign-in responder answers nothing (the stored password is
  still sent to a plain password prompt), and with agent signing confirmation
  enabled the signature is refused (a decline, so the attempt moves on and, with
  nothing left to try, stops). The tunnel then stops retrying and is shown
  as Interrupted (state `Degraded`) with a **Reconnect** button; one attempt started by that click
  is the only time those prompts can open. Supervision is keyed by the
  tunnel's tracking key, so `-R` tunnels are supervised too and the loss of one
  tunnel never redials another.
- The opt-in automatic reconnect of an SSH or SFTP session (`SshAutoReconnect`)
  follows the same rule. The connection copy of an automatic attempt is marked
  (`BackgroundConnectGate`, beside the profile, never in its saved data), and
  every handler it reaches, the gateway tunnel and the SFTP companion pane
  included, answers instead of asking: the keyboard-interactive responder
  answers nothing (the stored password is still sent to a plain password
  prompt), agent signing confirmation, when enabled, refuses the signature,
  Heimdall's own Plink password dialog is not shown, and the host key verifier
  refuses every key not already trusted. A changed host key is worded as
  changed, never as a generic failure. The chain then stops (no further
  attempt), and the tab stays with the reason and a **Reconnect** button; the
  click is a normal interactive reconnect, the only time those prompts can
  open. The same holds for the post-connect commands of a profile whose
  approval is missing (its startup command, `SetEnv` variables and
  post-connect steps): an automatic reconnect never asks about them, not even
  after it has connected. When the profile is not approved (its
  `ExecutionConfirmed` flag, or for a shared session the stored approval of
  its current commands) the attempt stops before it connects, the chain ends,
  and the tab says its post-connect commands need confirmation; **Reconnect**
  asks the usual question. In a split pane, unapproved post-connect steps do
  not stop the attempt: the pane reconnects, the steps are not run and the
  status bar says so. A split pane here is a terminal that shares its tab with
  another session, or that was swapped with its SFTP panel; a terminal with
  only its own SFTP panel beside it behaves as a normal tab, where the attempt
  stops as above. The steps run only on the built-in client, so an
  OpenSSH or external-client profile whose only unconfirmed commands are its
  post-connect steps still reconnects; those clients never run the steps.
  Known edge: when the
  built-in client fails and Plink then succeeds with unconfirmed steps, the
  chain stops and Reconnect does not ask. Declining the question is never
  stored, so a later automatic reconnect stops again. Opening the saved
  sessions at launch is not an automatic reconnect and still asks. A
  quick-connect tab is kept the same way. Prompts typed inside a native
  `ssh.exe` or Plink terminal are the program's own and are out of scope. A
  Plink sign-in that would need the password dialog (for example a Pageant
  key with no key file configured) now also stops at "sign-in needed". The
  attempt count of the chain restarts only once the session has reached the
  shell (the first standard output of the remote shell for the built-in client
  and Plink, the first key typed for a native `ssh.exe` or Telnet session), so
  a sign-in refusal that no classifier names cannot be retried without end.

### Host-key fingerprint comparison

`HostKeyStore.Verify` and `HostKeyTrustService.Verify` / `Trust` / `Import`
compare stored vs presented fingerprints with the shared
`HostKeyStore.ConstantTimeEquals` helper, which delegates to
`CryptographicOperations.FixedTimeEquals` after a length-equality guard
that is safe here because OpenSSH host-key fingerprints are fixed at
`SHA256:` + 43 base64 chars. Host-key fingerprints are not secret
(servers publish them, `ssh-keyscan` retrieves them, DNS SSHFP records
expose them) so this is defense-in-depth, not a load-bearing mitigation.
The pattern is local to `HostKeyStore` and should not be copied verbatim
to variable-length secret comparisons.

### known_hosts import - DoS bounds

`KnownHostsParser` enforces two hard caps when consuming externally-supplied
`known_hosts` files:

- **`MaxLineLength = 65 536`** - lines longer than 64 KB are skipped with a
  `MalformedLine` diagnostic; defends against a single giant line forcing a
  large allocation.
- **`MaxFileSizeBytes = 50 MB`** - files larger than 50 MB are refused
  outright with a typed `FileTooLarge` diagnostic. Both the core importer and
  the app-side importer stream via `StreamReader` rather than
  `File.ReadAllText`, and wrap I/O in `try/catch` so locked or unreadable
  files degrade to `FileReadError` diagnostics instead of bubbling
  exceptions to the UI.

### SSH password file lifetime

When an interactive SSH session authenticates with a password, that password is written to a
short-lived file passed to the launcher as `-pwfile`, because the alternative is putting it on a
command line every process on the machine can read. The file used to live until the session ended,
so a secret needed for a handshake could sit on disk for hours.

It is now deleted on the first byte the launcher writes to stdout or stderr - **but only for a
launcher whose `-pwfile` behaviour has been measured**. In PuTTY 0.83, `-pwfile` is handled inside
`cmdline_process_param` while the command line is parsed - one line read, handle closed at once -
strictly before any network activity, so any output whatsoever comes after the password has been
read. Measured on that binary: an unreadable `-pwfile` against an unreachable host reports the file
error immediately, where a readable one against the same host instead spends the full network
timeout.

That measured launcher no longer gets a file at all: its password now goes through a named pipe
in terminal sessions and in tunnels, as described below. Any other launcher still gets the file,
kept for the whole terminal session, or until the port is bound for a tunnel.

That conclusion belongs to that build and to no other. Heimdall lets the user point `PlinkPath` at
any executable, so the launcher is identified by the SHA-256 of its bytes and compared with the
measured build shipped at `Assets/Tools/plink.exe`. A different build may well print something before
it reads the file, so for any other executable - unknown bytes, an unreadable path, any failure at
all - the early deletion is withheld and the file is released at process exit, as before. Nothing is
trusted on a file name, a directory, a version resource or a string printed by `-V`: none of those
says anything about when the file is read.

When the launcher is not identified as the bundled build and a password goes through the file, the
status bar says so once the connection is up: the password stays in a temporary file until the
session ends.

For the bundled build, in terminal sessions and in tunnels, the password no longer goes through a file at all: it is
handed over through a named pipe. The pipe has a random name, a single instance created so that a
process already holding the name makes creation fail, and an access list that allows the current user
only and denies network logons. Heimdall writes the password only after reading the process
id of the client that connected and finding it equal to the launcher it started; any other client, or
no connection within 30 seconds, gets nothing, and the pipe is never offered a second time. A
failure to create the pipe fails the connection: it never falls back to the file. Any launcher that is
not the bundled build keeps the file and the lifetime described above, for terminal sessions and tunnels alike.

Identifying the bytes is not by itself enough to describe **the image that runs**, for two separate
reasons.

The first is timing. The handler can wait on an interactive password dialog, and that wait is
unbounded; a legitimate update landing in that window would hand an unmeasured build the previous
verdict. So the password is resolved in full first, dialog included, and only then is the executable
opened once, hashed from that same handle, and - when it matches - kept open with sharing that
denies writes and deletion until the launch has been issued. Measured on a temporary copy: while
that pin is held the image still starts, while replacing it and writing to it are both refused. The
pin is released as soon as the launch returns, so a later update is not held off for the whole
session.

The second is the path. **An absolute path does not identify a file.** The open handle pins the
file, not the directories named on the way to it: a junction anywhere in the path can be deleted and
recreated pointing elsewhere while the handle is held, and the identical absolute string then
resolves to a different image. This was reproduced, not theorised - with a pinned attested plink
under `...\current\plink.exe`, repointing the `current` junction and launching the same string ran
another executable. `Path.GetFullPath` does not help: the string was already absolute and already
normalised.

So an attested lease also carries the path taken **from the handle itself**, through
`GetFinalPathNameByHandle`, with every reparse point already followed, and that is what gets
launched. Measured: the returned `\\?\`-prefixed form starts the image, and starts the attested one
even after the junction has been repointed. If that path cannot be resolved, nothing is attested:
the connection proceeds on the configured path and the password file waits for process exit.

This is **not** a defence against a hostile binary. Heimdall hands the password to whatever
executable it was pointed at, so an executable chosen to steal it has already won. What the identity
check establishes is narrower: whether a timing conclusion drawn from one measured build may be
applied to the binary actually being launched.

**The exposure is reduced, and the remaining case is narrower than first written here.** Measured
against a live OpenSSH 9.6p1 target whose forced command is `sleep 600` - a session that connects
and then says nothing at all - the launcher still writes `Using username "..."` to stderr as soon
as it has a login name. That reaches the gate through the merged output stream, and the password
file is deleted 93 ms after the connection returns, while the process is still running and process
exit has not fired. A silent remote command is therefore covered.

**A profile with no configured username is now refused rather than left exposed.** The launcher in
that case waits for a login name and writes nothing on either stream - measured: zero bytes after
three seconds, process still alive - so no first byte arrives and the password file would live until
the process exits. Heimdall therefore declines the connection before the password dialog, before any
host-key probe or trust mutation, before the launcher is identified and before the file exists,
telling the user to set a username or connect with a key.

The refusal is limited to connections that would put a password on disk: a stored password, with or
without a key, or neither password nor key, since that path goes on to ask for one. **A profile that
authenticates with a key and no password is untouched** - it never writes the file, so it has nothing
to protect here, and nothing about key-only connections is claimed by this.

**An empty password answer writes no file.** When a session has a user name but no stored password and no key, the password prompt can be answered with nothing, to sign in with Kerberos or a Pageant key. Heimdall then writes no password file and no password is sent. Plink always starts in batch mode (`-batch`), whatever the credentials: it runs on a console nobody can see, so a prompt it cannot answer (a refused key, a wrong stored password, a key passphrase, a second factor, a new password) would otherwise wait forever. In batch mode Plink exits at once and the terminal says why ("Authentication failed." with the reason). The stored password reaches the attested bundled Plink through a named pipe, on Windows, when there is a password to send; the password file, which Plink reads before the batch check, is used only for a launcher that is not attested, such as a custom `PlinkPath`.

Process exit remains the backstop, every path that frees the file goes through one gate so the
deletion runs exactly once, and a launch that fails or is cancelled releases on the spot.

**What remains, and for how long.** Deletion is tied to proof that the launcher has read the file, and
the proof differs by path:

- An interactive session or a tunnel with the attested bundled plink: there is no file. The password
  goes through the named pipe described above, which is closed as soon as the launcher has read it,
  when no launcher connects within 30 seconds, or when the session ends.
- A tunnel with a launcher that is not the bundled build: the file is deleted once the local port is bound,
  which is **not** gated on the attestation above. The window is normally one to four seconds, and up to about thirty.
- **In a terminal session, a custom, unattested plink keeps the file for the whole session**, until the process exits. Pointing
  `PlinkPath` at another executable accepts that exposure. Heimdall warns about it once the session is open: "This Plink could not be verified as the bundled copy: the password stays in a temporary file until the session ends."

If Heimdall is killed or crashes inside one of these windows, the file is left behind in the temporary
folder, owner-only, with the `heimdall_ssh_pw_` prefix (or the legacy `heimdall_pw_` one). At start-up
Heimdall sweeps its own such files older than 10 minutes, and keeps sweeping while any younger one is
still waiting. The age is not lower than 10 minutes because the single-instance guard is per data
root, so a second instance shares the temporary folder, and agent public-key files share the prefix.
Only files owned by the current user are touched.

**Known gap: the sweep schedule stops once a sweep finds nothing waiting.** A long-running Heimdall
therefore does not sweep again until it is restarted. An orphan left by a crash is only reclaimed at
the next start, so it is **never** reclaimed by Heimdall if Heimdall is not started again.

### Imported profiles that run something

A profile from a file can start a program on this computer (local shell executable, arguments, working directory, elevation; a web console's external program; a Citrix ICA file) or type post-connect commands into a session. Import sets `ExecutionConfirmed` to false, and while it is false Heimdall lists every value it would run, the post-connect commands included, as the dialog notice does (for a session whose only such value is a Citrix ICA file, it names that file in one sentence), and asks before running it. Accepting at connect saves the approval, and the default answer, which is also the one taken while Heimdall is closing, is "Do not run". Editing the profile does not change that: the session dialog shows a notice above its tabs listing every such value, the post-connect steps included even for a protocol whose dialog does not show them, and the profile is marked trusted only by the notice's "Allow to run" button followed by Save, or by accepting that prompt. A profile created in the dialog is trusted.

Import also turns off the trust switches of `ImportedTrustFlags` on every
profile it creates, whatever the file says: SSH agent forwarding, SSH X11
forwarding, RDP drive redirection, RDP USB redirection, RDP webcam redirection,
RDP audio capture (microphone) and RDP COM port redirection. The OpenSSH import
reads `ForwardAgent` and `ForwardX11` and turns both off, the import report lists
what was turned off, and an import that replaces an existing profile turns off
only the switches the file would turn on, so a switch the user had already turned
on stays on. `RemoteCommand` and `SetEnv` are kept, but only the
`ExecutionConfirmed` approval above lets them run; an automatic reconnect never
asks for it and stops instead (see the automatic reconnect rule above). NLA is
imported as the file says, but the import preview flags a profile whose file turns
it off. When an `.rdp` file replaces an existing profile and changes its protocol,
host, port, RD Gateway or account, the passwords saved for that host are cleared,
so that a file cannot redirect a stored password to another machine; the import
summary says how many were cleared.

A JSON export carries no secret. When a JSON import replaces a profile, each saved
secret is kept only if what it was given for is unchanged: a password, the
protocol, host, port, account and transport, plus the SSH gateway route (folder
defaults applied, gateway identifiers reconciled), and the RD Gateway for the RDP
one; a key passphrase, the key file; a proxy password, the proxy; a Citrix launch
command, the StoreFront and the application. A saved gateway identifier that named
no gateway on this computer counts as a changed route. Otherwise it is cleared, and
the summary says how many were, Citrix launch commands apart from passwords. A file
in the old raw format, which keeps a key passphrase in the password field, keeps
that meaning.

A remote forward (`RemoteForward`, `ssh -R`) asks the server to open a port that reaches back into this computer, so a profile from a file is gated like the commands above. While `ExecutionConfirmed` is false, Heimdall asks before any remote forward opens, whatever the SSH mode (built-in client, external PuTTY, Plink, native OpenSSH, gateway tunnel), even when the profile carries no command: the question names the server port and the local port it would reach, and when a startup command is pending as well, for a profile of this computer one question lists both, while a shared session is asked about the forward separately. The OpenSSH import keeps the forward and lists it in its preview. Declining connects without the forward and says so in the status bar; accepting records the approval on the stored profile. A shared session is asked at every connection and nothing is recorded. An automatic reconnect never asks: it stops on the forward question, the tab says so, and its Reconnect (an interactive one) asks. The key scan, key rotation and `authorized_keys` tools never open the forward of an unconfirmed profile, and an unconfirmed profile of any other protocol never opens one.

### Subprocess argument hardening

`PlinkTunnelRunner` builds the plink argument list via
`ProcessStartInfo.ArgumentList` (no string concatenation), and the stderr
drain task is **joined** at `Stop()` time before `Process.Kill()`, so the
background reader cannot outlive the pipe it was attached to. The drain
sanitizer (`SanitizeForLog`) redacts password / passphrase single-token
assignments, token / bearer assignments to end-of-line, and `-pw` / `-pwfile`
flags so an unexpected stderr echo from plink cannot leak credentials into
the application log.

### In-app update source and relaunch

The repository the updater checks is a compile-time constant (`UpdateSource`),
not a setting. It used to be a pair of strings in the user's `settings.json`,
unvalidated and shown in no interface: anyone able to write that file could
point the updater at a repository of their own, and the SHA-256 check passed
because it is computed against that repository's own checksum file. SHA-256 is
an integrity control against a corrupt transfer, not an authenticity control;
until the installer is signed, the source is the only authenticity control, so
it is pinned. Asset and checksum URLs taken from the release JSON are refused
unless they are `https` on `github.com`, `githubusercontent.com` or a subdomain
of either.

The detached relauncher runs under Windows PowerShell through an in-memory
bootstrap that re-reads the script under a deny-write handle and verifies its
pinned SHA-256 before executing it. The bootstrap has its own failure path: a
tampered or unparseable script is refused, recorded as a preparation failure,
and the application is relaunched. The script refuses to run the installer
while the application is still running (an installer started over a live
process force-closes it mid-session), passes the installer the directory of
the running copy, and records a declined elevation prompt as a cancellation
rather than a failure. An installer is only offered to a copy the installer
registered in place; a portable archive or an MSI deployment is shown the
release page instead.

Known residual risk, recorded rather than fixed: on the elevated path the
installer runs as administrator from a staging directory the unprivileged
user can write. The installer file itself is held under a deny-write lease
from verification through launch, so it cannot be swapped; a sibling file
planted beside it could still be resolved by the installer's own loader.

The framing this paragraph used to end on was wrong and is corrected here.
"UAC is not a security boundary" does not settle it, because elevation is
chosen only when the install directory is not writable - which is the
per-machine install. When the person running Heimdall is not an administrator,
the consent they see is an over-the-shoulder credential prompt and the
installer runs as a *different, more privileged account*. That is a boundary
Microsoft does service.

Two remedies were measured on 2026-09-07 and both are recorded because their
costs are the reason this stays a residual risk rather than a fix. A DACL
granting only Administrators and SYSTEM is rewritten by its own unprivileged
creator, who owns the directory and keeps `WRITE_DAC` (measured twice
unelevated, against a passing positive control). A `Deny` entry on `OWNER
RIGHTS` does hold - and its real cost is not that it can be bypassed but that
it takes away the updater's own ability to remove the staging directory and
delete its script in the `finally`, which would trade a hardening item for a
directory left behind after every update.

### Remote entries whose type cannot be determined

A listing classifies each remote entry: regular file, directory, symbolic link, pipe, socket, device.
When every one of those tests fails, the entry is reported as **unclassifiable** rather than as a
regular file. That kind is the enum's zero value, so an uninitialised or unmapped value is the
non-transferable one and a forgotten branch fails closed rather than open.

An unclassifiable entry is refused by the application orchestration and by the guarded SFTP path: it
is excluded from the transferable inventory, so it is not uploaded onto, not downloaded, not pasted
and not duplicated, and the SFTP upload guard refuses it explicitly. It is shown with a distinct icon
so it is not mistaken for a file. Renaming remains available, as it does for a pipe or a socket,
because a rename moves a name and neither reads nor writes the object's content.

The exact bound: this covers the SFTP listing's own classification and the FTP listing mapper. On
FTP, a permission string of nine characters is mode-only and carries no type character, so it is not
read as one; a string of ten characters or more does carry one first (the extra character of the
`-rw-r--r--+` ACL and `.` SELinux forms comes last), and a type character this build does not recognise
makes the entry unclassifiable. What this does **not** add is a type guard on the FTP
upload path itself: `EnsureUploadTargetSupported` is still called only from the SFTP browser, so an
FTP upload does not consult the destination's kind at all. That gap predates this change and applies
equally to links, pipes, sockets and devices; it is tracked separately and is not closed here.

The `ls`-based listing used for sudo browsing is unaffected: it already skips any line whose type
character is not one it recognises. Those lines are dropped from the listing entirely; they are not
classified as unclassifiable, and this skip should not be read as producing that kind.

### Opening a link outside Heimdall

Three surfaces hand a URL to the shell: the update banner, from a GitHub release feed; the
terminal, when you Ctrl+click a URL or a hyperlink that the remote host printed; and the diagram
editor, when a cell in a possibly imported file carries a link. All three end at `Process.Start`
with `UseShellExecute = true`, which is the call that lets Windows pick a handler by scheme, so
a `javascript:` or a `file:` reaching it is a handler Heimdall never chose.

One decision stands in front of all three. `ExternalUrlPolicy.TryResolveLaunchable` parses the
string as an **absolute** URI, requires the scheme to be `http` or `https`, and hands back the
parsed absolute form. The shell receives that resolved string, never the text that arrived. Two
consequences worth stating: a relative or malformed URL is refused before parsing succeeds, and
the scheme comparison is ordinal because `Uri` has already lowercased what it parsed.

**The terminal surface is the one that matters most.** Its URL comes from whatever the machine you
are connected to chose to print, so it is the only one of the three whose input an attacker
selects. It was also the surface furthest from anyone's attention: the barrier was found while
looking at the update banner.

The text of a terminal hyperlink can name one address and lead to another. A
plain click therefore opens nothing, and hovering shows the real address: the
user name part is left out, hidden characters are written as codes, and the
address is cut after 300 characters. The recording player shows the address and
opens nothing.

The decision used to be spelled three times, once per site, and the class comment described that
duplication as reusing "the canonical open-url pattern from the views". Repairing one copy would
have left the other two, which is the failure this repository has met more than once. The three
sites now call the one predicate, and each call is pinned by a guard that reads the source,
because none of the three is reachable from a test.

What this does not do: it decides on the scheme alone. A well-formed `https` URL to a hostile host
is launched, as it would be from any browser. Nothing here inspects the destination.

### Pasting into a terminal

Every paste into an embedded terminal (Ctrl+V, Ctrl+Shift+V, Shift+Insert,
right-click, a Paste key) is read and reviewed by Heimdall before anything is
sent. The sequences that open or close a bracketed paste are removed, so a
crafted clipboard cannot leave the paste and have the rest taken as typed
input. Heimdall asks for confirmation first when the text holds a line break,
matches a known destructive command, or holds a control character other than a
tab or a line break. The dialog says how many such control characters there
are, and its preview writes them as codes.

What this does not do: once you confirm, the other control characters are
pasted as they are. Invisible formatting characters (zero width, text
direction) are not looked for. A long preview is cut, and says so. The list of
destructive commands is a list of patterns and misses what it does not
describe. A session opened in external PuTTY has its own window, and a paste
there is not reviewed.

### Cross-endpoint clipboard paste

A paste between two different remote endpoints downloads each source file and puts it on the
destination server. Every node it creates there, file and directory alike, goes through an
**exclusive** primitive: a file is staged and then published with a hard link, a directory is
reserved with `mkdir` without `-p`. Both fail when something already occupies the name, and it is
the server that decides, not the client.

A transport that cannot offer such a primitive does not paste. FTP has no commit-time operation
that fails when the destination exists (everything reduces to a client-side existence check
followed by a rename), so it declines the capability and a cross-endpoint paste into it is refused
**before** any directory is created and before any byte is sent.

That early refusal is decided per transport, not per session. An SFTP session that advertises the
capability but cannot reach its pinned exec channel refuses later, at the first node it tries to
publish: a source file may already have been fetched to a local temporary by then. Nothing is
created or replaced on the destination in that case, and the temporary is removed; what is lost is
the transfer effort, not data.

Reaching that refusal depends on the two panes being recognised as different endpoints, so the
clipboard's endpoint identity is resolved through a dedicated seam that decorators carry, not by
testing the browser's concrete type. A type test answers about the wrapper as soon as the
operations-log decorator is in place, which would give every FTP pane the same empty key and make
two *different* FTP servers look like one endpoint. Distinct FTP endpoints are therefore identified
through the decorator, and a paste between them takes the cross-endpoint path and meets the gate.

An endpoint identity that cannot be determined at all is never treated as a match either. Two
unknown identities are two servers nobody could name, so the paste is routed to the cross-endpoint
path and either publishes exclusively or is refused. Losing endpoint metadata can degrade the
experience; it cannot silently reopen an overwrite.

This closes the cross-endpoint bypass. It does not change the contract of operations that are
genuinely same-endpoint: a rename or copy within one server behaves as it always has.

Directory listings are read live from the destination rather than from what the pane last
displayed, but they are used **only** to pick a name that is not already taken. A listing is not
the authority for anything: it is already out of date the moment it returns. The guarantee comes
from the exclusive reservation of each node, never from a prior probe.

Neither a collision, nor a cancellation, nor an unconfirmed result ever authorises deleting the
source of a cut. A cancellation in particular is not proof that nothing landed: a link or a
directory creation can take effect just before the answer is lost. Heimdall asks for the destination
to be reloaded, and when the session and the listing are still available the refreshed state is what
you see; a refresh that fails changes nothing about the verdict. The source is kept and the clipboard
entry is kept either way, because a failed reload never turns an unconfirmed outcome into a success
and never authorises deleting the source.

Once every node is published and nothing was left out, the source of the cut is
removed. An SFTP or FTP source loses only the files that were copied, then each
copied folder that is empty: a file added during the copy, or a hidden file an
FTP listing did not show, stays with its folder, and the pane says that the
source folder could not be removed. SFTP also keeps a file whose size or
modification second changed before its turn to be removed: it asks the server
for each file again just before the removal, so only a write between that answer
and the removal request, or one that keeps both values, goes unseen. A single
file kept this way is reported as changed. FTP does not compare. A folder
removal cut short (cancel, lost session, time-out) stops the paste with its own
warning, because part of the source may already be gone, and leaves the entry in
the clipboard.

Atomicity is per node, not transactional across a tree. A paste interrupted partway can leave a
partial tree on the destination. This is deliberate: recursively cleaning up a directory the paste
created could delete entries another party added inside it in the meantime.

#### What this does not protect against

The protection targets **accidental concurrency**: two panes, a stale view, a colleague writing in
the same directory at the same time.

It does not establish the provenance of the published content against a malicious actor who has
write permission in the same directory. Staging paths are named, and an attacker able to substitute
the staging entry between two by-name operations can have content published that this client did
not write. Cleanup by name shares that boundary. Nothing here should be read as a defence against a
party who can already write where you are writing.

The tests cover the contract, the wiring and the generated commands. **No real SFTP server is
exercised anywhere in the suite.** In particular, whether a remote `ln` or `mkdir` accepts `--` as
an end-of-options marker is a property of that server's utilities, not something demonstrated here
and not a universal guarantee. A utility that rejects these forms makes the command fail, and the
caller refuses: there is no fallback to a primitive that could replace the destination.

### Unsaved remote edits kept on this computer

When a file pane is torn down while its built-in editor holds changes you did not save and did not agree to discard (a reconnect, a workspace lock, a Windows sign-out or shutdown), Heimdall keeps the text so it is not lost with the session. A sign-out or shutdown keeps the text of every open editor before the application ends.

- **The store is encrypted for your Windows account.** The text, the file name and the path are protected with DPAPI in the current-user scope, with a purpose entropy specific to this feature. The folder and each file carry a single access entry, for the current user, and nothing else: no Administrators, no SYSTEM. Entries are deleted after 7 days.
- **Released external-editor copies are watched only while the application runs.** A copy kept in its marked temporary folder because its editor window may still be open (its pane was reconnected or closed, the workspace locked, or the file re-opened) is watched while Heimdall runs, and a later save in that window is stored encrypted in the same store, in one entry per copy that the next save replaces. Nothing is sent to the server. A save made after Heimdall exits, or in a copy released by an earlier run, stays plain text in the marked temporary folder until the first start after 7 days removes it.
- **The fallback copy is not encrypted.** When the store cannot be written, a copy is written in the editor's temporary folder instead, readable only by the current user by the same single access entry, in the file's own encoding. It is plain text. The sweep at the next start removes it once it is at least 24 hours old.

Residuals, stated plainly:

- A crash or a kill of the process loses the text: nothing is written until a teardown or a sign-out runs.
- A crash dump of the process may contain the text, and strings held in memory cannot be zeroed.
- An access list never stops an administrator. Offline, only DPAPI protects the stored text, and the fallback copy is not protected by it at all.
- When the data folder is not on NTFS, or is a portable folder whose volume does not keep access lists, the store fails and only the unencrypted fallback copy is used.
- Storage Sense or a cleanup tool may delete the temporary copy before the 24 hours are over.
- Closing the application from the Windows Restart Manager or an installer goes through the same sign-out path: the text is kept the same way, with the same limits.
- A sign-out keeps what each editor holds at that moment, with a short time budget: an editor that is reached after the budget is spent is not kept.

### Masked copy of terminal output

**Copy output, secrets masked** (Ctrl+Shift+M) copies the text of a terminal session after pattern-based masking, so it can be pasted into a ticket or a chat. It runs entirely on the machine: no network, no outside service, nothing written to disk. It fails closed: if a rule times out, nothing is copied, and the text reaches the clipboard only when you press **Copy** in the preview. The rules are patterns and miss what they do not describe (user names, paths, a password typed where no prompt precedes it); session logs are not masked.

### Macro recording and startup environment variables

A recorded macro stores what you typed, so two protections apply.

- **Password prompts are not recorded.** The remote shell turns echo off without telling the client, so Heimdall reads the prompt instead: when the line being written ends with a password prompt (`password`, `passphrase` and their French, German and Spanish equivalents, with an optional `for <user>`), what you type is left out of the macro until you press Enter, Ctrl+C or Ctrl+D. Input typed while a command is still running is held, and released one line per fresh shell prompt: a prompt is a line that starts after the command was sent, ends in `$`, `#` or a heavy angle followed by a blank, and has no password word on it (`%` and `>` count only when the line on screen when you started recording ended with them). A line on screen that is not a shell prompt taints the hold, and a tainted hold drops what it holds at the next prompt; a password prompt drops it at once. Nothing is ever recorded on a timer, and typeahead still held when you stop the recording is dropped. One guard covers the embedded SSH client, native `ssh.exe` and Plink.
- **The macro file is owner-only.** Macros are saved through the restricted writer: the macros folder and each file are readable only by the current user, Administrators and SYSTEM, and a save replaces the file atomically. A file saved by an earlier version keeps its old permissions until the macro is saved again, and a macros folder created by an earlier version keeps its existing permissions (the folder is restricted only when Heimdall creates it).
- **Startup environment variables reach the shell on a space-prefixed line.** The embedded SSH client types the `export` line with a leading space, which bash (`HISTCONTROL=ignorespace` or `ignoreboth`) and zsh (`HIST_IGNORE_SPACE`) leave out of the shell history. The SSH env channel is **not** used yet: the SSH library in use does not expose that request, so the embedded client always takes the space-prefixed line. Native `ssh.exe` already passes `SetEnv` through the protocol; Plink sends no variables.

Residuals, stated plainly:

- Accepted costs of that rule, which fails closed by design: right-hand prompts (powerlevel10k one-line, fish right prompt, starship right format, zsh `RPROMPT`) and any prompt that does not end in `$`, `#` or the character the recording started on are not recognised, so after the first Enter nothing more is recorded. Typeahead echoed during a long command, and input in vim, a REPL or any program Heimdall does not recognise, is dropped. After a tainted drop the recording may run one prompt behind. A password typed ahead that runs as a shell command (a cached `sudo`) cannot be detected.
- A no-echo prompt that has no prompt word (a PIN, `read -s -p "Secret?"`) is not detected, and what is typed there is recorded when the prompt appears with no Enter pressed since the last shell prompt; a PIN prompt that appears while a command is running taints the hold and is dropped.
- A prompt line that contains a password word (for example a current directory such as `~/.password-store`) is never recognised as a shell prompt.
- Typed-ahead lines dropped as tainted can still run in the shell after the prompt; if one of them asks for a password, what is typed between the shell prompt and that password prompt is recorded.
- An output line that ends like a shell prompt (`$`, `#` or the character the recording started on, followed by a blank, with no password word on it) counts as one, so what is typed after it is recorded.
- A shell that keeps space-prefixed lines in its history (bash without `ignorespace`, zsh without `HIST_IGNORE_SPACE`) still records the `export` line.
- The `export` line is echoed by the remote terminal, so it stays in the scrollback, in an automatic session transcript and in a `.cast` recording that is running at connect time.
- With native `ssh.exe`, `SetEnv` values appear on the local command line of the `ssh.exe` process.

## Security testing

- Unit tests for TOFU verification:
  `tests/Heimdall.Ssh.Tests/HostKeyStoreTests.cs` and
  `tests/Heimdall.Ssh.Tests/IHostKeyVerifierIntegrationTests.cs`, including
  an anti-deadlock regression test that runs the host-key callback under a
  single-threaded `SynchronizationContext` with a slow verifier and asserts
  the callback returns under 50 ms.
- Trust service orchestration and known_hosts round-trip:
  `tests/Heimdall.Ssh.Tests/KnownHostsImportExportTests.cs`.
- SSH agent protocol and IPC: `tests/Heimdall.Ssh.Tests/OpenSshAgentProtocolTests.cs`
  (pure protocol encoding/decoding) and
  `tests/Heimdall.Ssh.Tests/OpenSshPipeAgentTests.cs` (named-pipe transport
  using a GUID-suffixed test pipe, independent of the real Windows OpenSSH
  Agent service).
- Local bind retry helper:
  `tests/Heimdall.Ssh.Tests/TunnelManagerStartRetryTests.cs`, including a
  test that holds a real TCP port via `Socket.Bind` and confirms the retry
  helper still fails closed with `AddressAlreadyInUse`.
- `TunnelManager` characterization tests and gateway-aware reuse identity:
  `tests/Heimdall.Ssh.Tests/TunnelManagerTests.cs` and
  `tests/Heimdall.App.Tests/TunnelReuseIdentityTests.cs`.
- Plink fail-closed decision coverage:
  `tests/Heimdall.App.Tests/PlinkFailClosedTests.cs`.
- Pageant `SECURITY_ATTRIBUTES` factory and self-only SDDL builder:
  `tests/Heimdall.Ssh.Tests/PageantClientTests.cs`
  (`BuildSelfOnlySddl_*`, `CreateSelfOnly_ManyAllocations_DoNotLeakOrThrow`).
- Constant-time fingerprint compare:
  `tests/Heimdall.Ssh.Tests/HostKeyStoreTests.cs`
  (`ConstantTimeEquals_*`).
- Mid-session security event dispatch and shell teardown:
  `tests/Heimdall.Ssh.Tests/SshSessionFailureDispatcherTests.cs` and
  `tests/Heimdall.Ssh.Tests/SshShellSessionTeardownTests.cs`.
- Stderr secret redaction:
  `tests/Heimdall.Ssh.Tests/PlinkTunnelRunnerTests.cs`
  (`SanitizeForLog_RedactsBearerToEndOfLine`,
  `SanitizeForLog_RedactsTokenToEndOfLine`,
  `SanitizeForLog_RedactsSingleTokenPassword`,
  `SanitizeForLog_RedactsPlinkCredentialFlags`).
- known_hosts DoS caps and graceful I/O degradation:
  `tests/Heimdall.Core.Tests/Ssh/KnownHostsParserTests.cs` and
  `tests/Heimdall.Ssh.Tests/KnownHostsImportExportTests.cs` plus
  `tests/Heimdall.App.Tests/KnownHostsImporterStreamingTests.cs`
  (`ImportFile_OversizedFile_RejectedWithoutThrowing`, line-too-long cases).
- SFTP sudo escalation, remote-edit host-key rotation, and upload task
  lifecycle:
  `tests/Heimdall.App.Tests/IsPermissionDeniedTests.cs`,
  `tests/Heimdall.App.Tests/RemoteFileEditorRotationTests.cs`, and
  `tests/Heimdall.App.Tests/RemoteFileEditorTaskTrackingTests.cs`.
- Sudo command construction and external editor launch hardening:
  `tests/Heimdall.App.Tests/SudoUploadCommandsTests.cs` and
  `tests/Heimdall.App.Tests/ResolveEditorPathTests.cs`.
- FTP parser, host/port validation, and cleartext-warning coverage:
  `tests/Heimdall.App.Tests/FtpBrowserParsingTests.cs` and
  `tests/Heimdall.App.Tests/FtpHandlerValidationTests.cs`.
- Shell-injection regression tests: `InputValidator` coverage in
  `tests/Heimdall.Core.Tests`.
- RDP file generation sanitization:
  `tests/Heimdall.Rdp.Tests/RdpFileGeneratorTests.cs`.
- CI enforces: build with zero warnings under `TreatWarningsAsErrors`,
  `dotnet format --verify-no-changes`, the blocking test lane (the suite minus
  the cases marked `CIUnstable` or `RequiresDesktop`, which run in two further
  lanes that report their failures without turning the run red), JSON locale
  parity (every catalogue holds exactly the English key set, currently 7,800+
  keys each), and an informational `dotnet list package --vulnerable` scan.
- Dependency scan for manual review: `dotnet list Heimdall.slnx package
  --vulnerable --include-transitive`. CI emits warnings but does not gate on
  vulnerability results, since advisories occasionally include false
  positives or entries without an upgrade path.

