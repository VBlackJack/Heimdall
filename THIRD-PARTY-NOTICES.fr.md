<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Mentions relatives aux composants tiers

*Également disponible en anglais : [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) et en espagnol : [THIRD-PARTY-NOTICES.es.md](THIRD-PARTY-NOTICES.es.md).*

Heimdall est distribué sous licence Apache 2.0 (voir [LICENSE](LICENSE)). Il
redistribue les composants tiers listés ci-dessous, chacun sous sa propre licence.
Ce fichier couvre ce qui est livré à l'utilisateur, et il est livré avec
Heimdall, à côté des textes de licence du dossier [licenses](licenses). Les composants servant
uniquement à construire ou à tester Heimdall figurent à part, en fin de fichier,
et ne sont pas redistribués.

Chaque licence enregistrée ici a été lue dans le composant lui-même, jamais
déduite : les licences NuGet proviennent de l'élément `<license>` du `.nuspec` de
chaque paquet, et les composants vendorisés de leur texte de licence amont. Voir
la section "Comment ce fichier est vérifié" en fin de document.
Un texte fait exception : [licenses/gsudo.txt](licenses/gsudo.txt) a été reconstitué
à partir de la mention de droit d'auteur de `gsudo.exe` et des termes MIT standard,
et n'est pas une copie du fichier amont.

## Composants vendorisés

Ils sont versionnés dans le dépôt et livrés dans l'installeur.

| Composant | Version | Éditeur | Licence | Amont |
|---|---|---|---|---|
| PuTTY `plink.exe` | Release 0.83 | Simon Tatham | MIT | https://www.chiark.greenend.org.uk/~sgtatham/putty/ |
| gsudo `gsudo.exe` | 2.5.1 | Gerardo Grignoli | MIT | https://github.com/gerardog/gsudo |
| draw.io embed | 31.4.5 | JGraph Ltd | Apache-2.0 | https://github.com/jgraph/drawio |
| Microsoft Edge WebView2 SDK | 1.0.2903.40 | Microsoft Corporation | Propriétaire, redistribuable | https://developer.microsoft.com/microsoft-edge/webview2/ |
| xterm.js (avec addon-fit 0.10.0 et addon-webgl 0.18.0) | 5.5.0 | The xterm.js authors | MIT | https://github.com/xtermjs/xterm.js |
| noVNC | 1.5.0 | The noVNC Authors | MPL-2.0 | https://github.com/novnc/noVNC |
| pako | 1.0.3 | Nodeca | MIT / Zlib | https://github.com/nodeca/pako |
| Bundle de l'éditeur Milkdown | 7.23.0 | Milkdown | MIT (il contient aussi DOMPurify 3.5.1, MPL-2.0 OR Apache-2.0) | https://github.com/Milkdown/milkdown |

PuTTY est sous copyright 1997-2026 Simon Tatham. Seul `plink.exe` est redistribué,
pas la suite PuTTY complète.

L'arborescence draw.io sous `src/Heimdall.App/Assets/drawio/` est un sous-ensemble
élagué de la distribution amont ; ce qui a été retiré, et pourquoi, est consigné
dans [VENDORED.md](src/Heimdall.App/Assets/drawio/VENDORED.md).

### Les composants non OSI

Les trois assemblages WebView2 de `src/Heimdall.App/lib/webview2/`
(`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`,
`WebView2Loader.dll`) sont des redistribuables Microsoft. Ils sont librement
redistribuables selon les termes de licence du SDK Microsoft Edge WebView2, mais
cette licence est propriétaire et non approuvée OSI. L'édition Self-Contained
contient aussi le Fixed Version Runtime 159.0.4402.78 de Microsoft Edge WebView2,
un second redistribuable de Microsoft. Les deux éditions contiennent les runtimes
.NET et Windows Desktop, dont les paquets déclarent la licence MIT. SQLite est
dans le domaine public. Tous les autres composants livrés par Heimdall portent une
licence approuvée OSI.

Le point est signalé volontairement : les programmes de signature de code destinés
à l'open source demandent si le projet contient des composants propriétaires, et
WebView2 est la seule réponse honnête pour Heimdall.

## Paquets NuGet redistribués avec l'application

Références directes des projets livrés, sous `src/`.

| Paquet | Version | Licence |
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

`ThemeForge.Theme` est publié par l'auteur de Heimdall et est lui-même sous
Apache-2.0.

Dépendances transitives comprises, 38 paquets distincts atteignent l'application
livrée. Le tableau ci-dessus liste les références directes ; la fermeture
complète, avec les versions résolues à la construction, s'obtient par :

```bash
dotnet list src/Heimdall.App/Heimdall.App.csproj package --include-transitive
```

## Non redistribués : construction et tests uniquement

Ces paquets sont référencés par les projets sous `tests/` et n'atteignent jamais
la machine d'un utilisateur. Ils sont listés par souci d'exhaustivité, non au
titre d'une redistribution.

| Paquet | Version | Licence |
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

## Comment ce fichier est vérifié

Les licences sont lues dans les composants, jamais supposées d'après leur
notoriété :

- Paquets NuGet : l'élément `<license type="expression">` du `.nuspec` présent
  dans le cache local. `LibGit2Sharp` est antérieur à cet élément et déclare
  `<license type="file">` ; sa licence a donc été lue dans le `LICENSE.md` livré
  à l'intérieur du paquet.
- `plink.exe` et `gsudo.exe` : la page de licence de l'éditeur, recoupée avec les
  métadonnées de version embarquées dans le binaire.
- draw.io : la version et la licence consignées dans `VENDORED.md`, confrontées à
  l'amont.
- xterm.js, noVNC, pako et le bundle Milkdown : la version et la licence
  consignées dans chaque `VENDORED.md`, et l'entrée DOMPurify du fichier de
  verrouillage du bundle.

Revérifier ce fichier dès qu'une dépendance est ajoutée, retirée ou montée de
version majeure, et dès qu'un binaire sous `Assets/` ou `lib/` est rafraîchi.

Dernière vérification : 2026-12-22, sur le commit `7b85b77c`.
