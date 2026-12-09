<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Tool packs and recipes

*Also available in French: [fr/TOOL-PACKS.md](fr/TOOL-PACKS.md).*

Heimdall ships with about sixty tools. You do not need all of them, and your organisation may not
want some of them on every workstation. This page explains how you choose which tools appear, how
you add tools of your own, and why each of these works the way it does.

The first part is for everyone who uses Heimdall. The last part, [For administrators](#for-administrators),
is for the people who manage Heimdall on several machines.

---

## In short

| You want to | Where | Default |
|---|---|---|
| Hide a set of tools you never use | `Settings -> Advanced -> Tools & integrations -> Tool packs` | Every pack on, except Recipes (off for everyone) and, on a fresh install, Audit and reconnaissance |
| Use the audit and reconnaissance tools | Same place, **Audit and reconnaissance** switch | Off on a fresh install, on for an install that already had these tools |
| Add a tool of your own | Turn the **Recipes** pack on, then `Settings -> Advanced -> Tools & integrations -> Recipes -> Import a recipe...` | Off |
| Forbid a pack on a machine | A registry value under `HKLM\Software\Policies\Heimdall` | No policy |

---

## The packs

Every built-in tool belongs to one pack. The Pack column of [TOOLS.md](TOOLS.md) gives the pack of
each tool.

| Pack | Tools | What it holds | Can be turned off |
|---|---|---|---|
| **Core** | 2 | The Command Library and Notes | No |
| **Essentials** | 26 | Converters, generators and checkers that work offline on your computer: encoders, hashes, calculators, password and key generators, password and SSH key audits, CVE lookup | Yes |
| **Network diagnostics** | 15 | Ping, DNS, WHOIS, traceroute, HTTP headers, certificates, ARP table, DNS security check and similar diagnostics | Yes |
| **Administration** | 5 | Log viewer, hosts file, cron jobs and scheduled tasks, Windows services, diagram editor | Yes |
| **Audit and reconnaissance** | 11 | Port scanner, banner grabber, SNMP walker, firewall tester, network map, SSH server audit, TLS audit, SMB enumerator, default credential test, SecNumCloud audit, privilege launcher | Yes |
| **Recipes** | 0 built-in | The tools you import yourself (see [Recipes](#recipes)) | Yes |

Tools that Heimdall detects on your computer, such as Sysinternals PsExec, belong to no pack and are
not affected by these switches.

---

## Why it works this way

These are the choices behind the packs and recipes, and what each one means for you.

### A small core that is always there

The Command Library and Notes are part of Heimdall itself: other parts of the application lean on
them, and they hold your own content. They have no switch and no policy can remove them. Every other
tool, including the password generator, the diagram editor and the privilege launcher, sits in a pack
you can turn off.

### A pack that is off hides and blocks, it does not uninstall

Turning a pack off hides its tools and refuses every way of opening them: the Tools tab, the sidebar,
the command palette, the tool picker, menus that lead from one tool to another, and saved entries.
The tools stay inside the application on disk.

This was chosen so that the switch works the same way for a portable copy and an installed one, and
so that turning a pack back on gives everything back at once. Your favorites and saved tool entries
are kept while a pack is off; a saved entry is shown dimmed, with the reason, until the pack comes
back. Removing the tools from disk would need the installer to handle each pack and its upgrades, and
it does not today.

### Audit and reconnaissance starts off on a fresh install

These tools probe or enumerate machines on a network. Used on a network you are not authorised to
test, they can break a company rule or the law, and some of them look like an attack to monitoring
tools. A new user should turn them on knowingly, not find them already there. The switch carries a
warning: these tools probe or enumerate targets; use them only where you are authorised.

### An install that already existed keeps its tools

If you used Heimdall before packs existed, the update did not take any tool away from you: every
pack stays on until you turn one off. Making the audit tools disappear for current users at an update
would have looked like a regression, with no clear reason on screen. Only a fresh install starts with
the Audit and reconnaissance pack off.

### Recipes are off for everyone until you turn them on

Recipes are the exception to the rule above. A recipe is written by someone else and runs a program
on your computer, with your rights. That is a trust decision only you can take, so the Recipes pack
was turned off once for every install, old or new, at the first start of the version that brought
it. Once you turn it on, it stays on.

### You decide, unless your organisation forbids it

The switches are yours, in Settings. An organisation can still forbid a pack on a machine, and its
policy then wins over your choice. This was preferred to switches that only an administrator can
flip, because a portable copy of Heimdall has no installer and no simple way for an administrator to
turn a pack on for you.

### Recipes, not plugins

Heimdall does not load code written by others into itself. A recipe can only describe how to run a
program that is already on the computer: which fields to show, which arguments to pass and how to
display the output. It ships no script and no binary, and it never goes through a command shell.

A plugin loaded into Heimdall would see everything Heimdall sees, saved passwords included. A recipe
cannot: Heimdall passes it only what you type into its fields and, if it asks for it, the host and
port of the session you selected. The program it starts still runs with your rights. Plugins that run inside Heimdall are not offered today.

---

## Turning a pack on or off

1. Open **Settings**.
2. Go to **Advanced** -> **Tools & integrations** -> **Tool packs**.
3. Flip the switch of the pack. Each switch shows the pack, a short description and how many tools it
   holds.
4. Save the settings.

What happens next:

- The tools of a pack you turned off disappear from the Tools tab, the sidebar, the command palette
  and the tool picker. If you try to open one anyway, the status bar says why it is refused. A
  search in the Tools tab that matches tools of a pack you turned off says how many matched and
  points to Settings, without naming them.
- A tab that is already open stays open until you close it. A recipe tab stops a run in progress
  and cannot run again until the pack is back.
- Your favorites and saved entries come back when you turn the pack on again.
- The pack choices are saved with the rest of your settings, so **Export settings...** and
  **Import settings...** carry them. When an imported file changes them, the change is shown among
  the settings to check first, before you confirm.

If a switch is off, greyed out and says it is set by your organisation's policy, the pack is
forbidden on this machine. You cannot turn it on from Settings; ask whoever manages your workstation.

---

## Recipes

A recipe is one text file, named `*.heimdall-recipe.json`, that turns a program already on your
computer into a Heimdall tool: a form with fields, a Run button and the program's output in a tab.

### Adding a recipe

1. Turn the **Recipes** pack on, as in [Turning a pack on or off](#turning-a-pack-on-or-off), and save.
2. Go to **Settings** -> **Advanced** -> **Tools & integrations** -> **Recipes**.
3. Choose **Import a recipe...** and pick the file.
4. Read the preview. It shows the full path of the program that will run and every argument exactly as
   written in the file, one per line.
5. Confirm only if you trust the file and its author. Nothing is kept before you confirm.

The tool then appears in the Tools tab under **Recipes**, in the sidebar and in the command palette,
marked "Unverified recipe by" and the author's name. That name is only what the file says: recipes are
not signed and not reviewed by the Heimdall project.

You can import a recipe while the pack is off; it is stored and appears once you turn the pack on.

### What protects you, and what does not

- **The preview is the real barrier.** Heimdall refuses some programs and some arguments, but those
  rules narrow what a recipe can ask for; they do not make a recipe safe. A recipe is as dangerous as
  the program it runs and the arguments it gives.
- By default a recipe may only run programs from the Windows folder and the Program Files folders. You
  can add other folders on a local drive under **Folders recipes may run programs from**, below the
  Recipes list.
- If the program changes after the import (another file, a missing file, a folder no longer allowed),
  the run is refused and you import the recipe again.

### Replacing or removing a recipe

Each recipe in the Recipes list can be exported or removed. To replace one, import a file with the
same id: the preview says what changes and asks you to confirm. A removed recipe disappears from the
Tools tab, and anything saved that used it becomes unavailable.

If a recipe already imported no longer loads, it stays in the list with a line that says why: the file
changed, is missing, cannot be read, or is refused by this version of Heimdall.

### Writing your own

The complete format, with an example, every rule and every message, is in
[TOOLS.md](TOOLS.md#recipes). What the rules do and do not protect against is in
[SECURITY.md](SECURITY.md#recipes).

---

## For administrators

### Forbidding a pack on a machine

Set one `REG_DWORD` value per pack under `HKLM\Software\Policies\Heimdall`, the same key as the other
Heimdall policies:

| Value | Pack |
|---|---|
| `ToolPackEssentials` | Essentials |
| `ToolPackNetworkDiagnostics` | Network diagnostics |
| `ToolPackAdministration` | Administration |
| `ToolPackAudit` | Audit and reconnaissance |
| `ToolPackRecipes` | Recipes |

- `0` forbids the pack. Any other value, another value type, or no value at all means no policy for
  that pack. `2` is reserved for a later "forced on" and is treated as no policy today.
- The Core pack has no value: it can never be forbidden.
- Only the machine hive (`HKLM`) is read. The user hive is not, because the user the policy applies to
  can write to it.
- Heimdall reads the values once, the first time it needs them. Restart Heimdall after a change.

### What the user sees

- The switch of a forbidden pack shows off and greyed out, with a line saying it is set by the
  organisation's policy.
- The pack's tools are hidden and refused, whatever the user chose.
- With `ToolPackRecipes` at `0`, importing a recipe is refused too.
- With `ToolPackAudit` at `0`, the privilege launcher refuses to start, including from a hand-built
  command line.
- The user's own choice stays in their settings file. Lifting the policy gives it back.

### What a policy does not do

A pack policy is a convenience for administrators, **not a security boundary**:

- the tools stay in the binary and on disk;
- a local administrator can change the policy;
- some features that resemble a pack's tools are outside it. For example, the Windows services tool
  can elevate to restart a service and sits in Administration, not Audit; the server context menu can
  send Wake-on-LAN packets on its own; detected external tools such as PsExec belong to no pack.

The full list of limits is in [SECURITY.md](SECURITY.md#tool-packs-machine-policy).

### What is not available today

- Choosing packs in the installer, or installation levels.
- Removing a pack's tools from disk.
- Forcing a pack on for users.
- Plugins that run inside Heimdall.

---

## See also

- [User Guide](USER-GUIDE.md#choosing-which-tools-appear): the short version of the user steps.
- [Feature reference](FEATURES.md#tool-packs): packs and recipes among the other features.
- [Tools](TOOLS.md): every tool with its pack, and the recipe format.
- [Security](SECURITY.md#tool-packs-machine-policy): the machine policy and its limits in detail.
