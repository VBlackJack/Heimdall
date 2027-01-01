<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Feature Reference

*Also available in French: [fr/FEATURES.md](fr/FEATURES.md).*

The complete catalogue of what Heimdall does, protocol by protocol. If you are looking for how to get started instead, read the [User Guide](USER-GUIDE.md); for the short version, the [README](../README.md).

---

## Features

### Remote Desktop (RDP)
- Embedded sessions via ActiveX MsTscAx in a tabbed interface
- External sessions via mstsc.exe with credential autofill (withheld when NLA is off: mstsc then checks no server, so it asks for the password itself and a notice says why) - the generated `.rdp` honors the per-server resolution profile, and Auto mode now matches embedded Auto with Smart Sizing, windowed launch, single-monitor mode, and primary working-area dimensions (`ae0dd70`)
- **One-shot mode override**: right-click any RDP profile -> *Connect with...* to launch in embedded or external mode for a single session, leaving the saved profile untouched. Forced sessions show a discreet `(forced embedded/external)` tab-title suffix
- Dynamic resolution resize with stabilization guard
- Per-server resolution profiles: Fit Window, Fixed, Smart Sizing, and Multimon, with a per-profile **Selected monitors** picker in Multimon mode (empty selection = use all monitors, backward-compatible with existing profiles) and connect-time topology validation that falls back to single-monitor mode when the host cannot honor the saved selection (`2e9b938`)
- Fit Window mode scales the remote desktop to the host area with Smart Sizing enabled by default, eliminating native Win32 scrollbars on real Windows RDP targets; use Fixed mode for pixel-perfect native rendering
- Automatic DPI scale tracking via `IMsRdpExtendedSettings` with `Window.DpiChanged` updates
- **Mode-aware Resolution menu and toolbar button**: the menu starts with an `Active mode: <mode>` header (showing `Fixed (1920×1080)` when applicable) and the toolbar button glyph changes per mode (Auto / Fit / Smart / Fixed / Multimon)
- Tab context-menu resolution submenu with presets, Match Window, Custom, and Save as default - same `Active mode` header as the toolbar menu
- Letterboxed fixed-resolution rendering when Smart Sizing is disabled - the active RDP region is materialized by a 1px border, with surrounding bands rendered in the theme `SurfaceBrush` (the `WindowsFormsHost` is pinned to the exact region so the Win32 HWND no longer bleeds the system-gray default through the letterbox), and a first-letterbox hint badge fades out after a few seconds
- Fullscreen UX with a high-contrast exit chip plus F11, Esc, and Ctrl+Shift+F11 escape paths; a size chosen in the Resolution menu or fixed by the profile is kept when you enter or leave full screen
- Aspect ratio management (Stretch, 16:9, 4:3, 21:9) and anti-idle prevention
- Full redirection surface: clipboard, drives, printers, COM ports, smart cards, webcam, USB, audio
- **Auto-collapsed redirection indicators**: by default the toolbar status zone hides redirections that are off and surfaces them through a discreet `+N` expand chip; opt-in `RdpRedirectionIndicatorsAlwaysExpanded` setting keeps the legacy "show all" behaviour
- **SendKeys System shortcuts**: in addition to Ctrl+Alt+Del / Win / Alt+Tab / Ctrl+Esc / PrtSc / Esc, the SendKeys menu now includes `Win+L` (lock workstation), `Win+D` (show desktop) and `Win+E` (file explorer) for quick admin tasks
- **Edit profile always reachable from the reconnect overlay**: every disconnect code (network, transient, security) keeps the `Edit profile` button visible so users can tweak resolution, gateway or multi-monitor without closing the overlay first
- Credential autofill for CredUI dialogs (EnumThreadWindows + UI Automation), with Debug broker-window diagnostics limited to metadata such as title, handle, PID, and process name; credential fields are never logged (`1d7c78c`)
- **Honest external-launch state**: when an external mstsc client is spawned, the session shows up in warning color with a dedicated *External client launched* status, signalling that Heimdall cannot directly observe the remote session beyond the launch itself
- **Unified RDP import**: `.rdp` files dragged onto the main window or imported from `Settings > General > Settings file & import` go through the same preview/conflict resolution flow; replacing an existing profile keeps every field the file cannot carry (fixed resolution, post-connect steps), but clears its saved passwords when the file changes the host, the port, the RD Gateway or the account, so that a password never goes to another machine, and the import summary says how many to enter again; the import reads the keys the Remote Desktop client itself writes when it saves a file (`redirectdrives`, `domain`, COM ports, microphone, console session, compression, bitmap cache, auto-reconnect, USB, camera, dynamic resolution); drive, USB, webcam, microphone and COM port redirection are turned off on every imported profile and listed in the import summary, and the preview flags a file that turns NLA off
- **Performance**: COM pre-warm at startup, DNS pre-resolution on server selection, per-server experience flags (wallpaper/themes/animations), UDP transport probe suppression for firewall-heavy environments (the Remote Desktop client exposes no way for an application to force TCP; what this removes is the probe that times out when UDP is dropped)

### SSH Terminal
- Embedded terminal via WebView2 + xterm.js (full VT100/xterm rendering)
- Pipe mode transport for correct arrow keys, colors, and escape sequences
- Under a very large output the terminal on screen drops the oldest waiting output (past 16 MB) and writes a line saying so; the session transcript and the `.cast` recording are fed before the screen and keep everything
- **Multi-agent support and active management**: Pageant (PuTTY), Windows OpenSSH Agent (named pipe `\\.\pipe\openssh-ssh-agent`), and `gpg-agent` (when enabled with Pageant compatibility) behind a common `ISshAgent` abstraction. User-configurable priority and lookup timeout (`Settings > SSH & SFTP > Connection`, 250-15000 ms for slow hardware tokens such as YubiKey). RSA keys negotiate SHA-2 automatically so modern servers with `ssh-rsa` disabled still accept cached agent keys. Mutable agents (`IMutableSshAgent`) also support loading keys with an optional TTL, removing individual keys, clearing all loaded keys, and inspecting every loaded identity with matched SSH profiles in the live **Loaded SSH Agents** panel of the SSH Key Auditor.
- **One agent key per session or gateway**: the session dialog (SSH/SFTP credentials card) has an `Agent key` list and the gateway dialog an `SSH Agent Key` list. The default, `Any key (default)`, offers every key of the agent, while agent key memory prioritizes the last accepted key per host. A chosen key limits the SSH terminal, SFTP sessions, SFTP side panel, or configured gateway hop to that key; a gateway that names a key is not tried again through Plink. A key loaded in no agent Heimdall is set to use is refused, with its SHA256 fingerprint in the message and no fallback, and before any prompt for a session. The choice is local: shared session files do not carry it, an import never takes it from a file (a JSON import that replaces a profile with the same destination keeps the choice made here) and the settings export leaves it out. Sessions that go through Plink need the key in Pageant, of a type Plink can be limited to, with no key file on the session and the Plink shipped with Heimdall. With agent forwarding on, the remote host can still use every key of the agent.
- **Separate key passphrase field and OpenSSH user certificates (`-cert.pub`)**: distinct from the login password, both persisted encrypted. Enables key-with-fallback-password workflows without the field ambiguity of legacy setups. Both SSH profiles and SSH gateways (`GatewayDialog`) support OpenSSH user certificates (`CertificateFile` / `-cert.pub`) with automatic sibling `<key>-cert.pub` detection, proactive non-blocking expiry and not-yet-valid alerts on SSH/SFTP/gateway connect (expired, not yet valid, or <= 30 days remaining), per-gateway cryptographic policy overrides (`SshCryptoPolicy`), fail-closed outbound HTTP CONNECT / SOCKS4 / SOCKS5 proxy support (suppressing client-side DNS SSHFP lookups while active), and OpenSSH config import/export (export writes `ForwardX11`, `RemoteCommand`, and `SetEnv`; import reads `ForwardAgent` and `ForwardX11` and turns both off; of these directives, only `RemoteCommand` and `SetEnv` wait for the `ExecutionConfirmed` approval, as does an imported `RemoteForward`).
- **OpenSSH config import, `Include` expansion, and export**: single-hop and multi-hop `ProxyJump` chains (`ssh://` URIs and bracketed IPv6 addresses included) auto-map to Heimdall's gateway model with `ParentGatewayId` links, and `OpenSshConfigParser.ParseFile` safely expands recursive `Include` directives with globbing (bounded by depth, file count, size, cycle, traversal, symlink, UNC, `Host`/`Match` scope reset, and `Match`-scope guards). `HostName %h.domain` expands `%h` to the alias as OpenSSH does; `Keyword=value` syntax is read, and a directive repeated inside one `Host` block keeps its first value. What Heimdall cannot carry over is reported in the import preview rather than silently mis-imported: a `ProxyCommand`, a `%` token in `ProxyJump`, a `ProxyJump` it cannot parse, a route longer than 32 jump hosts, a jump-host cycle and a jump host given by a pattern block such as `Host *.corp` each leave the host listed but unticked, with a warning naming it: ticked by hand, it is imported as a direct connection, without its jump host, or, when its own block also names one, through that one; a host whose jump host has a `HostName` Heimdall cannot expand is skipped with a warning, never imported direct; a jump host's own `ProxyJump` or `ProxyCommand` is not followed: the hop is imported flat and the preview warns (naming the target, the jump host and its parent gateway) so the parent gateway can be added by hand. A later `Host` line that names a host again and gives it a jump host leaves it unticked in the same way. A jump host set inside a `Match` block is only reported: the hosts it applies to stay ticked and are imported without it. Precedence follows OpenSSH: the first value obtained for a keyword wins across the matching `Host` blocks in file order (a `Host *` block counts at its position, so one written before a specific block overrides it), directives before the first `Host` apply to every host, and `LocalForward` lines accumulate. A dropped or narrowed forward, a refused `Include` and a key path that keeps a token Heimdall does not expand (such as `%d`) are reported too. A `RemoteForward` is imported only when it listens on a port and targets a loopback host and port (Heimdall's remote forward always lands on a local loopback port); a forward to another host, a unix socket, or a one-argument dynamic form is reported in the import preview and not imported, and only the first usable `RemoteForward` of a host is kept. **Generate All from Heimdall**, in the SSH Config Generator, exports Heimdall profiles and gateways back to standard OpenSSH config syntax (`SshConfigExporter`): each host is written with the gateway, user, key and port it inherits from its folder, and a `# WARNING:` comment above a host names what the file cannot express (a gateway that no longer exists, an outbound proxy, an environment variable or a remote command that had to be left out). Saved passwords and key passphrases are never written. In the `Host` names, characters that would change a `ProxyJump`, such as `@` or `:`, become a hyphen.
- **Direct SSH session port forwards (`-L`/`-D`/`-R`), hot forwarding, preset/profile promotion, and Tunnel Panel visibility**: SSH sessions support attached local (`-L`), dynamic SOCKS5 (`-D`), and remote (`-R`) port forwards on both SSH.NET and Plink/PuTTY paths. Live SSH.NET sessions can also hot-add (`-L`/`-D`/`-R`) or individually close session-bound forwards from the session header and Tunnels panel without reconnecting, and any live session or gateway forward can be promoted from the Tunnels context menu (**Save as preset / profile**) directly into the owning local SSH profile or saved tunnel presets. Direct local forwards (`-L`) can be authored directly in the server dialog's multiline editor with inline validation. The session dialog shows the SOCKS5 proxy and remote forward fields when the session uses a gateway, and also without one when the session was saved with such a forward, so it can be changed or removed. An emptied SOCKS5 port means no proxy and an emptied `Remote port (server)` means no remote forward; an emptied `Local port` of the remote forward means the same port as on the server.
- **Drag-and-drop SFTP upload onto SSH terminals**: dropping local Windows files onto a connected SSH terminal uploads them into the current working directory (validated from OSC 7 or the companion SFTP pane, defaulting to `~`) after explicit destination confirmation and non-destructive overwrite checks.
- **Native Windows OpenSSH (`ssh.exe`) ConPTY backend (opt-in)**: selectable globally (`Settings > SSH & SFTP`) or per SSH profile (`SshMode`) to launch Windows OpenSSH (`ssh.exe`) inside a ConPTY session after Heimdall has decided the server's host key itself (a no-authentication probe, then the same revocation, stored-pin, trusted-CA and host-key dialog rules as the other modes; `ssh.exe` never prompts about host keys). `ssh.exe` runs with `StrictHostKeyChecking=yes` against an ephemeral owner-only ACL `known_hosts` file holding only the key(s) Heimdall decided (never `~/.ssh/known_hosts`), limited to `ssh-ed25519`, `ecdsa-sha2-nistp256/384/521` and `ssh-rsa`, and with explicit capability notices when direct SSH.NET features are unavailable. Only a Windows build of OpenSSH is used (`ssh -V` must report `OpenSSH_for_Windows`; MSYS, Cygwin and Git builds are refused). Under `StrictModern` the KEX, cipher and MAC lists are limited to what the installed `ssh.exe` supports, `IdentitiesOnly=yes` is added when a key file is given, paths that `ssh` would expand (`%`, `${`, quotes, trailing backslash) are refused, and `SetEnv` needs OpenSSH 7.8 or later (values with quotes, backslashes or control characters are not sent; `sshd` ignores variables not in its `AcceptEnv`).
- **OpenSSH host certificates, interactive PKI policies, DNS SSHFP, and multi-algorithm host keys**: supports OpenSSH v01 host certificates (`@cert-authority` auto-trust with CA signature, exact principal, validity, and `CriticalOptions` verification; hard rejection with no TOFU fallback when a certificate signed by a trusted CA is invalid, expired, or tampered; the stored key or the prompt decides when it names no single host) and fail-closed `@revoked` enforcement across certificate, CA, subject-key fingerprints, hashed entries, and Plink paths (including multi-algorithm pinned keys). Direct TOFU host-key prompts run a non-blocking advisory DNS `SSHFP` check (RFC 4255/6594/8709, configurable via `Settings > SSH & SFTP > Trusted host keys`, reporting DNSSEC AD flag and loopback vs network resolver without ever auto-accepting). `Settings > SSH & SFTP > Trusted host keys` lets users add and remove `@cert-authority` and `@revoked` rules directly (from a `SHA256:` fingerprint or OpenSSH public key line), persists policies and multi-algorithm host keys across restarts, and supports per-algorithm revocation.
- **Cryptographic policies, native zlib compression, FIDO2 security-key UX, agent sign confirmation, and live diagnostics**: configurable `SshCryptoPolicy` (`Standard`, `StrictModern` SecNumCloud/ANSSI stripping weak SHA-1/CBC/3DES/RC4/Blowfish/DSS/`ssh-rsa` algorithms, or `LegacyCompatible`) globally, per profile, and per gateway (with explicit notice when a `StrictModern` session runs through Plink/PuTTY), native SSH.NET `zlib@openssh.com` transport compression, fail-closed opt-in per-sign SSH agent confirmation for the built-in SSH client (`Settings > SSH & SFTP > Connection`; plink sessions and the plink retry of a single SSH gateway that names no agent key, external PuTTY and `ssh.exe` are signed by the agent without it), a 30 s wait for every agent signature (confirmation or hardware touch) and live status prompts for FIDO2 (`sk-*`) keys and certificates, and a toolbar diagnostics button displaying the negotiated KEX, cipher, MAC, compression, and host-key algorithm with post-quantum hybrid KEX highlight and weak-algorithm warnings.
- **SSH terminal search, scrollback, bell, configurable highlights, opt-in OSC 52, OSC 133 prompt marks & long-command alerts, `RemoteCommand`/`SetEnv`, asciinema `.cast` v2 recording & enriched built-in replay, and health monitor**: configurable scrollback buffer, case-sensitive and regex terminal search, background-tab bell indicator, customizable real-time regex log highlight rules in Settings (with ReDoS static guards and a live toolbar toggle), opt-in write-only OSC 52 remote-to-local clipboard support (reads always blocked, 128 KiB cap), OSC 133 shell prompt marks with `Ctrl+Shift+Up`/`Down` command jumping, Shift+right-click masked copy of the last command's output, and completion duration + background bell alerts for long-running commands (>= 10 s), validated SSH startup commands (`RemoteCommand`) and POSIX `SetEnv` environment variables (gated by `ExecutionConfirmed` on imported profiles; an OpenSSH import reads `ForwardX11` but turns it off), one-click asciinema v2 (`.cast`) session recording with optional timestamp-preserving fail-closed secret redaction and a built-in read-only xterm.js `.cast` v2 replay player (async load, play/pause, speed `0.5x`-`4x`, `<= 2s` idle cap, timeline seek, OSC 133 command chapters, ANSI-stripped text search, and fail-closed masked transcript export; a visible selection in the player is copied with right-click or Ctrl+C), and a server health side panel with CPU, memory, swap, disk, uptime, load average, network RX/TX throughput, and configurable poll interval (5-300 s).
- **SSH Key Generator v2, Key Auditor, Remote & Fleet `authorized_keys` Manager, Guided Key Rotation, Batch Server Audit with drop-in hardening & drift tracking, and Offline Fleet Compliance**: generates Ed25519, ECDSA (P-256, P-384, P-521), and RSA key pairs in OpenSSH (`openssh-key-v1` with `bcrypt`), PKCS#8 PEM, and PuTTY PPK v3 (`Argon2id` + `aes256-cbc` + `HMAC-SHA-256`) formats, deploys public keys to remote hosts (`ssh-copy-id`, including through SSH gateways, external vault credential lookup, and directly from any SSH profile's context menu), manages remote `~/.ssh/authorized_keys` entries over a single SSH connection (list, add with OpenSSH options, atomic symlink-safe remove with last-key lockout protection), searches and selectively revokes keys across all saved SSH profiles with CSV/Markdown export (`SshFleetAuthorizedKeysDialog`), rotates SSH profile keys safely in 6 phases (generate -> deploy with the restrictions of the old key, or stop when they cannot be copied safely -> isolated new-key-only verify -> ask about other profiles and gateways using the old key -> save profiles -> atomic symlink-safe old-key cleanup), audits OpenSSH keys, FIDO2 (`sk-*`) keys/certs, and PuTTY PPK v2/v3 files, manages active SSH agent identities, runs batch cryptographic fleet audits (`Audit SSH Fleet`) across all saved SSH profiles with ready-to-deploy `sshd_config.d/00-heimdall-hardening.conf` generation, persisted baseline drift comparison, and HTML/CSV export in **SSH Server Audit**, and scans local SSH profiles, gateways, certificates, and pinned host keys offline in the **SSH Fleet Compliance** panel with CSV export. The `authorized_keys` managers inspect the files the server really reads: the effective `AuthorizedKeysFile` setting, read with an unprivileged `sshd -T` run (never `sudo`) when possible, otherwise `~/.ssh/authorized_keys` and `~/.ssh/authorized_keys2`. The inspected files are shown in the single-host dialog, in the fleet grid and in the CSV/Markdown exports, and a revocation only claims what it inspected. Adding a key that is already present with other options offers to replace the existing line with the restricted one (the old copies in other inspected files are removed afterwards); a line that holds a byte that is not valid UTF-8 can be removed with an explicit, confirmed "remove every line with this key"; cancelling the fleet last-key warning cancels the whole revocation. Keys that come from `AuthorizedKeysCommand` are not inspected. A non-root `sshd -T` usually fails (the host keys and, on RHEL, the sshd configuration are readable by root only), so for a non-root login the default-file fallback is the common case and the dialogs say so.
- SSH keepalive heartbeat (prevents TMOUT disconnects); the shell-level reset fires only into an idle SSH shell, never into a half-typed line, a local or WinRM terminal, or a macro recording
- User-confirmed TOFU host key verification with persistent fingerprint pinning; trust decisions resolved *before* `Connect()` via a dedicated pre-authentication probe - SSH.NET's `HostKeyReceived` callback never performs async work or UI dispatch
- Fail-closed host-key enforcement for SSH.NET and Plink fallback paths, including `HostKeyUnavailable` when a pinned gateway key cannot be resolved without falling back to PuTTY/Plink's cache
- Gateway-aware tunnel reuse includes endpoints, accounts, stored credentials and agent preference. Connection-affecting edits open a fresh tunnel; display-name changes preserve sharing.
- Multi-gateway tunnel chaining with circular dependency detection. The parent gateway pickers offer only parents that keep every chain resolvable, with **None (direct connection)** first; a save whose new parent another open window has meanwhile turned into a loop keeps the stored parent and names the gateway in a warning
- The gateway dialog clears a stored password or key passphrase with its own **Clear** button, as the server dialog does; an empty box still keeps what is stored
- **Test route** from the gateway add/edit dialog: preview every ancestor, test SSH authentication at each hop, optionally confirm a destination TCP port, and copy an anonymized report with durations and next actions. Each step gets the per-hop connect timeout a real tunnel gives (15 s), and a destination the gateway's SOCKS reply refuses, or a reply it cannot read, is a failure. Tests use existing trusted host keys and trusted certificate authorities, can be cancelled, and do not save the form or disturb existing tunnels
- Dynamic tunnel port allocation with bounded retry on bind-race (`AddressAlreadyInUse`)
- Tunnel ref-counting (shared tunnels survive individual session close, and a failed reconnect of one split pane)
- A Plink tunnel whose plink exits before opening its port (refused sign-in, unreachable gateway, changed host key) fails at once with plink's own last line instead of waiting out the port check; a plink process (tunnel, interactive session or host key probe) ends with Heimdall, even after a crash
- Terminal resize via SSH window-change request (public `ShellStream.ChangeWindowSize` API, no reflection)
- X11 forwarding with automatic X server detection and auto-start; when no X server is available the session says so in its status text and launches without forwarding. The managed VcXsrv keeps host access control on
- Clipboard pastes into the terminal go through xterm's own paste path (bracketed paste when the shell enabled it, CR+LF folded), and every way to paste (Ctrl+V, Ctrl+Shift+V, Shift+Insert, right-click, a Paste key) reaches the same paste guard. The guard removes the sequences that open or close a bracketed paste, and asks first for multi-line text, dangerous commands and control characters, which its preview writes as codes
- Terminal copy gestures follow the Windows Terminal style: selecting text no longer copies it, and right-click or Ctrl+C copies a selection you made that is still visible on screen (the selection is then cleared); with no such selection, right-click pastes and Ctrl+C interrupts the shell as usual. Ctrl+Shift+C always copies; Ctrl+V, Ctrl+Shift+V and Shift+Insert paste; Shift+right-click opens the Heimdall menu. A short "Copied" indicator appears after a copy by right-click, Ctrl+C or Ctrl+Shift+C. In a program that uses the mouse (tmux, vim, htop), select with Shift+drag: the text stays selected until it is copied, and the right click copies it. The **Copy text as soon as it is selected** setting (Settings > Terminal, off by default, applies to terminals opened after the change) restores the previous behaviour: selecting copies at once, right-click pastes and Ctrl+C always interrupts
- Links in the terminal open only with Ctrl+click, and only `http` and `https` addresses. Hovering a hyperlink shows its real address, since its text can say something else. In the recording player the address is shown and nothing opens
- A copy that does not reach the clipboard is said on screen in the terminal and in the recording player, and a terminal selection larger than 1 MiB is refused with a message
- The PTY opens at the size the terminal already reported, on both the SSH.NET and the plink transport, instead of 80x24 until the first resize
- The Plink fallback refuses, with a localized message, a profile that needs a SOCKS proxy or a reverse forward it cannot provide, instead of opening a plain local forward and reporting success
- A keyboard-interactive server that asks for a second factor after the password gets an honest failure naming the unanswered question, not a rejected password
- The stored password never answers a question that names a one-time code, and is not offered again once the server has accepted it as a first factor; in the embedded terminal such a question is asked of the user, in a dialog that quotes the server's sanitised text as the server's own
- An unresponsive host fails after the 15-second connect timeout; the two minutes left for answering a question start once the server has answered
- Structured failure codes, one per cause, each with a localized error message
- Typed mid-session security events distinguish host-key attacks from ordinary disconnects and suppress SSH auto-reconnect on MITM signals
- Auto-reconnect overlay on unexpected disconnect (SSH and RDP)
- In split panes and quick-connect tabs, the SSH auto-reconnect attempts end at the first failure a retry cannot clear: a host key or certificate warning, a refused sign-in or a configuration refusal
- The opt-in SSH auto-reconnect never opens a sign-in, agent confirmation, host key or post-connect command (startup command, `SetEnv`, steps, remote forward of an unapproved profile) prompt on its own: when one is needed the chain stops, the tab says which (a changed host key is named as changed) and **Reconnect** asks it interactively; the SFTP companion pane and quick-connect tabs follow the same rule. One exception: in a split pane (a terminal that shares its tab with another session, or that was swapped with its SFTP panel), unapproved post-connect steps do not stop the attempt; the pane reconnects without running them and the status bar says so. A terminal with only its own SFTP panel beside it behaves as a normal tab: the attempts stop and **Reconnect** asks. In a split pane, a refused or cancelled Windows Hello verification also ends the automatic attempts
- The attempt count of the SSH auto-reconnect restarts only once the session has reached the remote shell (the first output of the shell for the built-in client and Plink, the first key typed for native OpenSSH and Telnet), so a chain of failures that never gets that far stops after the configured number of attempts, in tabs, quick-connect tabs, Telnet and split panes
- A crash or restart of a WebView2 GPU or utility helper process (a graphics driver reset, a display change) leaves open terminals running; only the loss of the browser or renderer process falls back, and the transcript and macro expect steps keep running on the connection behind it
- **Copy output, secrets masked** (Ctrl+Shift+M, session tab menu, Ctrl+K palette): reads the text of an SSH, Telnet, WinRM or local shell session (last 4 MiB of scrollback), masks private keys, authorization headers, URL credentials, command-line and prompt passwords, key-value secrets and AWS, GitHub, Slack and JWT tokens as `[masked:<rule-id>]`, and shows a preview with the count per rule and an optional stable pseudonym for IPv4 addresses and host names. Copies only on **Copy**; runs offline, writes nothing to disk, refuses to copy if a rule times out; session logs are not masked
- **Save selection to Command Library** (Ctrl+Shift+L, or Shift+right-click): opens the Command Library editor prefilled with the selected command (see Command Library, **Capturing a command**); a plain right-click copies a visible selection, or pastes when there is none (see the copy gestures above)

### VNC
- Embedded VNC viewer via noVNC + WebView2
- WebSocket-to-TCP proxy for seamless integration
- Clipboard sync, scaling modes, view-only mode
- A server that asks for a username (macOS Screen Sharing, VeNCrypt Plain and similar) or for a password the profile does not hold ends the attempt with a message saying which, instead of staying on Connecting; Heimdall stores no VNC username
- An open VNC session keeps the machine awake, like the other embedded sessions
- WebView2 portable deployment (bundled Fixed Version Runtime for isolated servers)

### Web
- Web consoles (iLO, iDRAC, switches, NAS admin pages) as entries of the tree, in the same folders and tab strip as the other sessions
- The address is built from the profile's host and port plus HTTPS or HTTP and an optional path, so the tree, the search, the health check and the external tools read the same host as for every other type
- Rendered by WebView2 in one browser profile shared by every web tab and kept in the data directory: a sign-in made in one tab holds in the others and after a restart
- A certificate the system does not trust (a self-signed console) is shown with its fingerprint and trusted once or for good, per host and port, as for FTPS; a certificate that changes is asked again with a warning, and Enter does not accept it. `Settings > Security` lists the certificates trusted for good, with search, and forgets one: the next visit asks again, in every open tab
- A stored account answers the browser's sign-in prompt (Basic, NTLM) of the profile's own host only, once per tab; sign-in forms inside the page are not filled. With the credential provider on, a profile that names a user and stores no password gets it from the provider
- Navigation is limited to web addresses, in the page and in its frames: file:, script and custom-protocol links are refused, and a popup opens in the same tab under the same rules
- A console that answers with an HTTP error, or a link that fails after the console has loaded, leaves the session up: only failing to reach the console at all ends it
- **Open with an external program**, per profile, for a console no current engine accepts (an old iLO): the program, or the default browser when none is named, gets the address with {Url}, {Host} and {Port}; command interpreters are refused, and an imported profile that names a program asks for confirmation before running it, like a local shell profile, in a question that lists everything the profile would run and whose default answer is "Do not run"
- **Through an SSH gateway**: the gateway's tunnel opens a SOCKS proxy and the console's tab goes through it with the console's real name, so its certificate, its pin, its redirects and a name only the admin network resolves all work. Every console behind one gateway shares one tunnel, released when the last tab closes; each gateway has a browser profile of its own, so a sign-in made directly is not shared with the same console reached through a gateway. Opening externally through a gateway is refused, since the external program would not use the tunnel
- A button in the tab header, and another on the panel shown when a console cannot be loaded, opens the current page externally with the profile's program or the default browser: the way out for a console the embedded engine renders badly or refuses, such as an old iLO speaking TLS 1.0. Not offered behind a gateway, where it could not reach the console
- A console opens at the zoom it was last left at, kept per profile
- When the background probes are on (off by default), the reachability dot asks for the console's root page rather than only opening its port: a server error (5xx) is unreachable with its code in the tooltip, a handshake the system refuses is reachable with its reason
- mRemoteNG HTTP and HTTPS connections import as web profiles, with their scheme, port and username

### Telnet
- Raw TCP Telnet with IAC negotiation
- NAWS (window size) subnegotiation support
- Rendered in the same xterm.js terminal as SSH
- Username/password authentication, plaintext security warning

### SFTP Browser
- Embedded file browser panel with directory tree and file list
- **Auto-open companion**: opens automatically alongside an SSH session as a vertical split (gated by a setting) whose SFTP pane takes a configurable share of the width (1/3 by default, so the terminal keeps 2/3; range 25 to 80 percent; applies to new sessions). Reconnecting the SFTP pane is pane-scoped, so the sibling SSH terminal and its scrollback are preserved; an SSH keepalive keeps idle SFTP sessions alive. Companion SFTP reuses the active SSH session's `SshClient` for exec channels (`SharedSshClientExecCommandRunner`), with a separate connection when the server allows only one session per connection (`MaxSessions 1`), carries over the pre-resolved host-key trust without a redundant probe (`PreResolvedHostKeyVerifier`, while still enforcing `@revoked`), and supports keyboard-interactive 2FA prompts
- **Follow the SSH directory** (opt-in): the companion can track the SSH terminal's current working directory via the OSC 7 escape sequence, with a per-pane toggle (best-effort; inert on shells that do not emit OSC 7). Only the SFTP pane of the same profile follows, and it moves only when the shell changes directory
- Dual edit modes: integrated AvalonEdit editor OR external editor with auto-upload on save (transient upload failures are retried; a refusal no retry can change is reported once and tried again at the next save). The external editor set in Settings is used for remote files too, and a shell interpreter is refused as an editor. Closing a pane while a file is open in an external editor asks first, with a stronger question when a save has not been sent. A save that never reached the server is kept encrypted in **Recovered edits** and offered at the next launch (a file over 32 MiB stays a marked local copy for 7 days); a copy whose editor may still be open when its session ends is kept marked for 7 days; and while Heimdall runs, a save made in an editor window whose copy was already released (pane reconnected or closed, workspace locked, file re-opened) is kept in Recovered edits too and never sent to the server. Re-opening a file that has an earlier unsent copy says so once
- The inline editor opens a file that is not valid UTF-8 as Latin-1 and says so, and asks before saving it as UTF-8 when the text holds characters Latin-1 cannot hold; Ctrl+S saves, Ctrl+W closes; the local editor pane asks before closing on unsaved text
- **Recovered edits**: unsaved text in the built-in editor of a pane torn down without your consent (a reconnect, a workspace lock, an application exit, a Windows sign-out or shutdown) is kept for 7 days, encrypted for your Windows account. **Recovered edits...** in the sidebar menu, or **Open the recovered edits** in the command palette, lists it with a read-only preview, **Save as...** and **Discard**; edits kept by an application exit or a lock are offered once at the next start
- Entries whose names Heimdall refuses to show (a backslash or a control character, for example) are counted in the status bar as "N entries not shown", listings run as root (sudo) included, and a folder holding only such entries says so. An operation that leaves something out (names refused during a paste, a transfer or a delete) ends with a warning icon and colour in the status bar, which stays until the next operation
- Downloads (SFTP, FTP and sudo) are dated with the modification time the server listed; folders, and a time that is unknown, before 1970 or in the future, keep the time of the download. On an FTP server without MLSD the time is only as precise as its listing
- **"Browse as root" sudo mode**: toggle in toolbar lists directories through GNU find with NUL-delimited records over SSH, follows a symbolic link given as the directory to list, and shows owners by name. Literal arrow names are preserved; unsafe names are excluded
- **Full sudo fallback** on all operations: upload (private staging and atomic publication), download (a read as root that does not follow a symbolic link), edit, chmod (as root never through a symbolic link: a link or a special file is refused; needs GNU coreutils), rename, delete, mkdir - triggered only when the server refuses the operation for lack of permission. A setting decides what happens then: **Ask first** (default: one question per action, transfer job or edit session, declining by default), **Automatic (no question)** (root without a question, a delete still asks) or **Never**. An `HKLM\Software\Policies\Heimdall` value `SftpSudoFallbackMax` can cap it; the stricter applies. The privileged connection can be cancelled, and every privileged command is bounded (ten minutes, plus time in proportion to the data it carries)
- **Root activity badge**: from the first act a pane runs through sudo, a listing included, a "root" badge appears after the sudo toggle and stays until the pane closes. Its number counts the operations attempted as root, failed ones included; its list shows the latest 20 with their outcome and time, and the directory listings as root on one line
- Transfers replace files only after an explicit replacement choice. New and automatically renamed destinations refuse late collisions. A new file is committed by the transport itself: over SFTP by the protocol's own rename, which refuses an existing name and needs no SSH command channel (so `internal-sftp` accounts, Windows OpenSSH and SFTP gateways work); over FTP by a check of the name just before the final move, which leaves a residual race FTP cannot close
- SFTP replacements preserve POSIX ownership (GID) and permission bits; an unreproducible GID refuses the replacement. A replaced remote file is dated with the time of the write, for uploads and saves alike. Closing the pane also cancels external-editor opens still downloading
- Sudo edit sessions cache the pinned host-key verifier, detect mid-edit host-key rotation, track upload tasks, and clean temporary files even when the privileged write fails
- Drag-and-drop upload and download
- **Cut / Copy / Paste / Duplicate** with non-destructive collision handling on SFTP; the server-side copy (host-key-pinned) reserves the destination exclusively, stages under `umask 077`, only ever cleans up what it created itself, never links into a directory, and is journaled as a single operation. Copying on the server is refused whenever no such reservation is possible: always over FTP, and over SFTP when the server-side command cannot be used
- **Recursive folder upload** and drop-into-folder targeting
- **Cross-pane paste** between two file browsers, same server or across servers
- **Paste from Explorer**: upload files/folders from the Windows clipboard (CF_HDROP) into the current directory; Ctrl+V pastes whichever was copied last, the remote entries or the Explorer files
- SFTP/FTP file operations journaled (download / upload / mkdir / delete / rename / copy / chmod)
- Chmod dialog with the setuid, setgid and sticky bits (four octal digits), path bookmarks kept per server and shared by the panes open on it, filename filter
- Upload conflicts are inventoried before the first byte: a destination that cannot be listed refuses the batch (a folder the account may not list is first listed as root, under the sudo fallback setting), and names compare case-insensitively unless the server lists two names that differ only by case
- A right-click selects the row under the pointer before its menu opens; the browser shortcuts stay quiet while a text box has focus or the inline editor is open

### FTP Browser
- FTP/FTPS client backed by FluentFTP async APIs
- Reuses the full SFTP browser UI via `IRemoteBrowser` interface
- Configurable passive mode and SSL/TLS (FTPS) support
- Cleartext FTP connections, anonymous ones included, surface a non-blocking warning in the session status area; FTPS negotiates TLS 1.2 or 1.3 only
- An FTPS certificate the system does not trust is prompted for on first use and pinned; one that is expired, not yet valid, revoked or otherwise failing a check no confirmation can override is refused without a prompt; a changed certificate is refused without a prompt until the stored one is forgotten under `Settings > Security > FTPS certificates`, and a pin the system validated is refused when its revocation status can no longer be checked; a certificate trusted for one session is not listed there and is dropped by restarting Heimdall
- Host and port validation matches SSH/SFTP handlers
- Directory listing parsing is delegated to FluentFTP across server variants
- Files and folders can be renamed and moved. A rename onto a name already in use is refused, a move takes a free name instead, and a folder cannot be moved into itself. A delete removes a link the server lists as such without touching its target, and a cut to an SFTP server removes from the source only what was copied: from an SFTP source, a file that arrives during the cut, or changes (size or modification time) before its turn to be removed, stays, with its folder, and the pane says so
- A name FTP cannot carry unchanged (a space at the end, `%`, `;`, `|`, `..`, a backslash and, on a server that does not announce UTF8, an accent or any other character outside ASCII) is refused with an explanation, instead of being sent as another name. A folder download or a paste to another server can still stop at such a name, and keeps what was already copied

### Citrix
- StoreBrowse integration for published applications and desktops
- SSO (Kerberos) authentication support
- Embedded session tabs with the same UX as RDP
- Closing a session, or Terminate, never ends a Citrix Workspace process that other published applications share: only the session's own window is asked to close

### WinRM (PowerShell Remoting)
- Remote PowerShell sessions over native WinRM / PS-Remoting - direct connections need no SSH
- Embedded interactive terminal: a local `pwsh.exe` (PowerShell 7+, auto-detected) or `powershell.exe` (5.1 fallback) is hosted in a ConPTY and runs `Enter-PSSession`, reusing the Local Shell terminal view
- HTTP (5985) and HTTPS (5986) transports with a `Use SSL` toggle and a dynamic default port; full TLS certificate validation by default
- Two identity modes: an explicit stored credential (DPAPI-encrypted) or the current Windows identity (Kerberos SSO, no stored secret)
- `Negotiate` authentication (Kerberos with NTLM fallback)
- Credential mode injects the password via a self-deleting, ACL-restricted bootstrap script - no plaintext on disk or in PowerShell history. The DPAPI-protected password travels in a separate file the script reads and deletes first, so script-block logging never records it
- A failed sign-in, an `exit` in the remote session or a dropped connection ends the local PowerShell host instead of leaving a local prompt in the remote tab; an execution policy that refuses the sign-in script, a locked vault, an unavailable credential and a terminal that cannot start each get their own localized message
- Transport pre-flight check (TCP reachability + TLS handshake) surfaces clear, localized errors before the session launches, on direct connections (through a gateway it would only reach the local end of the tunnel, so it is skipped)
- Imported profiles never carry the skip of TLS certificate validation; the profile dialog checks the WinRM username at save
- Optional SSH gateway routing: a WinRM session can be tunneled through an SSH bastion, like RDP and SSH. Over the tunnel the WinRM transport is HTTP only (NTLM authentication); direct WinRM connections are unaffected.
- Known gateway limitation: some environments accept the tunnel at TCP level but the target (or an intermediate device) closes the WinRM HTTP exchange - diagnosed as environmental, not a Heimdall fault. See [docs/winrm-gateway-12152-diagnostic.md](winrm-gateway-12152-diagnostic.md).

### Local Shell
- Embedded PowerShell, cmd, bash, or custom shell via ConPTY
- Configurable elevation mode: **Auto** (gsudo `--direct` with fallback), **gsudo**, **Runas** (external window), or **None**
- Compatible with endpoint privilege managers (AdminByRequest, CyberArk, BeyondTrust) via `--direct` flag and runas fallback
- Side-by-side local file browser with cd synchronization and embedded AvalonEdit editor
- HEIMDALL_* environment variables injected for contextual scripting

### Multi-Exec Broadcast
- Send keystrokes simultaneously to several open terminal panes: what you type once reaches all of them
- The unit is the **pane**, not the tab, so both halves of a split receive
- Three scopes, cycled from the status bar: **Current tab**, **All tabs**, and **Selected panes**
- **All tabs** asks for confirmation before it starts, because it reaches terminals you are not looking at; **Current tab** starts without asking. In every scope, multi-line or dangerous text pasted while broadcasting asks once more before it reaches the other panes; pressing Enter does not
- **Selected panes** is an explicit subset: tick the panes from the terminal itself or from the tab strip, and an empty selection reaches nothing rather than falling back to a wider scope
- The chosen scope is remembered between runs
- Visual indicators: colored border and BROADCAST badge on receiving terminals, plus a marker in the tab strip while a subset is being picked; a detached window never receives, and shows the badge only when what you type in it is sent to the other terminals (All tabs and Selected panes). In Current tab, typing in a detached window is sent to nobody
- Non-terminal surfaces (RDP, VNC, SFTP, FTP, Citrix) are never targeted, and the pane you are typing in never receives its own input back

### Command Library
A catalogue of ready-made commands with Windows and Linux variants, parameter templates and a
generator that produces the final command for you.

**Finding a command**
- Full-text search with relevance ranking over titles, tags, descriptions and command text
- Filter by category, tag, platform and risk level; every filter keeps its selection across a library reload
- Favorites, and a per-action risk badge (info, run, dangerous)
- Each row shows the command itself under its title, in monospace on one line: the template the row opens on under the current platform filter (Windows unless the filter is Linux, or the only template there is), cut at 96 characters like the command palette's snippet previews
- Opened from a session, the platform filter starts on the platform of that session. A profile can declare the operating system of its far end (General tab, **Operating system of the far end**): Windows or Linux is then used as given, and Automatic keeps the guess from the protocol (SSH as Linux; RDP, WinRM and Local as Windows). Post-connect steps linked to the library and their picker follow the same declaration, so SSH into a Windows OpenSSH server gets the Windows template

- Shipped actions and their categories show in the interface language, and a language switch reloads the library keeping the selected action. The catalogue is written in English with a French and a Spanish translation beside it. French covers every field; Spanish covers the title and the description of every action, and shows the English notes and example descriptions
- Shipped actions follow the installed version: when an update changes the catalogue, the shipped actions are replaced at the next launch, while your own actions, the favorites and history of actions still shipped are kept

**Building the command**
- Typed parameters: text, integer, number, drive letter, boolean, hostname, IP address, path, and **choice** (a fixed set of values offered as a drop-down)
- A choice parameter accepts only what it offers, matched without regard to case or surrounding space; whether a value may be absent is left to the parameter's own Required flag
- The editor warns when the command pattern and the declared parameters disagree - a `{placeholder}` with no parameter, or a parameter the pattern never uses. It warns and never blocks, because braces are ordinary shell punctuation
- Live preview of the generated command, with shell quoting applied to substituted values
- A value no shell reads specially (`8080`, `/var/log/syslog`, `id_ed25519`) goes in bare, so `--add-port={port}/{protocol}` gives `--add-port=8080/tcp`; anything with a space, a quote or a shell character keeps its quotes
- An optional parameter left empty is left out of the command, with the space it leaves, instead of being passed as an empty `''` argument; a required one left empty is still refused
- Commands up to 4,096 characters generate, from patterns up to 4,000 characters and parameter values up to 1,024
- Opened from a session, the library prefills a host parameter with the session's host and a user parameter (`user`, `username`, `login`, `account`, `samaccountname`) with the session's user name; a parameter's default is kept when the session has no user

**Running it**
- Copy to the clipboard, or send to the terminal of the session the library was opened from
- **Insert** (`Shift+Enter`), between Copy and Send, types the command at that terminal's prompt without running it, so you can read and edit it and press Enter yourself. Nothing runs, so it never asks the dangerous-command confirmation; any line break in the command becomes a space, and the history records it as copied, not sent
- Commands flagged dangerous require confirmation before they are sent
- **Send to several open terminals**: tick the terminals from a panel beside the Send button and the same command goes to each. It reaches terminals that are already open and never connects one; every target receives the same text; one confirmation names how many will receive it, whatever the action's declared risk; and a terminal that refuses does not stop the others - the summary names which did not receive it
- Keyboard: `Enter` copies, `Shift+Enter` inserts, `Ctrl+Enter` sends, `Ctrl+D` duplicates the selected action

**Capturing a command**
- Select a command in a terminal (SSH, Telnet, WinRM or local shell) and press `Ctrl+Shift+L`, or Shift+right-click and choose **Save selection to Command Library**; the entry is greyed out when nothing is selected, and a plain right-click copies a visible selection, or pastes when there is none
- The editor for a new action opens, in the library tab already open if there is one, prefilled from the selection: the command goes into the pattern of the session's platform (Windows for Local, RDP and WinRM sessions or a far end declared Windows, Linux otherwise), the risk starts at Run, the tag is the protocol, the category is the one of the last action you created in this session, and the title is left for you
- A selection over several lines becomes one line, its lines joined with ` ; ` for Windows and ` && ` for Linux, for you to read before saving
- Cancel leaves the library on its list; Save adds the action and selects it. A capture writes nothing to the history

**Layout**
- The generator, the history and the runbooks share the bottom of the tool, one at a time, and the list above always keeps room for two rows: in a short window the open panel scrolls instead of pushing the list or the Copy / Send bar out of view
- Drag the grip above the open panel to choose its height, or focus the grip and use the Up and Down arrows; the height is shared by the three panels and remembered across restarts. Double-click the grip to go back to the automatic height

**History**
- Every command you copy or send is recorded with its title, category and timestamp, the host of the session the library was opened from, and whether it was sent or only copied
- A **This host only** box at the top of the panel, ticked by default when the library belongs to a session, shows only what went to that host; it keeps its state while the panel reloads
- Sent means the text reached the terminal, not that it succeeded: a terminal gives nothing back, so no exit code is recorded
- The command itself and its parameter values are encrypted before they reach the database, under the master-password vault when one is set and DPAPI otherwise
- Replay a past command back into the generator, with its parameters
- Nothing is recorded while the vault is locked, and rows are pruned after 90 days

**Runbooks**
- A runbook chains the steps you would otherwise send one by one on every incident, such as status, logs, restart, status. The **Runbooks** button in the header opens a panel that lists your runbooks with their step count and last run, with New, Edit, Duplicate, Delete and Run
- A step is either a library action with a value for each of its parameters, or a command typed as is with the platform it is written for. An action step opens on the template that fits the session the library belongs to: Linux over SSH, Windows over RDP, or what the profile declares
- **Variables**: a runbook declares variables with default values, and a parameter value written `{{name}}` takes the value of that variable. The values are asked once, when the run starts, and a variable named like a host or a user starts on the session's host or user name. A `{{name}}` that matches no variable is left as written and the step says so instead of sending it. Only the values of action steps are substituted; a literal command is sent as typed, and nothing else is interpreted
- **The run is manual, step by step**: the panel shows each step with its status (pending, sent, inserted, copied, skipped, not sent), the current command in a read-only box, and **Send to Terminal**, **Insert**, **Copy**, **Skip** and **Stop**. A terminal returns no exit code, so Heimdall cannot tell that a step failed: you read the output, then send the next step or press Stop. The failure mode stored with a runbook (stop the run, or carry on) is shown as a reminder of what to do, not enforced
- Send asks the dangerous-command confirmation for a dangerous action, and always for a literal step, which bypassed the generator's checks; Insert never asks, as in the generator. Send and Insert need a terminal in the tab; without one, Copy carries the run
- Each step sent from a library action is recorded in the history as sent, against the session's host; an inserted or copied step is recorded as copied. A literal step is not recorded, because a history row belongs to an action
- Runbooks are your own data: none ships with Heimdall

**Sharing**
- Export first asks what the file should contain: **My actions** (the default: the actions you created or imported, and your runbooks), **Current filter** (what the list shows now, search included) or **Everything** (the seeded catalogue too); the warning about secrets in free-text fields follows the choice
- An import merges the runbooks it carries by their identity, as it does actions: one you already have is updated, a new one is added. Git synchronization carries runbooks too, with their variables and parameter values
- Import and export as JSON, and Git synchronization for a shared team library; **Sync on startup** runs once after the vault is unlocked, and a failure is reported on the status bar
- After a sync, the library's title bar says how many of your actions were kept local because your copy was newer than the repository's; their titles are in its tooltip and in the sync summary
- The Git sync author name and e-mail address start from your `git config --global` identity when Git is installed and the fields still hold their placeholders; nothing is written until you save
- Actions that arrive from an import have their risk level and platform clamped to known values, so an unrecognized level is treated as dangerous rather than harmless
- An export keeps the English text of each action with its translations; an export taken before the categories were localized imports into the current categories
- **Workstation debloat pack**: 72 actions that strip a personal Windows workstation (store apps, Edge, OneDrive, telemetry, performance tweaks) ship apart from the catalogue, in `data/packs/windows-workstation-debloat.json` in the installation folder. Import that file with the library's Import button if you want them. They are aimed at a workstation, not a server; they arrive as your own actions, so you can edit and export them; and their text is written in English with a French and a Spanish translation, notes and example descriptions included, that follows the library language. Every one of them generates, the longest script included

### Quick Connect (Ctrl+K)
- Command palette for ad-hoc connections without saving a server profile
- Supports `user@host:port` format with optional protocol prefix
- Bare IP or hostname input auto-proposes SSH and RDP connections, with the last-used protocol for that host first. They are listed after the entries that hold the text in their name and before looser matches, which are grouped under "Other matches". In the split palette they are offered only when nothing else matches
- Also used as split session server and tool picker (fuzzy search scales to any inventory size)
- Renders as a WPF `Popup` (own HWND) so it displays above RDP/VNC ActiveX surfaces
- Empty-query view bubbles servers whose host appears in the recent-connections log to the top of the suggestion list, so reconnecting to a recently used machine is one Ctrl+K + Enter away
- Runs Command Library snippets directly from the palette: drill into a snippet to see its description, risk and platform badges, notes, examples (copy or send) and documentation links; fill template parameters inline with a live command preview; matched search terms are highlighted in the results, and the detail is screen-reader and keyboard accessible (v2026.061602)

### Tunnel Panel
- Retractable side panel showing all active SSH tunnels
- Real-time status (shown in the interface language as Active, Reconnecting or Interrupted; Interrupted is the `Degraded` state), live forwarded connection counts (`TotalConnections`), local bind address and port (the bare port for the default `127.0.0.1` and for a remote forward), remote target, and gateway route, also while reconnecting or degraded
- Supports manual Local (`-L`), dynamic SOCKS5 (`-D`), and Remote (`-R`) tunnels, with opt-in bounded auto-reconnect (`TunnelAutoReconnectMaxAttempts` 1-20, aborting fail-closed on host-key, authentication, revocation, or cancellation failures; applies to `-L`, `-D` and `-R` tunnels, and a background reconnect never opens a prompt: not a host-key question, not a sign-in (keyboard-interactive) question, not an agent signing confirmation; the tunnel is shown as Interrupted (state `Degraded`) with a **Reconnect** button, and the prompt only comes after you click it; while the vault is locked, a tunnel that needs a stored secret waits in `Reconnecting` and is retried after the unlock)
- **Saved tunnel presets**: save, start (including `-R` remote forwards and auto-reconnect flags), and delete reusable tunnel configurations directly from the Tunnel Panel
- Tunnel chain visualization in session tab headers (via GatewayA -> GatewayB)
- Dynamic port allocation with ref-counting for shared tunnels
- **Close Selected** and **Close All** ask first when open sessions still run through the tunnel, and say how many
- A tunnel whose connection to its gateway is lost (any hop of a chain, or a Plink process that ended) is closed, its port released, and the status bar says so; an RDP session on it stops its automatic retries and says the tunnel was lost

### Server Health Monitoring
- Collapsible sidebar panel showing CPU, RAM, swap, disk, uptime, and load average
- Multiplexed SSH channel (doesn't interfere with the terminal session)
- A reading that times out shows "No answer, retrying" and is tried again at the next interval; "Unsupported" is kept for a host that answers with nothing usable or refuses the command
- When the session ends, the panel shows "Disconnected" in place of the readings
- Runs a single multiplexed `LC_ALL=C` shell command at a configurable interval (5-300 s, default 15 s) supporting both GNU/Linux and BusyBox/Alpine hosts with progress bars, network RX/TX throughput, and summary readouts

### Macro Recorder
- Record terminal input with timing between keystrokes
- Save macros to JSON files, replay with original delays
- **Expect steps**: a macro can wait for an expected output pattern before sending the next step (wait-for-pattern), authored in a dedicated macro editor
- Accessible from session context menu

### Network Scanner
- ICMP ping sweep on CIDR subnets (Ctrl+Shift+N)
- TCP port probe on responsive hosts (SSH, RDP, VNC, HTTP, HTTPS)
- One-click "Add to Sessions" for discovered hosts with auto-detected connection type

### Scheduled Tasks
- Daily or interval-based automatic connection scheduler
- Background timer with proper async dispatch and semaphore-guarded ticks
- The Enabled checkbox of a task is saved; a task that is enabled again waits for its next slot instead of running a past one it missed
- A task that comes due while the workspace is locked runs after the unlock; a scheduled connection that fails is reported on the status line, never in a dialog
- A task targets a profile by identifier. A task saved without one (older task files) matches by display name only when exactly one profile carries it; when the identifier is gone, when the name is missing, or when several profiles share it, nothing is connected and the log names which of the three it was

### External Tools
- Configurable tools in server context menu with inline edit panel
- 8 variable placeholders: `{Host}`, `{Port}`, `{User}`, `{ServerName}`, `{Protocol}`, `{KeyFile}`, `{Project}`, `{Gateway}`
- Run as Administrator, Run Hidden, Working Directory options with browse buttons
- Live command preview with resolved placeholders from selected server
- Test button to launch directly from Settings
- Binary existence validation on save (PATH + absolute path lookup)
- Configurable execution timeout (default 60s)
- Integrated into Ctrl+K command palette

### Quick File Server
- One-click HTTP file server with optional TFTP support, enabled from Settings > Security > File sharing (turned on when you save, after a confirmation), for transferring files to servers without SFTP (hardened servers, containers, network equipment)
- Displays ready-to-use `wget`/`curl` commands, adds the `tftp` command snippet only when TFTP is enabled, and auto-copies the share URL to clipboard. When HTTP cannot start, no address is shown or copied and Heimdall says why; when HTTP listens on this PC only, Heimdall says so and gives the `netsh` command that opens the port
- HTTP: directory listing, MIME types, path traversal protection
- TFTP: RFC 1350 read-only implementation

### Built-in Sysops Toolbox (59 tools)

All tools open as session tabs (split with any session or tool, detach, reorder). Accessible via **dedicated Tools tab**, **Ctrl+K** palette, the **sidebar Tools tab** (Sessions/Tools toggle at the top of the left panel, **Ctrl+Shift+T**), or **"+" → Add Tool** menu. The tabbed sidebar hosts the session `TreeView` and a full-height tool browser side by side - the Tools tab displays a collapsible `TreeView` of categories (Network, Security, Encoding, System, External) populated from `ToolRegistry`, with a filter box matching on name + aliases and an always-present **Favorites** section at the top. Right-click any sidebar tool leaf to pin or unpin it without launching the tool; the same persisted `FavoriteToolIds` feed both the sidebar Favorites section and the dedicated Tools tab, while favorites stay sorted alphabetically by localized display name and filtered like every other category. Tools can be saved in the session `TreeView` alongside real sessions. Centralized `ToolRegistry` with vector icons, categories, and command aliases. **Favorites** (pin/unpin with persistence) and **recently used** tools remain available on the dedicated Tools tab as well. Singleton behavior for context-free tools. Built-in help system with usage examples (? button). Dedicated detail panel for tools with descriptions. Password Generator supports saveable custom presets (JSON persistence), optional clipboard auto-clear on a chosen delay, batch generation (1-20 at a click), and 4 generation modes (Random, Syllable, Passphrase, Leet) drawing on word lists in four languages. Every character class that is ticked is guaranteed to appear in the password, and the strength figure pays for that guarantee; the length covers the digits, specials and separators spent out of it; and the crack time states the attack it assumes. Cross-tool navigation via right-click context menus (IP → Port Scanner → Cert Inspector). Network tools support scanning via SSH tunnel ("Route via" gateway selector). **First-launch onboarding** overlay with guided introduction.

| Category | Tools |
|----------|-------|
| **Network** | **Network Cartography** (ARP seeding + multi-probe discovery [NetBIOS, TCP], reverse DNS for names only: a DNS name alone does not make an address live, ping sweep + OS fingerprinting, port scan, banner grab, HTTP/HTTPS header analysis, TLS cert inspection, NetBIOS NBSTAT probe, SNMPv2c query + enterprise OID classifier [Cisco/Juniper/Fortinet/Palo Alto/MikroTik/VMware], mDNS/Bonjour discovery, 300+ OUI MAC lookup, multi-source role classification, VLAN detection, MAC address + latency columns, Draw.io topology export, scan history/diff, remote subnet auto-detection via SSH gateway, **persistent Knowledge Base with TTL-based cache acceleration**, **tunnel scan with remote ping sweep + ARP discovery + parallel port probes**), **Ping Monitor** (continuous latency graph + gateway routing via SSH), DNS Lookup (custom server + via tunnel), SSL Cert Inspector (chain + TLS version + via tunnel), Port Scanner (progress + banner grab + via tunnel), Subnet Calculator (IPv4 + IPv6), IP Converter, HTTP Status Codes, Whois Lookup, Network Calculator (supernet + VLAN planner) |
| **Security** | Password Generator (guaranteed character classes + minimum strength floor + stated attack model + batch + crack time + history + saveable presets), SSH Key Generator (RSA + Ed25519), Hash Generator (SHA3 + progress), HMAC Generator, JWT Parser (HMAC signature verify), Certificate Generator (self-signed + CA/leaf), TOTP Generator (RFC 6238), **SecNumCloud Audit** (ANSSI v3.2 compliance across Network/Crypto/Access/Ops with CIDR auto-detection + subnet suggestions from an SSH gateway [checks run from this computer] + HTML/CSV/Draw.io export) |
| **Encoding** | Base64 Encoder (URL-safe RFC 4648), URL Encoder, JSON Formatter (error position), Regex Tester (match highlighting), Text Diff (word-level), Text Case Converter (8 formats) |
| **System** | Chmod Calculator, Crontab Builder, DateTime Converter (timezone + relative), UUID Generator (v4 + v7), ULID Generator, Hosts File Editor, SSH Config Generator, Log Viewer / Tail (regex filter), Cron Job Manager (crontab + Windows tasks), Service Status Dashboard, **Notes** (Obsidian-style Markdown editor with Milkdown WYSIWYG + Dracula theme, collapsible sidebar with persisted width, right-click formatting menu, localized templates EN/FR, TreeView file explorer, accent-insensitive `[[wiki-links]]`, tags, drag-and-drop, Confluence/HTML export), **Diagram Editor** (draw.io embedded offline, New/Open/Save/Export PNG), **Command Library**, **Privilege Launcher** |

Changing the interface language also translates what an open tool already shows (results, status and error lines, buttons and lists), without running anything again. The fleet summary of SSH Server Audit, the Open or Closed column of Port Scanner and the findings of SSL/TLS Auditor keep the previous language until the next run; the findings of SSH Server Audit are always in English. The CSV files of SecNumCloud Audit and SSH Server Audit keep English column names and statuses.

### Tool Packs
- The 59 built-in tools belong to five packs, named in the Pack column of [TOOLS.md](TOOLS.md). **Core** (the Command Library and Notes) is permanent and has no switch. The four others can be turned on or off: **Essentials** (26 tools: offline converters, generators and checkers), **Network diagnostics** (15), **Administration** (5) and **Audit and reconnaissance** (11: port scanner, banner grabber, SNMP walker, firewall tester, network map, SSH server audit, TLS audit, SMB enumerator, default credential test, SecNumCloud audit and privilege launcher). A fifth optional pack, **Recipes**, holds no built-in tool: it lists the recipes you import (see Recipes below)
- Where the switches are: `Settings > Advanced > Tools & integrations > Tool packs`. Each switch shows the pack, a one-line description and how many tools it holds; the Audit and reconnaissance switch carries a warning that its tools probe or enumerate targets and should be used only where you are authorized. Changes apply when you save, like the rest of the panel, and the list can be exported and imported with the other settings (an imported file that changes it is shown first among the sensitive changes)
- A fresh install starts with Audit and reconnaissance and Recipes **off** and the three other optional packs on. An install that already existed keeps every pack on until you turn one off, except Recipes, which is turned off once, at the first start of this version; if you then turn it on, it stays on
- A tool in a pack that is turned off is hidden from the Tools tab, the sidebar, the command palette and the tool picker, and is refused by every way of opening it: the status bar names the reason. Cross-tool menu items that lead to it are not offered. Favorites and saved tool entries are kept and come back when the pack is turned on again; a saved entry is shown dimmed, with the reason, in the meantime. Tabs that are already open are left alone
- An organisation can forbid a pack with a machine policy value. The pack's switch then shows off and disabled, with a line saying it is set by your organisation's policy, and a tool of that pack is refused whatever the user chose. See [SECURITY.md](SECURITY.md) for the values and for what this does not protect against: it is a convenience for administrators, not a security boundary

### Recipes
- A recipe is one text file (`*.heimdall-recipe.json`) that describes a tool: a program that is already on the computer, the fields to fill in, the arguments to give it and how to show its output. It ships no script and no binary, and it never runs through a shell. You write it by hand from the documented format and a complete example, in [TOOLS.md](TOOLS.md#recipes)
- The **Recipes** pack is off by default, on a fresh install and on an existing one. Its switch is in `Settings > Advanced > Tools & integrations > Tool packs` and carries a warning line: recipes are written by other people and run programs on this computer
- Where import lives: `Settings > Advanced > Tools & integrations > Recipes`, **Import a recipe...**. A preview shows the program that will run and every argument exactly as written, and nothing is stored before you confirm. Each recipe in the list can be exported or removed, and importing a file with the same id replaces it after a preview of what changes. A separate list below holds the extra folders, on a local drive, a recipe may run programs from (besides Windows and Program Files)
- An imported recipe appears in the Tools tab under a Recipes heading, in the sidebar and in the command palette, marked "Unverified recipe by {author}". It reads nothing from a session except the host and the port of the selected one
- Recipes are not signed and not reviewed by the project, and the rules around them do not make one safe: see [SECURITY.md](SECURITY.md#recipes) for what protects you and what does not, and for the machine policy value that forbids the pack

### Session Management
- **Properties panel** under the tree (filter menu, `Settings > General > Appearance > Session tree` or Ctrl+Shift+B): the selected session's protocol, address, authentication, user, SSH key, gateway, folder, environment, tags, latency and last opened time, each copied with a click; **Edit here** edits the name, address, port, username and folder in place with Save and Cancel, writing only the fields changed; a folder under the cursor or a multi-selection is summarized by session count, connected count and protocol
- **Compact session tree** (`Settings > General > Appearance > Session tree`): 24 px rows, applied at once; off by default
- **Click an open session to show its tab** (`Settings > General > Appearance > Session tree`): a plain single click on a session that already has a tab brings it to the front, split panes and detached windows included; double click and Enter still open a new tab; off by default
- Tabbed sessions with drag-to-reorder
- Tab detach to floating window (Chrome-style drag-out or context menu); a split tab stays in the strip, and the status bar says to unsplit it first
- Closing the selected tab selects the tab that takes its place, or the one before it when it was the last
- **Warn above this many open sessions** counts the embedded connections, split panes and floating windows included, but not the SFTP pane opened beside an SSH session nor the file pane of a local shell; past it a banner says what the sessions cost, and no tab or split is refused
- **Recursive N-pane split**: up to 8 panes per tab in any layout (2x2, L-shape, 3 side-by-side, etc.)
- Split any pane further: right-click → "Split..." → Horizontal | Vertical, or Command Palette
- **Merge existing tab**: right-click → "Merge with..." → session or tool → Horizontal | Vertical (reparents live connection without reconnecting)
- **Mixed session + tool splits**: freely combine connections and built-in tools in the same tab (e.g., SSH terminal left + Network Cartography right)
- **Drag-to-split**: drag a tab onto the content area of another tab to merge (orientation auto-detected from drop position)
- Swap panes, toggle orientation (Ctrl+Shift+O), detach any pane to floating window
- Unsplit restores panes as independent tabs with all metadata preserved
- **Dedicated SplitService**: split/merge orchestration in a dedicated service with per-session cancellation tokens (deferred CTS dispose), CancellationToken propagated to all protocol handlers, centralized `CloseAllPanes` tab teardown
- Per-pane disconnect overlay with Reconnect, **Edit profile**, **Copy error** and Close (accessible labels for screen readers). Edit profile opens the stored profile that failed, and is hidden for ad-hoc sessions, which have none; Copy error puts the message, stage, code and detail on the clipboard
- Pane-scoped failure disclosure for SSH and RDP with structured stage/code/detail diagnostics
- Loading overlay with spinner during pane connection
- **Minimum pane size enforcement**: 120×80px prevents splitter from collapsing panes to unusable size
- **Double-click splitter** resets the ratio to the split the container opened with (50/50 for a user split, the configured share for the SFTP companion); hover border on panes for better active pane feedback
- **Dynamic splitter cursor**: SizeNS for horizontal splits, SizeWE for vertical (updates on orientation toggle)
- Splitter ratio remembered per pane across tab switches; restored on merge from split layout history
- Split layout persistence (versioned JSON schema): previously paired servers suggested in Command Palette (all servers visible in split mode)
- **Per-session cancellation**: closing a tab cancels any in-progress split or reconnect operation gracefully (token propagated to SSH/RDP/VNC connection handlers)
- **State cleanup on reconnect**: the old tunnel reference and state are released before the new connection starts, because both use the same server id
- **Merge feedback**: status bar message when a busy tool blocks a merge operation
- Command Palette renders as a WPF `Popup` (own HWND) above RDP/VNC ActiveX surfaces
- **Bulk operations**: multi-select (Ctrl+Click, Shift+Click) → right-click → bulk connect, duplicate, delete, move to project/folder, edit port, edit username (a WinRM profile keeps its identity mode), edit password (DPAPI-encrypted, with confirmation dialog), and **bulk edit SSH gateway** (credential-free, four explicit outcomes - preserve / force direct / inherit / specific - skipping protocols that do not support gateways)
- **Inline rename**: F2 renames sessions and folders directly in the tree, without opening a dialog (Ctrl+E opens the edit dialog), and stays correct under virtualization
- **Tree search and selection**: every search word must match somewhere in the session's name, address, folder, username, protocol, environment, tags or project, accents ignored; in the filter box Escape clears, Down moves to the first session and Enter opens the only match; removable filter chips, one reset, a Clear search action when nothing matches, folder/host context in search results, and actions for a multiple selection shown below the tree. A selection hidden by a search or a collapsed folder is restored once its rows are visible again, and is never saved as a deselection.
- **Guided tree organization**: destination hints, hover expansion and edge scrolling during drag and drop; one-step undo for the latest move, inline rename, session reorder or sort A to Z, with conflict checks; the undo bar names the change and withdraws after 30 seconds, or at once when a session or a folder is deleted.
- **Structured tree filters**: filter the session tree by protocol/type, favorite, and connected state, combined with the debounced text search through one versioned pass over stable nodes; a colored dot on the filter button signals an active filter, and under a filter a folder's count reads visible/total
- **Virtualized session tree**: recycling virtualization keeps the tree smooth at thousands of sessions and "Expand all" no longer freezes; long names end in an ellipsis with the full name first in the row tooltip, the tree does not scroll sideways, and search now expands folders that contain a match and highlights the matched text
- **Folder colours**: the folder menu offers the eight palette colours project badges use, plus a way back to the default; the colour paints the folder icon, is inherited by sub-folders until they choose their own, follows a rename and goes with a deletion
- **Move folders by drag and drop**, or from the folder's "Move to" submenu: dropped on another folder it becomes its sub-folder, dropped on the drop zone that appears below the tree during a drag it returns to the top level; sub-folders, sessions, colour and defaults travel with it, and a drop onto the folder itself, a sub-folder or the current parent is refused
- **Manual session order**: a session dropped on another session row lands before or after it (an accent edge shows the side), a drop on a row of another folder moves and positions in one write, Alt+Up and Alt+Down move the focused session one step; a sort order of zero means "no manual order" and ranks after every ordered session
- **Manual folder order**: Alt+Up and Alt+Down, or "Move up" and "Move down" in the context menu of a local folder or session, move it one step among its siblings; arranged folders come first in the chosen order and the others follow alphabetically, renaming a folder keeps its place, moving it under another folder drops its place (undoing that move puts the folder back without its former place), and shared folders keep the order of their file; "Sort A to Z" in the menu of a local folder or of "(No Folder)", and "Sort top-level folders A to Z" in the menu of the tree's empty area, put that level back in alphabetical order (its own sessions and sub-folders, not deeper), are offered only where something was arranged by hand, and can be undone
- **Gateway facet and optional badge**: the filter menu keeps only the sessions routed through an SSH gateway (a missing one included) and can hide the "via gateway" badge for inventories that route everything through one gateway; the row's hover text names the gateway instead, and a missing gateway keeps its badge. The badge, the facet and the gateway overview name the gateway the connection actually goes through: one inherited from the folder defaults counts, one bypassed by "Direct connection" does not
- **Tree keyboard and start-up**: Ctrl+A selects every session inside the open folders, Enter opens or closes a focused folder, screen readers hear the selection size once more than one session is selected, and the tree opens on the session selected at the last close
- **Favorites and states on the row**: the context menu marks or unmarks favorites for one session or a selection, and a favorite row shows a star; a session's connection state is a filled dot and the background reachability result a ring (grey while the probes are off, the default), and both survive a tree reload. Move menus nest like the folder tree, with an "Into" entry for the folder itself
- Background reachability checks are off by default and switched off once by the update on existing installs; tick `Settings > Advanced > Diagnostics` to turn them on for good, or use **Test reachability** in a session's right-click menu for one session. An administrator sets `"sessionHealthProbesEnabled": true` in `config/settings.default.json` for new users (the former `sessionHealthMonitorEnabled` key has no effect)
- When on, background reachability checks skip servers reached through an SSH gateway (their own or one inherited from folder defaults) or an RD Gateway, which would read as down from outside; the ring's tooltip names the reason for every result
- Global session logging (opt-in): per-session text transcripts for SSH / Telnet / Local Shell and a connect/disconnect event log (reason + duration) for RDP / VNC / Citrix, restrictive ACLs and size rollover; turning transcripts on asks for a confirmation at Save; **per-profile tri-state override** (force on / off / inherit) in the server dialog
- Optional transcript retention (off by default): transcripts last written more than N days ago (7 to 3,650) are deleted at startup and whenever the settings are saved. Only files that begin with Heimdall's transcript header are deleted, so other tools' logs in the same folder are kept; a transcript and its continuation files go together, once the newest of them has expired. Transcripts still being written and the event and file-operation logs are never touched
- Connection history log (JSONL with auto-rotation)
- Screenshot capture to clipboard (Ctrl+Shift+S); for terminal, remote desktop and web sessions it copies the session area as shown on screen, including anything lying over it

### User Interface
- Runtime theme switching across **17 ThemeForge themes** (Magellan default, plus Drakul, Dracula, Striga, Cinder, Bracken, Tarn, Mortis, Slate, Voivode, Carmilla, Whitby, Vesper, Wormwood, Sconce, Parchment, Folio - grouped Root / Dark / Light / Alt), plus a **9-tone accent selector** (Default, Blue, Cyan, Green, Orange, Pink, Purple, Red, Yellow). Powered by the public `ThemeForge.Theme` NuGet package (nuget.org) through the `HeimdallThemeService` wrapper; a `HeimdallThemeBridge` ResourceDictionary re-expresses Heimdall's app brushes on ThemeForge color slots and is re-merged on every theme swap so converters and code-built panels recolor live
- 1,870+ lines of WPF control styles shared across all themes, reactive to runtime theme swaps (`DynamicResource` everywhere; `MultiBinding` + `ThemeRevision` trigger for brush-resolving converters; `SetResourceReference` in code-behind panels)
- Design System with 45 tokens: typography (10 sizes, min 11px), spacing (8 tokens incl. asymmetric), button padding (4 roles), input padding, corner radius, opacity, icon sizes, monospace font family, micro-animations (150ms/250ms)
- WCAG AA compliant: all foreground/background pairs verified at 4.5:1+ contrast ratio, scrollbar thumb 4.2:1+ across every ThemeForge theme
- FocusIndicatorBrush for keyboard navigation accessibility on all button styles
- Unified two-tier icon system: vector geometries (`Geo.*`) for domain icons + Segoe MDL2 for UI chrome
- Localized tooltips on all icon-only buttons; AutomationProperties.Name on all interactive controls via i18n
- 19 themed control styles with complete hover/pressed/focused/disabled states
- 5 terminal color schemes: Dracula, Solarized Dark, Monokai, Nord, Default - Dracula also applied to Notes Milkdown editor
- Configurable terminal font family, picked from the fonts installed on the computer or typed, and size
- Settings panel with 6 tabs (General, Terminal, SSH & SFTP, RDP, Security, Advanced): an accent-insensitive search that counts its matches ("Result n of N", Ctrl+F), Save offered only while edits are pending (Ctrl+S), a line under each card that does not wait for Save saying when it applies, errors that name the field and move focus to it, and a Settings file card on General that exports and imports preferences without any secret; the RDP sub-tab now exposes the previously hidden `RdpResolutionPresets` array as an editable multi-line list and the `RdpDialogAdvancedDefault` flag as a checkbox. The RDP and `SSH & SFTP` sub-tabs each gather their options behind a segmented control - RDP into Display & Audio / Devices / Performance / Behavior / Certificates (with the Connection security card: NLA and strict server authentication), `SSH & SFTP` into Connection / Session / SFTP & X11 / Host keys / Gateways
- Server Dialog: a two-step flow - protocol card selection, then a **four-tab editor** (General / Options / Network / Info) with a persistent protocol badge in the header, per-tab error badges, per-protocol tab visibility, and validation focus that jumps to the first invalid field across tabs. The window is freely resizable with native mouse-wheel scrolling. The RDP Options tab keeps a four-chip mini-toc (Display / Audio / Devices / Performance); its Display section offers a `Common resolutions` ComboBox to pre-fill Width/Height in Fixed mode and a dedicated `Enable multi-monitor` toggle
- TreeView hierarchy: Folder > Server, with nested folders, category-colored tool icons and status dots
- Command Palette (Ctrl+K): protocol icons, status dots, endpoint hints, Ctrl+Enter for split
- Connection inheritance: folder-level defaults for gateway, SSH username, key path
- Empty states: tool views show guidance before first query, welcome panel with import CTA
- Built-in help button ("?") on all 59 tools with localized usage instructions
- Tab busy indicator: pulsing accent dot on tabs during long-running tool operations
- **Tabbed sidebar** (Sessions / Tools): full-height tool browser with collapsible categories, an always-present Favorites section, single-click launch, and right-click favorite management without accidental tool launch. Ctrl+Shift+T toggles the active sidebar tab
- **Sidebar sessions UX**: two-row toolbar with full-width search above icon-only actions, 320px default width, and smart long-name truncation that preserves the session identifier while ellipsizing trailing parenthesized suffixes
- Fullscreen mode (F11), toggle sidebar (Ctrl+B), filter (Ctrl+F)
- **First-launch onboarding**: a 6-step guided tour that spotlights the real control it is describing - the scrim is cut around the target and ringed - and navigates to the right tab before each step rather than after it. Replayable at any time from `Settings > General`, so one reflex Escape no longer ends it for good. A step whose target cannot be resolved degrades to a centred card rather than ringing empty space
- Trilingual interface: English, French and Spanish (7,800+ i18n keys per language, exact parity across the three catalogues)
- Declarative i18n: `{loc:Translate Key}` WPF markup extension with runtime language switching
- WCAG 2.1 AA accessibility: AutomationProperties.Name on all interactive controls via `{loc:Translate}`, LiveSetting="Polite" on dynamic outputs, keyboard focus indicators, disabled state tooltips, a live-region filter result count announced on change, and keyboard-focused folder rows as reliable Shift+F10 / Apps context-menu targets with a localized automation name

### Security
- DPAPI encryption + HMAC-SHA256 integrity via unified `CredentialProtector`
- **Master-password vault (optional, encryption at rest)**: an Argon2id key-encryption key wraps a data-encryption key (DEK/KEK); `CredentialProtector` is version-aware and backward compatible with legacy DPAPI blobs. Enable / change / disable from Settings, with a migration engine that re-wraps existing credentials and atomic (temp-then-rename) config writes; turning it off erases the vault key, so passwords in copies of the data files made while it was on (backups) cannot be read afterwards; exports never carry passwords
- **Startup unlock gate and workspace lock**: when a master password is set, the workspace is locked at launch until unlocked; manual lock plus idle auto-lock (`AutoLockIdleMinutes`) with an overlay, locked sessions masked rather than disconnected (opt-in disconnect-on-lock). While the workspace is locked, the keyboard shortcuts that would expose terminal content or change profiles (masked copy, edit, new, close, delete, the command palette, fullscreen) are blocked; Alt+F4 still works. An open session, gateway or bulk password dialog is covered by the same lock card and keeps what was typed; the recording player closes
- **Windows Hello vault unlock**: a TPM-bound Hello key (sign -> HKDF -> AES-GCM, composed with DPAPI) optionally unlocks the vault by biometric/PIN instead of the master password; fail-closed with a master-password fallback, gated on TPM presence
- External credential provider: choose a command-line provider (preset templates for KeePassXC, KeePass2/KPScript, Bitwarden CLI, 1Password CLI, pass - with an optional unlock secret fed via stdin, a separate username command, a per-profile vault entry name, and a "first line only" output mode) or the native Windows Credential Manager; the provider is built through `ICredentialProviderFactory` and covers SSH (embedded sessions and the Plink fallback), SFTP, RDP, WinRM in Credential mode, FTP, VNC and web consoles that name a user. For an SSH/SFTP profile that signs in with a key the password is an optional fallback. Telnet, Citrix, the external PuTTY mode and the Native OpenSSH terminal do not receive a password from this provider (the SFTP pane of a Native OpenSSH session still uses it) - database path browser, placeholder hints, a test button that looks up an entry you type, for the command provider and the Credential Manager alike; KeePassXC also supports key-file authentication (.keyx/.key), alone or combined with a master password
- Optional Windows Hello gate: requires a biometric/PIN verification before stored credentials are used on connect (single and bulk), fail-closed with a configurable grace window
- PBKDF2-SHA256 PIN hashing (100,000 iterations) with lockout mechanics
- Windows ACL enforcement on config directories, log files, and temp files
- Centralized `InputValidator` security utilities: `EscapeShellArg()`, `EscapeForDoubleQuotedString()`, `ValidateDomain()`, `SanitizeCsvCell()`, `IsShellTarget()` - shell injection prevention (CWE-78) on all SSH tunnel and tool `CreateCommand()` calls, context-aware placeholder sanitization (strict for shell targets, relaxed for regular executables), CSV formula injection prevention on all exporters, CRLF sanitization on HTTP headers
- HTTP/TFTP directory traversal prevention with sibling-prefix check; symbolic links and junctions inside the shared folder are not followed
- VNC proxy: random per-proxy token in the WebSocket URL and exact page-origin validation (CSWSH prevention)
- Atomic file creation with restrictive ACL for sensitive temp files (TOCTOU-safe)
- Privileged (sudo) SFTP edit/upload stream their content over the privileged channel into a root-owned temp directory created beside the target and commit with an atomic, symlink-refusing rename - no attacker-writable `/tmp` staging, and the privileged read path holds a no-follow descriptor
- Citrix launch tokens are decrypted only at the launch boundary and are never written to any log or exception; a locked vault fails closed rather than launching
- Path traversal prevention on local file browser rename/new folder operations
- ConfigManager concurrency-safe writes via SemaphoreSlim
- Each write of `settings.json` and `servers.json` is flushed to disk before it replaces the file, and keeps the document it replaces as a last good copy (`settings.json.bak`, `servers.json.bak`, same restricted ACL). A file that is no longer readable JSON is loaded from that copy at startup, and Heimdall says which file was restored and that later changes may be missing
- Settings import lists first, in full, the settings that decide what runs on this computer and how connections and secrets are protected: the credential provider and its commands, the tool paths, the external tools (with their executable, whether they run as administrator, and their arguments, working directory and hidden window when set), the Git sync address and the shared session sources (each with the file it reads), RDP authentication and device redirections, the application locks and Windows Hello rules, the SFTP sudo fallback, host key verification, session logging, the TFTP server and the update check. An export takes the user name and token out of a `://` Git sync address, except that an `ssh://` address keeps its user name and loses its password only. An address of the form `user@host:path`, or without an `@`, travels as typed. An address that holds more than one `@`, or that cannot be read with certainty, is left out of the file: the computer that imports it keeps its own
- WebView2 Content Security Policy (CSP) and navigation blocking
- Embedded WebView documents (Milkdown notes editor, VNC view) enforce an exact scheme/host/port/path origin for accepted `postMessage` traffic and navigation - a substring-style trust match is not used, so a foreign document cannot post into or navigate the host
- Pageant IPC hardened with self-only DACL on the shared file mapping, cryptographic random suffix in the mapping name (64 bits of entropy), trusted Pageant process whitelist before any agent traffic, and empty-agent preflight check
- Constant-time host-key fingerprint comparison via `CryptographicOperations.FixedTimeEquals`
- `known_hosts` import bounded by per-line (64 KB) and per-file (50 MB) caps with streaming `StreamReader`; malformed input degrades to diagnostics rather than UI exceptions
- Plink stderr is never copied to the log: the tunnel runner records only the length of each line, and the embedded Plink terminal keeps its last stderr lines in a bounded copy that is not logged; the drain task owns its own cancellation, outlives the caller's connect token, and is joined before `Process.Kill()` so background readers cannot outlive their pipe
- XXE protection: DtdProcessing.Prohibit on all XML importers (mRemoteNG, RDCMan, Citrix cache)
- Plink password: the Plink shipped with Heimdall reads it from a single-use named pipe (current user read only, network logons denied, served only to the process Heimdall started), so it never exists as a file, and a pipe that cannot be created fails the launch instead of falling back to a file. Any other Plink build gets a temporary password file created atomically with an owner-only ACL, deleted as soon as Heimdall can tell it was read and at the latest when Plink exits; leftover files older than 10 minutes are swept at startup
- Wake-on-LAN via UDP magic packet (right-click context menu)
- User-confirmed SSH host key first-use and mismatch handling across SSH.NET and Plink fallback paths, with interactive decisions resolved in a pre-authentication probe rather than inside SSH.NET's `HostKeyReceived` callback
- Centralized `HostKeyTrustService` with per-entry metadata (first seen, last seen, algorithm, source) - production paths require host-key verifier dependencies at compile time; no silent auto-accept fallbacks in release code
- Compile-time non-null host-key dependencies on SSH/SFTP/tunnel/sudo entry points; `RejectingHostKeyVerifier` is the safe fail-closed verifier and `AutoAcceptHostKeyVerifier` is test-only
- Mid-session host-key mismatch events propagate through `SshSessionSecurityEvent` / `HostKeyRotatedDuringUpload` instead of being collapsed into generic disconnect text
- `Settings > SSH & SFTP > Host keys` sub-tab: dense auditable grid of every trusted host key with source provenance, per-algorithm revocation when a host pins multiple key types, an active `@cert-authority` / `@revoked` policy summary badge with tooltip, import from `~/.ssh/known_hosts`, export to it, explicit per-row conflict resolution ("Keep existing" default), and copy/remove row actions
- Opt-in `known_hosts` synchronization at startup loads trusted entries alongside `@revoked` policy lines (which are also applied at every startup) so Heimdall, OpenSSH CLI, and Plink share one view of trust; `@cert-authority` lines are never imported silently: the import dialog lists each rule with its full fingerprint, a warning and an untick-by-default CA row, the Settings import button reports how many CA rules it left out, and adding a CA in the Trusted host keys editor asks for confirmation; a hashed token is matched only by its identical token, so the sync no longer hashes every line under every stored salt, and trust changes are persisted in one write per quiet window instead of one per line
- On a changed host key or web console certificate the prompt defaults to Reject (a changed FTPS certificate is refused without a prompt); import conflicts are detected against hashed entries too; replacing a key drops the previous public key blob; export writes UTF-8 without BOM and keeps multi-host lines it does not fully manage verbatim
- Generated SSH key files are written without a byte order mark, with LF endings, the private key under an owner-only ACL
- Plink fallback sessions enforce pinned `-hostkey` fingerprints from the shared trust store and refuse to launch when Heimdall cannot resolve a pinned/probed fingerprint safely
- Credential broker autofill requires the whole host name in the title of an external client's prompt, and a prompt owned by a window of that client, before injecting a password; inside Heimdall, the prompt of an embedded session is matched by the window that owns it, so two sessions prompting at once each fill their own; a profile with an RD Gateway gets no autofill in either mode, because the prompt can be the gateway's
- Known security limitations and threat model notes are tracked in [docs/SECURITY.md](SECURITY.md)
- Session-scoped CredMan entries with deterministic cleanup: released after the cleanup delay, flushed when Heimdall exits, and swept at startup and before every external launch when an earlier process left one behind. A second external launch to the same host with another account, or with the same account and another password, is refused while the first one's entry is live. The entry does not name the port, so this includes two machines behind one address. An external launch with no stored password asks for the password instead of signing in with the entry of another launch; an entry you saved in Windows yourself is still used

### Import and Migration
- Migration from Heimdall v1 (DPAPI-encrypted credentials preserved)
- Import from JSON, MobaXterm (.mxtsessions / .ini), mRemoteNG (.xml), RDCMan (.rdg), and .rdp files
- A JSON import that replaces a profile keeps its saved passwords, passphrase and agent key choice while the destination is unchanged; a changed destination clears them and the summary says how many to enter again
- RDCMan import inherits logon credentials and gateway settings through every ancestor folder up to the file, and does not import a gateway whose `enabled` flag is false. A JSON import skips a gateway with an invalid host or a port above 65535, and a null entry, instead of failing the whole file; hosts are stored in their canonical form
- MobaXterm session files (Settings > General > Settings file & import):
  - SSH, RDP, SFTP, Telnet and VNC sessions are imported. Every other MobaXterm session type (FTP,
    WSL and others) is listed as unsupported in the import summary, with its INI section and
    session name; no line is skipped without a warning. A Telnet or VNC session through a jump
    host, an SSH, Telnet, VNC or SFTP session through a proxy and an RDP session that signs in to
    its RD Gateway with a smart card are skipped there too
  - The jump host fields of a session (gateway host, port and user) become an SSH gateway.
    Sessions that share a jump host share one gateway, and a local gateway with the same host, port
    and user is reused instead of duplicated. A session without a jump host connects directly
  - The RD Gateway of an RDP session set to "Always" becomes the profile's RD Gateway, when the
    gateway sign-in uses a password (same as the end server, prompt, or a login): you type
    the gateway password when Windows asks for it, as for any RD Gateway profile, and the gateway
    login itself is not carried over. A
    gateway with a smart card sign-in, or settings that do not match what was measured, is skipped
    rather than connected around. "Never" and "Detect" store no gateway server, so these sessions
    connect directly, as they do in MobaXterm
  - Variables such as `[DAS]` in a user field are resolved from the `MobaXtermUserVariables`
    setting (default `DAS` = `%USERNAME%`, environment variables expanded), edited in Settings >
    General > Settings file & import > MobaXterm import variables, which shows what each value resolves to. An unresolved
    variable is kept as written and reported in the import summary
  - The login command (for example `sudo su - www`) becomes a post-connect step. The profile is
    imported with `ExecutionConfirmed = false`, so Heimdall asks for confirmation before typing it
    into the session, in a question that lists every command it would run and whose default answer is "Do not run", unless the user allows it on the session dialog's notice and saves
  - Importing the same file again merges: what the file owns is updated, and what you set (saved password, key path, favourite, sort order, folder, post-connect steps) is kept. A saved password is cleared, and the credential lookup approval reset, when the host, port, login or gateway route changed; a different post-connect command in the file loses its approval
  - The session comment becomes the profile's tags, comma-separated
  - SSH key paths are never imported: they belong to the machine that wrote the file, and a UNC
    path would make this machine authenticate to a remote file server when the key is read
  - Profile and gateway identifiers are derived from the file (folder and session name; host, port
    and user), so importing the same file again finds the same profiles and merges as described above
  - Passwords stored by MobaXterm are not imported (proprietary encryption); the import summary
    counts them
- mRemoteNG connection files (Settings > General > Settings file & import) keep the order of the file: folders and sessions
  show in the order mRemoteNG lists them instead of alphabetically. In a folder that already holds
  sessions or sub-folders, those keep their place and the imported ones follow them. The tree still
  lists sub-folders before sessions, and sessions outside any folder go to "(No Folder)". A folder
  of the file that holds no session is created empty, in its place, unless Heimdall already has a
  folder with that name there; so is a folder whose sessions were all left out. Identifiers are not
  taken from the file, so importing the same file again adds its sessions a second time
- Shared MobaXterm session sources (Settings > General > Shared sources); a step-by-step
  guide for teams coming from MobaXterm is in [MOBAXTERM-SHARED-SESSIONS.md](MOBAXTERM-SHARED-SESSIONS.md):
  - A source is a name and the path of a `.mxtsessions` file, typically on a team share or a
    synchronized folder; environment variables are allowed (`%OneDriveCommercial%\...`). Each
    enabled source is read at startup, beside the local tree, which does not wait for it (a share
    out of reach takes the network timeout to fail), and appears in the session tree as a root of
    its own, below the local folders, with its own icon. Its MobaXterm folders sit underneath it, and a local folder
    with the same name is never merged with a shared one
  - SSH, RDP, SFTP, Telnet and VNC sessions are loaded from a shared file. FTP, WSL and the other
    types are skipped, as is a Telnet or VNC session through an SSH jump host, an SSH, Telnet, VNC
    or SFTP session through a proxy and an RDP session that signs in to its RD Gateway with a smart
    card (a direct connection would go around the bastion, the proxy or the gateway); each skipped
    session is listed with its reason in the import report. An RDP session through an RD Gateway it
    reaches with a password keeps that gateway. The remote start folder
    of an SFTP session is not carried over, and a shared SFTP session remembers its password per
    user like an SSH one
  - Shared sessions are read-only in Heimdall and keep being edited in MobaXterm: they connect,
    connect in a split, copy their host and show their health like any other session, but they
    cannot be edited, renamed, duplicated, moved, reordered, deleted or marked favorite, and nothing
    can be dragged out of or onto a shared folder. A lock on the row names the source. A selection
    that holds a shared session keeps Connect and refuses the other bulk actions, saying how many
    shared sessions it holds
  - A source that cannot be read (file missing, unreadable or too large) keeps its root in the
    tree with an error mark and the reason on hover, and lists no sessions. A file over 16 MB is too
    large, and so is one that grows past 16 MB while it is read: the read stops there
  - The settings card shows what each source holds after its last read. **Reload** reads the saved
    sources again and refreshes the tree without a restart; saving a change to the sources, to the
    MobaXterm import variables or to the report thresholds reloads them too. A change to
    `SharedSourceReloadDebounceMs` reaches the file watch at once, without reading any file
  - Post-connect commands of a shared session are approved per user: Heimdall asks before typing
    them, listing each command, remembers the approval for those exact commands, and asks again when the shared file
    changes them or the gateway route or Telnet port (approvals given before this rule are asked once more). The approvals are personal trust: they are never exported or imported with the
    settings, and **Reset defaults** clears them, while it keeps the sources themselves. Removing a
    source forgets the approvals of its sessions
  - The session header names the shared gateway a shared session goes through
  - Automatic reload: each enabled source file is watched (including the atomic saves of editors
    and sync clients, which write a temporary file and rename it over the original). Once the file
    has been quiet for `SharedSourceReloadDebounceMs` (default 1500 ms), that source alone is read
    again and the tree follows, keeping expanded folders and the selection; the status line says
    "Shared sessions updated: <name>, N sessions". A file that is locked or half written is read
    again up to `SharedSourceReloadRetryCount` times (default 5), `SharedSourceReloadRetryDelayMs`
    apart (default 1000 ms). If it still cannot be read, does not parse, or suddenly holds no
    session, the previous sessions are kept and the source says why: a working source is never
    replaced by an empty one. Open sessions are never touched by a reload; if a session disappears
    from the file while it is open, it stays open, and a later reconnect says the profile was not
    found. A source whose folder does not exist yet (a share mounted later) or whose watch the
    system dropped (a network disconnection) is tried again every 30 seconds, and read again once
    it is watched
  - Offline copy: after each successful read, the raw file and where it came from (path, time,
    SHA-256) are kept in `SharedSessionCache` under the data directory, with the same restricted
    ACL as the configuration files. When the file is missing or unreadable, the sessions are read
    from that copy instead, through the same parser and the same sanitizer as the file itself. The
    source root then shows "offline copy from <date>", with the reason on hover, and the Settings
    card says the same. Removing a source deletes its copy; the copies are never written to
    servers.json, to a settings export or to the repository
  - Import report: every successful read of a source builds a report of what its file holds that
    its maintainers may want to fix. It is informational: it never stops a session from loading and
    never changes one. It lists, with the folder, the session and a short explanation:
    - skipped sessions and why (unsupported type, missing host, unusable gateway, duplicate name in
      a folder, malformed line), and the sessions the shared-session filter refused, each with its
      reason: a protocol other than SSH, SFTP, RDP, Telnet or VNC, a host that is neither a valid host name nor a valid
      address, a gateway outside the source, or a gateway the file does not define (or defines with
      a refused host)
    - unresolved `[NAME]` variables
    - name and host mismatch: the session name is neither the host nor the host's first label (what
      precedes the first dot), compared case-insensitively; a host given as an IP address is not
      checked
    - gateway outliers: in a folder of at least `SharedReportGatewayMinFolderSessions` sessions
      (default 3) where one route (a gateway, or a direct connection) is taken by at least
      `SharedReportGatewayMajorityPercent` percent of them (default 60), the sessions taking another
      route; a folder without such a majority has none. Only SSH and RDP sessions count, the types
      that can name a jump host in MobaXterm. The gateway is named as the file writes it, variables
      unresolved (`[DAS]@bastion`, not the login it resolves to)
    - duplicate hosts: two or more sessions of the same folder reaching the same host with the same
      protocol (an SSH and an RDP or SFTP session to one host are not duplicates)
    - likely copy errors: a duplicate pair where one session's name is not its host's and the
      other's is. Both findings describe one copied line whose host was never changed, so the
      mismatch and the two duplicates are reported once, on the session to fix
  - Severity: a gateway outlier is information (often a session routed through another bastion on
    purpose); every other finding is a warning
  - The source root in the tree shows the number of warnings next to its name (none for a report
    of information only), and its context menu has **Show import report**; the Settings card has a
    **Report** button on each source with findings. Both open the same read-only dialog: the
    totals by severity, the count of each check, then the findings by check under a heading that
    names its severity, with **Copy** (plain text) and **Export CSV** (a severity column; every
    cell neutralized against formula injection). When a reload changes the number of warnings, the
    status line says so
  - Passwords are personal: a shared file never provides one. When the SSH agent offers no key, or
    once the server refused the keys it offered (until Heimdall closes), the password of a shared
    bastion and of a shared SSH session is asked before connecting, with
    **Remember this password on this computer** (unticked by default). A remembered password is
    kept once the server accepted it, in `shared-session-secrets.json` under the data directory,
    sealed with DPAPI for the Windows account, and keyed by the bastion's host, port and login, or
    by the session, its host, port and login: a file that moves a session to another host or login
    asks again. A password the server refuses is forgotten, and so is one this computer can no
    longer open. It is never exported or imported, never written to the shared file, the offline
    copy or servers.json, and **Reset defaults** keeps it. Each source in the Settings card has
    **Forget saved passwords**, and removing a source forgets its passwords. Reopening sessions at
    startup and **Connect all** use remembered passwords but never ask; the external credential
    provider's password comes first, looked up by the session's host rather than its name (both
    come from the shared file, and a lookup by name would hand one machine's entry to a session
    pointing elsewhere), and the Windows Hello gate runs before any remembered password is read. The SFTP pane opened beside a shared SSH session signs in with the same passwords
- A JSON export of sessions carries the SSH gateways they use, without their secrets, and the import reuses the
  matching gateways of this computer or creates the missing ones in `settings.json` (`AppSettings.SshGateways`).

### In-App Updates
- Startup update check against the latest GitHub release (spaced out, configurable in Settings) with a non-blocking banner offering **View release**, **Later**, and **Skip this version**
- **Updates** section in Settings with a manual **Check now** button and the current installed version
- Every release publishes a `SHA256SUMS.txt` asset so installer integrity can be verified before running
- The downloaded installer is staged under a restrictive-ACL directory and held under a deny-write handle from verification through launch; its SHA-256 (plus Authenticode when the installer is signed) is re-checked immediately before the elevated launch, so a swap between verification and execution is refused
- The update source is pinned to the project's GitHub repository at compile time, and asset downloads are confined to GitHub origins; nothing in the user's settings can redirect the updater
- A copy the installer did not put in place (a portable zip, an MSI deployment, a build run from its output folder) is told a release exists and pointed at the release page instead of being offered an installer that would install a second copy elsewhere
- The relauncher refuses to run the installer while the application is still running, records why it stopped at every stage (including a declined elevation prompt), and brings the application back even when its own bootstrap fails before the script starts
- A download that stalls is cut off after sixty seconds without data and reported as a failed download; **Skip this version** is shown in the Updates section of Settings with a button to offer that version again
- Installing an update saves unsaved settings, the session tree's expand state and the window bounds before the application exits, as a normal close would; unsaved editor and tool work is confirmed first, and Cancel stops the update

---


---

## Technology Stack

| Layer | Technology |
|---|---|
| Runtime | .NET 10 (C# 14) |
| UI Framework | WPF (MVVM via CommunityToolkit.Mvvm) |
| Dependency Injection | Microsoft.Extensions.DependencyInjection |
| SSH/SFTP | SSH.NET 2026.0.1 |
| Terminal Rendering | WebView2 + xterm.js |
| VNC | noVNC (HTML5 VNC client in WebView2) |
| Code Editor | AvalonEdit |
| RDP | ActiveX MsTscAx (WindowsFormsHost) |
| Citrix | StoreBrowse CLI integration |
| Crypto | System.Security.Cryptography.ProtectedData (DPAPI) |
| Testing | xUnit (every test project of the solution) |
| Built-in Tools | 59 sysops tools (Ctrl+K → `tools` or Ctrl+Shift+T) |
| Serialization | System.Text.Json |

---

## Architecture

The solution is split into 9 source projects with clear dependency boundaries:

```
Heimdall.App          WPF application (MVVM, views, themes, services)
  +-- Heimdall.Core     Models, security (DPAPI, HMAC, PIN), config, state machine, i18n
  +-- Heimdall.Ssh      SSH engine (SSH.NET), tunnels, Pageant IPC, TOFU, failure classifier
  +-- Heimdall.Rdp      RDP + Citrix engine (ActiveX MsTscAx), credential autofill, StoreBrowse
  +-- Heimdall.Sftp     SFTP/FTP browser (SSH.NET + FluentFTP), remote file editing
  +-- Heimdall.Terminal  Terminal sessions (pipe mode, ConPTY, Telnet), smart paste guard
  +-- TwinShell.*        Terminal emulator core, persistence, and infrastructure components
```

Test projects: `Heimdall.Core.Tests`, `Heimdall.Ssh.Tests`, `Heimdall.Rdp.Tests`, `Heimdall.Sftp.Tests`, `Heimdall.Terminal.Tests`, `Heimdall.App.Tests`, `Heimdall.App.UiTests`, `TwinShell.Infrastructure.Tests`.

See [docs/ARCHITECTURE.md](ARCHITECTURE.md) for detailed design decisions and data flow diagrams.

---

