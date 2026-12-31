<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Reference des fonctionnalites

*Egalement disponible en anglais : [../FEATURES.md](../FEATURES.md).*

Le catalogue complet de ce que fait Heimdall, protocole par protocole. Si vous cherchez plutot comment demarrer, lisez le [guide utilisateur](USER-GUIDE.md) ; pour la version courte, le [README](../../README.fr.md).

---

## Fonctionnalités

### Bureau à distance (RDP)
- Sessions embarquées via l'ActiveX MsTscAx dans une interface à onglets
- Sessions externes via mstsc.exe avec remplissage automatique des identifiants (retenu quand NLA est désactivé : mstsc ne vérifie alors aucun serveur, il demande donc lui-même le mot de passe et un avis explique pourquoi) - le fichier `.rdp` généré respecte le profil de résolution défini par serveur, et le mode Auto s'aligne désormais sur le mode Auto embarqué avec Smart Sizing, lancement fenêtré, mode mono-écran et dimensions de la zone de travail principale (`ae0dd70`)
- **Forçage de mode ponctuel** : clic droit sur un profil RDP → *Se connecter avec...* pour lancer la session en mode embarqué ou externe le temps d'une connexion, sans toucher au profil enregistré. Les sessions forcées affichent un discret suffixe `(forced embedded/external)` dans le titre de l'onglet
- Redimensionnement dynamique de la résolution avec garde de stabilisation
- Profils de résolution par serveur : Fit Window, Fixed, Smart Sizing et Multimon, avec un sélecteur **Écrans sélectionnés** par profil en mode Multimon (sélection vide = tous les écrans, rétrocompatible avec les profils existants) et une validation de topologie à la connexion qui bascule en mode mono-écran quand la machine hôte ne peut pas honorer la sélection enregistrée (`2e9b938`)
- Le mode Fit Window met le bureau distant à l'échelle de la zone hôte avec Smart Sizing activé par défaut, ce qui élimine les barres de défilement natives Win32 sur les cibles RDP Windows réelles ; utilisez le mode Fixed pour un rendu natif au pixel près
- Suivi automatique du facteur d'échelle DPI via `IMsRdpExtendedSettings` avec mise à jour sur `Window.DpiChanged`
- **Menu Résolution et bouton de barre d'outils sensibles au mode** : le menu débute par un en-tête `Active mode: <mode>` (affichant `Fixed (1920x1080)` le cas échéant) et le glyphe du bouton change selon le mode (Auto / Fit / Smart / Fixed / Multimon)
- Sous-menu de résolution dans le menu contextuel de l'onglet, avec préréglages, Match Window, Custom et Save as default - même en-tête `Active mode` que le menu de la barre d'outils
- Rendu en letterbox pour les résolutions fixes lorsque Smart Sizing est désactivé - la zone RDP active est matérialisée par une bordure de 1 px, les bandes autour étant peintes avec le `SurfaceBrush` du thème (le `WindowsFormsHost` est épinglé sur la zone exacte, de sorte que le HWND Win32 ne laisse plus transparaître le gris système par défaut dans le letterbox), et un badge d'aide s'estompe après quelques secondes lors du premier letterbox
- Ergonomie plein écran avec une pastille de sortie à fort contraste, plus les sorties clavier F11, Échap et Ctrl+Shift+F11 ; une taille choisie dans le menu Résolution ou fixée par le profil est conservée à l'entrée et à la sortie du plein écran
- Gestion du rapport d'affichage (Stretch, 16:9, 4:3, 21:9) et prévention de la mise en veille
- Surface de redirection complète : presse-papiers, lecteurs, imprimantes, ports COM, cartes à puce, webcam, USB, audio
- **Indicateurs de redirection repliés automatiquement** : par défaut, la zone d'état de la barre d'outils masque les redirections inactives et les expose derrière une discrète pastille `+N` ; le réglage optionnel `RdpRedirectionIndicatorsAlwaysExpanded` conserve l'ancien comportement "tout afficher"
- **Raccourcis système SendKeys** : en plus de Ctrl+Alt+Del / Win / Alt+Tab / Ctrl+Esc / Impr. écran / Échap, le menu SendKeys propose désormais `Win+L` (verrouiller la station), `Win+D` (afficher le bureau) et `Win+E` (explorateur de fichiers) pour les tâches d'administration rapides
- **Édition du profil toujours accessible depuis la surcouche de reconnexion** : quel que soit le code de déconnexion (réseau, transitoire, sécurité), le bouton `Edit profile` reste visible pour ajuster la résolution, la passerelle ou le multi-écran sans fermer la surcouche au préalable
- Remplissage automatique des identifiants pour les boîtes CredUI (EnumThreadWindows + UI Automation), avec des diagnostics Debug de fenêtre broker limités aux métadonnées : titre, handle, PID et nom de processus ; les champs d'identifiants ne sont jamais journalisés (`1d7c78c`)
- **État de lancement externe honnête** : lorsqu'un client mstsc externe est lancé, la session apparaît en couleur d'avertissement avec un état dédié *External client launched*, signalant que Heimdall ne peut pas observer directement la session distante au-delà du lancement lui-même
- **Import RDP unifié** : les fichiers `.rdp` déposés sur la fenêtre principale ou importés depuis `Paramètres > Général > Fichier et import` empruntent le même flux d'aperçu et de résolution de conflits ; remplacer un profil existant conserve tous les champs que le fichier ne peut pas porter (résolution fixe, étapes post-connexion), mais efface ses mots de passe enregistrés quand le fichier change l'hôte, le port, la passerelle Bureau à distance ou le compte, pour qu'un mot de passe ne parte jamais vers une autre machine, et le récapitulatif d'import dit combien sont à saisir de nouveau ; l'import lit les clés que le client Bureau à distance écrit lui-même quand il enregistre un fichier (`redirectdrives`, `domain`, ports COM, micro, session console, compression, cache bitmap, reconnexion automatique, USB, caméra, résolution dynamique) ; la redirection des lecteurs, de l'USB, de la webcam et des ports COM est désactivée sur chaque profil importé et listée dans le récapitulatif d'import, et l'aperçu signale un fichier qui désactive NLA
- **Performance** : préchauffage COM au démarrage, pré-résolution DNS à la sélection d'un serveur, indicateurs d'expérience par serveur (fond d'écran/thèmes/animations), suppression de la sonde de transport UDP pour les environnements très filtrés (le client Bureau à distance n'expose aucun moyen, pour une application, de forcer TCP ; ce qui disparaît, c'est la sonde qui expire quand UDP est bloqué)

### Terminal SSH
- Terminal embarqué via WebView2 + xterm.js (rendu VT100/xterm complet)
- Transport en mode pipe pour des flèches, des couleurs et des séquences d'échappement correctes
- **Prise en charge multi-agents et gestion active** : Pageant (PuTTY), l'agent OpenSSH de Windows (canal nommé `\\.\pipe\openssh-ssh-agent`) et `gpg-agent` (lorsqu'il est activé avec la compatibilité Pageant) derrière une abstraction commune `ISshAgent`. Priorité et délai de recherche configurables (`Settings > SSH & SFTP > Connexion`, 250-15000 ms pour les jetons matériels comme YubiKey). Les clés RSA négocient SHA-2 automatiquement, si bien que les serveurs modernes ayant désactivé `ssh-rsa` acceptent toujours les clés mises en cache par l'agent. Les agents modifiables (`IMutableSshAgent`) permettent aussi de charger des clés avec un TTL optionnel, de retirer une clé donnée, de vider toutes les clés et d'inspecter en direct les identités chargées ainsi que les profils SSH associés dans le panneau **Agents SSH actifs** de l'auditeur de clés.
- **Une clé d'agent par session ou par passerelle** : la fenêtre de la session (carte des identifiants SSH/SFTP) propose une liste `Clé d'agent` et la fenêtre de passerelle une liste `Clé d'agent SSH`. Le choix par défaut, `N'importe quelle clé (par défaut)`, présente toutes les clés de l'agent, et la mémoire des clés d'agent privilégie la dernière clé acceptée par hôte. Une clé choisie limite le terminal SSH, les sessions SFTP, le panneau latéral SFTP ou le saut de passerelle configuré à cette clé ; une passerelle qui désigne une clé n'est pas réessayée par Plink. Une clé chargée dans aucun agent que Heimdall est réglé pour utiliser est refusée, avec son empreinte SHA256 dans le message et sans repli, et avant toute demande pour une session. Le choix est local : les fichiers de sessions partagés ne le portent pas, un import ne le reprend jamais d'un fichier (un import JSON qui remplace un profil de même destination garde le choix fait ici) et l'export des réglages l'omet. Les sessions qui passent par Plink exigent la clé dans Pageant, d'un type auquel Plink peut être limité, sans fichier de clé sur la session, avec le Plink fourni avec Heimdall. Avec le transfert d'agent activé, l'hôte distant peut quand même utiliser toutes les clés de l'agent.
- **Champ de phrase secrète de clé distinct et certificats utilisateur OpenSSH (`-cert.pub`)** : séparé du mot de passe de connexion, les deux étant persistés chiffrés. Les profils SSH comme les passerelles SSH (`GatewayDialog`) prennent en charge les certificats utilisateur OpenSSH (`CertificateFile` / `-cert.pub`) avec détection automatique du fichier voisin `<clé>-cert.pub`, alertes proactives non bloquantes à la connexion SSH/SFTP/passerelle (certificat expiré, pas encore valide ou expirant sous 30 jours), surcharge par passerelle de la politique cryptographique (`SshCryptoPolicy`), proxy sortant fail-closed HTTP CONNECT / SOCKS4 / SOCKS5 (supprimant les requêtes DNS SSHFP côté client lorsqu'un proxy est actif) et import/export de configuration OpenSSH (l'export écrit `ForwardX11`, `RemoteCommand` et `SetEnv` ; l'import lit `ForwardAgent` et `ForwardX11` et désactive les deux ; parmi ces directives, seuls `RemoteCommand` et `SetEnv` attendent l'approbation `ExecutionConfirmed`, tout comme un `RemoteForward` importé).
- **Import de configuration OpenSSH, expansion `Include` et export** : les chaînes `ProxyJump` à un ou plusieurs sauts (URI `ssh://` et adresses IPv6 entre crochets comprises) sont mappées automatiquement sur le modèle de passerelle de Heimdall avec des liens `ParentGatewayId`, et `OpenSshConfigParser.ParseFile` développe en toute sécurité les directives `Include` récursives avec motifs glob (bornées par profondeur, nombre de fichiers, taille, cycles, traversée de chemins, liens symboliques, chemins UNC, réinitialisation de portée `Host`/`Match` et portée `Match`). `HostName %h.domaine` développe `%h` en l'alias comme le fait OpenSSH ; la syntaxe `Mot-clé=valeur` est lue, et une directive répétée dans un même bloc `Host` garde sa première valeur. Ce que Heimdall ne peut pas reprendre est signalé dans l'aperçu d'import plutôt qu'importé de travers en silence : un `ProxyCommand`, un jeton `%` dans `ProxyJump`, un `ProxyJump` qu'il ne sait pas analyser, une route de plus de 32 rebonds, un cycle de rebonds et un rebond donné par un bloc à motif comme `Host *.corp` laissent chacun l'hôte affiché mais décoché, avec un avertissement qui le nomme : coché à la main, il est importé en connexion directe, sans son rebond, ou, quand son propre bloc en nomme un aussi, par celui-là ; un hôte dont le rebond a un `HostName` que Heimdall ne sait pas développer est ignoré avec un avertissement, jamais importé en direct ; le `ProxyJump` ou `ProxyCommand` propre à un rebond n'est pas suivi : le rebond est importé à plat et l'aperçu avertit (en nommant la cible, le rebond et sa passerelle parente) pour que la passerelle parente soit ajoutée à la main. Une ligne `Host` placée plus bas qui nomme de nouveau un hôte et lui donne un rebond le laisse décoché de la même façon. Un rebond défini dans un bloc `Match` est seulement signalé : les hôtes concernés restent cochés et sont importés sans lui. La précédence suit OpenSSH : la première valeur obtenue pour un mot-clé l'emporte parmi les blocs `Host` concernés, dans l'ordre du fichier (un bloc `Host *` compte à sa position, donc celui écrit avant un bloc précis le surcharge), les directives placées avant le premier `Host` s'appliquent à tous les hôtes, et les lignes `LocalForward` s'accumulent. Une redirection abandonnée ou réduite, un `Include` refusé et un chemin de clé qui garde un jeton que Heimdall ne développe pas (comme `%d`) sont signalés aussi. Un `RemoteForward` n'est importé que s'il écoute sur un port et vise un hôte de bouclage avec un port (la redirection distante de Heimdall aboutit toujours sur un port de bouclage local) ; une redirection vers un autre hôte, un socket unix ou une forme dynamique à un seul argument est signalée dans l'aperçu d'import et n'est pas importée, et seul le premier `RemoteForward` utilisable d'un hôte est conservé. **Générer tout depuis Heimdall**, dans le Générateur de config SSH, exporte les profils et passerelles Heimdall vers une configuration OpenSSH standard (`SshConfigExporter`) : chaque hôte est écrit avec la passerelle, l'utilisateur, la clé et le port hérités de son dossier, et un commentaire `# WARNING:` au-dessus d'un hôte nomme ce que le fichier ne peut pas exprimer (une passerelle qui n'existe plus, un proxy sortant, une variable d'environnement ou une commande distante qu'il a fallu omettre). Les mots de passe enregistrés et les phrases secrètes de clé ne sont jamais écrits. Dans les noms `Host`, les caractères qui changeraient un `ProxyJump`, comme `@` ou `:`, deviennent un trait d'union.
- **Redirections de ports directes sur session SSH (`-L`/`-D`/`-R`), ajout à chaud, promotion en préréglage/profil et panneau Tunnels** : les sessions SSH prennent en charge des redirections locales (`-L`), dynamiques SOCKS5 (`-D`) et distantes (`-R`) attachées à la session sur les chemins SSH.NET et Plink/PuTTY. Les sessions SSH.NET actives permettent aussi d'ajouter à chaud (`-L`/`-D`/`-R`) ou de fermer individuellement chaque redirection depuis l'en-tête ou le panneau Tunnels sans reconnecter, et toute redirection de session ou de passerelle active peut être enregistrée en un clic depuis le menu contextuel Tunnels (**Enregistrer en préréglage / profil**). Les redirections locales directes (`-L`) se saisissent dans l'éditeur multiligne de la boîte de dialogue serveur avec validation en ligne. La fenêtre de la session affiche les champs du proxy SOCKS5 et de la redirection distante quand la session utilise une passerelle, et aussi sans passerelle quand la session a été enregistrée avec une telle redirection, pour pouvoir la modifier ou la retirer. Un port SOCKS5 vidé signifie aucun proxy et un champ `Port distant (serveur)` vidé aucune redirection distante ; un champ `Port local` vidé pour la redirection distante signifie le même port que sur le serveur.
- **Envoi SFTP par glisser-déposer sur le terminal SSH** : déposer des fichiers Windows sur un terminal SSH connecté les envoie dans le répertoire courant distant (validé depuis OSC 7 ou le panneau SFTP compagnon, `~` par défaut) après confirmation explicite de la destination et contrôle anti-écrasement.
- **Backend natif Windows OpenSSH (`ssh.exe`) sous ConPTY (opt-in)** : sélectionnable globalement (`Paramètres > SSH & SFTP`) ou par profil SSH (`SshMode`) pour exécuter `ssh.exe` dans une session ConPTY après que Heimdall a lui-même décidé de la clé d'hôte du serveur (sonde sans authentification, puis mêmes règles de révocation, d'épingle stockée, d'autorité de certification approuvée et de boîte de dialogue de clé d'hôte que les autres modes ; `ssh.exe` ne pose jamais de question sur les clés d'hôte). `ssh.exe` s'exécute avec `StrictHostKeyChecking=yes` sur un fichier `known_hosts` éphémère à ACL restreinte au propriétaire courant qui ne contient que la ou les clés décidées par Heimdall (jamais `~/.ssh/known_hosts`), limité à `ssh-ed25519`, `ecdsa-sha2-nistp256/384/521` et `ssh-rsa`, avec avis de capacités explicites lorsque certaines fonctions directes SSH.NET ne s'appliquent pas. Seule une version Windows d'OpenSSH est utilisée (`ssh -V` doit annoncer `OpenSSH_for_Windows` ; les versions MSYS, Cygwin et Git sont refusées). Sous `StrictModern`, les listes KEX, chiffrements et MAC sont limitées à ce que le `ssh.exe` installé prend en charge, `IdentitiesOnly=yes` est ajouté quand un fichier de clé est fourni, les chemins que `ssh` développerait (`%`, `${`, guillemets, barre oblique inverse finale) sont refusés, et `SetEnv` exige OpenSSH 7.8 ou plus (les valeurs avec guillemets, barres obliques inverses ou caractères de contrôle ne sont pas envoyées ; `sshd` ignore les variables absentes de son `AcceptEnv`).
- **Certificats d'hôte OpenSSH, gestion PKI interactive, DNS SSHFP et clés d'hôte multi-algorithmes** : prise en charge des certificats d'hôte OpenSSH v01 (confiance automatique `@cert-authority` avec vérification de la signature de l'AC, correspondance exacte des principaux, fenêtre de validité et `CriticalOptions` ; refus strict sans repli TOFU quand un certificat signé par une AC de confiance est invalide, expiré ou altéré ; la clé enregistrée ou l'invite décide quand il ne nomme pas un hôte précis) et application fail-closed de `@revoked` sur les empreintes du certificat, de l'AC, de la clé du sujet, des entrées hachées et du chemin Plink (y compris pour les clés épinglées multi-algorithmes). Les invites TOFU directes lancent une vérification DNS `SSHFP` consultative non bloquante (RFC 4255/6594/8709, désactivable dans `Paramètres > SSH & SFTP > Clés d'hôte approuvées`, indiquant le drapeau DNSSEC AD et le type de résolveur sans jamais auto-accepter). `Paramètres > SSH & SFTP > Clés d'hôte approuvées` permet d'ajouter et retirer des règles `@cert-authority` et `@revoked` (depuis une empreinte `SHA256:` ou une clé publique OpenSSH), persiste les politiques et les clés multi-algorithmes entre redémarrages, et permet la révocation par algorithme.
- **Politiques cryptographiques, compression zlib native, UX clés FIDO2, confirmation de signature agent et diagnostic en direct** : politique `SshCryptoPolicy` configurable (`Standard`, `StrictModern` SecNumCloud/ANSSI retirant les algorithmes faibles SHA-1/CBC/3DES/RC4/Blowfish/DSS/`ssh-rsa`, ou `LegacyCompatible`) au niveau global, par profil et par passerelle (avec avis explicite lorsqu'une session `StrictModern` passe par Plink/PuTTY), compression de transport SSH.NET `zlib@openssh.com` native, confirmation opt-in fail-closed avant chaque signature d'agent SSH pour le client SSH intégré (`Paramètres > SSH & SFTP > Connexion` ; les sessions plink et le nouvel essai plink d'une passerelle SSH unique qui ne désigne aucune clé d'agent, PuTTY externe et `ssh.exe` sont signés par l'agent sans elle), une attente de 30 s pour chaque signature d'agent (confirmation ou contact matériel) et une notification tactile pour les clés matérielles FIDO2 (`sk-*`), et bouton de diagnostic dans la barre d'outils affichant KEX, chiffrement, MAC, compression et clé d'hôte négociés avec mise en évidence post-quantique et alertes sur algorithmes faibles.
- **Recherche, historique, cloche, surlignage configurable, OSC 52 opt-in, marqueurs et alertes OSC 133, `RemoteCommand`/`SetEnv`, enregistrement et lecteur enrichi `.cast` v2 et moniteur de santé** : taille de tampon d'historique configurable, recherche sensible à la casse et par expression régulière, indicateur de cloche sur les onglets en arrière-plan, règles de surlignage regex personnalisables dans les Paramètres (avec garde statique anti-ReDoS et bascule en direct dans la barre d'outils), écriture presse-papiers distante OSC 52 opt-in (lectures toujours bloquées, plafond 128 Kio), marqueurs de commande OSC 133 avec navigation `Ctrl+Maj+Haut`/`Bas`, copie masquée de la dernière commande (Maj+clic droit) et durée + cloche sur onglet en arrière-plan pour les commandes longues (>= 10 s), commande de démarrage SSH (`RemoteCommand`) et variables d'environnement POSIX `SetEnv` (soumises à `ExecutionConfirmed` sur les profils importés ; un import OpenSSH lit `ForwardX11` mais le désactive), enregistrement de session asciinema v2 (`.cast`) avec masquage fail-closed optionnel préservant les horodatages et lecteur intégré xterm.js en lecture seule (chargement asynchrone, lecture/pause, vitesse `0.5x`-`4x`, limitation des pauses `<= 2s`, curseur temporel, chapitres OSC 133, recherche sans ANSI et export de transcription masquée fail-closed ; une sélection visible dans le lecteur se copie avec le clic droit ou Ctrl+C), et panneau latéral de santé serveur affichant CPU, mémoire, swap, disque, uptime, charge, débit réseau RX/TX et intervalle configurable (5-300 s).
- **Générateur de clés SSH v2, auditeur de clés, gestionnaire `authorized_keys` distant et de parc, rotation guidée, audit de parc avec drop-in et dérive, et conformité hors-ligne** : génère des paires Ed25519, ECDSA (P-256, P-384, P-521) et RSA aux formats OpenSSH (`openssh-key-v1` avec `bcrypt`), PKCS#8 PEM et PuTTY PPK v3 (`Argon2id` + `aes256-cbc` + `HMAC-SHA-256`), déploie les clés publiques sur les hôtes distants (`ssh-copy-id`, y compris via passerelle SSH, coffre externe et menu contextuel des profils SSH), gère à distance `~/.ssh/authorized_keys` sur une connexion unique (liste, ajout avec options OpenSSH, retrait atomique anti-symlink avec protection contre la suppression de la dernière clé), recherche et révoque sélectivement des clés sur l'ensemble du parc de profils SSH avec export CSV/Markdown (`SshFleetAuthorizedKeysDialog`), effectue une rotation guidée de clé en 6 étapes (génération -> déploiement avec les restrictions de l'ancienne clé, ou arrêt quand elles ne peuvent pas être recopiées sans risque -> vérification isolée avec la nouvelle clé seule -> question sur les autres profils et passerelles qui utilisent l'ancienne clé -> sauvegarde des profils -> retrait atomique anti-symlink de l'ancienne clé), audite les clés OpenSSH, FIDO2 (`sk-*`) et PuTTY PPK v2/v3, gère les identités des agents SSH actifs, audite l'ensemble du parc SSH en lot (**Auditer le parc SSH**, génération de drop-in `sshd_config.d/00-heimdall-hardening.conf`, suivi de dérive par rapport à la base précédente, export HTML/CSV) dans **Audit serveur SSH** et évalue hors-ligne la conformité du parc SSH local (profils, passerelles, certificats, clés d'hôte) avec export CSV. Les gestionnaires `authorized_keys` inspectent les fichiers que le serveur lit réellement : le réglage effectif `AuthorizedKeysFile`, lu par un `sshd -T` sans privilège (jamais `sudo`) quand c'est possible, sinon `~/.ssh/authorized_keys` et `~/.ssh/authorized_keys2`. Les fichiers inspectés sont affichés dans la boîte de dialogue d'un hôte, dans la grille du parc et dans les exports CSV/Markdown, et une révocation n'affirme que ce qu'elle a inspecté. Ajouter une clé déjà présente avec d'autres options propose de remplacer la ligne existante par la ligne restreinte (les anciennes copies présentes dans d'autres fichiers inspectés sont retirées ensuite) ; une ligne qui contient un octet qui n'est pas de l'UTF-8 valide peut être retirée par un "supprimer toutes les lignes avec cette clé" explicite et confirmé ; annuler l'avertissement de dernière clé du parc annule toute la révocation. Les clés fournies par `AuthorizedKeysCommand` ne sont pas inspectées. Un `sshd -T` sans privilège échoue en général (les clés d'hôte et, sous RHEL, la configuration de sshd ne sont lisibles que par root) : pour une connexion non root, le repli sur les fichiers par défaut est donc le cas courant, et les boîtes de dialogue le signalent.
- Heartbeat keepalive SSH (évite les déconnexions dues à TMOUT) ; la remise à zéro côté shell ne part que vers un shell SSH inactif, jamais dans une ligne à moitié tapée, un terminal local ou WinRM, ni un enregistrement de macro
- Vérification TOFU de la clé d'hôte confirmée par l'utilisateur avec épinglage persistant de l'empreinte ; les décisions de confiance sont tranchées *avant* `Connect()` via une sonde de pré-authentification dédiée - le callback `HostKeyReceived` de SSH.NET n'effectue jamais de travail asynchrone ni de dispatch UI
- Application fail-closed de la clé d'hôte pour SSH.NET comme pour le repli Plink, avec `HostKeyUnavailable` lorsqu'une clé de passerelle épinglée ne peut pas être résolue sans retomber sur le cache de PuTTY/Plink
- La réutilisation des tunnels tient compte des adresses, comptes, identifiants enregistrés et préférences d'agent. Une modification de connexion ouvre un nouveau tunnel ; un simple renommage conserve le partage.
- Chaînage de tunnels multi-passerelles avec détection des dépendances circulaires. Les listes de passerelle parente ne proposent que des parents qui laissent chaque chaîne résoluble, avec **Aucune (connexion directe)** en tête ; un enregistrement dont le nouveau parent a entre-temps été transformé en boucle par une autre fenêtre ouverte garde le parent enregistré et nomme la passerelle dans un avertissement
- La boîte de dialogue de passerelle efface un mot de passe ou une phrase secrète de clé enregistrés avec son propre bouton **Effacer**, comme la boîte de dialogue serveur ; un champ vide garde toujours ce qui est enregistré
- **Tester le parcours** depuis le formulaire de création/modification d'une passerelle : afficher tous les parents, tester l'authentification SSH à chaque saut, vérifier éventuellement un port TCP cible et copier un rapport anonymisé avec les durées et les actions à entreprendre. Chaque étape dispose du délai de connexion par saut qu'un vrai tunnel accorde (15 s), et une destination que la réponse SOCKS de la passerelle refuse, ou une réponse illisible, est un échec. Le test utilise les clés d'hôtes de confiance et les autorités de certification approuvées existantes, peut être annulé et ne sauvegarde pas le formulaire ni ne perturbe les tunnels ouverts
- Allocation dynamique du port de tunnel avec nouvelles tentatives bornées en cas de course sur le bind (`AddressAlreadyInUse`)
- Comptage de références des tunnels (les tunnels partagés survivent à la fermeture d'une session isolée, et à l'échec de reconnexion d'un volet scindé)
- Un tunnel Plink dont le plink s'arrête avant d'ouvrir son port (connexion refusée, passerelle injoignable, clé d'hôte changée) échoue aussitôt avec la dernière ligne de plink lui-même au lieu d'attendre la fin de la vérification du port ; un processus plink (tunnel, session interactive ou sonde de clé d'hôte) se termine avec Heimdall, même après un plantage
- Redimensionnement du terminal via la requête SSH window-change (API publique `ShellStream.ChangeWindowSize`, sans réflexion)
- Redirection X11 avec détection automatique du serveur X et démarrage automatique ; quand aucun serveur X n'est disponible, la session le dit dans son texte d'état et se lance sans redirection. Le VcXsrv géré conserve son contrôle d'accès par hôte
- Les collages dans le terminal passent par le chemin de collage propre à xterm (collage encadré quand le shell l'a activé, CR+LF repliés), et toutes les façons de coller (Ctrl+V, Ctrl+Shift+V, Shift+Insert, clic droit, touche Coller) passent par la même garde de collage. La garde retire les séquences qui ouvrent ou ferment un collage encadré, et demande d'abord confirmation pour un texte multiligne, une commande dangereuse ou des caractères de contrôle, que son aperçu écrit sous forme de codes
- Les gestes de copie du terminal suivent le style de Windows Terminal : sélectionner du texte ne le copie plus, et le clic droit ou Ctrl+C copie une sélection que vous avez faite et qui est encore visible à l'écran (la sélection est ensuite effacée) ; sans telle sélection, le clic droit colle et Ctrl+C interrompt le shell comme d'habitude. Ctrl+Shift+C copie toujours ; Ctrl+V, Ctrl+Shift+V et Shift+Insert collent ; Maj+clic droit ouvre le menu Heimdall. Un court indicateur "Copié" apparaît après une copie par clic droit, Ctrl+C ou Ctrl+Shift+C. Dans un programme qui utilise la souris (tmux, vim, htop), sélectionnez avec Maj+glisser : le texte reste sélectionné jusqu'à sa copie, et le clic droit le copie. Le paramètre **Copier le texte dès qu'il est sélectionné** (Paramètres > Terminal, désactivé par défaut, appliqué aux terminaux ouverts après le changement) rétablit l'ancien comportement : sélectionner copie aussitôt, le clic droit colle et Ctrl+C interrompt toujours
- Les liens du terminal ne s'ouvrent qu'avec Ctrl+clic, et seulement vers des adresses `http` et `https`. Le survol d'un hyperlien affiche son adresse réelle, car son texte peut en dire une autre. Dans le lecteur de sessions enregistrées, l'adresse est affichée et rien ne s'ouvre
- Une copie qui n'atteint pas le presse-papiers est signalée à l'écran dans le terminal et dans le lecteur de sessions enregistrées, et une sélection de terminal de plus de 1 Mio est refusée avec un message
- Le PTY s'ouvre à la taille que le terminal a déjà signalée, sur le transport SSH.NET comme sur plink, au lieu de 80x24 jusqu'au premier redimensionnement
- Le repli Plink refuse, avec un message localisé, un profil qui a besoin d'un proxy SOCKS ou d'une redirection distante qu'il ne sait pas fournir, au lieu d'ouvrir une simple redirection locale et d'annoncer un succès
- Un serveur keyboard-interactive qui demande un second facteur après le mot de passe obtient un échec honnête qui nomme la question sans réponse, pas un mot de passe rejeté
- Le mot de passe stocké ne répond jamais à une question qui nomme un code à usage unique, et n'est plus proposé une fois que le serveur l'a accepté comme premier facteur ; dans le terminal intégré, une telle question est posée à l'utilisateur, dans une boîte qui cite le texte assaini du serveur comme étant celui du serveur
- Un hôte qui ne répond pas échoue après le délai de connexion de 15 secondes ; les deux minutes laissées pour répondre à une question commencent une fois que le serveur a répondu
- Des codes d'échec structurés, un par cause, chacun avec un message d'erreur localisé
- Des événements de sécurité typés en cours de session distinguent les attaques sur la clé d'hôte des déconnexions ordinaires et suppriment la reconnexion automatique SSH en cas de signal MITM
- Surcouche de reconnexion automatique en cas de déconnexion inattendue (SSH et RDP)
- Dans les volets scindés et les onglets de connexion rapide, les tentatives de reconnexion automatique SSH s'arrêtent au premier échec qu'un nouvel essai ne peut pas lever : alerte sur la clé ou le certificat d'hôte, authentification refusée ou refus de configuration
- La reconnexion automatique SSH opt-in n'ouvre jamais d'elle-même une invite d'authentification, de confirmation d'agent, de clé d'hôte ou de commandes post-connexion (commande de démarrage, `SetEnv`, étapes, redirection distante d'un profil non approuvé) : quand l'une est nécessaire, la chaîne s'arrête, l'onglet dit laquelle (une clé d'hôte modifiée est nommée comme telle) et **Reconnecter** la pose de façon interactive ; le volet compagnon SFTP et les onglets de connexion rapide suivent la même règle. Une exception : dans un volet scindé (un terminal qui partage son onglet avec une autre session, ou qui a été échangé avec son panneau SFTP), des étapes post-connexion non approuvées n'arrêtent pas la tentative ; le volet se reconnecte sans les lancer et la barre d'état le dit. Un terminal qui n'a que son propre panneau SFTP à côté de lui se comporte comme un onglet normal : les tentatives s'arrêtent et **Reconnecter** pose la question. Dans un volet scindé, une vérification Windows Hello refusée ou annulée arrête aussi les tentatives automatiques
- Le compteur de tentatives de la reconnexion automatique SSH ne repart de zéro qu'une fois que la session a atteint le shell distant (première sortie du shell pour le client intégré et Plink, première touche tapée pour OpenSSH natif et Telnet) : une série d'échecs qui n'y arrive jamais s'arrête après le nombre de tentatives réglé, dans les onglets, les onglets de connexion rapide, Telnet et les volets scindés
- Le plantage ou le redémarrage d'un processus auxiliaire GPU ou utilitaire de WebView2 (réinitialisation du pilote graphique, changement d'affichage) laisse tourner les terminaux ouverts ; seule la perte du processus navigateur ou de rendu déclenche le repli, et la transcription et les étapes d'attente des macros continuent sur la connexion qui reste derrière
- **Copier la sortie, secrets masqués** (Ctrl+Shift+M, menu de l'onglet de session, palette Ctrl+K) : lit le texte d'une session SSH, Telnet, WinRM ou shell local (4 derniers Mio de l'historique), masque clés privées, en-têtes d'autorisation, identifiants d'URL, mots de passe de ligne de commande et d'invite, secrets clé-valeur et jetons AWS, GitHub, Slack et JWT sous la forme `[masked:<rule-id>]`, et affiche un aperçu avec le compte par règle et un pseudonyme stable optionnel pour les adresses IPv4 et les noms d'hôte. Ne copie qu'au clic sur **Copier** ; fonctionne hors ligne, n'écrit rien sur le disque, refuse de copier si une règle dépasse son délai ; les journaux de session ne sont pas masqués
- **Enregistrer la sélection dans la bibliothèque de commandes** (Ctrl+Shift+L, ou Maj+clic droit) : ouvre l'éditeur de la Command Library prérempli avec la commande sélectionnée (voir Command Library, **Capturer une commande**) ; un clic droit simple copie une sélection visible, ou colle s'il n'y en a pas (voir les gestes de copie ci-dessus)

### VNC
- Visionneuse VNC embarquée via noVNC + WebView2
- Proxy WebSocket vers TCP pour une intégration transparente
- Synchronisation du presse-papiers, modes de mise à l'échelle, mode lecture seule
- Un serveur qui demande un nom d'utilisateur (Partage d'écran macOS, VeNCrypt Plain et équivalents) ou un mot de passe que le profil ne contient pas met fin à la tentative avec un message qui dit lequel, au lieu de rester sur Connexion ; Heimdall n'enregistre pas de nom d'utilisateur VNC
- Une session VNC ouverte empêche la mise en veille de la machine, comme les autres sessions embarquées
- Déploiement portable de WebView2 (Fixed Version Runtime embarqué pour les serveurs isolés)

### Web
- Consoles web (iLO, iDRAC, commutateurs, pages d'administration de NAS) comme entrées de l'arbre, dans les mêmes dossiers et la même barre d'onglets que les autres sessions
- L'adresse est construite à partir de l'hôte et du port du profil, plus HTTPS ou HTTP et un chemin facultatif : l'arbre, la recherche, le contrôle de disponibilité et les outils externes lisent le même hôte que pour les autres types
- Rendu par WebView2 dans un seul profil de navigateur partagé par tous les onglets web et conservé dans le dossier de données : une connexion faite dans un onglet vaut pour les autres et survit à un redémarrage
- Un certificat que le système ne reconnaît pas (console auto-signée) est présenté avec son empreinte, puis accepté une fois ou durablement, par hôte et port, comme pour FTPS ; un certificat qui change est redemandé avec un avertissement, et Entrée ne l'accepte pas. `Paramètres > Sécurité` liste les certificats approuvés durablement, avec une recherche, et permet d'en oublier un : la visite suivante repose la question, dans tous les onglets ouverts
- Un compte enregistré répond à la demande de connexion du navigateur (Basic, NTLM) sur l'hôte du profil seulement, une fois par onglet ; les formulaires de connexion dans la page ne sont pas remplis. Avec le fournisseur d'identifiants activé, un profil qui indique un utilisateur sans mot de passe enregistré le reçoit du fournisseur
- La navigation est limitée aux adresses web, dans la page comme dans ses cadres : les liens file:, de script et de protocole personnalisé sont refusés, et une fenêtre surgissante s'ouvre dans le même onglet sous les mêmes règles
- Une console qui répond par une erreur HTTP, ou un lien qui échoue après le chargement de la console, laisse la session ouverte : seul l'échec à joindre la console y met fin
- **Ouvrir avec un programme externe**, par profil, pour une console qu'aucun moteur actuel n'accepte (un ancien iLO) : le programme, ou le navigateur par défaut si aucun n'est indiqué, reçoit l'adresse avec {Url}, {Host} et {Port} ; les interpréteurs de commandes sont refusés, et un profil importé qui indique un programme demande confirmation avant de le lancer, comme un profil de shell local, dans une question qui énumère tout ce que le profil lancerait et dont la réponse par défaut est "Ne pas exécuter"
- **Par une passerelle SSH** : le tunnel de la passerelle ouvre un proxy SOCKS et l'onglet de la console passe par lui avec le vrai nom de la console : son certificat, son épinglage, ses redirections et un nom que seul le réseau d'administration résout fonctionnent. Toutes les consoles derrière une même passerelle partagent un tunnel, libéré à la fermeture du dernier onglet ; chaque passerelle a son propre profil de navigateur, donc une connexion faite en direct n'est pas partagée avec la même console atteinte par une passerelle. L'ouverture externe par une passerelle est refusée, le programme externe ne passerait pas par le tunnel
- Un bouton dans l'en-tête de l'onglet, et un autre sur le panneau affiché quand une console ne se charge pas, ouvre la page courante à l'extérieur avec le programme du profil ou le navigateur par défaut : la porte de sortie pour une console que le moteur intégré affiche mal ou refuse, comme un ancien iLO en TLS 1.0. Absent derrière une passerelle, où il ne pourrait pas joindre la console
- Une console s'ouvre au zoom où elle a été laissée, gardé par profil
- Quand les sondes en arrière-plan sont actives (désactivées par défaut), la pastille d'accessibilité demande la page racine de la console au lieu de seulement ouvrir son port : une erreur serveur (5xx) la marque injoignable avec son code dans l'infobulle, une poignée de main que le système refuse la laisse joignable avec sa raison
- Les connexions HTTP et HTTPS de mRemoteNG s'importent comme profils web, avec leur schéma, leur port et leur nom d'utilisateur

### Telnet
- Telnet TCP brut avec négociation IAC
- Prise en charge de la sous-négociation NAWS (taille de fenêtre)
- Rendu dans le même terminal xterm.js que SSH
- Authentification par nom d'utilisateur/mot de passe, avertissement de sécurité sur le transport en clair

### Navigateur SFTP
- Panneau de navigation de fichiers embarqué avec arborescence de répertoires et liste de fichiers
- **Ouverture automatique en compagnon** : s'ouvre automatiquement à côté d'une session SSH sous forme de split vertical (conditionné par un réglage) dont le volet SFTP prend une part configurable de la largeur (1/3 par défaut, le terminal garde donc 2/3 ; de 25 à 80 pour cent ; s'applique aux nouvelles sessions). La reconnexion du volet SFTP reste circonscrite au volet, si bien que le terminal SSH voisin et son historique sont préservés ; un keepalive SSH maintient en vie les sessions SFTP inactives. Le compagnon SFTP réutilise le `SshClient` de la session SSH active pour les canaux exec (`SharedSshClientExecCommandRunner`), avec une connexion séparée quand le serveur n'autorise qu'une session par connexion (`MaxSessions 1`), reprend la confiance de clé d'hôte pré-résolue sans sonde redondante (`PreResolvedHostKeyVerifier`, tout en continuant d'appliquer `@revoked`) et prend en charge les invites 2FA keyboard-interactive
- **Suivre le répertoire SSH** (optionnel) : le compagnon peut suivre le répertoire courant du terminal SSH via la séquence d'échappement OSC 7, avec une bascule par volet (au mieux ; inerte sur les shells qui n'émettent pas OSC 7)
- Deux modes d'édition : éditeur AvalonEdit intégré OU éditeur externe avec téléversement automatique à l'enregistrement (les échecs de téléversement transitoires sont réessayés ; un refus qu'aucune nouvelle tentative ne peut changer est signalé une fois et retenté au prochain enregistrement). L'éditeur externe choisi dans les réglages sert aussi aux fichiers distants, et un interpréteur de commandes est refusé comme éditeur. Fermer un volet pendant qu'un fichier est ouvert dans un éditeur externe demande d'abord confirmation, avec une question plus forte quand un enregistrement n'a pas été envoyé. Un enregistrement qui n'a jamais atteint le serveur est conservé chiffré dans **Modifications récupérées** et proposé au lancement suivant (un fichier de plus de 32 Mio reste une copie locale marquée pendant 7 jours) ; une copie dont l'éditeur peut encore être ouvert à la fin de sa session reste marquée 7 jours ; et tant que Heimdall tourne, un enregistrement fait dans une fenêtre d'éditeur dont la copie a déjà été libérée (volet reconnecté ou fermé, espace de travail verrouillé, fichier rouvert) est lui aussi conservé dans les modifications récupérées, sans jamais être envoyé au serveur. Rouvrir un fichier qui a une copie antérieure non envoyée le signale une fois
- L'éditeur intégré ouvre un fichier qui n'est pas de l'UTF-8 valide en Latin-1 et le dit, et demande avant de l'enregistrer en UTF-8 quand le texte contient des caractères que Latin-1 ne peut pas contenir ; Ctrl+S enregistre, Ctrl+W ferme ; le volet d'éditeur local demande avant de se fermer sur du texte non enregistré
- **Modifications récupérées** : le texte non enregistré de l'éditeur intégré d'un volet fermé sans votre accord (reconnexion, verrouillage de l'espace de travail, sortie de l'application, déconnexion ou arrêt de Windows) est conservé 7 jours, chiffré pour votre compte Windows. **Modifications récupérées...** dans le menu de la barre latérale, ou **Ouvrir les modifications récupérées** dans la palette de commandes, le liste avec un aperçu en lecture seule, **Enregistrer sous...** et **Supprimer** ; les modifications conservées par une sortie de l'application ou un verrouillage sont proposées une fois au démarrage suivant
- Les entrées dont Heimdall refuse d'afficher le nom (une barre oblique inverse ou un caractère de contrôle, par exemple) sont comptées dans la barre d'état sous la forme "N entrées non affichées", listes en root comprises, et un dossier qui ne contient que de telles entrées le dit. Une opération qui laisse quelque chose de côté (des noms refusés pendant un collage, un transfert ou une suppression) se termine par une icône et une couleur d'avertissement dans la barre d'état, qui restent jusqu'à l'opération suivante
- Les téléchargements (SFTP, FTP et sudo) reçoivent la date de modification listée par le serveur ; les dossiers, et une date inconnue, antérieure à 1970 ou dans le futur, gardent l'heure du téléchargement. Sur un serveur FTP sans MLSD, la date n'est précise qu'autant que sa liste
- **Mode sudo "Parcourir en root"** : une bascule dans la barre d'outils liste les répertoires avec GNU find et des champs séparés par NUL via SSH, suit un lien symbolique donné comme répertoire à lister, et affiche les propriétaires par leur nom. Les noms contenant une flèche sont préservés ; les noms dangereux sont exclus
- **Repli sudo complet** sur toutes les opérations : téléversement (préparation privée et publication atomique), téléchargement (une lecture en root qui ne suit pas un lien symbolique), édition, chmod (en root jamais à travers un lien symbolique : un lien ou un fichier spécial est refusé ; GNU coreutils requis), renommage, suppression, mkdir - déclenché uniquement quand le serveur refuse l'opération faute de permission. Un réglage décide de la suite : **Demander d'abord** (par défaut : une question par action, transfert ou session d'édition, qui refuse par défaut), **Automatique (sans question)** (root sans question, une suppression demande toujours) ou **Jamais**. Une valeur `SftpSudoFallbackMax` sous `HKLM\Software\Policies\Heimdall` peut le plafonner ; le plus strict s'applique. La connexion privilégiée peut être annulée, et chaque commande privilégiée est bornée (dix minutes, plus un temps proportionnel aux données transportées)
- **Badge d'activité root** : dès le premier acte qu'un volet exécute via sudo, listage compris, un badge "root" apparaît après la bascule sudo et reste jusqu'à la fermeture du volet. Son nombre compte les opérations tentées en tant que root, y compris celles qui ont échoué ; sa liste montre les 20 dernières avec leur résultat et leur heure, et les listages de dossiers en root sur une ligne
- Les transferts remplacent un fichier uniquement après un choix explicite. Les nouvelles destinations et les noms automatiques refusent les collisions tardives. Un nouveau fichier est validé par le transport lui-même : en SFTP par le renommage propre au protocole, qui refuse un nom existant et n'exige aucun canal de commandes SSH (les comptes `internal-sftp`, Windows OpenSSH et les passerelles SFTP fonctionnent donc) ; en FTP par une vérification du nom juste avant le déplacement final, qui laisse une course résiduelle que FTP ne peut pas fermer
- Les remplacements SFTP conservent le GID POSIX et les bits de permission ; un GID non reproductible fait refuser le remplacement. Un fichier distant remplacé est daté de l'heure de l'écriture, pour les envois comme pour les enregistrements. Fermer le volet annule aussi les ouvertures d'éditeur externe encore en cours de téléchargement
- Les sessions d'édition sudo mettent en cache le vérificateur de clé d'hôte épinglée, détectent une rotation de clé en cours d'édition, suivent les tâches de téléversement et nettoient les fichiers temporaires même lorsque l'écriture privilégiée échoue
- Téléversement et téléchargement par glisser-déposer
- **Couper / Copier / Coller / Dupliquer** avec gestion non destructive des collisions en SFTP ; la copie côté serveur (clé d'hôte épinglée) réserve la destination de manière exclusive, prépare sous `umask 077`, ne nettoie jamais que ce qu'elle a créé elle-même, ne crée jamais de lien dans un répertoire, et est journalisée comme une opération unique. La copie côté serveur est refusée dès qu'une telle réservation est impossible : toujours en FTP, et en SFTP quand la commande côté serveur n'est pas utilisable
- **Téléversement récursif de dossiers** et dépôt directement sur une ligne de dossier
- **Collage inter-volets** entre deux navigateurs de fichiers, sur le même serveur ou entre serveurs
- **Coller depuis l'Explorateur** : téléverse les fichiers/dossiers présents dans le presse-papiers Windows (CF_HDROP) vers le répertoire courant ; Ctrl+V colle ce qui a été copié en dernier, les éléments distants ou les fichiers de l'Explorateur
- Opérations de fichiers SFTP/FTP journalisées (download / upload / mkdir / delete / rename / copy / chmod)
- Boîte de dialogue chmod avec les bits setuid, setgid et sticky (quatre chiffres octaux), favoris de chemins conservés par serveur et partagés par les volets ouverts dessus, filtre sur le nom de fichier
- Les conflits de téléversement sont inventoriés avant le premier octet : une destination qui ne peut pas être listée refuse le lot (un dossier que le compte ne peut pas lister est d'abord listé en root, selon le réglage du repli sudo), et les noms se comparent sans tenir compte de la casse sauf si le serveur liste deux noms qui n'en diffèrent que par elle
- Un clic droit sélectionne la ligne sous le pointeur avant l'ouverture de son menu ; les raccourcis du navigateur restent muets quand une zone de texte a le focus ou que l'éditeur intégré est ouvert

### Navigateur FTP
- Client FTP/FTPS appuyé sur les API asynchrones de FluentFTP
- Réutilise l'intégralité de l'interface du navigateur SFTP via l'interface `IRemoteBrowser`
- Mode passif configurable et prise en charge SSL/TLS (FTPS)
- Les connexions FTP en clair, anonymes comprises, font remonter un avertissement non bloquant dans la zone d'état de la session ; le FTPS ne négocie que TLS 1.2 ou 1.3
- Le certificat FTPS est demandé à la première utilisation puis épinglé ; un certificat qui a changé est refusé sans invite tant que celui enregistré n'est pas oublié dans `Paramètres > Sécurité > Certificats FTPS`, et une épingle validée par le système est refusée quand son statut de révocation ne peut plus être vérifié ; un certificat approuvé pour une seule session n'y figure pas et s'oublie en redémarrant Heimdall
- La validation de l'hôte et du port est identique à celle des gestionnaires SSH/SFTP
- L'analyse des listages de répertoires est déléguée à FluentFTP pour couvrir les variantes de serveurs
- Les fichiers et les dossiers peuvent être renommés et déplacés. Un renommage vers un nom déjà pris est refusé, un déplacement prend un nom libre, et un dossier ne peut pas être déplacé dans lui-même. Une suppression retire un lien que le serveur liste comme tel sans toucher à sa cible, et un couper vers un serveur SFTP ne retire de la source que ce qui a été copié : depuis une source SFTP, un fichier qui arrive pendant le couper, ou qui change (taille ou date de modification) avant que vienne son tour d'être supprimé, reste, avec son dossier, et le volet le signale
- Un nom que FTP ne peut pas transmettre tel quel (une espace à la fin, `%`, `;`, `|`, `..`, une barre oblique inverse et, sur un serveur qui n'annonce pas UTF8, un accent ou tout autre caractère hors ASCII) est refusé avec une explication, au lieu d'être envoyé sous un autre nom. Un téléchargement de dossier ou un collage vers un autre serveur peut encore s'arrêter sur un tel nom, et garde ce qui est déjà copié

### Citrix
- Intégration StoreBrowse pour les applications et bureaux publiés
- Prise en charge de l'authentification SSO (Kerberos)
- Onglets de session embarqués avec la même ergonomie que RDP
- Fermer une session, ou Terminer, n'arrête jamais un processus Citrix Workspace que partagent d'autres applications publiées : seule la fenêtre propre à la session reçoit une demande de fermeture

### WinRM (PowerShell Remoting)
- Sessions PowerShell distantes via WinRM / PS-Remoting natif - les connexions directes ne nécessitent aucun SSH
- Terminal interactif embarqué : un `pwsh.exe` local (PowerShell 7+, détecté automatiquement) ou `powershell.exe` (repli 5.1) est hébergé dans un ConPTY et exécute `Enter-PSSession`, en réutilisant la vue terminal du Shell local
- Transports HTTP (5985) et HTTPS (5986) avec une bascule `Use SSL` et un port par défaut dynamique ; validation complète du certificat TLS par défaut
- Deux modes d'identité : un identifiant stocké explicite (chiffré DPAPI) ou l'identité Windows courante (SSO Kerberos, aucun secret stocké)
- Authentification `Negotiate` (Kerberos avec repli NTLM)
- En mode identifiant, le mot de passe est injecté par un script d'amorçage auto-supprimé et restreint par ACL - aucun texte en clair sur disque ni dans l'historique PowerShell. Le mot de passe protégé par DPAPI passe par un fichier distinct que le script lit et supprime en premier : la journalisation des blocs de script ne l'enregistre jamais
- Une connexion refusée, un `exit` dans la session distante ou une connexion perdue met fin à l'hôte PowerShell local au lieu de laisser une invite locale dans l'onglet distant ; une stratégie d'exécution qui refuse le script de connexion, un coffre verrouillé, un identifiant indisponible et un terminal qui ne démarre pas ont chacun leur propre message localisé
- Une vérification préalable du transport (joignabilité TCP + handshake TLS) fait remonter des erreurs claires et localisées avant le lancement de la session, sur les connexions directes (à travers une passerelle, elle n'atteindrait que l'extrémité locale du tunnel : elle est donc sautée)
- Les profils importés ne transportent jamais l'abandon de la validation du certificat TLS ; la boîte de dialogue du profil vérifie le nom d'utilisateur WinRM à l'enregistrement
- Routage optionnel via une passerelle SSH : une session WinRM peut être tunnelisée à travers un bastion SSH, comme RDP et SSH. À travers le tunnel, le transport WinRM est uniquement HTTP (authentification NTLM) ; les connexions WinRM directes ne sont pas affectées.
- Limitation connue des passerelles : certains environnements acceptent le tunnel au niveau TCP mais la cible (ou un équipement intermédiaire) ferme l'échange HTTP WinRM - diagnostiqué comme environnemental, non imputable à Heimdall. Voir [docs/fr/winrm-gateway-12152-diagnostic.md](winrm-gateway-12152-diagnostic.md).

### Shell local
- PowerShell, cmd, bash ou shell personnalisé embarqué via ConPTY
- Mode d'élévation configurable : **Auto** (gsudo `--direct` avec repli), **gsudo**, **Runas** (fenêtre externe) ou **None**
- Compatible avec les gestionnaires de privilèges de poste (AdminByRequest, CyberArk, BeyondTrust) via l'option `--direct` et le repli runas
- Navigateur de fichiers local côte à côte avec synchronisation du cd et éditeur AvalonEdit embarqué
- Variables d'environnement HEIMDALL_* injectées pour le scripting contextuel

### Diffusion Multi-Exec
- Envoie les frappes clavier simultanément à plusieurs panneaux de terminal ouverts : ce que vous tapez une fois les atteint tous
- L'unité est le **panneau**, pas l'onglet : les deux moitiés d'un split reçoivent
- Trois portées, que l'on fait défiler depuis la barre d'état : **Onglet actuel**, **Tous les onglets** et **Panneaux sélectionnés**
- **Tous les onglets** demande confirmation avant de démarrer, parce qu'il atteint des terminaux que vous ne regardez pas ; **Onglet actuel** démarre sans rien demander. Dans toutes les portées, un texte multiligne ou dangereux collé pendant la diffusion demande une confirmation de plus avant d'atteindre les autres panneaux ; appuyer sur Entrée n'en demande pas
- **Panneaux sélectionnés** est un sous-ensemble explicite : cochez les panneaux depuis le terminal lui-même ou depuis la barre d'onglets, et une sélection vide n'atteint rien plutôt que de retomber sur une portée plus large
- La portée choisie est mémorisée d'une exécution à l'autre
- Indicateurs visuels : bordure colorée et badge BROADCAST sur les terminaux destinataires, plus un marqueur dans la barre d'onglets pendant le choix d'un sous-ensemble
- Les surfaces non-terminal (RDP, VNC, SFTP, FTP, Citrix) ne sont jamais ciblées, et le panneau dans lequel vous tapez ne reçoit jamais sa propre saisie en retour

### Command Library
Un catalogue de commandes prêtes à l'emploi, avec variantes Windows et Linux, modèles de
paramètres et un générateur qui produit la commande finale à votre place.

**Trouver une commande**
- Recherche plein texte avec classement par pertinence sur les titres, les tags, les descriptions et le texte des commandes
- Filtres par catégorie, tag, plateforme et niveau de risque ; chaque filtre conserve sa sélection après un rechargement de la bibliothèque
- Favoris, et badge de risque par action (info, run, dangereux)
- Chaque ligne montre la commande elle-même sous son titre, en police à chasse fixe sur une seule ligne : le modèle sur lequel la ligne s'ouvre avec le filtre de plateforme courant (Windows sauf si le filtre est Linux, ou le seul modèle disponible), coupé à 96 caractères comme les aperçus d'extraits de la palette de commandes
- Ouverte depuis une session, la bibliothèque démarre avec le filtre de plateforme de cette session. Un profil peut déclarer le système d'exploitation de sa machine distante (onglet Général, **Système d'exploitation distant**) : Windows ou Linux est alors pris tel quel, et Automatique garde la déduction tirée du protocole (SSH pour Linux ; RDP, WinRM et Local pour Windows). Les étapes post-connexion liées à la bibliothèque et leur sélecteur suivent la même déclaration, si bien qu'une connexion SSH vers un serveur Windows OpenSSH reçoit le modèle Windows

- Les actions livrées et leurs catégories s'affichent dans la langue de l'interface, et un changement de langue recharge la bibliothèque en gardant l'action sélectionnée. Le catalogue est rédigé en anglais avec une traduction française et une traduction espagnole à côté. Le français couvre tous les champs ; l'espagnol couvre le titre et la description de chaque action, et affiche les notes et les descriptions d'exemples en anglais
- Les actions livrées suivent la version installée : quand une mise à jour modifie le catalogue, les actions livrées sont remplacées au lancement suivant, tandis que vos propres actions, les favoris et l'historique des actions toujours livrées sont conservés

**Construire la commande**
- Paramètres typés : texte, entier, nombre, lettre de lecteur, booléen, nom d'hôte, adresse IP, chemin, et **choice** (un jeu fixe de valeurs proposé en liste déroulante)
- Un paramètre choice n'accepte que ce qu'il propose, la correspondance ignorant la casse et les espaces autour ; savoir si une valeur peut être absente reste du ressort de l'indicateur Requis du paramètre
- L'éditeur signale quand le motif de commande et les paramètres déclarés divergent : un `{placeholder}` sans paramètre, ou un paramètre que le motif n'utilise jamais. Il avertit et ne bloque jamais, parce que les accolades sont de la ponctuation shell ordinaire
- Aperçu en direct de la commande générée, avec échappement shell appliqué aux valeurs substituées
- Une valeur qu'aucun shell ne lit de façon particulière (`8080`, `/var/log/syslog`, `id_ed25519`) entre sans guillemets, si bien que `--add-port={port}/{protocol}` donne `--add-port=8080/tcp` ; tout ce qui contient une espace, un guillemet ou un caractère shell garde ses guillemets
- Un paramètre facultatif laissé vide est retiré de la commande, avec l'espace qu'il laisse, au lieu d'être passé comme un argument vide `''` ; un paramètre requis laissé vide reste refusé
- Les commandes générées vont jusqu'à 4 096 caractères, à partir de motifs jusqu'à 4 000 caractères et de valeurs de paramètre jusqu'à 1 024
- Ouverte depuis une session, la bibliothèque préremplit un paramètre d'hôte avec l'hôte de la session et un paramètre d'utilisateur (`user`, `username`, `login`, `account`, `samaccountname`) avec le nom d'utilisateur de la session ; la valeur par défaut du paramètre est conservée quand la session n'a pas d'utilisateur

**L'exécuter**
- Copier dans le presse-papiers, ou envoyer vers le terminal de la session depuis laquelle la bibliothèque a été ouverte
- **Insérer** (`Maj+Entrée`), entre Copier et Envoyer, tape la commande à l'invite de ce terminal sans l'exécuter, pour que vous puissiez la relire, la modifier et appuyer vous-même sur Entrée. Rien ne s'exécute, donc la confirmation des commandes dangereuses n'est jamais demandée ; un saut de ligne dans la commande devient une espace, et l'historique l'enregistre comme copiée, pas envoyée
- Les commandes marquées dangereuses demandent confirmation avant envoi
- **Envoyer vers plusieurs terminaux ouverts** : cochez les terminaux dans un panneau à côté du bouton Envoyer et la même commande part vers chacun. Elle atteint des terminaux déjà ouverts et n'en connecte jamais aucun ; tous reçoivent le même texte ; une seule confirmation nomme combien vont recevoir, quel que soit le risque déclaré de l'action ; et un terminal qui refuse n'arrête pas les autres : le résumé nomme ceux qui n'ont pas reçu
- Clavier : `Entrée` copie, `Maj+Entrée` insère, `Ctrl+Entrée` envoie, `Ctrl+D` duplique l'action sélectionnée

**Capturer une commande**
- Sélectionnez une commande dans un terminal (SSH, Telnet, WinRM ou shell local) et appuyez sur `Ctrl+Shift+L`, ou faites Maj+clic droit et choisissez **Enregistrer la sélection dans la bibliothèque de commandes** ; l'entrée est grisée quand rien n'est sélectionné, et un clic droit simple copie une sélection visible, ou colle s'il n'y en a pas
- L'éditeur d'une nouvelle action s'ouvre, dans l'onglet de bibliothèque déjà ouvert s'il y en a un, prérempli à partir de la sélection : la commande va dans le motif de la plateforme de la session (Windows pour les sessions Local, RDP et WinRM ou une machine distante déclarée Windows, Linux sinon), le risque part de Run, le tag est le protocole, la catégorie est celle de la dernière action que vous avez créée pendant cette session, et le titre vous est laissé
- Une sélection sur plusieurs lignes devient une seule ligne, ses lignes reliées par ` ; ` pour Windows et ` && ` pour Linux, à relire avant d'enregistrer
- Annuler laisse la bibliothèque sur sa liste ; Enregistrer ajoute l'action et la sélectionne. Une capture n'écrit rien dans l'historique

**Disposition**
- Le générateur, l'historique et les runbooks se partagent le bas de l'outil, un à la fois, et la liste au-dessus garde toujours la place de deux lignes : dans une fenêtre basse, le panneau ouvert défile au lieu de pousser la liste ou la barre Copier / Envoyer au terminal hors de vue
- Faites glisser la poignée au-dessus du panneau ouvert pour choisir sa hauteur, ou donnez le focus à la poignée et utilisez les flèches Haut et Bas ; la hauteur est commune aux trois panneaux et retenue d'un lancement à l'autre. Double-cliquez sur la poignée pour revenir à la hauteur automatique

**Historique**
- Chaque commande copiée ou envoyée est enregistrée avec son titre, sa catégorie et son horodatage, l'hôte de la session depuis laquelle la bibliothèque a été ouverte, et le fait qu'elle a été envoyée ou seulement copiée
- Une case **Cet hôte uniquement** en haut du panneau, cochée par défaut quand la bibliothèque appartient à une session, ne montre que ce qui est parti vers cet hôte ; elle garde son état quand le panneau se recharge
- Envoyée signifie que le texte a atteint le terminal, pas qu'il a réussi : un terminal ne renvoie rien, aucun code de sortie n'est donc enregistré
- La commande elle-même et les valeurs de ses paramètres sont chiffrées avant d'atteindre la base, sous le coffre à mot de passe maître quand il est configuré et via DPAPI sinon
- Rejouez une commande passée dans le générateur, avec ses paramètres
- Rien n'est enregistré coffre verrouillé, et les lignes sont purgées au-delà de 90 jours

**Runbooks**
- Un runbook enchaîne les étapes que vous enverriez sinon une à une à chaque incident, par exemple état, journaux, redémarrage, état. Le bouton **Runbooks** de l'en-tête ouvre un panneau qui liste vos runbooks avec leur nombre d'étapes et leur dernière exécution, avec Nouveau, Modifier, Dupliquer, Supprimer et Exécuter
- Une étape est soit une action de la bibliothèque avec une valeur pour chacun de ses paramètres, soit une commande saisie telle quelle avec la plateforme pour laquelle elle est écrite. Une étape d'action s'ouvre sur le modèle qui convient à la session à laquelle appartient la bibliothèque : Linux en SSH, Windows en RDP, ou ce que déclare le profil
- **Variables** : un runbook déclare des variables avec des valeurs par défaut, et une valeur de paramètre écrite `{{nom}}` prend la valeur de cette variable. Les valeurs sont demandées une fois, au début de l'exécution, et une variable nommée comme un hôte ou un utilisateur part du nom d'hôte ou d'utilisateur de la session. Un `{{nom}}` qui ne correspond à aucune variable est laissé tel quel, et l'étape le signale au lieu de l'envoyer. Seules les valeurs des étapes d'action sont substituées ; une commande littérale est envoyée telle que saisie, et rien d'autre n'est interprété
- **L'exécution est manuelle, étape par étape** : le panneau montre chaque étape avec son état (en attente, envoyée, insérée, copiée, passée, non envoyée), la commande en cours dans une zone en lecture seule, et **Envoyer au terminal**, **Insérer**, **Copier**, **Passer** et **Arrêter**. Un terminal ne renvoie aucun code de sortie : Heimdall ne peut pas savoir qu'une étape a échoué. Vous lisez la sortie, puis envoyez l'étape suivante ou appuyez sur Arrêter. Le mode d'échec enregistré avec un runbook (arrêter l'exécution, ou continuer) est affiché pour rappeler quoi faire, il n'est pas appliqué
- Envoyer demande la confirmation des commandes dangereuses pour une action dangereuse, et toujours pour une étape littérale, qui a contourné les contrôles du générateur ; Insérer ne demande jamais, comme dans le générateur. Envoyer et Insérer exigent un terminal dans l'onglet ; sans terminal, Copier fait avancer l'exécution
- Chaque étape envoyée depuis une action de la bibliothèque est enregistrée dans l'historique comme envoyée, pour l'hôte de la session ; une étape insérée ou copiée est enregistrée comme copiée. Une étape littérale n'est pas enregistrée, car une ligne d'historique appartient à une action
- Les runbooks sont vos propres données : aucun n'est livré avec Heimdall

**Partager**
- L'export demande d'abord ce que le fichier doit contenir : **Mes actions** (par défaut : les actions que vous avez créées ou importées, et vos runbooks), **Filtre actuel** (ce que la liste montre, recherche comprise) ou **Tout** (le catalogue fourni compris) ; l'avertissement sur les secrets des champs libres suit ce choix
- Un import fusionne les runbooks qu'il contient selon leur identité, comme pour les actions : celui que vous avez déjà est mis à jour, un nouveau est ajouté. La synchronisation Git transporte aussi les runbooks, avec leurs variables et leurs valeurs de paramètres
- Import et export en JSON, et synchronisation Git pour une bibliothèque d'équipe ; **Synchroniser au démarrage** s'exécute une fois après le déverrouillage du coffre, et un échec est signalé dans la barre d'état
- Après une synchronisation, la barre de titre de la bibliothèque indique combien de vos actions ont été gardées en local parce que votre copie était plus récente que celle du dépôt ; leurs titres figurent dans son info-bulle et dans le résumé de la synchronisation
- Le nom et l'adresse e-mail d'auteur de la synchronisation Git partent de votre identité `git config --global` quand Git est installé et que les champs portent encore leurs valeurs par défaut ; rien n'est écrit avant que vous enregistriez
- Les actions issues d'un import voient leur niveau de risque et leur plateforme ramenés à des valeurs connues : un niveau non reconnu est traité comme dangereux plutôt qu'anodin
- Un export conserve le texte anglais de chaque action avec ses traductions ; un export pris avant la localisation des catégories s'importe dans les catégories actuelles
- **Pack d'allègement pour poste de travail** : 72 actions qui épurent un poste Windows personnel (applications du Store, Edge, OneDrive, télémétrie, réglages de performances) sont livrées à part du catalogue, dans `data/packs/windows-workstation-debloat.json` du dossier d'installation. Importez ce fichier avec le bouton Importer de la bibliothèque si vous les voulez. Elles visent un poste de travail, pas un serveur ; elles arrivent comme vos propres actions, que vous pouvez donc modifier et exporter ; et leur texte est rédigé en anglais avec une traduction française et une traduction espagnole, notes et descriptions d'exemples comprises, qui suit la langue de la bibliothèque. Toutes se génèrent, le plus long script compris

### Connexion rapide (Ctrl+K)
- Palette de commandes pour des connexions ponctuelles sans enregistrer de profil de serveur
- Prend en charge le format `user@host:port` avec préfixe de protocole optionnel
- La saisie d'une simple IP ou d'un nom d'hôte propose automatiquement des connexions SSH et RDP, l'ordre étant orienté par l'historique propre à l'hôte (dernier protocole utilisé en tête)
- Sert également de sélecteur de serveur et d'outil pour les splits (la recherche approximative passe à l'échelle quelle que soit la taille de l'inventaire)
- Rendue sous forme de `Popup` WPF (HWND propre) afin de s'afficher au-dessus des surfaces ActiveX RDP/VNC
- Avec une requête vide, la vue fait remonter en tête des suggestions les serveurs dont l'hôte apparaît dans le journal des connexions récentes : se reconnecter à une machine récemment utilisée tient en un Ctrl+K + Entrée
- Exécute les snippets de la Command Library directement depuis la palette : ouvrez un snippet pour voir sa description, ses badges de risque et de plateforme, ses notes, ses exemples (copier ou envoyer) et ses liens de documentation ; renseignez les paramètres du modèle en ligne avec un aperçu de commande en direct ; les termes recherchés sont surlignés dans les résultats, et le détail est accessible au clavier et aux lecteurs d'écran (v2026.061602)

### Panneau des tunnels
- Panneau latéral rétractable listant tous les tunnels SSH actifs
- Affichage en temps réel de l'état (`Active`, `Reconnecting`, `Degraded`, `Stopped`), du compteur de connexions redirigées (`TotalConnections`), de l'adresse d'écoute locale et du port (le port seul pour `127.0.0.1` par défaut et pour une redirection distante), de la cible distante et de la route de passerelles, y compris pendant une reconnexion ou une dégradation
- Prise en charge des tunnels manuels locaux (`-L`), dynamiques SOCKS5 (`-D`) et distants (`-R`), avec reconnexion automatique opt-in à backoff borné (`TunnelAutoReconnectMaxAttempts` 1-20, interruption fail-closed sur échec de clé d'hôte, authentification, révocation ou annulation ; couvre les tunnels `-L`, `-D` et `-R`, et une reconnexion en arrière-plan n'ouvre jamais d'invite : ni question de clé d'hôte, ni question d'authentification (keyboard-interactive), ni confirmation de signature de l'agent ; le tunnel passe en `Degraded` avec un bouton **Reconnecter**, et l'invite n'apparaît qu'après votre clic ; tant que le coffre est verrouillé, un tunnel qui a besoin d'un secret enregistré attend en `Reconnecting` et est relancé après le déverrouillage)
- **Préréglages de tunnels enregistrés** : enregistrer, démarrer (y compris les redirections `-R` et l'option de reconnexion automatique) et supprimer des définitions de tunnels réutilisables directement depuis le panneau des tunnels
- Visualisation de la chaîne de tunnels dans l'en-tête des onglets de session (via GatewayA → GatewayB)
- Allocation dynamique des ports avec comptage de références pour les tunnels partagés
- **Fermer la sélection** et **Tout fermer** demandent d'abord confirmation quand des sessions ouvertes passent encore par le tunnel, et disent combien
- Un tunnel dont la connexion à sa passerelle est perdue (n'importe quel saut d'une chaîne, ou un processus Plink arrêté) est fermé, son port libéré, et la barre d'état le signale

### Supervision de la santé des serveurs
- Panneau repliable de la barre latérale affichant l'usage CPU, RAM, swap, disque, durée de fonctionnement (uptime) et charge moyenne
- Canal SSH multiplexé (n'interfère pas avec la session terminal)
- Une lecture qui expire affiche "Pas de réponse, nouvel essai" et est retentée à l'intervalle suivant ; "Non pris en charge" reste réservé à un hôte qui ne répond rien d'exploitable ou qui refuse la commande
- Quand la session se termine, le panneau affiche "Déconnecté" à la place des mesures
- Exécute une seule commande shell multiplexée sous `LC_ALL=C` toutes les 15 secondes (compatible GNU/Linux et BusyBox/Alpine), avec barres de progression et indicateurs synthétiques

### Enregistreur de macros
- Enregistre les saisies du terminal avec le timing entre les frappes
- Sauvegarde des macros en fichiers JSON, rejeu avec les délais d'origine
- **Étapes expect** : une macro peut attendre un motif de sortie attendu avant d'envoyer l'étape suivante (attente de motif), rédigées dans un éditeur de macros dédié
- Accessible depuis le menu contextuel de la session

### Scanner réseau
- Balayage ping ICMP sur des sous-réseaux CIDR (Ctrl+Shift+N)
- Sonde des ports TCP sur les hôtes qui répondent (SSH, RDP, VNC, HTTP, HTTPS)
- "Ajouter aux sessions" en un clic pour les hôtes découverts, avec type de connexion détecté automatiquement

### Tâches planifiées
- Planificateur de connexions automatiques quotidiennes ou par intervalle
- Minuteur en arrière-plan avec dispatch asynchrone correct et ticks protégés par sémaphore
- La case Activée d'une tâche est enregistrée ; une tâche réactivée attend son prochain créneau au lieu d'exécuter un créneau passé qu'elle a manqué
- Une tâche cible un profil par son identifiant. Une tâche enregistrée sans identifiant (anciens fichiers de tâches) ne correspond par nom affiché que si un seul profil le porte ; identifiant disparu, nom absent ou nom partagé par plusieurs profils, rien n'est connecté et le journal dit lequel des trois cas s'est produit

### Outils externes
- Outils configurables dans le menu contextuel des serveurs, avec panneau d'édition en ligne
- 8 variables de substitution : `{Host}`, `{Port}`, `{User}`, `{ServerName}`, `{Protocol}`, `{KeyFile}`, `{Project}`, `{Gateway}`
- Options Exécuter en tant qu'administrateur, Exécuter masqué et Répertoire de travail, avec boutons de parcours
- Aperçu de la commande en direct avec les substitutions résolues depuis le serveur sélectionné
- Bouton de test pour lancer directement depuis les Paramètres
- Validation de l'existence du binaire à l'enregistrement (recherche dans le PATH + chemin absolu)
- Délai d'exécution configurable (60 s par défaut)
- Intégré à la palette de commandes Ctrl+K

### Serveur de fichiers rapide
- Serveur de fichiers HTTP en un clic avec prise en charge TFTP optionnelle, activable depuis Paramètres > Sécurité > Partage de fichiers (activé à l'enregistrement, après une confirmation), pour transférer des fichiers vers des serveurs dépourvus de SFTP (serveurs durcis, conteneurs, équipements réseau)
- Affiche des commandes `wget`/`curl` prêtes à l'emploi, n'ajoute le snippet de commande `tftp` que si TFTP est activé, et copie automatiquement l'URL de partage dans le presse-papiers
- HTTP : listage de répertoire, types MIME, protection contre la traversée de chemins
- TFTP : implémentation RFC 1350 en lecture seule

### Boîte à outils sysops intégrée (59 outils)

Tous les outils s'ouvrent comme des onglets de session (split avec n'importe quelle session ou outil, détachement, réorganisation). Accessibles via l'**onglet Outils dédié**, la palette **Ctrl+K**, l'**onglet Outils de la barre latérale** (bascule Sessions/Outils en haut du panneau de gauche, **Ctrl+Shift+T**) ou le menu **"+" → Ajouter un outil**. La barre latérale à onglets héberge côte à côte le `TreeView` des sessions et un explorateur d'outils pleine hauteur - l'onglet Outils affiche un `TreeView` repliable de catégories (Réseau, Sécurité, Encodage, Système, Externe) alimenté par `ToolRegistry`, avec un champ de filtre portant sur le nom + les alias et une section **Favoris** toujours présente en tête. Un clic droit sur une feuille d'outil de la barre latérale permet de l'épingler ou de le désépingler sans le lancer ; les mêmes `FavoriteToolIds` persistés alimentent la section Favoris de la barre latérale et l'onglet Outils dédié, les favoris restant triés alphabétiquement sur le nom affiché localisé et filtrés comme toute autre catégorie. Les outils peuvent être enregistrés dans le `TreeView` des sessions aux côtés des sessions réelles. `ToolRegistry` centralisé avec icônes vectorielles, catégories et alias de commande. Les **favoris** (épinglage/désépinglage persistés) et les outils **récemment utilisés** restent également disponibles sur l'onglet Outils dédié. Comportement singleton pour les outils sans contexte. Système d'aide intégré avec exemples d'utilisation (bouton ?). Panneau de détail dédié pour les outils accompagnés d'une description. Password Generator prend en charge des préréglages personnalisés enregistrables (persistance JSON), un effacement automatique optionnel du presse-papiers après un délai au choix, la génération par lot (1 à 20 en un clic) et 4 modes de génération (Random, Syllable, Passphrase, Leet) puisant dans des listes de mots en quatre langues. Chaque classe de caractères cochée est garantie présente dans le mot de passe, et la force affichée paie cette garantie ; la longueur couvre les chiffres, les caractères spéciaux et les séparateurs qui y sont prélevés ; et le temps de cassage indique l'attaque qu'il suppose. Navigation croisée entre outils via les menus contextuels du clic droit (IP → Port Scanner → Cert Inspector). Les outils réseau peuvent scanner à travers un tunnel SSH (sélecteur de passerelle "Route via"). Surcouche d'**accueil au premier lancement** avec introduction guidée.

| Catégorie | Outils |
|----------|-------|
| **Réseau** | **Network Cartography** (amorçage par ARP + découverte multi-sondes [DNS inverse, NetBIOS, TCP], balayage ping + empreinte OS, scan de ports, capture de bannières, analyse d'en-têtes HTTP/HTTPS, inspection de certificats TLS, sonde NetBIOS NBSTAT, requête SNMPv2c + classificateur d'OID constructeurs [Cisco/Juniper/Fortinet/Palo Alto/MikroTik/VMware], découverte mDNS/Bonjour, table de 300+ OUI MAC, classification de rôle multi-sources, détection de VLAN, colonnes adresse MAC + latence, export de topologie Draw.io, historique/diff de scans, détection automatique du sous-réseau distant via passerelle SSH, **base de connaissances persistante avec accélération par cache à TTL**, **scan tunnelisé avec balayage ping distant + découverte ARP + sondes de ports en parallèle**), **Ping Monitor** (graphe de latence continu + routage par passerelle SSH), DNS Lookup (serveur personnalisé + via tunnel), SSL Cert Inspector (chaîne + version TLS + via tunnel), Port Scanner (progression + capture de bannière + via tunnel), Subnet Calculator (IPv4 + IPv6), IP Converter, HTTP Status Codes, Whois Lookup, Network Calculator (supernet + planificateur de VLAN) |
| **Sécurité** | Password Generator (classes de caractères garanties + plancher de force minimale + attaque supposée annoncée + lot + temps de cassage + historique + préréglages enregistrables), SSH Key Generator (RSA + Ed25519), Hash Generator (SHA3 + progression), HMAC Generator, JWT Parser (vérification de signature HMAC), Certificate Generator (auto-signé + CA/feuille), TOTP Generator (RFC 6238), **SecNumCloud Audit** (conformité ANSSI v3.2 sur les volets Réseau/Crypto/Accès/Exploitation avec détection automatique du CIDR + suggestion de sous-réseaux par une passerelle SSH [les contrôles partent de cet ordinateur] + export HTML/CSV/Draw.io) |
| **Encodage** | Base64 Encoder (URL-safe RFC 4648), URL Encoder, JSON Formatter (position de l'erreur), Regex Tester (surlignage des correspondances), Text Diff (au niveau du mot), Text Case Converter (8 formats) |
| **Système** | Chmod Calculator, Crontab Builder, DateTime Converter (fuseau horaire + relatif), UUID Generator (v4 + v7), ULID Generator, Hosts File Editor, SSH Config Generator, Log Viewer / Tail (filtre regex), Cron Job Manager (crontab + tâches Windows), Service Status Dashboard, **Notes** (éditeur Markdown façon Obsidian avec WYSIWYG Milkdown + thème Dracula, barre latérale repliable à largeur persistée, menu de mise en forme au clic droit, modèles localisés EN/FR, explorateur de fichiers en TreeView, `[[wiki-links]]` insensibles aux accents, tags, glisser-déposer, export Confluence/HTML), **Diagram Editor** (draw.io embarqué hors ligne, Nouveau/Ouvrir/Enregistrer/Exporter en PNG), **Command Library**, **Privilege Launcher** |

Un changement de langue d'interface traduit aussi ce qu'un outil ouvert affiche déjà (résultats, lignes d'état et d'erreur, boutons et listes), sans rien relancer. Le résumé de parc de SSH Server Audit, la colonne Ouvert ou Fermé de Port Scanner et les constats de SSL/TLS Auditor gardent la langue précédente jusqu'à la prochaine exécution ; les constats de SSH Server Audit sont toujours en anglais. Les fichiers CSV de SecNumCloud Audit et de SSH Server Audit gardent des noms de colonnes et des statuts en anglais.

### Packs d'outils
- Les 59 outils intégrés appartiennent à cinq packs, nommés dans la colonne Pack de [TOOLS.md](TOOLS.md). **Noyau** (la Bibliothèque de commandes et Notes) est permanent et n'a pas de bouton. Les quatre autres s'activent ou se désactivent : **Essentiels** (26 outils : convertisseurs, générateurs et vérificateurs hors ligne), **Diagnostic réseau** (15), **Administration** (5) et **Audit et reconnaissance** (11 : scanner de ports, capture de bannières, parcours SNMP, testeur de pare-feu, cartographie réseau, audit serveur SSH, audit TLS, énumération SMB, test d'identifiants par défaut, audit SecNumCloud et lanceur de privilèges). Un cinquième pack facultatif, **Recettes**, ne contient aucun outil intégré : il liste les recettes que vous importez (voir Recettes plus bas)
- Où se trouvent les interrupteurs : `Paramètres > Avancé > Outils et intégrations > Packs d'outils`. Chaque interrupteur montre le pack, une description d'une ligne et le nombre d'outils qu'il contient ; celui d'Audit et reconnaissance porte un avertissement : ses outils sondent ou énumèrent des cibles et ne doivent servir que là où vous y êtes autorisé. Les changements s'appliquent à l'enregistrement, comme le reste du panneau, et la liste s'exporte et s'importe avec les autres paramètres (un fichier importé qui la modifie est montré en premier parmi les changements sensibles)
- Une installation neuve démarre avec Audit et reconnaissance et Recettes **désactivés** et les trois autres packs facultatifs activés. Une installation qui existait déjà garde tous les packs activés jusqu'à ce que vous en désactiviez un, sauf Recettes, désactivé une seule fois au premier démarrage de cette version ; si vous l'activez ensuite, il reste activé
- Un outil d'un pack désactivé est masqué de l'onglet Outils, de la barre latérale, de la palette de commandes et du sélecteur d'outils, et il est refusé par toutes les façons de l'ouvrir : la barre d'état en donne la raison. Les éléments de menu entre outils qui y mènent ne sont pas proposés. Les favoris et les entrées d'outil enregistrées sont conservés et reviennent quand le pack est réactivé ; une entrée enregistrée est grisée, avec la raison, en attendant. Les onglets déjà ouverts ne sont pas touchés
- Une organisation peut interdire un pack par une valeur de politique de la machine. L'interrupteur du pack est alors désactivé et sur arrêt, avec une ligne qui dit qu'il est défini par la politique de votre organisation, et un outil de ce pack est refusé quoi que l'utilisateur ait choisi. Voir [SECURITY.md](SECURITY.md) pour les valeurs et pour ce que cela ne protège pas : c'est une commodité pour les administrateurs, pas une frontière de sécurité

### Recettes
- Une recette est un fichier texte (`*.heimdall-recipe.json`) qui décrit un outil : un programme déjà présent sur l'ordinateur, les champs à remplir, les arguments à lui donner et la façon d'afficher sa sortie. Elle ne fournit aucun script ni aucun binaire, et ne passe jamais par un interpréteur de commandes. On l'écrit à la main à partir du format documenté et d'un exemple complet, dans [TOOLS.md](TOOLS.md#recettes)
- Le pack **Recettes** est désactivé par défaut, sur une installation neuve comme sur une installation existante. Son interrupteur se trouve dans `Paramètres > Avancé > Outils et intégrations > Packs d'outils` et porte une ligne d'avertissement : les recettes sont écrites par d'autres personnes et lancent des programmes sur cet ordinateur
- Où se trouve l'import : `Paramètres > Avancé > Outils et intégrations > Recettes`, **Importer une recette...**. Un aperçu montre le programme qui sera lancé et chaque argument exactement comme écrit, et rien n'est enregistré avant votre confirmation. Chaque recette de la liste peut être exportée ou supprimée, et importer un fichier qui porte le même identifiant la remplace après un aperçu de ce qui change. Une liste séparée, en dessous, garde les dossiers supplémentaires, sur un lecteur local, d'où une recette peut lancer des programmes (en plus de Windows et de Program Files)
- Une recette importée apparaît dans l'onglet Outils sous un titre Recettes, dans la barre latérale et dans la palette de commandes, avec la mention "Recette non vérifiée de {auteur}". Elle ne lit rien d'une session, hormis l'hôte et le port de celle qui est sélectionnée
- Les recettes ne sont ni signées ni relues par le projet, et les règles qui les entourent n'en rendent aucune sûre : voir [SECURITY.md](SECURITY.md#recettes) pour ce qui vous protège et ce qui ne vous protège pas, et pour la valeur de politique de machine qui interdit le pack

### Gestion des sessions
- **Panneau de propriétés** sous l'arborescence (menu de filtre, `Paramètres > Général > Apparence > Arborescence des sessions` ou Ctrl+Maj+B) : protocole, adresse, authentification, utilisateur, clé SSH, passerelle, dossier, environnement, étiquettes, latence et date de dernière ouverture de la session sélectionnée, chacun copié d'un clic ; **Modifier ici** modifie sur place le nom, l'adresse, le port, l'utilisateur et le dossier avec Enregistrer et Annuler, en n'écrivant que les champs modifiés ; un dossier sous le curseur ou une multi-sélection est résumé par nombre de sessions, nombre de connectées et protocole
- **Arborescence des sessions compacte** (`Paramètres > Général > Apparence > Arborescence des sessions`) : lignes de 24 px, appliquée immédiatement ; désactivée par défaut
- **Cliquer sur une session ouverte affiche son onglet** (`Paramètres > Général > Apparence > Arborescence des sessions`) : un simple clic sur une session dont un onglet est déjà ouvert l'amène au premier plan, volets scindés et fenêtres détachées compris ; le double-clic et Entrée ouvrent toujours un nouvel onglet ; désactivé par défaut
- Sessions à onglets avec réorganisation par glisser-déposer
- Détachement d'un onglet vers une fenêtre flottante (glisser-sortir façon Chrome ou menu contextuel) ; un onglet scindé reste dans la barre d'onglets, et la barre d'état indique d'annuler d'abord la division
- Fermer l'onglet sélectionné sélectionne l'onglet qui prend sa place, ou celui qui le précède s'il était le dernier
- **Avertir au-delà de ce nombre de sessions ouvertes** compte les connexions intégrées, volets scindés et fenêtres flottantes compris, mais pas le volet SFTP ouvert à côté d'une session SSH ni le volet de fichiers d'un shell local ; au-delà, un bandeau dit ce que coûtent les sessions, et aucun onglet ni split n'est refusé
- **Split récursif à N volets** : jusqu'à 8 volets par onglet, dans n'importe quelle disposition (2x2, en L, 3 côte à côte, etc.)
- Split supplémentaire de n'importe quel volet : clic droit → "Split..." → Horizontal | Vertical, ou palette de commandes
- **Fusionner un onglet existant** : clic droit → "Merge with..." → session ou outil → Horizontal | Vertical (rattache la connexion vivante sans reconnexion)
- **Splits mixtes session + outil** : combinez librement connexions et outils intégrés dans le même onglet (par exemple terminal SSH à gauche + Network Cartography à droite)
- **Split par glisser-déposer** : faites glisser un onglet sur la zone de contenu d'un autre onglet pour fusionner (orientation détectée automatiquement d'après la position de dépôt)
- Échange de volets, bascule d'orientation (Ctrl+Shift+O), détachement de n'importe quel volet vers une fenêtre flottante
- L'annulation du split restaure les volets en onglets indépendants avec toutes leurs métadonnées préservées
- **`SplitService` dédié** : orchestration du split/merge dans un service dédié avec des jetons d'annulation par session (libération différée du CTS), CancellationToken propagé à tous les gestionnaires de protocole, démontage d'onglet centralisé via `CloseAllPanes`
- Surcouche de déconnexion par volet avec Reconnecter, **Modifier le profil**, **Copier l'erreur** et Fermer (libellés accessibles pour les lecteurs d'écran). Modifier le profil ouvre le profil enregistré qui a échoué, et se cache pour les sessions ad hoc, qui n'en ont pas ; Copier l'erreur place le message, l'étape, le code et le détail dans le presse-papiers
- Divulgation d'échec circonscrite au volet pour SSH et RDP, avec diagnostics structurés étape/code/détail
- Surcouche de chargement avec indicateur pendant la connexion d'un volet
- **Taille minimale de volet imposée** : 120x80 px empêche le séparateur de réduire les volets à une taille inutilisable
- **Double-clic sur le séparateur** : remise du ratio sur la répartition d'ouverture du conteneur (50/50 pour un split utilisateur, la part configurée pour le compagnon SFTP) ; bordure au survol des volets pour mieux identifier le volet actif
- **Curseur de séparateur dynamique** : SizeNS pour les splits horizontaux, SizeWE pour les verticaux (mis à jour lors de la bascule d'orientation)
- Ratio du séparateur mémorisé par volet d'un changement d'onglet à l'autre ; restauré lors d'une fusion à partir de l'historique de disposition
- Persistance de la disposition des splits (schéma JSON versionné) : les serveurs précédemment appairés sont suggérés dans la palette de commandes (tous les serveurs sont visibles en mode split)
- **Annulation par session** : fermer un onglet annule proprement toute opération de split ou de reconnexion en cours (jeton propagé aux gestionnaires de connexion SSH/RDP/VNC)
- **Nettoyage de l'état à la reconnexion** : l'ancienne référence de tunnel et l'ancien état sont libérés avant le démarrage de la nouvelle connexion, car les deux utilisent le même identifiant de serveur
- **Retour sur la fusion** : message dans la barre d'état lorsqu'un outil occupé bloque une opération de fusion
- La palette de commandes est rendue en `Popup` WPF (HWND propre) au-dessus des surfaces ActiveX RDP/VNC
- **Opérations en masse** : sélection multiple (Ctrl+Clic, Maj+Clic) → clic droit → connexion groupée, duplication, suppression, déplacement vers un projet/dossier, modification du port, du nom d'utilisateur (un profil WinRM garde son mode d'identité), du mot de passe (chiffré DPAPI, avec boîte de confirmation) et **modification groupée de la passerelle SSH** (sans identifiants, quatre résultats explicites - conserver / forcer en direct / hériter / spécifique - en ignorant les protocoles qui ne gèrent pas les passerelles)
- **Renommage en ligne** : F2 renomme sessions et dossiers directement dans l'arborescence, sans ouvrir de boîte de dialogue (Ctrl+E ouvre la boîte de modification), et reste correct sous virtualisation
- **Recherche et sélection dans l'arbre** : chaque mot cherché doit figurer quelque part dans le nom, l'adresse, le dossier, le nom d'utilisateur, le protocole, l'environnement, les étiquettes ou le projet de la session, accents ignorés ; dans le champ de filtre, Echap efface, Bas passe à la première session et Entrée ouvre le seul résultat ; filtres retirables, une seule réinitialisation, une action Effacer la recherche quand rien ne correspond, dossier et hôte dans les résultats, et actions de la sélection multiple affichées sous l'arbre. Une sélection masquée par une recherche ou un dossier replié revient dès que ses lignes sont de nouveau visibles, et n'est jamais enregistrée comme une désélection.
- **Organisation guidée** : indication de destination, ouverture au survol et défilement pendant le glisser-déposer ; annulation du dernier déplacement, renommage dans l'arbre, changement d'ordre ou tri de A à Z, avec contrôle des conflits ; la barre d'annulation nomme la modification et se retire au bout de 30 secondes, ou aussitôt quand une session ou un dossier est supprimé.
- **Filtres d'arborescence structurés** : filtrez l'arborescence des sessions par protocole/type, favori et état de connexion, en combinaison avec la recherche textuelle temporisée, le tout en une passe versionnée sur des noeuds stables ; une pastille colorée sur le bouton de filtre signale un filtre actif, et sous un filtre le compteur d'un dossier se lit visibles/total
- **Arborescence de sessions virtualisée** : la virtualisation avec recyclage garde l'arborescence fluide à plusieurs milliers de sessions et "Tout développer" ne fige plus l'interface ; les noms longs se terminent par des points de suspension, le nom complet ouvrant l'infobulle de la ligne, l'arborescence ne défile pas latéralement, et la recherche développe désormais les dossiers contenant une correspondance et surligne le texte trouvé
- **Couleurs de dossier** : le menu du dossier propose les huit couleurs de la palette des badges de projet, plus un retour à la couleur par défaut ; la couleur peint l'icône du dossier, est héritée par les sous-dossiers tant qu'ils n'en choisissent pas une, suit un renommage et disparaît avec la suppression
- **Déplacement de dossiers par glisser-déposer**, ou depuis le sous-menu "Déplacer vers" du dossier : déposé sur un autre dossier il en devient un sous-dossier, déposé sur la zone de dépôt qui apparaît sous l'arborescence pendant un glisser il revient au premier niveau ; sous-dossiers, sessions, couleur et réglages voyagent avec lui, et un dépôt sur le dossier lui-même, un sous-dossier ou le parent actuel est refusé
- **Ordre manuel des sessions** : une session déposée sur une autre ligne se place avant ou après elle (un trait accentué montre le côté), un dépôt sur une ligne d'un autre dossier déplace et positionne en une seule écriture, Alt+Haut et Alt+Bas déplacent d'un cran la session en surbrillance ; un ordre de tri à zéro signifie "pas d'ordre manuel" et se classe après toutes les sessions ordonnées
- **Ordre manuel des dossiers** : Alt+Haut et Alt+Bas, ou "Monter" et "Descendre" dans le menu contextuel d'un dossier ou d'une session locale, le déplacent d'un cran parmi ses voisins ; les dossiers classés viennent en premier dans l'ordre choisi, les autres suivent par ordre alphabétique, renommer un dossier lui garde sa place, le déplacer sous un autre dossier lui fait perdre sa place (annuler ce déplacement remet le dossier sans son ancienne place), et les dossiers partagés gardent l'ordre de leur fichier ; "Trier de A à Z" dans le menu d'un dossier local ou de "(Sans dossier)", et "Trier les dossiers de premier niveau de A à Z" dans le menu de la zone vide de l'arbre, remettent ce niveau dans l'ordre alphabétique (ses propres sessions et sous-dossiers, pas plus bas), ne sont proposés que là où quelque chose a été classé à la main, et peuvent être annulés
- **Facette passerelle et badge masquable** : le menu de filtre ne garde que les sessions passant par une passerelle SSH (passerelle manquante incluse) et peut masquer le badge "via passerelle" pour les inventaires qui passent tout par une seule passerelle ; l'infobulle de la ligne nomme alors la passerelle, et une passerelle manquante garde son badge. Le badge, la facette et la vue d'ensemble des passerelles nomment la passerelle par laquelle la connexion passe réellement : celle héritée des valeurs par défaut du dossier compte, celle qu'une "Connexion directe" contourne ne compte pas
- **Clavier et démarrage de l'arborescence** : Ctrl+A sélectionne toutes les sessions des dossiers ouverts, Entrée ouvre ou ferme un dossier en surbrillance, les lecteurs d'écran annoncent la taille de la sélection dès qu'elle dépasse une session, et l'arborescence s'ouvre sur la session sélectionnée à la dernière fermeture
- **Favoris et états sur la ligne** : le menu contextuel ajoute ou retire des favoris pour une session ou une sélection, et une ligne favorite porte une étoile ; l'état de connexion d'une session est une pastille pleine et le résultat du contrôle de joignabilité un anneau (gris tant que les sondes sont coupées, le cas par défaut), et les deux survivent à un rechargement de l'arborescence. Les menus de déplacement s'imbriquent comme l'arborescence des dossiers, avec une entrée "Dans" pour le dossier lui-même
- Le contrôle de joignabilité en arrière-plan est désactivé par défaut, et la mise à jour le coupe une fois sur les installations existantes ; cochez la case dans `Paramètres > Avancé > Diagnostics` pour l'activer durablement, ou utilisez **Tester l'accessibilité** dans le menu du clic droit pour une seule session. Un administrateur écrit `"sessionHealthProbesEnabled": true` dans `config/settings.default.json` pour les nouveaux utilisateurs (l'ancienne clé `sessionHealthMonitorEnabled` n'a aucun effet)
- Actif, le contrôle de joignabilité en arrière-plan ignore les serveurs atteints par une passerelle SSH (la leur ou une passerelle héritée des réglages par défaut du dossier) ou par une passerelle RD, qui paraîtraient hors ligne vus de l'extérieur ; l'infobulle de l'anneau nomme la raison de chaque résultat
- Journalisation globale des sessions (optionnelle) : transcriptions texte par session pour SSH / Telnet / Shell local et journal d'événements connexion/déconnexion (motif + durée) pour RDP / VNC / Citrix, avec ACL restrictives et rotation par taille ; activer les transcriptions demande une confirmation à l'enregistrement ; **forçage tri-état par profil** (activé / désactivé / hérité) dans la boîte de dialogue serveur
- Conservation des transcriptions (optionnelle, désactivée par défaut) : les transcriptions écrites pour la dernière fois il y a plus de N jours (7 à 3 650) sont supprimées au démarrage et à chaque enregistrement des réglages. Seuls les fichiers qui commencent par l'en-tête de transcription de Heimdall sont supprimés, si bien que les journaux d'autres outils rangés dans le même dossier sont conservés ; une transcription et ses fichiers de suite partent ensemble, une fois le plus récent d'entre eux expiré. Une transcription en cours d'écriture et les journaux d'événements et d'opérations sur fichiers ne sont jamais touchés
- Journal de l'historique des connexions (JSONL avec rotation automatique)
- Capture d'écran vers le presse-papiers (Ctrl+Shift+S)

### Interface utilisateur
- Changement de thème à chaud parmi **17 thèmes ThemeForge** (Magellan par défaut, plus Drakul, Dracula, Striga, Cinder, Bracken, Tarn, Mortis, Slate, Voivode, Carmilla, Whitby, Vesper, Wormwood, Sconce, Parchment, Folio - regroupés en Root / Dark / Light / Alt), ainsi qu'un **sélecteur d'accent à 9 teintes** (Défaut, Bleu, Cyan, Vert, Orange, Rose, Violet, Rouge, Jaune). Le tout s'appuie sur le paquet NuGet public `ThemeForge.Theme` (nuget.org) via le wrapper `HeimdallThemeService` ; un ResourceDictionary `HeimdallThemeBridge` réexprime les brosses de l'application Heimdall sur les emplacements de couleurs ThemeForge et est réintégré à chaque changement de thème, afin que les convertisseurs et les panneaux construits par code se recolorent en direct
- 1 870+ lignes de styles de contrôles WPF partagées par tous les thèmes, réactives aux changements de thème à chaud (`DynamicResource` partout ; déclencheur `MultiBinding` + `ThemeRevision` pour les convertisseurs qui résolvent des brosses ; `SetResourceReference` dans les panneaux en code-behind)
- Design System à 45 tokens : typographie (10 tailles, 11 px minimum), espacement (8 tokens dont des asymétriques), padding des boutons (4 rôles), padding des champs, rayon des angles, opacité, tailles d'icônes, famille de police à chasse fixe, micro-animations (150 ms/250 ms)
- Conforme WCAG AA : toutes les paires premier plan/arrière-plan sont vérifiées à un ratio de contraste de 4,5:1 ou plus, et le curseur des barres de défilement à 4,2:1 ou plus sur chaque thème ThemeForge
- FocusIndicatorBrush pour l'accessibilité de la navigation au clavier sur tous les styles de boutons
- Système d'icônes unifié à deux niveaux : géométries vectorielles (`Geo.*`) pour les icônes métier + Segoe MDL2 pour le chrome de l'interface
- Infobulles localisées sur tous les boutons purement iconographiques ; AutomationProperties.Name sur tous les contrôles interactifs via l'i18n
- 19 styles de contrôles thématisés avec états hover/pressed/focused/disabled complets
- 5 palettes de couleurs de terminal : Dracula, Solarized Dark, Monokai, Nord, Default - Dracula est également appliqué à l'éditeur Milkdown des Notes
- Famille de police du terminal configurable, choisie parmi les polices installées sur l'ordinateur ou saisie, et taille configurable
- Panneau de paramètres avec 6 onglets (Général, Terminal, SSH & SFTP, RDP, Sécurité, Avancé) : une recherche insensible aux accents qui compte ses résultats ("Résultat n sur N", Ctrl+F), Enregistrer proposé seulement quand des modifications attendent (Ctrl+S), une ligne sous chaque carte qui n'attend pas l'enregistrement pour dire quand elle s'applique, des erreurs qui nomment le champ et y portent le focus, et une carte Fichier de paramètres dans Général qui exporte et importe les préférences sans aucun secret ; le sous-onglet RDP expose désormais le tableau `RdpResolutionPresets` auparavant caché sous forme de liste multiligne éditable, ainsi que l'indicateur `RdpDialogAdvancedDefault` sous forme de case à cocher. Les sous-onglets RDP et `SSH & SFTP` regroupent chacun leurs options derrière un contrôle segmenté - RDP en Affichage et audio / Périphériques / Performance / Comportement / Certificats (avec la carte Sécurité de la connexion : NLA et authentification stricte du serveur), `SSH & SFTP` en Connexion / Session / SFTP et X11 / Clés d'hôtes / Passerelles
- Boîte de dialogue serveur : un flux en deux étapes - sélection de la carte de protocole, puis un **éditeur à quatre onglets** (General / Options / Network / Info) avec un badge de protocole permanent dans l'en-tête, des badges d'erreur par onglet, une visibilité d'onglet propre à chaque protocole et un focus de validation qui saute au premier champ invalide, y compris d'un onglet à l'autre. La fenêtre est librement redimensionnable, avec défilement natif à la molette. L'onglet Options RDP conserve un mini-sommaire à quatre pastilles (Display / Audio / Devices / Performance) ; sa section Display propose une liste déroulante `Common resolutions` pour pré-remplir Width/Height en mode Fixed, ainsi qu'une bascule dédiée `Enable multi-monitor`
- Hiérarchie TreeView : Dossier > Serveur, avec dossiers imbriqués, icônes d'outils colorées par catégorie et pastilles d'état
- Palette de commandes (Ctrl+K) : icônes de protocole, pastilles d'état, indices de point de terminaison, Ctrl+Entrée pour un split
- Héritage de connexion : valeurs par défaut au niveau du dossier pour la passerelle, le nom d'utilisateur SSH et le chemin de clé
- États vides : les vues d'outils affichent des indications avant la première requête, et un panneau d'accueil propose un appel à l'action d'import
- Bouton d'aide intégré ("?") sur les 59 outils, avec instructions d'utilisation localisées
- Indicateur d'activité d'onglet : pastille d'accent pulsante sur les onglets pendant les opérations d'outil longues
- **Barre latérale à onglets** (Sessions / Outils) : explorateur d'outils pleine hauteur avec catégories repliables, section Favoris toujours présente, lancement en un clic et gestion des favoris au clic droit sans lancement accidentel. Ctrl+Shift+T bascule l'onglet actif de la barre latérale
- **Ergonomie des sessions dans la barre latérale** : barre d'outils sur deux lignes avec recherche pleine largeur au-dessus d'actions purement iconographiques, largeur par défaut de 320 px, et troncature intelligente des noms longs qui préserve l'identifiant de session tout en abrégeant les suffixes entre parenthèses en fin de nom
- Mode plein écran (F11), bascule de la barre latérale (Ctrl+B), filtre (Ctrl+F)
- **Accueil au premier lancement** : une visite guidée en 6 étapes qui met en surbrillance le contrôle réel dont elle parle - le voile est découpé autour de la cible et cerclé - et qui navigue vers le bon onglet avant chaque étape plutôt qu'après. Rejouable à tout moment depuis `Paramètres > Général`, si bien qu'une touche Échap réflexe ne la termine plus définitivement. Une étape dont la cible est introuvable retombe sur une carte centrée plutôt que de cercler du vide
- Interface trilingue : anglais, français et espagnol (7 700+ clés i18n par langue, parité exacte entre les trois catalogues)
- i18n déclarative : extension de balisage WPF `{loc:Translate Key}` avec changement de langue à chaud
- Accessibilité WCAG 2.1 AA : AutomationProperties.Name sur tous les contrôles interactifs via `{loc:Translate}`, LiveSetting="Polite" sur les sorties dynamiques, indicateurs de focus clavier, infobulles sur les états désactivés, décompte des résultats de filtre annoncé en région live à chaque changement, et lignes de dossier prenant le focus clavier comme cibles fiables du menu contextuel Maj+F10 / touche Applications, avec un nom d'automatisation localisé

### Sécurité
- Chiffrement DPAPI + intégrité HMAC-SHA256 via le `CredentialProtector` unifié
- **Coffre à mot de passe maître (optionnel, chiffrement au repos)** : une clé de chiffrement de clé Argon2id enveloppe une clé de chiffrement de données (DEK/KEK) ; `CredentialProtector` est conscient des versions et reste rétrocompatible avec les blobs DPAPI historiques. Activation / changement / désactivation depuis les Paramètres, avec un moteur de migration qui ré-enveloppe les identifiants existants et des écritures de configuration atomiques (temporaire puis renommage) ; sa désactivation efface la clé du coffre : les mots de passe des copies des fichiers de données faites pendant qu'il était actif (sauvegardes) ne peuvent plus être lus ; les exports ne contiennent jamais de mot de passe
- **Verrou de déverrouillage au démarrage et verrouillage du plan de travail** : lorsqu'un mot de passe maître est défini, le plan de travail est verrouillé au lancement jusqu'au déverrouillage ; verrouillage manuel et verrouillage automatique sur inactivité (`AutoLockIdleMinutes`) avec surcouche, les sessions verrouillées étant masquées plutôt que déconnectées (déconnexion au verrouillage disponible en option). Tant que le plan de travail est verrouillé, les raccourcis clavier qui exposeraient le contenu d'un terminal ou modifieraient des profils (copie masquée, modification, nouveau, fermeture, suppression, palette de commandes, plein écran) sont bloqués ; Alt+F4 fonctionne toujours
- **Déverrouillage du coffre par Windows Hello** : une clé Hello liée au TPM (signature → HKDF → AES-GCM, composée avec DPAPI) permet en option de déverrouiller le coffre par biométrie/PIN au lieu du mot de passe maître ; fail-closed avec repli sur le mot de passe maître, conditionné à la présence d'un TPM
- Fournisseur d'identifiants externe : choisissez un fournisseur en ligne de commande (modèles préconfigurés pour KeePassXC, KeePass2/KPScript, Bitwarden CLI, 1Password CLI, pass - avec un secret de déverrouillage optionnel fourni via stdin, une commande de nom d'utilisateur séparée, un nom d'entrée de coffre par profil et un mode de sortie "première ligne uniquement") ou le Gestionnaire d'identifiants Windows natif ; le fournisseur est construit par `ICredentialProviderFactory` et couvre SSH (sessions embarquées et repli Plink), SFTP, RDP, WinRM en mode identifiant, FTP, VNC et les consoles web qui nomment un utilisateur. Pour un profil SSH/SFTP qui se connecte par une clé, le mot de passe est un repli facultatif. Telnet, Citrix et le mode PuTTY externe ne consomment pas d'identifiants issus de ce fournisseur - navigateur de chemin de base de données, indications de saisie, un bouton de test qui cherche l'entrée que vous saisissez, pour le fournisseur en ligne de commande comme pour le Gestionnaire d'identifiants ; KeePassXC gère également l'authentification par fichier de clé (.keyx/.key), seule ou combinée à un mot de passe maître
- Barrière Windows Hello optionnelle : exige une vérification biométrique/PIN avant que des identifiants stockés ne soient utilisés à la connexion (unitaire et en masse), fail-closed avec une fenêtre de grâce configurable
- Hachage du code PIN en PBKDF2-SHA256 (100 000 itérations) avec mécanique de verrouillage
- Application des ACL Windows sur les répertoires de configuration, les fichiers de log et les fichiers temporaires
- Utilitaires de sécurité centralisés dans `InputValidator` : `EscapeShellArg()`, `EscapeForDoubleQuotedString()`, `ValidateDomain()`, `SanitizeCsvCell()`, `IsShellTarget()` - prévention de l'injection shell (CWE-78) sur tous les tunnels SSH et tous les appels `CreateCommand()` des outils, assainissement des substitutions sensible au contexte (strict pour les cibles shell, souple pour les exécutables ordinaires), prévention de l'injection de formules CSV sur tous les exporteurs, assainissement CRLF sur les en-têtes HTTP
- Prévention de la traversée de répertoires HTTP/TFTP avec contrôle de préfixe frère ; les liens symboliques et jonctions présents dans le dossier partagé ne sont pas suivis
- Proxy VNC : jeton aléatoire par proxy dans l'URL WebSocket et validation exacte de l'Origin de la page (prévention CSWSH)
- Création de fichier atomique avec ACL restrictives pour les fichiers temporaires sensibles (à l'abri des TOCTOU)
- Les éditions et téléversements SFTP privilégiés (sudo) transmettent leur contenu par le canal privilégié vers un répertoire temporaire appartenant à root créé à côté de la cible, puis valident par un renommage atomique qui refuse les liens symboliques - aucun passage par un `/tmp` inscriptible par un attaquant, et le chemin de lecture privilégié conserve un descripteur no-follow
- Les jetons de lancement Citrix ne sont déchiffrés qu'à la frontière du lancement et ne sont jamais écrits dans un log ou une exception ; un coffre verrouillé échoue en fail-closed plutôt que de lancer la session
- Prévention de la traversée de chemins sur les opérations de renommage et de création de dossier du navigateur de fichiers local
- Écritures de ConfigManager sûres en concurrence via SemaphoreSlim
- Chaque écriture de `settings.json` et `servers.json` est vidée sur le disque avant de remplacer le fichier, et garde le document qu'elle remplace comme dernière copie valide (`settings.json.bak`, `servers.json.bak`, avec la même ACL restrictive). Un fichier qui n'est plus du JSON lisible est chargé depuis cette copie au démarrage, et Heimdall indique quel fichier a été restauré et que des changements ultérieurs peuvent manquer
- L'import des paramètres liste d'abord, en entier, les réglages qui décident de ce qui s'exécute sur cet ordinateur et de la protection des connexions et des secrets : le fournisseur d'identifiants et ses commandes, les chemins d'outils, les outils externes (avec leur exécutable et s'ils s'exécutent en administrateur), l'adresse de synchronisation Git et les sources de sessions partagées (chacune avec le fichier qu'elle lit), l'authentification RDP et les redirections de périphériques, les verrous de l'application et les règles Windows Hello, le repli sudo SFTP, la vérification des clés d'hôte, l'enregistrement des sessions, le serveur TFTP et la recherche de mises à jour. Un export retire le nom d'utilisateur et le jeton d'une adresse de synchronisation Git en `://`, sauf qu'une adresse `ssh://` garde son nom d'utilisateur et ne perd que son mot de passe. Une adresse de la forme `utilisateur@hôte:chemin`, ou sans `@`, voyage telle que saisie. Une adresse qui porte plus d'un `@`, ou qui ne peut pas être lue avec certitude, est laissée hors du fichier : l'ordinateur qui l'importe garde la sienne
- Content Security Policy (CSP) et blocage de navigation pour WebView2
- Les documents WebView embarqués (éditeur de notes Milkdown, vue VNC) imposent une origine exacte schéma/hôte/port/chemin pour le trafic `postMessage` accepté et pour la navigation - aucune correspondance de confiance par sous-chaîne n'est utilisée, si bien qu'un document étranger ne peut ni poster vers l'hôte ni le faire naviguer
- IPC Pageant durcie : DACL réservée à soi-même sur le mappage de fichier partagé, suffixe aléatoire cryptographique dans le nom du mappage (64 bits d'entropie), liste blanche des processus Pageant de confiance avant tout trafic d'agent, et vérification préalable d'agent vide
- Comparaison des empreintes de clé d'hôte en temps constant via `CryptographicOperations.FixedTimeEquals`
- Import de `known_hosts` borné par ligne (64 Ko) et par fichier (50 Mo) avec un `StreamReader` en flux ; une entrée malformée dégrade vers un diagnostic plutôt qu'une exception dans l'interface
- Le stderr de Plink n'est jamais copié dans le journal : le lanceur de tunnels n'enregistre que la longueur de chaque ligne, et le terminal Plink intégré garde ses dernières lignes de stderr dans une copie bornée qui n'est pas journalisée ; la tâche de purge possède sa propre annulation, survit au jeton de connexion de l'appelant et est jointe avant `Process.Kill()` afin qu'aucun lecteur d'arrière-plan ne survive à son tube
- Protection XXE : DtdProcessing.Prohibit sur tous les importeurs XML (mRemoteNG, RDCMan, cache Citrix)
- Mot de passe Plink : le Plink fourni avec Heimdall le lit dans un tube nommé à usage unique (lecture pour l'utilisateur courant seulement, connexions réseau refusées, servi au seul processus lancé par Heimdall) ; il n'existe donc jamais sous forme de fichier, et un tube impossible à créer fait échouer le lancement au lieu de se replier sur un fichier. Tout autre build de Plink reçoit un fichier de mot de passe temporaire créé de façon atomique avec une ACL réservée au propriétaire, supprimé dès que Heimdall sait qu'il a été lu et au plus tard à la sortie de Plink ; les fichiers restants de plus de 10 minutes sont balayés au démarrage
- Wake-on-LAN par paquet magique UDP (menu contextuel du clic droit)
- Gestion de la première utilisation et des discordances de clé d'hôte SSH confirmée par l'utilisateur, sur les chemins SSH.NET comme sur le repli Plink, les décisions interactives étant tranchées dans une sonde de pré-authentification plutôt qu'à l'intérieur du callback `HostKeyReceived` de SSH.NET
- `HostKeyTrustService` centralisé avec métadonnées par entrée (première vue, dernière vue, algorithme, source) - les chemins de production exigent des dépendances de vérificateur de clé d'hôte à la compilation ; aucun repli d'acceptation automatique silencieux dans le code de release
- Dépendances de clé d'hôte non-nullables à la compilation sur les points d'entrée SSH/SFTP/tunnel/sudo ; `RejectingHostKeyVerifier` est le vérificateur fail-closed sûr et `AutoAcceptHostKeyVerifier` est réservé aux tests
- Les événements de discordance de clé d'hôte en cours de session se propagent par `SshSessionSecurityEvent` / `HostKeyRotatedDuringUpload` au lieu d'être réduits à un texte de déconnexion générique
- Sous-onglet `Settings > SSH & SFTP > Clés d'hôtes` : grille dense et auditable de chaque clé d'hôte de confiance avec provenance de la source, révocation par algorithme lorsqu'un hôte épingle plusieurs types de clés, badge de synthèse de la politique `@cert-authority` / `@revoked` active avec infobulle, import depuis `~/.ssh/known_hosts`, export vers ce même fichier, résolution de conflit explicite ligne par ligne ("Keep existing" par défaut) et actions de copie/suppression de ligne
- Synchronisation optionnelle de `known_hosts` au démarrage chargeant les entrées approuvées ainsi que les lignes de politique `@revoked` (aussi appliquées à chaque démarrage), afin que Heimdall, la CLI OpenSSH et Plink partagent une vue unique de la confiance ; les lignes `@cert-authority` ne sont jamais importées en silence : la boîte de dialogue d'import liste chaque règle avec son empreinte complète, un avertissement et une ligne d'AC décochée par défaut, le bouton d'import des Paramètres indique combien de règles d'AC il a laissées de côté, et l'ajout d'une AC dans l'éditeur des clés d'hôtes demande confirmation ; un jeton haché n'est apparié que par son jeton identique, donc la synchronisation ne hache plus chaque ligne sous chaque sel stocké, et les changements de confiance sont persistés en une écriture par fenêtre calme au lieu d'une par ligne
- Sur une clé d'hôte ou un certificat FTPS qui a changé, l'invite met Refuser par défaut ; les conflits d'import sont détectés aussi contre les entrées hachées ; remplacer une clé abandonne l'ancien blob de clé publique ; l'export écrit de l'UTF-8 sans BOM et conserve mot pour mot les lignes multi-hôtes qu'il ne gère pas entièrement
- Les fichiers de clés SSH générés sont écrits sans marque d'ordre des octets, avec des fins de ligne LF, la clé privée sous une ACL réservée au propriétaire
- Les sessions de repli Plink imposent des empreintes `-hostkey` épinglées issues du magasin de confiance partagé et refusent de se lancer quand Heimdall ne peut pas résoudre une empreinte épinglée ou sondée en toute sécurité
- Le remplissage automatique via le broker d'identifiants exige une correspondance du titre de l'hôte RDP avant d'injecter un mot de passe dans l'invite d'un client externe ; dans Heimdall, l'invite d'une session embarquée est reconnue par la fenêtre qui la possède, donc deux sessions qui invitent en même temps remplissent chacune la leur
- Les limitations de sécurité connues et les notes de modèle de menace sont suivies dans [docs/fr/SECURITY.md](SECURITY.md)
- Entrées CredMan circonscrites à la session, avec nettoyage déterministe : supprimées après le délai de nettoyage, vidées à la fermeture de Heimdall, et balayées au démarrage et avant chaque lancement externe quand un processus précédent en a laissé une. Un second lancement externe vers le même hôte avec un autre compte, ou avec le même compte et un autre mot de passe, est refusé tant que l'entrée du premier est vivante. L'entrée ne porte pas le port : cela comprend donc deux machines derrière une même adresse

### Import et migration
- Migration depuis Heimdall v1 (identifiants chiffrés DPAPI préservés)
- Import depuis JSON, MobaXterm (.mxtsessions / .ini), mRemoteNG (.xml), RDCMan (.rdg) et fichiers .rdp
- Un import JSON qui remplace un profil garde ses mots de passe enregistrés, sa phrase secrète et son choix de clé d'agent tant que la destination ne change pas ; une destination modifiée les efface et le récapitulatif dit combien sont à saisir de nouveau
- L'import RDCMan hérite des identifiants de connexion et des réglages de passerelle à travers tous les dossiers parents jusqu'au fichier, et n'importe pas une passerelle dont l'indicateur `enabled` est faux. Un import JSON ignore une passerelle dont l'hôte est invalide ou dont le port dépasse 65535, ainsi qu'une entrée nulle, au lieu de faire échouer tout le fichier ; les hôtes sont enregistrés sous leur forme canonique
- Fichiers de sessions MobaXterm (Paramètres > Général > Fichier et import) :
  - Les sessions SSH, RDP, SFTP, Telnet et VNC sont importées. Tout autre type de session MobaXterm
    (FTP, WSL et autres) est signalé comme non pris en charge dans le résumé d'import, avec sa
    section INI et le nom de la session ; aucune ligne n'est écartée sans avertissement. Une
    session Telnet ou VNC passant par un rebond, une session SSH, Telnet, VNC ou SFTP passant par
    un proxy et une session RDP qui s'authentifie auprès de sa passerelle RD Gateway par carte à
    puce sont aussi ignorées à cet endroit
  - Les champs de rebond d'une session (hôte, port et utilisateur de passerelle) deviennent une
    passerelle SSH. Les sessions qui partagent un rebond partagent une passerelle, et une passerelle
    locale de même hôte, port et utilisateur est réutilisée au lieu d'être dupliquée. Une session
    sans rebond se connecte en direct
  - La passerelle RD Gateway d'une session RDP réglée sur "Always" devient la passerelle RD Gateway
    du profil, quand l'authentification auprès de la passerelle passe par un mot de passe (identique
    au serveur final, demandée, ou avec un identifiant) : Heimdall s'authentifie auprès de la
    passerelle par mot de passe, comme pour tout profil avec passerelle RD Gateway, et
    l'identifiant de passerelle lui-même n'est pas repris. Une
    passerelle avec authentification par carte à puce, ou des réglages qui ne correspondent pas à
    ce qui a été mesuré, est ignorée plutôt que contournée. "Never" et "Detect" n'enregistrent aucun
    serveur de passerelle : ces sessions se connectent en direct, comme dans MobaXterm
  - Les variables comme `[DAS]` dans un champ utilisateur sont résolues depuis le réglage
    `MobaXtermUserVariables` (par défaut `DAS` = `%USERNAME%`, variables d'environnement
    développées), modifiable dans Paramètres > Général > Fichier et import > Variables d'import MobaXterm, qui affiche
    ce que devient chaque valeur. Une variable non résolue est conservée telle quelle et signalée
    dans le résumé d'import
  - La commande de connexion (par exemple `sudo su - www`) devient une étape post-connexion. Le
    profil est importé avec `ExecutionConfirmed = false`, donc Heimdall demande confirmation, dans une question qui énumère chaque commande et dont la réponse par défaut est "Ne pas exécuter", avant
    de la saisir dans la session, sauf si l'utilisateur l'autorise sur l'avis de la boîte de dialogue de la session et enregistre
  - Réimporter le même fichier fusionne : ce que le fichier possède est mis à jour, et ce que vous avez réglé (mot de passe enregistré, chemin de clé, favori, ordre de tri, dossier, étapes post-connexion) est conservé. Un mot de passe enregistré est effacé, et l'approbation de la recherche d'identifiants réinitialisée, quand l'hôte, le port, l'identifiant de connexion ou la route de passerelle a changé ; une commande post-connexion différente dans le fichier perd son approbation
  - Le commentaire de la session devient les étiquettes du profil, séparées par des virgules
  - Les chemins de clé SSH ne sont jamais importés : ils appartiennent à la machine qui a écrit le
    fichier, et un chemin UNC ferait s'authentifier cette machine auprès d'un serveur de fichiers
    distant à la lecture de la clé
  - Les identifiants des profils et des passerelles sont dérivés du fichier (dossier et nom de
    session ; hôte, port et utilisateur), donc réimporter le même fichier retrouve les mêmes profils
    et fusionne comme décrit ci-dessus
  - Les mots de passe enregistrés par MobaXterm ne sont pas importés (chiffrement propriétaire) ; le
    résumé d'import les compte
- Les fichiers de connexions mRemoteNG (Paramètres > Général > Fichier et import) gardent l'ordre du fichier : dossiers
  et sessions apparaissent dans l'ordre où mRemoteNG les liste, et non par ordre alphabétique. Dans
  un dossier qui contient déjà des sessions ou des sous-dossiers, ceux-ci gardent leur place et les
  éléments importés viennent après. L'arbre affiche toujours les sous-dossiers avant les sessions, et
  les sessions hors de tout dossier vont dans "(Sans dossier)". Un dossier du fichier qui ne
  contient aucune session est créé vide, à sa place, sauf si Heimdall a déjà un dossier de ce nom à
  cet endroit ; de même pour un dossier dont toutes les sessions ont été écartées. Les identifiants
  ne sont pas repris du fichier : importer de nouveau le même fichier ajoute ses sessions une
  seconde fois
- Sources de sessions MobaXterm partagées (Paramètres > Général > Sources partagées) ;
  un guide pas à pas pour les équipes qui viennent de MobaXterm est dans
  [MOBAXTERM-SHARED-SESSIONS.md](MOBAXTERM-SHARED-SESSIONS.md) :
  - Une source est un nom et le chemin d'un fichier `.mxtsessions`, en général sur un partage
    d'équipe ou un dossier synchronisé ; les variables d'environnement sont acceptées
    (`%OneDriveCommercial%\...`). Chaque source activée est lue au démarrage, à côté de
    l'arborescence locale, qui ne l'attend pas (un partage injoignable met le délai réseau à
    échouer), et apparaît dans l'arborescence des sessions comme une racine à part, sous les dossiers locaux, avec sa propre
    icône. Ses dossiers MobaXterm se rangent dessous, et un dossier local du même nom n'est jamais
    fusionné avec un dossier partagé
  - Les sessions SSH, RDP, SFTP, Telnet et VNC d'un fichier partagé sont chargées. FTP, WSL et les
    autres types sont ignorés, de même qu'une session Telnet ou VNC passant par un rebond SSH et
    qu'une session SSH, Telnet, VNC ou SFTP passant par un proxy et qu'une session RDP qui
    s'authentifie auprès de sa passerelle RD Gateway par carte à puce (une connexion directe
    contournerait le bastion, le proxy ou la passerelle) ; chaque session ignorée est listée avec sa
    raison dans le rapport d'import. Une session RDP passant par une passerelle RD Gateway jointe
    avec un mot de passe garde cette passerelle.
    Le dossier de départ distant d'une session SFTP n'est pas repris, et une session SFTP partagée
    mémorise son mot de passe par utilisateur comme une session SSH
  - Les sessions partagées sont en lecture seule dans Heimdall et continuent d'être modifiées dans
    MobaXterm : elles se connectent, s'ouvrent en vue scindée, copient leur hôte et affichent leur
    état comme toute autre session, mais ne peuvent être ni modifiées, ni renommées, ni dupliquées,
    ni déplacées, ni réordonnées, ni supprimées, ni mises en favori, et rien ne se glisse hors d'un
    dossier partagé ni dedans. Un cadenas sur la ligne nomme la source. Une sélection qui contient
    une session partagée garde Connecter et refuse les autres actions groupées, en disant combien de
    sessions partagées elle contient
  - Une source illisible (fichier absent, illisible ou trop volumineux) garde sa racine dans
    l'arborescence avec une marque d'erreur et la raison au survol, et n'affiche aucune session. Un
    fichier de plus de 16 Mo est trop volumineux, comme celui qui dépasse 16 Mo pendant sa lecture :
    la lecture s'arrête là
  - La carte des paramètres indique ce que chaque source contient après sa dernière lecture.
    **Recharger** relit les sources enregistrées et actualise l'arborescence sans redémarrage ;
    enregistrer une modification des sources, des variables d'import MobaXterm ou des seuils du
    rapport les recharge aussi. Une modification de `SharedSourceReloadDebounceMs` atteint la
    surveillance des fichiers aussitôt, sans relire aucun fichier
  - Les commandes post-connexion d'une session partagée s'approuvent par utilisateur : Heimdall
    demande avant de les saisir, en énumérant chaque commande, retient l'approbation pour ces commandes exactes, et redemande quand
    le fichier partagé les change, ou change la route de passerelle ou le port Telnet (les approbations données avant cette règle sont redemandées une fois). Les approbations sont une confiance personnelle : elles ne sont
    jamais exportées ni importées avec les paramètres, et **Valeurs par défaut** les efface tout en
    conservant les sources elles-mêmes. Retirer une source oublie les approbations de ses sessions
  - L'en-tête de session nomme la passerelle partagée par laquelle passe une session partagée
  - Rechargement automatique : le fichier de chaque source activée est surveillé (y compris les
    enregistrements atomiques des éditeurs et des clients de synchronisation, qui écrivent un fichier
    temporaire puis le renomment par-dessus l'original). Une fois le fichier resté calme pendant
    `SharedSourceReloadDebounceMs` (1500 ms par défaut), cette source seule est relue et
    l'arborescence suit, en gardant les dossiers dépliés et la sélection ; la ligne d'état indique
    "Sessions partagées mises à jour : <nom>, N sessions". Un fichier verrouillé ou à moitié écrit
    est relu jusqu'à `SharedSourceReloadRetryCount` fois (5 par défaut), à
    `SharedSourceReloadRetryDelayMs` d'intervalle (1000 ms par défaut). S'il reste illisible, ne se
    lit pas comme un fichier de sessions ou ne contient soudain plus aucune session, les sessions
    précédentes sont conservées et la source dit pourquoi : une source qui fonctionne n'est jamais
    remplacée par une source vide. Un rechargement ne touche jamais aux sessions ouvertes ; si une
    session disparaît du fichier pendant qu'elle est ouverte, elle reste ouverte, et une reconnexion
    ultérieure indique que le profil est introuvable. Une source dont le dossier n'existe pas encore
    (un partage monté plus tard) ou dont le système a abandonné la surveillance (une coupure
    réseau) est réessayée toutes les 30 secondes, et relue dès qu'elle est de nouveau surveillée
  - Copie hors ligne : après chaque lecture réussie, le fichier brut et sa provenance (chemin, heure,
    SHA-256) sont conservés dans `SharedSessionCache` sous le dossier de données, avec les mêmes ACL
    restreintes que les fichiers de configuration. Quand le fichier est absent ou illisible, les
    sessions sont lues depuis cette copie, par le même analyseur et le même filtrage que le fichier
    lui-même. La racine de la source affiche alors "copie hors ligne du <date>", avec la raison au
    survol, et la carte des paramètres indique la même chose. Supprimer une source supprime sa
    copie ; les copies ne sont jamais écrites dans servers.json, dans un export des paramètres ni
    dans le dépôt
  - Rapport d'import : chaque lecture réussie d'une source produit un rapport de ce que son fichier
    contient et que ses responsables voudront peut-être corriger. Il est informatif : il n'empêche
    jamais une session de se charger et n'en modifie aucune. Il liste, avec le dossier, la session
    et une courte explication :
    - les sessions ignorées et pourquoi (type non pris en charge, hôte absent, passerelle
      inutilisable, nom en double dans un dossier, ligne mal formée), et les sessions que le filtrage
      des sessions partagées refuse, chacune avec sa raison : un protocole autre que SSH, SFTP, RDP, Telnet ou VNC, un
      hôte qui n'est ni un nom d'hôte ni une adresse valide, une passerelle hors de la source, ou une
      passerelle que le fichier ne définit pas (ou définit avec un hôte refusé)
    - les variables `[NOM]` non résolues
    - nom et hôte différents : le nom de la session n'est ni l'hôte ni le premier élément de l'hôte
      (ce qui précède le premier point), sans tenir compte de la casse ; un hôte donné par une adresse
      IP n'est pas vérifié
    - passerelles inhabituelles : dans un dossier d'au moins `SharedReportGatewayMinFolderSessions`
      sessions (3 par défaut) où un même chemin (une passerelle, ou une connexion directe) est pris
      par au moins `SharedReportGatewayMajorityPercent` pour cent d'entre elles (60 par défaut), les
      sessions qui prennent un autre chemin ; un dossier sans telle majorité n'en a aucune. Seules
      comptent les sessions SSH et RDP, les types qui peuvent nommer un rebond dans MobaXterm. La
      passerelle est nommée telle que le fichier l'écrit, variables non résolues (`[DAS]@bastion`,
      pas l'identifiant qu'elle donne une fois résolue)
    - hôtes en double : deux sessions ou plus d'un même dossier qui joignent le même hôte avec le
      même protocole (une session SSH et une session RDP ou SFTP vers un même hôte ne sont pas des
      doublons)
    - erreurs de copie probables : une paire en double dont une session ne porte pas le nom de son
      hôte et l'autre si. Les deux constats décrivent une seule ligne copiée dont l'hôte n'a jamais
      été changé : le nom et hôte différents et les deux doublons sont signalés une seule fois, sur
      la session à corriger
  - Gravité : une passerelle inhabituelle est une information (souvent une session acheminée exprès
    par un autre bastion) ; tout autre constat est un avertissement
  - La racine de la source dans l'arborescence affiche le nombre d'avertissements à côté de son nom
    (aucun pour un rapport qui ne contient que des informations), et son menu contextuel propose
    **Afficher le rapport d'import** ; la carte des paramètres a un bouton **Rapport** sur chaque
    source qui a des constats. Les deux ouvrent la même fenêtre en lecture seule : les totaux par
    gravité, le nombre de constats par vérification, puis les constats par vérification sous un
    titre qui nomme leur gravité, avec **Copier** (texte brut) et **Exporter en CSV** (une colonne
    de gravité ; chaque cellule neutralisée contre l'injection de formules). Quand un rechargement
    change le nombre d'avertissements, la ligne d'état l'indique
  - Les mots de passe sont personnels : un fichier partagé n'en fournit jamais. Quand l'agent SSH ne
    propose aucune clé, ou une fois que le serveur a refusé celles qu'il propose (jusqu'à la
    fermeture de Heimdall), le mot de passe d'un bastion partagé et celui d'une session SSH
    partagée sont demandés avant la connexion, avec **Mémoriser ce mot de passe sur cet ordinateur** (décoché
    par défaut). Un mot de passe mémorisé est gardé une fois que le serveur l'a accepté, dans
    `shared-session-secrets.json` sous le dossier de données, scellé avec DPAPI pour le compte
    Windows, et rangé sous l'hôte, le port et l'identifiant du bastion, ou sous la session, son
    hôte, son port et son identifiant : un fichier qui envoie une session vers un autre hôte ou un
    autre identifiant fait redemander. Un mot de passe que le serveur refuse est oublié, comme celui
    que cet ordinateur ne peut plus ouvrir. Il n'est jamais exporté ni importé, jamais écrit dans le
    fichier partagé, la copie hors ligne ou servers.json, et **Valeurs par défaut** le garde. Chaque
    source de la carte des paramètres a **Oublier les mots de passe enregistrés**, et supprimer une
    source oublie ses mots de passe. La réouverture des sessions au démarrage et **Tout connecter**
    utilisent les mots de passe mémorisés sans jamais demander ; le mot de passe du fournisseur
    d'identifiants externe passe en premier, cherché par l'hôte de la session et non par son nom
    (les deux viennent du fichier partagé, et une recherche par nom donnerait l'entrée d'une
    machine à une session qui pointe ailleurs), et Windows Hello est demandé avant toute lecture d'un
    mot de passe mémorisé. Le panneau SFTP ouvert à côté d'une session SSH partagée se connecte avec
    les mêmes mots de passe
- Les imports de sessions JSON ne contiennent que des profils de serveurs. Les définitions de passerelles SSH vivent dans `settings.json`
  (`AppSettings.SshGateways`), si bien que des jeux de test comme `Heimdall-TestEnv` doivent injecter la
  passerelle correspondante dans la configuration de build d'exécution exacte avant que les sessions tunnelisées puissent la résoudre.

### Mises à jour intégrées
- Vérification des mises à jour au démarrage face à la dernière release GitHub (espacée dans le temps, configurable dans les Paramètres), avec une bannière non bloquante proposant **Voir la release**, **Plus tard** et **Ignorer cette version**
- Section **Updates** dans les Paramètres, avec un bouton **Vérifier maintenant** manuel et la version installée
- Chaque release publie un fichier `SHA256SUMS.txt` afin de vérifier l'intégrité de l'installateur avant de l'exécuter
- L'installateur téléchargé est déposé dans un répertoire à ACL restrictives et maintenu sous un handle interdisant l'écriture, de la vérification jusqu'au lancement ; son SHA-256 (ainsi que l'Authenticode lorsque l'installateur est signé) est revérifié juste avant le lancement élevé, ce qui interdit toute substitution entre vérification et exécution
- La source des mises à jour est fixée au dépôt GitHub du projet à la compilation, et les téléchargements d'actifs sont confinés aux origines GitHub ; rien dans les réglages de l'utilisateur ne peut rediriger le programme de mise à jour
- Une copie que l'installateur n'a pas mise en place (zip portable, déploiement MSI, build lancé depuis son dossier de sortie) est informée qu'une release existe et renvoyée vers la page de publication, au lieu de se voir proposer un installateur qui installerait une seconde copie ailleurs
- Le relanceur refuse d'exécuter l'installateur tant que l'application tourne encore, enregistre pourquoi il s'est arrêté à chaque étape (y compris une invite d'élévation refusée), et ramène l'application même quand son propre amorçage échoue avant le démarrage du script
- Un téléchargement qui cale est interrompu après soixante secondes sans données et signalé comme un échec de téléchargement ; **Ignorer cette version** est affiché dans la section Mises à jour des Réglages avec un bouton pour proposer cette version à nouveau
- Installer une mise à jour enregistre les réglages non sauvegardés, l'état de dépliage de l'arbre des sessions et les bornes de la fenêtre avant la sortie de l'application, comme une fermeture normale; le travail non enregistré dans un éditeur ou un outil est confirmé d'abord, et Annuler arrête la mise à jour

---


---

## Pile technologique

| Couche | Technologie |
|---|---|
| Runtime | .NET 10 (C# 14) |
| Framework UI | WPF (MVVM via CommunityToolkit.Mvvm) |
| Injection de dépendances | Microsoft.Extensions.DependencyInjection |
| SSH/SFTP | SSH.NET 2026.0.1 |
| Rendu du terminal | WebView2 + xterm.js |
| VNC | noVNC (client VNC HTML5 dans WebView2) |
| Éditeur de code | AvalonEdit |
| RDP | ActiveX MsTscAx (WindowsFormsHost) |
| Citrix | Intégration de la CLI StoreBrowse |
| Crypto | System.Security.Cryptography.ProtectedData (DPAPI) |
| Tests | xUnit (tous les projets de test de la solution) |
| Outils intégrés | 59 outils sysops (Ctrl+K → `tools` ou Ctrl+Shift+T) |
| Sérialisation | System.Text.Json |

---

## Architecture

La solution est découpée en 9 projets sources aux frontières de dépendances nettes :

```
Heimdall.App          WPF application (MVVM, views, themes, services)
  +-- Heimdall.Core     Models, security (DPAPI, HMAC, PIN), config, state machine, i18n
  +-- Heimdall.Ssh      SSH engine (SSH.NET), tunnels, Pageant IPC, TOFU, failure classifier
  +-- Heimdall.Rdp      RDP + Citrix engine (ActiveX MsTscAx), credential autofill, StoreBrowse
  +-- Heimdall.Sftp     SFTP/FTP browser (SSH.NET + FluentFTP), remote file editing
  +-- Heimdall.Terminal  Terminal sessions (pipe mode, ConPTY, Telnet), smart paste guard
  +-- TwinShell.*        Terminal emulator core, persistence, and infrastructure components
```

Projets de tests : `Heimdall.Core.Tests`, `Heimdall.Ssh.Tests`, `Heimdall.Rdp.Tests`, `Heimdall.Sftp.Tests`, `Heimdall.Terminal.Tests`, `Heimdall.App.Tests`, `Heimdall.App.UiTests`, `TwinShell.Infrastructure.Tests`.

Voir [docs/fr/ARCHITECTURE.md](ARCHITECTURE.md) pour les décisions de conception détaillées et les diagrammes de flux de données.

---

