<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Tools Reference

*Also available in French: [fr/TOOLS.md](fr/TOOLS.md).*

Developer reference for Heimdall's built-in tools, external tool
providers, and tool-hosting infrastructure.

## Overview

Heimdall ships 59 built-in tools registered by `ToolRegistry`. The raw
`Entry(` token appears more often in `ToolRegistry.cs` because it also matches
the internal `ToolEntry` record, the dynamic external-tool registration path,
and the private helper method. The effective built-in count is the set of
registry entries in the constructor:

- Network: 17
- Security: 16
- Encoding: 6
- System: 14
- External native tools: 6

External provider tools are detected at runtime and appended to the registry
after startup scans. They are not part of the 59 built-in count.

## Built-In Tool Catalog

Names below are sourced from `locales/en.json`; IDs are the stable registry
keys used by command palette, tabs, split panes, and tool lookup.

### Network

| ID | Name | Pack |
|---|---|---|
| `PING` | Ping Monitor | Network diagnostics |
| `DNS` | DNS Lookup | Network diagnostics |
| `CERT` | Certificate Inspector | Network diagnostics |
| `PORTSCAN` | Port Scanner | Audit and reconnaissance |
| `SUBNET` | Subnet Calculator | Essentials |
| `IPCONV` | IP Address Converter | Essentials |
| `HTTP` | HTTP Status Codes | Essentials |
| `WHOIS` | WHOIS Lookup | Network diagnostics |
| `HTTPHEADERS` | HTTP Header Analyzer | Network diagnostics |
| `BANNER` | Banner Grabber | Audit and reconnaissance |
| `TCPTRACE` | Traceroute | Network diagnostics |
| `SNMPWALK` | SNMP Walker | Audit and reconnaissance |
| `ARPMON` | ARP Monitor | Network diagnostics |
| `FWTEST` | Firewall Tester | Audit and reconnaissance |
| `NETMAP` | Network Cartography | Audit and reconnaissance |
| `NETCALC` | Network Calculator | Essentials |
| `TCPPING` | TCP Ping | Network diagnostics |

### Security

| ID | Name | Pack |
|---|---|---|
| `HASH` | Hash Generator | Essentials |
| `HMAC` | HMAC Generator | Essentials |
| `PASSWORD` | Password Generator | Essentials |
| `SSHKEY` | SSH Key Generator | Essentials |
| `CERTGEN` | Certificate Generator | Essentials |
| `JWT` | JWT Parser | Essentials |
| `TOTP` | TOTP Generator | Essentials |
| `PWDAUDIT` | Password Auditor | Essentials |
| `SSHAUDIT` | SSH Key Auditor | Essentials |
| `SSHSERVERAUDIT` | SSH Server Audit | Audit and reconnaissance |
| `TLSAUDIT` | TLS Auditor | Audit and reconnaissance |
| `DNSSEC` | DNS Security Checker | Network diagnostics |
| `SMBENUM` | SMB Enumerator | Audit and reconnaissance |
| `DEFAULTCREDS` | Default Credential Scanner | Audit and reconnaissance |
| `CVELOOKUP` | CVE Lookup | Essentials |
| `SECNUMCLOUD` | SecNumCloud Audit | Audit and reconnaissance |

### Encoding

| ID | Name | Pack |
|---|---|---|
| `BASE64` | Base64 Encoder / Decoder | Essentials |
| `URLENC` | URL Encoder / Decoder | Essentials |
| `JSON` | JSON Formatter | Essentials |
| `REGEX` | Regex Tester | Essentials |
| `DIFF` | Text Diff | Essentials |
| `TEXTCASE` | Text Case Converter | Essentials |

### System

| ID | Name | Pack |
|---|---|---|
| `CHMOD` | Chmod Calculator | Essentials |
| `DATETIME` | DateTime Converter | Essentials |
| `UUID` | UUID Generator | Essentials |
| `ULID` | ULID Generator | Essentials |
| `CRONTAB` | Crontab Builder | Essentials |
| `LOGVIEW` | Log Viewer | Administration |
| `HOSTS` | Hosts File Editor | Administration |
| `SSHCONFIG` | SSH Config Generator | Essentials |
| `CRONJOB` | Cron Job Manager | Administration |
| `SERVICES` | Service Status Dashboard | Administration |
| `NOTES` | Notes | Core (permanent) |
| `DIAGRAM` | Diagram Editor | Administration |
| `CMDLIB` | Command Library | Core (permanent) |
| `PRIVLAUNCH` | Privilege Launcher | Audit and reconnaissance |

### External Native

| ID | Name | Pack |
|---|---|---|
| `WOL` | Wake-on-LAN | Network diagnostics |
| `OPENPORTS` | Open Ports | Network diagnostics |
| `NETIF` | Network Interfaces | Network diagnostics |
| `ROUTES` | Route Table | Network diagnostics |
| `DNSBATCH` | DNS Batch Resolver | Network diagnostics |
| `WIFI` | WiFi Networks | Network diagnostics |

## Tool Infrastructure

`ToolRegistry` is the single source of truth for built-in tool metadata and
factory creation. Adding a built-in tool means adding one registry entry plus
the corresponding `IToolView` implementation.

`ToolDescriptor` carries the stable metadata:

- `Id`: short lookup key such as `PING`
- `Category`: `Network`, `Security`, `Encoding`, `System`, or `External`
- `CategoryLabelKey`: i18n key for the category header
- `LabelKey`: i18n key for the display name
- `LabelWithArgKey`: optional i18n key for command-palette suggestions with a
  target argument
- `CommandPrefixes`: command palette aliases
- `IsNetworkTool`: whether standalone launch should prompt for a target
- `IconResourceKey`: XAML geometry resource key
- `DescriptionKey`: optional explicit description key; when null, the UI uses
  the `ToolDesc{Id}` convention
- `Pack`: the `ToolPack` the tool belongs to (`Core`, `Essentials`,
  `NetworkDiagnostics`, `Administration`, `Audit` or `Recipes`); null for
  detected external tools, which belong to no pack
- `ExternalProviderName`: provider display name of a detected external tool;
  null for built-in tools
- `RecipeAuthor`, `RecipeDescription`: the author and the description written in
  a recipe file, set only for a recipe tool (display only, never verified)

The Pack column of the catalog tables above shows the pack of each built-in
tool. A tool whose pack is turned off in Settings, or forbidden by the machine
policy, is hidden from every listing and refused when something tries to open
it; the registry itself keeps the full catalogue. See
[Tool packs](FEATURES.md#tool-packs) for the user side,
[Tool Architecture](ARCHITECTURE.md#tool-architecture) for the mechanism and
[SECURITY.md](SECURITY.md) for the machine policy and its limits.

`IToolView` is the runtime contract for tool views. It exposes:

- `Initialize(ToolContext?, LocalizationManager?)`
- `CanClose()`
- `Dispose()`

`ToolsTabPopulationService` builds both the full Tools tab and the sidebar
Tools tree from the registry. It owns favorites, recents, search filtering,
category grouping, tool cards, and context inheritance.

`SidebarToolCategoryViewModel` and `SidebarToolItemViewModel` back the sidebar
Tools tree. Search uses precomputed lower-case searchable text (`name +
aliases`) so filtering does not allocate repeatedly.

Icons use geometry resources such as `Geo.Tool.PortScanner` and category brush
resources such as `ToolNetworkBrush`. `ToolRegistry.GetGeometryKey()` and
`ToolRegistry.GetCategoryBrushKey()` exist for XAML converters that do not
have DI access.

Gateway routing is view-level, not purely registry-level. `ToolGatewayConnector`
creates an SSH client for remote command execution through an SSH gateway and
requires, before connecting, a pinned gateway host key or a trusted
`@cert-authority` rule that covers the gateway. Current views with a
`CmbRouteVia` route selector are:

- `BannerGrabberView`
- `CertInspectorView`
- `DefaultCredentialView`
- `DnsLookupView`
- `DnsSecurityView`
- `FirewallTesterView`
- `HttpHeaderAnalyzerView`
- `NetworkCartographyView`
- `PingToolView`
- `PortScannerView`
- `SecNumCloudAuditView`
- `SmbEnumeratorView`
- `SnmpWalkerView`
- `SshServerAuditView`
- `TcpTracerouteView`
- `TlsAuditView`
- `WhoisLookupView`

In `SecNumCloudAuditView` the selector only fills the scope with the subnets the
gateway sees; the audit checks, ACC-01 included, run from this computer.

Tools that shell out through a gateway must keep per-probe timeouts and
explicit shell selection. For `/dev/tcp` checks, use `timeout ... bash -c ...`
so filtered ports do not leave remote shell processes running after the SSH
command channel is killed.

## External Tool Providers

Runtime-detected third-party tools use `IExternalToolProvider`,
`ExternalToolProviderService`, `ExternalToolInfo`, and
`ExternalToolWrapperView`.

Current provider implementations:

- `SysinternalsToolProvider`: scans Sysinternals tools such as PsExec, PsInfo,
  PsList, PsService, PsPing, Tcpvcon, Autorunsc, Sigcheck, AccessChk, Handle,
  ListDLLs, Disk Usage, and Whois.
- `NirSoftToolProvider`: scans NirSoft tools such as PingInfoView, CurrPorts,
  NetworkLatencyView, WakeMeOnLan, FastResolver, CountryTraceRoute,
  DNSDataView, NetResView, NetworkInterfacesView, WifiInfoView,
  Wireless Network Watcher, FullEventLogView, TaskSchedulerView, USBDeview,
  BlueScreenView, and ProduKey.
- `NanaRunToolProvider`: scans CLI-capable NanaRun project tools currently
  represented by MinSudo and SynthRdp.

`ExternalToolProviderService.ScanAll()` aggregates providers and applies
user-configured search paths from `AppSettings` (`SysinternalsPath`,
`NirSoftPath`, `NanaRunPath`). Detected tools are registered into
`ToolRegistry` as dynamic `ToolDescriptor` entries using IDs in the format:

```text
EXT:PROVIDER:TOOLID
```

An imported recipe is registered as `RCP:<recipe id>`, category `External`, pack
`Recipes`.

`ExternalToolWrapperView` launches the detected executable, applies `{Host}`
and `{Port}` placeholders from `ToolContext`, captures stdout/stderr, and
displays output as text or structured data depending on `OutputFormat`.
Tools with `RequiresElevation` show an upfront elevation warning.

Licensing rule: third-party binaries are detected and wrapped only. Do not
redistribute NirSoft, Sysinternals, NanaRun, or other third-party tools inside
Heimdall packages unless their license explicitly allows it.

## Recipes

A recipe is one text file that describes a tool: a program that is already on
the computer, the fields the user fills in, the arguments given to the program
and the way its output is shown. Importing the file adds the tool to Heimdall,
next to the built-in ones. The short version is in
[FEATURES.md](FEATURES.md#recipes); what the rules below do and do not protect
against is in [SECURITY.md](SECURITY.md#recipes).

### What a recipe is, and what it is not

- It is one JSON file, in UTF-8 (a byte order mark is accepted), named
  `*.heimdall-recipe.json`, at most 64 KiB.
- It runs a program that is already on the computer. It ships no script and no
  binary, and nothing is downloaded for it.
- It never runs through a shell. The program is started directly, and each
  token of the argument list reaches it as one separate argument: nothing is
  split, quoted or joined on the way.
- It is not signed and not reviewed. The author written in the file is shown as
  unverified wherever the tool appears.
- It is as dangerous as the program it names and the arguments it gives. The
  rules below narrow what a recipe can ask for; they do not make one safe. The
  import preview is the real barrier: read it, and import only what you trust.

### Using a recipe

**Turn the pack on.** The Recipes pack is off by default, on a fresh install
and on an install that already existed (a one-time step at the first start of
this version lists it among the turned-off packs, and never turns it off again
once you have turned it on). The pack counts as off until that step has run or
you have turned the switch on and saved, so a start where the step could not run
(a settings file written by a newer Heimdall is never written to) does not leave
it on. The switch is in
`Settings > Advanced > Tools & integrations > Tool packs` and carries a warning
line. When the organisation forbids the pack by policy, the switch is off and
disabled and import is refused (see [SECURITY.md](SECURITY.md#recipes)).

A settings file imported with **Import settings** never turns the pack on by
itself. A file exported by an earlier version leaves it as it is. A file exported
by this version turns it on only when it comes from an installation where the pack
was on; the confirmation then shows a line of its own, "Turns the Recipes pack
on", among the lines to check first.

**Import.** In `Settings > Advanced > Tools & integrations > Recipes`, choose
**Import a recipe...** and pick the file. Import is possible while the pack is
off: the recipe is stored, and the confirmation says it will not appear in the
Tools tab until the pack is on. Heimdall then:

1. refuses the file, listing every problem with its line and column, when it is
   not a valid recipe (see "What is refused" below);
2. resolves the program and refuses the file when that program may not run;
3. shows a preview and waits for a confirmation. Nothing is written before it.

**Read the preview.** It shows, in this order: a warning that the recipe was
written by someone else and cannot be verified; for a replacement, what changes;
the program that will run, as the full path found on this computer, and the
program text as written in the file; every argument, one per line between
brackets, exactly as written in the file, with a nested list marked as one that
is kept or dropped as a whole; the name, the author (marked unverified), the id,
the version and the description; every field with its type, whether it is
required (a switch is neither required nor optional, and a field with a default
says "always sent"), its default, its choices,
its pattern, its maximum length, its range (`range: 1 to 100`, `minimum: 1` or
`maximum: 100`) and its hint, and the arguments a switch adds when it is on and
when it is off; every translation of the recipe (the language, the name, the
description, the field labels and the field hints), since the open tool shows it
instead of the English text when the interface is in that language (the title of
the tab in the strip, the tool lists, the search and Settings show the name
written in the recipe); whether the recipe reads the host and the port of the
selected session; how the output is shown (for a table read from CSV, the
character that separates its cells), how it is decoded, what happens to
standard error, the exit codes that count as success and the icon (an icon key
this version of Heimdall does not know is said so, and the default icon is
shown); and the timeout. A control or invisible character is written as
`\uXXXX`. In the
program, the arguments and the defaults, every character outside printable ASCII
is written as `\uXXXX` too, so a look-alike letter cannot pass for the ASCII
one.

**Where the tool appears.** In the Tools tab under a Recipes heading, in the
sidebar Tools tree and in the command palette, marked "Unverified recipe by
{author}" on the card, the row and the tab title. Open it, fill the fields and
choose **Run**; **Stop** ends a run under way. The output is shown as text or as
a table (see `output`). When the recipe keeps standard error apart, it is shown
under "Error output". The status line says whether the run succeeded, failed
with an exit code, timed out, was cancelled or could not be started.

**What happens at each run.** Before anything starts, Heimdall checks that the
pack is on and the recipe is still imported, that a session is selected when
the recipe needs one, and every value typed (see "What is refused" below). It
then resolves the program again and compares the result with the path recorded
at import: when the program now resolves to another file, or no longer
resolves, the run is refused and the message asks you to import the recipe
again. It creates a fresh, empty working folder for the run under
`Heimdall-recipe-runs` in your temporary folder (in a subfolder named after the
data folder in use, so that two instances never share it), not in the data folder (so a
program does not start next to the settings of Heimdall), and
removes it afterwards (the leftovers of an earlier crash are removed at start).
The program starts without a window, with its standard input closed, with the
rights and the environment of Heimdall itself, created suspended and placed in a Windows job object before its first instruction
runs, which ends the processes it started when the run ends (some endpoint
protection tools may flag a process that is created suspended and then resumed as a
suspicious pattern); when Windows refuses to create
the job or to place the program in it, the program runs without the job, the
run reports that the job was unavailable, and only a run that is stopped or times out kills the process tree. At most
1 MiB of output is kept per stream (2 MiB in all when standard error is kept
apart): the rest is read and discarded, and a line says the output was cut. The
cap counts bytes, not characters, so a UTF-16 output keeps half as many
characters as a UTF-8 one of the same size. The run ends at the timeout of the
recipe, and also when the pack is turned off or becomes forbidden.

**Replacing or removing a recipe that has a tab open.** A tab keeps the recipe
it was opened with. Once that recipe is replaced, or removed and imported
again, the tab says "This recipe was replaced or removed after this tab was
opened. Close this tab and open the tool again." in its header, **Run** is
disabled, and a run refuses to start. Opening the tool never focuses such a
tab: it opens a new one.

**Replace.** Importing a file whose `id` is already imported is a replacement.
The preview is titled "Replace recipe" and states the old and the new version,
and whether the arguments, the fields and the program changed. Each of the
author, the name, the description, the translations, the output and its
encoding (and, for a table read from CSV, its separator), the way standard error
is kept, the success exit codes, the timeout and the icon is also said on a line
of its own, as "unchanged" or "changed", comparing the parsed recipes and not
the bytes. The fields line compares every property of every field, the ranges,
the hints and the two lists of a switch included, and the translations line
compares the field labels and the field hints.

**Export.** The export button of a recipe in the Settings list writes a copy of
the file exactly as it was imported. It refuses when the stored file no longer
matches what was imported.

**Remove.** The remove button asks first. The tool disappears, and anything
saved that uses it becomes unavailable.

**Where recipes are stored.** One file per recipe in the `recipes` folder of the
data folder (named after the id), plus an index that holds, for each recipe,
the SHA-256 of the imported bytes and the program path resolved at import. A
recipe whose file was changed, or that was dropped into the folder by hand, is
not loaded. At most 200 recipes can be imported. The Settings export does not
carry recipes.

**The folders recipes may run programs from.** A recipe may always run a program
from the Windows folder, Program Files and Program Files (x86). To allow another
folder, use **Add a folder...** in the same Recipes section of the Settings,
then save the settings and import the recipe again. A folder must be a full path
on a drive letter (`D:\Tools`) and not the root of a drive (`D:\`), at most 240
characters, with no network path, no device path, no `.` or `..` part, no `%`,
no wildcard and no part that ends with a dot or a space. At most 32 folders are
kept. Adding a folder that is, lies under or contains the Windows folder,
Program Files or Program Files (x86) is accepted, and Settings shows a notice:
programs under those folders stay checked. A folder that leads to the root of a
drive or to a network location (a mapped network drive, a link to a share) is
refused, whatever it is written as. A settings file that carries this list is
flagged as sensitive in the import preview.

### Writing a recipe

A recipe is written by hand, as a text file, from the format below. There is no
editor in Heimdall. JSON has no comments (a comment or a trailing comma is a
syntax error), so the example is followed by a table that explains it.

```json
{
  "schemaVersion": 1,
  "id": "example.name-lookup",
  "version": "1.0.0",
  "author": "Example",
  "name": "Name lookup",
  "description": "Looks up a DNS record for a name, and can ask a DNS server of your choice.",
  "translations": {
    "fr": {
      "name": "Recherche de nom",
      "description": "Recherche un enregistrement DNS pour un nom, et peut interroger le serveur DNS de votre choix.",
      "fieldLabels": {
        "query": "Nom à rechercher",
        "record": "Type d'enregistrement",
        "server": "Serveur DNS (facultatif)",
        "details": "Afficher les détails"
      },
      "fieldHints": {
        "server": "Laissez vide pour utiliser le serveur par défaut."
      }
    }
  },
  "program": "nslookup.exe",
  "arguments": [
    "-type={in:record}",
    "{in:details}",
    "{in:query}",
    ["{in:server}"]
  ],
  "inputs": [
    { "name": "query", "type": "hostname", "label": "Name to look up", "required": true },
    { "name": "record", "type": "choice", "label": "Record type", "choices": ["A", "AAAA", "MX", "TXT"], "default": "A" },
    { "name": "server", "type": "hostname", "label": "DNS server (optional)", "hint": "Leave empty to use the default server." },
    { "name": "details", "type": "bool", "label": "Show details", "default": false, "whenTrue": ["-debug"] }
  ],
  "output": "text",
  "outputEncoding": "oem",
  "stderr": "merge",
  "successExitCodes": [0],
  "timeoutSeconds": 20,
  "icon": "search"
}
```

| Part of the example | What it does |
|---|---|
| `schemaVersion`, `id`, `version`, `author` | The format version, the identity `author.name` that is never renamed, a semantic version, and the author, which is displayed and always marked unverified |
| `name`, `description` | English texts, mandatory |
| `translations` | Optional translations of the name, the description, the field labels and the field hints, keyed by language tag |
| `program` | A bare file name: Heimdall finds `nslookup.exe` itself, in Windows, Program Files or an allowed folder |
| `"-type={in:record}"` | One argument made of fixed text and a field. The value of `record` is chosen from a closed list, so it can never be read as an option |
| `"{in:details}"` | A switch placed alone as a whole token. When it is on, it adds the tokens of its `whenTrue` (here `-debug`); when it is off, it adds the tokens of its `whenFalse`, here none because it has none |
| `"{in:query}"` | A required field that fills one whole argument. A typed value that starts with `-`, `/` or `@` is refused here |
| `["{in:server}"]` | A nested list. `server` is optional, so the whole list is left out when the field is empty |
| `inputs` | The fields, in the order they are shown. Every field is used by an argument; `hint` is a help text shown under the field |
| `output`, `outputEncoding`, `stderr` | The output is shown as text, decoded with the OEM code page of the console, with standard error merged into it |
| `successExitCodes`, `timeoutSeconds` | The exit codes that count as success, and the seconds after which the run is stopped |
| `icon` | An icon key: a word of lowercase letters, digits and single hyphens. `search` is one of the keys this version has a glyph for |

#### Top-level properties

Property names are case-sensitive. A property the format does not define is
refused, and so is a property that appears twice in the same object.

| Property | Type | Required | Rule |
|---|---|---|---|
| `schemaVersion` | integer | yes | `1` is the only version this build reads. A higher number is refused, and the message names the version supported |
| `id` | string | yes | `author.name`: two parts separated by one dot, each 1 to 32 characters among lowercase letters, digits and hyphens, not starting or ending with a hyphen. It identifies the recipe (replacement, favorites, saved entries) |
| `version` | string | yes | A semantic version such as `1.2.3`, with optional pre-release and build parts; at most 64 characters. Display and replacement preview only |
| `author` | string | yes | At most 64 characters. Displayed, always as unverified |
| `name` | string | yes | At most 64 characters |
| `description` | string | yes | At most 500 characters |
| `translations` | object | no | Translations, see below. At most 16 languages |
| `program` | string | yes | A bare file name or a full path with a drive letter; at most 260 characters. See "Which program may run" |
| `arguments` | array | no | The argument list, see below. At most 64 tokens in all |
| `inputs` | array | no | The fields, see below. At most 16 |
| `output` | string | no | `text` (default), `csv` or `json`. The last two are shown as a table |
| `outputEncoding` | string | no | How the bytes of the output become text: `utf8` (default), `oem` (the OEM code page of the console), `ansi` (the system ANSI code page) or `utf16le` (UTF-16 little endian). See "Output encodings" below |
| `csvSeparator` | string | no | The character between two cells of a table read from CSV: `comma` (default), `semicolon` or `tab`. Refused unless `output` is `csv`, even when it says `comma` |
| `stderr` | string | no | `separate` (default): kept apart and shown as error output. `merge`: mixed into the output. `merge` is refused together with `output` `csv` or `json`, since a table cannot be read from two streams mixed |
| `successExitCodes` | array of integers | no | `[0]` by default. 1 to 16 entries, none twice. An exit code outside the list is reported as a failure |
| `timeoutSeconds` | integer | no | 60 by default, from 1 to 600. The program is stopped when it elapses |
| `icon` | string | no | The key of the icon of the tool: a lowercase letter, then lowercase letters, digits and hyphens, at most 32 characters, not ending with a hyphen and with no two hyphens in a row. `tool` (default), `terminal`, `network`, `search`, `document`, `shield`, `clock` and `server` have a glyph in this version; any other key of that shape is accepted and shows the default icon |

Every text that is shown (author, name, description, labels, hints) must be
non-empty and must not hold a control character, an invisible formatting
character (such as the right-to-left override), a line or paragraph separator or
an unpaired surrogate.

#### Output encodings

`outputEncoding` says how the bytes a program writes become text. Standard error
is decoded with the same encoding as standard output. At most 1 MiB is kept per
stream, and that cap counts bytes, not characters.

| Value | Decodes as | Use it for |
|---|---|---|
| `utf8` | UTF-8. One leading byte order mark is dropped | Programs that write UTF-8 |
| `oem` | The OEM code page of the console | Most console tools of Windows |
| `ansi` | The system ANSI code page, read from Windows (never the default encoding of the runtime) | Programs that write the ANSI code page when their output is redirected. Measured on Windows 11: `certutil`, `sort` and `findstr` do |
| `utf16le` | UTF-16 little endian. One leading byte order mark is dropped | Programs that write UTF-16, with or without a mark. Measured on Windows 11: `sfc` and `wsl` write it without a mark |

`certutil` and `wsl` are refused as recipe programs; they are named only as
measurements.

A byte order mark is never used to guess an encoding, and UTF-16 big endian is
not supported. For `utf8` and `utf16le`, exactly one leading U+FEFF is dropped
from each stream; a second one, or one further on, is kept as text. When the
code page of `oem` or `ansi` cannot be read, UTF-8 is used. The mark is dropped
whenever the stream is really decoded as UTF-8 or UTF-16, whatever name the
recipe gave: `utf8`, `utf16le`, `oem` or `ansi` on a machine whose code page is
65001, and the UTF-8 used when a code page cannot be read. Under any other code
page the bytes of a mark are text.

#### Fields

Each entry of `inputs` is an object with these properties:

| Property | Type | Required | Rule |
|---|---|---|---|
| `name` | string | yes | A letter, then letters, digits or underscores; at most 32 characters; unique in the recipe. It is what `{in:name}` refers to |
| `type` | string | yes | `string`, `int`, `number`, `bool`, `hostname`, `ipaddress`, `path` or `choice` |
| `label` | string | yes | At most 64 characters |
| `required` | boolean | no | `false` by default. Refused on a `bool` field, whatever its value, since a switch is never empty. Refused together with a `default`, whatever its value (`true` or `false`): a field with a default is never left empty, because when the user clears it the default is used, so `required` would say nothing |
| `default` | string, number or boolean | no | A string (any type except `bool`), a number (`int` and `number` only, written as a JSON number or as a string, which means the same) or `true` or `false` (`bool` only). At most 512 characters. Held to the same fixed-text rules as a token, and it must be valid for the type of its field, and inside `min` and `max` when there are some |
| `min`, `max` | number or string | `int` and `number` only | The lowest and the highest accepted value, each written like a default and each optional. An `int` bound is a 32-bit integer and a `number` bound a decimal number, both in the strict forms below. `min` above `max` is refused. A value outside the range is refused at run time, and so is a default outside it at import. A `number` is compared exactly, as a decimal: the sign, then the integer digits, then the fraction digits, where trailing zeros of the fraction do not matter (so `1` and `1.0` are equal, and with a `max` of `1` the value `1.0000000000000001` is refused). No rounding to a double is ever involved, because the program receives the text as typed |
| `hint` | string | no | A help text shown under the field and read by assistive technologies. At most 200 characters, with no control character, no invisible formatting character and no line break |
| `pattern` | string | `string` only | A regular expression that the whole value must match; at most 256 characters. A value for which the match lasts more than 250 ms is refused |
| `maxLength` | integer | `string` only | From 1 to 1024. 256 when absent |
| `choices` | array of strings | `choice` only, then mandatory | 1 to 64 values, each at most 128 characters, no duplicates |
| `whenTrue` | array of strings | `bool` only | The tokens the switch adds when it is on. They follow the rules of argument tokens |
| `whenFalse` | array of strings | `bool` only | The tokens the switch adds when it is off, under the same rules |

A `bool` field needs `whenTrue`, `whenFalse` or both, and a list that is written
must not be empty. A property that is not allowed for the type of its field is
refused. A `bool` field must be placed in `arguments` as a whole token, and
every other field must be used by an argument: in a token, in a nested list or in
a `whenTrue` or `whenFalse` token of a switch. A field that nothing uses is
refused.

What each type accepts at run time:

| Type | Accepts |
|---|---|
| `string` | Any text within `maxLength` that matches `pattern` when there is one |
| `int` | A 32-bit integer written `0` or `-?[1-9][0-9]*`: `0`, or digits with no leading zero and an optional minus sign. No plus sign, no exponent, no space, and no zero with a minus sign (`-0` is refused) |
| `number` | A finite decimal number written `-?(0\|[1-9][0-9]*)(\.[0-9]+)?`: the form of an integer, then an optional dot and at least one digit. No plus sign, no leading zero, no exponent, no bare dot, and no zero with a minus sign (`-0`, `-0.0` and `-0.000` are refused; `-0.5` is fine), at most 64 characters. Write a default or a bound as a string (`"0.00001"`): a tool that reformats JSON may rewrite the number `0.00001` as `1e-5`, which is refused |
| `bool` | On or off. A blank value is off |
| `hostname` | A valid host name, with no space before or after |
| `ipaddress` | An IPv4 address or an IPv6 address (hexadecimal digits, colons and an optional dotted tail), with no zone id (`%`), no brackets and no space before or after |
| `path` | A local path. Refused: a network path, a device path (`\\?\`, `\\.\`), a path that starts with a single separator and no drive letter, a colon anywhere but right after the drive letter, a part that ends with a dot or a space, and a part that is a DOS device name (`CON`, `PRN`, `AUX`, `NUL`, `COM1` to `COM9`, `LPT1` to `LPT9`) |
| `choice` | One of the values of `choices`, compared exactly |

#### Arguments, placeholders and nested lists

`arguments` is an array. Each entry is either a string (a token) or an array of
strings (a nested list of tokens). One token is exactly one argument of the
program: Heimdall quotes nothing, splits nothing and joins nothing, so a value
that holds spaces or quotes still reaches the program as one argument.

Inside a token, a placeholder is replaced by a value:

| Written | Replaced by |
|---|---|
| `{in:name}` | The value of the field `name`, typed by the user or taken from its default |
| `{Host}` | The host of the selected session |
| `{Port}` | The port of the selected session |
| `{{` and `}}` | A literal `{` and a literal `}` |

The syntax is closed and case-sensitive: any other use of a brace, a placeholder
that names no field, and an empty token are refused at import. No environment
variable is ever expanded, and a `%` in fixed text is refused.

A field is *optional* when it is not a switch, not required and has no
non-empty default. An optional field cannot be used in a token on its own,
because the argument list would be ambiguous when it is empty; put the token in
a nested list instead. A nested list is dropped as a whole when any optional
field it uses is empty. A required field, or a field with a default, can be used
anywhere. A field with a default is never left empty: when the user clears it,
the default is used.

The tokens of a switch (`whenTrue` and `whenFalse`) have no nested list around
them to be dropped, so a field used there must be required or carry a default.
An optional field without a default is refused there. A required field, or
`{Host}` or `{Port}`, that is used only in the tokens of the branch of a switch
that is not active (for example in `whenFalse` while the switch is on) is still
required at run time: its value, or the session, must be given whatever the
state of the switch.

A `bool` field is placed in `arguments` as a whole bare token (`"{in:details}"`)
and expands to its `whenTrue` tokens when it is on and to its `whenFalse` tokens
when it is off, to nothing when the list of that state was not written. It
cannot be mixed with other text in a token, nor placed in a nested list.

At most 64 tokens in all, each at most 512 characters: one for each bare token
and each nested-list member, and, for each place a switch stands, the number of
tokens of its longer list (`whenTrue` or `whenFalse`). The tokens of the lists
are not counted on their own. The number in the error is the worst case and can
exceed the number of tokens written in the file.

#### Session values

`{Host}` and `{Port}` are the only values a recipe can read from a session, and
they come from the session selected in the tree. They may stand in a token, in a
nested list and in the tokens of a switch (`whenTrue` and `whenFalse`). When a
recipe uses either and no session is selected, the tool says so and does not
run: select a session, then open the tool again. A recipe saved as an
entry of the session tree uses the host stored in that entry, never another
session, and has no port. If the entry has no host, edit it (Ctrl+E) to give it
one. If the recipe uses `{Port}`, select a session in the tree and open the
recipe from the Tools tab. The host goes through the
strictest host name validation and the port must be a valid port number.

#### Translations

`translations` maps a language tag (such as `fr` or `fr-CA`: a first part of 2
to 8 letters, then parts of 1 to 8 letters or digits, 35 characters at most) to
an object with the optional properties `name`, `description`, `fieldLabels` and
`fieldHints`, the last two being maps from a field name to a translated label
and to a translated hint. Heimdall uses the entry whose tag is the language of
the interface, else the first entry with the same primary language (the first
tag in alphabetical order, case-insensitive: `fr-BE` comes before `fr-CA`
whatever the order in the file), else the English texts of the recipe. The open tool shows the translated name,
description, field labels and field hints (a field without a translated hint
shows the `hint` written in the field); the title of the tab in the strip, the
tool lists, the search and Settings show the name written in the recipe. A
translation of a field that does not exist is refused, in either map. Two tags
that differ only by case (`fr` and `FR`) are refused. The names `labels` and
`fields`, which an early draft of the format used, are unknown properties.

#### Which program may run

`program` is a bare file name (`nslookup`, `ping.exe`; `.exe` is added when the
name has no dot) or a full path that starts with a drive letter. Heimdall
resolves it itself to a full path; the operating system search order is never
used. It must satisfy all of this:

- the file ends in `.exe` (no `.cmd`, `.bat`, `.com`, `.scr`);
- it exists, and once every link or junction is followed its final location is
  under the Windows folder, Program Files, Program Files (x86) or a folder
  allowed in Settings. A link that leads outside them is refused;
- under the Windows folder, Program Files or Program Files (x86), neither the
  file nor any folder above it (up to that root) may let a user who is not an
  administrator change it, through its permissions or by owning it (an owner
  other than the system, the administrators or the installer service), and the
  permissions and the owner must be readable. An OWNER RIGHTS entry is not
  honoured: an untrusted owner is refused whatever it says. The trust you give a
  folder allowed in Settings depends on where the program lies, not on where the
  folder lies: a program outside Windows and Program Files under such a folder
  is trusted as a whole and is not checked this way, while a program under
  Windows or Program Files is always checked, even when an allowed folder covers
  it;
- a bare name is looked for only in the entries of the `PATH` variable that are
  themselves under those folders, in `PATH` order; the first file found
  decides. The current folder and the folder of Heimdall are never searched;
- it is not a shell or an interpreter (see the list below);
- the original file name recorded in the version resource of the file is not on
  that list either.

The program text cannot contain `%` or a control character, and cannot be a
relative or a network path.

The list of refused names is a safety net against a common mistake, not a
boundary (see [SECURITY.md](SECURITY.md#recipes)). It holds: `cmd`,
`powershell`, `pwsh`, `bash`, `sh`, `zsh`, `wsl`, `cscript`, `wscript`, `mshta`,
`python`, `pythonw`, `py`, `node`, `perl`, `ruby`, `php`, `java`, `javaw`,
`msiexec`, `rundll32`, `regsvr32`, `regsvcs`, `regasm`, `installutil`,
`msbuild`, `certutil`, `bitsadmin`, `wmic`, `forfiles`, `schtasks`, `sc`, `reg`,
`net`, `net1`, `curl`, `ssh`, `scp`, `sftp`, `ftp`, `tftp`, `git`, `tar`,
`robocopy`, `xcopy`, `expand`, `extrac32`, `makecab`, `hh`, `control`,
`explorer`, `conhost`, `cmstp`, `odbcconf`, `pcalua`, `scriptrunner`, `at`,
`taskkill`, `msedge`, `chrome`, `firefox`, `brave`, `opera`,
`SyncAppvPublishingServer`, `wt`, `tttracer`, `pcwrun`, `esentutl`, `replace`,
`mmc`, `msdt`, `runas`, `dotnet`, `csc`, `vbc`, `jsc`, `ie4uinit` and
`presentationhost`, plus the shell targets the rest of Heimdall already refuses (such
as the script extensions `.bat`, `.cmd`, `.ps1`, `.vbs`, `.js`, `.wsf` and
`.hta`).

#### Schema version

`schemaVersion` is `1`, and version 1 is frozen: every version 1 file that is
valid in the release that froze it keeps loading, with the same meaning, in
every later release. Any addition to the format bumps the version, so a file
written for a newer format is never half-understood: a version higher than the
one this build reads is refused, with a message that gives both numbers and asks
you to update Heimdall. The list of icon keys this version has a glyph for is
not part of the format: any key of the right shape is valid, and a key a version
does not know shows the default icon.

### What is refused

**In the file, at import.** Heimdall reports every problem it finds (up to 50),
each with its line and column when it is known.

- The file is empty, larger than 64 KiB, not valid JSON or UTF-8, or nested
  deeper than 8 levels.
- A property is unknown or appears twice; a mandatory property is missing; a
  value has the wrong type; a text, a list or a number is outside its limits.
- The `id`, the `version`, a field name, a language tag or the icon key is badly
  formed; two fields share a name; two language tags differ only by case; an
  exit code is listed twice; a translation names a field that does not exist.
- A property is used on a type that does not allow it (`required` on a `bool`
  included), a `choice` has no list or a default outside it, a `bool` has
  neither `whenTrue` nor `whenFalse` or a list that is empty, a pattern does not
  compile, a default is not valid for its type, a number is not written in its
  strict form, a `min` or a `max` is not valid or the `min` is above the `max`,
  a default is outside them.
- A field is required and has a default; a field is used by no argument, or a
  switch is never placed as a whole token; an optional field without a default
  is used in the tokens of a switch.
- Standard error is merged into an output shown as a table (`csv` or `json`);
  `csvSeparator` is written although the output is not `csv`.
- A placeholder is unknown or malformed, names no field, or an optional field
  stands alone in a token (put it in a nested list); a switch is mixed with
  other text.
- The fixed text (the program, a token, a `whenTrue` or `whenFalse` token, a
  default, a choice)
  holds two separators in a row (a double backslash, a double slash, or a
  backslash next to a slash in either order: a network path), `://` (a URL), the
  system path prefix (a separator, two question marks and a separator), a `%`
  (an environment variable), a character that looks like a plain one (a
  typographic quote, a long dash, a full-width letter, a no-break space, or any
  character the ANSI code page of the machine turns into an ASCII one), or
  starts with `@` (a response file). The entry at fault is named. The look-alike
  rule follows the ANSI code page of the machine (the one a program reads its
  command line in), so some accented capitals and ligatures can be refused in an
  argument on some machines and accepted on others.
- A choice or a default would be refused at every run by the rule a typed value
  meets (see below): it holds a control or look-alike character, it starts with
  `-`, `/`, `@`, a backslash or a space where its field starts an argument, or
  it joins the text next to it into a doubled separator. The file is refused at
  import. Keep the character in the fixed text of the token and list only the
  bare values: write `"-type={in:record}"` with the choices `A` and `MX`, not
  `"{in:record}"` with the choices `-type=A` and `-type=MX`.

**In the program, at import.** The program is not a `.exe`, is not a bare name
or a drive path, is not found, lies outside Windows, Program Files and the
allowed folders, is a link that leads outside them, or is a shell, an
interpreter or a proxy executable (by its file name or by the original name in
its version resource). The message names the program and, when the cause is the
folder, tells you to add the folder in Settings, save, and import again.

**A typed value, at each run.** A required field that is empty; a number outside
the `min` and `max` of its field (the message names the bounds); a value with a
control or invisible character, or a look-alike one; a value that starts with
`-`, `/`, `@`, a backslash or a space where its placeholder starts the argument
(a leading `-` is how a value gets read as an option, a leading `@` as a
response file); a value that does not fit its
type (see the table above); a value that is too long, outside its choices or
that does not match its pattern; a value that, joined to the fixed text next to
it, would make a doubled separator (a network path or the start of a URL); and
any final argument that holds two separators in a row (in either form and in
any mix), the system path prefix or `://`, whatever its source. The field shows
the reason.

**The program has changed, at each run.** When the program no longer resolves to
the path recorded at import (another file now answers to the same name, or it
was moved, deleted or is no longer allowed), the run does not start. Import the
recipe again to accept the new location.

### Source files

- `src/Heimdall.Core/Recipes/`: the format (`RecipeFormat`, `RecipeLimits`,
  `RecipeIcons`), the strict parser and validator, the value rule, the
  expander, the program resolver, the list of refused programs and the runner.
- `tests/Heimdall.Core.Tests/Recipes/FormatLock/v1/`: the frozen samples of
  version 1, accepted and refused, with the text each must still parse to and
  the errors each must still give. A sample may be added, with its line in the
  manifest, and may never be edited, removed or renamed.
- `src/Heimdall.App/Services/RecipeStore.cs`: storage and loading.
- `src/Heimdall.App/Services/RecipeImportService.cs` and
  `RecipeImportPreview.cs`: import, replacement and the preview text.
- `src/Heimdall.App/Services/RecipeToolRegistrar.cs`: registration of the
  imported recipes as tools.

## SecNumCloud Audit Engine

`SecNumCloudAuditEngine` orchestrates the `SECNUMCLOUD` tool. It is aligned to
four SecNumCloud-oriented chapters:

- Network
- Cryptography
- Access Control
- Operations

The engine currently runs 15 checks across discovery, network exposure, TLS,
SSH, SMB, SNMP, HTTP headers, DNS records, default credentials, CVE banner
matching, and operational posture.

Progress is exposed through events:

- `PhaseProgress`
- `StatusChanged`
- `CheckCompleted`

Exports:

- `HtmlReportGenerator` creates a standalone HTML report.
- `CsvEvidenceExporter` exports audit evidence rows.
- `DrawIoExporter` in `Heimdall.Core.Discovery` creates Draw.io topology
  diagrams for discovery/cartography data.

Localization is injected into `SecNumCloudAuditEngine` through a
`Func<string, string>` delegate. Keep audit output strings localizable and do
not hardcode user-facing text in the engine.

### What the checks measure

- CRY-01 asks each TLS port for SSL 3.0, TLS 1.0 and TLS 1.1 with a ClientHello
  built byte by byte (`TlsHelloProbe`, `Heimdall.Core.Security`) and reads the
  server's first answer; TLS 1.2 and 1.3 go through `SslStream`. The offer does
  not depend on this computer's TLS stack, which Windows may set to refuse the
  old versions: such a client used to make every server look compliant.
- CRY-02 offers each TLS port only weak suites (RC4, 3DES, DES, NULL, EXPORT,
  anonymous) the same way, again without each suite accepted, and lists every
  suite the server took, at any version. A close without a byte counts as a
  refusal only when CRY-01 saw the port speak TLS.
- CRY-04 reads the host key algorithms each SSH port advertises in its
  `SSH_MSG_KEXINIT` (`SshKexInitProbe`, rated by `SshServerAuditEngine`): DSA
  and SHA-1 RSA signatures fail. When an RSA key is offered, a key exchange
  limited to RSA reads its size and refuses the key on arrival, so no credential
  is sent: under 2048 bits fails, unread leaves the port not fully checked.
  Every open port identified as SSH is checked (port 22, service name or banner).
- ACC-01 tests HTTP Basic through the Default Credential Scanner: a success counts
  only when the same port refuses a request without a credential. A page that
  needs no authentication is named in the evidence, not checked and not counted
  as not tested.
- OPS-01 to OPS-04 are informational: shown with their status, left out of the
  score. OPS-01 reads SPF and DMARC on the organizational domain (last two
  labels) of the certificate names; DKIM is not checked, its selector cannot be
  discovered. OPS-02 follows each certificate name up to its organizational
  domain for a CAA record (RFC 8659). Both use `DnsRecordLookup`
  (`Heimdall.Core.Discovery`), which asks this computer's resolvers and reads the
  answer code, so a failed lookup is not read instead of a missing record. A
  two-label public suffix (co.uk) is read one label short. OPS-03 reports a CVE
  match on a banner version as a warning to verify.
- The compliance score (`AuditScore`) is passed checks over the checks that were
  tested and are not informational. With none, the view and the HTML report show
  no score instead of 0 %.
- The scope holds either one IPv4 subnet from `/16` to `/32` (a `/31` or `/32` is
  a point-to-point link or one host), or host names and IP addresses, one per
  line. A URL, a path, a host with a port, an address with a zone id, a mix of
  subnet and hosts, or more than one subnet is refused before the audit starts.
  The result counters count scored checks only, like the score.

### SSH host keys during default-credential tests

The `DEFAULTCREDS` scanner and the SSH default-credential check of the SecNumCloud
audit (ACC-01) decide on the host key before any password is sent, through
`ScanHostKeyPins` (`Heimdall.Ssh`), attached to `HostKeyReceived`:

- A key that is revoked in the trust store, or that differs from the stored key
  of the same type for the host, refuses the host. It is reported as a host key
  mismatch (never as a rejected credential), the remaining credential pairs for
  that host and port are skipped, and no password is sent.
- An unknown host, or a key type the store does not hold yet, is pinned for the
  duration of the scan: every later connection of the same scan to that host and
  port must present the same key. The fingerprint is recorded in the scan result
  (a trailing `Host key` column in the Default Credential Scanner CSV export, and
  an evidence line in the audit report).
- A host key refusal is recorded for the rest of the scan, also when the check itself fails (the host is then refused, never treated as a rejected credential). In the audit, ACC-01 becomes a Warning (or stays a Fail) with a note that a host key did not match the trust store.
- The trust store is only read. A scan never stores, trusts or prompts for a
  key; to trust the host, connect to it normally.

### A service that cannot be reached is not tested

Except for the gateway clients described below, the `DEFAULTCREDS` scanner never
reports a failed connection as a changed (secured) credential. A connection that is refused, unreachable, times out, fails
DNS or the TLS handshake, or ends before the service answers, is an `Error` row
whose detail says the credentials were not tested; only a service that answers
and refuses the credential is `Changed`.

- A failure before any credential was sent stops that port: the remaining
  credentials would fail the same way, so none is tried. A failure after a
  credential was sent (connection lost, or for HTTP an answer that is neither a success (2xx or 3xx) nor 401/403/407) is reported on
  its row and the port goes on.
- An `Error` row names its port in the summary, which then never says that the
  services appear secured.
- With auto-detect off, a direct scan turns every closed catalogue TCP port into an `Error` row, except MySQL and MSSQL, which are `Not tested`.
- An SNMP community is read from the datagram it gets back: a valid SNMP reply to
  the request sent (same request id) is a default credential, a valid reply to
  another request is ignored, any other datagram is `Changed`, and the host's ICMP
  unreachable, or a socket error before the datagram leaves, stops the port as a
  connection failure. On a direct scan, silence is `Error` (not tested), since an agent drops a wrong community without a word; once a host has
  answered any community in the same scan, its silence for another community is
  read as `Changed`.
- A detail never repeats an exception message, which can hold the command line
  and the tested password.
- The SecNumCloud audit (ACC-01) follows the same rule for its SSH and HTTP Basic checks: a service
  that is refused, unreachable, times out or closes without answering counts as not tested, never as
  a credential that was checked and refused. Each one gets an evidence line with a fixed reason, and a
  run with any service not tested ends as a Warning (a Fail still wins), never a Pass or a Skipped.
- With a gateway selected, SSH and SNMP go through it like the other checks
  (VNC is not tested through a gateway):
  SSH logs in over a loopback forward opened on the gateway (the host key is
  still checked against the real target), and SNMP is asked by the gateway's
  own `snmpget` (net-snmp). A gateway without `snmpget` leaves the SNMP row
  as `Not tested`.
- Through a gateway, PostgreSQL, MySQL, MSSQL and SNMP are tested by the gateway's
  own client (`psql`, `mysql`, `sqlcmd`, `snmpget`). The row is `Default!` only
  when the client exits 0 and prints the query result. A client that is not
  installed leaves the row `Not tested`, and a command the gateway does not finish
  in time is an `Error` row. Any other outcome is `Changed` (an exit 0 without the
  expected result counts too), so on this route a database port the client could
  not reach, and an SNMP agent that stays silent, read as `Changed`. `psql` is run
  without `-d`, so it targets a database named after the user: a missing database
  reads `Changed` even when the password was accepted.
- The HTTP, FTP, Telnet and Redis checks through a gateway run `nc` (netcat) on
  the gateway and read its exit status first. A gateway without `nc` leaves the
  row `Not tested` (the check could not run). A connection `nc` could not make,
  and a command the gateway does not finish in time, are `Error` rows that say
  the credentials were not tested. HTTPS (ports 443 and 8443) is not tested
  through a gateway, because `nc` cannot speak TLS: the row is `Not tested` and
  says so.
  A failure of the gateway connection itself is an `Error` row or a scan error
  that names the kind of failure, never the message of the exception.

### What each protocol counts as accepted, refused or not tested

A reply that is not the service's, an error that is not about the login, and a
connection the server refused are never a refused credential: the row is `Error`
(not tested) and says so, except where the table notes `Not tested`.

| Service | Accepted (`Default!`) | Refused (`Changed`) | Not tested (`Error`, or `Not tested` where noted) |
|---|---|---|---|
| FTP | `230` after `USER` (no `PASS` is sent), or `230` or `202` after `PASS` | `530` | a greeting that is not `220` (stops the port), any other code, text that is not an FTP reply, a reply longer than 4 KiB |
| Redis | `+PONG` | `-NOAUTH`, `-WRONGPASS`, `-NOPERM`, `-DENIED` | other errors such as `-ERR` or `-LOADING`, text that is not Redis, nothing |
| HTTP | a 2xx or 3xx answer to a request with credentials, only when the same port refuses (`401`, `403`, `407`) a request without any | `401`, `403`, `407` | a 2xx answer to a request without credentials (no authentication is needed: the port is stopped, and the row reads `Not tested`, not `Error`), any other answer to a request without credentials (redirect, `404`, `5xx`, nothing, text that is not an HTTP status line), a request that could not be made, any other status, text that is not an HTTP status line |
| PostgreSQL | AuthenticationOk | an error of SQLSTATE class 28 | a request for a password (cleartext, MD5, SASL), which the check never sends (the port is not stopped, the user differs per pair; the row reads `Not tested`, not `Error`), any other error or message, nothing, bytes that are not PostgreSQL |
| VNC | the "None" security type is offered | nothing | any security type but "None" (VNC authentication, TLS, VeNCrypt, ARD, ...), which asks for an authentication the check cannot answer and never sends a password to (the port is stopped, and the row reads `Not tested`, not `Error`), not an `RFB` banner, no security type offered, type 0 on RFB 3.3 |
| Telnet | a shell or device prompt | any other text | only option negotiation, or no visible text |
| SSH | the login succeeds | permission denied, too many authentication failures | the server offers no password login (keyboard-interactive or public key only): the port is not stopped, and the row reads `Not tested`, not `Error` |

The same FTP rules read the direct exchange and the transcript a gateway returns.

The table describes the direct route. MySQL and MSSQL have no direct check: on a
direct scan their rows are `Not tested`. Through a gateway, PostgreSQL, MySQL and
MSSQL are tested by the gateway's client, which does send the password (see above).

A row never claims more than was tested:

- A server that asks for a password or an authentication the scanner cannot answer (PostgreSQL password
  request, any VNC security type but "None") is `Not tested` with a detail that says the server asks for a password the check does not send, never
  `Error` or `Changed`: the scanner does not send the password.
- An HTTP port is asked once without credentials after a request with credentials was answered with a
  success. The success is a `Default!` row only when that request is refused (`401`, `403` or `407`). If
  the port answers a success there too, the row says that the port answers without authentication and
  that the credentials were not tested, and the remaining pairs of the port are skipped. Any other answer
  (redirect, `404`, `5xx`, nothing, text that is not an HTTP status line) is `Error` (the detail says the service did not answer as HTTP does):
  the port is not stopped, since a credential was sent. The answer is kept per host and port for the
  duration of the scan; a request that could not be made is not kept, and the next pair asks again. That request is sent only after a credential was accepted, so a port that
  refuses every credential stays `Changed`.
- With auto-detect on, SNMP is probed over UDP, not TCP: one request with a random community. A host that
  answers that nothing listens (an ICMP unreachable) skips the port; a reply or silence leaves it to be
  tested. Through a gateway SNMP is never probed and is always tested, by the gateway's own `snmpget`.
- The summary never says the tested services appear secured before the scan has finished.

## Diagram Editor

The `DIAGRAM` tool embeds the draw.io editor in a WebView2 surface. The editor
is vendored under `src/Heimdall.App/Assets/drawio/` and never reaches the
network: it is loaded with `offline=1&stealth=1`, and the vendored `index.html`
carries a Content-Security-Policy that keeps every request on the local virtual
host `heimdall-drawio.local`.

### Three ways in

- **From the Tools list**, with an empty canvas, or from File > New from
  template. Templates ship under `Assets/diagram-templates/`.
- **From Network Cartography**, with the Edit Diagram button. The scan is turned
  into a draw.io document and handed to the editor as unsaved content. It has no
  file behind it, so the first save asks where to put it.
- **From a recent diagram**, under File > Recent.

### A scan is drawn as a topology

`DrawIoExporter` turns a `NetworkScanSnapshot` into a drawing that says what
talks to what, not only what exists:

- One swimlane per classified role, plus one for hosts with no open port.
- One segment node per detected VLAN, or one for the scanned subnet when no VLAN
  was detected. A segment shows its gateway, except on a /31 or /32 scan. VLAN membership and gateways come
  from `VlanInfo`, which already carries both.
- An edge from every host to its segment. A host that is itself the gateway is
  joined the other way round, from the segment outwards, so it reads as the
  centre.
- Shapes that follow the role: a cylinder for a database, a hexagon for routing
  equipment, a cube for a hypervisor. These are shapes built into mxGraph, never
  stencils, because the vendored bundle is pruned and a missing stencil renders
  as an empty box. `DrawIoExporterTopologyTests` fails if a style names anything
  else.

### Host nodes open sessions

A host whose open ports offer a session Heimdall can open is written as a
`UserObject` carrying a link such as `heimdall://session/RDP/10.0.0.5:3389`.
Which session a host gets is decided by `SessionProtocolChoice`, the same
decision the cartography context menu uses.

Selecting such a node and choosing Open session from the canvas context menu
connects. draw.io's editing mode follows a cell's link on no mouse gesture, so
Heimdall gives the action its own entry rather than relying on a click.

The link format is `SessionLaunchRequest`, which both writes and reads it.
Everything in a link is untrusted, because a .drawio file can come from
anywhere and the link is an instruction to reach a machine: only a protocol from
a fixed list is accepted, the host must be an address or a plain host name, and
the port must be in range. A valid request is then named to the user, protocol
and destination, before anything connects.

The session itself is opened through `ToolContext.OpenSessionAction`, wired by
`MainViewModel` to `ConnectAdHocSessionAsync`. No profile is saved.

### The cartography menu keeps a host, or reaches it

Right-clicking a row in Network Cartography offers the same two things about the
host it found. Open session connects without saving anything, through
`ToolContext.OpenSessionAction`. Add to Sessions keeps it, through
`ToolContext.AddServerAction`, which opens the ordinary Add Server dialog filled in
with the address, the name the scan resolved and the session the open ports call
for. Nothing is written until the dialog is accepted.

Both entries take the protocol from `SessionProtocolChoice`, so they cannot
disagree with each other or with the diagram's links. A host offering no session at
all is still worth recording, so Add to Sessions falls back to SSH on its default
port and lets the dialog say otherwise, while Open session is simply not offered.

Add to Sessions used to ask the shell for a tool named `__ADD_SERVER__`, which no
registry knew; opening an unknown tool id does not throw, it puts a tab reading
`Tool: <id>` on screen. `ToolRouteReachabilityGuardTests` now reads every tool id
written as a literal at a call site and refuses one the registry cannot build.

### Merging a later scan

File > Merge a scan reads a freshly exported scan into the diagram on screen
instead of replacing it. `DiagramScanMerge` applies three rules:

1. A cell both documents have keeps its geometry and takes the scan's label,
   style and link. The layout is the user's decision, the data is the scan's.
2. A cell the user drew is never touched. Heimdall's own cells are recognised by
   their identifier prefix; anything else is the user's.
3. A Heimdall cell the scan no longer reports is kept and greyed out, because a
   host that has gone is a finding, not a mistake to erase.

This works because cell identifiers are derived from the host address rather
than from a counter, so the same host keeps the same identifier across exports.

### Saving, drafts and recovery

The header shows the current file name, followed by `(modified)` while the
editor holds changes that are not on disk. Save writes to the current file;
Save As always asks for a new one. Ctrl+S inside the editor does the same thing
as the Save button. Closing the tab, or replacing the document, asks what to do
with unsaved work. Discarding it when closing the tab, opening another file or
applying a template also removes its draft.

Every change the editor reports is also written as a draft under the
application's data directory, keyed by a hash of the document path; each unsaved
diagram open at the same time has its own draft. A diagram handed over by another
tool opens in its own tab and offers no earlier draft. A draft is
removed as soon as the document reaches its real file, so a draft that is still
there on open means the previous run did not finish, and the editor offers it
back. The state itself lives in `DiagramDocumentState`, which answers what a
save must do next and whether there is unsaved work. The file and its draft are
written to a temporary file that then replaces the old one in one step, so a
failed save leaves the previous file as it was.

### Language, theme and WebView2

The host page is opened as `heimdall-host.html?lang=<en|fr>&theme=<dark|light>`
and forwards both to draw.io, so the editor follows Heimdall rather than the
operating system locale. Browser accelerator keys are off: F5 would reload the
host page and drop the diagram. Without a WebView2 runtime, the tool shows a
fallback message instead of an editor.

The assets are about 44 MB across 2300 files and are excluded from Debug builds
(`Heimdall.App.csproj`), so the tool reports "Release builds only" when run from
a Debug output.

### Upgrading the vendored editor

Run `scripts/Vendor-DrawIo.ps1` against an upstream `src/main/webapp` checkout.
It copies the shipped subset, re-applies Heimdall's two edits (the
`heimdallDrawioApp` hook in `js/bootstrap.js`, the Content-Security-Policy in
`index.html`) and rewrites the version rows of `VENDORED.md` and of the English
and French `THIRD-PARTY-NOTICES` files. `DrawioAssetGuardTests` then checks that
those manifests match the version the bundle reports. Update the row of
`THIRD-PARTY-NOTICES.es.md` by hand: neither the script nor the test covers it.
Smoke-test the tool end to end before committing: the guards read source, not
behaviour.

## Command Library And TwinShell

The `CMDLIB` tool embeds the TwinShell command library inside Heimdall.

Primary components:

- `TwinShellBootstrapper`: registers TwinShell persistence, repositories,
  services, localization bridge, settings bridge, and Git sync services in the
  Heimdall DI container.
- `CommandLibraryView`: WPF tool view.
- `CommandLibraryViewModel` and partial classes: filtering, command actions,
  history, favorites, generation, and UI state.
- TwinShell projects: `TwinShell.Core`, `TwinShell.Persistence`, and
  `TwinShell.Infrastructure`.

Persistence uses SQLite through `TwinShellDbContext`. The shared database path
is under the user's local application data in a `TwinShell` directory.

Seed data lives in `data/seed/actions/`. Files whose names start with `_` are
ignored; the current seed set contains 527 action JSON files. Their text is an
English pivot with other languages under `translations`: French carries every field,
Spanish carries the title and the description only (the notes and the example
descriptions fall back to English, an example being keyed by its exact command),
and `CommandLibraryContentLanguageParityTests` keeps every block in step with the
pivot. Their categories are ASCII keys that the view resolves to localized labels. At startup the seed
directory is hashed; when the hash differs from the one recorded in the
`SeedState` table, the system actions are refreshed in one transaction.

The optional workstation debloat pack lives in `data/packs/`, in the import
format, and is not seeded. Its text is English with `fr` and `es` blocks, read by
the import door like the seeds.

Key user flows:

- fuzzy search with platform, category, and risk filters
- parameterized command generation
- favorites and command history
- import/export in TwinShell-compatible JSON
- Git sync through `IGitSyncService`
- Send to Terminal through `ToolContext.SendCommandAction`
- runbooks: ordered library steps or literal commands, stored as TwinShell
  command batches and run one step at a time into the session's terminal

System seed actions are protected: edit/delete actions are hidden for
non-user-created commands, and import merge skips system actions.

## Where To Find Things

- `src/Heimdall.App/Services/ToolRegistry.cs`: built-in registry and dynamic
  external registration.
- `src/Heimdall.Core/Models/ToolDescriptor.cs`: tool metadata record.
- `src/Heimdall.Core/Models/IToolView.cs`: tool view contract.
- `src/Heimdall.App/Services/ToolsTabPopulationService.cs`: full Tools tab
  and sidebar Tools population.
- `src/Heimdall.App/ViewModels/SidebarToolsViewModels.cs`: sidebar Tools
  tree view models.
- `src/Heimdall.App/Services/ToolGatewayConnector.cs`: SSH gateway routing
  helper for tools.
- `src/Heimdall.Core/Configuration/ExternalToolProvider.cs`: external provider
  model and interface.
- `src/Heimdall.Core/Configuration/SysinternalsToolProvider.cs`: Sysinternals
  provider.
- `src/Heimdall.Core/Configuration/NirSoftToolProvider.cs`: NirSoft provider.
- `src/Heimdall.Core/Configuration/NanaRunToolProvider.cs`: NanaRun provider.
- `src/Heimdall.App/Services/ExternalToolProviderService.cs`: provider
  aggregation and scan orchestration.
- `src/Heimdall.App/Views/Tools/ExternalToolWrapperView.xaml.cs`: generic
  external tool host.
- `src/Heimdall.App/Services/SecNumCloudAuditEngine.cs`: SecNumCloud audit
  orchestration.
- `src/Heimdall.App/Services/HtmlReportGenerator.cs`: HTML audit report.
- `src/Heimdall.App/Services/CsvEvidenceExporter.cs`: CSV evidence export.
- `src/Heimdall.Core/Discovery/DrawIoExporter.cs`: Draw.io topology export.
- `src/Heimdall.App/Services/TwinShellBootstrapper.cs`: TwinShell DI and seed
  initialization.
- `src/Heimdall.App/Views/Tools/CommandLibraryView.xaml.cs`: Command Library
  tool view.
- `src/Heimdall.App/ViewModels/CommandLibraryViewModel*.cs`: Command Library
  view-model slices; `.Runbooks.cs` holds the Runbooks panel and its store
  operations, `.RunbookRun.cs` starts a run and wires it to the terminal.
- `src/Heimdall.App/ViewModels/CommandLibrary/RunbookRunViewModel.cs`: one
  runbook run, step by step, with its statuses and history records.
- `src/Heimdall.App/ViewModels/CommandLibrary/RunbookVariables.cs`: the
  `{{name}}` substitution in runbook step values.
- `src/Heimdall.App/ViewModels/Dialogs/RunbookDialogViewModel.cs` and
  `src/Heimdall.App/Views/Dialogs/RunbookDialog.xaml`: the runbook editor.
- `src/TwinShell.Core/Models/CommandBatch.cs` and `BatchCommandItem.cs`: the
  runbook model, stored by `BatchService` and `BatchRepository`.
- `data/seed/actions/`: command library seed actions.
- `data/packs/`: optional command library packs, imported by the operator.
