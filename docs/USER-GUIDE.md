<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - User Guide

*Also available in French: [fr/USER-GUIDE.md](fr/USER-GUIDE.md).*

This guide is for people using Heimdall, not building it. It answers the questions that come
up in the first hour and the ones that come up when something goes wrong. For the full list of
features see the [README](../README.md); for developer topics see [DEVELOPMENT.md](DEVELOPMENT.md).

Heimdall connects you to remote machines: Windows desktops over RDP, Linux and network gear
over SSH, file transfers over SFTP and FTP, plus VNC, Telnet, Citrix, WinRM, web consoles and a
local shell. Everything opens in a tab inside one window.

---

## Contents

1. [Installing](#installing)
2. [Your first connection](#your-first-connection)
3. [Where your passwords are kept](#where-your-passwords-are-kept)
4. [Transferring files](#transferring-files)
5. [When a connection fails](#when-a-connection-fails)
6. [Sharing what a session printed](#sharing-what-a-session-printed)
7. [Sending a log when you need help](#sending-a-log-when-you-need-help)
8. [Updating](#updating)
9. [Choosing which tools appear](#choosing-which-tools-appear)
10. [Shortcuts worth knowing](#shortcuts-worth-knowing)

---

## Installing

Download the latest release from the [Releases](https://github.com/VBlackJack/Heimdall/releases) page. There are two editions,
and both already contain everything .NET-related they need. You do not install anything else
first.

| Edition | Pick it when |
|---|---|
| **Standard** | Normal Windows 10 or 11 machine. Smaller download. |
| **Self-Contained** | The machine has no Microsoft Edge, or no internet access at all. Larger download, needs nothing. |

**If you are not sure, pick Standard.** It relies on Microsoft Edge, which is present on
essentially every Windows 10 and 11 machine.

Each edition comes as an **installer** (creates shortcuts, handles upgrades, can be uninstalled)
or a **zip** (unzip it anywhere and run `Heimdall.exe`, nothing is installed).

> If terminals, the VNC screen or the notes editor come up blank with a message about WebView2,
> the machine has no Edge. Install Microsoft Edge and restart Heimdall, or reinstall using the
> Self-Contained edition.

> If your antivirus reports Heimdall, do not restore the file from quarantine and do not add an
> exclusion: see
> [Antivirus - Heimdall Is Reported as a Threat](TROUBLESHOOTING.md#antivirus-flags-heimdall).

---

## Your first connection

The left panel is your list of sessions. It starts empty.

1. Press **Ctrl+N**, or use the button above the list, to add a session.
2. **Choose the protocol first.** RDP for a Windows desktop, SSH for a Linux or network shell,
   SFTP to browse files, and so on. The fields on the next step change to match.
3. Fill in the name you want to see in the list, the machine's address, and your login details.
4. Save. The session appears in the left panel.
5. Double-click it to connect.

A few things worth knowing at this point:

- **The SSH username is not optional.** Heimdall cannot sign in without it, and will tell you so
  rather than attempting the connection.
- **The port is usually already right.** Leave it alone unless you were told otherwise.
- **Advanced settings are hidden by default** behind a toggle in the dialog. You do not need
  them for an ordinary connection.

### The first time you connect over SSH

You will be asked to confirm the server's *host key* - a fingerprint that identifies the machine.
This is normal on a first connection. Accept it if you are connecting to a machine you expect to
reach; Heimdall remembers it afterwards.

If that same prompt appears again later for a machine you have already accepted, **stop and ask
someone.** It can mean the machine was rebuilt, or that something is impersonating it. On that
prompt the highlighted button is **Reject**: pressing Enter refuses the connection. Accepting the
new key, or trusting it only until Heimdall closes (**Trust until Heimdall closes**), takes a
deliberate click.

A machine you already trust can also present a key of a type Heimdall has not stored for it yet
(for example an RSA key when only its Ed25519 key is stored). That is not a changed key: the prompt
is titled **New SSH host key type**, names the key types already trusted, and the button is **Add
this key**. Adding it keeps the keys you already trust. Reject is the highlighted button here too,
so check the fingerprint with the server's administrator before adding it.

### Choosing the SSH agent key a session offers

By default a session offers every key of your SSH agent (Pageant or the Windows OpenSSH Agent) to the server. A server that closes a connection after a few failed attempts can run out of attempts before the right key comes up. Name the key to avoid that.

1. Open the session in the session dialog, on the SSH/SFTP credentials card.
2. Pick the key in the **Agent key** list. The default is **Any key (default)**.
3. Save.

What to expect:

- Only that key is offered to the server. A stored password, a key file and keyboard-interactive sign-in work as before: the choice limits agent keys only.
- If the key is not loaded in an agent Heimdall is set to use, the connection is refused before any prompt, with a message that names the key's SHA256 fingerprint. Heimdall does not fall back to the other keys. See [Troubleshooting](TROUBLESHOOTING.md#ssh-agent-key-not-loaded).
- It applies to the SSH terminal, to SFTP sessions and to the SFTP side panel of a session. The session's choice does not apply to gateway hops and tunnels: each gateway has its own **SSH Agent Key** choice, and a gateway without one offers every agent key.
- The choice stays on this machine. It is not written to shared session files, an import never takes it from a file (a JSON import that replaces a profile with the same destination keeps the choice made here), and the settings export leaves it out. An older Heimdall ignores it and offers every key.
- With agent forwarding on, the remote host can still use every key of the agent. The dialog warns you.
- When "Confirm before SSH agent signs authentication" is on and you decline the chosen key, the attempt ends as a declined signature, unless a sign-in method the server still accepts has not been tried yet; the key file and the password are tried before the agent key. The chosen key is not asked about again, and no retry signs it without asking.
- When "Confirm before SSH agent signs authentication" is on, it only applies to the built-in SSH client. A profile that uses Plink, external PuTTY, Windows OpenSSH (`ssh.exe`) or agent forwarding is signed by the agent without that prompt: the dialog warns you, and the status bar repeats it once connected.
- Key lifetime in the SSH agent: with "No time limit", the Windows OpenSSH agent keeps the key until it is removed, even after a restart, and Pageant keeps it until it exits. A time limit is honoured only by an agent that supports it; if the agent refuses it, Heimdall says so and does not add the key without the limit.
- A session that goes through Plink (agent forwarding with Pageant, or the retry after a failure of the embedded client) needs the key in Pageant, of a type Plink can be limited to (not a hardware "sk" key), and no key file configured on the session. See [Troubleshooting](TROUBLESHOOTING.md#ssh-agent-key-plink-refused).
- External PuTTY mode cannot be limited to one key: a session that names one is refused there.

### Signing in through Plink with Kerberos or a Pageant key

When a session has a user name, no stored password and no key file, and the connection goes through Plink (after the embedded client failed to authenticate, or with agent forwarding and Pageant), Heimdall asks "SSH password required". Leave the answer empty to sign in with Kerberos (your Windows sign-in) or a key held by Pageant. Heimdall then starts Plink with no password file and in batch mode: no password file is written and no password is sent. If the server accepts neither, the terminal says so; connect again and type your password, or store it in the session. Cancel still cancels. Plink always runs in batch mode, so on this path a server that asks a second factor, a key passphrase or a new password is not supported: the sign-in ends at once with a message, and the SFTP side panel cannot sign in this way (it uses the same embedded client and cannot ask anything). When the retry through Plink starts, the SFTP panel that "Auto-open SFTP panel on SSH connection" would have opened is not opened and the terminal uses the full width of the tab when the tab is displayed; the status bar tells you so once connected. An SFTP session can still be opened by hand, in its own tab or split beside the terminal; with Kerberos it cannot sign in either. A session that goes through Plink only for agent forwarding with Pageant keeps its SFTP panel. See [Troubleshooting](TROUBLESHOOTING.md#ssh-plink-kerberos-pageant).

When Plink cannot be identified as the bundled build and a password (saved or typed) is sent through its temporary password file, the status bar says so once connected: the file stays until the session ends.

### Hot port forwards, terminal drag-and-drop upload, OSC 133, and `.cast` recording

- **Hot port forwards (`-L` / `-D` / `-R`) & opt-in tunnel auto-reconnect**: click the **+** forward button in a connected SSH terminal toolbar to open a new local, SOCKS5, or remote port forward without reconnecting. Active forwards appear in the **Tunnels** panel with live state and forwarded connection counts, can be closed individually, and can be right-clicked (**Save as preset / profile**) to persist onto the owning local SSH profile or saved tunnel presets (including `-R` remote forwards). Manual tunnels and presets also support opt-in bounded auto-reconnect (`Settings > SSH & SFTP`, 1-20 attempts), automatically aborting fail-closed on host-key, authentication, revocation, or user cancellation failures. This covers `-L`, `-D` and `-R` tunnels. A reconnect that runs in the background never asks about a host key: if the key is not already trusted it stops, and you open the tunnel again to review it. It never opens a sign-in (one-time code) question or an SSH agent signing confirmation either: when the gateway needs one, the tunnel stops and is marked interrupted (red cross, tooltip **Interrupted**), the status bar gives the reason, and the **Reconnect tunnel** button on its row makes one attempt in which those prompts can open.
- **Drag-and-drop SFTP upload**: drop one or more local files directly onto a connected SSH terminal. Heimdall asks for confirmation, targets the terminal's current working directory (when reported by shell OSC 7, or the companion SFTP pane's folder, falling back to `~`; the confirmation shows the folder with any hidden character spelled out), prompts before overwriting an existing remote file, and refreshes the companion SFTP view. The upload goes on while you look at other tabs; it is cancelled only when the terminal session ends, and the status bar then says how many files were sent.
- **Remote & Fleet `authorized_keys` manager & guided SSH key rotation**: right-click any SSH profile in the tree and choose **Manage authorized_keys...** to list, add (with optional OpenSSH restrictions), or safely remove remote keys (with symlink and last-key lockout protection), open the Fleet `authorized_keys` Manager to search keys across all saved SSH profiles, selectively revoke entries across multiple hosts, and export CSV/Markdown inventories, or choose **Rotate SSH key...** on a local profile to generate a new key pair at a fresh path, deploy it, verify authentication in isolation using only the new key, ask what to do with other profiles and gateways that use the same key on the same server and account (update them too, or keep the old key on the server), save the updated profiles, and optionally remove the replaced key from `~/.ssh/authorized_keys`. The limits set on the old key on the server (`from=`, `restrict`, `no-pty`, an expiry date and others) are copied to the new key, which then expires on the same date. If they cannot be copied safely, for example with a forced command (`command=`), the rotation stops, says why, and nothing is changed on the server: change the key by hand in that case. Without the `.pub` file next to the old key, no limit is looked for, and the dialog says so. If the folder of the session also uses the old key, the box that removes it from the server starts unticked, because other sessions may need it. If the old key is still in `~/.ssh/authorized_keys2`, the result says so: the rotation never changes that file, so remove the key there with **Manage authorized_keys...**. The key tools use the user, key and port inherited from the folder. A key of the folder that cannot be loaded (missing file, locked or damaged key) is skipped when a password, an agent key or a typed answer can sign in; a key named by the profile is still reported. The `authorized_keys` manager lists the files the server really reads (shown above the list and in a **File** column; the fleet manager shows the same column and the files inspected per host in its exports). If the effective configuration cannot be read, `~/.ssh/authorized_keys` and `~/.ssh/authorized_keys2` are inspected and rows from the second file are marked as possibly ignored by the server; in that fallback, the last key of `~/.ssh/authorized_keys2` is not treated as the last key while `~/.ssh/authorized_keys` still holds a key (the reverse is not true); a server configured with `AuthorizedKeysFile none` has no list to manage. Adding a key that is already present with other options asks whether to replace the existing line with the restricted one. If a line cannot be removed because it holds a byte that is not valid UTF-8, the manager offers, after a confirmation that names the number of lines, to remove every line that carries the key. In the fleet manager, cancelling the last-key warning cancels the whole revocation. Keys supplied by `AuthorizedKeysCommand` are not inspected. A non-root `sshd -T` usually fails (the host keys and, on RHEL, the sshd configuration are readable by root only), so for a non-root login the default-file fallback is the common case and the dialogs say so.
- **OSC 133 prompt marks & long-command alerts**: when your shell emits FinalTerm OSC 133 sequences, Heimdall draws a bar at the left of each prompt (green when the command succeeded, red and wider when it failed), lets you jump between prompts with **Ctrl+Shift+Up** / **Ctrl+Shift+Down**, offers **Copy last command output (secrets masked)** in the Shift+right-click context menu, and shows completion duration (with a background-tab bell indicator) when a command runs for 10 seconds or longer. The copy holds the output of the last finished command only, without the next prompt; it is empty when that output has left the scrollback. Nothing shows when your shell does not emit these sequences.
- **Asciinema `.cast` v2 recording & enriched replay**: click the record button in the SSH toolbar to capture session output and resizes in asciinema v2 format (secrets are masked by default, with timestamps preserved; only an explicit "Export unmasked" answer keeps them, and Cancel or Esc discards the recording without exporting it). When a session disconnects or its tab closes while recording, the stopped recording is not lost: Heimdall keeps the most recent one in memory, with no dialog, until you choose "Export the last recording" (the sidebar overflow menu or the command palette), which asks the same mask question; cancelling that prompt keeps the recording. A recording you stop yourself is kept the same way when its export fails or masking is refused. A kept recording stays until it is dropped: when you export it, when another recording replaces it, or when Heimdall exits. Click the play button beside it to open and replay any `.cast` v2 file directly inside Heimdall (async load, play/pause, `0.5x`-`4x` speed, `<= 2s` pause cap, responsive timeline seek, OSC 133 command chapters, ANSI-stripped search, and fail-closed masked transcript export). In the player, right-click or Ctrl+C copies a visible selection.
- **Outbound SSH proxy, `RemoteCommand`, `SetEnv`, `ForwardX11`, and cert expiry alerts**: configure a fail-closed HTTP CONNECT / SOCKS4 / SOCKS5 outbound proxy on any SSH profile or gateway (suppressing client-side DNS `SSHFP` lookups whenever proxied), optionally set a single-line startup command (such as `tmux new -As ops`) and `KEY=VALUE` environment variables in the SSH profile dialog or import OpenSSH `RemoteCommand`/`SetEnv` settings (imported profiles require explicit trust confirmation; `ForwardX11` is read but turned off at import). A remote forward (`-R`) on a profile that came from a file also asks first in every SSH mode: **Open remote forward?**, naming the server port and the local port it reaches, or, when the profile also carries commands to approve, a row in that same confirmation. Declining connects without the forward and says so in the status bar, and a shared session asks at every connection. An automatic reconnect never asks: it stops, and the status bar says to use Reconnect. You also receive non-blocking connect warnings whenever an OpenSSH user certificate on a profile or gateway is expired, not yet valid, or expires within 30 days.
- **Macros skip password input, and startup environment variables stay out of shell history**: while you record a macro, what you type at a password prompt (`sudo`, `ssh`, key passphrase) is left out, and the macro file is readable only by your Windows account. A no-echo prompt with no prompt word, such as a PIN, is not detected. In the embedded SSH client, the `KEY=VALUE` startup variables of a profile are sent on a line that starts with a space, which bash (with `ignorespace`) and zsh (with `HIST_IGNORE_SPACE`) keep out of their history; the SSH env channel is not used yet, and the line still shows in the terminal, in a transcript and in a running `.cast` recording.
- **Native Windows OpenSSH (`ssh.exe`) mode (opt-in)**: switch a single SSH profile or the global default in **Settings > SSH & SFTP** to `OpenSsh` to run Windows `ssh.exe` inside ConPTY after Heimdall has checked the server's host key itself (revoked keys refused, stored pin compared, trusted certificate authorities honoured, otherwise Heimdall's own host-key dialog). `ssh.exe` never asks about host keys in the terminal: it only accepts the key Heimdall decided, through a temporary owner-only `known_hosts` file that is deleted when the session ends. Your `~/.ssh/known_hosts` is not used. In this mode the startup command replaces the login shell, so the session closes when it ends; add `; exec $SHELL -l` at its end to keep the session open.
- **SSH Server Audit & Fleet Compliance**: use the **SSH Server Audit** tool (`Audit` pack) to probe a single server (including one-click **Copy `sshd_config.d` drop-in**) or click **Audit SSH Fleet** to scan all saved SSH profiles in batch without authenticating and track compliance drift against the previous scan (ANSSI/SecNumCloud, Terrapin strict-KEX, post-quantum readiness, HTML/CSV export), or click **Scan Fleet** inside **SSH Key Auditor** to audit all local SSH profiles, gateways, certificates, PPK/FIDO2 keys, and host keys offline. Two servers with the same address behind different gateways are compared separately. In **SSH Key Auditor**, the rating **Not evaluated** means that the strength of the key could not be read, usually because the private key is encrypted (PEM or PKCS#8). It is neither a good nor a bad result: load the public key to get a rating.

### Web consoles

Choose **Web** when you add a session, for an iLO, an iDRAC, a switch or a NAS admin page. Type
only the name or address in the host field: tick **Use plain HTTP** if the console has no HTTPS,
and put a page such as `/login.html` in **Path**. The line under the path shows the address that
will open.

- The first time a console presents a certificate Windows does not trust, which is usual for a
  self-signed one, Heimdall shows its fingerprint. **Trust certificate** remembers it,
  **Trust this session** only until Heimdall closes. If the certificate changes later, you are
  asked again with a warning. To take back a certificate trusted for good, open
  **Settings > Security > Web certificates**, find it under **Trusted web console certificates** and forget it.
- A username and password in the profile answer the browser's own sign-in window (Basic or
  NTLM). A sign-in form inside the page is not filled in. With the credential provider turned
  on, give the profile a username only: the password comes from your vault.
- With the reachability check on, a web console's dot asks for its page rather than only opening
  its port: a console answering with a server error (5xx) shows as unreachable, with the code in
  the tooltip. A console whose secure connection the system refuses, often an old one, still shows
  as reachable, with the reason in the tooltip; one that cuts the connection off shows as unreachable.
- A console opens at the zoom you last left it at (Ctrl and the mouse wheel, or Ctrl and + or -),
  kept per profile. Back at 100%, nothing is kept.
- If a console looks wrong in its tab, the button at the top right of the tab opens the same page
  externally; the panel shown when a console cannot be loaded offers it too.
- For a console too old for today's browsers, open the **Options** tab and tick **Open with an
  external program**. Name the program, for example an old portable browser, or leave it empty
  for your default browser. `{Url}`, `{Host}` and `{Port}` in the arguments are replaced.
- Web tabs share one browser profile: a console you signed in to stays signed in in the next tab
  and after a restart.
- A console only reachable through a bastion: pick the SSH gateway in the **Network** tab, as for
  RDP. Type the console's own name or address; it is resolved on the gateway's side. Consoles
  behind a gateway have a browser profile of their own, so you sign in to them separately.

### Quick connect

**Ctrl+K** opens a search box where you can type the name of an existing session, or an address
directly such as `admin@192.168.1.10`. It is the fastest way to reach something you use often.

---

### Find and organize sessions in the tree

- Type in the filter box above the tree to search. Every word you type has to appear somewhere in a session's name, address, folder, username, protocol, environment, tags or project, in any order, and accents are ignored: `web prod` finds web01 in the Prod folder.
- In the filter box, **Escape** clears the search, **Down** moves to the first session in the list, and **Enter** opens the session when exactly one matches. With two matches or more, Enter does nothing.
- In the tree itself, type the first letters of a name to move to the next session or folder that starts with them. Typing the same letter again steps through the rows that start with it, and a pause of one second starts a new search. The folder you moved to stays marked when the focus goes to a menu or the filter box.
- On a row of the tree, **Escape** first brings a multiple selection back to one session, then, pressed again, clears the search. The other filters stay.
- Active filters appear below the search controls. Remove one with its cross, or use **Reset all filters** to clear the search and all filters. Display preferences are preserved. While a filter is on, a folder's count reads visible/total, such as `2/40`.
- Search results include the folder path and host address. Hover over that line to read the full values. If nothing matches, use **Clear search**.
- A selection that a search or a closed folder hides is given back once its rows are visible again, unless you selected something else in the meantime.
- Right-click a session, or several, and choose **Add to favorites** to mark them. A favorite shows a small star, and the filter menu can keep favorites only.
- The dot before a session shows its state. A filled dot is the connection: open, opening or failed. A ring of the same colours is the background check of whether the host answers. That check is off by default, so the ring stays grey: turn it on in `Settings > Advanced > Diagnostics`, where it then stays on, or choose **Test reachability** in the session's right-click menu to check one session. An installation that had it on before this default changed is switched off once. An administrator can set `"sessionHealthProbesEnabled": true` in `config/settings.default.json` for new users; the former `sessionHealthMonitorEnabled` key has no effect. Hover a row for its full name, protocol and state. When the check is on, a session reached through an SSH gateway or an RD Gateway is skipped, and its hover text says so. **Test reachability** connects directly from this computer, not through a gateway, and shows its result in the status bar.
- Select several sessions to show the selection count with **Connect selected**, **Move** and **More actions** below the tree. These use the same checks as the context menu.
- **Move to folder** follows the folder tree: a folder with sub-folders opens a submenu, and its first entry, **Into** followed by the folder's name, moves into that folder itself.
- While dragging, a hint names the destination and the number of sessions, or the folder being moved. Hold over a closed folder to expand it; approach the top or bottom of the tree to scroll. To take a session or a folder out of its folder, drop it on **Drop here to take it out of its folder**, which appears below the tree while you drag.
- After a move, inline rename, or session reorder, the bar below the tree names the change and offers **Undo** for 30 seconds. One step is kept during the current application session. Undo does not cover deletion, and refuses an incompatible later edit. Deleting a session or a folder withdraws the offer. For folders, a later organization or folder-defaults change prevents undo.
- The **Delete** key acts on sessions, never on a folder: to delete a folder, use **Delete folder** in its menu.
- A deletion always asks first, and **Enter** cancels it: choose **Delete**, or **Remove** for a tool, to go ahead.
- **Show properties panel**, in the filter menu, in `Settings > General > Appearance > Session tree`, or with **Ctrl+Shift+B**, docks the properties of the selected session under the tree: protocol, address with its port, authentication, user, SSH key, gateway, folder, environment, tags, the latency of the last successful reachability check (present only while the background check is on), and when the session was last opened. It follows the selection even while a session tab covers the detail pane, and its field list is read-only. For a local session, **Edit here** (next to Edit, which still opens the full session dialog) turns the name, address, port, username and folder into inputs above the list, with Save and Cancel: Save is available once something changed and everything is valid, errors show under their field, Enter saves and Escape cancels, and only the fields you changed are written, so nothing else about the session is lost. Choosing another session or hiding the panel with valid unsaved changes asks whether to save them for the session you edited. A change to the address, port or username of a connected session applies at the next connection. Shared sessions, tools, folders and multi-selections have no Edit here. On a folder, or with several sessions selected, it shows a summary instead: how many sessions, how many are connected, and how many use each protocol. A folder's subfolders are counted, and a search counts only what it shows. Choosing a session brings the panel back to it. Drag the bar above it to resize it; the height and the choice are remembered. Click a value, or reach it with Tab and press Enter, to copy it: every value but the protocol, the state and the favorite mark. The SSH key line appears for SSH and SFTP sessions only. The last opened time comes from the connection history, which keeps about the last 2 MB of opens and closes. The authentication line says how the session will sign in: SSH key, stored password, SSH agent when the profile stores neither, or the credential provider when it is turned on and the profile stores no password.
- **Compact session tree**, in `Settings > General > Appearance > Session tree`, tightens the rows of the tree to 24 px each, so more sessions fit on screen. It applies at once, is remembered, and is off by default.
- **A click on an open session shows its tab**, in `Settings > General > Appearance > Session tree`, makes a single click on a session that already has a tab open bring that tab to the front. It acts when the button comes back up, not while it is held, and only for a plain click: not with Ctrl, Shift or Alt held, not after a drag, and not on a folder or a tool. A tab that holds the session in a split pane counts, and so does a detached window, which is raised above the other windows without taking the keyboard from the tree (a minimized window is restored without being activated). Arrow keys never switch tabs. Double click and Enter still open a new tab, the existing tab showing briefly first. It applies at once, is remembered, and is off by default.

### When the tabs no longer fit

- The strip scrolls by itself to the tab you switch to, and the mouse wheel scrolls it sideways.
- An **All open tabs** button appears at the right end of the strip. It lists every open tab,
  those scrolled out of sight and those of a collapsed folder included, with the open one in
  bold; pick one to switch to it.
- To move a tab to the end, drag it onto the empty part of the strip after the last tab.
  Dropping it on the session area below splits that session instead.

### Closing and reopening tabs

- Middle-click a tab to close it; a connected session asks first, as with its close button.
- **Reopen closed tab**, in any tab's menu, reconnects the last session you closed. Up to ten are
  remembered while Heimdall runs; tool tabs and quick connections are not.
- With the tabs arranged by folder, a tab's menu also offers **Close this folder's tabs**.

### Arrange your tabs by folder

Right-click any session tab and tick **Arrange tabs by folder**. The tabs of each folder then sit
side by side in the tab strip, behind a chip with the folder's name and colour, and a coloured
line under each of them. The choice is remembered.

- Click a chip to fold that folder's tabs into the chip alone, and click it again to unfold them.
  The tab menu also offers **Collapse this folder's tabs** and **Expand this folder's tabs**.
- **Collapse the other folders**, in a tab's menu, folds every other folder at once and keeps this
  one open: one gesture to switch from one set of machines to another. Tabs outside any folder
  stay visible.
- Collapsing the folder that holds the open tab moves to the nearest tab outside it. When every
  tab belongs to that folder, its tabs stay open.
- Opening a session, or switching to a tab, of a collapsed folder unfolds its tabs.
- The tabs follow the folder: move the session to another folder, or rename or recolour the
  folder, and the tab follows. A workspace restored at startup comes back arranged the same way.
- Pinned tabs stay at the front of the strip, outside any folder's tabs. Tool tabs that belong to
  no folder are gathered behind one chip named **Tools**. Quick connections and
  sessions outside any folder are never arranged.

Two folders can share a name, such as a `VDM` folder in two projects, and then their chips read
the same. Two settings tell them apart:

- Right-click a folder in the session tree and choose **Name on the tabs...** (offered while the
  tabs are arranged by folder, not on shared folders) to give it a name of its own on the tab
  strip. Leave the name empty to go back to the folder's name. The name is only a label: it does
  not rename the folder, it is not inherited by the folders inside it, and two folders may be
  given the same name and still keep their tabs apart.
- In a tab's menu, **Name shown for a folder** picks what a folder without such a name shows:
  **Folder name** (the default), **Parents when names match** (the parent folders are added in
  front, only to the folders whose names would otherwise read the same, as in `Acme / VDM`), or
  **Full path**. A name you gave a folder always wins and is shown without parents. The choice is
  remembered. For a folder given a name of its own, a screen reader and the tooltip of its chip read
  the folder's path after that name, such as `Remote desktop (Acme/VDM)`; every other folder reads its
  path alone, as before, and the path of a shared folder is marked as shared.

To keep the strip short, tick **Show folders on their own row** just under it (available while
the tabs are arranged by folder). The folders then sit on a row of their own above the strip, one
button per folder with its colour, name and tab count, and the strip shows only the tabs of the
folder you are working in. Click a folder to go back to the tab you last used in it, and the strip
switches to that folder's tabs. Pinned tabs and tabs outside any folder stay visible. Ctrl+Tab
cycles the visible tabs only, and the folders' own collapse commands are no longer offered. After
a restart, the folder of the last restored tab is the one shown. A hidden folder holding a session
that failed shows the red warning mark of the tab strip on its button, and one holding a dropped
connection shows its grey ring, so you can spot it without opening the folder.

## Where your passwords are kept

Passwords you save in a session are encrypted on your own machine, tied to your Windows account.
Another Windows user on the same computer cannot read them. They live under:

```
%LOCALAPPDATA%\Heimdall
```

You can paste that path into the File Explorer address bar.

### The master password, and one warning

Settings offers a **master password** that encrypts your stored credentials behind a password you
type at startup. It adds real protection, and it comes with one consequence you should read
before turning it on:

> **The master password cannot be recovered or reset.** If you forget it, Heimdall will not open
> and the stored credentials are lost. There is no reset link and no backdoor, by design.

If you turn it on, treat it like the key to a safe: write it down somewhere you trust, or store
it in a password manager.

Heimdall can also use **Windows Hello** (fingerprint, face or PIN) as a gate before stored
credentials are used, and can read passwords from an external password manager instead of storing
them itself. Both are in Settings, under Security.

---

## Transferring files

Open an **SFTP** session (or FTP) to get a two-panel file browser: your machine on one side, the
remote machine on the other.

- **Drag and drop** between the panels to copy, in either direction, including whole folders.
- **Download** (toolbar button, right-click menu, or **Ctrl+Shift+D**) saves the selected files
  and folders into a folder you choose. A folder comes with everything it contains; links, pipes
  and devices are left out, and the pane says how many were skipped. Each downloaded file keeps the
  modification time the server listed for it; a folder, or a file whose listed time is unknown or in
  the future, gets the time of the download. On an FTP server without MLSD that time is only as
  precise as the server's listing (to the minute or the day).
- The confirmation of a remote deletion offers **Delete** and **Cancel**, and **Enter** cancels it.
- **Delete** on a remote folder asks first, and says that the folder is deleted on the server with
  everything inside it, including entries Heimdall does not show, such as hidden files and names it
  cannot show. It cannot be undone. Over FTP, a link that the server lists as a link is removed
  without touching what it points to. On an FTP server without MLSD, hidden files are not listed, so
  the first attempt to delete such a folder can fail; Heimdall then retries once with a full listing
  (LIST -a), which removes the hidden files too. A folder is not deleted when it holds a name FTP
  cannot carry unchanged (a space at the end, `%`, `;`, `|`, `..`, a backslash), or two entries that
  the server lists under the same name: the message names the entry and nothing is removed. One
  exception: on a server without MLSD, when that entry is hidden, the visible files are already
  gone. Over SFTP without **sudo**, the deletion of a folder has ten minutes. Past that, the pane
  says that it took longer than the time limit: the server may still be deleting, and part of the
  folder may already be gone. Wait, refresh with **F5**, and delete again if something is left.
- **Entries not shown.** When a remote folder holds entries whose names Heimdall refuses to display (for example a name with a backslash or a control character), the status bar says how many, as "N entries not shown", with an explanation in the tooltip. A folder that holds only such entries says so instead of reading as empty. Over SFTP, deleting the folder still removes them. Over FTP, the deletion is refused and the message names the entry: rename it on the server with another tool first.
- **Accented names over FTP.** Some FTP servers do not announce UTF8. Heimdall cannot send them a name with an accent or any other character outside ASCII: it refuses every operation on such a name (open, create, upload, download, rename, delete), and the message says which one. An accented name already on such a server is listed with `?` or `??` in place of each accented letter, and Heimdall cannot reach it. If another entry is really named as listed, opening, downloading, renaming or uploading acts on that one, so check the names on the server first. Deleting a folder that holds such a name can stop after part of its content is gone.
- **Warnings in the status bar.** When an operation finishes but leaves something out or keeps something back (for example names Heimdall refused and skipped during a paste, a transfer or a delete), the status bar shows the message with a warning icon and in the warning color, so it does not read as a success. Browsing to another folder or refreshing does not remove it; the next operation you start replaces it.
- **Drag remote entries onto a folder row** to move them into that folder on the same server. A
  name already in use there is given a new name; nothing is replaced.
- **Ctrl+C**, **Ctrl+X** and **Ctrl+V** copy, cut and paste remote entries, on the same server or to another SFTP server. An FTP server accepts only a cut from itself. **Ctrl+V** pastes what you copied last: the remote entries, or the files you copied in Explorer since. In the right-click menu, **Paste** always takes the remote entries and **Paste from Explorer** the Windows files. When you cut from an FTP server to an SFTP server, only what was copied is removed from the source: hidden files the listing does not show, and files added meanwhile, stay in their folder, and the pane asks you to check it. A cut from an SFTP server likewise keeps a file that arrives during the cut, and one whose size or modification time changes before its turn to be removed: each file is checked again just before its removal. A write made between that check and the removal, or one that keeps both the size and the modification second, is not seen.
- **One transfer runs at a time.** A batch started while another one runs waits in the
  **Transfer queue** below the list. Each batch there can be stopped with **Cancel this
  transfer**; one that failed or was cancelled stays listed with its reason and runs again with
  **Retry**. A download that left out entries with a refused name also stays listed, marked
  completed with skips, without **Retry**. **Clear finished** removes those. The bar measures the whole batch, and shows the
  rate and the time left once there is enough to measure.
- When a file is already there, the conflict dialog shows the size and date of both copies and
  which one is newer, and can replace only the newer ones. Cancel stops the whole batch.
- **Double-click a remote text file** to edit it. Heimdall downloads it, opens it, and uploads it
  again each time you save. Close the editor when you are done.
- **F2** renames, **F5** refreshes the listing. Neither fires while you are typing in the filter
  box.
- **Right-click** a row to act on it: the row under the pointer is selected before the menu opens.
- **Edit with external editor** uses the editor chosen in Settings, for remote files too. Heimdall
  keeps a local copy while that editor is open and uploads each save; closing the pane while a
  file is still open there asks you first. If the server refuses an upload (permission denied,
  for example), the pane says why once and tries again the next time you save.
- **When the file changed on the server since you opened it**, a save asks before it sends
  anything: **Overwrite** replaces the server version with yours, **Reload** drops your edit and
  reopens the server version (in the external editor, as a new window; a save made in the old window
  while Heimdall runs is not sent; it is kept in **Recovered edits**), and **Cancel** sends nothing
  and leaves your edit where it is. **Enter** reloads, never overwrites. Heimdall compares the size and the modification time, read when the file was opened
  and again after each of your own saves. Limits: a change that keeps the size and the time cannot be
  seen; the time has a granularity of one second (one minute for FTP); and a change landing between the
  check and the upload cannot be caught, because SFTP has no compare-and-swap.
- **A file edited as root (sudo)** asks the setting again at every save: if it moved to Never since you
  opened the file, the save is refused with a message and nothing is sent; if it moved to Ask, you are
  asked once. A new file created through sudo keeps mode 0644 by design.
- When the server refuses an action, Heimdall asks before it runs it again as root (sudo). The
  question names the act and the path, and **Enter** declines. A transfer, a multiple delete or
  an edit session asks once. Settings, SFTP, **retry refused operations as root** offers
  **Ask first** (the default), **Automatic (no question)** (a delete still asks) and **Never**. Your
  organisation may have limited this choice.
- Replacing a file that belongs to another account (an upload, or saving in the built-in editor)
  is refused first, because a copy written without root would become yours. It then follows the
  same setting: under **Ask first** you are asked whether to write it as root, keeping its owner.
  A file you own is never written as root because of its security label, capabilities, extended attributes or ACL.
- The remote account's login shell must not be fish. When it is, Heimdall refuses, with a
  message, the operations that send a path through that shell (server-side copy, recursive
  delete, replacing or no-overwrite uploads, and every action done as root); browsing, plain
  uploads and downloads keep working.
- When Heimdall does an action as root, a **root** badge appears
  next to the **sudo** toggle and stays until you close the pane. Click it, or press Enter on it,
  to see the latest actions attempted as root and whether they worked.
- In the built-in editor, **Ctrl+S** saves and **Ctrl+W** closes. A file that is not UTF-8 opens as Latin-1 and says so in the editor's status bar. It is saved back as Latin-1. If you typed a character Latin-1 cannot hold (the euro sign, for example), the save asks first: **Save as UTF-8** keeps every character and changes the encoding of the file, **Keep editing** writes nothing. A program that reads the file as Latin-1 will then show its accented characters wrongly.
- **Unsaved edits are kept.** When a pane is torn down while its built-in editor holds changes you
  did not save and did not agree to discard (a reconnect, a workspace lock, an application exit,
  a Windows sign-out or shutdown), Heimdall keeps the text on this computer for 7 days, encrypted
  for your Windows account and readable only by it. Open **Recovered edits...** in the sidebar menu, or **Open the recovered
  edits** in the command palette (**Ctrl+K**); the entry is available only while something is kept and
  the workspace is unlocked. The dialog lists each edit with its file, server, folder, when it was
  kept and why, and previews the selected text read-only (you can still copy from the preview).
  **Save as...** writes it to a file you choose, in the encoding and with the byte order mark the
  file was opened with, and deletes the kept copy only once the file is written; if the write
  fails, the edit stays kept. **Discard** asks first and then deletes it. **Close** keeps
  everything. The dialog closes by itself when the workspace locks. A kept edit that cannot be
  read is counted but not listed. Closing a pane or quitting after you answered the
  unsaved-changes question keeps nothing. The edits kept by an earlier session because the
  application exited or the workspace was locked are offered once, at the next start: the
  dialog opens by itself, over everything that is kept, and after that those edits are only in the
  menu until you save or discard them. The offer never opens over a lock screen or another
  dialog: when the workspace is locked it waits for the unlock, and when another dialog is open
  that start skips it, so the next start offers it again. A save made in an external editor window
  whose copy Heimdall already released (after its pane was reconnected or closed, the workspace
  locked, or the file re-opened) is kept the same way while Heimdall runs: one entry per copy,
  replaced by the next save, and the status line says so once by file name. Nothing is sent to the
  server, and a copy released by an earlier run is not covered.

> Deleting in the local file browser is **permanent**. It does not use the Recycle Bin, and a
> folder goes with everything inside it. One confirmation covers the whole selection and says so;
> **Enter** cancels it, so choose **Delete** to go ahead.

A paste into the local file browser can be cancelled with the **Cancel** button in its status bar. A
file being replaced keeps its previous content until the new copy is complete, and Heimdall asks
before quitting while a copy is running.

---

## When a connection fails

Heimdall shows the reason in plain language wherever it can. The common ones:

| What you see | What it usually means |
|---|---|
| The password is refused | Wrong password, or the account is locked on the remote machine. In an RDP tab, the next connection does not send the refused password again, because each refusal can bring the account closer to a lockout: a notice says so, and you type the password in the session. This happens once: correct the saved password in the profile if it is wrong, because the connection after that sends it again. |
| The connection times out | The machine is off, or a firewall is in the way. Check the address. An SSH host that does not answer is reported after 15 seconds. |
| The host key changed | See the warning above. Do not accept it without asking. |
| The server asks a question this client cannot answer | The server wants a verification code or another second factor, and this connection cannot ask you: the file browser, gateways and the route test only answer password prompts, and never with your password when the question names a one-time code. The SSH terminal asks you instead. |
| A WinRM session ends as soon as it opens | The sign-in failed. When Heimdall recognizes the cause (credentials rejected, access denied, Kerberos, TrustedHosts, a host unreachable behind a gateway), the status line at the top of the tab says so in red, and the PowerShell error above the end marker gives the detail. Heimdall ends PowerShell rather than leave you at a prompt on your own machine in that tab. If the message says the execution policy refused the sign-in script, use the current Windows identity for that host, or ask your administrator. |
| A message about WebView2 | The machine has no Microsoft Edge. See [Installing](#installing). |
| "SSH gateway not found" | The session points at a gateway that no longer exists. Edit the session and choose one, or recreate it in Settings. |
| A VNC server asks for a username, or for a password | The server wants a username (macOS Screen Sharing, for example), which Heimdall does not store, or a password the session does not have. For a password, add it to the session and reconnect. |

An RDP session that disconnects on its own will try to reconnect by itself, and shows you what it
is doing. You can cancel that from the toolbar. **Escape** closes a disconnect message without
closing the tab, and **Reconnect** in the session header then tries again.

An SSH session set to reconnect automatically never opens a question on its own. If the server
asks for a verification code or a sign-in answer, if your SSH agent needs a signing confirmation,
or if the server's host key is not trusted yet or has changed, the automatic attempts stop, the tab
stays open and says which one is waiting for you. Click **Reconnect**: that attempt asks the
question as a normal connection does. A changed host key is named as changed, so you can tell it
from a first connection to a new server.

The number of automatic attempts restarts only once a session has reached the remote shell, not
when the connection or the process starts. For the built-in client and for Plink that is the first
output of the remote shell; for native OpenSSH and Telnet, where a refused sign-in is printed on
the same screen as a shell, it is the first key you type. A connection that never gets that far
stops after the number of attempts you set, and the tab then shows **Reconnect**.

A session opened with **Ctrl+K** keeps its tab when a reconnect fails, with the reason and a
**Reconnect** button, and its automatic reconnect makes the same number of attempts. The tab stays
while each attempt runs, and closing it cancels the attempt.

In a split pane and in a **Ctrl+K** tab, the automatic attempts also end at once when the host key
or the sign-in is refused, or the profile itself cannot connect. Trying again would not help, and a
refused password sent again and again can lock the account. In a split pane, a refused or cancelled
Windows Hello verification ends them too. A terminal with only its own SFTP panel beside it, the usual
SSH layout, is not a split pane in this sense: it behaves as a normal tab, and a refused sign-in does
not end its attempts early.

The automatic attempts also stop, in a normal tab too, for a profile whose startup command, `SetEnv`
variables, post-connect commands or remote forward you have not approved yet: the tab then says what
waits for your confirmation. Click **Reconnect** and you are asked, as on any connection. A profile
you already approved reconnects by itself, and opening your saved sessions at launch still asks.

A split pane differs for unapproved post-connect steps: its automatic attempt still reconnects, the
steps are not run, and the status bar says they were not allowed. The terminal is then under the login
account, without what the steps prepare. This is a terminal that shares its tab with another session,
or that was swapped with its SFTP panel. A terminal with only its own SFTP panel beside it behaves as
a normal tab: the attempts stop and **Reconnect** asks.

If the reason on screen is not enough, the log will have more.

For a disconnected SSH or SFTP session, choose **Edit profile** to correct its saved settings,
then reconnect. The session stays open while you edit. In a split view, this edits the profile
of the pane where you clicked, rather than the first pane. A session opened with **Ctrl+K** has
no saved profile: **Edit profile** opens the session dialog on what you typed, so you can correct
it and save it as a profile.

In the SSH terminal, **Cancel** stops a connection that is still opening, and **View output**
hides the end message so you can read what the server printed. **Ctrl+Shift+F** searches the
output (**Enter** for the next match, **Shift+Enter** for the previous one), and **Ctrl+click**
opens a link; a plain click opens nothing. When a link is text that hides its address, hover it to
see the real address first.

For RDP, **Copy anonymized report** copies the UTC time, Heimdall version and available RDP
codes without server addresses, accounts or error message text. The existing **Copy error**
action keeps the detailed report, including the server identity. Review that report before sharing.

For an SSH gateway, open its add/edit dialog and use **Test route**. The preview shows the
complete parent chain and includes the values currently in the form. Testing does not save them.
Optionally enter a destination host and TCP port to check access from the last gateway.
Each step shows its duration and an action to take if it fails; later steps stop at the first failure.
Use **Stop test** or close the dialog to cancel; this also ends the wait for an SSH agent that is asked to sign. Changing the form clears the previous report.

The diagnostic uses existing SSH trusted host keys and trusted certificate authorities, and never
accepts a new or changed key for you.
A gateway has 15 seconds to answer, then 2 minutes to sign you in, as a real tunnel does. The
destination check has 15 seconds. **Copy diagnostic report**
omits hostnames, accounts, key paths and raw errors. A successful destination step proves TCP
access only, not that an RDP, database or other application login will work.

---

## Sharing what a session printed

When you need to paste what a terminal printed into a ticket, a chat or an email, use **Copy output, secrets masked**. It works on SSH, Telnet, WinRM and the embedded local shell. It does not exist for RDP, VNC, SFTP, FTP or web tabs, which have no terminal text to read.

Open it in any of three ways:

- press **Ctrl+Shift+M** in the terminal tab;
- right-click the session tab and choose **Copy output, secrets masked...**;
- press **Ctrl+K** and run the **Copy output, secrets masked** command.

Heimdall reads the text of the session, hides the secrets it recognizes, and shows you the result in a preview. Each hidden value becomes `[masked:<rule>]`, and the preview lists how many values each rule hid. Nothing is copied until you press **Copy**. **Cancel** copies nothing.

What the rules hide:

- a private key, from its BEGIN line to its END line;
- an `Authorization: Bearer`, `Basic`, `Token` or `Digest` header value;
- the password in a URL (`https://user:password@host/`);
- a password given on a command line: `--password`, `sshpass -p`, `export ...PASSWORD=`, `PGPASSWORD=`, `MYSQL_PWD=`, and `-p` on the mysql family of commands;
- what was typed after a password prompt and echoed back, including a password typed into a shell that answered "command not found";
- the value of a key named like a secret (`password`, `secret`, `token`, `api_key`, `access_key`, `private_key` and a few more);
- AWS access keys, GitHub tokens, Slack tokens and JSON Web Tokens.

The rules lean toward hiding too much rather than too little, so they may also hide something that is not a secret:

- after a `[sudo] password for bob:` prompt, a single token that follows may also be hidden, even when it is only a command;
- `mysql -u root -p mydb` may also hide the database name `mydb`, because the rule cannot tell a password from a database name.

One option is off by default: **Also mask host names and addresses**. It replaces IPv4 addresses with `ip-1`, `ip-2`... and host names (the host in `user@host` prompts, and names with at least two dots) with `host-1`, `host-2`.... The same address or name always gets the same pseudonym inside one copy, so the text stays readable.

What it does not hide. The rules are patterns, not understanding, so read the preview before you paste it:

- user names, file paths, and anything else that is not on the list above;
- a password typed where no rule can see it, for example in the middle of a sentence or into an editor;
- a private key whose BEGIN and END lines have both scrolled out of what was read;
- host names and addresses, unless you tick the option above;
- anything a rule does not recognize, such as a secret in an unusual format.

Good to know:

- Nothing leaves your machine on its own. The masking runs locally, uses no network and no outside service, and writes nothing to disk. You choose where to paste the result.
- Only the last 4 MiB of the scrollback are read. When the output was longer, the preview says that it was cut, and the first line of what remains is left out because it starts in the middle of a line.
- If a rule takes too long on the text, Heimdall refuses to copy anything rather than copy text that might still hold a secret.
- Session logs are not masked. This feature only changes what you copy.

---

## Sending a log when you need help

Heimdall keeps a diagnostic log. When you report a problem, that log is the single most useful
thing you can attach.

**To find it:**

1. Click **About** in the bar at the top of the window, next to **Settings**.
2. The **Data** section shows the log folder's full path next to **Logs**, and **Quick access**
   below it has an **Open logs folder** button.
3. The file is named for today's date, like `heimdall_20260821.log`.

If the button does nothing, copy the path shown next to it and paste it into the File Explorer
address bar instead.

**Before sending it**, open it and skim it. It records the machines you connected to and the
errors you hit. It does not contain your passwords - Heimdall never writes those to the log -
but hostnames and usernames are the kind of thing you may not want to post publicly.

For most errors the log keeps the kind of error and its code, not the error text that a library,
Windows or a server wrote, because that text can name a host, a folder or an account. An entry
for an unexpected error that Heimdall could not handle is the exception: it keeps the full error
text and where it came from, with the account part of file paths hidden. Such an entry can exist
even if you never saw Heimdall stop or show an error. Read the log before you send it.

---

## Updating

Heimdall checks for updates on its own and tells you when one is available.

To check yourself: **Settings** -> **General** -> **Updates** -> **Check now**.

If an update is found, Heimdall can usually download and install it for you. Some builds cannot
install themselves, in which case it says so and points you at the release page to install it by
hand.

If you installed from the zip rather than the installer, replace the folder contents with the new
version. Your sessions and settings live outside the program folder and are not affected. Heimdall
recognises such a copy and does not offer to install over it; it shows the release page instead.

If you chose **Skip this version** on the banner and change your mind, the skipped version is listed
under **Settings** -> **General** -> **Updates** with a button that offers it again.

Installing an update saves your unsaved settings, the tree's expand state and the window position
before Heimdall exits, exactly as closing the window would. Unsaved editor and tool work is asked
about first, and Cancel stops the update. If an update did not apply, the banner
says so at the next start and the relauncher's log is in the log folder shown in the About panel.

---

## Choosing which tools appear

Heimdall's built-in tools are grouped into packs, and you can add tools of your own as recipes.
The steps are below; why each pack and default is the way it is, and what an administrator can
set, is in [Tool packs and recipes](TOOL-PACKS.md).

**Turning a pack on or off.** Open **Settings** -> **Advanced** -> **Tools & integrations** ->
**Tool packs**. Each switch shows the pack, a one-line description and how many tools it holds.
Save the settings for the change to apply. A tool in a pack that is off disappears from the Tools
tab, the sidebar, the command palette and the tool picker. Your favorites and saved tool entries
are kept and come back when you turn the pack on again; until then a saved entry is shown dimmed,
with the reason. Tabs that are already open are left alone. The Command Library and Notes belong to
a pack that cannot be turned off. If your organization forbids a pack, its switch shows off and
disabled, with a line saying so.

**Adding a tool from a recipe file.** A recipe is a text file that describes a tool: a program
already on your computer, the fields to fill in and how to show its output.

1. Turn the **Recipes** pack on, as above. It is off by default.
2. Open **Settings** -> **Advanced** -> **Tools & integrations** -> **Recipes** and choose
   **Import a recipe...**.
3. Read the preview. It shows the program that will run and every argument exactly as written.
   Nothing is kept until you confirm, so import only files from people you trust.
4. The tool then appears in the Tools tab under Recipes, marked "Unverified recipe by" and the
   author's name. That author is only what the file claims: recipes are not signed or reviewed.

To remove a recipe, use its remove button in the same Recipes list. The tool disappears, and
anything saved that uses it becomes unavailable.

**When a recipe will not load or run.** An import that is refused lists the problems, with the line
and column when they are known; fix the file and import it again. A recipe already imported that no
longer loads stays in the **Recipes** list of the settings, with a line that says why: the file
changed, is missing, cannot be read, or is refused by this version of Heimdall. A run that does not
start shows the reason next to the field or in the status line. If the program now leads to another
file, can no longer be found or is no longer allowed, the run is refused and the recipe has to be
imported again. A tab opened before a recipe was replaced asks you to close it and open the tool
again. The rules and every message are explained in [TOOLS.md](TOOLS.md#recipes).

For the full list of packs see [FEATURES.md](FEATURES.md#tool-packs), and for what recipes do and
do not protect you from see [SECURITY.md](SECURITY.md#recipes).

---

## Shortcuts worth knowing

Press **F1** at any time for the main application shortcuts (the copy and paste keys of a terminal are not in that list). The ones that pay for themselves immediately:

| Shortcut | What it does |
|---|---|
| `Ctrl+K` | Quick connect: search sessions, or type an address |
| `Ctrl+N` | Add a session |
| `Ctrl+E` | Edit the selected session |
| `Ctrl+B` | Show or hide the left panel |
| `Ctrl+Shift+B` | Show or hide the properties panel under the tree |
| `Ctrl+F` | Jump to the sessions filter box; on the Settings tab, to the settings search |
| `Ctrl+,` | Open the Settings tab |
| `Ctrl+S` | On the Settings tab, save the settings when there are changes to save |
| `F11` | Fullscreen, `Escape` to leave it |
| `Ctrl+Shift+T` | Switch the left panel between Sessions and Tools |
| `Ctrl+Shift+M` | In a terminal tab, copy its output with secrets masked, after a preview |
| `Ctrl+Shift+C` | In a terminal tab, copy the selection |
| `Ctrl+C` | In a terminal tab, copy and clear a selection you made that is still visible; with no such selection it reaches the shell and interrupts as usual |
| `Ctrl+V`, `Ctrl+Shift+V` or `Shift+Insert` | In a terminal tab, paste (multi-line text, dangerous text or text with control characters asks for confirmation first) |
| Right-click | In a terminal tab, copy the selection and clear it when you made one that is still visible; otherwise paste. `Shift`+right-click opens the Heimdall menu |
| `Ctrl+Tab` | Next tab, `Ctrl+Shift+Tab` for the previous one; a collapsed folder is skipped |
| `Ctrl+PgDn` / `Ctrl+PgUp` | Next or previous tab, from a terminal too; inside an RDP session they go to the remote computer |
| `Ctrl+Shift+PgDn` / `Ctrl+Shift+PgUp` | Move the open tab right or left, within its pinned block and its folder |
| `Ctrl+1` to `Ctrl+8` | Go to that tab; `Ctrl+9` goes to the last one |
| `Ctrl+Shift+R` | Reopen the tabs of the last close: one tab, or every tab a "Close others" or "Close all tabs" closed |
| `Ctrl+F4` | Close the open tab, from a terminal too; inside an RDP session it goes to the remote computer |
| Middle click on a tab | Close that tab |
| `Shift+F10` or the Menu key | On the tab strip, open the tab's menu; in the tree, the session or folder menu |
| `Ctrl+A` | In the sessions tree, select every session in the open folders |
| `Alt+Up` / `Alt+Down` | Move the focused session or folder one step among its siblings |
| `F2` | Rename the selected session or folder |

Selecting text in a terminal does not copy it. To copy as soon as you select, and to make right-click always paste and `Ctrl+C` always interrupt, turn on **Copy text as soon as it is selected** in Settings, Terminal section (off by default; it applies to terminals opened after you change it). The recording player behaves like the terminal it is opened from.

With the setting off, `Ctrl+C` copies and clears a visible selection: to interrupt a program at that moment, press it a second time. When the text does not reach the clipboard (another application holds it, or the selection is larger than 1 MiB), the terminal says so.

**Known issue: `Alt+R` does not reach Reconnect.** GPU overlay software binds `Alt+R` globally by default
(AMD Software: Adrenalin calls it "Toggle Radeon Software", and the NVIDIA overlay uses it too), so the key
press never reaches Heimdall. Unbind the shortcut in that software, or click **Reconnect** instead.

---

## Still stuck?

- [TROUBLESHOOTING.md](TROUBLESHOOTING.md) covers specific failures in detail. It is written for a
  technical reader, so search it for the exact message you saw.
- The project page is reachable from the same About section as the log folder.
