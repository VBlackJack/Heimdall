<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - FAQ des réglages

*Also available in English: [../SETTINGS-FAQ.md](../SETTINGS-FAQ.md).*

Settings est un grand écran, et certaines de ses options sont opaques tant qu'on ne sait pas déjà
à quoi elles renvoient. Cette page traite celles-là : les ambiguës, celles qui portent un vrai
compromis, celle dont le libellé induit en erreur, et celles dont la formulation suppose un savoir
que l'interface ne donne jamais. Les options qui font ce que leur nom annonce, comme Thème ou
Taille de police, ne sont pas répétées ici.

Ctrl+, ouvre les Paramètres depuis n'importe où dans la fenêtre, comme un clic sur leur onglet.

Quand une réponse dit qu'un réglage ne fait pas quelque chose, c'est une affirmation mesurée ou
vérifiée dans le code, pas une supposition.

## Comment l'écran Paramètres enregistre

**Rien de ce que vous changez n'est écrit avant d'appuyer sur Enregistrer**, sauf les exceptions
que chaque carte indique. **Enregistrer** n'est actif que tant que des modifications attendent,
et Ctrl+S dans l'onglet Paramètres fait de même. Après un enregistrement, "Paramètres enregistrés"
s'affiche à côté des boutons jusqu'à votre modification suivante. **Annuler les modifications**
rend à chaque modification en attente sa valeur enregistrée. En attente veut dire différent de ce
qui est enregistré : changez une valeur puis remettez-la, et plus rien n'attend. Les modifications
des passerelles SSH et des outils externes restent en attente jusqu'à l'enregistrement ou
l'annulation.

Une carte dont les réglages n'attendent pas simplement l'enregistrement affiche un pictogramme à
côté de son titre : un éclair, une disquette ou une nouvelle fenêtre. Le survol du pictogramme
affiche sa signification, un lecteur d'écran la lit comme nom du pictogramme, et la légende sous
la liste des sections la reprend :

- **S'applique aussitôt, conservé à l'enregistrement** (Apparence) : la langue, le thème et
  l'accent s'affichent dès que vous les choisissez ; Annuler les modifications revient à
  l'apparence enregistrée.
- **S'applique aux sessions ouvertes après l'enregistrement** (Terminal) : un terminal déjà ouvert
  garde sa police, ses couleurs et sa façon de copier le texte.
- **S'applique aux connexions ouvertes après l'enregistrement** (les valeurs par défaut SSH et RDP,
  et Sécurité de la connexion) : une connexion déjà ouverte garde ce avec quoi elle a été ouverte.
- **Enregistré aussitôt, sans passer par Enregistrer** (Arborescence des sessions, PIN d'application,
  Mot de passe maître, clés d'hôtes de confiance, certificats RDP de confiance, certificats web et
  FTPS de confiance) : ils s'écrivent sur-le-champ, et Annuler les modifications ne peut pas les
  reprendre.

Le jeton d'accès de la synchronisation Git est écrit quand vous quittez son champ : cliquer
ailleurs, appuyer sur Ctrl+S, passer à un autre onglet ou fermer Heimdall l'écrivent. Il n'est pas
écrit à chaque frappe, et Annuler les modifications ne peut pas le reprendre. Les autres champs de
la synchronisation Git attendent l'enregistrement.

**Deux réglages demandent confirmation avant de s'activer.** Activer le partage TFTP et
Enregistrer la transcription des sessions demandent chacun une confirmation quand vous appuyez sur
Enregistrer. Refuser n'écrit rien et laisse vos modifications en attente.

**Quand l'enregistrement est refusé**, le message nomme le réglage et le problème, la case en
erreur passe en rouge et son infobulle donne la raison, le bandeau dit combien de réglages
demandent votre attention, et le focus va au premier d'entre eux en ouvrant sa section.

**Si un fichier de configuration est endommagé.** Chaque enregistrement garde le fichier qu'il
remplace comme dernière copie valide, `settings.json.bak` et `servers.json.bak`, à côté de
lui. Si `settings.json` ou `servers.json` n'est plus lisible au démarrage (vide, rempli de
zéros ou tronqué, après une coupure de courant par exemple), Heimdall charge cette copie à la
place, vous dit quel fichier a été restauré et prévient que des changements enregistrés après
cette copie peuvent manquer. L'enregistrement suivant remplace le fichier endommagé. Sans copie
utilisable, le démarrage échoue comme avant.

**Valeurs par défaut** ramène chaque section à sa valeur d'usine, sous forme de modifications en
attente : rien n'est écrit avant l'enregistrement. Il garde votre langue, votre thème et votre
accent, vos sessions et vos passerelles SSH, vos outils externes et le secret de déverrouillage
du fournisseur d'identifiants, la version de mise à jour ignorée, ainsi que votre mot de passe
maître, votre PIN et votre enrôlement Windows Hello. Il désactive en revanche le fournisseur
d'identifiants externe, les exigences Credential Guard et Windows Hello et le partage TFTP, et
réinitialise le délai de
grâce Windows Hello, le délai de verrouillage automatique et la déconnexion au verrouillage ; la
confirmation les énumère. **Réinitialiser les valeurs RDP**, sous les sections RDP, ne touche que ces sections : le
délai de surveillance de connexion RDP, dans Avancé > Diagnostics, garde sa valeur.

**Recherche** - le champ au-dessus des sections trouve un réglage par son libellé ou son aide,
infobulles comprises, sans tenir compte de la casse ni des accents. Il ne compte que ce qui est
affiché pour vous ("Résultat 2 sur 5") ; Entrée passe au résultat suivant, Maj+Entrée au
précédent, en ouvrant au passage sa section et tout panneau replié. Ctrl+F dans l'onglet
Paramètres y place le curseur.

**Modifié** - un réglage dont la valeur diffère de sa valeur d'usine affiche un petit badge
"Modifié" après son champ, avec un bouton **Rétablir** à côté. Un lecteur d'écran lit le badge
"Modifié, valeur par défaut :" suivi de la valeur par défaut, et le bouton "Rétablir la valeur par
défaut :" avec la même valeur. Rétablir remet cette seule valeur par défaut, comme une
modification en attente tapée à la main : rien n'est écrit avant Enregistrer, et Annuler les
modifications la reprend. Les marques comparent ce que l'écran contient maintenant, modifications
non enregistrées comprises, au même fichier d'usine que celui de Valeurs par défaut. La langue, le
thème et l'accent sont marqués aussi, et Rétablir est le seul moyen de remettre leur valeur par
défaut, puisque Valeurs par défaut les garde. Les résolutions prédéfinies sont marquées comme une
liste entière. Trois choses n'ont pas de marque : le secret de déverrouillage du fournisseur
d'identifiants (un secret), la liste des outils externes (vos propres entrées, qu'une
réinitialisation supprimerait) et tout ce qui est enregistré aussitôt (PIN, mot de passe maître,
Windows Hello, Arborescence des sessions, listes d'approbation).

**Trouver les paramètres modifiés**, à côté du champ de recherche, recherche ce badge : le compte
est le nombre de réglages que vous avez changés par rapport à leur valeur par défaut, et Entrée
les parcourt. Ce n'est pas un filtre : les autres réglages restent affichés.

## Fichier de paramètres : exporter et importer

La carte **Fichier de paramètres** de la rubrique Général copie vos préférences vers un autre
ordinateur, ou en garde une sauvegarde.

**Exporter les paramètres...** écrit les réglages tels qu'ils ont été enregistrés en dernier, pas
les modifications en attente. Seuls les réglages que cet écran modifie sont exportés, si bien que
le fichier ne contient jamais de secret : ni mot de passe maître, ni PIN, ni jeton d'accès Git, ni
secret de déverrouillage du fournisseur d'identifiants, ni passerelle SSH, ni position de
fenêtre. Les réglages qui désignent un dossier de votre profil utilisateur
(chemins d'outils, dossier des journaux) appartiennent à cet ordinateur : Heimdall dit combien il
y en a et demande s'il faut les inclure.

**Importer des paramètres...** lit un fichier écrit par l'export. Tout autre fichier, ou une
version que ce Heimdall ne sait pas lire, est refusé et rien ne change. Sinon, il énumère les
réglages qui changeraient, chacun sous le libellé que lui donne cet écran, avec son onglet,
sa section, sa valeur actuelle et sa nouvelle valeur (par exemple "Terminal > Apparence du
terminal > Taille de police : 14 -> 18"), et demande. Si vous acceptez, ils sont chargés comme modifications en
attente et vérifiés comme des valeurs saisies : rien n'est écrit avant d'appuyer sur Enregistrer,
et Annuler les modifications rétablit tout. Un secret ajouté à la main dans le fichier est ignoré.

Les réglages qui décident de ce que Heimdall exécute sur cet ordinateur et de la protection de
vos connexions et de vos secrets viennent en premier, sous **Vérifiez d'abord ceux-ci**, chacun
affiché en entier. Ce qui s'exécute ici : le fournisseur d'identifiants et ses commandes, sa
base et son fichier clé ; les chemins d'outils (Plink, PuTTY, Psftp, OpenSSH, X11, éditeur,
Citrix, Sysinternals, NirSoft et NanaRun) ; chaque outil externe avec son nom et son
exécutable, marqué quand il s'exécute en administrateur, avec ses arguments, son répertoire
de travail et la fenêtre masquée quand ils sont définis ; les sources de sessions partagées ;
les packs d'outils et les dossiers des recettes ; la stratégie d'exécution PowerShell ; et
l'adresse, la branche et les options de la synchronisation Git. Ce qui vous protège : NLA,
l'authentification stricte du serveur et les redirections RDP, micro compris ; Credential
Guard, Windows Hello, le verrouillage automatique et le délai du mot de passe maître ; la
politique cryptographique SSH, l'agent SSH, la vérification SSHFP et l'import de
`known_hosts` ; les opérations SFTP réessayées en root ; l'écriture du presse-papiers par le terminal ; la
transcription des sessions ; le partage TFTP ; et la recherche de mises à jour. Lisez-les avant
d'accepter un fichier que quelqu'un d'autre vous a donné. Les autres changements suivent, et
"et N autres" ne compte qu'eux. Un export retire le nom d'utilisateur
et le jeton d'une adresse de synchronisation Git en `://`, sauf qu'une adresse `ssh://` garde
son nom d'utilisateur et ne perd que son mot de passe. Une adresse de la forme
`utilisateur@hôte:chemin`, ou sans `@`, voyage telle que saisie. Une adresse qui porte plus
d'un `@`, ou qui ne peut pas être lue avec certitude, est laissée hors du fichier :
l'ordinateur qui l'importe garde la sienne.

## Verrouiller Heimdall lui-même

Trois contrôles, dans le même écran, qui ne protègent pas la même chose.

**PIN de l'application** est un verrou d'écran. Heimdall enregistre une empreinte de votre PIN et
compare ce que vous tapez au démarrage. Cela empêche quelqu'un qui s'assoit devant votre machine
déverrouillée de parcourir votre liste de serveurs. **Cela ne chiffre rien.** Vos mots de passe
enregistrés sont protégés par DPAPI que vous posiez un PIN ou non, et qui détient votre fichier
de configuration peut en retirer le PIN.

**Mot de passe maître** est du chiffrement. Ce que vous tapez passe par Argon2id pour dériver
une clé, et cette clé chiffre le trousseau. Sans lui, les secrets enregistrés sont illisibles, y
compris pour un programme tournant sous votre propre compte Windows. C'est celui-là qu'il faut
poser pour protéger vos identifiants au repos.

**Déverrouillage par Windows Hello** ne remplace ni l'un ni l'autre. Il se pose par-dessus le
mot de passe maître, pour déverrouiller d'une empreinte au lieu de le saisir. **Redemander le mot
de passe maître après**, juste en dessous, fixe pendant combien de jours Windows Hello peut
déverrouiller depuis la dernière saisie du mot de passe maître ; ensuite, le mot de passe maître
est demandé une fois. 0 ne le redemande jamais.

**Lequel vous faut-il ?** Si la crainte est un collègue devant votre poste laissé sans
surveillance, le PIN suffit. Si elle porte sur le fichier d'identifiants lui-même, seul le mot
de passe maître y répond. Les deux se cumulent, et poser un PIN en pensant obtenir le second
protège beaucoup moins qu'il n'y paraît.

**Verrouillage auto après inactivité** et **Déconnecter les sessions au verrouillage** demandent le mot de passe
maître : sans lui, il n'y a rien derrière quoi verrouiller l'espace de travail, et les deux restent
grisés, avec une ligne qui dit pourquoi, tant que le mot de passe maître n'est pas activé. 0
désactive le verrouillage automatique.

## Sécurité

**Vue d'ensemble de la sécurité** - la première carte de la rubrique Sécurité liste, une ligne
chacun, les choix de cet écran qui touchent à la sécurité : NLA et authentification stricte du
serveur en RDP, partage TFTP, transcription des sessions, politique d'exécution PowerShell, mot de
passe maître, verrouillage automatique, déconnexion au verrouillage, Credential Guard, Windows
Hello avant la connexion, vérification automatique des mises à jour et import de known_hosts au
démarrage. Elle montre ce que l'écran contient maintenant, modifications non enregistrées
comprises, et marque une ligne "Non enregistré" tant qu'elle diffère de ce qui est enregistré.
Une ligne précédée d'une icône d'avertissement est un choix documenté comme non sûr : NLA
désactivée, TFTP activé, transcription activée, politique d'exécution Bypass ou Unrestricted,
pas de verrouillage automatique avec le mot de passe maître actif, vérification des mises à jour
désactivée, ou import de known_hosts activé. Elle dit pourquoi, et **Aller au paramètre** ouvre
la section, fait défiler jusqu'au réglage et y place le focus. La ligne au-dessus de la liste dit
combien demandent attention, et un lecteur d'écran l'annonce quand elle change. L'authentification
stricte du serveur désactivée est signalée sans être marquée : c'est le réglage par défaut de
Windows, qui avertit et demande.

**Network Level Authentication (NLA)** et **Authentification stricte du serveur** se trouvent dans
la rubrique RDP, sous Certificats, dans la carte Sécurité de la connexion.

**Network Level Authentication (NLA)** - la machine distante vous authentifie *avant* d'ouvrir
une session de bureau. Laissez-la activée. Ne la désactivez que pour des cibles qui ne savent
pas faire, comme la plupart des serveurs `xrdp` Linux, qui n'implémentent pas CredSSP du tout.
Sans NLA vous arrivez sur l'écran de connexion distant au lieu d'être connecté directement.
En mode externe sans NLA, Heimdall ne transmet pas votre mot de passe enregistré à
`mstsc.exe` : rien ne vérifie l'identité du serveur sur ce chemin, l'invite Bureau à distance
vous le demande donc, et un avis explique pourquoi. En mode embarqué sans NLA, le mot de passe
enregistré n'est transmis que si vous avez approuvé le certificat du serveur ; sinon la session
s'ouvre avec le nom d'utilisateur renseigné et un avis indique que le mot de passe n'a pas été
envoyé.

**Authentification stricte du serveur** - refuse de se connecter si l'identité du serveur ne
peut pas être vérifiée. Désactivée par défaut, parce que beaucoup de serveurs RDP internes
utilisent des certificats auto-signés, invérifiables par construction. L'activer est plus sûr
et cassera les connexions vers ces serveurs.

**Exiger Credential Guard** - refuse de démarrer une session RDP, embarquée ou externe (via
mstsc), si Windows Credential Guard ne tourne pas sur **votre** machine. Credential Guard isole
les secrets que votre poste garde en mémoire ; ce n'est pas Remote Credential Guard et cela ne
change pas la façon dont les identifiants sont envoyés au serveur distant. Le contrôle porte sur
votre machine locale, pas sur la cible. Une session est aussi refusée quand l'état de Credential
Guard ne peut pas être lu, ou n'est pas lu en 10 secondes.

**Exiger Windows Hello avant la connexion** - demande votre facteur Windows Hello avant
qu'une connexion démarre. **Revérifier après** fixe la durée de validité d'un contrôle réussi,
pour ne pas être sollicité à chaque onglet.

## Identifiants depuis un coffre externe

**Utiliser un fournisseur d'identifiants externe** - permet à Heimdall d'obtenir un mot de passe
en exécutant une commande, typiquement le CLI d'un gestionnaire comme KeePassXC, Bitwarden ou
1Password.

**Commande nom d'utilisateur (facultatif)** - celle-ci passe facilement inaperçue et elle
répond à une plainte fréquente. Sans elle, seul le *mot de passe* vient du coffre et le nom
d'utilisateur reste celui du profil. Renseignez-la et le nom est récupéré aussi, par une
seconde commande - mais seulement pour un profil qui n'a pas de nom d'utilisateur à lui : un
profil qui en nomme un le garde, et la commande ne tourne pas. Quand elle tourne, le coffre est
déverrouillé une seconde fois pour cette connexion.

**Secret de déverrouillage** - transmis sur l'entrée standard de la commande, pour les coffres
qui doivent d'abord être déverrouillés. Bitwarden et 1Password exigent en plus une session
établie hors de Heimdall (`BW_SESSION`, `op signin`) ; Heimdall ne l'établit pas pour vous. Le secret est effacé de la mémoire quand l'espace de travail se verrouille et rétabli au déverrouillage.

**Utiliser uniquement la première ligne de sortie** - désactivé par défaut. Certains CLI
(KeePass2 KPScript, `pass`) impriment le secret suivi d'autres champs : activez-le pour ceux-là.
Les préréglages KPScript et `pass` l'activent d'eux-mêmes. Laissez-le désactivé si votre mot de
passe contient légitimement un saut de ligne. Dans les deux cas, seul le saut de ligne final est
retiré : un mot de passe qui commence ou finit par une espace la garde.

**Délai d'expiration de la commande** - combien de temps la commande de mot de passe peut tourner
avant que Heimdall y renonce, de 1000 à 120000 ms. Augmentez-le pour un coffre qui vous demande de
confirmer chaque requête. Quand il expire, Heimdall arrête la commande et tous les processus qu'elle
a lancés : un `gpg-agent` démarré par `pass` ou `gopass` pour cette recherche est arrêté aussi, avec
la phrase de passe qu'il gardait en cache.

L'entrée du coffre est cherchée par le **Nom de l'entrée du coffre** du profil si vous en
renseignez un, et par le nom affiché du profil sinon. Renseignez-le quand l'entrée de votre
coffre ne porte pas exactement le même nom que celle de Heimdall.

**Tester** - saisissez le nom d'une entrée de votre coffre dans **Entrée du coffre à
rechercher**, puis cliquez sur **Tester** : la commande est exécutée pour cette entrée, comme
pour une connexion. Le résultat dit si le mot de passe a été trouvé (et le nom d'utilisateur,
si une commande de nom d'utilisateur est renseignée), si l'outil est introuvable, ou si la
commande a dépassé le délai.

Un profil SSH ou SFTP qui se connecte par une clé interroge quand même le coffre, sans bruit : le
mot de passe part avec la clé pour un serveur qui demande les deux, et une entrée absente n'est
pas signalée. Avec une commande de nom d'utilisateur (ou le Gestionnaire d'identifiants), le nom
d'utilisateur SSH d'un profil devient facultatif, puisque le coffre le fournit. Le nom de l'entrée
du coffre d'un profil se trouve dans son onglet Général, sous **Coffre externe**. Quand une
restauration ou le bouton Reconnecter d'un onglet n'obtient pas le mot de passe, la raison
s'affiche dans la barre d'état plutôt que dans une fenêtre.

## RDP et mémoire

**Rendu accéléré par le matériel** - **désactivé par défaut depuis la v2026.082401, et c'est le
réglage qui compte le plus.** Quand il est actif, le contrôle RDP construit un périphérique
Direct3D et son contexte de décodage pour chaque session ouverte. Trois sessions simultanées en
1920x1080 ont mesuré 1146 Mo avec, 763 Mo sans : un tiers de l'empreinte et 840 handles Windows
de moins. La contrepartie est que le décodage passe sur le processeur : aucune différence n'a été
mesurable sur des bureaux immobiles ni sur du texte qui défile, et une session affichant de la
vidéo n'a pas été mesurée. Réactivez-le, globalement ou pour un seul serveur, si une session
paraît moins fluide.

**Conserver le cache bitmap sur disque - à lire.** Cette case s'appelait "Cache bitmap", un nom
qui induisait en erreur, elle a donc été renommée. Elle décide si le cache bitmap est écrit
**sur disque** entre deux sessions, pour qu'une reconnexion le réutilise au lieu de tout
redessiner. **Elle ne pilote pas le cache en mémoire.** La décocher ne libère aucune mémoire et
vous coûte le cache disque. Laissez-la active.

**Profondeur de couleur** - 32 bits par défaut. La baisser à 16 bits n'a économisé aucune
mémoire mesurable. Baissez-la si vous manquez de bande passante, pas si vous manquez de
mémoire. Les valeurs acceptées sont 16, 24 et 32 : ce sont les profondeurs que le contrôle
Bureau à distance et le format `.rdp` connaissent, et une profondeur plus basse dans un fichier
importé (un profil mRemoteNG en 256 couleurs ou 15 bits, un `session bpp` sous 16) est ramenée
à 16, ce que la session recevait déjà avant que la borne ne le dise.

**Largeur, Hauteur** - la taille du bureau d'une nouvelle session, et les autres réglages dont
l'effet sur la mémoire a été mesuré : une session plus petite coûte environ 86 Mo de moins qu'en
1920x1080. Avec la **Résolution dynamique** active, la session suit plutôt la fenêtre de Heimdall.

**Préréglages de résolution** - les tailles qu'une session embarquée propose dans son menu de
résolution, une `LARGEURxHAUTEUR` par ligne. La liste est vérifiée quand vous quittez le champ : la
largeur doit être comprise entre 200 et 7680 et la hauteur entre 200 et 4320. Une ligne hors norme
est citée dans l'erreur et l'enregistrement est refusé jusqu'à sa correction ; rien n'est retiré
dans votre dos.

Les mesures complètes sont dans [Mémoire RDP et réglage des sessions](RDP-PERFORMANCE.md).

**Avertir au-delà de ce nombre de sessions ouvertes** - au-delà de ce nombre de sessions
intégrées, un bandeau dit ce qu'elles coûtent ; rien n'est refusé. Chacune coûte environ 194 Mo,
surtout en RDP. Le volet SFTP ouvert à côté d'une session SSH et le volet de fichiers d'un shell
local ne sont pas comptés.

**Résolution dynamique** - laisse la session se redimensionner avec la fenêtre au lieu de se
reconnecter. Laissez actif, sauf si un serveur se comporte mal quand la résolution change en
cours de session.

**Multi-écran** - étale la session sur vos écrans. Cela multiplie la géométrie de session, donc
le coût mémoire.

## Les délais, et pourquoi il y en a tant

Les délais avancés existent parce que des pannes différentes demandent des patiences
différentes. Vous n'avez presque jamais besoin d'y toucher.

**Délai du watchdog de connexion RDP** - combien de temps attendre avant de déclarer la
connexion en échec. Augmentez-le pour des serveurs lents ou lointains. 0 désactive la
surveillance.

**Délai de stabilisation de la résolution après connexion** - une pause avant d'autoriser le
redimensionnement, pour qu'une session encore en train de négocier sa géométrie ne soit pas
redimensionnée aussitôt. 0 supprime la pause.

**Délai d'attente de l'auto-remplissage des identifiants** - combien de temps Heimdall guette
l'invite d'identifiants d'une session RDP, embarquée ou externe, pour la remplir. Dans une
session embarquée dont le profil a un mot de passe enregistré, il décide aussi du temps laissé
pour s'identifier, y compris quand vous saisissez le mot de passe parce que le serveur a refusé
celui du profil : ce délai ou celui du watchdog de connexion, le plus long des deux, plus
15 secondes. Sans mot de passe enregistré, ou quand Heimdall ne l'envoie pas parce que
l'identité du serveur n'est pas vérifiée et que NLA est désactivé, seul le watchdog de
connexion s'applique. Avec le watchdog à 0, il n'y a pas de limite.
Quand le profil indique une passerelle RD, Heimdall ne surveille pas l'invite, car elle peut être
celle de la passerelle alors que le mot de passe enregistré est celui du serveur : saisissez
vous-même le mot de passe de la passerelle. Une session embarquée a alors l'attente longue, avec
ou sans mot de passe enregistré, sauf si le watchdog est à 0. Heimdall abandonne donc plus tard
quand une passerelle ne répond pas : après 105 secondes avec les réglages par défaut, au lieu de 45
auparavant sans mot de passe enregistré.

**Délai de nettoyage du fichier .rdp et des identifiants** - le mode externe écrit un fichier
`.rdp` temporaire et un identifiant ; c'est le délai avant suppression, pour laisser à
`mstsc.exe` le temps de les lire. Si Heimdall se ferme avant la fin du délai, les deux sont
supprimés à la fermeture ; après un plantage, ils sont récupérés au démarrage suivant ou au
prochain lancement externe.

**Contrôles Bureau à distance inactifs gardés pour réemploi** et **Expiration d'un contrôle
inactif** - quand un onglet RDP embarqué se ferme, son contrôle est gardé vivant pour que la
connexion suivante le réemploie au lieu de payer environ 66 handles noyau pour un nouveau ;
chaque contrôle inactif retient environ 300 Mo. Le premier réglage dit combien en garder (0 à 8,
0 crée un contrôle par session), le second combien de minutes un contrôle inactif est gardé avant
que sa mémoire soit rendue (0 le garde jusqu'à la fermeture de Heimdall). Les deux s'appliquent
sans redémarrage. Voir [RDP-PERFORMANCE.md](RDP-PERFORMANCE.md).

**Intervalle de maintien de session** et **Intervalle anti-inactivité**, dans la rubrique RDP,
sont deux choses différentes. Le maintien est du trafic protocolaire qui empêche le *serveur* de
couper une session inactive. L'anti-inactivité simule une activité pour que le *bureau* distant
ne se verrouille pas ; 0 la désactive.

**Intervalle de maintien SSH** (SSH & SFTP > Session, de 5 à 600 secondes) est l'équivalent SSH
du maintien : la fréquence à laquelle Heimdall envoie des messages de maintien SSH sur les
sessions terminal, SFTP, les tunnels et les passerelles, pour qu'un pare-feu ou le serveur ne
coupe pas une connexion inactive.

## Sondes en arrière-plan

**Activer les sondes de joignabilité en arrière-plan** - désactivé par défaut. Pour l'activer,
cochez la case dans `Paramètres > Avancé > Diagnostics` et enregistrez ; elle reste ensuite cochée.
Les installations où les sondes étaient actives avant ce changement de valeur par défaut les voient
coupées une fois, et recocher la case les conserve. Tant qu'elles sont coupées, l'anneau d'une
session non connectée reste gris et son infobulle donne l'état de la session ; **Tester
l'accessibilité**, dans le menu du clic droit de la session, contrôle une session à la demande et
affiche le résultat dans la barre d'état.

Quand les sondes sont actives, Heimdall ouvre périodiquement une
connexion TCP vers chaque serveur configuré pour colorer la pastille dans l'arbre des sessions.
Les serveurs atteints par une passerelle SSH (définie sur la session ou héritée des réglages par
défaut de son dossier) ou par une passerelle RD ne sont pas sondés, puisque depuis votre poste ils
paraîtraient toujours hors ligne ; l'infobulle de leur anneau indique "Derrière une gateway SSH -
non sondé" ou "Derrière une gateway RD - non sondé".
C'est pourquoi les journaux d'un serveur montrent une connexion courte par intervalle depuis
votre poste, même sans session ouverte. Ce n'est pas une tentative de connexion et cela ne
s'authentifie pas.

**Intervalle de vérification**, **Délai d'expiration des sondes** et **Sondes simultanées max** règlent la
fréquence, la patience et le parallélisme. Laissez l'ensemble désactivé si vous gérez beaucoup de
serveurs et que le bruit dans leurs journaux compte plus que les pastilles d'état.

Un administrateur qui veut les sondes actives pour les nouveaux utilisateurs écrit
`"sessionHealthProbesEnabled": true` dans `config/settings.default.json`, lu au premier démarrage
et par un retour aux valeurs par défaut. L'ancienne clé, `sessionHealthMonitorEnabled`, n'a aucun
effet.

Un administrateur peut interdire les sondes à tous les utilisateurs d'une machine, une machine de
rebond partagée par exemple. La case est alors décochée et grisée, avec une ligne qui dit que votre
organisation l'a définie. Dans un terminal administrateur :

```powershell
reg add "HKLM\Software\Policies\Heimdall" /v SessionHealthMonitor /t REG_DWORD /d 0 /f
```

Redémarrez ensuite Heimdall. Si la journalisation est active, son journal contient alors une ligne
qui commence par `Background reachability probes: off; set by: organisation`. Le détail et les
limites sont dans [SECURITY.md](SECURITY.md#politique-de-machine-des-sondes-de-joignabilité).

## Modes

**Mode RDP par défaut** - `Embedded` rend la session dans un onglet Heimdall. `External` lance
`mstsc.exe` dans sa propre fenêtre, identifiants remplis pour vous (sauf sans NLA, voir Sécurité
plus haut). Le mode externe consomme
plus de mémoire par session mais isole chaque session dans son processus.

**Mode SSH par défaut** - `Embedded` utilise le terminal intégré SSH.NET. `External` utilise PuTTY, ce
qui exige de renseigner **Chemin de PuTTY**. `OpenSsh` exécute Windows OpenSSH (`ssh.exe`) sous
ConPTY après que Heimdall a lui-même décidé de la clé d'hôte du serveur ; `ssh.exe` ne voit qu'un fichier
`known_hosts` temporaire réservé au propriétaire contenant cette clé et ne pose jamais de question sur les clés d'hôte.

**Appliquer à toutes les sessions enregistrées** - à côté de chaque mode par défaut, réécrit le
mode de chaque session enregistrée de ce protocole (celui de SSH ne touche que les sessions SSH)
et enregistre en même temps le mode par défaut choisi. La confirmation dit combien de sessions
vont changer, et l'opération ne s'annule pas. Vos autres modifications en attente dans l'écran
Paramètres restent en attente.

## Journalisation

**Écrire le journal de diagnostic de l'application** écrit le journal propre à Heimdall : ses
événements et ses erreurs. **Enregistrer la transcription des sessions** enregistre en plus le
contenu des sessions terminal dans **Répertoire des journaux de session**. La seconde enregistre
ce que vous tapez et ce qui revient, mots de passe ou jetons renvoyés par le terminal compris :
réfléchissez à l'emplacement de ce répertoire ; Heimdall demande confirmation avant de l'activer.
Un nouveau **Répertoire des journaux de session** est utilisé après le redémarrage de Heimdall.

**Supprimer les transcripts de plus de** (0, la valeur par défaut, garde tout ; sinon de 7 à
3650 jours) supprime les transcriptions expirées au démarrage et à chaque enregistrement des
paramètres. Seules les transcriptions de Heimdall sont supprimées, reconnues à l'en-tête que
Heimdall écrit au début de chacune, si bien que les journaux d'un autre outil rangés dans le même
dossier restent intacts. Une longue transcription découpée en fichiers de suite est supprimée en
entier, et seulement une fois le plus récent de ses fichiers expiré. Une transcription en cours
d'écriture, le journal des événements de connexion et le journal des opérations sur fichiers ne
sont jamais supprimés.

**Réglages qui n'existent plus** - `EnableEventLog`, `EnableSessionPersistence` et
`EmbeddedIdleTimeoutMs` figuraient dans les réglages mais rien ne les lisait : les changer dans
`settings.json` ne faisait rien. Ils sont retirés. Un `settings.json` qui les contient encore se
charge normalement et les garde tels quels.

## Migration depuis l'ancienne version

**Ce que "legacy" désigne ici** - Heimdall a remplacé un outil PowerShell antérieur nommé
**RDPManager**. Cette section ne concerne que ceux qui l'ont utilisé. Si ce nom ne vous dit
rien, rien ici ne vous concerne.

Au premier démarrage, Heimdall cherche dans les dossiers voisins un répertoire `RDPManager`
contenant un `config/servers.json`, et propose de l'importer. Si vous refusez, il prend une
empreinte de ces données pour cesser de vous le demander.

**Proposer la migration au prochain démarrage** annule ce refus. Deux conditions doivent encore
être réunies au démarrage suivant, et c'est la partie qui surprend : l'ancien dossier doit
toujours être là, **et votre liste de serveurs actuelle doit être vide**. Heimdall ne propose
jamais de fondre un import dans un inventaire que vous avez déjà constitué. Cliquez avec des
serveurs déjà configurés et il ne se passera rien au démarrage suivant, sans message pour
l'expliquer.

## Partage de fichiers

**Activer le partage TFTP** (Sécurité > Partage de fichiers) ajoute un petit serveur TFTP au
partage d'un dossier, pour pousser des firmwares et des configurations vers du matériel réseau qui
ne parle rien d'autre. TFTP n'a aucune authentification ni aucun chiffrement : tant qu'un dossier
est partagé, qui atteint le port peut lire chacun de ses fichiers. Le serveur TFTP est en lecture
seule ; il n'accepte aucun envoi. Activez-le sur un réseau de confiance, le temps du transfert,
puis coupez-le.

Cocher la case ne change rien à elle seule : appuyer sur Enregistrer demande une confirmation, et
c'est seulement alors que TFTP est activé et qu'un partage en cours redémarre avec lui. Annuler
les modifications avant l'enregistrement laisse le partage tel qu'il était.

## Passerelles SSH, PuTTY et Plink

**Passerelles SSH** sont des rebonds. Vous déclarez une machine joignable, et Heimdall fait
transiter par elle les sessions vers des machines qui ne le sont pas directement. C'est le
réglage à chercher quand un serveur n'est accessible que depuis l'intérieur d'un réseau que vous
atteignez en SSH.

Renommer une passerelle se répercute aussitôt sur chaque session qui passe par elle : le badge
et l'infobulle dans l'arbre, le panneau de détail et la variable `{Gateway}` des outils
externes. Modifier une passerelle atteint aussi la liste "Via" de chaque outil réseau ouvert,
qui garde sa sélection et compose l'hôte modifié à sa prochaine exécution ; une exécution déjà
en cours garde le tunnel qu'elle a ouvert. Supprimer la passerelle sélectionnée remet l'outil en
connexion directe et le dit sur sa ligne d'erreur. Ce qu'une connexion ouverte affiche sur son
onglet, dans le panneau Tunnels et sur une question de certificat est le nom par lequel la
connexion a été établie, et le reste.

**Chemin vers plink.exe** n'est nécessaire que pour les chemins passant par PuTTY : clés Pageant,
serveurs en keyboard-interactive, et le repli sur Plink. Des fichiers de clés seuls n'en ont pas
besoin. Laissé à sa valeur par défaut (`C:\Program Files\PuTTY\plink.exe`), le champ signifie
"utiliser le Plink fourni avec Heimdall quand il est présent", même si PuTTY est installé sur la machine ; tout autre
chemin est utilisé tel quel. Un fork de PuTTY installé au chemin par défaut (une version carte à
puce, par exemple) n'est donc plus utilisé tant que le champ ne pointe pas vers lui à un autre
emplacement. **Chemin de PuTTY** n'est nécessaire que si le mode SSH est réglé sur External ; laissé
vide, il est cherché à côté de plink.exe. Un chemin saisi là où il n'y a pas de fichier affiche
"Aucun fichier à cet emplacement." sous le champ ; un champ vide ne dit rien.

**Importer le fichier known_hosts d'OpenSSH au démarrage** (SSH & SFTP > Clés d'hôtes) ajoute les
clés d'hôtes de votre `.ssh/known_hosts` à la liste de confiance de Heimdall à chaque démarrage et
applique ses règles `@revoked` (elles sont appliquées à chaque démarrage, quel que soit ce réglage,
car une révocation ne fait que bloquer des clés). Une clé différente de celle à laquelle Heimdall
fait déjà confiance n'est pas remplacée. Les règles `@cert-authority` ne sont jamais importées en
silence : une AC se porte garante de chaque hôte qu'elle couvre, examinez-les donc dans la boîte de
dialogue Importer les hôtes SSH de confiance, où elles sont décochées par défaut, ou ajoutez-en une
dans l'éditeur des clés d'hôtes, qui demande confirmation. Pour lever une règle `@revoked` venue du
fichier, supprimez-la du fichier et de la liste des clés d'hôtes de confiance.

**Importer known_hosts**, en haut de la carte **Clés d'hôtes approuvées** (SSH & SFTP > Clés
d'hôtes), demande d'abord quel fichier lire : la fenêtre d'ouverture part de votre `known_hosts`
d'OpenSSH quand il existe, et Annuler n'importe rien. Les clés d'hôte et les règles `@revoked` du
fichier choisi sont importées sans étape de revue. Une clé qui diffère d'une clé déjà approuvée
ouvre **Résoudre les conflits known_hosts**, où vous choisissez laquelle garder, et les règles
`@cert-authority` sont laissées de côté (examinez-les dans la boîte de dialogue Importer les hôtes
SSH de confiance). Une ligne dont l'étiquette de type de clé ne correspond pas à sa clé, et une clé
révoquée, sont refusées et comptées dans l'état de l'import.

**Confirmer avant chaque signature de l'agent SSH** (SSH & SFTP > Connexion) affiche l'hôte cible,
le type de clé, l'empreinte et le commentaire avant qu'un agent SSH ne signe une connexion établie
par le client SSH intégré de Heimdall (sessions, SFTP, passerelles, tunnels, déploiement et rotation
de clé). Les connexions qui passent par plink (toutes les sessions avec transfert d'agent activé, et le
nouvel essai par plink après un refus du client intégré, pour une session ou pour une passerelle
SSH unique qui ne désigne aucune clé d'agent), par PuTTY externe ou par OpenSSH de Windows (`ssh.exe`) sont signées par l'agent sans
cette confirmation ; utilisez la confirmation propre à
l'agent s'il en a une. Heimdall essaie le fichier de clé et le mot de passe avant les clés de
l'agent. Si vous refusez une clé, il passe à la clé d'agent suivante, et à toute méthode du profil que
le serveur accepte encore et qui n'a pas encore été essayée ; sinon la connexion échoue comme une
signature refusée. Il ne redemande pas cette clé dans la même connexion. Après
un refus, aucun nouvel essai (plink, repli plink d'une passerelle, nouvel essai du mot de passe
SFTP) ne signe cette clé sans demander. Tant que le réglage est activé, un profil qui utilise l'un de ces chemins
affiche un avertissement dans son éditeur et à la connexion ; la connexion n'est jamais refusée. **Délai de recherche
agent SSH** borne l'attente lors de l'énumération des clés des agents locaux.
Il ne borne pas la signature elle-même : l'agent a toujours 30 secondes pour signer, ce qui vous
laisse le temps de répondre à sa fenêtre de confirmation.

**Politique cryptographique SSH** (SSH & SFTP > Session) permet de choisir globalement entre
`Standard`, `StrictModern` (algorithmes modernes ANSSI / SecNumCloud uniquement) et
`LegacyCompatible`, avec surcharge possible par profil. **Autoriser l'écriture
presse-papiers OSC 52 distante (opt-in)** (Terminal) est désactivé par défaut et n'autorise que
l'écriture bornée à 128 Kio (les requêtes de lecture `?` sont toujours bloquées), une par seconde au
plus et jamais quand l'espace de travail est verrouillé. Le désactiver s'applique aussitôt aux
sessions ouvertes.

**Copier le texte dès qu'il est sélectionné** (Terminal) est désactivé par défaut. Désactivé,
sélectionner du texte ne copie rien : le clic droit ou Ctrl+C copie une sélection que vous avez
faite et qui est encore visible, puis l'efface ; sans sélection de ce type, le clic droit colle et
Ctrl+C interrompt. Activé, sélectionner copie aussitôt, le clic droit colle toujours et Ctrl+C
interrompt toujours, comme dans les versions précédentes. Il s'applique aux terminaux ouverts
après l'enregistrement des paramètres ; le lecteur de sessions enregistrées se comporte comme le
terminal depuis lequel il est ouvert.

**Tentatives max de reconnexion de tunnel** (Tunnels / SSH & SFTP, de 1 à 20, 5 par défaut)
plafonne la reprise automatique opt-in des tunnels manuels et préréglages avec backoff exponentiel
(`2s`-`32s`) en cas de coupure inattendue. La reconnexion s'interrompt en fail-closed sans nouvelle
tentative sur échec de clé d'hôte, clé révoquée, rejet d'authentification, refus de signature agent,
agent SSH qui ne répond pas ou annulation utilisateur. Une reconnexion en arrière-plan n'ouvre
jamais d'invite : quand la clé
d'hôte du serveur n'est pas déjà approuvée, que la passerelle demande une réponse d'authentification
ou que l'agent attend une confirmation de signature, elle s'arrête et la barre d'état dit laquelle
(pour une clé d'hôte : "Rouvrez le tunnel pour la vérifier") ; le bouton **Reconnecter le tunnel**
de sa ligne permet de répondre.

## Détection des outils tiers

**Répertoires Sysinternals, NirSoft et NanaRun** - Heimdall n'embarque pas ces suites. Indiquez
un dossier où vous en avez déjà installé une, et les outils qui s'y trouvent apparaissent dans
la boîte à outils. Laissez vide et Heimdall propose simplement ses outils intégrés. Un dossier
saisi là où il n'y en a pas affiche "Aucun dossier à cet emplacement." sous le champ.

## Éditeur externe

L'éditeur ouvert quand vous modifiez un fichier distant en SFTP. Laissé vide, Heimdall ouvre le
fichier dans le Bloc-notes.

## Où vit la plage d'un réglage, et ce qui se passe en dehors

Chaque réglage numérique qui a une plage recommandée la déclare une seule fois, sur le réglage
lui-même, dans `AppSettings`. Le chargeur, l'écran de réglages, le message que l'écran affiche
et les deux traductions lisent cette déclaration unique ; aucun d'eux ne porte de nombre en
propre. Auparavant, la même borne était écrite à quatre endroits à la main, et elles avaient
divergé.

Les deux lecteurs font des choses différentes d'une valeur hors plage. L'écran de réglages
refuse de l'enregistrer et nomme la borne. Le chargeur, qui lit `settings.json`, garde la valeur
exactement telle qu'elle est écrite et journalise un avertissement qui le dit : un fichier écrit
par un Heimdall plus récent doit survivre à un plus ancien, donc le chargeur ne réécrit jamais
ce qu'il ne comprend pas. Qu'une valeur hors plage ait ensuite un effet se décide là où le
réglage est utilisé. Un réglage dont la valeur "désactivé" est zéro le déclare aussi, et zéro est
accepté sans avertissement.

## Voir aussi

- [Mémoire RDP et réglage des sessions](RDP-PERFORMANCE.md)
- [Guide utilisateur](USER-GUIDE.md)
- [Dépannage](TROUBLESHOOTING.md)
