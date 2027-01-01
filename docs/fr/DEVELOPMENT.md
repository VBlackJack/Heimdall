<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

*Ce document est la version française de [../DEVELOPMENT.md](../DEVELOPMENT.md). / This document is the French version.*

# Guide de développement

Référence de développement commune pour Heimdall. Ce fichier fait partie de la
documentation versionnée du projet : n'y placez ni chemins locaux à une machine,
ni identifiants, ni préférences d'éditeur, ni notes de travail temporaires.

## Vue d'ensemble du projet

Heimdall est un gestionnaire de connexions Windows en .NET 10 / WPF, destiné aux
sessions RDP, SSH, SFTP, VNC, Telnet, FTP, Citrix et shell local. L'application
s'appuie sur MVVM via CommunityToolkit.Mvvm, sur SSH.NET 2026.0.1 pour SSH/SFTP,
sur WebView2 pour les terminaux embarqués et le VNC, et sur DPAPI + HMAC-SHA256
pour la protection locale des identifiants.

Le fichier de solution est `Heimdall.slnx`. Les projets sources se trouvent sous
`src/` et les projets de tests sous `tests/`.

## Compilation, tests et exécution

Commandes courantes :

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

Des raccourcis batch sont également disponibles :

- `Run.bat` - compilation et lancement
- `Test.bat` - exécution des tests
- `Build.bat` - compilation debug
- `Release.bat` - chaîne de release

La référence actuelle pour la suite complète est :

```powershell
dotnet test Heimdall.slnx --no-build
```

Les tests de la page du terminal ont besoin de Node.js dans le `PATH` ; sans lui, ils sont ignorés en local et échouent en CI.

Mesuré le 2026-09-17 : 12 833 tests sur les huit assemblages, tous réussis,
aucun ignoré. C'est une observation datée et non une cible ; elle sert à repérer
une exécution qui aurait perdu un assemblage entier.

Les résumés TRX par projet peuvent masquer les tests ignorés ou annoncer des
totaux plus faibles. Utilisez la commande agrégée au niveau de la solution pour
mesurer la vraie référence.

### Un dossier de données à part pour les tests à la main

```powershell
Heimdall.exe --data-dir D:\heimdall-hand-test
```

Les profils, les paramètres, les journaux, les brouillons de diagrammes, la
bibliothèque de commandes et les fichiers temporaires de clés d'hôte d'OpenSSH
natif sont alors lus et écrits dans ce dossier au lieu de `%LOCALAPPDATA%`.
OpenSSH natif refuse un dossier de données sur un partage réseau
(`\\serveur\partage`) ou dont le chemin contient un `%`. Le verrou d'instance
unique dépend du dossier de données : cette
instance tourne donc à côté de la vôtre. `--data-dir=<chemin>` fonctionne aussi, et
un chemin relatif part du dossier courant. Sans l'option, rien ne change.

### Les tests unitaires démarrent isolés du vrai dossier de données

`tests/Directory.Build.targets` compile `tests/Shared/ProductIsolation.cs` dans
chaque projet de test qui référence `Heimdall.App` : avant tout test, le démarrage
du produit est coupé et le dossier de données est un dossier temporaire. Un nouveau
projet de ce genre a besoin d'une entrée `InternalsVisibleTo`, rien de plus. Un test
ne doit ni remettre l'interrupteur à false ni appeler `UseDataRoot`. Seuls les chemins
qui passent par `ApplicationDataPathResolver` sont redirigés.

## Pièges du script de build

`Build.ps1 -SkipTests` saute la passe de tests, mais saute aussi la compilation
des assemblies de tests. Enchaîner immédiatement sur `dotnet test --no-build`
peut exécuter des binaires obsolètes, voire ne trouver aucun test.

Lorsque vous itérez sur les tests après une compilation sans tests, lancez :

```powershell
dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false
dotnet test Heimdall.slnx --no-build
```

Le script de build n'écrit les métadonnées de version dans
`src/Heimdall.App/Heimdall.App.csproj` que lors d'une vraie exécution Release
(`-Mode Release` sans `-DryRun`), parce que cette écriture devient le commit de
release. Une compilation Debug et une simulation passent les mêmes valeurs à
MSBuild (`-p:Version`, `-p:InformationalVersion`) et laissent le fichier intact.

## Conventions de version

`Heimdall.App.csproj` porte :

- `<Version>1.Y.MMDD.N</Version>`, `Y` étant l'année moins 2026 et `N` la séquence du
  jour sans zéro initial (`1.0.1127.1` en 2026, `1.1.0101.1` en 2027). Cette valeur ne
  doit jamais reculer : Windows Installer saute un fichier quand celui qui est installé
  a une version plus haute, puis retire l'ancien produit, et une mise à jour par MSI se
  terminerait sans `Heimdall.exe` (`ConvertTo-AssemblyVersion` dans
  `scripts/BuildVersioning.ps1`)
- le MSI reçoit sa propre ProductVersion dérivée du numéro de build
  (`ConvertTo-MsiProductVersion` dans le même script)
- `<InformationalVersion>YYYY.MMDDxx</InformationalVersion>`

`Build.ps1` incrémente automatiquement `xx` en fonction des dossiers de
distribution existants, de la version courante du projet et, quand elles sont
disponibles, des tags de release GitHub récents. L'option `-Version` court-circuite
l'incrémentation automatique et attend le format `YYYY.MMDDxx`.

Les sorties de build sont ignorées par Git et écrites sous :

- `Dist/debug/`
- `Dist/release/`
- `Dist/installers/`

## Nommage des branches

Une branche porte le nom de **ce que change le travail**, jamais celui de qui ou de quoi l'a
produit.

```
<type>/<description-courte-en-kebab>
```

`<type>` reprend le vocabulaire déjà utilisé par les sujets de commit, pour qu'une branche et ses
commits s'accordent : `feat`, `fix`, `docs`, `test`, `refactor`, `perf`, `ci`, `build`, `style`,
`chore`, `release`.

```
feat/rdp-hardware-rendering-setting
fix/bulk-connect-summary-truth
docs/rdp-memory-measured
test/credential-protector-isolation
```

Ne préfixez **pas** une branche du nom d'un outil ou d'un assistant. `claude/...` et `codex/...`
ont été utilisés jusqu'au 2026-08-25 et ont disparu : ils disaient qui avait tapé, ce dont
personne n'a besoin, et masquaient ce qui changeait, ce dont tout le monde a besoin. Devant une
liste de trente branches, on doit pouvoir dire à quoi sert chacune sans l'ouvrir.

Il n'y a volontairement pas de `add/`. Il veut dire la même chose que `feat/`, et deux préfixes
pour un seul sens, c'est ainsi qu'une convention pourrit.

## Standards de code

- Licence : Apache 2.0, auteur "Julien Bombled" sur les nouveaux fichiers.
- Le code, les commentaires et la documentation versionnée sont en anglais.
- Les types référence nullables sont activés sur l'ensemble des projets.
- Les avertissements sont traités comme des erreurs via `Directory.Build.props`.
- Privilégier les API asynchrones et ne jamais bloquer le thread UI.
- Garder la logique WPF dans les ViewModels ; le code-behind doit se limiter au
  câblage minimal des événements, sauf si l'intégration plateforme impose
  autre chose.
- Les chaînes visibles par l'utilisateur appartiennent aux catalogues sous
  `locales/`, à tous.
- Les arguments de shell doivent passer par `InputValidator.EscapeShellArg()` ou
  par une API d'arguments structurée telle que `ProcessStartInfo.ArgumentList`.
- Préférer les patterns et les API utilitaires déjà présents dans le projet
  plutôt que d'introduire de nouvelles abstractions.

## Conventions de documentation

Trois catégories, et un fichier appartient à exactement l'une d'elles.

**Les documents privés et de travail** vivent dans `local/` à la racine du dépôt, ignoré par git.
Briefs d'agents, audits en cours, notes de reprise, captures de diagnostic, journaux d'opérations.
Rien de ce qui s'y trouve n'est publié.

**Les documents publics** sont versionnés et existent en deux langues. L'anglais reste à son
emplacement habituel (`README.md`, `docs/*.md`) ; le français vit en miroir (`README.fr.md`,
`docs/fr/*.md`). Chaque version pointe vers l'autre sous son titre. Une modification de l'une n'est
pas terminée tant que l'autre ne dit pas la même chose.

**Les notes de version publiées** sont en anglais seul, dans `docs/release-notes/v<version>.md`.
Elles sont lues depuis une page de release GitHub et depuis le programme de mise à jour intégré, par
des gens qui n'ont jamais choisi de langue, et le
fichier publié n'est jamais bilingue : une moitié française dans le fichier double la maintenance et
divise par deux l'attention portée à la moitié anglaise. `ReleaseNotesLanguageGuardTests` applique
cette règle à partir de la v2026.083101. Les notes publiées avant cette version sont antérieures à la
règle et restent telles qu'elles ont été publiées : réécrire le corps d'une release lui ferait dire
ce que la release n'a jamais dit.

Un miroir français dans un fichier séparé, `docs/fr/release-notes/v<version>.md`, est autorisé et
facultatif. Quand il existe, il s'écrit avant la publication, dans le commit
`docs: prepare v<version> release notes`, pour que le tag le contienne. La note anglaise y renvoie
par une URL absolue épinglée sur le tag
(`https://github.com/VBlackJack/Heimdall/blob/v<version>/docs/fr/release-notes/v<version>.md`),
parce qu'un lien relatif est mort sur une page de release. Une garde refuse `](../fr/` dans
`docs/release-notes`.

`docs/CHANGELOG.md` reste en anglais seul. C'est un journal chronologique d'ingénierie, du même
genre que les notes de version, et le traduire imposerait une double maintenance perpétuelle sans
lecteur.

### Caractères

Les documents français utilisent les accents français, ceux que produit un clavier AZERTY.

Deux sortes de caractères sont refusées, dans les deux langues, et pour la même raison : un
caractère ASCII ordinaire dit la même chose et survit à un terminal Windows, un diff, une page de
code console et un journal de CI.

| Refusé | Écrire |
|---|---|
| tiret cadratin, tiret demi-cadratin, trait d'union Unicode, signe moins | `-` |
| guillemets courbes, guillemets bas, **guillemets français** | `"` |
| apostrophe courbe | `'` |
| points de suspension en un caractère | `...` |
| espaces insécable, fine et de largeur nulle, marque d'ordre des octets | une espace ordinaire, ou rien |
| **ligatures oe et ae** | `oe`, `ae` |

Les guillemets et les ligatures figurent sur cette liste parce que le clavier AZERTY ne les produit
pas : en écrire un, c'est aller chercher un substitut que le terminal du lecteur ne rendra
peut-être pas. `scripts/NotesTypographyGuard.ps1` les déclare délibérément absents, avec les
mêmes remèdes.

**Les flèches, les caractères de tracé de boîte, les cases à cocher et les emoji sont les
bienvenus.** Un graphe de dépendances, un arbre de répertoires et une liste de contrôle se lisent
mieux avec eux, et ils portent quelque chose qu'aucune paire de caractères ASCII ne porte aussi
clairement. C'est une exception délibérée, pas un oubli.

`DocumentationTypographyGuardTests` applique cette règle à tout fichier Markdown à la racine du
dépôt et à tout `docs/`, **récursivement**. La récursivité est assertée séparément, parce qu'un balayage à la main
de `docs/*.md` est un jour passé au vert alors que deux sous-répertoires n'avaient pas été ouverts.

**Les notes de version suivent une règle plus stricte** : caractères ASCII et AZERTY uniquement,
flèches comprises dans le refus. `scripts/NotesTypographyGuard.ps1` y fait autorité et s'exécute en
échec bloquant dans `Build.ps1 -Mode Release`.

## Localisation et i18n

L'interface existe en anglais, en français et en espagnol. Chaque catalogue sous
`locales/` porte les mêmes 7 800+ clés, et `LocaleCatalogueParityTests` l'impose dans
les deux sens et sur les paramètres de format. Ajouter une langue fait l'objet d'une
liste de contrôle dans [CONTRIBUTING.fr.md](../../CONTRIBUTING.fr.md).

Le nombre de clés est cité dans six documents sous forme de plancher, le nombre du
catalogue arrondi à la centaine inférieure et suivi d'un signe plus : ajouter quelques
clés le laisse exact. Un test échoue quand le nombre franchit une centaine et que le
chiffre cité n'est plus ce plancher. `scripts/Update-DocumentedKeyCount.ps1` écrit le
chiffre dans les six ; `-Check` se contente de signaler.

Conventions de nommage :

- Clés en CamelCase par contexte, par exemple `ErrorPlinkNotFound` ou
  `BtnConnect`.
- Le nouveau XAML doit privilégier `{loc:Translate Key}` pour une mise à jour de
  la locale en direct.
- Les anciens chemins impératifs `ApplyLocalization()` subsistent ; la migration
  est incrémentale.
- Les descriptions d'outils peuvent utiliser `ToolDescriptor.DescriptionKey` ;
  sinon la convention par défaut est `ToolDesc{Id}`.

## Conventions de namespaces

Avant de créer un nouveau namespace sous `Heimdall.Core.*`, confrontez le nom
choisi aux namespaces .NET de premier niveau tels que `System`, `IO`, `Net`,
`Threading`, `Linq`, `Text`, `Collections`, `Diagnostics`, `Security`, `Runtime`
et `Globalization`.

En cas de collision, choisissez un namespace propre au projet et sans ambiguïté,
puis alignez le chemin du dossier dessus. Exemple : utiliser
`Heimdall.Core.SystemInfo` avec `src/Heimdall.Core/SystemInfo/`, et non
`Heimdall.Core.System`.

## Où trouver quoi

- `src/Heimdall.Core/` - modèles partagés, configuration, sécurité,
  localisation, machine à états, découverte, validation.
- `src/Heimdall.Ssh/` - intégration SSH.NET, Pageant, repli Plink, confiance des
  clés hôtes, gestionnaire de tunnels.
- `src/Heimdall.Sftp/` - implémentations SFTP/FTP de `IRemoteBrowser` et édition
  de fichiers distants.
- `src/Heimdall.Rdp/` - hôte ActiveX RDP et utilitaires de remplissage
  automatique des identifiants.
- `src/Heimdall.Terminal/` - shell local, mode pipe, Telnet, abstractions de
  terminal.
- `src/Heimdall.App/` - racine de composition WPF, services, handlers, view
  models, vues, thèmes, localisation.
- `src/TwinShell.*` - persistance de la bibliothèque de commandes, modèles de
  base et intégration.
- `tests/` - projets de tests xUnit correspondant aux zones du code source.
- `docs/ARCHITECTURE.md` - architecture générale et décisions de conception.
- `docs/SECURITY.md` - modèle de menace, contrôles de sécurité, limitations et
  références des tests de sécurité.
- `docs/TOOLS.md` - catalogue des outils intégrés, registre d'outils, fournisseurs
  externes, SecNumCloud et référence de la Command Library.
- `docs/TROUBLESHOOTING.md` - problèmes connus de développement/exécution et
  leurs correctifs.

## Attentes vis-à-vis de la CI

La CI doit imposer :

- restore en mode verrouillé (`dotnet restore --locked-mode`), puis build avec
  les avertissements traités comme des erreurs ;
- la suite de tests complète de la solution, hors catégories `CIUnstable` et
  `RequiresDesktop`, exécutées dans des chaînes non bloquantes (voir
  CI_FLAKY_TESTS.md) ;
- la parité des clés de locale JSON (via la suite de tests) ;
- les contrôles de formatage (`dotnet format --verify-no-changes`) ;
- les tests propres aux modules de l'éditeur milkdown (`npm test`) ;
- une analyse des paquets vulnérables : un paquet NuGet vulnérable reste un
  avertissement, une analyse qui ne va pas à son terme échoue, et l'audit npm
  échoue en sévérité haute ou critique hors de sa base de référence ;
- des contrôles PowerShell sur les scripts de build et de release.

Les références de paquets sont verrouillées : `Directory.Build.props` active
`RestorePackagesWithLockFile` et la CI restaure avec `--locked-mode` ; un
changement de paquet doit donc committer le `packages.lock.json` régénéré de
chaque projet concerné. Les mises à jour de dépendances arrivent par Dependabot,
en pull requests vers la branche par défaut (`master`) : NuGet chaque semaine (cinq ouvertes au plus ;
correctifs `Microsoft.*` et `System.*` groupés ; versions majeures retenues pour
`wix` (l'outil en ligne de commande WiX), `WixToolset.*`, JsonSchema.Net,
Xunit.StaFact, et `Microsoft.*`/`System.*` jusqu'au passage à .NET 11 ;
FluentAssertions retenu sous 8.0), GitHub Actions chaque mois.

Commande de revue manuelle des dépendances :

```powershell
dotnet list Heimdall.slnx package --vulnerable --include-transitive
```

Les analyses de vulnérabilités peuvent remonter des avis sans chemin de mise à
niveau immédiat ; examinez les résultats avant d'en faire des points bloquants
pour une release.
