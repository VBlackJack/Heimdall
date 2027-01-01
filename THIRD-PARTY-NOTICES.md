<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Third-party notices

*Also available in French: [THIRD-PARTY-NOTICES.fr.md](THIRD-PARTY-NOTICES.fr.md) and Spanish: [THIRD-PARTY-NOTICES.es.md](THIRD-PARTY-NOTICES.es.md).*

Heimdall is licensed under the Apache License 2.0 (see [LICENSE](LICENSE)). It
redistributes the third-party components listed below, each under its own licence.
This file covers what ships to a user, and it ships with Heimdall, beside the
licence texts in the [licenses](licenses) folder. Components used only to build or test
Heimdall are listed separately at the end and are not redistributed.

Every licence recorded here was read from the component itself, not inferred:
NuGet licences come from the `<license>` element of each package's `.nuspec`, and
the vendored components from their upstream licence text. See
[How this file is verified](#how-this-file-is-verified).
One text is an exception: [licenses/gsudo.txt](licenses/gsudo.txt) was reconstructed
from the copyright line of `gsudo.exe` and the standard MIT terms, and is not a copy
of the upstream file.

## Vendored components

These are committed to the repository and shipped inside the installer.

| Component | Version | Publisher | Licence | Upstream |
|---|---|---|---|---|
| PuTTY `plink.exe` | Release 0.83 | Simon Tatham | MIT | https://www.chiark.greenend.org.uk/~sgtatham/putty/ |
| gsudo `gsudo.exe` | 2.5.1 | Gerardo Grignoli | MIT | https://github.com/gerardog/gsudo |
| draw.io embed | 31.4.5 | JGraph Ltd | Apache-2.0 | https://github.com/jgraph/drawio |
| Microsoft Edge WebView2 SDK | 1.0.2903.40 | Microsoft Corporation | Proprietary, redistributable | https://developer.microsoft.com/microsoft-edge/webview2/ |
| xterm.js (with addon-fit 0.10.0 and addon-webgl 0.18.0) | 5.5.0 | The xterm.js authors | MIT | https://github.com/xtermjs/xterm.js |
| noVNC | 1.5.0 | The noVNC Authors | MPL-2.0 | https://github.com/novnc/noVNC |
| pako | 1.0.3 | Nodeca | MIT / Zlib | https://github.com/nodeca/pako |
| Milkdown editor bundle | 7.23.0 | Milkdown | MIT (it also holds DOMPurify 3.5.1, MPL-2.0 OR Apache-2.0) | https://github.com/Milkdown/milkdown |

PuTTY is copyright 1997-2026 Simon Tatham. Only `plink.exe` is redistributed, not
the full PuTTY suite.

The draw.io tree under `src/Heimdall.App/Assets/drawio/` is a pruned subset of the
upstream distribution; what was removed and why is recorded in
[VENDORED.md](src/Heimdall.App/Assets/drawio/VENDORED.md).

### The non-OSI components

The three WebView2 assemblies in `src/Heimdall.App/lib/webview2/`
(`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`,
`WebView2Loader.dll`) are Microsoft redistributables. They are freely
redistributable under the Microsoft Edge WebView2 SDK licence terms, but that
licence is proprietary rather than OSI-approved. The Self-Contained edition also
ships the Microsoft Edge WebView2 Fixed Version Runtime 159.0.4402.78, a second
Microsoft redistributable. Both editions ship the .NET and Windows Desktop
runtimes, whose packages declare the MIT licence. SQLite is in the public domain.
Every other component Heimdall ships carries an OSI-approved licence.

This is called out on purpose: open-source code-signing programs ask whether a
project contains proprietary components, and WebView2 is the only honest answer
for Heimdall.

## NuGet packages redistributed with the application

Direct references from the shipped projects under `src/`.

| Package | Version | Licence |
|---|---|---|
| AvalonEdit | 6.3.1.120 | MIT |
| CommunityToolkit.Mvvm | 8.4.0 | MIT |
| FluentFTP | 55.1.0 | MIT |
| JsonSchema.Net | 7.4.0 | MIT |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | MIT |
| LibGit2Sharp | 0.32.0 | MIT |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.16 | MIT |
| Microsoft.Extensions.Caching.Memory | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| SSH.NET | 2026.0.1 | MIT |
| System.Management | 10.0.16 | MIT |
| System.Security.Cryptography.ProtectedData | 10.0.16 | MIT |
| ThemeForge.Theme | 2.2.0 | Apache-2.0 |
| YamlDotNet | 18.1.2 | MIT |

`ThemeForge.Theme` is published by the author of Heimdall and is itself Apache-2.0.

Counting transitive dependencies, 38 distinct packages reach the shipped
application. The table above lists the direct references; the complete closure,
including versions resolved at build time, is produced by:

```bash
dotnet list src/Heimdall.App/Heimdall.App.csproj package --include-transitive
```

## Not redistributed: build and test only

These are referenced by projects under `tests/` and never reach a user's machine.
They are listed for completeness, not as a redistribution notice.

| Package | Version | Licence |
|---|---|---|
| FlaUI.Core | 5.0.0 | MIT |
| FlaUI.UIA3 | 5.0.0 | MIT |
| FluentAssertions | 7.2.2 | Apache-2.0 |
| Microsoft.Extensions.TimeProvider.Testing | 10.11.1 | MIT |
| Microsoft.NET.Test.Sdk | 17.14.2 | MIT |
| Xunit.StaFact | 1.2.69 | MS-PL |
| coverlet.collector | 10.1.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 |

## How this file is verified

Licences are read from the components, never assumed from reputation:

- NuGet packages: the `<license type="expression">` element of the `.nuspec` in
  the local package cache. `LibGit2Sharp` predates that element and declares
  `<license type="file">`, so its licence was read from the `LICENSE.md` shipped
  inside the package.
- `plink.exe` and `gsudo.exe`: the publisher's own licence page, cross-checked
  against the version metadata embedded in the binary.
- draw.io: the version and licence recorded in `VENDORED.md`, alongside upstream.
- xterm.js, noVNC, pako and the Milkdown bundle: the version and licence recorded
  in each `VENDORED.md`, and the DOMPurify entry of the bundle's lock file.

Re-check this file whenever a dependency is added, removed, or upgraded across a
major version, and whenever a binary under `Assets/` or `lib/` is refreshed.

Last verified: 2026-12-22, against commit `7b85b77c`.
