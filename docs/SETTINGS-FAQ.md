<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Settings FAQ

*Also available in French: [fr/SETTINGS-FAQ.md](fr/SETTINGS-FAQ.md).*

Settings is a large screen, and some of its options are opaque unless you already know what they
refer to. This page covers those: the ambiguous ones, the ones carrying a real trade-off, the one
whose label is misleading, and the ones whose wording assumes knowledge the interface never gives
you. Options that do what their name says, such as Theme or Font size, are not repeated here.

Ctrl+, opens Settings from anywhere in the window, as clicking its tab does.

Where an answer says a setting does not do something, that is a measured or code-verified
statement, not a guess.

## How the Settings screen saves

**Nothing you change is written until you press Save settings**, with the exceptions each card
states. **Save settings** is enabled only while edits are pending, and Ctrl+S on the Settings tab
does the same. After a save, "Settings saved" shows beside the buttons until your next edit.
**Undo changes** returns every pending edit to the saved value. Pending means different from what
is saved: change a value and change it back, and nothing is pending any more. Edits to the SSH
gateways and the external tools stay pending until you save or undo them.

A card whose settings do not simply wait for Save shows a glyph beside its title: a lightning bolt,
a disk, or a new window. Hovering the glyph shows its meaning, a screen reader reads it as the
glyph's name, and the legend under the list of sections repeats it:

- **Applies immediately, kept on Save** (Appearance): the language, theme and accent are shown as
  you pick them; Undo changes returns to the saved look.
- **Applies to sessions opened after Save** (Terminal): a terminal already open keeps its font,
  its colours and the way it copies text.
- **Applies to connections opened after Save** (the SSH and RDP defaults, and Connection
  security): a connection already open keeps what it was opened with.
- **Saved immediately, not by Save** (Session tree, Application PIN, Master password,
  trusted host keys, trusted RDP certificates, trusted web and FTPS certificates): these write on
  the spot, so Undo changes cannot take them back.

The Git sync access token is written when you leave its field: clicking elsewhere, pressing
Ctrl+S, switching to another tab or closing Heimdall all write it. It is not written on each
keystroke, and Undo changes cannot take it back. The other Git sync fields wait for Save.

**Two settings ask before they are turned on.** Enable TFTP sharing and Record session
transcripts each ask for a confirmation when you press Save settings. Declining writes nothing
and leaves your edits pending.

**When Save is refused**, the message names the setting and the problem, the box in error turns
red and its tooltip gives the reason, the banner says how many settings need attention, and the
focus moves to the first of them, opening its section.

**If a configuration file is damaged.** Each save keeps the file it replaces as a last good copy,
`settings.json.bak` and `servers.json.bak`, beside it. If `settings.json` or `servers.json` is no
longer readable at startup (empty, zeroed or cut short, after a power cut for example), Heimdall
loads that copy instead, tells you which file was restored, and warns that changes saved after the
copy was made may be missing. The next save replaces the damaged file. With no usable copy,
startup fails as before.

**Reset defaults** returns every section to its factory value, as pending edits: nothing is written
until you save. It keeps your language, theme and accent, your sessions and SSH gateways, your
external tools and credential provider unlock secret, your skipped update version, and your
master password, PIN and Windows Hello enrolment. It does turn off the external credential
provider, the Credential Guard and Windows Hello requirements and the TFTP share, and resets the
Windows Hello grace period, the auto-lock delay and disconnect on lock; the confirmation lists
them. **Reset RDP defaults**, under the RDP sections, touches those sections only: the RDP connection watchdog, on Advanced >
Diagnostics, keeps its value.

**Search** - the box above the sections finds a setting by its label or its hint, tooltips included,
ignoring case and accents. It counts only what is on screen for you ("Result 2 of 5"); Enter
jumps to the next match, Shift+Enter to the previous one, opening its section and any collapsed
panel on the way. Ctrl+F on the Settings tab puts the cursor in it.

**Modified** - a setting whose value differs from its factory default shows a small "Modified"
badge after its field, with a **Reset** button beside it. A screen reader reads the badge as
"Modified from default:" followed by the default value, and the button as "Reset to the default
value:" with the same value. Reset puts that one default back as a pending edit, like a typed
change: nothing is written until you press Save settings, and Undo changes takes it back. The
markers compare what the screen holds now, unsaved edits included, with the same factory file
Reset defaults loads. Language, theme and accent are marked too, and Reset is the only way to put
their default back, since Reset defaults keeps them. The resolution presets are marked as a whole
list. Three things carry no marker: the credential provider unlock secret (a secret), the list of
external tools (your own entries, which a reset would delete), and anything saved immediately
(PIN, master password, Windows Hello, Session tree, trust lists).

**Find modified settings**, beside the search box, searches for that badge: the count is the
number of settings you changed from their default, and Enter walks through them. It is not a
filter: the other settings stay on screen.

## Settings file: export and import

The **Settings file** card on General copies your preferences to another computer, or keeps a
backup of them.

**Export settings...** writes the settings as last saved, not pending edits. Only settings this
screen edits are exported, so the file never holds a secret: no master password, PIN, Git access
token, credential provider unlock secret or SSH gateway, and no window position.
Settings that name a folder inside your user profile (tool paths, the log folder) belong to this
computer: Heimdall says how many there are and asks whether to include them.

**Import settings...** reads a file written by Export. Any other file, or a version this Heimdall
cannot read, is refused and nothing changes. Otherwise it lists the settings that would change,
each under the label this screen gives it, with its tab and section and its current and new
value (for example "Terminal > Terminal Appearance > Font size: 14 -> 18"), and asks. Accepted, they are loaded as pending edits and checked like typed values: nothing is
written until you press Save settings, and Undo changes puts everything back. A secret added to
the file by hand is ignored.

The settings that decide what Heimdall runs on this computer and how it protects your
connections and secrets come first, under **Check these first**, each shown in full. What runs
here: the credential provider and its commands, database and key file; the tool paths (Plink,
PuTTY, Psftp, OpenSSH, X11, editor, Citrix, Sysinternals, NirSoft and NanaRun); each external
tool by name and executable, marked when it runs as administrator, with its arguments, working
directory and hidden window when set; the shared session sources;
the tool packs and recipe folders; the PowerShell execution policy; and the Git sync address,
branch and switches. What protects you: NLA, strict server authentication and the RDP
redirections, microphone included; Credential Guard, Windows Hello, the automatic lock and the
master password delay; the SSH cryptographic policy, the SSH agent, the SSHFP check and the
`known_hosts` import; SFTP retries as root; clipboard writes from the terminal; session
transcripts; TFTP sharing; and the update check. Read them before accepting a file someone else
gave you. The other changes follow, and "and N more" counts only those. An export takes the user
name and token out of a `://` Git sync address, except that an `ssh://` address keeps its user
name and loses its password only. An address of the form `user@host:path`, or without an `@`,
travels as typed. An address that holds more than one `@`, or that cannot be read with
certainty, is left out of the file: the computer that imports it keeps its own.

## Locking Heimdall itself

Three controls, in the same screen, protecting three different things.

**Application PIN** is a screen lock. Heimdall stores a hash of your PIN and compares what you
type at startup. It stops someone who sits down at your unlocked machine from browsing your
server list. **It encrypts nothing.** Your saved passwords are protected by Windows DPAPI
whether or not you set a PIN, and someone holding your configuration file can strip the PIN out
of it.

**Master password** is encryption. What you type goes through Argon2id to derive a key, and that
key encrypts the credential store. Without it the stored secrets cannot be read, including by
something running under your own Windows account. Set this one if you want your credentials
protected at rest.

**Windows Hello unlock** replaces neither. It sits on top of the master password so you can
unlock with a fingerprint instead of typing it. **Ask for the master password again after**, under
it, sets how many days Windows Hello may unlock since the master password was last typed; then the
master password is asked once. 0 never asks again.

**Which do you actually want?** If the worry is a colleague using your unattended machine, the
PIN is enough. If the worry is the credential file itself, only the master password answers it.
The two stack, and setting a PIN when you meant the second gives you much less than it appears.

**Auto-lock after idle** and **Disconnect sessions when locking** need the master password: without it there is
nothing to lock the workspace behind, so both stay greyed out, with a line saying why, until the
master password is on. 0 turns auto-lock off.

## Security

**Security overview** - the first card of the Security settings lists, one line each, the choices on
this screen that affect security: RDP NLA and strict server authentication, TFTP sharing, session
transcripts, the PowerShell execution policy, the master password, auto-lock, disconnect on lock,
Credential Guard, Windows Hello before connecting, automatic update checks and the known_hosts
import at startup. It shows what the screen holds now, unsaved edits included, and tags a line
"Unsaved" while it differs from what is saved. A line marked with a warning icon is a documented
insecure choice: NLA off, TFTP on, transcripts on, the Bypass or Unrestricted execution policy, no
auto-lock with the master password on, update checks off, or the known_hosts import on. It says
why, and **Go to setting** opens the section, scrolls to the setting and puts the focus on it. The line
above the list says how many need attention, and a screen reader announces it when it changes.
Strict server authentication off is reported but not flagged: it is the Windows default, which
warns and asks.

**Network Level Authentication (NLA)** and **Strict server authentication** are in the RDP settings,
under Certificates, in the Connection security card.

**Network Level Authentication (NLA)** - the remote machine authenticates you *before* opening
a desktop session. Leave it on. Turn it off only for targets that cannot do it, such as most
Linux `xrdp` servers, which do not implement CredSSP at all. With NLA off you will land on the
remote login screen instead of being logged in directly. In External mode with NLA off,
Heimdall does not hand your stored password to `mstsc.exe`: nothing checks the server's
identity on that path, so the Remote Desktop prompt asks you for it, and a notice says why.
In Embedded mode with NLA off, the saved password is sent only when you trusted the server's
certificate; otherwise the session opens with the user name filled in and a notice says the
password was not sent.

**Strict server authentication** - refuses to connect if the server's identity cannot be
verified. It is off by default because many internal RDP servers use self-signed certificates,
which cannot be verified by design. Turning it on is safer and will break connections to those
servers.

**Require Credential Guard** - refuses to start an RDP session, embedded or external (through
mstsc), unless Windows Credential Guard is running on **your** machine. Credential Guard isolates
the secrets your own machine keeps in memory; it is not Remote Credential Guard and does not
change how credentials are sent to the remote server. The check covers your local machine, not
the target. A session is refused as well when the state of Credential Guard cannot be read, or is not read within 10 seconds.

**Require Windows Hello before connecting** - asks for your Windows Hello factor before a
connection starts. **Re-verify after** sets how long a successful check stays valid, so you are
not prompted on every tab.

## Credentials from an external vault

**Use external credential provider** - lets Heimdall fetch a password by running a command,
typically a password manager CLI such as KeePassXC, Bitwarden or 1Password.

**Username command (optional)** - this one is easy to miss and it answers a common complaint.
Without it, only the *password* comes from the vault and the username stays whatever the
profile says. Fill it in and the username is fetched too, by a second command - but only for a
profile that has no username of its own: a profile that names one keeps it, and the command does
not run. When it does run, the vault is unlocked a second time for that connection.

**Unlock secret** - passed on the command's standard input, for vaults that need to be unlocked
first. Bitwarden and 1Password additionally need a session established outside Heimdall
(`BW_SESSION`, `op signin`); Heimdall does not establish those for you. The secret is cleared from memory when the workspace locks and restored when you unlock it.

**Use only the first line of output** - off by default. Some CLIs (KeePass2 KPScript, `pass`)
print the secret followed by other fields: turn it on for those. The KPScript and `pass` presets
turn it on themselves. Leave it off if your password legitimately contains a newline. Either way
only the final line break is removed: a password that begins or ends with a space keeps it.

**Command timeout** - how long the password command may run before Heimdall gives up on it, from
1000 to 120000 ms. Raise it for a vault that asks you to confirm each request. When it runs out,
Heimdall stops the command and every process it started: a `gpg-agent` that `pass` or `gopass`
started for that lookup is stopped too, and the passphrase it had cached with it.

The vault entry is looked up by the profile's **Vault entry name** if you set one, and by the
profile's display name otherwise. Set it when the entry in your vault is not named exactly like
the entry in Heimdall.

**Test** - type the name of an entry of your vault in **Vault entry to look up**, then click
**Test**: the command runs for that entry, as it would for a connection. The result says whether
the password was found (and the username, when a username command is set), whether the tool
could not be started, or whether the command ran past the timeout.

An SSH or SFTP profile that signs in with a key still asks the vault, quietly: the password is sent with the key for a server that wants both, and an entry that is missing is not reported. With a username command (or the Credential Manager), the SSH username of a profile becomes optional, since the vault fills it in. The vault entry name of a profile is on its General tab, under **External vault**. When a restore or a tab's Reconnect cannot get the password, the reason is shown on the status line rather than in a dialog.

## RDP and memory

**Hardware-accelerated rendering** - **off by default since v2026.082401, and the setting that
matters most.** With it on, the RDP control builds a Direct3D device and a decoding context for
every session you open. Three concurrent sessions at 1920x1080 measured 1146 MB with it on and
763 MB with it off, a third of the footprint and 840 fewer Windows handles. The trade is that
decoding moves to the processor: no difference was measurable on idle desktops or scrolling text,
and a session showing video was not measured. Switch it back on, globally or for one server, if a
session feels less smooth.

**Keep bitmap cache on disk** - this checkbox used to be called "Bitmap caching", which was
misleading, so it was renamed. It decides whether the bitmap cache is written **to disk** between
sessions, so a reconnection can reuse it instead of redrawing. **It does not control the in-memory
cache.** Turning it off frees no memory and costs you the disk cache. Leave it on.

**Color depth** - 32-bit by default. Lowering it to 16-bit saved no measurable memory in
testing. Lower it if you are short of bandwidth, not if you are short of memory. The accepted
values are 16, 24 and 32: those are the depths the Remote Desktop control and the `.rdp` format
know, and a lower depth in an imported file (a 256-colour or 15-bit mRemoteNG profile, a
`session bpp` below 16) is brought to 16, which is what the session was given before the bound
said so.

**Width, Height** - the default desktop size of a new session, and the other settings measured
to change memory use: a smaller session costs about 86 MB less than 1920x1080. With **Dynamic
resolution** on, the session follows the Heimdall window instead.

**Resolution presets** - the sizes an embedded session offers in its resolution menu, one
`WIDTHxHEIGHT` per line. The list is checked when you leave the box: the width must be 200 to
7680 and the height 200 to 4320. A line that does not fit is quoted in the error and Save is
refused until it is corrected; nothing is dropped behind your back.

Full measurements are in [RDP memory and session tuning](RDP-PERFORMANCE.md).

**Warn above this many open sessions** - past this number of embedded sessions, a banner says
what they cost; nothing is refused. Each one costs roughly 194 MB, RDP the most. The SFTP pane
that opens beside an SSH session and the file pane of a local shell are not counted.

**Dynamic resolution** - lets the session resize with the window instead of reconnecting.
Leave it on unless a server misbehaves when the resolution changes mid-session.

**Multi-monitor** - spans the session across your monitors. It multiplies the session geometry,
so it multiplies the memory cost.

## Timeouts, and why there are so many

The advanced timeouts exist because different failures need different patience. You rarely need
to touch them.

**RDP connection watchdog timeout** - how long to wait for a connection before declaring it
failed. Raise it for slow or distant servers. 0 turns the watchdog off.

**Resolution stabilization delay after connect** - a pause before resizing is allowed, so a
session that is still negotiating its geometry is not immediately resized again. 0 turns the
pause off.

**Credential autofill watcher timeout** - how long Heimdall watches for the credential
prompt of an RDP session, embedded or external, in order to fill it. In an embedded session
whose profile has a saved password, it also decides how long the connection waits for a
sign-in, including when you type the password because the server refused the saved one: this
delay or the connection watchdog, whichever is longer, plus 15 seconds. Without a saved
password, or when Heimdall withholds it because the server's identity is not verified and NLA
is off, only the connection watchdog applies. With the watchdog at 0, there is no limit.
When the profile names an RD Gateway, Heimdall does not watch for the prompt, because it can be the
gateway's and the saved password is the server's: type the gateway password yourself. An
embedded session then gets the longer wait with or without a saved password, unless the watchdog
is at 0. Heimdall therefore gives up later on a gateway that does not answer: after 105 seconds
with the default settings, instead of 45 without a saved password before.

**.rdp file and credential cleanup delay** - external mode writes a temporary `.rdp` file and a
credential; this is how long Heimdall waits before deleting them, so `mstsc.exe` has time to
read them. If Heimdall exits before the delay elapses, both are released at exit; after a
crash, they are reclaimed at the next startup or the next external launch.

**Idle Remote Desktop controls kept for reuse** and **Idle control expiry** - when an embedded
RDP tab closes, its control is kept alive so the next connection reuses it instead of paying
about 66 kernel handles for a new one; each idle control holds about 300 MB. The first setting
says how many are kept (0 to 8, 0 creates a control per session), the second how many minutes
an idle one is kept before its memory is released (0 keeps it until Heimdall exits). Both apply
without a restart. See [RDP-PERFORMANCE.md](RDP-PERFORMANCE.md).

**Session keep-alive interval** and **Anti-idle interval**, in the RDP settings, are different things.
Keep-alive is protocol traffic that stops the *server* dropping an idle session. Anti-idle
simulates activity so the remote *desktop* does not lock; 0 turns it off.

**SSH keep-alive interval** (SSH & SFTP > Session, 5 to 600 seconds) is the SSH counterpart of
keep-alive: how often Heimdall sends SSH keep-alives on terminal sessions, SFTP, tunnels and
gateways, so that a firewall or the server does not drop an idle connection.

## Background probes

**Enable background reachability probes** - off by default. To turn it on, tick the box in
`Settings > Advanced > Diagnostics` and save; it then stays on. Installations that had the probes on
before this default changed are switched off once, and ticking the box again keeps them. While they
are off, the ring of a session that is not connected stays grey and its tooltip gives the session
state; **Test reachability** in the session's right-click menu checks one session on demand and
shows the result in the status bar.

When the probes are on, Heimdall periodically opens a TCP connection to
each configured server to colour the dot in the session tree. Servers reached through an SSH
gateway (set on the session or inherited from its folder's defaults) or through an RD Gateway are
not probed, since from your machine they would always look down; their ring's tooltip says "Behind
SSH gateway - not probed" or "Behind RD Gateway - not probed". This is why a server's logs show
one short connection per interval from your machine even when you are not connected. It is not
a connection attempt and it does not authenticate.

**Check interval**, **Probe timeout** and **Max concurrent probes** control how often, how long
and how many at a time. Leave the whole thing off if you manage many servers and the noise in
their logs matters more to you than the status dots.

An administrator who wants the probes on for new users writes
`"sessionHealthProbesEnabled": true` in `config/settings.default.json`, which is read at first start
and by a reset to defaults. The former key, `sessionHealthMonitorEnabled`, has no effect.

An administrator can forbid the probes for every user of a machine, a shared jump host for
example. The switch then shows off and greyed out, with a line saying your organisation set it. In
an elevated terminal:

```powershell
reg add "HKLM\Software\Policies\Heimdall" /v SessionHealthMonitor /t REG_DWORD /d 0 /f
```

Restart Heimdall afterwards. When logging is on, its log then has a line that starts with
`Background reachability probes: off; set by: organisation`. Details and limits are in
[SECURITY.md](SECURITY.md#reachability-probes-machine-policy).

## Modes

**Default RDP mode** - `Embedded` renders the session inside a Heimdall tab. `External` launches
`mstsc.exe` in its own window, with credentials filled in for you (except with NLA off, see
Security above). External uses more memory per
session but isolates each session in its own process.

**Default SSH mode** - `Embedded` uses the built-in SSH.NET terminal. `External` uses PuTTY, which needs
**PuTTY path** set. `OpenSsh` runs Windows OpenSSH (`ssh.exe`) inside ConPTY after Heimdall has
decided the server's host key itself; `ssh.exe` only sees a temporary owner-only `known_hosts` file holding
that key and never prompts about host keys.

**Apply to all saved sessions** - beside each default mode, rewrites the mode of every saved
session of that protocol (the SSH one touches SSH sessions only) and saves the chosen default at
the same time. The confirmation says how many sessions will change, and it cannot be undone.
Your other pending edits on the Settings screen are left pending.

## Logging

**Write the application diagnostics log** writes Heimdall's own log: its events and errors.
**Record session transcripts** additionally records the content of terminal sessions to **Session
log directory**. The second one records what you typed and what came back, passwords or tokens
echoed to the terminal included, so consider where that directory lives; Heimdall asks before it
turns it on. A new **Session log directory** is used after Heimdall restarts.

**Delete transcripts older than** (0, the default, keeps everything; otherwise 7 to 3650 days)
deletes expired transcripts at startup and each time you save the settings. It deletes only
Heimdall's own transcripts, recognised by the header Heimdall writes at the top of each one, so
another tool's logs kept in the same folder are left alone. A long transcript split into
continuation files is deleted as a whole, and only once the newest of its files has expired. A
transcript still being written, the connection event log and the file operations log are never
deleted.

**Settings that no longer exist** - `EnableEventLog`, `EnableSessionPersistence` and
`EmbeddedIdleTimeoutMs` were in the settings type but nothing read them, so changing them in
`settings.json` did nothing. They are retired. A `settings.json` that still carries them loads
normally and keeps them as they are.

## Legacy migration

**What "legacy" means here** - Heimdall replaced an earlier PowerShell tool called
**RDPManager**. This section concerns only people who used it. If that name means nothing to
you, nothing here applies.

At first start, Heimdall looks in the folders around itself for an `RDPManager` folder holding a
`config/servers.json`, and offers to import it. Decline, and it fingerprints that data so it
stops asking.

**Offer legacy migration at next startup** clears that refusal. Two conditions must still hold
at the next start, and this is the part that surprises people: the old folder must still be
there, **and your current server list must be empty**. Heimdall never offers to merge an import
into an inventory you have already built. Click it with servers already configured and nothing
will happen at the next start, with no message to explain why.

## File sharing

**Enable TFTP sharing** (Security > File sharing) adds a small TFTP server to a folder share,
for pushing firmware and configuration to network gear that speaks nothing else. TFTP has no
authentication and no encryption of any kind: while a folder is shared, anyone who can reach the
port can read every file in it. The TFTP server is read-only; it accepts no uploads. Turn it on
for a trusted LAN for the length of the transfer, and turn it off afterwards.

Ticking the box changes nothing by itself: pressing Save settings asks for a confirmation, and
only then is TFTP turned on and a running share restarted with it. Undo changes before Save
leaves the share as it was.

## SSH gateways, PuTTY and Plink

**SSH Gateways** are jump hosts. You declare a machine that is reachable, and Heimdall routes
sessions through it to machines that are not reachable directly. This is the setting to look for
when a server is only accessible from inside a network you reach over SSH.

Renaming a gateway is reflected at once on every session that routes through it: the badge
and tooltip in the tree, the detail pane, and the `{Gateway}` token of external tools. Editing a
gateway also reaches the "Route via" list of every open network tool, which keeps its selection
and dials the edited host on its next run; a run already in progress keeps the tunnel it opened.
Deleting the selected gateway puts the tool back on a direct connection and says so on its error
line. What an open connection shows on its tab, in the Tunnels panel and on a certificate
question is the name the connection was made through, and it stays so.

**Path to plink.exe** is needed only for the PuTTY-based paths: Pageant keys,
keyboard-interactive servers, and the Plink fallback. Key files alone need nothing here.
Left at its default value (`C:\Program Files\PuTTY\plink.exe`), the field means "use the Plink
shipped with Heimdall when present", even when PuTTY is installed on the machine; any other path is used as is.
A PuTTY fork installed at the default path (a smart card build, for example) is therefore no
longer used unless the field points to it at another location.
**PuTTY path** is needed only when SSH mode is set to External; left blank it is looked for next
to plink.exe. A path typed where there is no file says "No file at this path." under the field;
an empty field says nothing.

**Import the OpenSSH known_hosts file at startup** (SSH & SFTP > Host keys) adds the host keys of
your `.ssh/known_hosts` to Heimdall's trusted list each time Heimdall starts, and applies its
`@revoked` rules (these are applied at every startup, whatever this setting says, because a
revocation only blocks keys). A key that differs from one Heimdall already trusts is not replaced.
`@cert-authority` rules are never imported silently: a CA vouches for every host it matches, so
review them in the Import trusted SSH hosts dialog, where they are unticked by default, or add one
in the Trusted host keys editor, which asks you to confirm. To lift a `@revoked` rule that came
from the file, remove it from the file and from the Trusted host keys list.

**Import known_hosts**, at the top of the **Trusted host keys** card (SSH & SFTP > Host keys), first
asks which file to read: the Open dialog starts on your OpenSSH `known_hosts` when it exists, and
Cancel imports nothing. The host keys and `@revoked` rules of the chosen file are imported without a
review step. A key that differs from one Heimdall already trusts opens **Resolve known_hosts
conflicts**, where you choose which to keep, and `@cert-authority` rules are left out (review them
in the Import trusted SSH hosts dialog). A line whose key-type label does not match its key, and a
key that is revoked, are refused and counted in the import status.

**Confirm before SSH agent signs authentication** (SSH & SFTP > Connection) prompts with the target
host, key type, fingerprint, and comment before an SSH agent signs a sign-in made by Heimdall's
built-in SSH client (sessions, SFTP, gateways, tunnels, key deployment, and rotation). Connections that
run through plink (every session with agent forwarding on, and the retry through plink after the
built-in client is refused, for a session or for a single SSH gateway that names no agent key), external PuTTY or Windows
OpenSSH (`ssh.exe`) are signed by the agent without this prompt;
use the agent's own confirmation if it has one. Heimdall tries the key file and the password before the
agent keys. If you decline a key, it moves on to the next agent key, and to any method of the profile
that the server still accepts and that has not run yet; otherwise the connection fails as a declined
signature. It does not ask about that key again in the same connection. After a decline, no retry (plink, the plink fallback of a gateway, the SFTP
password retry) signs that key without asking. While the setting is on, a profile that uses one
of these paths shows a warning in its editor and at connect; the connection is never refused. **SSH agent lookup timeout**
bounds how long Heimdall waits when enumerating keys from local agents. It does not bound the
signature itself: the agent always has 30 seconds to sign, which leaves you time to answer its
confirmation window.

**SSH cryptographic policy** (SSH & SFTP > Session) lets you choose between `Standard`,
`StrictModern` (ANSSI / SecNumCloud modern algorithms only), and `LegacyCompatible` globally, with
per-profile overrides in the session dialog. **Allow remote OSC 52 clipboard write (opt-in)**
(Terminal) is off by default and only permits write-only clipboard updates capped at 128 KiB (read
queries `?` are always blocked), one per second at most and never while the workspace is locked.
Turning it off applies to open sessions at once.

**Copy text as soon as it is selected** (Terminal) is off by default. Off, selecting text copies
nothing: right-click or Ctrl+C copies a selection you made that is still visible, then clears it;
without one, right-click pastes and Ctrl+C interrupts. On, selecting copies at once, right-click
always pastes and Ctrl+C always interrupts, as in earlier versions. It applies to terminals opened
after you save; the recording player behaves like the terminal it is opened from.

**Tunnel auto-reconnect max attempts** (Tunnels / SSH & SFTP, 1 to 20, default 5) bounds opt-in
automatic tunnel recovery with exponential backoff (`2s`-`32s`) when a supervised manual tunnel or
preset drops unexpectedly. Reconnection aborts fail-closed without retrying on host-key mismatches,
revoked keys, authentication rejections, agent signing declines, an SSH agent that does not answer,
or user cancellations. A background
reconnect never opens a prompt: when the server's host key is not already trusted, the gateway asks
for a sign-in answer or the agent needs a signing confirmation, it stops and the status bar says
which (for a host key: "Open the tunnel again to review it"); use the **Reconnect tunnel** button on
the tunnel's row to answer.

## Third-party tool detection

**Sysinternals, NirSoft and NanaRun directories** - Heimdall does not ship these suites. Point it
at a folder where you have already installed one, and the tools it finds there appear in the
toolbox. Leave them empty and Heimdall simply offers its own built-in tools. A folder typed
where there is none says "No folder at this path." under the field.

## External editor

The editor opened when you edit a remote file over SFTP. Left empty, Heimdall opens the file in
Notepad.

## Where a setting's range lives, and what happens outside it

Every numeric setting that has a recommended range declares it once, on the setting itself, in
`AppSettings`. The loader, the settings screen, the message the screen shows and both
translations read that one declaration; none of them holds a number of its own. Before this,
the same bound was written in four places by hand and they had drifted apart.

The two readers do different things with a value outside the range. The settings screen refuses
to save it and names the bound. The loader, reading `settings.json`, keeps the value exactly as
written and logs a warning saying so: a file written by a newer Heimdall must survive an older
one, so the loader never rewrites what it does not understand. Whether an out-of-range value
then has an effect is decided where the setting is used. A setting whose "off" value is zero
declares that too, and zero is accepted without a warning.

## Related

- [RDP memory and session tuning](RDP-PERFORMANCE.md)
- [User Guide](USER-GUIDE.md)
- [Troubleshooting](TROUBLESHOOTING.md)
