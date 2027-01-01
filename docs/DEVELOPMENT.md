<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Development Guide

*Also available in French: [fr/DEVELOPMENT.md](fr/DEVELOPMENT.md).*

Shared development reference for Heimdall. This file is versioned project
documentation; keep machine-local paths, credentials, editor preferences, and
temporary workflow notes out of it.

## Project Overview

Heimdall is a .NET 10 WPF Windows connection manager for RDP, SSH, SFTP,
VNC, Telnet, FTP, Citrix, and local shell sessions. The app uses MVVM via
CommunityToolkit.Mvvm, SSH.NET 2026.0.1 for SSH/SFTP, WebView2 for embedded
terminals and VNC, and DPAPI + HMAC-SHA256 for local credential protection.

The solution file is `Heimdall.slnx`. Source projects live under `src/` and
test projects live under `tests/`.

## Build, Test, And Run

Common commands:

```powershell
dotnet build
dotnet test
dotnet run --project src/Heimdall.App
powershell -File Build.ps1
powershell -File Build.ps1 -Mode Release
powershell -File Build.ps1 -Mode Release -Publish
powershell -File Build.ps1 -Mode Release -DryRun
powershell -File Build.ps1 -Mode Release -Version 2026.033101
powershell -File Build.ps1 -SkipTests
```

Batch shortcuts are also available:

- `Run.bat` - build and launch
- `Test.bat` - run tests
- `Build.bat` - debug build
- `Release.bat` - release pipeline

The current full-suite baseline is:

```powershell
dotnet test Heimdall.slnx --no-build
```

The terminal page tests need Node.js on `PATH`; without it they are skipped locally and fail in CI.

Measured on 2026-09-17: 12,833 tests across the eight assemblies, all passing,
none skipped. That is a dated observation rather than a target; what it is for
is spotting a run that lost a whole assembly.

Per-project TRX summaries can hide skipped tests or report smaller totals.
Use the aggregated solution command when checking the real baseline.

### A separate data directory for hand tests

```powershell
Heimdall.exe --data-dir D:\heimdall-hand-test
```

The profiles, settings, logs, diagram drafts, the command library and the
temporary host key files of native OpenSSH are then read from and written to
that directory instead of `%LOCALAPPDATA%`. Native OpenSSH refuses a data
directory on a network share (`\\server\share`) or with a `%` in its path. The
single-instance lock is keyed on the data directory, so this instance runs beside
your own. `--data-dir=<path>` works too, and a relative path is taken from the
current directory. Without the option nothing changes.

### Unit tests start isolated from the real data directory

`tests/Directory.Build.targets` compiles `tests/Shared/ProductIsolation.cs` into
every test project that references `Heimdall.App`: before any test, the product
startup is switched off and the data directory is a temporary folder. A new such
project needs an `InternalsVisibleTo` entry, nothing else. A test must not set the
switch to false or call `UseDataRoot`. Only paths that go through
`ApplicationDataPathResolver` are redirected.

## Build Script Gotchas

`Build.ps1 -SkipTests` skips the test pass and also skips building test
assemblies. Running `dotnet test --no-build` immediately afterwards can run
stale binaries or fail to find tests.

When iterating on tests after a skipped build, run:

```powershell
dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false
dotnet test Heimdall.slnx --no-build
```

The build script writes the version metadata into
`src/Heimdall.App/Heimdall.App.csproj` only on a real Release run (`-Mode Release`
without `-DryRun`), because that write becomes the release commit. A Debug build
and a dry run pass the same values to MSBuild (`-p:Version`,
`-p:InformationalVersion`) and leave the file untouched.

## Version Conventions

`Heimdall.App.csproj` carries:

- `<Version>1.Y.MMDD.N</Version>`, `Y` being the year minus 2026 and `N` the day's
  sequence without padding (`1.0.1127.1` in 2026, `1.1.0101.1` in 2027). This value
  must never go down: Windows Installer skips a file when the installed one has a
  higher version, then removes the old product, so an MSI upgrade would end without
  `Heimdall.exe` (`ConvertTo-AssemblyVersion` in `scripts/BuildVersioning.ps1`)
- the MSI gets its own ProductVersion from the build number
  (`ConvertTo-MsiProductVersion` in the same script)
- `<InformationalVersion>YYYY.MMDDxx</InformationalVersion>`

`Build.ps1` auto-increments `xx` based on existing distribution folders, the
current project version, and recent GitHub release tags when available. The
`-Version` flag overrides auto-increment and expects the `YYYY.MMDDxx` format.

Build outputs are ignored and written under:

- `Dist/debug/`
- `Dist/release/`
- `Dist/installers/`

## Branch Naming

A branch is named after **what the change is**, never after who or what produced it.

```
<type>/<short-kebab-description>
```

`<type>` is the same vocabulary the commit subjects already use, so a branch and its commits
agree: `feat`, `fix`, `docs`, `test`, `refactor`, `perf`, `ci`, `build`, `style`, `chore`,
`release`.

```
feat/rdp-hardware-rendering-setting
fix/bulk-connect-summary-truth
docs/rdp-memory-measured
test/credential-protector-isolation
```

Do **not** prefix a branch with the name of a tool or an assistant. `claude/...` and `codex/...`
were used until 2026-08-25 and are gone: they said who typed, which nobody needs, and hid what
changed, which everybody does. A reader listing thirty branches should be able to tell what each
one is for without opening it.

There is deliberately no `add/`. It means the same thing as `feat/`, and two prefixes for one
meaning is how a convention rots.

## Code Standards

- License: Apache 2.0, author "Julien Bombled" on new files.
- Code, comments, and versioned docs use English.
- Nullable reference types are enabled project-wide.
- Warnings are errors via `Directory.Build.props`.
- Prefer async APIs and do not block the UI thread.
- Keep WPF logic in ViewModels; code-behind should remain minimal event
  wiring unless the platform integration requires otherwise.
- User-facing strings belong in the catalogues under `locales/`, all of them.
- Shell arguments must go through `InputValidator.EscapeShellArg()` or a
  structured argument API such as `ProcessStartInfo.ArgumentList`.
- Prefer existing project patterns and helper APIs over new abstractions.

## Documentation Conventions

Three categories, and a file belongs to exactly one of them.

**Private and working documents** live in `local/` at the repository root, which is gitignored.
Agent briefs, audits in progress, resumption notes, diagnostic captures, operation logs. Nothing
there is published.

**Public documents** are versioned and exist in two languages. English stays at its usual location
(`README.md`, `docs/*.md`); French mirrors it (`README.fr.md`, `docs/fr/*.md`). Each version links
to the other under its title. A change to one is not finished until the other says the same thing.

**Published release notes** are English only, in `docs/release-notes/v<version>.md`. They are read
from a GitHub release page and from the in-app updater, by people who never chose a locale, and the
published file is never bilingual: a French half inside it doubles the maintenance and halves the
attention the English half gets. `ReleaseNotesLanguageGuardTests` enforces this from v2026.083101
on. Notes published before that version predate the rule and are kept exactly as they were
published: rewriting a release body would make it say something the release never said.

A French mirror in a separate file, `docs/fr/release-notes/v<version>.md`, is allowed and optional.
When it exists it is written before publication, in the `docs: prepare v<version> release notes`
commit, so that the tag contains it. The English note links to it with an absolute URL pinned to the
tag (`https://github.com/VBlackJack/Heimdall/blob/v<version>/docs/fr/release-notes/v<version>.md`),
because a relative link is dead on a release page. A guard refuses `](../fr/` in
`docs/release-notes`.

`docs/CHANGELOG.md` is English only. It is a chronological engineering record of the same genre as
the release notes, and translating it would impose permanent double maintenance with no reader.

### Characters

French documents use French accents, the ones an AZERTY keyboard produces.

Two kinds of character are refused, in both languages, and for the same reason: a plain ASCII
character says the same thing and survives a Windows terminal, a diff, a console code page and a
CI log.

| Refused | Write |
|---|---|
| em dash, en dash, unicode hyphen, minus sign | `-` |
| curly quotes, low quotes, **French guillemets** | `"` |
| curly apostrophe | `'` |
| single-character ellipsis | `...` |
| no-break, narrow and thin spaces, zero-width space, byte order mark | a plain space, or nothing |
| **oe and ae ligatures** | `oe`, `ae` |

The guillemets and the ligatures are on that list because the AZERTY layout does not produce
them: writing one means reaching for a substitute the reader's terminal may not render.
`scripts/NotesTypographyGuard.ps1` lists them as deliberately absent, with the same remedies.

**Arrows, box-drawing characters, ballot boxes and emoji are welcome.** A dependency graph, a
directory tree and a checklist read better with them, and they carry something no pair of ASCII
characters carries as clearly. That is a deliberate exception rather than an oversight.

`DocumentationTypographyGuardTests` enforces this over every Markdown file at the repository
root and all of `docs/`, **recursively**. The recursion is asserted separately, because a hand-run sweep of
`docs/*.md` once passed while two subdirectories went unexamined.

**Release notes are held to a stricter rule**: ASCII and AZERTY characters only, arrows included
in the refusal. `scripts/NotesTypographyGuard.ps1` is authoritative there and runs fail-closed
inside `Build.ps1 -Mode Release`.

## Localization And I18n

The interface ships in English, French and Spanish. Each catalogue under `locales/`
holds the same 7,800+ keys, and `LocaleCatalogueParityTests` enforces that in both
directions and across format placeholders. Adding a language is a documented
checklist in [CONTRIBUTING.md](../CONTRIBUTING.md).

The key count is quoted in six documents as a floor, the catalogue's count rounded down
to the hundred and followed by a plus sign, so adding a few keys leaves them true. A test
fails once the count crosses a hundred and the quoted figure is no longer that floor.
`scripts/Update-DocumentedKeyCount.ps1` writes the figure into all six; `-Check` only
reports.

Key conventions:

- CamelCase keys by context, for example `ErrorPlinkNotFound` or
  `BtnConnect`.
- New XAML should prefer `{loc:Translate Key}` for live locale updates.
- Legacy imperative `ApplyLocalization()` paths still exist; migration is
  incremental.
- Tool descriptions may use `ToolDescriptor.DescriptionKey`; otherwise the
  default convention is `ToolDesc{Id}`.

## Namespace Conventions

Before creating a new namespace under `Heimdall.Core.*`, check the chosen name
against .NET top-level namespaces such as `System`, `IO`, `Net`, `Threading`,
`Linq`, `Text`, `Collections`, `Diagnostics`, `Security`, `Runtime`, and
`Globalization`.

If the name collides, choose a disambiguated project-specific namespace and
match the folder path to it. Example: use `Heimdall.Core.SystemInfo` with
`src/Heimdall.Core/SystemInfo/`, not `Heimdall.Core.System`.

## Where To Find Things

- `src/Heimdall.Core/` - shared models, config, security, localization,
  state machine, discovery, validation.
- `src/Heimdall.Ssh/` - SSH.NET integration, Pageant, Plink fallback,
  host-key trust, tunnel manager.
- `src/Heimdall.Sftp/` - SFTP/FTP `IRemoteBrowser` implementations and
  remote file editing.
- `src/Heimdall.Rdp/` - RDP ActiveX host and credential autofill helpers.
- `src/Heimdall.Terminal/` - local shell, pipe mode, Telnet, terminal
  abstractions.
- `src/Heimdall.App/` - WPF composition root, services, handlers, view models,
  views, themes, localization.
- `src/TwinShell.*` - command library persistence, core models, and
  integration.
- `tests/` - xUnit test projects matching the source areas.
- `docs/ARCHITECTURE.md` - high-level architecture and design decisions.
- `docs/SECURITY.md` - threat model, security controls, limitations, and
  security test references.
- `docs/TOOLS.md` - built-in tool catalog, tool registry, external provider,
  SecNumCloud, and Command Library reference.
- `docs/TROUBLESHOOTING.md` - known development/runtime issues and fixes.

## CI Expectations

CI should enforce:

- restore in locked mode (`dotnet restore --locked-mode`), then build with
  warnings as errors;
- the full solution test suite, except the `CIUnstable` and `RequiresDesktop`
  categories, which run in non-blocking lanes (see CI_FLAKY_TESTS.md);
- JSON locale key parity (through the test suite);
- formatting checks (`dotnet format --verify-no-changes`);
- the milkdown editor modules' own tests (`npm test`);
- a vulnerable package scan: a vulnerable NuGet package is a warning, a scan
  that does not complete fails, and the npm audit fails at high or critical
  outside its baseline;
- PowerShell gates over the build and release scripts.

Package references are locked: `Directory.Build.props` sets
`RestorePackagesWithLockFile` and CI restores with `--locked-mode`, so a package
change must commit the regenerated `packages.lock.json` of every affected
project. Dependency updates arrive from Dependabot as pull requests against
the default branch (`master`): NuGet weekly (at most five open; `Microsoft.*` and `System.*` patch
updates grouped; majors held back for `wix` (the WiX CLI tool), `WixToolset.*`,
JsonSchema.Net, Xunit.StaFact, and `Microsoft.*`/`System.*` until the move to
.NET 11; FluentAssertions held below 8.0), GitHub Actions monthly.

Manual dependency review command:

```powershell
dotnet list Heimdall.slnx package --vulnerable --include-transitive
```

Vulnerability scans can include advisories without an immediate upgrade path;
review results before turning them into release blockers.
