<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Guide utilisateur

*Also available in English: [../USER-GUIDE.md](../USER-GUIDE.md).*

Ce guide s'adresse aux personnes qui utilisent Heimdall, pas à celles qui le développent. Il
répond aux questions de la première heure, et à celles qui surgissent quand quelque chose ne va
pas. Pour la liste complète des fonctionnalités, voir la [référence](FEATURES.md) ; pour les
sujets de développement, [DEVELOPMENT.md](DEVELOPMENT.md).

Heimdall vous connecte à des machines distantes : bureaux Windows en RDP, Linux et équipements
réseau en SSH, transferts de fichiers en SFTP et FTP, plus VNC, Telnet, Citrix, WinRM, des consoles
web et un shell local. Tout s'ouvre dans un onglet, au sein d'une seule fenêtre.

---

## Sommaire

1. [Installation](#installation)
2. [Votre première connexion](#votre-première-connexion)
3. [Où vivent vos mots de passe](#où-vivent-vos-mots-de-passe)
4. [Transférer des fichiers](#transférer-des-fichiers)
5. [Quand une connexion échoue](#quand-une-connexion-échoue)
6. [Partager ce qu'une session a affiché](#partager-ce-quune-session-a-affiché)
7. [Envoyer un journal quand vous avez besoin d'aide](#envoyer-un-journal-quand-vous-avez-besoin-daide)
8. [Mettre à jour](#mettre-à-jour)
9. [Choisir les outils qui apparaissent](#choisir-les-outils-qui-apparaissent)
10. [Les raccourcis qui valent la peine](#les-raccourcis-qui-valent-la-peine)

---

## Installation

Téléchargez la dernière version depuis la page [Releases](https://github.com/VBlackJack/Heimdall/releases). Il existe deux
éditions, et toutes deux contiennent déjà tout ce dont elles ont besoin côté .NET. Vous n'installez
rien au préalable.

| Édition | À prendre quand |
|---|---|
| **Standard** | Machine Windows 10 ou 11 ordinaire. Téléchargement plus léger. |
| **Self-Contained** | La machine n'a pas Microsoft Edge, ou pas d'accès à Internet du tout. Plus lourde, n'a besoin de rien. |

**Dans le doute, prenez Standard.** Elle s'appuie sur Microsoft Edge, présent sur la quasi-totalité
des machines Windows 10 et 11.

Chaque édition existe en **installeur** (crée des raccourcis, gère les mises à jour, se
désinstalle) ou en **zip** (décompressez-le n'importe où et lancez `Heimdall.exe`, rien n'est
installé).

> Si les terminaux, l'écran VNC ou l'éditeur de notes s'affichent vides avec un message parlant de
> WebView2, c'est que la machine n'a pas Edge. Installez Microsoft Edge et redémarrez Heimdall, ou
> réinstallez avec l'édition Self-Contained.

> Si votre antivirus signale Heimdall, ne restaurez pas le fichier depuis la quarantaine et
> n'ajoutez pas d'exclusion : voir [Antivirus - Heimdall est signalé comme une menace](TROUBLESHOOTING.md#antivirus-flags-heimdall).

---

## Votre première connexion

Le panneau de gauche est votre liste de sessions. Il commence vide.

1. Appuyez sur **Ctrl+N**, ou utilisez le bouton au-dessus de la liste, pour ajouter une session.
2. **Choisissez d'abord le protocole.** RDP pour un bureau Windows, SSH pour un shell Linux ou
   réseau, SFTP pour parcourir des fichiers, et ainsi de suite. Les champs de l'étape suivante
   s'adaptent.
3. Renseignez le nom que vous voulez voir dans la liste, l'adresse de la machine, et vos
   identifiants.
4. Enregistrez. La session apparaît dans le panneau de gauche.
5. Double-cliquez dessus pour vous connecter.

Quelques points utiles à ce stade :

- **Le nom d'utilisateur SSH n'est pas facultatif.** Heimdall ne peut pas ouvrir de session sans
  lui, et vous le dira plutôt que de tenter la connexion.
- **Le port est déjà correct la plupart du temps.** N'y touchez pas sauf indication contraire.
- **Les réglages avancés sont masqués par défaut**, derrière un interrupteur dans la boîte de
  dialogue. Vous n'en avez pas besoin pour une connexion ordinaire.

### La première connexion SSH

Il vous sera demandé de confirmer la *clé d'hôte* du serveur, une empreinte qui identifie la
machine. C'est normal lors d'une première connexion. Acceptez-la si vous vous connectez à une
machine que vous vous attendez à joindre ; Heimdall s'en souvient ensuite.

Si cette même demande réapparaît plus tard pour une machine déjà acceptée, **arrêtez-vous et
demandez conseil.** Cela peut signifier que la machine a été réinstallée, ou que quelque chose se
fait passer pour elle. Sur cette demande, le bouton mis en avant est **Rejeter** : appuyer sur
Entrée refuse la connexion. Accepter la nouvelle clé, ou ne lui faire confiance que jusqu'à la
fermeture de Heimdall (**Faire confiance jusqu'à la fermeture de Heimdall**), demande un clic
délibéré.

Une machine déjà approuvée peut aussi présenter une clé d'un type que Heimdall n'a pas encore
mémorisé pour elle (par exemple une clé RSA alors que seule sa clé Ed25519 est mémorisée). Ce
n'est pas une clé qui a changé : la demande s'intitule **Nouveau type de clé d'hôte SSH**, nomme
les types de clé déjà approuvés, et le bouton est **Ajouter cette clé**. L'ajout conserve les
clés que vous approuvez déjà. **Rejeter** est aussi le bouton mis en avant ici : vérifiez
l'empreinte auprès de l'administrateur du serveur avant d'ajouter la clé.

### Choisir la clé d'agent SSH qu'une session présente

Par défaut, une session présente au serveur toutes les clés de votre agent SSH (Pageant ou l'agent OpenSSH de Windows). Un serveur qui ferme la connexion après quelques échecs peut épuiser ses tentatives avant que la bonne clé soit essayée. Désignez la clé pour l'éviter.

1. Ouvrez la session dans la fenêtre de la session, sur la carte des identifiants SSH/SFTP.
2. Choisissez la clé dans la liste **Clé d'agent**. Le choix par défaut est **N'importe quelle clé (par défaut)**.
3. Enregistrez.

À quoi s'attendre :

- Seule cette clé est présentée au serveur. Un mot de passe enregistré, un fichier de clé et l'authentification interactive au clavier fonctionnent comme avant : le choix ne limite que les clés d'agent.
- Si la clé n'est chargée dans aucun agent que Heimdall est réglé pour utiliser, la connexion est refusée avant toute demande, avec un message qui nomme l'empreinte SHA256 de la clé. Heimdall ne se rabat pas sur les autres clés. Voir le [dépannage](TROUBLESHOOTING.md#ssh-agent-key-not-loaded).
- Le choix s'applique au terminal SSH, aux sessions SFTP et au panneau latéral SFTP d'une session. Le choix de la session ne s'applique pas aux sauts de passerelle ni aux tunnels : chaque passerelle a son propre choix **Clé d'agent SSH**, et une passerelle qui n'en désigne aucune présente toutes les clés de l'agent.
- Le choix reste sur cette machine. Il n'est pas écrit dans les fichiers de sessions partagés, un import ne le reprend jamais d'un fichier (un import JSON qui remplace un profil de même destination garde le choix fait ici), et l'export des réglages l'omet. Une version plus ancienne de Heimdall l'ignore et présente toutes les clés.
- Avec le transfert d'agent activé, l'hôte distant peut quand même utiliser toutes les clés de l'agent. La fenêtre vous en avertit.
- Quand "Confirmer avant chaque signature de l'agent SSH" est activé et que vous refusez la clé choisie, la tentative se termine comme une signature refusée, sauf si une méthode de connexion que le serveur accepte encore n'a pas été essayée ; le fichier de clé et le mot de passe sont essayés avant la clé de l'agent. La clé choisie n'est pas redemandée, et aucun nouvel essai ne la signe sans demander.
- Quand "Confirmer avant chaque signature de l'agent SSH" est activé, il ne s'applique qu'au client SSH intégré. Un profil qui utilise Plink, PuTTY externe, OpenSSH de Windows (`ssh.exe`) ou le transfert d'agent est signé par l'agent sans cette confirmation : la fenêtre vous en avertit, et la barre d'état le répète une fois connecté.
- Durée de vie d'une clé dans l'agent SSH : avec "Sans limite de durée", l'agent OpenSSH de Windows garde la clé jusqu'à son retrait, même après un redémarrage, et Pageant la garde jusqu'à sa fermeture. Une limite de durée n'est respectée que par un agent qui la gère ; si l'agent la refuse, Heimdall le dit et n'ajoute pas la clé sans la limite.
- Une session qui passe par Plink (transfert d'agent avec Pageant, ou nouvel essai après un échec du client intégré) exige que la clé soit dans Pageant, d'un type auquel Plink peut être limité (pas une clé matérielle "sk"), et qu'aucun fichier de clé ne soit configuré sur la session. Voir le [dépannage](TROUBLESHOOTING.md#ssh-agent-key-plink-refused).
- Le mode PuTTY externe ne peut pas être limité à une clé : une session qui en désigne une y est refusée.

### Se connecter par Plink avec Kerberos ou une clé Pageant

Quand une session a un nom d'utilisateur, aucun mot de passe enregistré et aucun fichier de clé, et que la connexion passe par Plink (après un échec d'authentification du client intégré, ou avec le transfert d'agent et Pageant), Heimdall demande "Mot de passe SSH requis". Laissez-le vide pour vous connecter avec Kerberos (votre session Windows) ou une clé chargée dans Pageant. Heimdall lance alors Plink sans fichier de mot de passe et en mode batch : aucun fichier de mot de passe n'est écrit et aucun mot de passe n'est envoyé. Si le serveur n'accepte ni l'un ni l'autre, le terminal le dit ; reconnectez-vous et saisissez votre mot de passe, ou enregistrez-le dans la session. Annuler annule toujours. Plink tourne toujours en mode batch : sur ce chemin, un serveur qui demande un second facteur, une phrase secrète de clé ou un nouveau mot de passe n'est pas pris en charge, la connexion s'arrête aussitôt avec un message, et le panneau latéral SFTP ne peut pas s'authentifier ainsi (il utilise le même client intégré et ne peut rien demander). Quand le nouvel essai par Plink démarre, le panneau SFTP que "Ouvrir le panneau SFTP automatiquement lors d'une connexion SSH" aurait ouvert n'est pas ouvert et le terminal utilise toute la largeur de l'onglet quand l'onglet est affiché ; la barre d'état vous le dit une fois connecté. Une session SFTP peut toujours être ouverte à la main, dans son propre onglet ou à côté du terminal ; avec Kerberos, elle ne peut pas non plus s'authentifier. Une session qui passe par Plink uniquement pour le transfert d'agent avec Pageant garde son panneau SFTP. Voir le [dépannage](TROUBLESHOOTING.md#ssh-plink-kerberos-pageant).

Quand Plink ne peut pas être identifié comme le build fourni et qu'un mot de passe (enregistré ou saisi) passe par son fichier de mot de passe temporaire, la barre d'état le dit une fois connecté : le fichier reste jusqu'à la fin de la session.

### Redirections à chaud, glisser-déposer SFTP, OSC 133 et enregistrement `.cast`

- **Redirections de ports à chaud (`-L` / `-D` / `-R`) et reconnexion automatique opt-in** : cliquez sur le bouton **+** de redirection dans la barre d'outils d'un terminal SSH connecté pour ouvrir une redirection locale, SOCKS5 ou distante sans vous reconnecter. Les redirections actives apparaissent dans le panneau **Tunnels** avec leur état et leur compteur de connexions, peuvent être fermées individuellement et enregistrées par clic droit (**Enregistrer en préréglage / profil**) sur le profil SSH local ou les préréglages de tunnels (redirections `-R` comprises). Les tunnels manuels et préréglages prennent en charge la reconnexion automatique opt-in à backoff borné (`Paramètres > SSH & SFTP`, 1 à 20 tentatives), avec interruption fail-closed sur échec de clé d'hôte, authentification, révocation ou annulation. Cela couvre les tunnels `-L`, `-D` et `-R`. Une reconnexion en arrière-plan ne pose jamais de question sur une clé d'hôte : si la clé n'est pas déjà approuvée, elle s'arrête et vous rouvrez le tunnel pour l'examiner. Elle n'ouvre pas non plus de question d'authentification (code à usage unique) ni de confirmation de signature de l'agent SSH : quand la passerelle en a besoin, le tunnel s'arrête et est marqué interrompu (croix rouge, info-bulle **Interrompu**), la barre d'état en donne la raison, et le bouton **Reconnecter le tunnel** de sa ligne fait une tentative où ces invites peuvent s'ouvrir.
- **Glisser-déposer de fichiers vers le terminal** : déposez un ou plusieurs fichiers locaux directement sur un terminal SSH connecté. Heimdall demande confirmation, cible le répertoire courant du terminal (signalé par le shell via OSC 7, ou le panneau SFTP compagnon, sinon `~` ; la confirmation affiche le dossier en écrivant en clair tout caractère caché), demande confirmation avant d'écraser un fichier distant existant et actualise le panneau SFTP compagnon. L'envoi continue pendant que vous consultez d'autres onglets ; il n'est annulé que si la session du terminal se termine, et la barre d'état indique alors combien de fichiers ont été envoyés.
- **Gestionnaire `authorized_keys` distant et de parc, et rotation guidée de clé SSH** : faites un clic droit sur un profil SSH dans l'arbre et choisissez **Gérer authorized_keys...** pour lister, ajouter (avec options OpenSSH facultatives) ou retirer en toute sécurité les clés distantes (avec protection anti-symlink et anti-verrouillage de dernière clé), utilisez le gestionnaire de parc `authorized_keys` pour rechercher une clé sur tous vos profils SSH enregistrés, révoquer sélectivement des entrées multi-hôtes et exporter en CSV/Markdown, ou choisissez **Faire tourner la clé SSH...** sur un profil local pour générer une nouvelle paire de clés vers un nouveau chemin, la déployer, vérifier la connexion en isolation avec la nouvelle clé seule, demander que faire des autres profils et passerelles qui utilisent la même clé sur le même serveur et le même compte (les mettre à jour aussi, ou garder l'ancienne clé sur le serveur), enregistrer les profils puis retirer optionnellement l'ancienne clé de `~/.ssh/authorized_keys`. Les limites posées sur l'ancienne clé côté serveur (`from=`, `restrict`, `no-pty`, une date d'expiration et d'autres) sont recopiées sur la nouvelle clé, qui expire alors à la même date. Si elles ne peuvent pas être recopiées sans risque, par exemple avec une commande forcée (`command=`), la rotation s'arrête, dit pourquoi, et rien n'est modifié sur le serveur : changez alors la clé à la main. Sans le fichier `.pub` à côté de l'ancienne clé, aucune limite n'est cherchée, et la fenêtre le dit. Si le dossier de la session utilise aussi l'ancienne clé, la case qui la retire du serveur est décochée au départ, car d'autres sessions peuvent en avoir besoin. Si l'ancienne clé est encore dans `~/.ssh/authorized_keys2`, le résultat le dit : la rotation ne modifie jamais ce fichier, retirez-y donc la clé avec **Gérer authorized_keys...**. Les outils de clé utilisent l'utilisateur, la clé et le port hérités du dossier. Une clé du dossier qui ne peut pas être chargée (fichier absent, clé verrouillée ou endommagée) est ignorée quand un mot de passe, une clé d'agent ou une réponse saisie permet de se connecter ; une clé désignée par le profil est toujours signalée. Le gestionnaire `authorized_keys` liste les fichiers que le serveur lit réellement (affichés au-dessus de la liste et dans une colonne **Fichier** ; le gestionnaire de parc affiche la même colonne et les fichiers inspectés par hôte dans ses exports). Si la configuration effective ne peut pas être lue, `~/.ssh/authorized_keys` et `~/.ssh/authorized_keys2` sont inspectés et les lignes du second fichier sont signalées comme pouvant être ignorées par le serveur ; dans ce repli, la dernière clé de `~/.ssh/authorized_keys2` n'est pas traitée comme la dernière clé tant que `~/.ssh/authorized_keys` en contient une (l'inverse n'est pas vrai) ; un serveur configuré avec `AuthorizedKeysFile none` n'a aucune liste à gérer. Ajouter une clé déjà présente avec d'autres options demande s'il faut remplacer la ligne existante par la ligne restreinte. Si une ligne ne peut pas être retirée parce qu'elle contient un octet qui n'est pas de l'UTF-8 valide, le gestionnaire propose, après une confirmation qui indique le nombre de lignes, de retirer toutes les lignes qui portent la clé. Dans le gestionnaire de parc, annuler l'avertissement de dernière clé annule toute la révocation. Les clés fournies par `AuthorizedKeysCommand` ne sont pas inspectées. Un `sshd -T` sans privilège échoue en général (les clés d'hôte et, sous RHEL, la configuration de sshd ne sont lisibles que par root) : pour une connexion non root, le repli sur les fichiers par défaut est donc le cas courant, et les boîtes de dialogue le signalent.
- **Marqueurs de prompt et alertes OSC 133** : lorsque votre shell émet les séquences FinalTerm OSC 133, Heimdall trace une barre à gauche de chaque invite (verte quand la commande a réussi, rouge et plus large quand elle a échoué), permet de naviguer entre commandes avec **Ctrl+Maj+Haut** / **Ctrl+Maj+Bas**, propose **Copier la sortie de la dernière commande (secrets masqués)** dans le menu contextuel Maj+clic droit et affiche la durée (avec cloche d'onglet en arrière-plan) dès qu'une commande dure 10 secondes ou plus. La copie ne contient que la sortie de la dernière commande terminée, sans l'invite suivante ; elle est vide quand cette sortie a quitté l'historique. Rien ne s'affiche quand votre shell n'émet pas ces séquences.
- **Enregistrement et lecture enrichie asciinema `.cast` v2** : cliquez sur le bouton d'enregistrement dans la barre d'outils SSH pour capturer la sortie et les redimensionnements au format asciinema v2 (les secrets sont masqués par défaut, horodatages préservés ; seule la réponse explicite "Exporter sans masquage" les conserve, et Annuler ou Échap abandonne l'enregistrement sans l'exporter). Quand une session se déconnecte ou que son onglet se ferme pendant l'enregistrement, l'enregistrement arrêté n'est pas perdu : Heimdall conserve le plus récent en mémoire, sans dialogue, jusqu'à ce que vous choisissiez "Exporter le dernier enregistrement" (menu de débordement de la barre latérale ou palette de commandes), qui pose la même question de masquage ; annuler cette question conserve l'enregistrement. Un enregistrement que vous arrêtez vous-même est conservé de la même façon quand son export échoue ou que le masquage est refusé. Un enregistrement conservé est abandonné une fois exporté, quand un autre enregistrement le remplace ou quand Heimdall se ferme. Cliquez sur le bouton de lecture à côté pour relire tout fichier `.cast` v2 directement dans Heimdall (chargement asynchrone, lecture/pause, vitesse `0.5x`-`4x`, limitation des pauses `<= 2s`, curseur temporel réactif, chapitres de commandes OSC 133, recherche sans ANSI et export de transcription masquée fail-closed). Dans le lecteur, le clic droit ou Ctrl+C copie une sélection visible.
- **Proxy sortant SSH, `RemoteCommand`, `SetEnv`, `ForwardX11` et alertes de certificat** : configurez un proxy HTTP CONNECT / SOCKS4 / SOCKS5 fail-closed sur tout profil SSH ou passerelle (supprimant les requêtes DNS `SSHFP` côté client lorsqu'un proxy est actif), définissez au besoin une commande de démarrage (ex. `tmux new -As ops`) et des variables `CLE=VALEUR` dans la fenêtre du profil SSH ou importez les directives OpenSSH `RemoteCommand`/`SetEnv` (confirmation explicite requise sur profils importés ; `ForwardX11` est lu mais désactivé à l'import). Une redirection distante (`-R`) d'un profil venu d'un fichier demande elle aussi d'abord dans tous les modes SSH : **Ouvrir la redirection distante ?**, en nommant le port du serveur et le port local qu'il atteint, ou, quand le profil porte aussi des commandes à approuver, une ligne de cette même confirmation. Refuser connecte sans la redirection et le signale dans la barre d'état, et une session partagée le demande à chaque connexion. Une reconnexion automatique ne pose jamais la question : elle s'arrête, et la barre d'état invite à utiliser Reconnecter. Vous recevez aussi un avertissement non bloquant à la connexion si un certificat utilisateur OpenSSH sur un profil ou une passerelle est expiré, pas encore valide ou expire sous 30 jours.
- **Les macros ignorent les mots de passe, et les variables d'environnement de démarrage restent hors de l'historique du shell** : pendant l'enregistrement d'une macro, ce que vous tapez à une invite de mot de passe (`sudo`, `ssh`, phrase secrète d'une clé) est écarté, et le fichier de macro n'est lisible que par votre compte Windows. Une invite sans écho qui n'a pas de mot d'invite, comme un code PIN, n'est pas détectée. Dans le client SSH intégré, les variables `CLE=VALEUR` de démarrage d'un profil sont envoyées sur une ligne qui commence par une espace, que bash (avec `ignorespace`) et zsh (avec `HIST_IGNORE_SPACE`) gardent hors de leur historique ; le canal d'environnement SSH n'est pas encore utilisé, et la ligne reste visible dans le terminal, dans une transcription et dans un enregistrement `.cast` en cours.
- **Mode natif Windows OpenSSH (`ssh.exe`, opt-in)** : basculez un profil SSH ou le mode par défaut dans **Paramètres > SSH & SFTP** sur `OpenSsh` pour exécuter `ssh.exe` sous ConPTY après que Heimdall a lui-même vérifié la clé d'hôte du serveur (clés révoquées refusées, épingle stockée comparée, autorités de certification approuvées respectées, sinon boîte de dialogue de clé d'hôte de Heimdall). `ssh.exe` ne pose jamais de question sur les clés d'hôte dans le terminal : il n'accepte que la clé décidée par Heimdall, via un fichier `known_hosts` temporaire réservé au propriétaire, supprimé à la fin de la session. Votre `~/.ssh/known_hosts` n'est pas utilisé. Dans ce mode, la commande de démarrage remplace le shell de connexion : la session se ferme quand elle se termine ; ajoutez `; exec $SHELL -l` à la fin pour garder la session ouverte.
- **Audit serveur SSH et conformité du parc** : utilisez l'outil **Audit serveur SSH** (pack `Audit`) pour sonder un serveur (avec copie en un clic du drop-in `sshd_config.d`) ou cliquez sur **Auditer le parc SSH** pour analyser en lot tous vos profils SSH enregistrés sans authentification et suivre la dérive par rapport à l'audit précédent (ANSSI/SecNumCloud, Strict-KEX Terrapin, post-quantique, export HTML/CSV), ou cliquez sur **Analyser le parc** dans **Auditeur de clé SSH** pour auditer hors-ligne vos profils, passerelles, certificats, clés PPK/FIDO2 et clés d'hôte locaux. Deux serveurs qui ont la même adresse derrière des passerelles différentes sont comparés séparément. Dans **Auditeur de clé SSH**, la note **Non évaluée** signifie que la robustesse de la clé n'a pas pu être lue, le plus souvent parce que la clé privée est chiffrée (PEM ou PKCS#8). Ce n'est ni un bon ni un mauvais résultat : chargez la clé publique pour obtenir une note.

### Consoles web

Choisissez **Web** en ajoutant une session, pour un iLO, un iDRAC, un commutateur ou la page
d'administration d'un NAS. Saisissez seulement le nom ou l'adresse dans le champ hôte : cochez
**Utiliser HTTP simple** si la console n'a pas de HTTPS, et mettez une page comme `/login.html`
dans **Chemin**. La ligne sous le chemin montre l'adresse qui sera ouverte.

- La première fois qu'une console présente un certificat que Windows ne reconnaît pas, ce qui
  est habituel pour un certificat auto-signé, Heimdall affiche son empreinte. **Approuver le
  certificat** le mémorise, **Approuver pour cette session** seulement jusqu'à la fermeture
  de Heimdall. Si le certificat change ensuite, la question revient avec un avertissement. Pour
  revenir sur un certificat approuvé durablement, ouvrez **Paramètres > Sécurité > Certificats web**, retrouvez-le
  sous **Certificats de consoles web approuvés** et oubliez-le.
- Un nom d'utilisateur et un mot de passe dans le profil répondent à la fenêtre de connexion du
  navigateur lui-même (Basic ou NTLM). Un formulaire de connexion dans la page n'est pas rempli.
  Avec le fournisseur d'identifiants activé, indiquez seulement le nom d'utilisateur : le mot de
  passe vient de votre coffre.
- Avec la vérification d'accessibilité activée, la pastille d'une console web demande sa page au
  lieu de seulement ouvrir son port : une console qui répond par une erreur serveur (5xx) apparaît
  injoignable, avec le code dans l'infobulle. Une console dont le système refuse la connexion sécurisée,
  souvent une ancienne, reste joignable, avec la raison dans l'infobulle ; une console qui coupe la
  connexion apparaît injoignable.
- Une console s'ouvre au zoom où vous l'avez laissée (Ctrl et la molette, ou Ctrl et + ou -),
  gardé par profil. Revenue à 100 %, rien n'est gardé.
- Si une console s'affiche mal dans son onglet, le bouton en haut à droite de l'onglet ouvre la
  même page à l'extérieur ; le panneau affiché quand une console ne se charge pas le propose aussi.
- Pour une console trop ancienne pour les navigateurs actuels, ouvrez l'onglet **Options** et
  cochez **Ouvrir avec un programme externe**. Indiquez le programme, par exemple un ancien
  navigateur portable, ou laissez vide pour votre navigateur par défaut. `{Url}`, `{Host}` et
  `{Port}` sont remplacés dans les arguments.
- Les onglets web partagent un même profil de navigateur : une console où vous êtes connecté le
  reste dans l'onglet suivant et après un redémarrage.
- Une console joignable seulement par un bastion : choisissez la passerelle SSH dans l'onglet
  **Réseau**, comme pour RDP. Saisissez le nom ou l'adresse de la console elle-même ; il est résolu
  du côté de la passerelle. Les consoles derrière une passerelle ont leur propre profil de
  navigateur, vous vous y connectez donc à part.

### Connexion rapide

**Ctrl+K** ouvre un champ de recherche où vous pouvez taper le nom d'une session existante, ou
directement une adresse comme `admin@192.168.1.10`. C'est le moyen le plus rapide d'atteindre ce
que vous utilisez souvent.

---

### Retrouver et organiser les sessions dans l'arbre

- Tapez dans le champ de filtre au-dessus de l'arbre pour chercher. Chaque mot tapé doit figurer quelque part dans le nom, l'adresse, le dossier, le nom d'utilisateur, le protocole, l'environnement, les étiquettes ou le projet d'une session, dans n'importe quel ordre, et les accents sont ignorés : `web prod` trouve web01 rangée dans le dossier Prod.
- Dans le champ de filtre, **Echap** efface la recherche, **Bas** passe à la première session de la liste, et **Entrée** ouvre la session quand une seule correspond. Avec deux résultats ou plus, Entrée ne fait rien.
- Dans l'arbre lui-même, tapez les premières lettres d'un nom pour aller à la prochaine session ou au prochain dossier qui commence par elles. Retaper la même lettre passe d'une ligne à l'autre parmi celles qui commencent par elle, et une pause d'une seconde lance une nouvelle recherche. Le dossier atteint reste marqué quand le focus passe à un menu ou au champ de filtre.
- Sur une ligne de l'arbre, **Echap** ramène d'abord une sélection multiple à une seule session, puis, au deuxième appui, efface la recherche. Les autres filtres restent.
- Les filtres actifs apparaissent sous la recherche. Retirez-en un avec sa croix, ou utilisez **Réinitialiser les filtres** pour effacer la recherche et tous les filtres. Les préférences d'affichage sont conservées. Tant qu'un filtre est actif, le compteur d'un dossier se lit visibles/total, par exemple `2/40`.
- Les résultats de recherche affichent le chemin du dossier et l'adresse de l'hôte. Survolez cette ligne pour lire les valeurs complètes. Sans résultat, utilisez **Effacer la recherche**.
- Une sélection masquée par une recherche ou par un dossier fermé revient dès que ses lignes sont de nouveau visibles, sauf si vous avez sélectionné autre chose entre-temps.
- Faites un clic droit sur une session, ou sur plusieurs, et choisissez **Ajouter aux favoris** pour les marquer. Un favori porte une petite étoile, et le menu de filtre peut ne garder que les favoris.
- La pastille devant une session indique son état. Une pastille pleine concerne la connexion : ouverte, en cours d'ouverture ou en échec. Un anneau des mêmes couleurs donne le résultat du contrôle en arrière-plan, qui vérifie si l'hôte répond. Ce contrôle est désactivé par défaut, l'anneau reste donc gris : activez-le dans `Paramètres > Avancé > Diagnostics`, où il reste ensuite activé, ou choisissez **Tester l'accessibilité** dans le menu du clic droit pour contrôler une session. Une installation où il était actif avant ce changement de valeur par défaut le voit coupé une fois. Un administrateur peut écrire `"sessionHealthProbesEnabled": true` dans `config/settings.default.json` pour les nouveaux utilisateurs ; l'ancienne clé `sessionHealthMonitorEnabled` n'a aucun effet. Survolez une ligne pour lire son nom complet, son protocole et son état. Quand ce contrôle est actif, une session atteinte par une passerelle SSH ou une passerelle RD n'est pas contrôlée, et le texte de survol le dit. **Tester l'accessibilité** se connecte directement depuis cet ordinateur, sans passer par une passerelle, et affiche le résultat dans la barre d'état.
- Sélectionnez plusieurs sessions pour afficher le compteur de sélection avec **Connecter la sélection**, **Déplacer** et **Autres actions** sous l'arbre. Elles utilisent les mêmes contrôles que le menu contextuel.
- **Déplacer vers le dossier** suit l'arborescence des dossiers : un dossier qui a des sous-dossiers ouvre un sous-menu, dont la première entrée, **Dans** suivi du nom du dossier, déplace dans ce dossier lui-même.
- Pendant un glisser-déposer, une indication précise la destination et le nombre de sessions, ou le dossier déplacé. Maintenez le pointeur sur un dossier fermé pour l'ouvrir ; approchez du haut ou du bas de l'arbre pour faire défiler. Pour sortir une session ou un dossier de son dossier, déposez-le sur **Déposer ici pour le sortir de son dossier**, qui apparaît sous l'arbre pendant le glisser.
- Après un déplacement, un renommage dans l'arbre ou un réordonnancement de sessions, la barre sous l'arbre nomme la modification et propose **Annuler** pendant 30 secondes. Une seule étape est conservée pendant la session courante de l'application. L'annulation ne couvre pas la suppression et refuse une modification ultérieure incompatible. Supprimer une session ou un dossier retire la proposition. Pour les dossiers, un changement ultérieur d'organisation ou de valeurs par défaut empêche l'annulation.
- La touche **Suppr** agit sur les sessions, jamais sur un dossier : pour supprimer un dossier, utilisez **Supprimer le dossier** dans son menu.
- Une suppression demande toujours confirmation, et **Entrée** l'annule : choisissez **Supprimer**, ou **Retirer** pour un outil, pour continuer.
- **Afficher le panneau de propriétés**, dans le menu de filtre, dans `Paramètres > Général > Apparence > Arborescence des sessions`, ou avec **Ctrl+Maj+B**, place sous l'arbre les propriétés de la session sélectionnée : protocole, adresse avec son port, authentification, utilisateur, clé SSH, passerelle, dossier, environnement, étiquettes, latence de la dernière vérification d'accessibilité réussie (présente seulement quand le contrôle en arrière-plan est actif), et date de la dernière ouverture. Il suit la sélection même quand un onglet de session recouvre le volet de détails, et sa liste de champs est en lecture seule. Pour une session locale, **Modifier ici** (à côté de Modifier, qui ouvre toujours la boîte de dialogue complète) transforme le nom, l'adresse, le port, l'utilisateur et le dossier en champs de saisie au-dessus de la liste, avec Enregistrer et Annuler : Enregistrer est disponible dès que quelque chose a changé et que tout est valide, les erreurs s'affichent sous leur champ, Entrée enregistre et Echap annule, et seuls les champs modifiés sont écrits, donc rien d'autre dans la session n'est perdu. Choisir une autre session ou masquer le panneau avec des modifications valides non enregistrées demande s'il faut les enregistrer pour la session modifiée. Un changement d'adresse, de port ou d'utilisateur d'une session connectée s'applique à la prochaine connexion. Les sessions partagées, les outils, les dossiers et les multi-sélections n'ont pas Modifier ici. Sur un dossier, ou avec plusieurs sessions sélectionnées, il montre un résumé à la place : combien de sessions, combien sont connectées, et combien utilisent chaque protocole. Les sous-dossiers d'un dossier sont comptés, et une recherche ne compte que ce qu'elle affiche. Choisir une session ramène le panneau sur elle. Faites glisser la barre au-dessus pour le redimensionner ; la hauteur et le choix sont mémorisés. Cliquez sur une valeur, ou atteignez-la avec Tab et appuyez sur Entrée, pour la copier : toutes les valeurs sauf le protocole, l'état et la marque de favori. La ligne de clé SSH n'apparaît que pour les sessions SSH et SFTP. La date de dernière ouverture vient de l'historique des connexions, qui garde environ les 2 derniers Mo d'ouvertures et de fermetures. La ligne d'authentification dit comment la session se connectera : clé SSH, mot de passe enregistré, agent SSH quand le profil n'enregistre ni l'un ni l'autre, ou fournisseur d'identifiants quand il est activé et que le profil n'enregistre pas de mot de passe.
- **Arborescence des sessions compacte**, dans `Paramètres > Général > Apparence > Arborescence des sessions`, resserre les lignes de l'arbre à 24 px chacune, pour afficher davantage de sessions à l'écran. Elle s'applique immédiatement, est mémorisée, et est désactivée par défaut.
- **Un clic sur une session ouverte affiche son onglet**, dans `Paramètres > Général > Apparence > Arborescence des sessions`, fait qu'un simple clic sur une session dont un onglet est déjà ouvert amène cet onglet au premier plan. Il agit quand le bouton est relâché, pas pendant qu'il est maintenu, et seulement pour un clic simple : pas avec Ctrl, Maj ou Alt enfoncée, pas après un glisser, et pas sur un dossier ou un outil. Un onglet qui contient la session dans un volet scindé compte, de même qu'une fenêtre détachée, qui est remontée au-dessus des autres fenêtres sans retirer le clavier à l'arbre (une fenêtre réduite est restaurée sans être activée). Les flèches ne changent jamais d'onglet. Le double-clic et Entrée ouvrent toujours un nouvel onglet, l'onglet existant s'affichant brièvement d'abord. Il s'applique immédiatement, est mémorisé, et est désactivé par défaut.

### Quand les onglets ne tiennent plus

- La barre défile d'elle-même jusqu'à l'onglet choisi, et la molette la fait défiler sur le côté.
- Un bouton **Tous les onglets ouverts** apparaît au bout de la barre. Il liste tous les onglets
  ouverts, y compris ceux sortis de la vue et ceux d'un dossier replié, l'onglet ouvert en gras ;
  choisissez-en un pour y passer.
- Pour envoyer un onglet en dernier, glissez-le sur la partie vide de la barre, après le dernier
  onglet. Le déposer sur la zone de session en dessous scinde cette session.

### Fermer et rouvrir des onglets

- Un clic du milieu sur un onglet le ferme ; une session connectée demande d'abord, comme avec
  son bouton de fermeture.
- **Rouvrir l'onglet fermé**, dans le menu de n'importe quel onglet, reconnecte la dernière session
  fermée. Jusqu'à dix sont retenues tant que Heimdall tourne ; les onglets d'outils et les connexions
  rapides ne le sont pas.
- Quand les onglets sont rangés par dossier, le menu d'un onglet propose aussi **Fermer les onglets
  du dossier**.

### Ranger vos onglets par dossier

Faites un clic droit sur un onglet de session et cochez **Grouper les onglets par dossier**. Les
onglets de chaque dossier se rangent alors côte à côte dans la barre d'onglets, derrière une
pastille au nom et à la couleur du dossier, avec un trait de couleur sous chacun d'eux. Le choix
est conservé.

- Cliquez sur une pastille pour replier les onglets de ce dossier jusqu'à la pastille seule, et
  cliquez de nouveau pour les déplier. Le menu de l'onglet propose aussi **Replier les onglets du
  dossier** et **Déplier les onglets du dossier**.
- **Replier les autres dossiers**, dans le menu d'un onglet, replie d'un coup tous les autres
  dossiers et garde celui-ci ouvert : un seul geste pour passer d'un ensemble de machines à un
  autre. Les onglets hors de tout dossier restent visibles.
- Replier le dossier qui contient l'onglet ouvert passe à l'onglet le plus proche hors de ce
  dossier. Quand tous les onglets appartiennent à ce dossier, ils restent dépliés.
- Ouvrir une session, ou passer à un onglet, d'un dossier replié déplie ses onglets.
- Les onglets suivent le dossier : déplacez la session dans un autre dossier, ou renommez ou
  recolorez le dossier, et l'onglet suit. Un espace de travail restauré au démarrage revient rangé
  de la même façon.
- Les onglets épinglés restent en tête de la barre, hors des onglets de tout dossier. Les onglets
  d'outils qui n'appartiennent à aucun dossier sont réunis derrière une seule pastille nommée
  **Outils**. Les connexions rapides et les sessions rangées hors de tout dossier ne
  sont jamais rangées ainsi.

Deux dossiers peuvent porter le même nom, par exemple un dossier `VDM` dans deux projets, et leurs
pastilles se lisent alors de la même façon. Deux réglages permettent de les distinguer :

- Faites un clic droit sur un dossier de l'arborescence des sessions et choisissez **Nom dans les
  onglets...** (proposé tant que les onglets sont groupés par dossier, et pas sur les dossiers
  partagés) pour lui donner un nom propre dans la barre d'onglets. Laissez le nom vide pour revenir
  au nom du dossier. Ce nom n'est qu'une étiquette : il ne renomme pas le dossier, les dossiers qu'il
  contient ne l'héritent pas, et deux dossiers peuvent recevoir le même nom en gardant leurs onglets
  séparés.
- Dans le menu d'un onglet, **Nom affiché pour un dossier** choisit ce que montre un dossier qui n'a
  pas un tel nom : **Nom du dossier** (par défaut), **Parents si doublon** (les dossiers parents sont
  ajoutés devant, seulement pour les dossiers dont les noms se liraient sinon de la même façon,
  comme dans `Acme / VDM`) ou **Chemin complet**. Un nom que vous avez donné à un dossier l'emporte
  toujours et s'affiche sans parents. Le choix est conservé. Pour un dossier qui a reçu un nom propre, un lecteur
  d'écran et l'info-bulle de sa pastille lisent le chemin du dossier après ce nom, par exemple
  `Bureau distant (Acme/VDM)` ; tous les autres dossiers lisent leur chemin seul, comme avant, et le
  chemin d'un dossier partagé est marqué comme partagé.

Pour garder la barre courte, cochez **Afficher les dossiers sur leur propre ligne**, juste en
dessous (disponible tant que les onglets sont groupés par dossier). Les dossiers se placent alors
sur une ligne à part au-dessus de la barre, un bouton par dossier avec sa couleur, son nom et son
nombre d'onglets, et la barre n'affiche que les onglets du dossier dans lequel vous travaillez.
Cliquez sur un dossier pour revenir à l'onglet que vous y avez utilisé en dernier : la barre passe
aux onglets de ce dossier. Les onglets épinglés et ceux hors de tout dossier restent visibles.
Ctrl+Tab ne parcourt que les onglets visibles, et les commandes de repli propres aux dossiers ne
sont plus proposées. Après un redémarrage, c'est le dossier du dernier onglet restauré qui est
affiché. Un dossier masqué qui contient une session en échec affiche sur son bouton la marque
rouge d'avertissement de la barre d'onglets, et celui qui contient une connexion perdue affiche
son anneau gris, pour le repérer sans ouvrir le dossier.

## Où vivent vos mots de passe

Les mots de passe enregistrés dans une session sont chiffrés sur votre propre machine, liés à votre
compte Windows. Un autre utilisateur Windows du même ordinateur ne peut pas les lire. Ils se
trouvent sous :

```
%LOCALAPPDATA%\Heimdall
```

Vous pouvez coller ce chemin dans la barre d'adresse de l'Explorateur de fichiers.

### Le mot de passe maître, et un avertissement

Les réglages proposent un **mot de passe maître** qui chiffre vos identifiants stockés derrière un
mot de passe saisi au démarrage. Il apporte une vraie protection, et une conséquence qu'il faut
lire avant de l'activer :

> **Le mot de passe maître ne peut être ni récupéré ni réinitialisé.** Si vous l'oubliez, Heimdall
> ne s'ouvrira plus et les identifiants stockés sont perdus. Il n'existe ni lien de
> réinitialisation ni porte dérobée, et c'est voulu.

Si vous l'activez, traitez-le comme la clé d'un coffre : notez-le à un endroit sûr, ou rangez-le
dans un gestionnaire de mots de passe.

Heimdall peut aussi utiliser **Windows Hello** (empreinte, visage ou code PIN) comme barrière avant
l'usage des identifiants stockés, et lire les mots de passe depuis un gestionnaire externe plutôt
que de les stocker lui-même. Les deux se trouvent dans les réglages, rubrique Sécurité.

---

## Transférer des fichiers

Ouvrez une session **SFTP** (ou FTP) pour obtenir un navigateur de fichiers à deux panneaux : votre
machine d'un côté, la machine distante de l'autre.

- **Glissez-déposez** entre les panneaux pour copier, dans les deux sens, dossiers entiers compris.
- **Télécharger** (bouton de la barre d'outils, menu du clic droit, ou **Ctrl+Shift+D**) enregistre
  les fichiers et dossiers sélectionnés dans un dossier de votre choix. Un dossier vient avec tout
  ce qu'il contient ; les liens, tubes et périphériques sont laissés de côté, et le panneau dit
  combien l'ont été. Chaque fichier téléchargé garde la date de modification que le serveur a listée
  pour lui ; un dossier, ou un fichier dont la date listée est inconnue ou dans le futur, reçoit
  l'heure du téléchargement. Sur un serveur FTP sans MLSD, cette date n'est précise qu'autant que la
  liste du serveur (à la minute ou au jour).
- La confirmation d'une suppression distante propose **Supprimer** et **Annuler**, et **Entrée** l'annule.
- **Supprimer** sur un dossier distant demande d'abord confirmation, et dit que le dossier est
  supprimé sur le serveur avec tout ce qu'il contient, y compris les entrées que Heimdall
  n'affiche pas, comme les fichiers cachés et les noms qu'il ne peut pas afficher. Cette action
  est irréversible. En FTP, un lien que le serveur liste comme un lien est supprimé sans toucher
  à ce vers quoi il pointe. Sur un serveur FTP sans MLSD, les fichiers cachés ne sont pas
  listés : la première tentative de suppression d'un tel dossier peut échouer ; Heimdall
  réessaie alors une fois avec un listing complet (LIST -a), qui supprime aussi les fichiers
  cachés. Un dossier n'est pas supprimé quand il contient un nom que FTP ne peut pas transmettre
  tel quel (une espace à la fin, `%`, `;`, `|`, `..`, une barre oblique inverse), ou deux
  entrées que le serveur liste sous le même nom : le message nomme l'entrée et rien n'est
  supprimé. Une exception : sur un serveur sans MLSD, quand cette entrée est cachée, les
  fichiers visibles ont déjà disparu. En SFTP sans **sudo**, la suppression d'un dossier dispose
  de dix minutes. Au-delà, le volet dit qu'elle a dépassé la durée maximale : le serveur
  supprime peut-être encore, et une partie du dossier a peut-être déjà disparu. Attendez,
  actualisez avec **F5**, et supprimez de nouveau s'il reste quelque chose.
- **Entrées non affichées.** Quand un dossier distant contient des entrées dont Heimdall refuse d'afficher le nom (par exemple un nom avec une barre oblique inverse ou un caractère de contrôle), la barre d'état dit combien, sous la forme "N entrées non affichées", avec une explication dans l'infobulle. Un dossier qui ne contient que de telles entrées le dit au lieu de paraître vide. En SFTP, supprimer le dossier les supprime quand même. En FTP, la suppression est refusée et le message nomme l'entrée : renommez-la d'abord sur le serveur avec un autre outil.
- **Noms accentués en FTP.** Certains serveurs FTP n'annoncent pas UTF8. Heimdall ne peut pas leur envoyer un nom avec un accent ou tout autre caractère hors ASCII : il refuse toute opération sur un tel nom (ouverture, création, téléversement, téléchargement, renommage, suppression), et le message indique lequel. Un nom accentué déjà présent sur un tel serveur est listé avec `?` ou `??` à la place de chaque lettre accentuée, et Heimdall ne peut pas l'atteindre. Si une autre entrée porte vraiment le nom listé, une ouverture, un téléchargement, un renommage ou un téléversement agit sur celle-là : vérifiez d'abord les noms sur le serveur. La suppression d'un dossier qui contient un tel nom peut s'arrêter alors qu'une partie du contenu a déjà disparu.
- **Avertissements dans la barre d'état.** Quand une opération se termine mais laisse de côté ou garde quelque chose (par exemple des noms que Heimdall a refusés et ignorés pendant un collage, un transfert ou une suppression), la barre d'état affiche le message avec une icône d'avertissement et dans la couleur d'avertissement, pour qu'il ne passe pas pour un succès. Changer de dossier ou actualiser ne le retire pas ; la prochaine opération que vous lancez le remplace.
- **Glissez des éléments distants sur la ligne d'un dossier** pour les y déplacer, sur le même
  serveur. Un nom déjà pris reçoit un nouveau nom ; rien n'est remplacé.
- **Ctrl+C**, **Ctrl+X** et **Ctrl+V** copient, coupent et collent des éléments distants, sur le même serveur ou vers un autre serveur SFTP. Un serveur FTP n'accepte que ce qui a été coupé sur lui-même. **Ctrl+V** colle ce que vous avez copié en dernier : les éléments distants, ou les fichiers copiés depuis dans l'Explorateur. Dans le menu du clic droit, **Coller** prend toujours les éléments distants et **Coller depuis l'Explorateur** les fichiers Windows. Quand vous coupez depuis un serveur FTP vers un serveur SFTP, seul ce qui a été copié est retiré de la source : les fichiers cachés que la liste ne montre pas, et les fichiers ajoutés entre-temps, restent dans leur dossier, et le volet vous demande de le vérifier. Un couper depuis un serveur SFTP garde de même un fichier qui arrive pendant le couper, et un fichier dont la taille ou la date de modification change avant que vienne son tour d'être supprimé : chaque fichier est vérifié de nouveau juste avant sa suppression. Une écriture faite entre cette vérification et la suppression, ou qui conserve à la fois la taille et la seconde de modification, n'est pas vue.
- **Un seul transfert à la fois.** Un lot lancé pendant qu'un autre tourne attend dans la **File
  d'attente des transferts** sous la liste. Chaque lot peut y être arrêté avec **Annuler ce
  transfert** ; un lot en échec ou annulé reste listé avec sa raison et repart avec **Réessayer**,
  et un téléchargement qui a laissé de côté des entrées au nom refusé reste aussi listé, marqué
  terminé avec omissions, sans **Réessayer**. **Effacer les terminés** les retire. La barre mesure le lot entier, et affiche le débit et le
  temps restant dès qu'il y a de quoi les mesurer.
- Quand un fichier existe déjà, la fenêtre de conflit montre la taille et la date des deux copies
  et laquelle est la plus récente, et peut ne remplacer que les plus récentes. Annuler arrête le
  lot entier.
- **Double-cliquez sur un fichier texte distant** pour l'éditer. Heimdall le télécharge, l'ouvre,
  et le renvoie à chaque enregistrement. Fermez l'éditeur quand vous avez fini.
- **F2** renomme, **F5** rafraîchit la liste. Ni l'un ni l'autre ne se déclenche pendant que vous
  tapez dans la zone de filtre.
- **Clic droit** sur une ligne pour agir dessus : la ligne sous le pointeur est sélectionnée avant
  l'ouverture du menu.
- **Éditer avec un éditeur externe** utilise l'éditeur choisi dans les réglages, pour les fichiers
  distants aussi. Heimdall garde une copie locale tant que cet éditeur est ouvert et renvoie chaque
  enregistrement ; fermer le volet pendant qu'un fichier y est encore ouvert vous demande d'abord.
  Si le serveur refuse un envoi (permission refusée, par exemple), le volet le dit une fois et
  réessaie au prochain enregistrement.
- **Quand le fichier a changé sur le serveur depuis son ouverture**, un enregistrement demande avant
  d'envoyer quoi que ce soit : **Écraser** remplace la version du serveur par la vôtre, **Recharger**
  abandonne votre modification et rouvre la version du serveur (dans l'éditeur externe, comme une
  nouvelle fenêtre ; un enregistrement fait dans l'ancienne pendant que Heimdall tourne n'est pas
  envoyé ; il est conservé dans **Modifications récupérées**), et **Annuler** n'envoie rien et laisse
  votre modification où elle est. **Entrée** recharge, n'écrase jamais. Heimdall compare la taille et la date
  de modification, lues à l'ouverture puis après chacun de vos enregistrements. Limites : un
  changement qui garde la taille et la date est invisible ; la date a une granularité d'une seconde (une
  minute en FTP) ; et un changement qui tombe entre la vérification et l'envoi ne peut pas être
  rattrapé, car SFTP n'a pas de compare-and-swap.
- **Un fichier modifié en root (sudo)** relit le réglage à chaque enregistrement : s'il est passé à
  Jamais depuis l'ouverture, l'enregistrement est refusé avec un message et rien n'est envoyé ; s'il est
  passé à Demander d'abord, la question est posée une fois. Un nouveau fichier créé via sudo garde le mode 0644,
  par conception.
- Quand le serveur refuse une action, Heimdall demande avant de la relancer en root (sudo). La
  question nomme l'acte et le chemin, et **Entrée** refuse. Un transfert, une suppression multiple
  ou une session d'édition demande une fois. Paramètres, SFTP, **réessayer en root les opérations
  refusées** propose **Demander d'abord** (par défaut), **Automatique (sans question)** (une
  suppression demande toujours) et **Jamais**. Votre organisation a pu limiter ce choix.
- Remplacer un fichier qui appartient à un autre compte (un envoi, ou un enregistrement dans
  l'éditeur intégré) est d'abord refusé, car une copie écrite sans root vous appartiendrait. Il suit
  ensuite le même réglage : avec **Demander d'abord**, la question demande s'il faut l'écrire en root
  en gardant son propriétaire. Un fichier dont vous êtes propriétaire n'est jamais écrit en root à cause de son étiquette de sécurité,
  de ses capacités, de ses attributs étendus ou de son ACL.
- Le shell de connexion du compte distant ne doit pas être fish. Quand il l'est, Heimdall refuse,
  avec un message, les opérations qui envoient un chemin par ce shell (copie côté serveur,
  suppression récursive, téléversements qui remplacent ou sans écrasement, et toute action faite
  en root) ; la navigation, les téléversements et téléchargements simples continuent de fonctionner.
- Quand Heimdall fait une action en root, un badge **root**
  apparaît à côté de la bascule **sudo** et reste jusqu'à la fermeture du volet. Cliquez dessus,
  ou appuyez sur Entrée, pour voir les dernières actions tentées en root et si elles ont réussi.
- Dans l'éditeur intégré, **Ctrl+S** enregistre et **Ctrl+W** ferme. Un fichier qui n'est pas en UTF-8 s'ouvre en Latin-1 et le dit dans la barre d'état de l'éditeur. Il est réécrit en Latin-1. Si vous avez tapé un caractère que Latin-1 ne peut pas contenir (le symbole euro, par exemple), l'enregistrement demande d'abord : **Enregistrer en UTF-8** garde tous les caractères et change l'encodage du fichier, **Continuer l'édition** n'écrit rien. Un programme qui lit le fichier en Latin-1 affichera alors mal ses caractères accentués.
- **Les modifications non enregistrées sont conservées.** Quand un volet est détruit alors que son
  éditeur intégré contient des changements que vous n'avez ni enregistrés ni acceptés de perdre
  (une reconnexion, un verrouillage de l'espace de travail, une fermeture de l'application,
  une fermeture de session ou un arrêt de Windows), Heimdall garde le texte sur cet ordinateur
  pendant 7 jours, chiffré pour votre compte Windows et lisible par lui seul. Ouvrez **Modifications récupérées...** dans le menu de la barre latérale,
  ou **Ouvrir les modifications récupérées** dans la palette de commandes (**Ctrl+K**) ; l'entrée
  n'est disponible que lorsque quelque chose est conservé et que l'espace de travail est déverrouillé. La
  fenêtre liste chaque modification avec son fichier, son serveur, son dossier, la date de
  conservation et le motif, et affiche le texte sélectionné en lecture seule (vous pouvez toujours
  le copier depuis l'aperçu). **Enregistrer sous...** l'écrit dans un fichier de votre choix, dans
  l'encodage et avec la marque d'ordre des octets du fichier d'origine, et ne supprime la copie
  conservée qu'une fois le fichier écrit ; si l'écriture échoue, la modification reste conservée.
  **Supprimer** demande d'abord confirmation, puis la supprime. **Fermer** conserve tout. La
  fenêtre se ferme toute seule quand l'espace de travail se verrouille. Une modification conservée
  qui ne peut pas être lue est comptée mais pas listée. Fermer un volet ou quitter après avoir
  répondu à la question sur les modifications non enregistrées ne conserve rien. Les
  modifications conservées par une session précédente parce que l'application se fermait ou que
  l'espace de travail était verrouillé sont proposées une seule fois, au démarrage suivant : la
  fenêtre s'ouvre toute seule, sur tout ce qui est conservé, puis ces modifications ne sont plus
  que dans le menu jusqu'à ce que vous les enregistriez ou les supprimiez. La proposition ne
  s'ouvre jamais sur un écran de verrouillage ni sur une autre fenêtre : quand l'espace de travail
  est verrouillé, elle attend le déverrouillage, et quand une autre fenêtre est ouverte, ce
  démarrage la saute et le suivant la propose de nouveau. Un enregistrement fait dans la fenêtre d'un
  éditeur externe dont la copie a déjà été libérée (après la reconnexion ou la fermeture de son volet,
  le verrouillage de l'espace de travail ou la réouverture du fichier) est conservé de la même façon
  tant que Heimdall tourne : une entrée par copie, remplacée par l'enregistrement suivant, et la ligne
  d'état le dit une seule fois, avec le nom du fichier. Rien n'est envoyé au serveur, et une copie
  libérée par un lancement précédent n'est pas couverte.

> La suppression dans l'explorateur de fichiers local est **définitive**. Elle n'utilise pas la
> Corbeille, et un dossier part avec tout ce qu'il contient. Une seule confirmation couvre toute
> la sélection et le dit ; **Entrée** l'annule : choisissez **Supprimer** pour continuer.

Un collage dans l'explorateur de fichiers local peut être annulé avec le bouton **Annuler** de sa
barre d'état. Un fichier en cours de remplacement garde son contenu précédent jusqu'à ce que la
nouvelle copie soit complète, et Heimdall demande avant de quitter pendant une copie.

---

## Quand une connexion échoue

Heimdall affiche la raison en clair partout où il le peut. Les cas courants :

| Ce que vous voyez | Ce que cela veut dire en général |
|---|---|
| Le mot de passe est refusé | Mauvais mot de passe, ou compte verrouillé sur la machine distante. Dans un onglet RDP, la connexion suivante ne renvoie pas le mot de passe refusé, car chaque refus peut rapprocher le compte du verrouillage : un avis le dit, et vous saisissez le mot de passe dans la session. Cela n'arrive qu'une fois : corrigez le mot de passe du profil s'il est faux, car la connexion d'après l'envoie de nouveau. |
| La connexion expire | La machine est éteinte, ou un pare-feu bloque. Vérifiez l'adresse. Un hôte SSH qui ne répond pas est signalé au bout de 15 secondes. |
| La clé d'hôte a changé | Voir l'avertissement plus haut. N'acceptez pas sans demander. |
| Le serveur pose une question à laquelle ce client ne peut pas répondre | Le serveur veut un code de vérification ou un autre second facteur, et cette connexion ne peut pas vous le demander : l'explorateur de fichiers, les passerelles et le test de parcours ne répondent qu'aux demandes de mot de passe, et jamais avec votre mot de passe quand la question nomme un code à usage unique. Le terminal SSH, lui, vous pose la question. |
| Une session WinRM se termine dès son ouverture | La connexion a été refusée. Quand Heimdall en reconnaît la cause (identifiants rejetés, accès refusé, Kerberos, TrustedHosts, hôte injoignable derrière une passerelle), la ligne d'état en haut de l'onglet l'indique en rouge, et l'erreur PowerShell au-dessus du marqueur de fin donne le détail. Heimdall met fin à PowerShell plutôt que de vous laisser dans cet onglet devant une invite de votre propre machine. Si le message dit que la stratégie d'exécution a refusé le script de connexion, utilisez l'identité Windows actuelle pour cet hôte, ou contactez votre administrateur. |
| Un message parlant de WebView2 | La machine n'a pas Microsoft Edge. Voir [Installation](#installation). |
| "Passerelle SSH introuvable" | La session pointe vers une passerelle qui n'existe plus. Modifiez la session pour en choisir une, ou recréez-la dans les réglages. |
| Un serveur VNC demande un nom d'utilisateur, ou un mot de passe | Le serveur veut un nom d'utilisateur (le Partage d'écran de macOS, par exemple), que Heimdall n'enregistre pas, ou un mot de passe que la session n'a pas. Pour un mot de passe, ajoutez-le à la session et reconnectez-vous. |

Une session RDP qui se déconnecte toute seule tentera de se reconnecter d'elle-même, en vous
montrant ce qu'elle fait. Vous pouvez annuler depuis la barre d'outils. **Echap** ferme un message
de déconnexion sans fermer l'onglet, et **Reconnecter** dans l'en-tête de la session réessaie
ensuite.

Une session SSH réglée pour se reconnecter automatiquement n'ouvre jamais de question d'elle-même.
Si le serveur demande un code de vérification ou une réponse d'authentification, si votre agent SSH
a besoin d'une confirmation de signature, ou si la clé d'hôte du serveur n'est pas encore approuvée
ou a changé, les tentatives automatiques s'arrêtent, l'onglet reste ouvert et dit laquelle vous
attend. Cliquez sur **Reconnecter** : cette tentative pose la question comme une connexion normale.
Une clé d'hôte modifiée est nommée comme telle, pour la distinguer d'une première connexion à un
nouveau serveur.

Le nombre de tentatives automatiques ne repart de zéro qu'une fois qu'une session a atteint le
shell distant, et non au démarrage de la connexion ou du processus. Pour le client intégré et pour
Plink, c'est la première sortie du shell distant ; pour OpenSSH natif et Telnet, où un refus de
connexion s'affiche sur le même écran qu'un shell, c'est la première touche que vous tapez. Une
connexion qui n'y arrive jamais s'arrête après le nombre de tentatives que vous avez réglé, et
l'onglet affiche alors **Reconnecter**.

Une session ouverte avec **Ctrl+K** garde son onglet quand une reconnexion échoue, avec la raison
et un bouton **Reconnecter**, et sa reconnexion automatique fait le même nombre de tentatives.
L'onglet reste en place pendant chaque tentative, et le fermer annule la tentative.

Dans un volet scindé et dans un onglet **Ctrl+K**, les tentatives automatiques s'arrêtent aussi
tout de suite quand la clé d'hôte ou l'authentification est refusée, ou quand le profil lui-même ne
permet pas la connexion. Réessayer ne servirait à rien, et un mot de passe refusé envoyé en boucle
peut bloquer le compte. Dans un volet scindé, une vérification Windows Hello refusée ou annulée
les arrête aussi. Un terminal qui n'a que son propre panneau SFTP à côté de lui, la disposition SSH
habituelle, n'est pas un volet scindé au sens d'ici : il se comporte comme un onglet normal, et une
authentification refusée n'arrête pas ses tentatives avant leur terme.

Les tentatives automatiques s'arrêtent aussi, y compris dans un onglet normal, pour un profil dont
la commande de démarrage, les variables `SetEnv`, les commandes post-connexion ou la redirection
distante ne sont pas encore approuvées : l'onglet dit alors ce qui attend votre confirmation.
Cliquez sur **Reconnecter** et la question vous est posée, comme à toute connexion. Un profil que vous avez déjà
approuvé se reconnecte tout seul, et l'ouverture de vos sessions enregistrées au lancement pose
toujours la question.

Un volet scindé se comporte autrement pour les étapes post-connexion non approuvées : sa tentative
automatique se reconnecte quand même, les étapes ne sont pas lancées et la barre d'état dit qu'elles
n'ont pas été autorisées. Le terminal est alors sous le compte de connexion, sans ce que les étapes
préparent. Il s'agit d'un terminal qui partage son onglet avec une autre session, ou qui a été
échangé avec son panneau SFTP. Un terminal qui n'a que son propre panneau SFTP à côté de lui se
comporte comme un onglet normal : les tentatives s'arrêtent et **Reconnecter** pose la question.

Si la raison affichée ne suffit pas, le journal en dira davantage.

Dans une session SSH ou SFTP déconnectée, choisissez **Modifier le profil** pour corriger les
paramètres enregistrés, puis reconnectez-vous. La session reste ouverte pendant la modification.
Dans une vue partagée, le bouton ouvre le profil du volet concerné. Une session ouverte avec
**Ctrl+K** n'a pas de profil enregistré : **Modifier le profil** ouvre la fenêtre de session sur ce
que vous avez tapé, pour le corriger et l'enregistrer comme profil.

Dans le terminal SSH, **Annuler** arrête une connexion encore en cours d'ouverture, et **Voir la
sortie** masque le message de fin pour lire ce que le serveur a affiché. **Ctrl+Shift+F** cherche
dans la sortie (**Entrée** pour l'occurrence suivante, **Shift+Entrée** pour la précédente), et
**Ctrl+clic** ouvre un lien ; un simple clic n'ouvre rien.
Quand un lien est un texte qui cache son adresse, survolez-le pour voir d'abord l'adresse réelle.

Pour RDP, **Copier le rapport anonymisé** fournit la date UTC, la version de Heimdall et les codes
RDP disponibles, sans adresses, comptes ni texte des erreurs. **Copier l'erreur** conserve le
rapport détaillé avec l'identité du serveur. Relisez ce dernier avant de le partager.

Pour une passerelle SSH, ouvrez son formulaire de création/modification et utilisez
**Tester le parcours**. L'aperçu montre tous les parents et les valeurs actuelles du formulaire.
Le test ne les enregistre pas. Vous pouvez ajouter un hôte cible et un port TCP pour vérifier
l'accès depuis la dernière passerelle. Chaque étape indique sa durée et l'action à entreprendre
en cas d'échec ; les étapes suivantes s'arrêtent au premier échec.
Utilisez **Arrêter le test** ou fermez le formulaire pour annuler ; cela met aussi fin à l'attente d'un agent SSH à qui une signature est demandée. Modifier le formulaire efface
le rapport précédent.

Le diagnostic utilise les clés SSH de confiance et les autorités de certification approuvées
existantes, et n'accepte aucune clé nouvelle ou modifiée à votre place. Une passerelle a 15 secondes pour répondre, puis 2 minutes pour vous authentifier, comme avec un vrai tunnel. Le contrôle de la destination dispose de 15 secondes.
**Copier le diagnostic** exclut les noms d'hôtes, comptes, chemins de clés et erreurs brutes.
Une étape cible réussie prouve uniquement l'accès TCP, pas le fonctionnement d'une authentification
RDP, de base de données ou d'une autre application.

---

## Partager ce qu'une session a affiché

Quand vous devez coller dans un ticket, une discussion ou un e-mail ce qu'un terminal a affiché, utilisez **Copier la sortie, secrets masqués**. La commande fonctionne sur SSH, Telnet, WinRM et le shell local intégré. Elle n'existe pas pour les onglets RDP, VNC, SFTP, FTP ou web, qui n'ont pas de texte de terminal à lire.

Trois façons de l'ouvrir :

- appuyer sur **Ctrl+Shift+M** dans l'onglet du terminal ;
- faire un clic droit sur l'onglet de la session et choisir **Copier la sortie, secrets masqués...** ;
- appuyer sur **Ctrl+K** et lancer la commande **Copier la sortie, secrets masqués**.

Heimdall lit le texte de la session, masque les secrets qu'il reconnaît, et vous montre le résultat dans un aperçu. Chaque valeur masquée devient `[masked:<règle>]`, et l'aperçu indique combien de valeurs chaque règle a masquées. Rien n'est copié tant que vous n'appuyez pas sur **Copier**. **Annuler** ne copie rien.

Ce que les règles masquent :

- une clé privée, de sa ligne BEGIN à sa ligne END ;
- la valeur d'un en-tête `Authorization: Bearer`, `Basic`, `Token` ou `Digest` ;
- le mot de passe dans une URL (`https://utilisateur:motdepasse@hôte/`) ;
- un mot de passe donné sur une ligne de commande : `--password`, `sshpass -p`, `export ...PASSWORD=`, `PGPASSWORD=`, `MYSQL_PWD=`, et `-p` sur la famille de commandes mysql ;
- ce qui a été tapé après une invite de mot de passe et réaffiché, y compris un mot de passe tapé dans un shell qui a répondu "command not found" ;
- la valeur d'une clé dont le nom évoque un secret (`password`, `secret`, `token`, `api_key`, `access_key`, `private_key` et quelques autres) ;
- les clés d'accès AWS, les jetons GitHub, les jetons Slack et les JSON Web Tokens.

Les règles préfèrent masquer trop plutôt que pas assez : elles peuvent donc aussi masquer quelque chose qui n'est pas un secret :

- après une invite `[sudo] password for bob:`, un mot isolé qui suit peut aussi être masqué, même si ce n'est qu'une commande ;
- `mysql -u root -p mydb` peut aussi masquer le nom de base `mydb`, car la règle ne sait pas distinguer un mot de passe d'un nom de base.

Une option est désactivée par défaut : **Masquer aussi les noms d'hôte et les adresses**. Elle remplace les adresses IPv4 par `ip-1`, `ip-2`... et les noms d'hôte (l'hôte des invites `utilisateur@hôte`, et les noms à au moins deux points) par `host-1`, `host-2`.... Une même adresse ou un même nom reçoit toujours le même pseudonyme dans une copie, ce qui garde le texte lisible.

Ce que la commande ne masque pas. Les règles sont des motifs, pas de la compréhension : relisez l'aperçu avant de coller.

- les noms d'utilisateur, les chemins de fichiers, et tout ce qui n'est pas dans la liste ci-dessus ;
- un mot de passe tapé là où aucune règle ne le voit, par exemple au milieu d'une phrase ou dans un éditeur ;
- une clé privée dont les lignes BEGIN et END ont toutes les deux défilé hors de ce qui a été lu ;
- les noms d'hôte et les adresses, sauf si vous cochez l'option ci-dessus ;
- tout ce qu'aucune règle ne reconnaît, comme un secret dans un format inhabituel.

À savoir :

- Rien ne quitte votre machine de lui-même. Le masquage s'exécute en local, n'utilise ni réseau ni service extérieur, et n'écrit rien sur le disque. Vous choisissez où coller le résultat.
- Seuls les 4 derniers Mio de l'historique de défilement sont lus. Quand la sortie était plus longue, l'aperçu indique qu'elle a été coupée, et la première ligne du reste est écartée parce qu'elle commence au milieu d'une ligne.
- Si une règle met trop de temps sur le texte, Heimdall refuse de copier quoi que ce soit plutôt que de copier un texte qui pourrait encore contenir un secret.
- Les journaux de session ne sont pas masqués. Cette fonction ne change que ce que vous copiez.

---

## Envoyer un journal quand vous avez besoin d'aide

Heimdall tient un journal de diagnostic. Quand vous signalez un problème, ce journal est la chose
la plus utile que vous puissiez joindre.

**Pour le trouver :**

1. Cliquez sur **À propos** dans la barre en haut de la fenêtre, à côté de **Paramètres**.
2. La rubrique **Données** affiche le chemin complet du dossier des journaux en face de **Logs**,
   et la rubrique **Accès rapide** en dessous a un bouton **Ouvrir le dossier logs**.
3. Le fichier porte la date du jour, par exemple `heimdall_20260821.log`.

Si le bouton ne fait rien, copiez le chemin affiché à côté et collez-le dans la barre d'adresse de
l'Explorateur de fichiers.

**Avant de l'envoyer**, ouvrez-le et parcourez-le. Il consigne les machines auxquelles vous vous
êtes connecté et les erreurs rencontrées. Il ne contient pas vos mots de passe, Heimdall ne les
écrit jamais dans le journal, mais les noms d'hôtes et d'utilisateurs sont le genre de chose que
vous ne souhaitez peut-être pas publier.

Pour la plupart des erreurs, le journal garde le genre d'erreur et son code, pas le texte d'erreur
qu'une bibliothèque, Windows ou un serveur a écrit, car ce texte peut nommer un hôte, un dossier ou
un compte. Une entrée pour une erreur inattendue que Heimdall n'a pas pu gérer fait
exception : elle garde le texte d'erreur complet et son origine, avec la partie compte des chemins de
fichiers masquée. Une telle entrée peut exister sans que vous ayez vu Heimdall s'arrêter ni afficher
une erreur. Relisez le journal avant de l'envoyer.

---

## Mettre à jour

Heimdall vérifie les mises à jour de lui-même et vous prévient quand il y en a une.

Pour vérifier vous-même : **Paramètres** -> **Général** -> **Mises à jour** -> **Vérifier maintenant**.

Si une mise à jour existe, Heimdall peut généralement la télécharger et l'installer pour vous.
Certaines versions ne savent pas s'installer elles-mêmes ; dans ce cas, il vous le dit et vous
renvoie vers la page de publication pour le faire à la main.

Si vous avez installé depuis le zip plutôt qu'avec l'installeur, remplacez le contenu du dossier
par la nouvelle version. Vos sessions et vos réglages vivent en dehors du dossier du programme et
ne sont pas touchés. Heimdall reconnaît une telle copie et ne propose pas de l'écraser ; il affiche
la page de publication à la place.

Si vous avez choisi **Ignorer cette version** sur la bannière et changez d'avis, la version ignorée
est listée dans **Paramètres** -> **Général** -> **Mises à jour** avec un bouton qui la propose à nouveau.

Installer une mise à jour enregistre vos réglages non sauvegardés, l'état de dépliage de l'arbre et
la position de la fenêtre avant la sortie de Heimdall, exactement comme la fermeture de la fenêtre.
Le travail non enregistré dans un éditeur ou un outil fait d'abord l'objet d'une question, et Annuler
arrête la mise à jour.
Si une mise à jour ne s'est pas appliquée, la bannière le dit au démarrage suivant et le journal du
relanceur se trouve dans le dossier de journaux indiqué dans le panneau À propos.

---

## Choisir les outils qui apparaissent

Les outils intégrés de Heimdall sont regroupés en packs, et vous pouvez ajouter les vôtres sous
forme de recettes. Les étapes sont ci-dessous ; pourquoi chaque pack et chaque valeur par défaut
sont ainsi, et ce qu'un administrateur peut régler, se trouve dans
[Packs d'outils et recettes](TOOL-PACKS.md).

**Activer ou désactiver un pack.** Ouvrez **Paramètres** -> **Avancé** -> **Outils et
intégrations** -> **Packs d'outils**. Chaque interrupteur montre le pack, une description d'une
ligne et le nombre d'outils qu'il contient. Enregistrez les paramètres pour appliquer le
changement. Un outil d'un pack désactivé disparaît de l'onglet Outils, de la barre latérale, de la
palette de commandes et du sélecteur d'outils. Vos favoris et vos entrées d'outil enregistrées
sont conservés et reviennent quand vous réactivez le pack ; en attendant, une entrée enregistrée
est grisée, avec la raison. Les onglets déjà ouverts ne sont pas touchés. La Bibliothèque de
commandes et Notes appartiennent à un pack qui ne se désactive pas. Si votre organisation interdit
un pack, son interrupteur est sur arrêt et désactivé, avec une ligne qui le dit.

**Ajouter un outil depuis un fichier de recette.** Une recette est un fichier texte qui décrit un
outil : un programme déjà présent sur votre ordinateur, les champs à remplir et la façon
d'afficher sa sortie.

1. Activez le pack **Recettes**, comme ci-dessus. Il est désactivé par défaut.
2. Ouvrez **Paramètres** -> **Avancé** -> **Outils et intégrations** -> **Recettes** et choisissez
   **Importer une recette...**.
3. Lisez l'aperçu. Il montre le programme qui sera lancé et chaque argument exactement comme écrit.
   Rien n'est conservé avant votre confirmation : n'importez que des fichiers de personnes en qui
   vous avez confiance.
4. L'outil apparaît ensuite dans l'onglet Outils sous Recettes, avec la mention "Recette non
   vérifiée de" suivie du nom de l'auteur. Cet auteur n'est que ce que le fichier affirme : les
   recettes ne sont ni signées ni relues.

Pour supprimer une recette, utilisez son bouton de suppression dans la même liste Recettes.
L'outil disparaît, et tout ce qui est enregistré et l'utilise devient indisponible.

**Quand une recette ne se charge pas ou ne s'exécute pas.** Un import refusé liste les problèmes,
avec la ligne et la colonne quand elles sont connues ; corrigez le fichier et importez-le de
nouveau. Une recette déjà importée qui ne se charge plus reste dans la liste **Recettes** des
paramètres, avec une ligne qui dit pourquoi : fichier modifié, absent, illisible, ou refusé par
cette version de Heimdall. Une exécution qui ne démarre pas affiche la raison près du champ ou dans
la ligne d'état. Si le programme mène désormais à un autre fichier, est introuvable ou n'est plus
autorisé, l'exécution est refusée et la recette doit être importée de nouveau. Un onglet ouvert
avant le remplacement d'une recette vous demande de le fermer et de rouvrir l'outil. Les règles et
tous les messages sont expliqués dans [TOOLS.md](TOOLS.md#recettes).

Pour la liste complète des packs, voir [FEATURES.md](FEATURES.md#packs-doutils), et pour ce que les
recettes protègent ou non, voir [SECURITY.md](SECURITY.md#recettes).

---

## Les raccourcis qui valent la peine

Appuyez sur **F1** à tout moment pour les principaux raccourcis de l'application (les touches de copie et de collage d'un terminal n'y figurent pas). Ceux qui se rentabilisent tout de suite :

| Raccourci | Ce qu'il fait |
|---|---|
| `Ctrl+K` | Connexion rapide : chercher une session, ou taper une adresse |
| `Ctrl+N` | Ajouter une session |
| `Ctrl+E` | Modifier la session sélectionnée |
| `Ctrl+B` | Afficher ou masquer le panneau de gauche |
| `Ctrl+Maj+B` | Afficher ou masquer le panneau de propriétés sous l'arborescence |
| `Ctrl+F` | Aller au champ de filtre des sessions ; dans l'onglet Paramètres, à la recherche des paramètres |
| `Ctrl+,` | Ouvrir l'onglet Paramètres |
| `Ctrl+S` | Dans l'onglet Paramètres, enregistrer les paramètres quand il y a des modifications à enregistrer |
| `F11` | Plein écran, `Echap` pour en sortir |
| `Ctrl+Shift+T` | Basculer le panneau gauche entre Sessions et Outils |
| `Ctrl+Shift+M` | Dans un onglet de terminal, copier sa sortie avec les secrets masqués, après un aperçu |
| `Ctrl+Shift+C` | Dans un onglet de terminal, copier la sélection |
| `Ctrl+C` | Dans un onglet de terminal, copier puis effacer une sélection que vous avez faite et qui est encore visible ; sans telle sélection, il atteint le shell et l'interrompt comme d'habitude |
| `Ctrl+V`, `Ctrl+Shift+V` ou `Shift+Insert` | Dans un onglet de terminal, coller (un texte multiligne, dangereux ou contenant des caractères de contrôle demande d'abord une confirmation) |
| Clic droit | Dans un onglet de terminal, copier la sélection et l'effacer si vous en avez fait une encore visible ; sinon coller. `Maj`+clic droit ouvre le menu Heimdall |
| `Ctrl+Tab` | Onglet suivant, `Ctrl+Shift+Tab` pour le précédent ; un dossier replié est sauté |
| `Ctrl+PgDn` / `Ctrl+PgUp` | Onglet suivant ou précédent, depuis un terminal aussi ; dans une session RDP, ils vont à l'ordinateur distant |
| `Ctrl+Shift+PgDn` / `Ctrl+Shift+PgUp` | Déplacer l'onglet ouvert vers la droite ou la gauche, dans son bloc épinglé et son dossier |
| `Ctrl+1` à `Ctrl+8` | Aller à cet onglet ; `Ctrl+9` va au dernier |
| `Ctrl+Shift+R` | Rouvrir les onglets de la dernière fermeture : un onglet, ou tous ceux qu'un "Fermer les autres" ou "Fermer tous les onglets" a fermés |
| `Ctrl+F4` | Fermer l'onglet ouvert, depuis un terminal aussi ; dans une session RDP, il va à l'ordinateur distant |
| Clic du milieu sur un onglet | Fermer cet onglet |
| `Shift+F10` ou la touche Menu | Sur la barre d'onglets, ouvrir le menu de l'onglet ; dans l'arbre, celui de la session ou du dossier |
| `Ctrl+A` | Dans l'arborescence, sélectionner toutes les sessions des dossiers ouverts |
| `Alt+Haut` / `Alt+Bas` | Déplacer d'un cran la session ou le dossier en surbrillance parmi ses voisins |
| `F2` | Renommer la session ou le dossier sélectionné |

Sélectionner du texte dans un terminal ne le copie pas. Pour copier dès la sélection, et pour que le clic droit colle toujours et que `Ctrl+C` interrompe toujours, activez **Copier le texte dès qu'il est sélectionné** dans Paramètres, section Terminal (désactivé par défaut ; appliqué aux terminaux ouverts après le changement). Le lecteur de sessions enregistrées se comporte comme le terminal depuis lequel il est ouvert.

Réglage désactivé, `Ctrl+C` copie et efface une sélection visible : pour interrompre un programme à ce moment-là, appuyez une seconde fois. Quand le texte n'atteint pas le presse-papiers (une autre application l'occupe, ou la sélection dépasse 1 Mio), le terminal le dit.

**Problème connu : `Alt+R` n'atteint pas Reconnecter.** Les logiciels de surcouche GPU associent `Alt+R` à une
action globale par défaut (AMD Software: Adrenalin l'appelle "Toggle Radeon Software", et la surcouche NVIDIA
l'utilise aussi) : la frappe n'arrive donc jamais jusqu'à Heimdall. Supprimez ce raccourci dans ce logiciel, ou
cliquez sur **Reconnecter**.

---

## Toujours bloqué ?

- [TROUBLESHOOTING.md](TROUBLESHOOTING.md) détaille des pannes précises. Il est rédigé pour un
  lecteur technique, alors cherchez-y le message exact que vous avez vu.
- La page du projet est accessible depuis la même rubrique À propos que le dossier des journaux.
