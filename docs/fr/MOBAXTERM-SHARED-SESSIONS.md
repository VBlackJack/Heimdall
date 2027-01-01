<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Sources de sessions MobaXterm partagées

*Également disponible en anglais : [../MOBAXTERM-SHARED-SESSIONS.md](../MOBAXTERM-SHARED-SESSIONS.md).*

Pour les équipes qui gardent leurs sessions dans un fichier MobaXterm `.mxtsessions` sur un dossier partagé. Heimdall lit ce fichier et affiche ses sessions, en lecture seule, à côté des vôtres. La référence complète est dans [FEATURES.md](FEATURES.md#import-et-migration).

---

## 1. Ajouter une source partagée

1. Ouvrez **Paramètres > Général > Sources partagées** et cliquez sur **Ajouter**.
2. **Nom** : le nom que l'arborescence affiche pour cette source, par exemple `Equipe`.
3. **Fichier** : le chemin du fichier `.mxtsessions`. **Parcourir...** le sélectionne, ou saisissez un chemin avec des variables d'environnement pour qu'il fonctionne pour tout le monde, par exemple `%OneDriveCommercial%\Equipe\sessions.mxtsessions`.
4. Laissez **Activée** cochée, puis **Enregistrer**.

La colonne **État** indique ce que la dernière lecture a trouvé : le nombre de sessions, ou pourquoi le fichier n'a pas pu être lu. **Recharger** relit les sources enregistrées. La source apparaît dans l'arborescence des sessions comme une racine à part, après vos dossiers, avec ses dossiers MobaXterm dessous.

## 2. Vérifier la variable de connexion

Les fichiers MobaXterm écrivent souvent l'identifiant sous forme de variable, comme `[DAS]`. Heimdall la remplace par la valeur définie dans **Paramètres > Général > Fichier et import > Variables d'import MobaXterm**. `DAS` vaut par défaut `%USERNAME%`, votre identifiant Windows. Si votre identifiant sur les serveurs est différent, changez la valeur à cet endroit ; la colonne **Devient** montre le résultat. Une variable sans valeur apparaît dans le rapport d'import (section 7).

**Nom** est le mot entre crochets dans le fichier, **Valeur** est ce qui le remplace. Pour un fichier qui écrit `[DAS]` et un identifiant `jdoe` :

| Nom | Valeur | Devient |
|---|---|---|
| `DAS` | `jdoe` | `jdoe` |
| `DAS` | `%USERNAME%` | votre identifiant Windows |

Saisir l'identifiant dans **Nom** (`jdoe`, avec `%USERNAME%` comme valeur) définit une variable appelée `jdoe` qu'aucun fichier n'utilise, et laisse `[DAS]` sans valeur. La carte le signale alors : **Utilisées par les sources partagées mais non définies : DAS (Team)**, avec un bouton **Ajouter DAS** qui ajoute la ligne avec une valeur vide et y place le curseur. Rien n'est enregistré tant que vous n'enregistrez pas.

## 3. Ce qui est en lecture seule, et pourquoi

Les sessions partagées appartiennent au fichier, que d'autres personnes maintiennent. Dans Heimdall, elles ne peuvent être ni modifiées, ni renommées, ni dupliquées, ni déplacées, ni réordonnées, ni supprimées, ni mises en favori, et rien ne se glisse dans un dossier partagé ni hors de lui. Un cadenas sur la ligne nomme la source.

Pour changer une session partagée, changez-la là où l'équipe la tient : dans MobaXterm, ou dans le fichier lui-même. Heimdall prend la modification en compte tout seul (section 6).

La connexion, l'ouverture en vue scindée, la copie de l'hôte et l'indicateur d'état fonctionnent comme pour vos propres sessions.

## 4. Première connexion : la commande de connexion

Une session partagée peut porter une commande de connexion, comme `sudo su - <compte>`, que MobaXterm saisit après la connexion. La première fois, Heimdall affiche la commande et demande avant de la saisir. Votre réponse est conservée sur votre poste, pour cette session et ces commandes exactes.

La question revient quand la commande change dans le fichier. L'approbation couvre aussi la route de passerelle (directe, ou par quel bastion) et le port Telnet : changer l'un des deux repose la question. Les approbations données avant l'ajout de cette règle sont redemandées une fois. Les approbations sont personnelles : elles ne sont jamais exportées avec les paramètres, et **Valeurs par défaut** les efface.

## 5. Mots de passe et clés SSH restent personnels

Un fichier partagé ne fournit jamais de mot de passe ni de clé : Heimdall ne les y lit pas, même quand MobaXterm en a enregistré. Les clés viennent de votre agent SSH (Pageant ou l'agent OpenSSH de Windows).

Quand votre agent ne propose aucune clé, Heimdall demande le mot de passe du bastion, puis celui du serveur, avant de se connecter. La question comporte une case **Mémoriser ce mot de passe sur cet ordinateur**, et chacun choisit, comme dans MobaXterm :

- **Cochée** : le mot de passe est conservé une fois que le serveur l'a accepté, et les connexions suivantes l'utilisent sans rien demander.
- **Non cochée** : le mot de passe sert pour cette connexion seulement.

Un mot de passe mémorisé n'appartient qu'à vous. Il reste sur cet ordinateur, chiffré pour votre compte Windows, dans `shared-session-secrets.json` dans le dossier de données de Heimdall. Il n'est jamais écrit dans le fichier partagé, dans la copie hors ligne, dans `servers.json` ni dans les paramètres, un export des paramètres ou des profils ne l'emporte jamais, et **Valeurs par défaut** ne le supprime pas.

Un mot de passe mémorisé appartient à un bastion (son hôte, son port et son identifiant) ou à une session (la session, son hôte, son port et son identifiant). Si le fichier partagé envoie une session vers un autre hôte ou un autre identifiant, Heimdall redemande au lieu d'envoyer l'ancien mot de passe. Quand un serveur refuse un mot de passe mémorisé, Heimdall l'oublie et redemande la fois suivante.

- Si vous utilisez un fournisseur d'identifiants externe, son mot de passe passe en premier : un mot de passe mémorisé ne complète que ce qu'il laisse vide. Pour une session partagée, le fournisseur reçoit l'entrée nommée d'après l'**hôte** de la session, pas d'après son nom : rangez vos entrées de coffre sous le nom d'hôte (par exemple `srv-app-01.corp.example`).
- Quand **Windows Hello** est exigé pour se connecter, il est demandé avant qu'aucun mot de passe mémorisé ne soit utilisé.
- La réouverture des sessions au démarrage et **Tout connecter** utilisent les mots de passe mémorisés mais ne demandent jamais rien : une session qui n'en a pas le demande quand vous l'ouvrez seule.
- Une session SFTP partagée mémorise son mot de passe par utilisateur, comme une session SSH, avec la même case et les mêmes règles.
- Une session Telnet demande son identifiant et son mot de passe dans le terminal, que Heimdall ne mémorise pas.
- Une session VNC ne demande pas de mot de passe avant de se connecter : rien dans un fichier partagé ne dit si son serveur en veut un. Quand le serveur en demande un, la session attend sur "Ce serveur VNC demande un mot de passe" et propose **Saisir le mot de passe**. La question a la même case **Mémoriser ce mot de passe sur cet ordinateur**. La connexion reste ouverte pendant la saisie, et ce que vous avez tapé répond au serveur sur cette connexion : la fermer compterait comme un échec de connexion sur des serveurs comme TigerVNC, qui bloquent votre adresse après quelques-uns. Si le serveur a cessé d'attendre entre-temps, la session se reconnecte avec ce que vous avez tapé.
  - Un mot de passe coché est conservé une fois que le serveur VNC l'a accepté, pour cette session, son hôte et son port. Les connexions suivantes, **Reconnecter** compris, l'utilisent sans rien demander.
  - Quand le serveur refuse le mot de passe, Heimdall l'oublie et propose à nouveau **Saisir le mot de passe**. Un refus qui arrive avant l'envoi de tout mot de passe, par exemple un serveur qui bloque votre adresse après trop d'échecs, le conserve.
  - Une entrée du fournisseur d'identifiants externe sous le nom d'hôte de la session passe toujours en premier, comme plus haut.
  - Un serveur VNC qui demande aussi un nom d'utilisateur reste hors de portée : Heimdall n'a pas de nom d'utilisateur VNC.
- Une session RDP demande son mot de passe dans la fenêtre RDP (l'invite Sécurité Windows, qui propose aussi la carte à puce et Windows Hello Entreprise là où le serveur les autorise), et Heimdall ne le mémorise pas. Pour ne pas le retaper, rangez le mot de passe dans le fournisseur d'identifiants externe sous le nom d'hôte de la session, comme expliqué plus haut : Heimdall le saisit alors à votre place. Le mot de passe de son bastion est mémorisé comme les autres.

Dans les paramètres, chaque source qui a des mots de passe mémorisés affiche **Oublier les mots de passe enregistrés**. Supprimer une source oublie aussi ses mots de passe. Rien de ce que vous saisissez n'est jamais écrit dans une session partagée, qui reste en lecture seule.

## 6. Rechargement automatique et copie hors ligne

Heimdall surveille chaque fichier source. Quand il change, cette source seule est relue un instant plus tard, l'arborescence suit, et vos dossiers dépliés et votre sélection restent. La ligne d'état indique combien de sessions la source contient désormais. Un rechargement ne ferme jamais une session ouverte.

Si le nouveau fichier ne peut pas être lu, ou ne contient soudain plus aucune session, les sessions précédentes sont conservées et la source indique pourquoi.

Après chaque lecture réussie, Heimdall garde une copie du fichier dans son dossier de données. Si le fichier est absent au démarrage (par exemple tant que le dossier partagé n'est pas encore synchronisé), les sessions sont lues depuis cette copie et la source affiche **copie hors ligne du** suivi d'une date. Supprimer la source supprime sa copie.

## 7. Lire le rapport d'import

Chaque lecture vérifie aussi le fichier à la recherche d'erreurs courantes. Faites un clic droit sur la racine de la source et choisissez **Afficher le rapport d'import**, ou utilisez **Rapport** dans la carte des paramètres. Le rapport liste, par dossier et par session, deux sortes de constats :

- **Avertissements**, des erreurs probables qui valent d'être corrigées :
  - **Sessions ignorées** : les sessions non chargées, et pourquoi.
  - **Variables non résolues** : un `[NOM]` sans valeur (section 2). Un seul constat par variable, quel que soit le nombre de sessions qui l'utilisent, par exemple `[DAS] n'a pas de valeur dans les variables d'import MobaXterm : 79 sessions chargées avec le jeton tel qu'écrit.` Le résumé compte les variables, pas les sessions.
  - **Erreurs de copie probables** : une session qui joint l'hôte d'une autre session de son dossier, celle qui porte le nom de cet hôte. Par exemple `app01` qui joint `app02`, à côté de la session `app02` : la ligne de `app02` a très probablement été copiée sans que son hôte soit changé. Ce seul constat remplace le nom et hôte différents et les deux hôtes en double que la même erreur donnerait sinon.
  - **Nom et hôte différents** : une session nommée d'après une machine qui en joint une autre.
  - **Hôtes en double** : deux sessions d'un même dossier qui joignent le même hôte avec le même protocole. Une session SSH et une session RDP ou SFTP vers un même hôte sont deux façons de s'en servir, pas des doublons ; deux sessions SSH vers cet hôte en sont.
- **Informations**, inhabituelles mais souvent voulues :
  - **Passerelles inhabituelles** : une session qui ne passe pas par le bastion que prend la plupart de son dossier, comme une session acheminée exprès par un second bastion. Seules comptent les sessions dont le type peut nommer un rebond dans MobaXterm, c'est-à-dire SSH et RDP : une session Telnet, VNC ou SFTP est directe quoi que fasse son dossier. La passerelle s'affiche telle que le fichier l'écrit, variables non résolues, par exemple `[DAS]@bastion.example.invalid`, pour retrouver la ligne.

La racine de la source ne compte que les avertissements, par exemple `2 avertissements` ; un rapport qui ne contient que des informations n'affiche aucun nombre. L'en-tête du rapport donne les deux totaux, par exemple `2 avertissements, 7 infos`, et le résumé garde un nombre par vérification.

Le rapport ne fait qu'informer : chaque session qu'il liste reste chargée telle que le fichier la décrit. **Copier** et **Exporter en CSV** permettent de l'envoyer à qui maintient le fichier ; les deux portent la gravité de chaque constat, le CSV dans sa propre colonne. Un constat qui concerne plusieurs sessions, comme une variable non résolue, est suivi dans la copie d'une ligne par session, et donne une ligne CSV par session avec la même explication, pour qu'un tableur puisse les filtrer.

## 8. Limites connues

- Cinq types de session sont importés : SSH, RDP, SFTP, Telnet et VNC. Toute autre session d'un fichier MobaXterm apparaît comme ignorée dans le rapport d'import, avec sa raison (section 7) :
  - **FTP** : pas encore importé. FTP envoie le mot de passe en clair, et une session partagée ne doit pas envoyer ainsi un mot de passe du coffre ou mémorisé.
  - **WSL** : un système Linux de l'ordinateur qui exécute MobaXterm, donc rien à joindre.
  - **Serial, Mosh, RSH, Xdmcp, Browser, Shell, File et S3** : non importés.
  - **Une session Telnet ou VNC passant par un rebond SSH** : ignorée, car Heimdall ne fait pas passer ces protocoles par un rebond et une connexion directe contournerait le bastion.
  - **Une session SSH, Telnet, VNC ou SFTP passant par un proxy** : ignorée, car Heimdall n'utilise pas de proxy pour ces protocoles et une connexion directe contournerait le proxy.
  - **Une session RDP qui s'authentifie auprès de sa passerelle RD Gateway par carte à puce** : ignorée, car Heimdall ne gère que l'authentification par mot de passe auprès d'une passerelle (vous le saisissez) et une connexion directe contournerait la passerelle. De même pour une session dont les réglages de passerelle ne correspondent pas à ce qui a été mesuré.
- MobaXterm ne propose pas de proxy pour une session RDP : son autre route est une passerelle RD Gateway. Une session réglée sur "Always" dont l'authentification auprès de la passerelle passe par un mot de passe (identique au serveur final, demandée, ou avec un identifiant) garde sa passerelle : Heimdall se connecte à travers elle, et vous saisissez le mot de passe de la passerelle quand Windows le demande. L'identifiant de passerelle n'est pas repris. "Never" et "Detect" n'enregistrent aucun serveur de passerelle : ces sessions se connectent en direct, comme dans MobaXterm.
- Une session Telnet demande son identifiant dans le terminal : aucun utilisateur n'est importé pour elle.
- Les outils réseau (ping, scan de ports et les autres outils qui peuvent passer par une passerelle) passent uniquement par vos propres passerelles SSH des paramètres, pas par les bastions qu'une source partagée définit. Pour joindre depuis un outil les hôtes derrière un bastion partagé, définissez ce bastion comme l'une de vos passerelles.
- Le dossier de départ distant d'une session SFTP n'est pas repris : la session s'ouvre dans le dossier par défaut.
- Les sessions partagées sont en lecture seule dans Heimdall (section 3).
