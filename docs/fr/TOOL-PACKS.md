<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Packs d'outils et recettes

*Également disponible en anglais : [../TOOL-PACKS.md](../TOOL-PACKS.md).*

Heimdall est livré avec une soixantaine d'outils. Vous n'en avez pas besoin de tous, et votre
organisation peut ne pas vouloir certains d'entre eux sur chaque poste. Cette page explique comment
choisir les outils qui apparaissent, comment ajouter vos propres outils, et pourquoi chacun de ces
mécanismes fonctionne comme il fonctionne.

La première partie s'adresse à tous ceux qui utilisent Heimdall. La dernière,
[Pour les administrateurs](#pour-les-administrateurs), s'adresse à ceux qui gèrent Heimdall sur
plusieurs machines.

---

## En bref

| Vous voulez | Où | Par défaut |
|---|---|---|
| Masquer un ensemble d'outils dont vous ne vous servez jamais | `Paramètres -> Avancé -> Outils et intégrations -> Packs d'outils` | Tous les packs activés, sauf Recettes (désactivé pour tous) et, sur une nouvelle installation, Audit et reconnaissance |
| Utiliser les outils d'audit et de reconnaissance | Même endroit, interrupteur **Audit et reconnaissance** | Désactivé sur une nouvelle installation, activé sur une installation qui avait déjà ces outils |
| Ajouter un outil à vous | Activer le pack **Recettes**, puis `Paramètres -> Avancé -> Outils et intégrations -> Recettes -> Importer une recette...` | Désactivé |
| Interdire un pack sur une machine | Une valeur de registre sous `HKLM\Software\Policies\Heimdall` | Aucune politique |

---

## Les packs

Chaque outil intégré appartient à un pack. La colonne Pack de [TOOLS.md](TOOLS.md) donne le pack de
chaque outil.

| Pack | Outils | Contenu | Désactivable |
|---|---|---|---|
| **Core** | 2 | La bibliothèque de commandes et les notes | Non |
| **Essentiels** | 26 | Convertisseurs, générateurs et vérificateurs qui travaillent hors ligne sur votre ordinateur : encodeurs, empreintes, calculatrices, générateurs de mots de passe et de clés, audits de mots de passe et de clés SSH, recherche de CVE | Oui |
| **Diagnostic réseau** | 15 | Ping, DNS, WHOIS, traceroute, en-têtes HTTP, certificats, table ARP, contrôle de sécurité DNS et diagnostics du même ordre | Oui |
| **Administration** | 5 | Visionneuse de journaux, fichier hosts, tâches cron et tâches planifiées, services Windows, éditeur de diagrammes | Oui |
| **Audit et reconnaissance** | 11 | Scanner de ports, collecte de bannières, parcours SNMP, test de pare-feu, cartographie réseau, audit de serveur SSH, audit TLS, énumération SMB, test des identifiants par défaut, audit SecNumCloud, lanceur de privilèges | Oui |
| **Recettes** | 0 intégré | Les outils que vous importez vous-même (voir [Recettes](#recettes)) | Oui |

Les outils que Heimdall détecte sur votre ordinateur, comme PsExec de Sysinternals, n'appartiennent à
aucun pack et ne sont pas concernés par ces interrupteurs.

---

## Pourquoi c'est ainsi

Voici les choix derrière les packs et les recettes, et ce que chacun signifie pour vous.

### Un petit noyau toujours présent

La bibliothèque de commandes et les notes font partie de Heimdall lui-même : d'autres parties de
l'application s'appuient sur elles, et elles contiennent votre propre contenu. Elles n'ont pas
d'interrupteur et aucune politique ne peut les retirer. Tous les autres outils, y compris le
générateur de mots de passe, l'éditeur de diagrammes et le lanceur de privilèges, sont dans un pack
que vous pouvez désactiver.

### Un pack désactivé masque et bloque, il ne désinstalle pas

Désactiver un pack masque ses outils et refuse tous les moyens de les ouvrir : l'onglet Outils, la
barre latérale, la palette de commandes, le sélecteur d'outils, les menus qui mènent d'un outil à un
autre, et les entrées enregistrées. Les outils restent dans l'application, sur le disque.

Ce choix permet à l'interrupteur de fonctionner de la même façon pour une copie portable et pour une
copie installée, et de tout rendre d'un coup quand vous réactivez le pack. Vos favoris et vos entrées
d'outils enregistrées sont conservés pendant qu'un pack est désactivé ; une entrée enregistrée est
affichée grisée, avec la raison, jusqu'au retour du pack. Retirer les outils du disque demanderait à
l'installateur de gérer chaque pack et ses mises à jour, ce qu'il ne fait pas aujourd'hui.

### Audit et reconnaissance démarre désactivé sur une nouvelle installation

Ces outils sondent ou énumèrent des machines sur un réseau. Utilisés sur un réseau que vous n'êtes
pas autorisé à tester, ils peuvent enfreindre une règle de l'entreprise ou la loi, et certains
ressemblent à une attaque pour les outils de surveillance. Un nouvel utilisateur doit les activer en
connaissance de cause, pas les trouver déjà là. L'interrupteur porte un avertissement : ces outils
sondent ou énumèrent des cibles ; ne les utilisez que là où vous y êtes autorisé.

### Une installation existante garde ses outils

Si vous utilisiez Heimdall avant l'arrivée des packs, la mise à jour ne vous a retiré aucun outil :
chaque pack reste activé jusqu'à ce que vous en désactiviez un. Faire disparaître les outils d'audit
pour les utilisateurs actuels lors d'une mise à jour aurait ressemblé à une régression, sans raison
claire à l'écran. Seule une nouvelle installation démarre avec le pack Audit et reconnaissance
désactivé.

### Les recettes sont désactivées pour tout le monde jusqu'à ce que vous les activiez

Les recettes sont l'exception à la règle précédente. Une recette est écrite par quelqu'un d'autre et
lance un programme sur votre ordinateur, avec vos droits. C'est une décision de confiance que vous
seul pouvez prendre ; le pack Recettes a donc été désactivé une fois pour toutes les installations,
anciennes ou nouvelles, au premier démarrage de la version qui l'a apporté. Une fois que vous
l'activez, il reste activé.

### Vous décidez, sauf si votre organisation l'interdit

Les interrupteurs sont à vous, dans les paramètres. Une organisation peut quand même interdire un pack
sur une machine, et sa politique l'emporte alors sur votre choix. Cette solution a été préférée à des
interrupteurs que seul un administrateur pourrait basculer, parce qu'une copie portable de Heimdall
n'a pas d'installateur et pas de moyen simple, pour un administrateur, d'activer un pack à votre
place.

### Des recettes, pas des plugins

Heimdall ne charge pas en lui-même du code écrit par d'autres. Une recette peut seulement décrire
comment lancer un programme déjà présent sur l'ordinateur : quels champs afficher, quels arguments
passer et comment afficher la sortie. Elle n'apporte ni script ni binaire, et elle ne passe jamais
par un interpréteur de commandes.

Un plugin chargé dans Heimdall verrait tout ce que voit Heimdall, mots de passe enregistrés compris.
Une recette ne le peut pas : Heimdall ne lui transmet que ce que vous tapez dans ses champs et, si
elle le demande, l'hôte et le port de la session sélectionnée. Le programme qu'elle lance s'exécute
quand même avec vos droits. Les plugins qui s'exécutent dans Heimdall ne
sont pas proposés aujourd'hui.

---

## Activer ou désactiver un pack

1. Ouvrez les **Paramètres**.
2. Allez dans **Avancé** -> **Outils et intégrations** -> **Packs d'outils**.
3. Basculez l'interrupteur du pack. Chaque interrupteur affiche le pack, une courte description et le
   nombre d'outils qu'il contient.
4. Enregistrez les paramètres.

Ce qui se passe ensuite :

- Les outils d'un pack désactivé disparaissent de l'onglet Outils, de la barre latérale, de la palette
  de commandes et du sélecteur d'outils. Si vous essayez quand même d'en ouvrir un, la barre d'état
  dit pourquoi c'est refusé. Une recherche dans l'onglet Outils qui correspond à des outils d'un
  pack désactivé indique combien correspondent et renvoie aux Paramètres, sans les nommer.
- Un onglet déjà ouvert reste ouvert jusqu'à ce que vous le fermiez. Un onglet de recette arrête
  une exécution en cours et ne peut plus s'exécuter tant que le pack n'est pas revenu.
- Vos favoris et vos entrées enregistrées reviennent quand vous réactivez le pack.
- Les choix de packs sont enregistrés avec le reste de vos paramètres : **Exporter les paramètres...**
  et **Importer des paramètres...** les emportent. Quand un fichier importé les modifie, la
  modification figure parmi les réglages à vérifier en premier, avant de confirmer.

Si un interrupteur est désactivé, grisé, et indique qu'il est défini par la politique de votre
organisation, le pack est interdit sur cette machine. Vous ne pouvez pas l'activer depuis les
paramètres ; adressez-vous à la personne qui gère votre poste.

---

## Recettes

Une recette est un fichier texte, nommé `*.heimdall-recipe.json`, qui transforme un programme déjà
présent sur votre ordinateur en outil Heimdall : un formulaire avec des champs, un bouton Exécuter et
la sortie du programme dans un onglet.

### Ajouter une recette

1. Activez le pack **Recettes**, comme dans [Activer ou désactiver un pack](#activer-ou-désactiver-un-pack),
   et enregistrez.
2. Allez dans **Paramètres** -> **Avancé** -> **Outils et intégrations** -> **Recettes**.
3. Choisissez **Importer une recette...** et sélectionnez le fichier.
4. Lisez l'aperçu. Il montre le chemin complet du programme qui sera lancé et chaque argument
   exactement tel qu'il est écrit dans le fichier, un par ligne.
5. Ne confirmez que si vous faites confiance au fichier et à son auteur. Rien n'est conservé avant
   votre confirmation.

L'outil apparaît alors dans l'onglet Outils sous **Recettes**, dans la barre latérale et dans la
palette de commandes, marqué "Recette non vérifiée de" suivi du nom de l'auteur. Ce nom est seulement
ce que dit le fichier : les recettes ne sont ni signées ni relues par le projet Heimdall.

Vous pouvez importer une recette pendant que le pack est désactivé ; elle est conservée et apparaît dès
que vous activez le pack.

### Ce qui vous protège, et ce qui ne vous protège pas

- **L'aperçu est la vraie barrière.** Heimdall refuse certains programmes et certains arguments, mais
  ces règles restreignent ce qu'une recette peut demander ; elles ne rendent pas une recette sûre. Une
  recette est aussi dangereuse que le programme qu'elle lance et les arguments qu'elle lui donne.
- Par défaut, une recette ne peut lancer que des programmes du dossier Windows et des dossiers Program
  Files. Vous pouvez ajouter d'autres dossiers d'un lecteur local sous **Dossiers où les recettes
  peuvent lancer des programmes**, sous la liste Recettes.
- Si le programme change après l'import (un autre fichier, un fichier absent, un dossier qui n'est plus
  autorisé), l'exécution est refusée et vous importez la recette à nouveau.

### Remplacer ou supprimer une recette

Chaque recette de la liste Recettes peut être exportée ou supprimée. Pour en remplacer une, importez
un fichier qui porte le même identifiant : l'aperçu indique ce qui change et demande confirmation.
Une recette supprimée disparaît de l'onglet Outils, et tout ce qui l'utilisait devient indisponible.

Si une recette déjà importée ne se charge plus, elle reste dans la liste avec une ligne qui dit
pourquoi : le fichier a changé, est absent, ne peut pas être lu, ou est refusé par cette version de
Heimdall.

### Écrire la vôtre

Le format complet, avec un exemple, chaque règle et chaque message, se trouve dans
[TOOLS.md](TOOLS.md#recettes). Ce que les règles protègent et ne protègent pas est décrit dans
[SECURITY.md](SECURITY.md#recettes).

---

## Pour les administrateurs

### Interdire un pack sur une machine

Créez une valeur `REG_DWORD` par pack sous `HKLM\Software\Policies\Heimdall`, la même clé que les
autres politiques de Heimdall :

| Valeur | Pack |
|---|---|
| `ToolPackEssentials` | Essentiels |
| `ToolPackNetworkDiagnostics` | Diagnostic réseau |
| `ToolPackAdministration` | Administration |
| `ToolPackAudit` | Audit et reconnaissance |
| `ToolPackRecipes` | Recettes |

- `0` interdit le pack. Toute autre valeur, un autre type de valeur, ou l'absence de valeur signifie
  aucune politique pour ce pack. `2` est réservé à un futur "forcé activé" et vaut aujourd'hui aucune
  politique.
- Le pack Core n'a pas de valeur : il ne peut jamais être interdit.
- Seule la ruche machine (`HKLM`) est lue. La ruche utilisateur ne l'est pas, parce que l'utilisateur
  visé par la politique peut y écrire.
- Heimdall lit les valeurs une fois, la première fois qu'il en a besoin. Redémarrez Heimdall après une
  modification.

### Ce que voit l'utilisateur

- L'interrupteur d'un pack interdit apparaît désactivé et grisé, avec une ligne indiquant qu'il est
  défini par la politique de l'organisation.
- Les outils du pack sont masqués et refusés, quel que soit le choix de l'utilisateur.
- Avec `ToolPackRecipes` à `0`, l'import d'une recette est refusé aussi.
- Avec `ToolPackAudit` à `0`, le lanceur de privilèges refuse de démarrer, y compris depuis une ligne
  de commande construite à la main.
- Le choix de l'utilisateur reste dans son fichier de paramètres. Lever la politique le lui rend.

### Ce qu'une politique ne fait pas

Une politique de pack est une commodité pour les administrateurs, **pas une frontière de sécurité** :

- les outils restent dans le binaire et sur le disque ;
- un administrateur local peut modifier la politique ;
- certaines fonctions qui ressemblent aux outils d'un pack lui échappent. Par exemple, l'outil des
  services Windows peut s'élever pour redémarrer un service et se trouve dans Administration, pas dans
  Audit ; le menu contextuel d'un serveur peut envoyer des paquets Wake-on-LAN de lui-même ; les outils
  externes détectés comme PsExec n'appartiennent à aucun pack.

La liste complète des limites se trouve dans
[SECURITY.md](SECURITY.md#politique-de-machine-des-packs-doutils).

### Ce qui n'existe pas aujourd'hui

- Choisir les packs dans l'installateur, ou des niveaux d'installation.
- Retirer du disque les outils d'un pack.
- Forcer un pack activé pour les utilisateurs.
- Des plugins qui s'exécutent dans Heimdall.

---

## Voir aussi

- [Guide utilisateur](USER-GUIDE.md#choisir-les-outils-qui-apparaissent) : la version courte des
  étapes utilisateur.
- [Référence des fonctionnalités](FEATURES.md#packs-doutils) : les packs et les recettes parmi les
  autres fonctionnalités.
- [Outils](TOOLS.md) : chaque outil avec son pack, et le format des recettes.
- [Sécurité](SECURITY.md#politique-de-machine-des-packs-doutils) : la politique de machine et ses
  limites en détail.
