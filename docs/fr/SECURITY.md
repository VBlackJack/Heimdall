*Ce document est la version française de [../SECURITY.md](../SECURITY.md). / This document is the French version.*

# Notes de sécurité

Ce document consigne les considérations de sécurité connues, les limitations et
les décisions délibérées de défense en profondeur de Heimdall.

## Signaler une vulnérabilité

Signalez toute vulnérabilité suspectée par le signalement privé de GitHub :
[ouvrir un rapport privé](https://github.com/VBlackJack/Heimdall/security/advisories/new).
Le rapport reste visible de vous et du mainteneur seulement. N'ouvrez pas de
ticket public pour un problème de sécurité.

Ce projet ne publie aucune adresse de contact, et la messagerie n'est pas un
moyen pris en charge pour joindre le mainteneur. Les adresses qui apparaissent
dans les métadonnées de commit sont un artefact de la façon dont Git enregistre
la paternité, pas une invitation : elles ne sont pas relevées. La politique
complète, avec les canaux pour les bogues et les questions, est dans
[SECURITY.fr.md](../../SECURITY.fr.md).

## Périmètre du modèle de menace

Heimdall est une application de bureau mono-utilisateur qui stocke localement
les identifiants SSH et RDP au moyen de DPAPI et de HMAC-SHA256, et qui gère
des connexions sortantes. Elle suppose que :

- Le compte utilisateur Windows local est de confiance. Un code malveillant
  s'exécutant sous le même utilisateur peut observer la mémoire de
  l'application.
- Le disque local est de confiance. Les secrets chiffrés par DPAPI sont liés au
  profil utilisateur.
- Le réseau n'est de confiance à aucun bout. L'épinglage TOFU des clés d'hôte
  est la défense principale contre les attaques de type MITM.

Hors périmètre : les installations partagées multi-utilisateurs, la chaîne de
démarrage sécurisé et les attaques sur la chaîne d'approvisionnement visant
SSH.NET ou WebView2. Suivez l'exposition des dépendances avec
`dotnet list package --vulnerable`.

## Vue d'ensemble de la sécurité dans les paramètres

La section `Paramètres > Sécurité > Vue d'ensemble` liste les choix de l'écran
Paramètres qui touchent à la sécurité, une ligne chacun, avec leur état, et
marque ceux documentés comme non sûrs : NLA désactivée, partage TFTP activé,
transcription des sessions activée, politique d'exécution PowerShell `Bypass` ou
`Unrestricted`, mot de passe maître actif sans verrouillage automatique,
vérification des mises à jour désactivée, et import de `known_hosts` au
démarrage activé (il approuve, sans question, les clés que n'importe quel autre
programme a écrites dans ce fichier). L'authentification stricte du serveur
désactivée est signalée sans être marquée, car c'est le réglage par défaut de
Windows, qui avertit et demande. La carte lit les valeurs en attente et marque
non enregistrée une ligne qui diffère du disque : elle décrit ce que
l'enregistrement garderait, pas ce qui tourne. La règle est un seul type pur,
`SecurityPosture`, sous test ; la carte ne décide rien elle-même. Elle ne couvre
que des réglages : il n'existe pas de valeur globale WinRM pour ignorer le
certificat (ce choix se fait par session), ni de politique de clé d'hôte SSH à
signaler (une clé inconnue ou changée demande toujours).

## Limitations connues

### Durée de vie des identifiants en mémoire managée

`System.String` est immuable et réside sur le tas du GC. Les identifiants en
clair transmis à :

- `IMsTscNonScriptable.put_ClearTextPassword` pour le RDP,
- `PasswordAuthenticationMethod` et `KeyboardInteractiveAuthenticationMethod`
  pour SSH.NET,
- `CredentialAutofill.InjectPassword` via `WM_SETTEXT`,

sont brièvement détenus sous forme d'instances `string` avant d'être passés au
code natif. Les tampons `char[]` propriétaires sont remis à zéro quand c'est
possible et les références de champ sont annulées après le transfert, mais le
GC peut conserver des copies jusqu'à la prochaine collecte Gen2. `SecureString`
n'apporte pas de garantie plus forte sur les Windows modernes.

Mesure d'atténuation : verrouillez le poste lorsqu'il n'est pas utilisé. Un
attaquant disposant de primitives de lecture mémoire locales peut extraire les
identifiants des clients SSH et RDP de bureau, celui-ci compris.

### DACL de la mémoire partagée Pageant

`PageantClient.SendMessage` crée un file mapping nommé avec **deux couches de
durcissement** :

1. **DACL self-only** via `SecurityAttributesScope.CreateSelfOnly` - le handle
   de mapping est créé avec un `SECURITY_ATTRIBUTES` explicite dont le SDDL est
   `D:P(A;;FA;;;<currentUserSid>)`. Il écarte les autres comptes. Il n'écarte
   pas les autres programmes du même compte Windows : Windows vérifie le SID de
   l'appelant, pas le processus, et Pageant lui-même lit le mapping grâce à ce
   droit.
2. **Nom de mapping cryptographiquement aléatoire** -
   `RandomNumberGenerator.GetHexString(16)` fournit 64 bits d'entropie dans le
   nom du mapping, ce qui met en échec l'énumération opportuniste par un
   processus malveillant connaissant le PID de Heimdall. Face à un programme du
   même compte, devoir découvrir ce nom est le seul obstacle.

La poignée de main IPC vérifie en outre que la fenêtre Pageant appartient à un
processus dont le nom figure dans la liste blanche de confiance
(`pageant`, `putty`, `plink`, `pscp`, `psftp`, `kitty`, `winscp`,
`keepassxc-proxy`, `keepassxc`) avant d'envoyer le moindre trafic d'agent, ce
qui limite l'usurpation de classe de fenêtre.

### Frontières de journalisation des identifiants

Les chemins de code RDP, SSH, SFTP et de gestion d'identifiants ne journalisent
jamais les noms d'utilisateur, les domaines, la présence d'un mot de passe, la
longueur d'un mot de passe, les mots de passe, les phrases secrètes ni le
contenu des champs de saisie d'identifiants. Côté SSH, un test
de garde statique dédié vérifie que les chemins de connexion SSH n'interpolent
ni ne journalisent jamais de nom d'utilisateur.

**Une seule règle nomme une connexion dans le journal, pour tous les protocoles couverts (SSH, SFTP,
RDP).** Une ligne de journal nomme une connexion par l'id court de son profil (`profile=3f9a1b2c`,
les 8 premiers chiffres hexadécimaux du GUID du profil) et de sa passerelle SSH (`gateway=...`), et
par le protocole. Elle n'écrit jamais le nom affiché du profil, texte libre qui peut nommer un
client, ni l'hôte, ni l'hôte de la passerelle. Une connexion sans profil enregistré s'écrit
`quick connect`, car l'id d'une connexion rapide est construit à partir de l'hôte saisi. Un id qui
n'est pas un GUID (un profil importé garde l'id que son fichier portait) s'écrit `#` suivi des 8
premiers chiffres hexadécimaux de son SHA-256. Un seul utilitaire écrit tout cela, `LogIdentity`
dans `src/Heimdall.Core/Logging`, et une garde statique (`ConnectionIdentityLogGuardTests`) refuse
un appel de journal des bibliothèques SSH, SFTP et RDP, des fichiers SSH, SFTP, RDP, tunnel, Plink,
passerelle et clé d'hôte de l'application, et du chemin de connexion commun, qui interpole un nom
affiché, un serveur distant, une passerelle RD, un hôte ou un membre `.Host`. Exceptions acceptées :
l'adresse de liaison en boucle locale et le port local d'un tunnel ne nomment rien (P3-9), et les
chemins de fichiers et distants passent par le masqueur de chemins ci-dessous (P3-10).

**La même règle couvre maintenant tous les appels `FileLogger` de `src`, pas seulement les fichiers
ci-dessus.** Les appels contrôlés n'écrivent ni le nom affiché d'un profil, le nom de serveur d'une
tâche planifiée, un serveur ou un point de terminaison distant, un membre hôte, le titre d'une
fenêtre, d'un onglet ou d'un volet, ni un id brut de serveur, de session, de profil ou de source de
sessions partagées, qu'il soit interpolé, passé en argument nu ou confié à `string.Format` ou à un
format de localisation, y compris par une variable locale affectée directement depuis l'un d'eux dans
la même méthode. Les
gestionnaires WinRM, web et Citrix, la liste des serveurs (connexion simple et en lot, confiance
d'exécution, fournisseur d'identifiants), le coordinateur de sessions, le service de division, le
gestionnaire de sessions embarquées, le service de fenêtres de session, le modèle de vue des
tunnels, le code des sessions partagées (fournisseur, cache de source, surveillance de source,
rapport d'import), le planificateur de tâches et son modèle de vue, le lecteur et le service de
macros, la saisie automatique RDP (elle garde la classe de la fenêtre et le nom du processus, jamais
le titre d'une fenêtre étrangère, qui peut porter un hôte), l'invite de certificat RDP et le
recadrage de la zone de travail la suivent. En plus de `Profile` et `Gateway`, `LogIdentity` écrit
`Session` (une clé forgée depuis un id de profil GUID s'écrit le profil et son discriminant à 8
chiffres hexadécimaux, pour rapprocher les lignes d'un même onglet, et la clé d'un volet SFTP
compagnon s'écrit comme son onglet SSH suivi de `sftp=` et de son propre jeton ; toute autre clé,
comme un id importé qui ressemble seulement à une clé forgée, n'est jamais décodée et s'écrit
`session=` et sa forme courte, qu'on ne peut pas rapprocher d'une ligne `profile=` ; un onglet
d'outil s'écrit `tool tab`, jamais un profil ni une connexion rapide ; une clé vide s'écrit
`no session` ; quand la valeur est un id de profil, la ligne utilise `Profile`), `Scope`
(`scope=1a2b3c4d`, pour la portée aléatoire d'une invite), `Identifier`, `ScheduledTask` (`task=1a2b3c4d`, avec
le profil seulement si la tâche en a un : une tâche sans id de profil n'est pas une connexion
rapide), `Source` (une seule forme courte par source partagée, `source=1a2b3c4d`) et `Macro`
(`macro=1a2b3c4d`). La forme courte d'un id qui n'est pas un GUID est constituée des 8 premiers
chiffres hexadécimaux de son SHA-256 sans sel : elle cache le texte, mais quelqu'un qui peut deviner
l'id (un nom d'hôte, un nom de client) peut confirmer sa supposition dans le journal. Aucune ligne n'écrit plus le nom d'un dossier de l'arbre
des serveurs, le nom d'une macro, le nom, le chemin ou le dossier surveillé d'une source
partagée, une application Citrix publiée ou l'adresse StoreFront, l'alias d'une entrée OpenSSH
importée, la clé d'une entrée de clé d'hôte ou de certificat de confiance ou le point de
terminaison d'un certificat web de confiance. `ConnectionIdentityLogGuardTests` fait respecter sur tout `src` les noms et les
id bruts du premier paragraphe ; il ne contrôle pas les noms de dossier, de macro, Citrix et
OpenSSH de ce paragraphe, que les modifications ci-dessus ont retirés et que la relecture
maintient hors du journal (les exceptions nommées, chacune avec sa raison, sont listées dans le test ; il n'y en a aucune
aujourd'hui). Le serveur TFTP de l'outil de serveur de fichiers écrit encore l'adresse du client qui demande un
fichier (`EphemeralFileServer.cs`, deux lignes), car cette adresse est la seule raison d'être de la
ligne. Le même serveur de fichiers écrit l'URL d'une requête HTTP refusée (jeton masqué), et le
service de partage de fichiers écrit le dossier partagé et l'adresse locale où il est publié
(`FileShareService.cs`) : ce sont des adresses du partage de la machine elle-même, écrites exprès. Le côté distant d'une session VNC et la sortie d'erreur de `sudo` ne sont plus
écrits : la vue VNC embarquée garde, pour une ligne de console de la page, son niveau (l'un de
quelques niveaux connus, sinon `other`) et la longueur de son texte, et, quand la ligne est une
ligne d'échec de la bibliothèque noVNC fournie (elle commence par "Failed when connecting" ou
"Failed while connected"), la phase (`connecting` ou `connected`), quel que soit l'échec. Le code
de fermeture, cinq chiffres au plus, n'est ajouté que si la ligne est "Connection closed (code:
...)" : la bibliothèque ne l'écrit que pendant la connexion, donc une fermeture en cours de session
n'enregistre aucun code. La raison du serveur après le code n'est jamais lue. Pour un détail de déconnexion (la bibliothèque en envoie rarement : elle
donne le code de fermeture dans sa ligne de console, ci-dessus), elle garde le code de fermeture et
l'indicateur de fermeture propre quand ce sont des nombres ou des booléens, et le nombre de
membres écartés (une charge qui n'est pas un objet JSON donne une ligne fixe avec sa longueur) ;
pour une erreur, l'identifiant court de la session et la longueur ; pour une connexion refusée, la
clé du message, jamais la raison du serveur ni le nom du bureau. La clé peut elle-même varier selon
l'échec (un refus après l'envoi d'un mot de passe a sa propre clé) : le journal ne cache donc pas
qu'un mot de passe a été envoyé, seulement les mots du serveur. Le modèle de vue SFTP garde, pour un
script `sudo` refusé, l'étiquette de l'opération, le code de sortie, la raison quand le code en a
reconnu une (un refus d'entrée ou de chemin) et la longueur de la sortie, jamais la sortie. Ses
autres lignes peuvent encore nommer un chemin ou un nom de fichier, distant ou local
(suppression, chmod, téléversement, restauration du dossier de départ, repli du listage) : le
masqueur de chemins du journal ne remplace que le segment de compte d'un chemin (un chemin distant
`/home/<nom>`, `/Users/<nom>` ou `~<nom>` devient `~`, le dossier du profil courant devient
`%USERPROFILE%` et le segment de compte du dossier `Users` d'un autre compte local devient
`<user>`), et les dossiers et noms de fichier qui suivent restent. `LogSinkExceptionTextGuardTests` refuse, dans un appel de
journal, `stderr`, `stdout`, les flux standard d'un processus, les variables du genre `errorText`,
les membres `Error`, `StandardError`, `StandardOutput` et `Result` de `cmd`, `command`, `result`,
`response` et `process`, `failure.Reason`, et le texte d'un message de page. Sa limite : un texte
construit dans une variable locale d'un autre nom puis journalisé par elle n'est pas suivi, et se
relit à la main. Pas encore couverts : le texte qui atteint le
journal par un paramètre de méthode, un résultat, un délégué de journalisation ou un argument
`ILogger`, que la garde sur les noms ne suit pas (la garde sur le texte d'exception, plus bas,
couvre les délégués et les appels `ILogger` qu'elle liste) ; les
chemins de fichier du lanceur Citrix et du fichier ICA, et un hôte tenu dans une variable locale
d'un autre nom que ceux de la garde (`host`, `target`, `address`), relu à la main, comme les cibles
propres des outils réseau.

Les lignes de journal des bibliothèques SSH et SFTP, de la sonde et du résolveur de clé d'hôte
SSH, et des chemins de vérification préalable de l'agent SSH et de connexion SFTP n'écrivent jamais
l'hôte, le port distant, le nom d'utilisateur, l'empreinte d'une clé ni le texte d'une exception :
un échec est journalisé en texte fixe avec le type de l'exception, ses codes et la méthode qui l'a levée, exceptions internes comprises. La ligne de
mappage d'identifiant hérité nomme le profil par son id court. Les
fichiers SSH, SFTP, tunnel, Plink et known_hosts de l'application elle-même (vue terminal, navigateur
SFTP, outils de clés et d'audit, import known_hosts : chaque fichier de `src/Heimdall.App` dont le nom
le dit) n'écrivent plus non plus le texte d'une exception, vérifié par
`SshAppLogExceptionTextGuardTests`, et ne nomment une connexion que selon la règle ci-dessus. Les fichiers où le texte d'une exception
pourrait porter un identifiant, un jeton, un chemin ou un hôte ne l'écrivent plus non plus : boîtes
de dialogue du coffre et Windows Hello, amorçage d'identifiant WinRM et son nettoyeur, fournisseur
d'identifiant par commande, recherche d'identifiant de la liste des serveurs, serveur de fichiers
éphémère, vue et proxy VNC, vue Citrix, outil d'identifiants par défaut, invite et persistance des
clés d'hôte SSH, et la boîte à outils (Notes, l'éditeur de diagrammes, l'éditeur du fichier hosts,
la carte réseau, les scanners, les audits et les autres outils), dont les lignes ne nomment plus
non plus une note, un fichier, un hôte ou une adresse, vérifié par `TargetedLogExceptionTextGuardTests`. Une garde statique sur
ces fichiers vérifie les noms interpolés dans chaque ligne de journal ; les seuls qu'elle laisse
passer sont l'adresse de liaison et le port locaux (boucle locale) d'un tunnel. Les valeurs passées
par une variable locale ont été relues à la main.

Les lignes de journal de la bibliothèque RDP (`src/Heimdall.Rdp`) et des fichiers RDP de
l'application (gestionnaire, vue intégrée, confiance des certificats, résolveur de profil, crochet
clavier) n'écrivent pas non plus le texte d'une exception : un échec est journalisé avec le type de
l'exception, ses codes et la méthode qui l'a levée (exceptions internes comprises), jamais son texte,
y compris le diagnostic du courtier d'identifiants, qui garde ces éléments au lieu du message. Une garde statique (`RdpLogExceptionTextGuardTests`) vérifie
chaque appel de journal de ces fichiers : `.Message`, une exception entière, son `ToString` ou son
exception interne, et les surcharges du journaliseur qui en ajoutent une. Les lignes RDP de
connexion, de lancement, de remplissage automatique et de certificat suivent la même règle que SSH :
l'id court du profil, jamais le nom affiché, l'hôte, la passerelle RD ni la cible d'identifiant
`TERMSRV/<hôte>`. La ligne d'état de la vue intégrée et son infobulle d'échec
n'affichent plus non plus le texte de l'exception : elles affichent une phrase fixe choisie selon le
type d'échec (`RdpFailureDetail` : une erreur du contrôle avec son HResult, un délai dépassé, un accès
refusé, l'étape d'attestation de passerelle en échec, ou le type et le HResult de tout autre échec).

**Ce que le journal garde d'une exception.** Le texte d'une exception est écrit par celui qui l'a levée (une bibliothèque, le système d'exploitation, un serveur distant) et peut nommer un hôte, un chemin, un compte ou une valeur. Le journaliseur de fichier ne l'écrit donc jamais à partir d'une exception reçue pour un échec géré. `Error`, `Warn` et `Debug` avec une exception écrivent, pour chaque exception de la chaîne (exceptions internes et membres d'une `AggregateException` compris, 5 niveaux et 10 exceptions au plus, avec le nombre de celles laissées de côté), son nom de type court, son HResult, les codes qui ne nomment personne (`win32=` erreur native, `socket=` nom de l'erreur, `http=` erreur et `status=`, `line=` et `col=` d'une erreur JSON, jamais son chemin) et la méthode qui l'a levée (type déclarant et nom de méthode, ni fichier, ni ligne, ni argument). Quand cette méthode est du code du framework, la première méthode de l'application qui l'a appelée suit. `ErrorDetailed` et `WarnDetailed` ajoutent la pile de chaque exception, reconstruite à partir de ses cadres (type, méthode, nom de fichier sans dossier, ligne), jamais copiée comme texte. Une exception de tâche non observée, qui n'est pas un plantage, s'écrit avec `ErrorDetailed`. `ExceptionLogText` dans `src/Heimdall.Core/Logging` s'en charge et ne lit jamais `Message`, `Data`, `Source`, `HelpLink` ni un nom de fichier. La seule exception est `FileLogger.Fatal`, utilisé uniquement par les gestionnaires de plantage du processus (dispatcher, domaine d'application), l'échec au démarrage et la boîte d'erreur de dernier recours : un plantage ne se diagnostique pas sans le texte, donc cette entrée garde le `ToString()` complet de l'exception, avec le segment de compte des chemins masqué ci-dessous. Elle peut encore nommer un hôte ou une valeur : une entrée de plantage se relit avant d'envoyer un journal. `LogSinkExceptionTextGuardTests` liste les appelants de `Fatal` et refuse, dans chaque fichier de `src`, un appel de journal qui lit lui-même le texte d'une exception (son message, une exception entière dans une chaîne, son `ToString`) : l'exception se passe à la surcharge. La même règle couvre les délégués de journal de l'application (`logWarn`, `logInfo`, `warn`, `logger` et similaires, listés par nom dans le test), les aides de diagnostic du journal de session et du journal NDJSON, et tout appel `ILogger`, où l'exception ne peut être que le premier argument. Aucun plafond par fichier ne subsiste : un compte doit égaler son plafond, donc un nouveau site fait échouer la garde. La garde ne suit pas un texte qui arrive au journaliseur par un champ, un paramètre d'une autre méthode ou un résultat renvoyé par une autre méthode ; un second test refuse les flux standard d'une commande distante et le texte d'un message de page dans un appel de journal. Les hôtes, noms d'affichage et valeurs qu'un site d'appel écrit lui-même relèvent des règles ci-dessus, pas de celle-ci.

Les lignes de journal masquent aussi le segment de compte des chemins, car un répertoire personnel nomme son propriétaire. Chaque ligne passe par un masqueur unique dans le journaliseur de fichier : le profil courant devient `%USERPROFILE%\...`, le segment de compte d'un autre `X:\Users\nom` (lecteur, partage administratif ou forme UNC) devient `<user>`, un segment de chemin égal au nom d'utilisateur courant devient `%USERNAME%`, et un `/home/nom`, `/Users/nom` ou `~nom` distant devient `~`. Le reste du chemin est conservé, et les traces de pile et le texte d'une entrée de plantage sont masqués de la même façon. Le masqueur ne supprime ni ne fait échouer jamais une ligne. Résidus : les URL comme `sftp://hôte/home/bob`, les racines personnalisées comme `/u01/jdoe`, une racine OneDrive hors du profil sans nom d'utilisateur et `/root` (pas un nom personnel) ne sont pas masqués ; le journal des opérations n'est pas couvert.

`CredentialAutofill.cs` est l'exemple RDP canonique. Depuis `1d7c78c`, les
diagnostics d'énumération des brokers sont émis sous la forme d'une entrée
Debug par tentative d'autofill, avec un résultat final au niveau Info et une
journalisation Warning uniquement lorsque l'énumération elle-même lève une
exception. Ces diagnostics peuvent inclure des titres de fenêtres du système,
des handles, des PID, des noms de processus et des motifs de rejet, mais jamais
le contenu des champs de saisie. Les titres de fenêtres peuvent contenir des
données identifiant un hôte ; par exemple, `Enter credentials for
server01.corp.local` est fourni par le système ou le client distant et se situe
hors de la politique de cette couche relative aux champs d'identifiants.

### Course à l'allocation de port dans TunnelManager

`TunnelManager.GetEphemeralPort` et `TunnelManager.AllocatePort` réservent un
port éphémère du système, lisent son numéro, le libèrent, puis le retournent.
Entre la libération et le bind réel du tunnel, un autre processus peut
revendiquer le même port. Trois mesures d'atténuation sont en place :

1. Une double vérification dans `OpenTunnelAsync` et `OpenChainedTunnelAsync`
   revalide `IsPortTracked(localPort)` sous `_registryLock` et libère la
   session en cas de collision.
2. `StartForwardedPortWithRetry` encadre les appels réels à
   `ForwardedPortLocal.Start()` et `ForwardedPortDynamic.Start()` par une
   nouvelle tentative bornée (3 essais, 50 ms d'espacement) uniquement sur
   `SocketException(AddressAlreadyInUse)`. Les autres erreurs de socket et les
   exceptions non liées aux sockets se propagent immédiatement, sans nouvelle
   tentative. Cela couvre le cas courant où un autre processus local détenait
   le port de façon transitoire.
3. Les ports locaux intermédiaires des tunnels chaînés bénéficient du même
   traitement. `ForwardedPortRemote.Start()` non (bind côté serveur, surface de
   course différente).

Les appelants peuvent encore observer `SshFailureCode.PortInUse` lorsque le
port est réellement occupé ; réessayer est sans danger à n'importe quelle
couche.

### Les points d'accès locaux des tunnels ne sont pas authentifiés

Chaque point d'accès local qu'ouvre un tunnel - la redirection locale, le proxy
SOCKS d'un profil avec `SocksProxyPort` et les redirections intermédiaires d'une
chaîne de passerelles - n'écoute que sur une adresse de bouclage
(`LoopbackBinding` refuse tout ce qui sort de `127.0.0.1`-`127.0.0.254` ; une
redirection de session ou un `LocalForward` de profil peut aussi se lier à `::1`, le
bouclage IPv6, et à rien d'autre hors de cette plage), et aucun ne demande qui se connecte. C'est le modèle de `ssh -L` et `ssh -D` : tout
processus de la même machine peut se connecter à ces ports tant que le tunnel
est ouvert, et atteindre ce que la passerelle atteint avec la session
authentifiée de l'opérateur.

Sur un poste mono-utilisateur, c'est le compromis attendu. Sur une machine
partagée par plusieurs utilisateurs à la fois, comme un hôte de session Bureau
à distance servant de rebond, les processus des autres utilisateurs partagent
l'interface de bouclage. Sur un tel hôte, préférez une redirection simple vers
la seule destination utile à un proxy SOCKS, et fermez les tunnels quand la
session qui en avait besoin se termine.

Une redirection distante (`-R`) est le cas inverse : Heimdall demande au serveur
une écoute sur une adresse de bouclage et la redirection aboutit sur un port de
bouclage de cette machine, mais c'est le serveur qui décide où il écoute. Un
serveur avec `GatewayPorts yes` peut quand même lier le port sur toutes les
interfaces, et Heimdall ne peut pas l'empêcher ; gardez `GatewayPorts` à `no` sur
les serveurs où vous utilisez des redirections distantes. La boîte de dialogue de
nouveau tunnel, celle de redirection de port à chaud et celle du serveur affichent un
rappel en ce sens quand une redirection distante est en cours de configuration.

Un tunnel ne survit pas à ce qu'il sert. Un tunnel dont la connexion à la
passerelle est perdue, sur n'importe quel saut, est fermé et son port libéré
(`TunnelManager` vérifie toutes les 15 secondes et à chaque erreur d'un client
SSH). Un processus de tunnel Plink est placé dans un objet job Windows marqué
kill-on-close (`PlinkProcessJob`) : il se termine avec le processus de
Heimdall, quelle que soit la façon dont celui-ci se termine, et un plantage ne
laisse plus de redirection authentifiée sans propriétaire sur l'adresse de
bouclage. Quand le job ne peut pas être mis en place, plink s'exécute comme
avant et la raison est journalisée.

Un tunnel Plink tient sa promesse de bouclage seul, quels que soient les réglages
PuTTY de l'utilisateur. La redirection est toujours écrite avec son adresse de
liaison (`-L 127.0.0.1:<port>:<hôte>:<port>`, ou l'alias `127.0.0.x` du tunnel),
`-a` et `-x` interdisent le transfert d'agent et de X11, et plink charge une
session enregistrée temporaire et propre (`-load`) qui ne copie rien de
"Default Settings" et n'écrit que des valeurs sûres (`LocalPortAcceptAll`,
`AgentFwd`, `X11Forward`, `PortForwardings`, `ProxyMethod`, `RemoteCommand`,
`LogType`, `AuthGSSAPIKEX` et les autres réglages qui pourraient exposer ou
détourner le tunnel). `AuthGSSAPIKEX` est forcé à 0 parce qu'un échange de clés
GSSAPI n'envoie aucune clé d'hôte : il contournerait l'épinglage de la clé
d'hôte (l'authentification GSSAPI de l'utilisateur reste inchangée). Si cette
session ne peut pas être écrite sous
`HKCU\Software\SimonTatham\PuTTY\Sessions`, le tunnel est refusé et plink n'est
pas lancé. La vérification du propriétaire est exacte : une écoute sur `0.0.0.0`
n'est jamais prise pour le point de terminaison de bouclage, et le tunnel est
refusé comme non attesté. Le terminal Plink interactif charge la même session
propre, plus la taille initiale du terminal : rien de "Default Settings" ne
l'atteint non plus. Les options du profil (transfert d'agent, compression, X11)
s'appliquent toujours via `-A`, `-C` et `-X`. Si cette session ne peut pas être
écrite, le terminal démarre quand même, sans `-load`, à la taille par défaut et lit alors "Default Settings" comme avant. Tout le reste de ce qui est réglé dans "Default Settings" de PuTTY (proxy, fichier de clé, nom d'utilisateur, keepalives, préférences d'algorithmes, transfert X11) ne s'applique plus à ce terminal ; le régler sur le profil. Les keepalives suivent l'intervalle keep-alive SSH des réglages de Heimdall.

Le lancement interactif de Plink passe `-no-antispoof`. La raison n'a pas été
consignée à l'ajout de l'option (première version) ; la raison reconstituée est
qu'en mode tube plink n'a pas de console où afficher sa bannière "Access
granted. Press Return to begin session." et attendre Entrée, si bien que la
session resterait bloquée là. Le risque résiduel est qu'un serveur peut afficher
une ligne qui imite une invite locale ; le mot de passe ne passe jamais par ce
canal, il est transmis avec `-pwfile`.

### Modèle de confiance des clés d'hôte SSH

Les décisions de confiance sur les clés d'hôte sont résolues **avant** le
`Connect()` réel, via une sonde de pré-authentification
(`SshConnectionFactory.ProbeHostKeyAsync` avec `NoneAuthenticationMethod`). La
connexion réelle utilise ensuite un `PinnedFingerprintVerifier` strict et
synchrone qui n'accepte que l'empreinte pré-résolue, ou une clé dont une
`@cert-authority` approuvée se porte garante pour cet hôte. Il applique de
nouveau les règles de certificat (`HostCertificateRules`) : un certificat
révoqué ou non valide est refusé même si sa clé est épinglée. Le callback
`HostKeyReceived` de SSH.NET n'effectue aucun travail asynchrone, aucun dispatch
UI et aucun appel à `IHostKeyVerifier.VerifyAsync` depuis son intérieur - cet
invariant dispose d'un test de non-régression dédié
(`IHostKeyVerifierIntegrationTests.AttachHostKeyVerification_RejectsInteractiveVerifierSynchronously`).

Les chemins d'exécution de production exigent `HostKeyStore` et
`IHostKeyVerifier` au niveau du type pour les points d'entrée SSH, SFTP,
tunnel, sudo et édition distante. `RejectingHostKeyVerifier.Instance` est le
vérificateur fail-closed sûr pour les tests ou les contextes non interactifs ;
`AutoAcceptHostKeyVerifier.Instance` est réservé aux flux de test explicites
qui nécessitent une acceptation à la première utilisation.
`ToolGatewayConnector` refuse d'acheminer le trafic d'un outil à travers une
passerelle qui n'a pas encore d'empreinte épinglée, sauf si une règle
`@cert-authority` approuvée la couvre : une telle passerelle n'est acceptée que
si elle présente un certificat valide de cette autorité qui la nomme. Sinon,
l'utilisateur doit d'abord mener une session SSH interactive normale afin que la
clé d'hôte soit capturée dans `HostKeyStore` par le chemin de confiance
confirmée. Le refus dit si la clé n'est pas approuvée, si elle est révoquée ou
si son certificat est invalide. Le test de parcours de la fenêtre de passerelle
suit la même règle.

Les entrées de confiance portent des métadonnées (`FirstSeen`, `LastSeen`,
`Algorithm`, `Source`, `PublicKeyBase64`) via `HostKeyEntry`. Un même hôte peut
épingler plusieurs algorithmes de clé d'hôte simultanément, et les Paramètres
permettent de révoquer un algorithme précis sans effacer les autres. Un hôte
connu qui présente une clé d'un type sans entrée stockée (la clé présentée n'est pas révoquée et toutes les
entrées stockées ont un type reconnu) présente un
"nouveau type de clé", pas une clé modifiée : la demande se lit comme une
première utilisation et nomme les types connus, Rejeter est le bouton par
défaut, et Accepter ajoute la clé comme entrée supplémentaire pour ce type sans
remplacer l'entrée principale ni oublier les autres types
(`TrustNewAlgorithm`, qui reclasse l'hôte selon l'état courant du magasin et
refuse quand le type est déjà détenu). Une clé différente d'un type que l'hôte
détient déjà reste "clé d'hôte modifiée" et oublie toujours les autres types de
clé de l'hôte. Un consommateur qui ne peut pas interroger (reconnexion en
arrière-plan) traite un nouveau type de clé comme non approuvé. Supprimer la
dernière clé approuvée simple d'un hôte et d'un port efface aussi le
`HostKeyFingerprint` de chaque passerelle de cet hôte et de ce port, pour que
le démarrage suivant ne la réinjecte pas ; enregistrer la modification d'une
passerelle conserve l'empreinte persistée (le champ est en affichage seul).
Limite connue : la synchronisation `known_hosts` au démarrage peut réimporter
la clé supprimée si elle figure toujours dans ce fichier. La persistance est
additive : `trustedHostKeysV2` dans `settings.json` contient les
entrées enrichies ; l'ancien dictionnaire de chaînes `trustedHostKeys`
(empreintes seulement) est aussi réécrit à chaque ajout ou remplacement, et
l'entrée y est supprimée à chaque suppression, de sorte qu'un retour arrière
retrouve les empreintes principales.

Les noms d'hôte sont comparés sous une forme canonique lors de la recherche d'une
clé d'hôte, jamais réécrits dans les données stockées. `WEB01.corp`, `web01.corp`
et `web01.corp.` forment un seul hôte (les lettres ASCII sont mises en minuscules
et un point final est retiré), de même que les écritures d'une même adresse IPv6
(`::1` et `0:0:0:0:0:0:0:1`, avec ou sans crochets, une adresse IPv4 mappée se
ramenant à sa forme décimale pointée) ; un identifiant de zone est conservé tel
qu'écrit, et une écriture IPv4 qui n'est pas un quadruplet décimal strict (zéros
initiaux, octal, hexadécimal, formes courtes) est un nom opaque, jamais une
adresse. Auparavant, un profil écrit `WEB01.corp` face à une ligne `known_hosts`
importée pour `web01.corp` était une première utilisation que Accepter épinglait,
ce qui annulait l'import. Une ligne `known_hosts` hachée est comparée à chaque
écriture de l'hôte (OpenSSH hache le nom en minuscules). Une révocation l'emporte
sous toute écriture : la règle et la connexion sont comparées telles qu'écrites,
sous chaque écriture et sous forme canonique, et les évaluations sont combinées
par OU pour qu'un motif de négation ne puisse jamais en lever une. Les entrées
stockées ne sont ni réécrites ni déplacées : une clé approuvée trouvée sous une
autre écriture est rafraîchie là où elle est stockée, et un nouvel hôte est
stocké sous l'écriture présentée. Quand deux écritures d'un même hôte détiennent
des clés différentes du même type (ou une épingle ancienne de type inconnu), l'hôte
est une clé modifiée : `Verify`, la décision Plink et OpenSSH natif, le
connecteur d'outils de passerelle et le raccourci SFTP qui évite la sonde
refusent tous de poursuivre sur l'une ou l'autre clé, `FindSpellingConflict`
signale la clé en désaccord, et accepter une clé oublie toutes les autres
épingles de l'hôte sous toutes les écritures. Les motifs `@cert-authority` restent
comparés tels qu'écrits (une AC élargit la confiance, on ne l'élargit pas
davantage). Limite connue : l'export `known_hosts` retrouve les lignes d'hôte
entièrement gérées par leur écriture stockée.

L'import `known_hosts` traite un hôte comme un seul hôte quelle que soit son
écriture. L'aperçu et l'import partagent un même classificateur. Deux clés
différentes du même type pour un hôte (`localhost` et `LOCALHOST.`, avec ou sans
crochets) sont toutes deux en conflit et rien n'est écrit ; une clé d'un autre
type devient une épingle supplémentaire et jamais un second primaire ; une clé
qui diffère d'une clé stockée sous une autre écriture (primaire, épingle
supplémentaire, épingle orpheline ou épingle héritée des paramètres de type
inconnu) est un conflit qui nomme l'écriture stockée ; une clé révoquée n'est
jamais écrite. Un hôte n'est ajouté que si rien n'est stocké pour lui sous
aucune écriture (`TryImportNew`) : l'import ne passe jamais par le chemin de la
clé modifiée, il ne peut donc pas effacer les épingles d'un hôte, et une ligne
des paramètres que le magasin refuse est retirée. Une entrée hachée est hachée
contre chaque hôte en clair du fichier et du magasin comme le fait OpenSSH :
une autre clé est un conflit, la même clé est fusionnée dans la ligne en clair ;
la comparaison est bornée (4 millions de hachages) et, au-delà, les lignes
hachées sont des conflits et un avertissement le dit. La synchronisation au
démarrage et l'import des paramètres appliquent les mêmes règles. Limites
connues : deux entrées hachées d'un même hôte avec des clés différentes ne se
distinguent pas à l'import ; les paramètres et le magasin ne sont pas écrits de
façon atomique, donc une confiance concurrente du même hôte sous une autre
écriture fait refuser cet hôte par l'import (l'échec est bruyant, jamais
silencieux) ; un arrêt brutal entre la fusion des paramètres et son retrait
laisse un conflit bruyant. Le choix Remplacer du dialogue de conflit est une
décision explicite et remplace toujours la clé sous toutes les écritures.
Une clé que seule une épingle sous un jeton haché sans clé principale détient
(une épingle hachée détachée, laissée quand la clé principale hachée a été
retirée) n'est pas "déjà approuvée" : une telle épingle n'approuve jamais une
clé lors d'une connexion, l'import ne doit donc pas la compter non plus.
L'aperçu montre la clé comme un conflit refusé, avec une note qui invite à la
confirmer à la première connexion, rien n'est écrit pour elle, et la
synchronisation au démarrage et l'import des paramètres la comptent à part
(aucune ligne Garder ou Remplacer). Une ligne hachée dont le jeton détient
lui-même l'épingle est refusée de la même façon. Aucun chemin d'import
n'approuve une telle clé sans connexion. Une ligne re-hachée avec un nouveau sel
(`ssh-keygen -H`) ne peut pas être rapprochée de l'ancien jeton : elle s'importe
comme un nouvel hôte.

Les certificats d'hôte OpenSSH v01 sont analysés (`OpenSshCertificateParser`) et
vérifiés cryptographiquement (`OpenSshCertificateVerifier`) au regard des
entrées de politique `@cert-authority` et `@revoked` persistées dans
`settings.json` (`trustedCertAuthorities` / `revokedHostKeys`). Une AC n'est
approuvée qu'avec un consentement explicite : elle se porte garante de chaque hôte
correspondant à ses motifs et l'emporte sur les clés épinglées, donc une ligne
`@cert-authority` n'est jamais chargée en silence. Elle entre par la boîte de
dialogue d'import de known_hosts, où chaque règle a sa propre ligne (les lignes
d'AC sont décochées par défaut avec un avertissement, plus fort pour des motifs
comme `*`, et une AC révoquée dans le même fichier ou dans votre liste de révocation enregistrée ne peut pas être cochée), ou par
un ajout confirmé dans `Settings > SSH & SFTP > Trusted host keys`. Les lignes
`@revoked` ne peuvent que restreindre la confiance : elles sont donc appliquées
depuis `~/.ssh/known_hosts` à chaque démarrage, par le bouton "Importer known_hosts"
et par la synchronisation optionnelle au démarrage, qui comptent aussi les règles
d'AC laissées de côté. La vérification contrôle la signature de l'AC, la correspondance exacte insensible
à la casse des principaux selon `PROTOCOL.certkeys`, la fenêtre de validité, la
courbe ECDSA et l'encodage `mpint`, et rejette les `CriticalOptions` non pris en
charge. Un certificat valide signé par une `@cert-authority` approuvée est
accepté automatiquement sans invite TOFU ; à l'inverse, un certificat invalide,
expiré ou altéré signé par une `@cert-authority` approuvée est rejeté strictement
avec `SshFailureCode.HostCertificateInvalid`, sans repli TOFU ni reconnexion
automatique. Ces règles s'appliquent à chaque connexion réelle : se connecter par
adresse IP à un hôte dont le certificat ne porte que le nom est donc rejeté aussi.
Un certificat par ailleurs valide mais qui ne nomme pas un hôte précis, parce
qu'il porte un motif correspondant (`*.example.com`) ou aucun principal, n'est ni
accepté automatiquement ni rejeté : la clé enregistrée ou l'invite TOFU décide,
comme pour un certificat signé par une AC inconnue. Les entrées `@revoked` sont appliquées en mode fail-closed sur le
certificat présenté, son AC signataire, l'empreinte de la clé du sujet, les jetons
`known_hosts` hachés et les décisions Plink (`SshFailureCode.HostKeyRevoked`,
sans invite ni reconnexion automatique). Une ligne `known_hosts` hachée cache son port :
l'import la refuse quand une règle `@revoked` portant la même clé nomme cet hôte sur le même port (ou sa forme nue du port 22), ou nomme un hôte ou un port avec joker.

Les volets SFTP compagnons réutilisent la confiance de clé d'hôte vérifiée par
la session SSH voisine (y compris l'épinglage `HostKeyBlob` des certificats CA)
via `PreResolvedHostKeyVerifier` au lieu d'exécuter une sonde réseau redondante,
tout en continuant d'appliquer les vérifications `@revoked`.

La cryptographie du transport SSH peut être durcie globalement ou par profil via
`SshCryptoPolicy` (`Standard`, `StrictModern` retirant les algorithmes faibles
SHA-1/CBC/3DES/RC4/Blowfish/DSS/`ssh-rsa`, ou `LegacyCompatible`). L'écriture
presse-papiers distante OSC 52 dans le terminal embarqué est désactivée par défaut
(`TerminalAllowOsc52Clipboard`), refuse strictement les requêtes de lecture (`?`)
et plafonne les charges décodées à 128 Kio. La désactiver s'applique aux sessions déjà
ouvertes ; une écriture est refusée tant que l'espace de travail est verrouillé, et une
seule est faite par seconde au plus. Ce que signale la page du terminal (répertoire,
marqueurs d'invite, presse-papiers) est traité comme une entrée distante : un répertoire
est validé avant usage, et un répertoire illisible efface celui qui était connu.

Lors de l'import de fichiers de configuration OpenSSH,
`OpenSshConfigParser.ParseFile` développe les directives `Include` récursives
(avec motifs glob) sous des bornes de sécurité strictes : plafonds sur la
profondeur de récursion, le nombre de fichiers inclus et leur taille ; détection
de cycles ; rejet des directives incluses sous portée `Match`, des traversées de
chemins hors des racines autorisées, des liens symboliques ou points d'analyse
ancêtres et des chemins UNC (aussi bien `\\server\share` que `//server/share`).
Un `Include` placé dans un bloc `Host` précis, ou au-delà de 4 niveaux, n'est pas
suivi et est signalé dans l'aperçu d'import ; un `Include` placé dans un bloc
`Match` est abandonné avec ce bloc, que l'aperçu signale comme ignoré. Un
`Include` refusé et un `Include` qui ne correspond à aucun fichier sont signalés
aussi.

L'import résout les paramètres avec la règle de première correspondance d'OpenSSH :
pour chaque mot-clé, la première valeur obtenue parmi les blocs `Host` concernés,
dans l'ordre du fichier, l'emporte (un bloc `Host *` compte à sa position), et les
lignes placées avant le premier `Host` s'appliquent à tous les hôtes. Quand le premier
rebond d'une route a son propre `ProxyJump` ou `ProxyCommand`, il est importé à plat
avec un avertissement dans l'aperçu : une passerelle parente manquante n'est donc
jamais silencieuse. Un hôte dont le rebond n'a pas été compris ou ne peut pas être
appliqué (un `ProxyCommand`, un cycle, un bloc à motif, une ligne `Host` placée plus
bas) est affiché décoché, avec un avertissement qui le nomme, car l'importer tel quel
le connecterait en direct, ou par un autre rebond ; un rebond défini dans un bloc
`Match` est seulement signalé. Tout cocher coche aussi ces hôtes. L'analyse borne
aussi le nombre d'hôtes (10 000), de rebonds par route (32) et de lignes
`LocalForward` par hôte (256), ainsi que la longueur des valeurs, et l'aperçu dit
quelle limite a été atteinte.

Sur une clé qui a changé, l'invite met par défaut et en focus **Refuser** : le
réflexe Entrée appris sur l'invite de première utilisation, où Entrée accepte,
ne doit pas connecter à un hôte dont la clé ne correspond plus à celle
stockée. Accepter la nouvelle clé ou ne lui faire confiance que pour une
session demande un clic explicite. L'invite de certificat FTPS n'est qu'une
invite de première utilisation : un certificat FTPS qui a changé est refusé
sans invite, et approuver un remplaçant passe par la suppression du
certificat enregistré, dans `Paramètres > Sécurité > Certificats FTPS`. Un
certificat approuvé pour une session reste en mémoire et n'y figure pas :
redémarrer Heimdall l'oublie. Remplacer une clé ne reporte jamais l'ancien blob de clé publique :
l'entrée porte la nouvelle empreinte avec le blob de l'appelant ou aucun, si
bien que l'export known_hosts ne peut jamais réécrire une clé que
l'utilisateur vient de rejeter. Accepter une clé qui a changé enregistre la
nouvelle clé sous l'entrée en clair `hôte:port` et supprime toutes les autres
épingles d'algorithme de cet hôte et de ce port ainsi que chaque jumeau haché,
si bien qu'une épingle d'un autre type de clé ne peut pas continuer à se porter
garante de la clé qui vient d'être remplacée ; ces autres types de clé sont
redemandés, avec la boîte de dialogue de clé d'hôte modifiée, la prochaine fois
que le serveur les présente.

La sonde d'accessibilité d'une console web (`HttpHealthProbe`) ne vérifie pas
le certificat de la console. Elle demande la page racine de la console, jamais
le chemin configuré, n'envoie ni identifiants, ni cookies, ni corps, ne suit
aucune redirection et contourne le proxy système ; elle ne lit que la ligne
d'état et les en-têtes et ferme la connexion au lieu de lire un corps. Un serveur usurpé ne peut donc mentir que
sur la couleur de la pastille. La confiance dans le certificat d'une console se
décide dans son onglet web, par l'épinglage que l'utilisateur y accepte.

L'import et l'export de `~/.ssh/known_hosts` sont des actions utilisateur
explicites exposées dans `Settings > SSH & SFTP > Trusted host keys`. L'import
préserve les entrées existantes en conflit, sauf si l'utilisateur choisit
explicitement le remplacement dans une fenêtre modale dédiée ; les conflits
sont détectés par le service de confiance, qui apparie aussi les entrées
hachées, donc une ligne en clair ne peut pas masquer en silence un hôte déjà
approuvé par une entrée hachée. Un jeton haché ne peut apparier que le jeton
identique : son hôte en clair est inconnu, il n'est donc jamais haché sous les
sels stockés. L'export écrit de l'UTF-8 sans marque d'ordre des octets, que
OpenSSH ne retire pas. Il conserve mot pour mot les lignes `@cert-authority` et
`@revoked`, les entrées hachées, les lignes des hôtes que Heimdall ne connaît
pas et toute ligne multi-hôtes dont les alias ne sont pas tous gérés. Les lignes
d'un hôte géré par Heimdall sont remplacées, quel que soit leur auteur, par une
ligne par type de clé approuvé ; la ligne d'une clé révoquée est retirée. Une
ligne reste quand Heimdall n'a aucune clé à écrire à sa place (pas de clé
publique enregistrée) et que sa clé n'est pas révoquée. Une seconde clé du même
type pour un hôte ne peut pas être écrite et est comptée dans l'état de
l'export.

Le terminal SSH intégré prend en charge l'authentification keyboard-interactive,
y compris une clé privée suivie d'un code de vérification. Après vérification de la clé
d'hôte, une demande reconnue de mot de passe peut recevoir une fois le mot de passe
stocké. Une question qui nomme un code à usage unique (one-time, OTP, code de
vérification, token, passcode, et leurs formes française, allemande et espagnole) ne le
reçoit jamais, même quand son libellé contient aussi "password", comme celui de pam_oath,
"One-time password (OATH)". Dès que le serveur a accepté la méthode `password` comme un
succès partiel, le mot de passe stocké est consommé pour le reste de la tentative : le
second facteur qui suit ne peut donc pas le recevoir non plus. Un refus franc de la
méthode `password` ne le consomme pas : un serveur dont l'authentification par mot de
passe est désactivée le demande encore par keyboard-interactive, et le reçoit.

Les autres questions ouvrent une saisie masquée indiquant la destination et le compte,
même si le serveur ne pose qu'une question. Le texte du serveur y est cité et attribué au
serveur nommé, avec la mention que Heimdall n'y demande jamais son mot de passe maître.
Avant affichage, `ServerPromptText.Sanitize` remplace les caractères de contrôle et les
séparateurs de ligne ou de paragraphe par une espace, retire les caractères de format
(inversions bidirectionnelles, caractères de largeur nulle, marques d'ordre des octets) et
les demi-paires de substitution isolées, réduit les suites d'espaces et coupe le texte à
256 caractères : un serveur ne peut ni ouvrir un paragraphe à lui ni réordonner ce qui est
lu pour se faire passer pour Heimdall. La réponse sert uniquement à la tentative en cours
et n'est enregistrée ni dans le profil ni dans le coffre. Annuler l'invite interrompt
l'authentification et est signalé comme une annulation, sans reprise avec Plink ; annuler
la connexion ferme l'invite.

Atteindre l'hôte garde le délai de connexion normal de 15 secondes, qui borne la connexion
TCP, la bannière et l'échange de clés. Le délai de deux minutes qui laisse le temps de
saisir la réponse ne s'applique qu'aux attentes de l'authentification, à partir du moment
où la clé d'hôte du serveur a été reçue.

Une réponse interactive refusée termine la tentative sans reprise automatique avec
Plink, afin de ne pas soumettre une nouvelle authentification après un code refusé.
Un refus ne permet pas de déterminer si la clé, le mot de passe, le code ou une règle
serveur en est la cause.

Cette saisie concerne le terminal intégré utilisant SSH.NET. SFTP, la création des
passerelles SSH et les sondes de diagnostic conservent leur fonctionnement non interactif.
Sans mécanisme de saisie, le premier tour à question unique reçoit le mot de passe
enregistré sauf s'il nomme un code à usage unique ; une question de code à usage unique et
toute question posée après l'usage du mot de passe restent sans réponse, et le refus qui
suit est signalé comme la question restée sans réponse, pas comme un mot de passe rejeté.
Ces chemins ne prennent donc pas en charge la saisie d'un code de vérification. Les
sessions utilisant Plink pour le transfert d'agent restent un chemin distinct.

Un test précédent de Plink a renvoyé "No supported authentication methods available".
Ce résultat concerne la configuration testée et ne prouve pas une incompatibilité
générale avec MFA. Le 2026-09-09, PAM était désactivé sur le banc local ; une validation
MFA exige que keyboard-interactive et son mécanisme d'authentification soient activés.

Le générateur de clés écrit les deux fichiers en UTF-8 sans marque d'ordre des
octets avec des fins de ligne LF, et crée la clé privée par le même écrivain à
ACL restrictive que le fichier de mot de passe Plink, afin que Win32-OpenSSH ne
la refuse pas pour "permissions too open". Le VcXsrv géré conserve son
contrôle d'accès par hôte : le seul client que Heimdall pointe vers l'affichage
est local, et `-ac` laisserait tout hôte joignant le port TCP 6000 lire les
fenêtres redirigées et le presse-papiers.

Les chemins de repli Plink sont eux aussi fail-closed. `PlinkHostKeyDecider`
accepte immédiatement une empreinte stockée ; sinon il demande la clé présentée
à une sonde `IPlinkHostKeyProbe` injectable et exécute le vérificateur normal
avant de lancer plink avec `-hostkey`. Si aucun de ces chemins ne parvient à
résoudre une empreinte de confiance pour Heimdall, l'opération retourne
`SshFailureCode.HostKeyUnavailable` et refuse de se rabattre sur le cache
propre à PuTTY/Plink. La sonde lance plink avec une clé d'hôte manuelle qu'aucun serveur ne peut présenter, de sorte que la connexion s'arrête au contrôle de clé. plink n'a aucune option pour désactiver GSSAPI, et un échange de clés GSSAPI n'envoie aucune clé d'hôte : cette clé manuelle ne serait pas vérifiée et, sur une machine jointe à un domaine face à un serveur qui l'active, plink pourrait s'authentifier avec Kerberos pendant la sonde. La sonde charge donc avec `-load` une session enregistrée propre et dédiée (`PlinkCleanSession.ProbeValues`) : les valeurs sûres du tunnel (qui incluent `AuthGSSAPIKEX=0`) plus `AuthGSSAPI=0`, et rien des "Default Settings" PuTTY de l'utilisateur. La session est supprimée après l'exécution, et la sonde ne démarre pas quand elle ne peut pas être créée. L'analyseur refuse toujours une transcription qui montre un échange de clés GSSAPI.

L'identité d'un tunnel réutilisable inclut la cible distante, le mode de
transfert et un hachage SHA-256 versionné des identifiants, adresses, comptes,
chemins de clés, secrets chiffrés, mode de compatibilité et préférence d'agent.
Les segments sont préfixés par leur longueur. Une modification de connexion
empêche les nouvelles sessions de reprendre l'ancien tunnel ; un simple
renommage conserve le partage. Les sessions déjà ouvertes gardent leur transport
authentifié jusqu'à leur fermeture : modifier une passerelle ne les révoque pas.
Deux locataires exposant `10.0.0.5:3389` via des bastions différents ne partagent
pas de tunnel local.

Les outils réseau résolvent toute la chaîne parente depuis les paramètres
courants. Chaque saut exige une empreinte déjà approuvée et vérifie cette
empreinte sur la connexion authentifiée. Le client final possède la route
parente et libère ses listeners, sessions et ressources de clés à la fermeture
ou en cas d'échec. Le handshake SSH s'exécute hors du thread UI et respecte
l'annulation. Le keepalive configuré est appliqué à chaque saut.

Les échecs de clé d'hôte en cours de session sont remontés sous forme
d'événements de sécurité typés, et non de chaînes de déconnexion génériques.
`SshSessionFailureDispatcher` associe `HostKeyRejectedException` à
`SshSessionSecurityEvent` ; l'interface SSH bloque la reconnexion automatique
en cas de non-concordance de clé d'hôte, et le SFTP affiche une bannière de
sécurité. `RemoteFileEditor` lève séparément `HostKeyRotatedDuringUpload`
lorsqu'une session d'édition sudo observe une clé d'hôte différente pendant une
remontée automatique.

Chaque vérification prend l'hôte et le port, de sorte que les décisions de
confiance restent cantonnées au bon point d'accès ; l'ancienne surcharge sur
tableau d'octets `HostKeyStore.Verify(byte[])` n'existe plus.

### Confiance envers le certificat de serveur RDP

La révocation d'un certificat est confirmée uniquement après la réussite de son enregistrement.
Si celui-ci échoue, le certificat reste approuvé et visible dans les réglages, avec un message
d'erreur permettant de réessayer. Les écritures de confiance sont sérialisées par l'application
pour empêcher une sauvegarde retardée de rétablir une entrée supprimée.
La création de dossier et la liste des tâches planifiées n'écrivent que leur propre champ par
la même fusion : aucune ne peut réécrire une copie des réglages lue avant qu'une révocation
aboutisse. Une approbation encore en cours d'écriture quand Heimdall se ferme est attendue
jusqu'à cinq secondes, avant la libération de l'écrivain des réglages ; une écriture qui
dépasse est journalisée puis abandonnée, comme les autres étapes de fermeture.

Le lancement RDP externe s'arrête si le fichier temporaire `.rdp` ne peut pas être créé avec son
ACL restrictive. Les contrôles de propriété et les écritures/suppressions dans le Gestionnaire
d'identifiants partagent un verrou dans le processus. Le nettoyage des entrées périmées relit
leur marqueur avant suppression. Ce verrou coordonne les opérations de Heimdall ; Windows ne
fournit pas de suppression conditionnelle face aux modifications d'autres processus.
Quand un lancement de ce même processus vers le même hôte est encore dans sa fenêtre de
lancement vivant et a déposé l'entrée pour un autre compte, ou pour un compte que l'entrée ne
nomme pas lisiblement, un second lancement externe est refusé avec un message au lieu de
laisser cette entrée en place : mstsc l'aurait lue et ouvert la session sous le premier
compte. Il en va de même pour le même compte (comparé sans tenir compte de la casse) avec un
autre mot de passe : l'entrée nomme l'hôte sans son port, donc deux machines derrière une même
adresse la partagent, et la seconde aurait reçu le mot de passe de la première. Windows ne laisse
aucune application relire ce mot de passe : Heimdall garde donc en mémoire une empreinte à clé de
ce qu'il a déposé, avec une clé créée à chaque démarrage, jusqu'à la disparition de l'entrée.
Cette empreinte n'est jamais journalisée ni enregistrée. Un second lancement avec le même compte
et le même mot de passe conserve l'entrée et se poursuit, comme avant.

Un lancement qui ne dépose aucun mot de passe n'est jamais refusé, mais il ne doit pas non plus
rencontrer cette entrée : mstsc.exe cherche une entrée par le seul nom d'hôte, au moment où il se
connecte et non à son démarrage, et ouvre la session sous le compte qu'il trouve, quel que soit le
compte nommé dans le fichier `.rdp`. Avec NLA activé, Heimdall regarde donc la première entrée que
le client trouverait (`CredentialManagerHelper.FindEntryForRdpClient`) et écrit
`prompt for credentials:i:1` dans le fichier quand cette entrée est l'une des siennes, ou quand il
n'y en a pas encore, car un lancement ultérieur pourrait en déposer une pendant que mstsc.exe attend
sur sa propre fenêtre d'avertissement. Une entrée enregistrée hors de Heimdall est utilisée sans
question, comme avant. Trois limites demeurent :

- Quand une stratégie de la machine laisse Windows se connecter avec le compte de la session Windows
  (`AllowDefaultCredentials`, `AllowDefCredentialsWhenNTLMOnly` ou `RestrictedRemoteAdministration`
  sous `CredentialsDelegation`), la ligne n'est écrite que pour une entrée déjà présente. Sinon, elle
  ajouterait une question là où la stratégie n'en pose aucune. Un lancement qui attend encore sur sa
  fenêtre d'avertissement quand un lancement ultérieur dépose une entrée n'est alors pas protégé.
- Le même ordre reste ouvert quand l'utilisateur a enregistré une entrée sous le seul nom d'hôte,
  sans `TERMSRV/` : la ligne n'est pas écrite, pour que cette entrée continue de servir sans
  question, mais le client regarde d'abord `TERMSRV/<hôte>` et prendrait l'entrée déposée entre-temps.
- Un lancement qui a déposé son mot de passe perd son entrée après le délai de nettoyage. Si
  mstsc.exe attend encore sur sa fenêtre d'avertissement à ce moment-là, il peut rencontrer l'entrée
  d'un lancement ultérieur vers la même adresse. Répondez à cette fenêtre avant d'ouvrir un autre
  compte sur la même adresse.

Avec NLA désactivé, mstsc.exe n'utilise pas du tout l'entrée.

La surveillance qui remplit l'invite Windows n'accepte une invite dessinée par `CredentialUIBroker`
que si son titre nomme l'hôte en entier, mots génériques du titre mis à part, et si sa fenêtre
propriétaire appartient au client surveillé, ou à la surface de la session pour une session intégrée.
Sous Windows 11, le titre de cette invite ne nomme jamais l'hôte : la surveillance laisse donc
l'invite d'une session externe à l'utilisateur.

Pour un profil qui indique une passerelle RD, Heimdall ne lance pas du tout cette surveillance, en
mode embarqué comme en mode externe. L'invite peut être celle de la passerelle alors que le mot de
passe enregistré est celui du serveur cible, et une invite dessinée dans le processus surveillé est
acceptée sans vérifier à quelle machine elle est destinée. La règle vaut aussi quand la passerelle et
la cible sont le même hôte. Sous Windows 11, l'invite de la passerelle est dessinée par
`CredentialUIBroker` dans les deux modes et était déjà refusée ; l'autre cas a été trouvé dans le
code et n'a pas été reproduit. La règle ne change rien à ce que le client reçoit pour le serveur
cible : avec NLA activé et un nom d'utilisateur dans le profil, le contrôle embarqué reçoit le mot de
passe enregistré, ou l'entrée `TERMSRV/<hôte>` est déposée pour mstsc.exe. Sans nom d'utilisateur, le
mot de passe ne parvient ni à l'un ni à l'autre, et l'utilisateur le saisit. Une limite demeure, dans
Heimdall : quand aucune invite n'a de fenêtre propriétaire, la surveillance
d'une autre session embarquée, sans passerelle, peut encore prendre l'invite de celle-ci.

Windows ne conserve qu'**une seule** empreinte de serveur RDP par nom d'hôte.
Derrière un même nom il y a pourtant souvent plusieurs machines - un pool de
contrôleurs de domaine, chacun avec son certificat RDP auto-signé. Chaque
connexion peut tomber sur un membre différent : l'empreinte stockée est en
désaccord, Windows redemande, et accepter écrase la précédente. La boucle ne
converge jamais, et elle se produit aussi avec `mstsc` natif : c'est une
propriété du stockage à une empreinte par nom, pas un défaut de Heimdall.

Heimdall conserve un **ensemble** d'empreintes approuvées par profil, et c'est
ce qui fait terminer la boucle. Chaque membre du pool est approuvé une fois, et
le profil se tait ensuite jusqu'à la reconstruction d'une machine.

**La vérification ne s'exécute que là où rien d'autre ne vérifie.**
`RdpCertificateGate` ne vérifie que lorsque le niveau `AuthenticationLevel`
résolu vaut `0`, c'est-à-dire le niveau appliqué quand NLA est désactivé et qui
n'exige rien du serveur. Aux niveaux 1 et 2, Windows effectue sa propre
authentification de serveur et affiche son propre avertissement ; une seconde
question sur le même fait serait une invite de trop, et une invite que
l'utilisateur apprend à valider sans lire vaut moins que pas d'invite du tout.
Cela signifie aussi qu'aucune connexion déjà vérifiée ne gagne d'aller-retour
réseau.

**Avec NLA désactivé, le mot de passe enregistré suit le verdict, pas la
session.** La session s'ouvre quel que soit le résultat de la vérification, sauf
quand l'utilisateur refuse le certificat. Le mot de passe enregistré est une
autre affaire : il n'est transmis au contrôle que si l'utilisateur a approuvé le
certificat. Dans tous les autres cas (sonde injoignable, aucun certificat
présenté, profil passant par une passerelle, vérificateur absent), la session
s'ouvre quand même, le nom d'utilisateur reste renseigné, un court avis indique
que le mot de passe n'a pas été envoyé, et l'utilisateur le saisit dans la
session.

**Un mot de passe enregistré refusé n'est pas envoyé deux fois de suite.** Quand
un serveur refuse le mot de passe enregistré d'une session RDP embarquée (raison
de déconnexion 2055), la connexion suivante de ce profil vers le même hôte, le
même compte et la même passerelle RD ne l'envoie pas, car chaque refus compte
pour le verrouillage du compte. Un avis le dit et l'utilisateur saisit le mot de
passe. Il n'est retenu qu'une fois, et pas du tout quand le mot de passe,
l'hôte, le compte ou la passerelle RD a changé (un changement de passerelle SSH
ne compte pas). Heimdall garde ce refus en mémoire seulement, avec le mot de
passe sous sa forme protégée, jusqu'à la connexion suivante ou jusqu'à sa
fermeture. Le journal dit que l'envoi automatique du mot de passe a été sauté,
jamais le mot de passe, l'hôte ni le compte. Les lancements externes par mstsc
ne sont pas concernés.

**La vérification n'existe que sur le chemin embarqué.** `RdpCertificateGate`
n'a de site d'appel que dans `src/Heimdall.App/Views/EmbeddedRdpView.xaml.cs`,
nulle part ailleurs. Un lancement qui aboutit au client externe - un profil dont
le mode RDP vaut `External`, ou un lancement forcé en externe - démarre
`mstsc.exe` sans aucune vérification de certificat côté Heimdall. C'est pourquoi
le fichier `.rdp` généré ne recopie pas le niveau embarqué quand NLA est
désactivé : le contrôle embarqué reçoit `authentication level:i:0` et s'appuie
sur `RdpCertificateGate`, tandis que `RdpFileGenerator` écrit
`authentication level:i:2` avec `enablecredsspsupport:i:0`
(`RdpAuthenticationResolver.ResolveForExternalFile`). mstsc vérifie alors le
certificat du serveur et avertit quand il ne peut pas l'authentifier. C'est une
exception documentée à la parité embarqué/externe. L'avertissement peut encore
être ignoré par l'utilisateur, et l'import lit NLA dans `enablecredsspsupport`
seulement : le profil se réimporte toujours avec NLA désactivé.

Le mot de passe suit l'état de NLA, pas le niveau du fichier. Avec NLA désactivé
(`RdpAuthenticationResolver.Resolve` donne le niveau 0 et
`RdpAuthenticationSettings.AuthenticatesServer` vaut false), le gestionnaire ne
déchiffre pas le mot de passe stocké, n'écrit pas l'identifiant `TERMSRV` et ne
remplit pas l'invite d'identification : mstsc le demande à l'utilisateur, et le
lancement porte un avis qui explique pourquoi. Fournir le mot de passe à cet
endroit revenait à ouvrir une session sur ce qui répondait à ce nom ou à ce point
de sortie de tunnel. Ce qui n'a pas changé : le chemin externe n'a toujours aucune
vérification de certificat propre à Heimdall. Avec NLA activé (niveaux 1 et 2), le
mot de passe est déposé comme avant, et rempli comme avant sauf à travers une
passerelle RD, et c'est mstsc qui vérifie le serveur.

**L'identifiant `TERMSRV` est circonscrit à la session et balayé.** Quand il est
déposé, l'entrée est écrite avec `CRED_PERSIST_SESSION` et un marqueur de propriété Heimdall,
supprimée après le délai de nettoyage configurable, et supprimée immédiatement
quand Heimdall se ferme avec un nettoyage encore en attente. Quand le profil garde
le domaine dans son propre champ, le nom de compte est enregistré sous la forme
`DOMAIN\user`, pour que mstsc retrouve l'entrée avec le domaine qu'il lit dans le
fichier `.rdp` ; un nom d'utilisateur qui contient déjà `\` ou `@` est enregistré
tel quel. Ce qu'un plantage laisse derrière lui est récupéré par
`CredentialManagerHelper.SweepStaleOwnedCredentials`, qui s'exécute au démarrage
et avant chaque lancement externe : elle énumère `TERMSRV/*` et supprime les
entrées de type mot de passe de domaine dont le marqueur est plus ancien que la
fenêtre de lancement vivant, quel que soit le processus qui les a écrites. Une
entrée sans marqueur Heimdall, ou portant l'ancien format de marqueur sans
horodatage, n'est jamais touchée.

**Toute issue autre qu'un refus explicite laisse passer la connexion.**
`RdpCertificateProbe` ouvre sa propre connexion TCP, effectue la négociation
X.224 et lit le certificat présenté par la couche TLS. Si le point de
terminaison est injoignable, s'il conserve la sécurité RDP standard et ne
présente aucun certificat, ou si la sonde lève une exception, Heimdall n'a
**rien** vérifié et la connexion s'ouvre comme elle l'aurait fait sans cette
fonctionnalité, sauf qu'avec NLA désactivé le mot de passe enregistré n'est pas
transmis (voir plus haut). Refuser sur un point de terminaison invérifiable
transformerait une étape de vérification en une nouvelle façon d'échouer sur un
chemin qui fonctionnait avant ; en accepter un comme vérifié serait strictement
pire que de n'avoir jamais construit tout ceci.

**L'approbation est par propriétaire et par empreinte.** Un propriétaire est
soit un profil enregistré, soit une destination saisie à la main, et les deux
restent séparés même lorsqu'ils portent le même identifiant : la palette de
commandes frappe `adhoc-rdp-<hote>` pour une destination saisie, et un profil
importé avant que cet espace de noms soit réservé peut porter exactement la
même chaîne. Une approbation donnée à l'un ne fait jamais taire la question
pour l'autre, et une question n'écrit jamais la confiance sous les deux. Le
propriétaire est décidé par le code qui a construit la connexion (la palette et
la ligne serveur marquent ce qu'elles frappent), jamais en lisant la forme de
l'identifiant. Approuver ajoute à l'ensemble et ne remplace jamais ; réapprouver
une empreinte conserve son horodatage d'origine. "Juste cette fois" vit en
mémoire pour la durée de l'exécution, par propriétaire, et n'est jamais écrit
sur disque. Les entrées durables vivent dans `settings.json` :
`trustedRdpCertificates`, indexées par identifiant de profil, et
`trustedRdpCertificatesForTypedDestinations`, indexées par l'hôte saisi en
minuscules. Une destination saisie est indexée par son hôte parce que c'est
tout ce que l'utilisateur a tapé, et parce que la ligne serveur frappe un
identifiant neuf à chaque lancement, sous lequel une approbation ne serait
jamais retrouvée. Chaque entrée porte l'empreinte, la date de première
approbation, ainsi que le sujet et l'émetteur lus par la sonde, afin que
l'écran de réglages puisse nommer la machine plutôt qu'afficher quarante paires
hexadécimales ; la ligne d'une destination saisie est affichée sous son hôte
avec un badge "Connexion rapide".

**Limitation connue, et raison d'être de l'ensemble.** Rien ne garantit que le
contrôle ActiveX se reconnecte à la machine que la sonde a inspectée - sur un
pool multi-membres, c'est le cas normal et non un cas limite. L'ensemble ne
comble pas cet écart : il fait converger la question, il n'authentifie pas la
session. Heimdall ne compare que ce que sa propre sonde a lu, et le certificat
que le contrôle ActiveX reçoit réellement n'est jamais comparé à quoi que ce
soit ; au niveau `AuthenticationLevel` 0 - le seul niveau où cette vérification
s'exécute - la session qui suit n'exige rien du serveur. Là où tous les membres
du pool ont déjà été approuvés, celui qui répond présente un certificat que
l'utilisateur a vu ; un membre ayant rejoint le pool après la dernière
approbation est accepté sans invite et sans trace. Un schéma qui approuverait un
*pool* plutôt que des certificats individuels serait pire encore, car la machine
réellement jointe pourrait présenter un certificat jamais approuvé, seulement
supposé appartenir. C'est pourquoi la confiance de pool a été rejetée : il
n'existe aucun lien cryptographique entre deux certificats auto-signés de deux
machines différentes, et cette fonctionnalité remplace une vérification de
Microsoft qui laisse ensuite passer des identifiants CredSSP - elle ne peut donc
pas être plus permissive que la vérification qu'elle désactive.

### Connexion WinRM

Les deux lancements WinRM exécutent PowerShell avec `-NoExit`, ce qui garde la session
interactive. Avant `Enter-PSSession`, ils définissent une fonction globale `prompt` qui met
fin à l'hôte par `[Environment]::Exit` la première fois qu'une invite locale serait affichée :
code de sortie 1 quand la session distante n'a jamais été ouverte, 0 une fois qu'elle l'a
été. Une connexion refusée, un `exit` tapé dans la session distante et une connexion perdue
terminent donc le processus, au lieu de laisser une invite locale dans un onglet qui porte le
nom de l'hôte distant, où la diffusion, la Command Library et les macros s'exécuteraient sur
cette machine. L'erreur reste à l'écran et l'onglet montre la session comme terminée ; WinRM
ne se reconnecte jamais seul après la fin du processus, une connexion refusée ne peut donc pas
boucler. Le lancement avec identifiant stocké définit la garde sur sa ligne `-Command` avant
d'appeler le script, parce que la ligne de commande n'est pas soumise à la stratégie
d'exécution : un script refusé par la stratégie ne peut pas contourner la garde. Limite : en
Constrained Language Mode, la fonction `prompt` ne peut pas appeler `[Environment]::Exit`, et
l'hôte garde son invite par défaut.

Une stratégie d'exécution imposée au niveau machine ou utilisateur (par exemple `AllSigned`)
l'emporte sur le `-ExecutionPolicy Bypass` que demande le lancement et refuse le script de
connexion, qui n'est pas signé. Ce refus est reconnu dans la première sortie de PowerShell (la
rubrique d'aide `about_Execution_Policies`, que toutes les langues de l'hôte nomment sans la
traduire) et expliqué par un message localisé qui propose l'identité Windows courante, qui ne
demande aucun script.

Le mode identifiant stocké écrit deux fichiers dans le dossier temporaire, par le même
écrivain à ACL restrictive : le script de connexion et, à côté, un fichier `.blob` qui contient
le mot de passe protégé par DPAPI pour l'utilisateur courant. Le script lit le blob et le
supprime avant toute autre chose, puis se supprime lui-même ; seul le chemin du blob apparaît
dans le texte du script. La valeur dérivée du secret reste ainsi hors du journal
Microsoft-Windows-PowerShell/Operational, où la journalisation des blocs de script enregistre le
texte complet de chaque script exécuté. Chaque chemin de nettoyage (échec du lancement, fin du
processus, arrêt forcé, libération) supprime les deux fichiers, et un balayage périodique
retire les scripts et blobs `heimdall_winrm_*` périmés. Un coffre verrouillé, un mot de passe
stocké impossible à déchiffrer et un refus de protéger le blob sont chacun signalés sous leur
propre cause.

Le test préalable d'accessibilité (TCP, puis TLS en HTTPS) ne s'exécute que sur les connexions
directes. À travers une passerelle SSH, il se connecterait à l'extrémité locale du tunnel, qui
accepte toute connexion quoi que fasse la cible : il est donc sauté, et ce saut est journalisé ;
une cible injoignable apparaît alors comme l'erreur de `Enter-PSSession`.

L'import efface `WinRmSkipCertificateCheck` sur chaque profil importé, avec ou sans SSL, comme
il efface `ExecutionConfirmed` : se passer de valider le certificat TLS d'un hôte se décide sur
la machine qui se connecte, pas chez qui a écrit le fichier. La boîte de dialogue du profil, où
le réglage est visible, est le seul moyen de le réactiver. Elle refuse aussi à l'enregistrement
un nom d'utilisateur WinRM que le script de connexion refuserait, et abandonne le mot de passe
WinRM stocké quand le profil utilise l'identité Windows courante, puisque le champ qui l'affiche
et l'efface est masqué dans ce mode.

### Escalade sudo en SFTP et édition distante

Le repli sudo du SFTP est délibérément étroit. `EmbeddedSftpViewModel` n'escalade
que lorsque le serveur refuse une opération faute de permission
(`SftpPermissionDeniedException`, ou une suppression récursive refusée pour
cette raison) ; les messages génériques `SshException("Failure")` ne
déclenchent aucune opération privilégiée, pas plus qu'une
`UnauthorizedAccessException` locale : c'est le système de fichiers local qui
refuse, et un transfert distant privilégié échouerait sur le même chemin local.
Ce compromis accepte quelques invites de nouvelle tentative manuelle en échange
de l'absence d'actions sudo sur des échecs qui ne relèvent pas des permissions.

Un refus qui n'est pas celui du serveur passe par le même réglage : le remplacement d'un
fichier qui appartient à un autre compte. Un envoi ou un enregistrement de l'éditeur intégré
sur un tel fichier est refusé par Heimdall avant toute écriture, parce qu'une copie écrite
sans root appartiendrait au compte connecté. Ce refus, et lui seul, est soumis au réglage
sudo. Avec Demander d'abord, la question dit que le fichier appartient à un autre compte et
demande s'il faut l'écrire en root en gardant son propriétaire ; en Automatique, le fichier
est écrit en root sans question ; avec Jamais, le refus s'affiche avec la ligne qui dit que
root n'a pas été essayé. Un oui couvre toutes les raisons de refus du même transfert ou du
même document de l'éditeur. L'écriture privilégiée reporte sur le nouveau contenu le
propriétaire (uid et gid), le mode (bit setuid ou setgid compris : un tel fichier reste setuid
avec le nouveau contenu) et les attributs étendus du fichier remplacé, et refuse, en laissant
le fichier tel qu'il était, quand elle ne le peut pas ; le message le dit sans citer le
serveur. Le maintien du contexte SELinux n'a pas été mesuré. Un fichier dont le compte
connecté est propriétaire n'est jamais proposé à root à cause d'une étiquette de sécurité,
de capacités, d'attributs étendus ou d'une ACL : ces refus restent des refus dans tous les
modes. Un fichier d'un autre compte qui porte des capacités de fichier reste refusé.

Relancer en root une opération refusée dépend d'un réglage, **SFTP : réessayer
en root les opérations refusées** (Paramètres, SFTP), à trois valeurs :

- **Demander d'abord** (par défaut, y compris après une mise à jour) : une
  question par action, qui refuse par défaut et nomme l'acte et le chemin
  ("Envoyer en tant que root" / "Ne pas envoyer"). Un transfert demande une
  fois, parcours de dossier compris ; une suppression ou un changement de
  permissions de plusieurs entrées demande une fois ; ouvrir un fichier dans un
  éditeur demande une fois et précise que les enregistrements suivants de cet
  éditeur seront aussi écrits en root. Un oui à une question de listage active
  le bouton **sudo** du volet : le dossier et ses rafraîchissements sont alors
  listés en root sans nouvelle question.
- **Automatique (sans question)** : le comportement antérieur, root sans
  question, sauf la suppression, qui demande toujours. La carte de posture de
  sécurité signale cette valeur.
- **Jamais** : sudo n'est jamais appelé ; le refus du serveur s'affiche avec
  une ligne qui dit que root n'a pas été essayé, et une suppression compte
  l'entrée comme non supprimée dans son bilan. Le bouton **sudo** du volet est
  désactivé.

Certains listages ne viennent pas de vous et ne demandent jamais : le premier
listage à l'ouverture d'un volet, un dossier suivi depuis le répertoire courant
du terminal (un chemin affiché par le serveur), et le rafraîchissement qui suit
une opération. En mode Demander d'abord, ils ne passent pas en root, la ligne
d'état le dit, et le volet se replie comme pour tout listage refusé. Le bouton
**sudo** ne fait que lister les dossiers en root : il ne permet jamais à une
écriture d'éviter la question.

Une organisation peut plafonner ce réglage avec la valeur DWORD
`SftpSudoFallbackMax` sous `HKLM\Software\Policies\Heimdall` (0 Jamais,
1 Demander, 2 Automatique). Le plus strict du choix de l'utilisateur et du
plafond s'applique, les choix plus larges sont désactivés dans les Paramètres
avec une ligne qui dit que la valeur est gérée, et la carte de posture montre la
valeur effective. La valeur est lue une fois, à son premier usage ; une
modification prend effet au redémarrage. Ce n'est pas une
frontière de sécurité : un utilisateur qui a un shell sur le serveur peut y
lancer sudo directement, et les règles sudoers du serveur restent le vrai
contrôle.

Le mot de passe sudo proposé est le mot de passe SSH de la session ; il n'est
jamais ressaisi, ni écrit dans un journal ou sur une ligne de commande. Sans
mot de passe enregistré (une clé ou un agent), la commande ne réussit que là où
sudo ne demande pas de mot de passe.

Un volet à qui le réglage n'a jamais été donné fonctionne en **Jamais** : le root n'est utilisé que
là où l'application a transmis le choix de l'utilisateur, donc un oubli ne peut pas escalader.

L'édition d'un fichier distant n'écrase pas un changement fait sur le serveur. Les deux éditeurs
enregistrent la taille et la date de modification du fichier avant de le lire, et les relisent avant
chaque enregistrement ; une différence demande Écraser, Recharger ou Annuler (Entrée recharge), et
sans réponse rien n'est envoyé. Une édition privilégiée lit l'empreinte avec `stat` sur la connexion qui
écrit, et la relit après l'écriture, jamais déduite du fichier local. Limites résiduelles, dites et non
cachées : un changement qui garde la taille et la date n'est pas vu ; la date est en secondes entières
(minutes en FTP) ; et un changement qui tombe entre la vérification et l'écriture ne peut pas être
rattrapé, car SFTP n'a pas de compare-and-swap. Une édition privilégiée relit aussi le réglage sudo à
chaque enregistrement, en réutilisant la réponse donnée à l'ouverture : un réglage passé à Jamais
refuse l'enregistrement, et les deux connexions privilégiées de l'éditeur refusent un shell de
connexion fish avant l'envoi de toute commande. Un fichier créé en root est publié en mode 0644, par
conception.

Ces escalades ne sont pas cachées : dès la première, un badge "root" reste dans
la barre d'outils du volet jusqu'à sa fermeture, et sa liste nomme les dernières
opérations tentées en root avec leur résultat et leur heure ; les listages de
dossiers en root sont comptés à part, sur une ligne. Le badge repart de zéro
quand le volet est reconstruit, par exemple après une reconnexion, et les
vérifications d'existence d'un renommage en root ne sont pas comptées.

Un changement de permissions en root ne suit jamais un lien symbolique. Un
dossier est modifié depuis l'intérieur, après avoir vérifié qu'il est toujours
l'élément listé ; un fichier ordinaire est modifié par un lien physique créé
dans un dossier privé réservé à root, à côté de lui, puis supprimé. Un lien
symbolique, un tube, une socket, un périphérique, ou un élément qui a changé
pendant la vérification est refusé ; pour modifier la cible d'un lien, ouvrez la
cible. Il faut GNU coreutils sur le serveur, comme pour les transferts
privilégiés, et un dossier où root peut créer ce dossier et un lien physique ;
sinon la modification est refusée plutôt que faite par un chemin qui pourrait
suivre un lien. Les dossiers qui mènent à l'élément et un lien physique à son nom
sont traités comme décrit plus bas pour les transferts privilégiés.

Dans une suppression ou un changement de permissions portant sur plusieurs
éléments, un échec de sudo qu'aucun élément suivant ne peut changer (mot de
passe refusé ou indisponible, compte non autorisé à utiliser sudo, sudo ou un
outil nécessaire absent, authentification SSH ou clé d'hôte refusée) arrête
l'escalade pour le reste de l'opération : les éléments restants sont quand même
tentés avec les droits de la session, et le résumé indique combien n'ont pas été
tentés en root. La détection lit les messages anglais de sudo. Chaque sudo lancé
par le navigateur l'est sous la forme `env LC_ALL=C sudo` (le téléversement
exporte `LC_ALL=C` avant ses appels sudo) : sudo répond donc en anglais quelle que
soit la langue du serveur, et un mot de passe refusé arrête aussi le lot sur ces
serveurs.

Les téléversements privilégiés passent d'abord par une zone de transit : le contenu est déposé
dans un répertoire privé (0700) de l'utilisateur connecté, sous `$TMPDIR` (`/tmp` par défaut),
dans un fichier 0600, et il y reste jusqu'à la fin de l'installation. Une connexion tuée ou une
coupure de courant peut laisser ce répertoire, et le contenu, sur le serveur. Un fichier déposé
dont la taille diffère de celle attendue est refusé avant tout sudo, de sorte qu'une lecture
interrompue n'est jamais installée. Un appel sudo installe ensuite le fichier dans un répertoire
privé voisin de la destination et le renomme par-dessus la cible. L'installation est d'abord
tentée sans mot de passe et sans entrée ; le mot de passe n'est proposé qu'une fois, par un tube
qui ne porte que cette ligne, si bien qu'il ne peut ni atterrir dans le fichier ni rester non lu
sur l'entrée de sudo. L'installateur refuse un répertoire de dépôt qui est un lien symbolique,
qui n'appartient pas à l'appelant ou qui peut être modifié par d'autres comptes, et vérifie,
sur le descripteur qu'il ouvre, que le fichier déposé est un fichier ordinaire de l'appelant,
avec un seul lien ; le nettoyage est fait par l'utilisateur connecté lui-même, jamais par root.
Un remplacement accepté utilise un renommage atomique ; une création seule publie
par lien physique exclusif (`ln -T`, qui refuse une destination devenue un
répertoire au lieu de créer le lien à l'intérieur). Le contenu est écrit sur le disque avant
cette validation et le dossier après, tous deux avec `sync -f`. Sur un serveur dont la commande
`sync` n'a pas cette option (coreutils antérieur à 8.24, comme RHEL 7), seul le contenu l'est :
une coupure de courant juste après l'enregistrement peut encore l'annuler. Le nettoyage ne retire
que les fichiers temporaires. Les décisions de conflit des transferts ordinaires atteignent aussi
le commit final : une cible libre ou un renommage automatique n'autorise pas de remplacement. La
façon dont chaque transport crée un nouveau fichier est décrite plus bas, sous "Garanties de
validation des remontées distantes".

Le répertoire privé créé à côté de la destination est vérifié avant usage, avec les
mêmes briques que le changement de permissions en root : root tient le dossier de la
destination, crée le répertoire relativement à lui, y entre, et vérifie qu'il
appartient au compte qui exécute le script, que les autres comptes ne peuvent pas le
modifier, qu'il se trouve dans le dossier tenu sur le même périphérique, et qu'il est
vide ; le script se l'attribue ensuite et atteint la destination par le dossier tenu,
qu'il vérifie de
nouveau juste avant le renommage. Une lecture privilégiée (téléchargement, ouverture
pour édition) entre dans son répertoire privé de la même façon. Un signal n'arrête le
script qu'après son nettoyage, qui ne retire que ce que cette exécution a créé. La
recherche des commandes ne garde que les entrées absolues de `PATH`, dans ces
scripts, l'installateur et le changement de permissions en root. Là où le répertoire
ne peut pas appartenir à root sans que les autres comptes puissent le modifier (NFS
avec root squashing, un montage CIFS ou vfat dont le propriétaire fixe n'est pas root
ou dont les droits fixes laissent les autres écrire), le transfert s'arrête sur
"Transfer failed.", le journal donne la raison, et le répertoire vide reste en place.
De v2026.072501 à v2026.111501, les scripts entraient dans ce répertoire sans le
vérifier : un compte capable d'écrire dans le dossier de la destination pouvait faire
aboutir ailleurs une écriture ou une lecture en root ; les versions antérieures
écrivaient et lisaient par le nom de la destination et suivaient un lien symbolique
placé là.

Root atteint le dossier d'une entrée qu'il écrit, lit, supprime, crée, renomme ou dont
il change les permissions en parcourant le chemin depuis `/`, un dossier à la fois, en tenant chaque
dossier avant l'étape suivante. Un lien symbolique rencontré n'est suivi que si le
lien appartient à root ou au compte qui a appelé sudo, et si le dossier qui le contient
appartient à root ou à ce compte et ne peut pas être modifié par les autres comptes ;
sa cible est parcourue de la même façon, et plus de 40 liens arrêtent le parcours. Tout
autre lien est refusé, et le message dit qu'un dossier au-dessus de l'entrée est
atteint par un lien qu'un autre compte contrôle : ouvrez plutôt le dossier par son
chemin réel. Un lien qui appartient à un autre compte, comme un lien extrait d'une
archive, est refusé même dans un dossier fermé. Un dossier dont le mode s'affiche avec
moins de trois chiffres est traité comme ouvert ; sur un dossier doté d'une ACL POSIX, les
bits du mode montrent le masque de l'ACL, et les ACL NFSv4 ne sont pas vues. Une
suppression en root retire l'entrée du dossier qu'elle tient, par son seul dernier nom,
refuse un fichier dont un dossier a pris le nom et, comme le changement de permissions
en root, demande GNU coreutils sur le serveur : sur BusyBox ou BSD elle est refusée. Une
création de dossier et un renommage en root fonctionnent de la même façon, depuis le
dossier tenu, et demandent aussi GNU coreutils : un nom déjà pris est signalé, jamais
remplacé, sauf si vous avez choisi de remplacer un fichier. Les vérifications qui
cherchent un nom existant avant un renommage lisent le chemin tel qu'il est donné (un
`!` y est échappé) ; le
renommage lui-même, non.

L'écriture, la lecture ou le changement de permissions d'une entrée qui a un autre
lien physique est refusé quand son dossier peut être modifié par un compte autre que
root, l'appelant et le propriétaire de l'entrée ; le message le dit. Les liens physiques dans des dossiers fermés aux autres comptes, comme
les fichiers de paquets sous `/usr`, continuent de fonctionner.

Limites qui restent : un compte qui peut écrire dans le dossier peut supprimer le
répertoire de travail vide et faire échouer le transfert.

Un fichier qui en remplace un autre garde son propriétaire, son mode et ses attributs
étendus, et reçoit du serveur la date de l'écriture : l'ancienne date de modification
n'est pas conservée. Un écrasement FTP est daté de la même façon. Un nouveau fichier écrit en root appartient à root, avec le
gid du dossier quand le dossier est setgid, et prend le mode 0644, comme avec
`sudo cp`, là où le système de fichiers le permet. Dans un dossier qui a une ACL par
défaut, le nouveau fichier garde plutôt ce que cette ACL lui donne. Un secret téléversé
comme nouveau fichier est donc lisible par tous les comptes tant que vous n'avez pas
changé ses permissions ; le changement de permissions en root le fait sans suivre de
lien.

La connexion privilégiée passe par la même connexion annulable que les autres
connexions SFTP : Annuler l'atteint pendant la négociation. Chaque commande
privilégiée est bornée : `PrivilegedFileTransfer.ControlCommandTimeout` (dix minutes)
pour une commande sans charge connue, plus la charge à 32 Kio/s pour un transfert ; un
lien lent ne peut pas retenir une commande indéfiniment, et un gros téléversement n'est
pas coupé par une borne fixe.

Un remplacement SFTP applique le GID POSIX de la cible avant le mode, puis relit
les deux. Il ne fixe aucune date : le serveur date le nouveau fichier avec l'heure de
sa propre écriture. Un échec de changement de GID ou une relecture
différente refuse la publication. Le listing privilégié utilise GNU find et des
champs séparés par NUL ; les sauts de ligne ne peuvent pas créer de fausses entrées.
Il commence par `find -H` : un lien symbolique donné comme répertoire à lister est
suivi, tandis que les liens parmi ses enfants restent signalés comme des liens ; les
propriétaires sont indiqués par leur nom (`%u`, `%g`), ou par leur numéro pour un
identifiant sans nom. Les noms enfants non supportés sont exclus avant leur utilisation.
La commande donnée à sudo est `find` lui-même, sans affectation de variable : une règle
sudoers limitée à `find` la reconnaît et sudo n'a jamais à définir de variable.

`RemoteFileEditor` suit les tâches de remontée du surveillant de fichiers par
session d'édition, propage l'annulation via `CloseEdit` et `Dispose`, et
observe les fautes de manière synchrone afin que les exceptions de remontée en
arrière-plan non gérées n'atteignent pas le pipeline
`UnobservedTaskException` à l'échelle du processus. Les sessions d'édition sudo
mettent en cache le `PinnedFingerprintVerifier` construit à l'ouverture au lieu
de résoudre à nouveau la confiance de clé d'hôte à chaque enregistrement. Un refus
qu'aucune nouvelle tentative ne peut changer (un refus de permission, une restauration
de métadonnées que le serveur refuse, une cible qu'il ne prend pas en charge) est
signalé une fois et ne réarme pas le minuteur de reprise ; l'enregistrement suivant
réessaie.

Les deux éditeurs déposent un fichier distant dans un dossier de travail local
restreint à l'utilisateur courant. Quand cette restriction échoue, le dossier est
supprimé et l'ouverture refusée, plutôt que de déposer le fichier, y compris un
fichier appartenant à root lu par sudo, dans un dossier que d'autres comptes de
l'ordinateur pourraient lire.

Les ouvertures d'éditeur externe sont sérialisées et liées à la durée de vie de leur
propriétaire. Sa fermeture annule les téléchargements en cours ; l'enregistrement,
la création du surveillant et le lancement de l'éditeur ne reprennent pas après sa destruction.

### Politique de machine des packs d'outils

Les outils intégrés sont regroupés en packs (voir la colonne Pack de [TOOLS.md](TOOLS.md)). Une
organisation peut interdire un pack facultatif sur une machine avec une valeur DWORD par pack,
sous la même clé que le plafond SFTP, `HKLM\Software\Policies\Heimdall` :

| Valeur | Pack |
|---|---|
| `ToolPackEssentials` | Essentiels |
| `ToolPackNetworkDiagnostics` | Diagnostic réseau |
| `ToolPackAdministration` | Administration |
| `ToolPackAudit` | Audit et reconnaissance |
| `ToolPackRecipes` | Recettes |

- `0` interdit le pack. `1` signifie aucune restriction. Tout autre nombre, et une valeur
  absente, signifient aucune politique pour ce pack ; `2` est réservé à un futur "forcé
  activé" et est traité aujourd'hui comme aucune restriction. Le pack Noyau n'a pas de valeur :
  il ne peut jamais être interdit.
- Un pack interdit l'emporte sur le choix de l'utilisateur. Ses outils sont masqués et refusés,
  et son interrupteur dans `Paramètres > Avancé > Outils et intégrations > Packs d'outils`
  est sur arrêt et désactivé, avec une ligne qui dit que le pack est défini par la politique de
  l'organisation. Le choix de l'utilisateur reste dans le fichier de paramètres : lever la
  politique le lui rend.
- Seule la ruche par machine est lue, parce que la ruche par utilisateur est modifiable par
  l'utilisateur que la politique contraint. Deux lecteurs existent, le service de disponibilité
  des outils et celui du lanceur de privilèges ; chacun lit les valeurs une seule fois, la
  première fois qu'il en a besoin : une modification demande un redémarrage.
- Seule une valeur `REG_DWORD` égale à `0` interdit un pack. Tout autre type ou valeur, et une
  clé illisible, signifient aucune politique.
- Le lanceur de privilèges refuse aussi de lancer tant que le pack Audit est interdit, qu'il
  ait été atteint depuis l'outil ou démarré avec une ligne de commande construite à la main.

C'est une commodité pour les administrateurs, **pas une frontière de sécurité** : les outils
restent dans le binaire et sur le disque, et un administrateur local peut modifier la politique.
Elle n'atteint pas non plus tout ce qui ressemble aux outils d'un pack. Limites connues :

- L'outil des services Windows s'élève par `runas` pour démarrer, arrêter et redémarrer des
  services. Il appartient au pack Administration, pas à Audit : interdire Audit ne supprime donc
  pas ce chemin d'élévation.
- Le menu contextuel des serveurs envoie lui-même des paquets Wake-on-LAN, avec ou sans l'outil
  Wake-on-LAN.
- Les outils externes détectés, comme Sysinternals PsExec, sont hors des packs.
- Plusieurs outils de diagnostic réseau (ping, recherche DNS, WHOIS, en-têtes HTTP, traceroute
  et inspecteur de certificats) peuvent exécuter leur sonde sur une passerelle SSH choisie par
  l'utilisateur, ce qui exécute des commandes sur un hôte distant. Cela ne concerne pas
  seulement le pack Audit.

### Politique de machine des sondes de joignabilité

Les sondes de joignabilité en arrière-plan sont désactivées par défaut : l'utilisateur les active
dans `Paramètres > Avancé > Diagnostics`, le choix est ensuite conservé, et **Tester
l'accessibilité**, dans le menu du clic droit d'une session, contrôle une session à la demande. Les
installations où elles étaient actives avant ce changement de valeur par défaut les voient coupées
une fois. Un administrateur qui les veut actives pour les nouveaux utilisateurs écrit
`"sessionHealthProbesEnabled": true` dans `config/settings.default.json` ; l'ancienne clé,
`sessionHealthMonitorEnabled`, n'a aucun effet.

Quand elles sont actives, Heimdall colore la pastille de chaque session en ouvrant une connexion vers
son serveur à intervalle régulier (voir *Sondes en arrière-plan* dans
[SETTINGS-FAQ.md](SETTINGS-FAQ.md#sondes-en-arrière-plan)). Sur une machine de rebond partagée par
plusieurs personnes, chaque Heimdall ouvert sonde sa propre liste de sessions, toute la journée et
depuis une seule adresse. Les sessions derrière une passerelle, et les sessions WinRM, Citrix et de
shell local, ne sont jamais sondées. Une organisation peut arrêter les sondes pour toute la machine
avec une valeur `REG_DWORD`, `SessionHealthMonitor`, sous la clé des autres politiques,
`HKLM\Software\Policies\Heimdall` :

- `0` interdit les sondes à tous les utilisateurs de la machine, quel que soit le choix de chacun.
  `1`, et une valeur absente, signifient aucune politique.
- Tout autre nombre, tout autre type de valeur (un `REG_SZ` qui contient `0`, par exemple) et une
  clé illisible signifient aussi aucune politique. Un avertissement dans le journal le dit, quand la
  journalisation est active.
- La case dans `Paramètres > Avancé > Diagnostics` est alors décochée et grisée, avec une ligne qui
  dit que l'organisation l'a définie. Le choix de l'utilisateur reste dans son fichier de
  paramètres, et ni un retour aux valeurs par défaut ni un import de paramètres ne le change :
  lever la politique le lui rend.
- Seule la ruche par machine est lue, parce que la ruche par utilisateur est modifiable par
  l'utilisateur que la politique contraint. La valeur est lue une fois par lancement : redémarrez
  Heimdall après une modification. Les versions antérieures à cette politique l'ignorent.

Une ligne du journal dit ce qui s'applique, au démarrage et chaque fois qu'une de ses valeurs
change :

```
Background reachability probes: off; set by: organisation; interval: 60 s; targets: 0
```

`set by` vaut `user` (l'utilisateur, valeur par défaut comprise) ou `organisation`, et `targets` est le nombre de sessions
sondées à chaque intervalle. La ligne ne nomme jamais un hôte, un utilisateur ni une session.

Pour reconnaître une sonde dans le journal d'un serveur ou d'un pare-feu : elle ouvre une connexion
vers le port de la session, n'envoie rien, ne s'authentifie pas et se ferme. Une console web reçoit
un `GET /` dont le `User-Agent` est `Heimdall-HealthProbe`. Sur la machine dont elle part, le
processus est `Heimdall.exe`.

C'est une commodité pour les administrateurs, **pas une frontière de sécurité** : un administrateur
local peut modifier la politique, le journal appartient à chaque utilisateur, qui peut le couper,
et rien ici ne limite les connexions qu'un utilisateur ouvre. La politique couvre seulement les
sondes en arrière-plan, pas la recherche de mise à jour, ni la résolution DNS faite à la sélection
d'une session, ni le volet de santé d'une session SSH ouverte.

### Recettes

Une recette (voir [TOOLS.md](TOOLS.md#recettes)) est un fichier texte, écrit par
quelqu'un d'autre, qui demande à Heimdall de lancer un programme déjà présent
sur l'ordinateur avec une liste d'arguments donnée. En importer une est une
décision de confiance : à partir de là, lancer l'outil démarre ce programme avec
ces arguments, avec vos droits. Le pack Recettes est désactivé par défaut.

**Ce qui vous protège.**

- **L'aperçu d'import est la vraie barrière.** Avant que quoi que ce soit soit
  écrit, Heimdall montre le programme sous la forme du chemin complet qu'il a
  résolu, puis chaque argument exactement comme écrit dans le fichier, un par
  ligne. Les caractères de contrôle et invisibles, et tout caractère hors de
  l'ASCII imprimable dans le programme, les arguments et les valeurs par défaut,
  sont montrés sous la forme `\uXXXX`. Chaque traduction que porte le fichier
  (langue, nom, description, libellés et aides des champs) est listée aussi,
  parce que l'outil l'affiche à la place du texte anglais quand l'interface est
  dans cette langue, comme l'aide de chaque champ et les arguments qu'un
  interrupteur ajoute quand il est activé et quand il est désactivé. Pour un
  remplacement, chacun de l'auteur, du nom, de la description, des traductions,
  de la sortie et de son encodage (et du séparateur d'un tableau), du mode de
  conservation de l'erreur standard, des codes de sortie de succès, du délai et
  de l'icône est dit inchangé ou modifié, sur une ligne à part, et la ligne des
  champs compare chaque propriété de chaque champ. Ce modèle suppose que l'aperçu
  est lu : les autres règles ci-dessous limitent ce qu'un fichier peut demander,
  elles ne jugent pas de ce à quoi il sert.
- **Des règles structurelles.** Le programme doit être un vrai `.exe` que Heimdall
  résout lui-même (l'ordre de recherche du système d'exploitation n'est jamais
  utilisé), et son emplacement final, une fois les liens suivis, doit se trouver
  sous le dossier Windows, Program Files, Program Files (x86) ou un dossier que
  vous avez ajouté. Il n'est jamais lancé par un interpréteur de commandes : la
  liste d'arguments est transmise telle quelle, un élément valant un argument,
  sans guillemets, découpage ni jonction. Aucune variable d'environnement n'est
  développée. Un texte fixe qui contient un chemin réseau (deux séparateurs de
  suite, sous l'une ou l'autre forme et en toute combinaison : une barre oblique
  inverse à côté d'une barre oblique compte), une URL, le préfixe de chemin
  système (un séparateur, deux points d'interrogation et un séparateur), un `%`,
  un `@` initial ou un caractère qui ressemble à un caractère ordinaire est
  refusé à l'import. Un choix ou une valeur par défaut est soumis à l'import à la
  règle que rencontre une valeur saisie à l'exécution (voir plus bas) : celui qui
  serait toujours refusé est donc refusé avec le fichier. La racine d'un lecteur
  ne peut pas être ajoutée comme dossier autorisé. Une valeur saisie est soumise
  à une règle commune (aucun caractère de contrôle, aucun caractère qui
  ressemble à un caractère ordinaire, aucune espace, aucun `-`, `/`, `@` ou
  barre oblique inverse initial à l'endroit où elle ouvre un argument, aucun
  chemin réseau ou de périphérique dans un champ `path`) et à la validation de
  son type.
- **Les racines autorisées sont vérifiées, pas approuvées en entier.** Un
  programme sous le dossier Windows, Program Files ou Program Files (x86) est
  refusé quand un utilisateur qui n'est pas administrateur peut modifier son
  fichier ou un dossier au-dessus (jusqu'à cette racine), par ses permissions ou
  parce qu'il en est propriétaire (un propriétaire autre que le système, les
  administrateurs ou le service d'installation), ou quand ces permissions ou ce
  propriétaire ne peuvent pas être lus. Un dossier que vous avez ajouté est
  approuvé en entier et n'est pas vérifié, mais seulement pour ce qui se trouve
  hors de Windows et de Program Files : ajouter un dossier qui en couvre une
  partie ne désactive pas la vérification. Un dossier qui mène à la racine d'un
  lecteur ou à un emplacement réseau (un lecteur réseau connecté, un lien vers
  un partage) est refusé à l'ajout, et sa forme finale n'est jamais approuvée
  quand un programme s'exécute.
- **Les caractères qui ressemblent à d'autres.** Un caractère que Windows
  transformerait en caractère ASCII ordinaire pour un programme qui lit sa ligne
  de commande dans la page de codes ANSI de la machine (un trait d'union pleine
  chasse, un guillemet typographique, une espace insécable) est refusé dans le
  texte fixe et dans les valeurs saisies. La règle suit la page de codes ANSI de
  la machine, celle dans laquelle un programme lit sa ligne de commande :
  certaines majuscules accentuées et certaines ligatures peuvent donc être
  refusées dans un argument sur certaines machines, et acceptées sur d'autres.
- **Un garde-fou, en seconde ligne seulement.** Une liste de noms
  d'interpréteurs de commandes, d'interpréteurs de scripts et d'exécutables
  relais (`cmd`, `powershell`, `python`, `rundll32` et les autres de la liste de
  [TOOLS.md](TOOLS.md#recettes)) est vérifiée sur le nom de fichier et sur le nom
  de fichier d'origine de la ressource de version. Il arrête l'erreur évidente.
  Ce n'est pas une frontière (voir plus bas).
- **Les octets que vous avez acceptés.** Le SHA-256 du fichier importé est
  enregistré. Un fichier de recette modifié ensuite, ou déposé à la main dans le
  dossier, n'est pas chargé.
- **Le programme que vous avez accepté.** Le chemin auquel le programme s'est
  résolu à l'import est enregistré et comparé avant chaque exécution. Si le nom
  mène désormais à un autre fichier, ou à rien, l'exécution ne démarre pas et la
  recette doit être importée à nouveau.
- **Un dossier de travail neuf.** Chaque exécution reçoit un dossier de travail
  neuf et vide, supprimé ensuite. Il est créé sous un dossier Heimdall de votre
  dossier temporaire, et non dans le dossier de données : un programme ne démarre
  donc pas à côté des paramètres de Heimdall.
- **Des exécutions bornées.** Au plus 1 Mio de sortie est conservé par flux
  (2 Mio en tout quand l'erreur standard est gardée à part), et une exécution est
  arrêtée au délai de la recette (60 secondes par défaut, 600 au plus). Une
  exécution en cours est aussi arrêtée quand le pack est désactivé ou devient
  interdit.
- **Les processus que le programme a lancés.** Le programme est placé dans un
  objet de travail (job) Windows juste après son démarrage, et le job arrête les
  processus qu'il a lancés quand l'exécution prend fin. Un processus que le
  programme a lancé dans ce tout premier instant peut échapper au job. Si Windows refuse de le créer (par exemple quand
  Heimdall tourne lui-même dans un job qui interdit l'imbrication), seule une
  exécution interrompue (arrêtée ou ayant dépassé le délai) arrête l'arbre de
  processus.
- **Un onglet ouvert ne peut pas lancer une ancienne recette.** Un onglet garde la
  recette avec laquelle il a été ouvert. Une fois la recette remplacée, ou
  supprimée puis importée à nouveau, l'onglet le dit dans son en-tête et refuse
  de s'exécuter, et ouvrir l'outil ouvre un nouvel onglet au lieu de remettre
  celui-ci au premier plan.
- **Le pack reste désactivé tant qu'il n'a pas été choisi.** Le pack Recettes
  compte comme désactivé tant que l'étape unique n'a pas été exécutée ou que vous
  n'avez pas activé l'interrupteur et enregistré : une étape qui a échoué ou a été
  sautée (un fichier de paramètres écrit par une version plus récente n'est
  jamais modifié) ne le laisse donc pas activé. Un fichier de paramètres importé
  depuis les Paramètres ne l'active pas non plus : un fichier écrit par une
  version antérieure le laisse tel quel, et seul un fichier écrit par cette
  version où le pack était activé l'active, avec une ligne à part dans la
  confirmation ("Active le pack Recettes").
- **La politique.** Une organisation peut interdire le pack (voir plus bas).

**Ce qui ne vous protège pas.**

- Ces règles ne rendent pas une recette sûre. Un programme légitime peut faire du
  mal par ses propres arguments : celui qui supprime, écrit, lit ou envoie ce
  qu'on lui dit de supprimer, d'écrire, de lire ou d'envoyer le fait. Un
  programme lancé par une recette a les droits et l'environnement de Heimdall, et
  un dossier de travail vide ne l'empêche pas d'utiliser n'importe quel autre
  dossier. Rien ici n'est un bac à sable.
- Une recette peut nommer tout fichier que l'utilisateur peut atteindre, y compris
  par un chemin relatif avec `..`. Rien ne confine un programme à son dossier
  d'exécution.
- Le garde-fou est une liste de noms. Une copie d'un interpréteur sous un autre
  nom, avec un nom de fichier d'origine neutre dans sa ressource de version, le
  franchit, tout comme un programme anodin par son nom mais qui lance d'autres
  programmes ou charge des modules complémentaires.
- Il existe une fenêtre entre la vérification du programme et son lancement : un
  fichier remplacé pendant cet intervalle n'est pas détecté. La comparaison
  faite avant chaque exécution compare des chemins : un programme remplacé sur
  place, au même chemin, n'est donc pas détecté non plus. Un dossier que vous
  ajoutez à la liste n'est approuvé en entier que pour les programmes situés
  hors de Windows et de Program Files : n'importe quel `.exe` qu'il contient à
  cet endroit peut être nommé par une recette, alors qu'un programme sous
  Windows ou Program Files est toujours vérifié, quels que soient les dossiers
  ajoutés.
- La vérification des permissions des dossiers Windows et Program Files lit les
  règles de permission et le propriétaire du fichier et de chaque dossier
  au-dessus. Un propriétaire non approuvé est refusé quelles que soient les
  règles : une entrée OWNER RIGHTS, qui peut limiter ce qu'un propriétaire peut
  faire, n'est volontairement pas prise en compte. C'est une limite contre le
  cas évident, pas une garantie que personne d'autre ne peut modifier le
  fichier.
- Seuls le système, les Administrateurs de la machine et le service
  d'installation sont approuvés. Un droit d'écriture, ou un propriétaire, qui
  est tout autre compte fait refuser le programme, administrateurs d'un domaine
  et compte de service compris, même quand un administrateur l'a voulu ainsi.
  Une entrée de refus de la liste des permissions n'est pas comptée, et une
  entrée conditionnelle est lue comme si sa condition était toujours remplie
  (mesuré sur un fichier de test). Les deux penchent du côté du refus.
- Le contrôle des caractères qui ressemblent à d'autres demande comment la page
  de codes ANSI de la machine écrirait chaque caractère, et il refuse toujours
  le bloc des formes demi-chasse et pleine chasse. Sur une machine dont la page
  de codes ANSI écrit certains caractères sur deux octets (japonais, chinois,
  coréen), il ne voit pas un caractère dont le second octet est celui d'une
  barre oblique inverse, qu'un programme qui lit sa ligne de commande octet par
  octet peut prendre pour elle, et les katakana et le hangeul demi-chasse de ce
  bloc sont refusés sur toutes les machines. Rien dans cette version n'adapte la
  règle à ces pages de codes.
- La règle des dossiers lit le texte du chemin, puis le chemin auquel il mène
  une fois les liens et les lecteurs réseau suivis : un lecteur réseau connecté,
  un lien vers un partage et un lien vers la racine d'un lecteur sont refusés.
  Un dossier dont la forme finale ne peut pas être résolue (il est absent, son
  lecteur est absent) est accepté tel qu'il est écrit, et ce vers quoi il mène
  est vérifié à nouveau quand un programme s'exécute.
- Le comportement avec certaines formes de chemin inhabituelles (noms courts
  8.3, lecteurs substitués) n'a pas été vérifié par un vrai test, et rien n'est
  promis à son sujet. Le fait que l'arrêt d'une exécution arrête aussi les
  processus que le programme a lancés a été vérifié par un seul vrai test avec un
  programme standard, et rien n'est promis au-delà.
- Un tableau affiché par un outil est neutralisé quand il est copié, qu'il
  s'agisse de la sortie d'une recette en CSV ou en JSON ou du tableau d'un outil
  externe : une cellule qui commence par `=`, `+`, `-`, `@` ou un guillemet
  double reçoit une apostrophe initiale, pour qu'un tableur ne la lise pas comme
  une formule, et une tabulation ou un saut de ligne dans une cellule devient
  une espace. Une valeur qui commence par `-` ou `+` (un nombre négatif, un
  décalage horaire, un numéro de téléphone) est donc copiée avec une apostrophe
  initiale et se colle comme du texte. La sortie en texte brut est copiée telle
  quelle.
- Une recette n'est ni signée ni relue par le projet. L'auteur est un texte que
  le fichier affirme, et Heimdall l'affiche comme non vérifié. Un catalogue
  communautaire ne fait pas partie de cette version : une recette vient de qui
  vous donne le fichier.

**Politique de machine.** La valeur `ToolPackRecipes`, une `REG_DWORD` sous
`HKLM\Software\Policies\Heimdall` (la clé des autres valeurs de pack, voir
[Politique de machine des packs d'outils](#politique-de-machine-des-packs-doutils)),
mise à `0`, interdit le pack. L'interrupteur du pack est alors sur arrêt et
désactivé, avec une ligne qui dit que le pack est défini par la politique de
l'organisation ; les outils de recette ne sont pas listés et sont refusés
quand on tente de les lancer ; le bouton **Importer une recette...** est
désactivé et un import est refusé. Les fichiers de recette déjà sur le disque
restent où ils sont. Comme pour les autres packs, c'est une commodité pour les
administrateurs, pas une frontière de sécurité.

### Garanties de validation des remontées distantes

Chaque écriture distante commence par une remontée vers un chemin temporaire
unique situé à côté de la destination, de sorte qu'un transfert tronqué
n'atterrit jamais sur la destination. Ce qui diffère selon le protocole, c'est
l'étape de validation, et avec elle la garantie dont bénéficie une destination
existante.

La remontée de fichier SFTP ne remplace une destination qu'elle a observée que
par un renommage atomique. `SftpAtomicUpload.CommitRename` tente d'abord
l'extension OpenSSH `posix-rename@openssh.com`, qui remplace la destination en
une seule opération côté serveur. Un échec n'est éligible au repli par
renommage simple que lorsque
`SftpBrowser.IsAtomicRenameCapabilityFailure` reconnaît une erreur de capacité
(`NotSupportedException`, ou une `SftpException` portant
`StatusCode.OperationUnsupported`) ; tout autre échec, erreurs de permission
comprises, se propage tel quel. Une fois rétrogradé, le chemin sonde la
destination et le repli ne s'exécute que si cette sonde prouve son absence :
une destination que la sonde signale comme présente lève une
`InvalidOperationException` et reste intacte, et une sonde qui échoue
elle-même est propagée plutôt que supposée. Heimdall ne déplace donc jamais, ne
supprime jamais et ne sauvegarde jamais une destination qu'il a observée, et
n'ouvre jamais de fenêtre pendant laquelle une telle destination serait
manquante. Le fichier temporaire remonté est supprimé par le chemin de retour
arrière de l'appelant.

Cette garantie est bornée à ce que la sonde a observé, et le repli n'est pas
transactionnel. Entre une sonde qui signale la destination absente et le
renommage simple qui suit, un autre écrivain peut créer ce chemin. Le renommage
atterrit alors sur une cible que Heimdall n'a jamais vue, avec la sémantique
que le serveur applique à une destination existante : SFTP laisse ce cas à
l'implémentation, si bien qu'un serveur peut refuser le renommage ou écraser
silencieusement. Seul le chemin `posix-rename` est atomique vis-à-vis d'une
telle création concurrente. Un déploiement qui doit exclure cette course
nécessite un serveur offrant l'extension.

La création d'un nouveau fichier est une validation distincte. Un transfert dont la
vérification de conflit a trouvé le nom libre, et pour lequel aucun remplacement n'a
été consenti, ne passe jamais par le renommage qui remplace. SFTP le valide par le
renommage de la version 3 du protocole (`RenameFile` avec `isPosix: false`,
`SSH_FXP_RENAME`), dont la spécification impose l'échec sur un nom existant ; mesuré
sur OpenSSH 10.2p1, il laisse intact un fichier existant et publie sur un nom libre.
Un renommage en échec est ensuite qualifié par une sonde : une destination occupée
devient une collision typée, et tout autre cas propage l'échec du renommage. Cela
n'exige aucun canal exec, et fonctionne donc sur les comptes restreints à
`internal-sftp`, sur Windows OpenSSH et derrière les passerelles SFTP ; la garantie
repose sur le respect par le serveur de la sémantique de la version 3. FTP vérifie de
nouveau la destination juste avant de mettre le fichier téléversé en place, refuse une
destination occupée et ne la déplace jamais ; un fichier créé entre cette vérification
et le déplacement peut encore être écrasé, car FTP n'offre aucun renommage qui refuse
un nom existant. Le collage entre deux endpoints garde la publication côté serveur,
plus stricte, décrite sous "Collage du presse-papiers entre endpoints distincts".

La copie distante SFTP réserve la destination de façon exclusive, ou bien est
refusée. La copie s'exécute comme une commande côté serveur sur un canal exec
SSH épinglé à la clé d'hôte résolue à la connexion, et c'est cette commande qui
rend réel le contrat de non-écrasement : un fichier est mis en attente puis
publié par un lien physique, une racine de répertoire est réservée par un
`mkdir` sans `-p`, et les deux échouent si la destination existe déjà. Si la
commande ne peut pas être utilisée, la copie est refusée et la raison est
rapportée ; il n'existe pas de seconde voie.

Les commandes du navigateur SFTP sur le canal exec sont lues par le shell de connexion
du compte, qui peut être csh, tcsh ou zsh ; fish n'est pas pris en charge. Elles fixent la
locale C avec `env LC_ALL=C` et non avec une affectation `LC_ALL=C` en tête, les scripts de
copie et de publication passent par `sh -c` avec les chemins en paramètres, et un `!` dans un
chemin est écrit de façon que csh et tcsh ne puissent pas le développer. fish lit une
barre oblique inverse entre apostrophes comme un échappement : un nom qui se termine par
une barre oblique inverse sortirait de la citation. Avant la première de ces commandes d'une
connexion, Heimdall lance une courte sonde par le shell de connexion, et quand ce shell est
fish il refuse toute opération qui lui envoie un chemin cité : la réservation et la
publication du téléversement sans écrasement, le contrôle des métadonnées d'un
téléversement qui remplace, la copie côté serveur, la suppression récursive par le canal
exec, et toute opération sudo (suppression tenue, chmod, mkdir, renommage, téléchargement,
téléversement, listage). La navigation, le téléversement et le téléchargement SFTP simples
continuent de fonctionner. Une sonde sans réponse claire ne refuse jamais rien.

La commande de copie s'exécute sous `umask 077` : le fichier en attente est privé au compte
dès sa création, jusqu'à ce que `cp -p` applique le mode de la source à la fin ; une
source en 0600 était auparavant lisible par tous les utilisateurs locaux du serveur
pendant toute la copie. Une racine de répertoire dont le `mkdir` échoue termine
aussitôt la commande : le nettoyage d'une copie en échec ne peut retirer qu'une
arborescence créée par cette commande, jamais celle qu'un autre client venait de créer
sous le même nom. Le lien de publication est `ln -T`, qui refuse une destination
devenue un répertoire au lieu de créer le lien à l'intérieur et d'annoncer un succès ;
un `ln` sans `-T` (une ancienne BusyBox) rejette l'option, et la copie est refusée.

Il en existait une auparavant. Lorsque la commande côté serveur n'était pas
disponible, la copie se rabattait sur un téléchargement vers un fichier
temporaire local puis une republication par renommage simple, en ne resondant
la destination qu'après l'échec de ce renommage. Un serveur dont le renommage
écrase silencieusement la destination réussissait donc sans exception ni
avertissement, ce qui signifiait que le contrat documenté de non-écrasement
n'était pas honoré sur ce chemin. Le repli a été supprimé plutôt qu'annoté :
une copie qui ne peut pas promettre que la destination reste intacte n'est tout
simplement pas effectuée.

Annuler une copie lève une annulation, pas un refus. Ce sont deux issues
distinctes, rapportées et journalisées séparément, afin que "l'utilisateur a
arrêté ceci" ne soit jamais présenté comme "ce serveur ne peut pas copier en
toute sécurité".

La copie distante FTP est refusée, pas tentée. Le contrat de copie veut qu'une
destination existante ne soit jamais écrasée, et FTP ne peut pas l'honorer :
toute publication que ce client propose se réduit à une vérification
d'existence côté client suivie d'un renommage simple, et la RFC 959 ne dit rien
de ce que fait un renommage vers une destination existante, si bien qu'un
serveur qui écrase silencieusement reste conforme. Auparavant, la copie FTP
passait par la remontée ordinaire, dont la validation remplace une destination
existante et rapporte un succès : toute vérification préalable manquée devenait
donc une perte de données silencieuse. `CopyAsync` sur le navigateur FTP lève
désormais toujours une exception, et l'utilisateur est orienté vers le SFTP
avec une commande de copie côté serveur fonctionnelle, seule voie qui réserve
la destination de façon exclusive. Le renommage, le couper et le déplacer FTP
vérifient la destination et refusent celle qui contient déjà un fichier ou un
dossier, puis émettent un renommage simple. Une courte fenêtre subsiste entre
cette vérification et le renommage : une entrée créée pendant cet intervalle
peut encore être écrasée. Un lien dont la cible n'existe plus échappe aussi à
cette vérification : un renommage vers le nom d'un tel lien peut remplacer ce
lien.

Une suppression FTP ne suit pas un lien. Une suppression récursive envoyée à un
lien vide le dossier vers lequel il pointe : Heimdall lit donc la nature de
chaque entrée dans la liste de son dossier parent. Seule une entrée listée comme
dossier est vidée. Un lien, une entrée de nature inconnue ou absente de la liste
reçoit un seul DELE et, s'il est refusé, un seul RMD, qui ne réussit que sur un
dossier vide. Chaque dossier situé en dessous est listé avant la première
suppression : un nom que Heimdall refuse arrête donc la suppression avant que
quoi que ce soit ne soit retiré ; une suppression que le serveur refuse lui-même
peut encore laisser le dossier en partie vidé. Sur un serveur sans MLSD, une
entrée cachée n'est vue que par la seconde tentative, une fois les fichiers
visibles supprimés. Certains serveurs avec MLSD en laissent les liens de côté :
un dossier peut alors paraître vide et être refusé quand même comme "not empty".
Heimdall lit alors une fois `LIST -a` et, seulement si cette liste ne montre que
des liens, retire chacun d'eux par un seul DELE, puis renvoie le RMD du dossier.
Un chemin que la bibliothèque cliente FTP modifierait ou
rejetterait (une espace à la fin d'un nom, une barre oblique inverse, `%`, `;`,
`|`, `..`, une marque de sens d'écriture, et tout caractère hors ASCII quand le
serveur n'annonce pas UTF8) est refusé pour une suppression, un renommage, un
déplacement, un téléversement, un téléchargement et un nouveau dossier, car il
pourrait atteindre un autre fichier. Un dossier n'est pas ouvert non plus quand
son chemin serait envoyé modifié. Une liste qui montre deux fois le même nom
fait refuser la suppression. Limites : un lien que le serveur présente comme un
dossier ne peut pas être distingué d'un dossier. Depuis un serveur qui n'annonce
pas UTF8, chaque octet d'un caractère hors ASCII est lu comme `?` : cette entrée
ne peut pas être distinguée d'une entrée qui porte vraiment ce nom. Une
ouverture, un renommage, un téléchargement ou un téléversement atteint alors
cette dernière, et la suppression d'un dossier qui la contient peut s'arrêter en
cours de route.

La remontée FTP conserve le remplacement en deux étapes et n'est pas atomique.
FluentFTP n'expose pas de remplacement atomique, donc
`FtpAtomicUpload.CommitRenameAsync` déplace une destination existante vers un
fichier voisin `.bak`, déplace le fichier temporaire remonté à sa place, puis
supprime la sauvegarde. Une validation en échec restaure la sauvegarde, et une
restauration en échec lève une `InvalidOperationException` portant à la fois
l'erreur de validation et l'erreur de restauration. Entre les deux déplacements,
la destination n'existe pas : un lecteur concurrent peut donc observer un
fichier manquant, et un plantage ou une connexion perdue peut laisser la charge
utile sous le voisin `.bak`. Une annulation ne le peut pas : elle est prise en
compte avant le premier déplacement, et une fois celui-ci commencé, les deux
vont à leur terme. Le fichier temporaire `.part` d'un téléversement annulé est
retiré en trois tentatives au plus, car un serveur peut répondre par des erreurs
pendant qu'il termine le transfert, et la fermeture du volet attend pour cela
jusqu'à trois secondes de plus. Un serveur qui a besoin de plus de temps peut
garder ce fichier. Heimdall ne reprend pas une validation interrompue : le voisin
`<nom>.<guid>.bak` qu'elle laisse est le fichier précédent, à renommer à la main.

Heimdall le nomme désormais. Le listage d'un répertoire signale chaque voisin
`.bak` qu'il reconnaît comme le sien, une fois par connexion, en disant laquelle
des deux situations il représente : une copie dont l'original est absent du
listage, qui détient donc le seul contenu du fichier en cours de remplacement,
ou une copie dont l'original est présent, qui détient la version remplacée et
aurait dû être supprimée ensuite. Ce signalement n'est qu'un signalement.
Heimdall ne remet pas le fichier en place, parce que ce renommage entrerait en
course avec un autre client en train de valider un remplacement au même instant,
ce que la présence d'une copie orpheline suggère précisément, et c'est
l'utilisateur qui peut distinguer les deux cas.

Le remplacement FTP ne préserve par ailleurs aucune métadonnée du fichier
remplacé. Ce qui atterrit à la destination est un fichier fraîchement remonté,
portant le propriétaire, le mode et les horodatages que le serveur attribue à
une nouvelle remontée : la propriété, les permissions, les horodatages, les
ACL, les attributs étendus et les capacités du fichier précédent ont disparu.
FTP n'expose aucune commande qui permettrait de les restaurer, et Heimdall ne
simule pas une préservation qu'il ne peut pas assurer. Une destination dont
l'accès est régi par son propre mode ou sa propre ACL ne doit pas être
remplacée par FTP ; utilisez le SFTP, dont le chemin de remplacement préserve
le mode de permission complet et refuse la validation quand il ne le peut pas.

Avant qu'un remplacement SFTP n'écrive quoi que ce soit, une sonde lancée sur le canal
d'exécution lit les capacités, les attributs étendus, l'ACL et le propriétaire de la
destination, et refuse le remplacement quand elle porte ce qu'une remontée sans
privilège ne peut pas reproduire. La sonde répond dans un ordre fixe : les capacités,
puis le propriétaire, puis les attributs étendus (espace de noms de sécurité d'abord),
puis l'ACL. Une destination qui appartient à un autre compte est donc signalée comme telle
même quand elle porte aussi une étiquette de sécurité, et ce signalement est celui que le
réglage sudo peut lever (voir "Escalade sudo en SFTP et édition distante") ; une
destination dont le compte connecté est propriétaire est refusée pour ce qu'elle porte,
quel que soit le réglage. Seuls les identifiants numériques sont comparés et rien n'est
affiché. La sonde ne cherche ses outils (`getcap`,
`getfattr`, `getfacl`, `stat`, `id`) que dans une liste fixe de répertoires absolus :
`/usr/sbin`, `/usr/bin`, `/sbin` et `/bin`, puis `/usr/local/sbin` et `/usr/local/bin`
en dernier, de sorte qu'un outil placé là ne masque pas un outil du système. Elle
ignore le `PATH` du compte distant (un utilisateur ordinaire sous Debian n'a aucun
répertoire `sbin` dans le sien) et toute fonction d'interpréteur du même nom. Un
serveur où l'un des outils n'est pas installé dans ces répertoires, par exemple sans
les paquets `attr` ou `acl`, reste refusé, et le message nomme les répertoires
parcourus.

Les deux faits sont rapportés ensemble. Un remplacement réussi d'une
destination existante lève exactement un `RemoteOperationWarning` par opération
sur la surface de session, nommant en un seul message l'absence de garantie
d'atomicité et la perte de métadonnées. Il n'est levé qu'une fois le
déplacement de validation réussi : aucun avertissement n'est dû lorsque la
destination était absente, lorsque le déplacement de sauvegarde a échoué, ou
lorsque la validation a échoué et que la sauvegarde a été restaurée, car dans
ces cas rien n'a été remplacé.

### Avertissements de transport FTP et FTPS

Le FTP est implémenté au-dessus de l'`AsyncFtpClient` de FluentFTP. `FtpHandler`
valide l'hôte et le port cibles avant la connexion. Si TLS est désactivé,
`ConnectionResult.Warning` porte vers la surface de statut un avertissement
localisé et non bloquant sur la circulation en clair, pour les sessions
anonymes aussi : aucun identifiant ne circule alors, mais chaque fichier, oui,
en clair. Les sessions FTPS explicites n'ont pas d'avertissement. Le plancher
TLS est fixé à 1.2 et 1.3. Le FTPS explicite active TLS
pour le canal de contrôle ainsi que `DataConnectionEncryption` de FluentFTP, de
sorte que les transferts de fichiers utilisent un canal de données chiffré.

Le certificat du canal de contrôle FTPS est validé et épinglé par Heimdall. À la
première utilisation, un certificat hors de sa période de validité, ou dont la
chaîne a un statut qu'aucune épingle ne peut lever, est refusé sans invite et rien
n'est enregistré. Une
épingle validée par le système est refusée, sans invite, quand le statut de
révocation de sa chaîne ne peut plus être déterminé : l'adversaire contre lequel
une épingle existe détient une clé volée, révoquée depuis, et bloque OCSP et
CRL. Une épingle auto-signée confirmée par l'utilisateur n'a jamais eu de statut
vérifiable et garde son comportement. Une épingle refusée est signalée comme
telle, avec d'autres mots qu'un clic sur Refuser. Le certificat du canal de
données est vérifié lui aussi depuis FluentFTP 55.1.0 : le certificat accepté
sur le canal de contrôle est accepté de nouveau, et tout autre certificat passe
par le rappel de validation de Heimdall, qui refuse un certificat différent de
celui épinglé. Jusqu'à FluentFTP 54.2.0, la bibliothèque acceptait n'importe
quel certificat sur ce canal. Les sessions FTPS actives affichent encore l'avis
permanent écrit pour cet ancien comportement, qui dit que l'identité du canal de
données n'est pas vérifiée.

### Énumération des identités par l'agent SSH

Les implémentations d'`ISshAgent` (`PageantAgent`, `OpenSshPipeAgent`, ainsi que
`gpg-agent` lorsqu'il est activé avec la compatibilité Pageant) ne conservent
jamais de handle IPC d'une requête à l'autre. Chaque appel à `GetIdentities`,
`Sign` ou à la gestion active des clés ouvre un nouveau mapping de mémoire
partagée (Pageant) ou une nouvelle connexion de tube nommé (agent OpenSSH), puis
le libère avant de retourner. Les sondes de disponibilité ont un délai de 250
ms ; les requêtes réelles ont un délai de 5 s, sauf une demande de signature, qui
attend jusqu'à 30 s parce que l'agent peut demander une confirmation à son
utilisateur. Un agent qui reste silencieux est signalé comme tel
(`SshAgentTimeoutException`), jamais comme une annulation, la reconnexion
automatique d'un tunnel ne réessaie pas dans ce cas, et annuler une session, un
tunnel ou la connexion d'un outil à sa passerelle met fin à l'attente. Pour les
sondes et les listes de clés, un tube introuvable, un dépassement de délai et un
serveur de tube non approuvé retournent "indisponible" sans lever d'exception.
La préférence de l'utilisateur entre les agents est un réglage d'exécution
(`AppSettings.SshAgentPreference`) ; les changements prennent effet à la
prochaine tentative de connexion, sans redémarrage de l'application.

La gestion active des agents (`IMutableSshAgent` via `SshAgentManager`) prend en
charge l'ajout de clés (avec TTL optionnel), la suppression d'une clé précise et
la suppression de toutes les clés sur l'agent OpenSSH et sur Pageant. Les
tampons réseau de clé privée dans `OpenSshAgentProtocol` et les vues de mémoire
partagée dans `PageantClient` sont explicitement remis à zéro avant libération,
et le refus des contraintes de durée de vie par Pageant est classifié
distinctement (`LifetimeNotSupported`) au lieu d'une erreur générique.

Une session ou une passerelle SSH (`ServerProfileDto.SshAgentKeyFingerprint` /
dialogue de passerelle) peut désigner la seule clé d'agent qu'elle présente (une
empreinte `SHA256:`). La clé est cherchée dans les agents que Heimdall est réglé
pour utiliser avant tout tunnel ou toute demande, avec une attente bornée hors
du thread appelant ; un agent qui ne répond pas à temps ne détient rien qui
puisse être présenté. Une clé trouvée dans aucun agent est refusée, sans repli
sur les autres clés. Le choix limite les clés d'agent seulement : il n'agit ni
sur un mot de passe enregistré, ni sur un fichier de clé, ni sur
l'authentification interactive au clavier. La valeur est locale à la machine :
l'assainisseur des profils partagés la retire, aucun import
ne la reprend d'un fichier (un remplacement JSON de même destination garde celle
enregistrée ici) et l'export des réglages la supprime. Avec le transfert d'agent activé, l'hôte distant peut
quand même utiliser toutes les clés de l'agent, quelle que soit la clé désignée
par la session. Sur le chemin Plink (transfert d'agent avec Pageant, nouvel
essai après un échec du client intégré), la clé est remise à Plink sous la forme
d'un fichier de clé publique d'une ligne, seulement si la clé est dans Pageant,
d'un type que Plink sait lire, si aucun fichier de clé n'est configuré et si
Plink est la version fournie ; sinon la session est refusée. Une passerelle qui
désigne une clé n'est pas réessayée par Plink après un refus du client intégré.
Le mode PuTTY externe avec une clé choisie est refusé.

`OpenSshPipeAgent.SendRequest` repose sur des entrées/sorties de tube
asynchrones (`NamedPipeClientStream` ouvert avec `PipeOptions.Asynchronous`) et
sur un jeton lié de délai/annulation, en remplacement du `ReadTimeout` au
mieux, que `NamedPipeClientStream` ignore silencieusement dans certains modes.

`OpenSshPipeAgent` ouvre le tube au niveau d'emprunt d'identité "identification",
si bien que l'agent peut lire qui se connecte mais ne peut pas agir au nom de
l'utilisateur, et il vérifie qui sert le tube avant d'y écrire quoi que ce soit :
le propriétaire du tube doit être LocalSystem (le service d'agent OpenSSH de
Windows), `BUILTIN\Administrators` ou l'utilisateur courant. Tout autre
propriétaire, ou un propriétaire ou un utilisateur courant illisible, échoue en mode fermé : l'agent
apparaît comme indisponible et aucune requête n'est envoyée. Le refus est
journalisé une fois par processus, par catégorie seulement (compte bien connu ou
hors domaine, autre compte, propriétaire ou utilisateur courant illisible), jamais avec un nom de compte.

La confirmation opt-in par signature (`AppSettings.SshConfirmAgentSigning`)
affiche sur le thread UI l'hôte cible (`hote:port`), le type de clé, l'empreinte
`SHA256:` et le commentaire avant qu'un agent SSH ne signe une
connexion établie par le client SSH intégré de Heimdall, sur les sessions SSH,
SFTP, chaînes de tunnels multi-sauts, outils via passerelle, tunnels manuels,
déploiement de clé publique et rotation de clé. Les connexions qui passent par plink
(toutes les sessions avec transfert d'agent activé, et le nouvel essai par plink
après un refus du client intégré, pour une session ou pour une passerelle SSH
unique qui ne désigne aucune clé d'agent), par PuTTY externe ou par OpenSSH de Windows (`ssh.exe`) sont signées par
l'agent sans cette confirmation ; utilisez la confirmation propre à
l'agent s'il en a une. Heimdall essaie le fichier de clé et
le mot de passe avant les clés de l'agent. Refuser une clé passe à la clé d'agent
suivante, et à toute méthode du profil que le serveur accepte encore et qui n'a
pas encore été essayée ; sinon la connexion échoue comme une signature refusée.
Une clé refusée n'est plus jamais proposée, ni confirmée, dans cette connexion
(une nouvelle connexion demande à nouveau). Un agent qui refuse de signer de
lui-même (`SSH_AGENT_FAILURE`, `SshAgentRefusedException`) passe à la suite de la
même façon mais n'est jamais compté comme un refus : il ne retient aucune nouvelle
tentative, et s'il ne reste rien à essayer, il est signalé comme l'échec d'agent
qu'il était auparavant. La reconnexion automatique d'un tunnel ne réessaie pas après un
tel refus : le tunnel s'arrête et vous le reconnectez à la main. Après une clé refusée, si le serveur rejette ensuite les
autres méthodes, le nouvel essai par plink peut redemander cette clé à l'agent
(une clé protégée par une confirmation la redemande). Pour un refus de signature,
quand plus rien d'autre ne peut ouvrir la session, l'échec est classé
`SshFailureCode.AgentSigningDeclined` (`SshAgentSigningDeclinedException`), tout
comme chaque refus d'authentification qui suit un refus de signature. Après un
refus, aucune nouvelle tentative ne peut signer la clé refusée sans la
confirmation : le nouvel essai par plink, le repli plink d'une passerelle SSH
unique et le nouvel essai du mot de passe SFTP sont tous retenus, et le refus est
mémorisé pendant toute la vie des paramètres de connexion qui l'ont vu (une
tentative ultérieure ne l'efface pas). Quand la dernière réponse du serveur ne
liste plus les clés publiques, la confirmation n'est pas affichée du tout.
Limites connues : un refus qui suit l'acceptation de la clé par le serveur peut
encore coûter une confirmation à la clé suivante avant que le serveur ait dit
connaître cette clé (avec un seul algorithme restant, la signature est demandée
d'abord) ; un mauvais mot de passe suivi d'un refus est rapporté comme le refus ;
fermer la confirmation, ou une tentative sans interface, vaut refus (échec
fermé) ; plusieurs confirmations peuvent dépasser le délai de grâce de connexion
du serveur, ce qui fait échouer la connexion sans danger ; ne pas afficher la
confirmation parce que le serveur ne liste pas les clés publiques lève aussi le
refus qui retenait le repli plink d'une passerelle SSH unique, si bien que
l'écart décrit plus haut (plink signe sans la confirmation) devient atteignable
dans un cas de plus ; un refus de l'agent lui-même n'est pas un refus de
l'utilisateur et n'est pas couvert ici. Chaque clé d'agent dispose d'un délai de
signature de 30 s (sur Pageant sans `SMTO_ABORTIFHUNG`, pour ne pas interrompre
l'attente d'une confirmation ou d'un contact) ; les clés matérielles FIDO2 (`sk-*`)
et leurs certificats affichent en plus un rappel dans la barre d'état. Comme
SSH.NET `2026.0.1` refuse nativement l'ouverture du canal `auth-agent@openssh.com`,
le transfert d'agent `-A` reste sur la voie Plink sans contournement par réflexion.

### Vérification consultative DNS SSHFP

`HostKeyPromptDialog` lance une requête DNS `SSHFP` RFC 4255/6594/8709 non
bloquante (`SshfpLookupService`, `SshfpMatcher`) via un codec binaire brut avec
bit EDNS0 DO, socket UDP connecté (repli TCP sur troncature TC), bascule par
serveur DNS avec délai dédié (1 500 ms par serveur), validation stricte de
QNAME/QTYPE/QCLASS et du nom propriétaire des réponses (suivi CNAME borné à 8
sauts) et validation stricte des pointeurs de compression uniquement vers l'arrière
(`MaxDnsCompressionHops = 16`). La vérification peut être désactivée globalement
via `AppSettings.SshVerifyHostKeyDnsSshfp` (`Paramètres > SSH & SFTP > Clés d'hôte
approuvées`) sur réseau isolé ou DNS interne. Le résultat reste purement
consultatif et n'approuve jamais automatiquement une clé d'hôte. L'interface
distingue la validation DNSSEC AD d'un résolveur local loopback, celle d'un
résolveur réseau, une correspondance DNS non signée et une divergence. La
vérification est ignorée dès que la cible passe par une passerelle SSH afin
d'éviter toute fuite DNS split-horizon.

### Rotation guidée de clé SSH, gestionnaire `authorized_keys`, sonde KEXINIT, enregistrements et conformité du parc

- **Confirmation de signature agent fail-closed et assainissement d'import** :
  `SshAgentSignConfirmHelper` utilise une confirmation modale fail-closed
  (`primaryIsDefault: false`, retour `false` à l'arrêt du dispatcher) branchée sur
  les sessions SSH, SFTP, tunnels manuels, outils via passerelle
  (`ToolGatewayConnector` appliquant aussi `HostKeyStore`, `SshCryptoPolicy` et
  `@revoked`), déploiement de clé publique, rotation de clé et gestion distante
  de `authorized_keys` (client SSH intégré seulement ; les sessions plink et le
  nouvel essai plink d'une passerelle SSH unique qui ne désigne aucune clé d'agent, PuTTY externe et `ssh.exe` sont
  signés par l'agent sans elle). Quand le réglage est activé et qu'un profil utilise
  Plink, PuTTY externe, OpenSSH natif (`ssh.exe`) ou le transfert d'agent, l'éditeur de
  profil affiche un avertissement et le statut de connexion le répète ; rien n'est
  refusé. Le nouvel essai plink d'une passerelle SSH unique qui ne désigne aucune clé d'agent n'est couvert que par la
  documentation (pas d'avertissement par connexion). `ImportedProfileSanitizer` réinitialise toute surcharge
  `SshCryptoPolicy` autre que `StrictModern` (`LegacyCompatible` et `Standard`)
  sur les profils et passerelles importés pour empêcher tout affaiblissement
  silencieux d'un poste configuré en `StrictModern`, et `SettingsImportPreview`
  signale `SshCryptoPolicy` et `SshConfirmAgentSigning` comme changements
  sensibles. Sous `StrictModern`, un
  repli vers Plink ou PuTTY externe affiche un avis explicite indiquant que
  Plink/PuTTY n'applique pas le filtre cryptographique intégré `StrictModern`.
- **Rotation guidée de clé SSH** (`SshKeyRotator`, `SshKeyRotationDialogViewModel`) :
  refuse d'écraser tout fichier existant ou la clé actuelle du profil, rejette les
  chemins UNC et périphériques, supprime les fichiers nouvellement générés en cas
  d'échec ou d'annulation avant la sauvegarde du profil, vérifie la nouvelle clé
  en isolation stricte (`DisableAgentAuthentication = true`, sans repli mot de
  passe ni certificat), demande que faire des autres profils enregistrés et passerelles SSH qui
  utilisent la même ancienne clé sur le même serveur et le même compte (les
  passer à la nouvelle clé, ou garder l'ancienne clé sur le serveur ; une entrée
  partagée en lecture seule ne peut que la conserver ; la détection se fait par
  chemin de clé, par le fichier `.pub` voisin de la clé ou par une empreinte d'agent
  épinglée, donc un profil qui utilise un agent non épinglé, une copie de la clé
  sans son `.pub` ou un autre nom d'hôte ou une autre IP pour le même serveur n'est
  pas détecté), enregistre les profils et
  passerelles mis à jour avant toute modification de `authorized_keys`, puis retire l'ancienne clé de façon atomique (`mktemp` +
  `mv -f` avec nettoyage de `$tmp` en cas d'échec) par le script de suppression
  partagé décrit ci-dessous, en refusant les liens symboliques (`-L`), en ne
  remplaçant le fichier que si l'ancienne clé a réellement été trouvée et retirée
  (une ancienne clé absente est signalée, jamais un succès) et en vérifiant
  l'invariant `[ -s "$tmp" ] && grep -Fq -- "$new_id" "$tmp"`. Avant d'installer la
  nouvelle clé, la rotation lit `~/.ssh/authorized_keys` et
  `~/.ssh/authorized_keys2` sur la même connexion et recopie sur la nouvelle clé les
  options placées devant l'ancienne (`from=`, `restrict`, `no-pty`, `expiry-time=`
  et d'autres) : une rotation n'élargit donc pas un accès. Elle s'arrête sans rien
  modifier sur le serveur quand les options ne peuvent pas être reprises exactement
  (réponse inattendue du serveur ; fichier qui est un lien symbolique, illisible ou
  trop volumineux ; ligne illisible qui contient l'ancienne clé ; plusieurs lignes
  avec des options différentes ; `command=`, `cert-authority` ou `principals=` ;
  barre oblique inverse, caractère de contrôle, longueur excessive ou date
  illisible) ou quand l'ancienne clé a déjà expiré. Les options recopiées sont
  affichées dans la fenêtre et jamais journalisées. Sans ancienne clé publique
  lisible (`.pub`), aucune restriction n'est cherchée et la fenêtre le dit. La
  protection par contact ou code PIN d'une ancienne clé matérielle n'est pas
  reprise, et la fenêtre le dit. Une ancienne clé encore présente dans
  `authorized_keys2` après l'étape de retrait est signalée ; la rotation ne réécrit
  jamais ce fichier. Quand le dossier de la session fournit encore l'ancienne clé,
  la case de retrait est décochée au départ. Limite connue : seuls ces deux fichiers
  par défaut sont lus, pas un autre `AuthorizedKeysFile`.
- **Gestionnaire distant `authorized_keys`** (`SshAuthorizedKeysService`,
  `SshAuthorizedKeysDialogViewModel`) : analyse les entrées OpenSSH avec options
  entre guillemets et empreintes SHA-256, rejette les espaces hors guillemets et
  caractères de contrôle dans les options, transfère les lignes ajoutées en Base64
  contre toute injection shell, refuse les liens symboliques (`-L`), ajoute les
  nouvelles clés par ajout `>>` après déduplication, retire les clés de façon
  atomique (`mktemp` + `chmod 600` + `mv -f`, avec nettoyage de `$tmp` en cas
  d'échec) et empêche par défaut la suppression de la dernière clé restante sans
  confirmation explicite. Une suppression dit la vérité : un seul script, partagé
  avec la rotation de clé, est construit sans CR ni LF, envoyé encodé en Base64 et
  exécuté par `printf '%s' B64 | base64 -d | sh`, ce qui rend le shell de
  connexion distant indifférent ; la cible voyage dans l'environnement d'`awk`
  (jamais interpolée), chaque ligne est rognée comme le fait l'analyseur local,
  les lignes conservées sont recopiées octet pour octet, et le fichier préparé ne
  remplace `authorized_keys` que si `awk` a retiré au moins une ligne. Une clé
  absente (déjà retirée, ou fichier modifié entre-temps) est signalée comme
  "introuvable" et le fichier reste intact ; un hôte sans `awk` est signalé et
  laissé intact ; une ligne exacte inutilisable (vide, ou contenant un saut de
  ligne) est refusée au lieu de retomber sur une correspondance plus lâche.
  Limites connues : une ligne dont les bords portent une espace non ASCII ne
  correspond jamais (échec fermé), et une dernière ligne sans saut de ligne final
  en reçoit un à la réécriture du fichier.
  Les fichiers traités sont ceux que sshd lit pour l'utilisateur. Un script de
  résolution fixe (rien d'interpolé, jamais `sudo`) lance le `sshd -T -C user=...,host=...,addr=...`
  simple avec les valeurs propres à la session et n'est cru que si son `port` correspond au
  port du serveur de la session ; la première ligne `authorizedkeysfile` n'est développée que
  pour `%h`, `%u`, `%U` et `%%`, doit rester sous le répertoire personnel de l'utilisateur et
  est limitée à quatre chemins relatifs simples (aucun segment `.` ou `..`, aucun guillemet,
  jeu de caractères strict). Tout le reste retombe sur `~/.ssh/authorized_keys` et
  `~/.ssh/authorized_keys2` (un `sshd -T` sans privilège échoue en général : les clés d'hôte et
  la configuration sshd de RHEL ne sont lisibles que par root, ce repli est donc le cas courant
  pour une connexion non root), et `AuthorizedKeysFile none` refuse les ajouts. Les nouvelles
  clés vont dans le premier fichier ; un lien symbolique en premier fichier est refusé
  comme avant ; un lien symbolique en fichier suivant, un fichier illisible et un fichier de plus de
  512 Kio sont signalés comme non inspectés (lien symbolique ou illisible ; un lien symbolique
  n'est jamais suivi). La garde de dernière clé compte les autres fichiers quand la
  configuration effective a été lue. Dans le repli par défaut, elle compte aussi les clés de
  `~/.ssh/authorized_keys` quand la clé retirée est dans `~/.ssh/authorized_keys2` (sshd lit
  les deux par défaut) ; elle ne compte pas `~/.ssh/authorized_keys2` pour une clé de
  `~/.ssh/authorized_keys`, et une configuration qui désigne des fichiers hors du répertoire
  personnel reste fichier par fichier. La garde côté serveur applique la même règle : elle
  refuse sauf si l'un de ces fichiers est un fichier ordinaire, pas un lien symbolique, avec
  au moins une ligne qui n'est pas un commentaire (un lien symbolique ou un
  `authorized_keys` illisible ne compte pas ; dans le repli par défaut, un lien symbolique en
  premier fichier fait déjà échouer toute la liste avec un refus de lien symbolique). Limites
  connues : sshd ignore un fichier modifiable par d'autres utilisateurs, ou de mauvais
  propriétaire (`StrictModes`), que la garde compte quand même, et un serveur dont le réglage
  réel ne nomme que `authorized_keys2` mais n'a pas pu être lu n'est pas protégé au-delà du
  contrôle par fichier. Les clés fournies par `AuthorizedKeysCommand` ne sont
  pas inspectées. Quand la clé est déjà présente avec d'autres options, la remplacer est un
  seul script atomique (la suppression et la nouvelle ligne partagent un fichier préparé et
  un seul `mv -f`) ; une copie dans un autre fichier n'est retirée qu'après ce succès.
  Une ligne qui contient un octet qui n'est pas de l'UTF-8 valide ne peut jamais être
  retrouvée octet pour octet : après l'échec de la tentative exacte, l'interface propose un
  "supprimer toutes les lignes avec cette clé" explicite derrière une confirmation qui
  indique le nombre de lignes, jamais automatiquement.
- **Audit cryptographique serveur SSH** (`SshKexInitProbe`, `SshServerAuditEngine`) :
  lit uniquement la bannière RFC 4253 et le paquet `SSH_MSG_KEXINIT` sans
  authentification, avec plafonds stricts anti-DoS (`MaxPreBannerLines`,
  `MaxBannerBytesTotal`, `MaxKexInitPacketLength = 65 536` octets), exigence que
  chaque algorithme KEX, HostKey, Encryption et MAC annoncé soit `PostQuantum` ou
  `Strong` pour `IsAnssiCompliant` et la note `A+`, encodage HTML de tous les
  champs et neutralisation des formules CSV (rapports de parc inclus).
  Un algorithme absent des tables de Heimdall est classé `Acceptable` (un MAC
  inconnu `Weak`) avec la note "absent des tables d'algorithmes de Heimdall" et
  un constat d'information `UNKNOWN_ALGORITHMS` : il bloque toujours `A+` et la
  conformité ANSSI, mais l'outil dit pourquoi. Les méthodes hybrides ML-KEM de la
  RFC 10042 (`mlkem768x25519-sha256`, `mlkem768nistp256-sha256`,
  `mlkem1024nistp384-sha384`) sont classées post-quantiques, et le marqueur
  `kexguess2@matt.ucc.asn.au` de Dropbear n'est pas évalué comme un échange de
  clés. Un serveur dont la bannière annonce uniquement SSH-1 (`SSH-1.x-` autre que
  `SSH-1.99-`) n'envoie pas de `SSH_MSG_KEXINIT` : la sonde s'arrête après la
  bannière et le rapport le note F avec le constat critique `SSH_PROTO_V1` au lieu
  d'afficher une erreur de sonde. Le fichier `00-heimdall-hardening.conf` proposé
  retire `chacha20-poly1305@openssh.com` de `Ciphers`, avec un commentaire qui
  demande de mettre à jour OpenSSH (9.6 ou plus, ou une version de distribution
  avec le correctif strict KEX rétroporté), quand le serveur n'annonce pas le
  strict KEX (`kex-strict-s-v00@openssh.com`) : sinon le serveur durci resterait
  signalé exposé à Terrapin (CVE-2023-48795). Les chiffrements CBC ne sont jamais
  gardés. Dans un audit de parc, les serveurs derrière une même passerelle
  partagent une seule connexion à cette passerelle ; l'ajout et le retrait de la
  redirection locale de chaque sonde sur cette connexion sont sérialisés par le
  verrou de la passerelle (SSH.NET garde les redirections dans une liste non
  synchronisée), les sondes elles-mêmes restent parallèles, et une connexion
  partagée tombée est remplacée et n'est libérée qu'à la fin de l'audit de parc.
- **Enregistrement `.cast` v2, garde ReDoS et OSC 133** : `AsciinemaCastRecorder`
  tamponne les séquences UTF-8 multi-octets à cheval sur n'importe quel découpage
  de tampon, applique un plafond de caractères et effectue un masquage des secrets
  fail-closed sensible aux plages via `TextRedactor` tout en préservant les
  horodatages exacts des événements non modifiés (refus d'export si une règle
  expire). Les règles de surlignage regex personnalisées
  (`TerminalHighlightRuleDefaults`) rejettent les motifs ReDoS dangereux
  (quantificateurs non bornés imbriqués, références arrière `\1..\9`) et bornent
  l'analyse à 4 096 caractères par segment. Les messages WebView2
  `last-cmd-output:` OSC 133 propagent l'état de troncature vers
  `MaskedCopyDialogViewModel` et sont journalisés uniquement par leur longueur.
  Un enregistrement arrêté par une déconnexion ou une fermeture d'onglet, ou arrêté
  à la main puis dont l'export échoue ou est refusé par le masquage, est
  conservé par `LastCastRecordingStore` pour une action ultérieure "Exporter le
  dernier enregistrement" : un seul emplacement, en mémoire gérée uniquement
  (jusqu'à 32 Mio), jamais écrit sur disque. Les secrets saisis avec écho restent
  donc en mémoire, non masqués, jusqu'à l'export de l'enregistrement, son
  remplacement par un autre ou la fermeture de l'application. L'export passe par
  la même question de masquage (masqué par défaut), et l'annuler conserve
  l'enregistrement. Le contenu de l'enregistrement et le nom d'affichage de la
  session ne sont jamais journalisés.
- **Conformité hors-ligne du parc SSH** (`SshFleetComplianceAnalyzer`) : aucun
  accès réseau, refus des chemins UNC `\\` et `//`, lecture locale bornée à
  256 Ko, audit des clés OpenSSH, FIDO2 (`sk-*`) et PuTTY PPK v2/v3, signalement
  des fichiers de clés corrompus ou illisibles sans arrêter l'analyse et
  neutralisation des cellules CSV. Une clé d'hôte RSA épinglée est jugée sur sa
  taille : sous 2048 bits elle est signalée comme trop courte, à partir de 2048
  bits elle n'est pas signalée. Quand la clé enregistrée ne donne pas sa taille,
  une clé enregistrée comme `ssh-rsa` est signalée comme un ancien algorithme.
- **Alertes proactives de certificat SSH, proxies sortants, `RemoteCommand`/`SetEnv` et lecteur `.cast`** :
  `SshCertificateExpiryEvaluator` vérifie le certificat utilisateur explicite ou
  voisin `-cert.pub` à la connexion (refus des chemins UNC/périphériques, plafond
  64 Ko) et affiche un avertissement non bloquant s'il est expiré ou expire sous
  30 jours. Les champs proxy HTTP CONNECT / SOCKS4 / SOCKS5 sur profils SSH et
  passerelles sont validés par `ImportedProfileValidator` et les fenêtres de
  profil/passerelle, conservés dans les tunnels multi-sauts, les passerelles
  d'outils et le relais SFTP compagnon, routés via
  `SshConnectionFactory.BuildConnectionInfo` (sonde de clé d'hôte comprise),
  inclus dans la clé de réutilisation des tunnels et retirés des profils partagés.
  `SshProxyPasswordEncrypted` est migré par `VaultMigrationEngine`, retiré à
  l'export, à l'import et dans `SshGatewayDto.CloneWithoutSecrets()`, vérifié
  lors du précontrôle des identifiants de passerelle, effacé des champs à
  l'enregistrement et couvert par `SensitiveLoggingGuardTests`.
  `SshStartupCommandPolicy` impose des noms POSIX valides et un échappement par
  guillemets simples pour `SetEnv`, rejette les caractères de contrôle, s'intègre
  dans `ProfileExecutionTrust.CarriesPostConnectPayload` et
  `ExecutionTrustDescriber` afin que les profils importés affichent visiblement
  leur commande et leurs variables et n'exécutent rien sans `ExecutionConfirmed`,
  et est retiré des profils partagés. `AsciinemaCastPlayerEngine` relit les
  fichiers `.cast` v2 en lecture seule sous plafonds stricts (`50 Mio`,
  `500 000` événements), et `AsciinemaPlayerDialog` verrouille son hôte WebView2
  via `WebView2Lockdown.Apply` avec blocage de toute navigation après chargement.
- **Durcissement post-Phase 7 et frontières de la Phase 8** : les proxies
  sortants HTTP CONNECT / SOCKS échouent en fail-closed
  (`SshConnectionFactory.BuildConnectionInfo`) et suppriment les requêtes DNS
  `SSHFP` côté client dès qu'un proxy est actif afin d'éviter toute fuite DNS
  contournant le proxy. Les invites de confiance et diagnostics de passerelle
  appliquent la parité `SshCryptoPolicy` et `@revoked` via
  `SshSessionDiagnosticFactory`. `SshStartupTrustGate` n'est pas un contrôle de
  clé d'hôte : il transmet seulement l'approbation par l'utilisateur de la
  commande de démarrage / `SetEnv` (`RemoteCommand`) d'un profil de
  `ConnectionService` vers `SshHandler` (SSH uniquement, pas SFTP). Le mode natif
  Windows OpenSSH (`ssh.exe`) sous ConPTY décide de la clé d'hôte dans
  Heimdall avant de lancer `ssh.exe` : la clé du serveur est sondée par SSH.NET
  (sans authentification) et jugée par les mêmes règles que les autres modes
  (clés révoquées refusées, épingle stockée multi-algorithme comparée,
  certificat vérifié selon les règles d'autorité approuvée, sinon boîte de
  dialogue de clé d'hôte de Heimdall). `ssh.exe` s'exécute ensuite avec
  `StrictHostKeyChecking=yes`, `CheckHostIP=no`, `UpdateHostKeys=no`, un
  `HostKeyAlias` fixe et `HostKeyAlgorithms` limité au type de la clé décidée,
  sur un fichier `known_hosts` éphémère UTF-8 sans BOM protégé par ACL réservée
  au propriétaire courant (`AclEnforcer.SetFileAcl`) qui ne contient que la ou
  les clés décidées, jamais l'ensemble du magasin ni `~/.ssh/known_hosts`.
  `ssh.exe` ne pose jamais de question sur les clés d'hôte et refuse toute autre
  clé. Quand la sonde échoue, les clés épinglées stockées de l'hôte qui ont un
  blob de clé sont utilisées ; une épingle ancienne sans blob refuse la
  connexion. Seules les clés d'hôte `ssh-ed25519`, `ecdsa-sha2-nistp256/384/521`
  et `ssh-rsa` sont acceptées. Le fichier est supprimé à la fin de la session
  (sortie du processus ou fermeture de l'onglet) et un balayeur nettoie les
  restes. `HostKeyAlgorithms` couvre aussi les algorithmes de certificat
  correspondants quand l'hôte a présenté un certificat. Seule une version
  Windows d'OpenSSH est utilisée : `ssh -V` doit annoncer `OpenSSH_for_Windows`,
  les versions MSYS, Cygwin et Git sont refusées, et les entrées de `PATH` qui
  ne sont pas entièrement qualifiées sont ignorées. Sous `StrictModern`, les
  listes KEX, chiffrements et MAC sont croisées avec ce que le `ssh.exe`
  installé prend en charge (`ssh -Q`) et une intersection vide refuse le
  lancement. `IdentitiesOnly=yes` est ajouté quand un fichier de clé est
  fourni. Les chemins de clé, de certificat et de `known_hosts` qui contiennent
  `%`, `${`, un guillemet double ou `\'`, ou qui se terminent par `\`, sont
  refusés car `ssh` les développerait ou les découperait mal. `SetEnv` exige
  OpenSSH 7.8 ou plus (le lancement est sinon refusé quand des variables sont
  définies) ; une valeur contenant un guillemet double, une apostrophe, une
  barre oblique inverse ou un caractère de contrôle n'est pas envoyée et un avis
  le signale, et `sshd` ignore les variables absentes de son `AcceptEnv`. La
  révocation de parc `authorized_keys` (`SshFleetAuthorizedKeysService`) réutilise
  les gardes atomiques anti-symlink et anti-verrouillage de dernière clé et
  neutralise les formules CSV à l'export. Les révocations sont sérialisées par hôte
  distant (nom d'hôte ou IP normalisé et port, l'utilisateur étant exclu) et non
  par profil ; seules les sélections identiques (profil, ligne, fichier) ne s'exécutent
  qu'une fois, un autre utilisateur ou profil à la même adresse a sa propre suppression ; les alias DNS et un nom face à son adresse IP ne sont pas détectés. Le
  scan et la révocation de parc respectent "confirmer la signature de l'agent" :
  l'invite nomme l'hôte et le port du profil (jamais l'extrémité locale d'un
  tunnel), dépend du jeton d'annulation de l'opération, et les opérations
  s'exécutent une par une tant qu'elle est active. Les lignes dont la clé est
  introuvable restent dans la liste avec la raison. L'export de transcription `.cast`
  passe en fail-closed par `TextRedactor` (refus d'export en cas de timeout ou
  troncature). La reconnexion automatique de tunnel (`TunnelReconnectPolicy`)
  est opt-in, bornée par `TunnelAutoReconnectMaxAttempts` et s'interrompt en
  fail-closed sans nouvelle tentative en cas d'écart de clé d'hôte, clé
  révoquée, échec d'authentification, refus de signature agent ou annulation
  utilisateur. Une reconnexion en arrière-plan ne pose jamais de question sur une
  clé d'hôte : elle se connecte avec un vérificateur qui refuse toute clé non
  déjà approuvée, donc une clé inconnue ou modifiée l'interrompt et l'utilisateur
  rouvre le tunnel pour examiner la clé. Elle n'ouvre pas non plus de question
  keyboard-interactive (authentification) ni de confirmation de signature de
  l'agent SSH : le répondeur d'authentification ne répond rien (le mot de passe
  enregistré part toujours vers une invite de mot de passe simple) et, quand la
  confirmation de signature de l'agent est activée, la signature est refusée (un
  refus : la tentative passe à la suite et, sans rien d'autre à essayer, s'arrête). Le
  tunnel cesse alors de réessayer et s'affiche Interrompu (état `Degraded`) avec un bouton
  **Reconnecter** ; la tentative lancée par ce clic est le seul moment où ces
  invites peuvent s'ouvrir. La supervision est indexée par la clé de
  suivi du tunnel : les tunnels `-R` sont donc supervisés aussi, et la perte d'un
  tunnel n'en reconnecte jamais un autre.
- La reconnexion automatique opt-in d'une session SSH ou SFTP (`SshAutoReconnect`)
  suit la même règle. La copie de connexion d'une tentative automatique est
  marquée (`BackgroundConnectGate`, à côté du profil, jamais dans ses données
  enregistrées), et chaque gestionnaire qu'elle traverse, le tunnel de passerelle
  et le volet compagnon SFTP compris, répond au lieu de demander : le répondeur
  keyboard-interactive ne répond rien (le mot de passe enregistré part toujours
  vers une invite de mot de passe simple), la confirmation de signature de
  l'agent, quand elle est activée, refuse la signature, la boîte de mot de passe
  Plink de Heimdall ne s'affiche pas et le vérificateur de clé d'hôte refuse
  toute clé non déjà approuvée. Une clé d'hôte modifiée est dite modifiée, jamais
  présentée comme un échec générique. La chaîne s'arrête alors (aucune autre
  tentative) et l'onglet reste avec la raison et un bouton **Reconnecter** ; le
  clic est une reconnexion interactive normale, le seul moment où ces invites
  peuvent s'ouvrir. Il en va de même pour les commandes post-connexion d'un
  profil non approuvé (sa commande de démarrage, ses variables `SetEnv` et ses
  étapes post-connexion) : une reconnexion automatique ne pose jamais la
  question, pas même une fois connectée. Quand le profil n'est pas approuvé
  (son indicateur `ExecutionConfirmed`, ou pour une session partagée
  l'approbation enregistrée de ses commandes actuelles), la tentative
  s'arrête avant de se connecter, la chaîne prend fin et l'onglet dit que ses
  commandes post-connexion demandent une confirmation ; **Reconnecter** pose la
  question habituelle. Dans un volet scindé, des étapes post-connexion non
  approuvées n'arrêtent pas la tentative : le volet se reconnecte, les étapes
  ne sont pas lancées et la barre d'état le dit. Un volet scindé est ici un
  terminal qui partage son onglet avec une autre session, ou qui a été échangé
  avec son panneau SFTP ; un terminal qui n'a que son propre panneau SFTP à côté
  de lui se comporte comme un onglet normal, où la tentative s'arrête comme
  ci-dessus. Les étapes ne s'exécutent qu'avec le client intégré :
  un profil OpenSSH ou à client externe dont les seules commandes non
  approuvées sont ses étapes post-connexion se reconnecte quand même ; ces
  clients n'exécutent jamais les étapes. Cas limite connu : quand le client intégré échoue puis que
  Plink réussit avec des étapes non approuvées, la chaîne s'arrête et
  Reconnecter ne pose pas la question. Un refus n'est jamais mémorisé : une
  reconnexion automatique ultérieure s'arrête à nouveau. L'ouverture des
  sessions enregistrées au lancement n'est pas une reconnexion automatique et
  pose toujours la question. Un onglet de connexion rapide est conservé de la
  même façon.
  Les invites saisies dans un terminal `ssh.exe` natif ou Plink sont celles du
  programme lui-même et restent hors périmètre. Une connexion Plink qui
  demanderait la boîte de mot de passe (par exemple une clé Pageant sans fichier
  de clé configuré) s'arrête désormais aussi à "authentification requise".
  Le compteur de tentatives de la chaîne ne repart de zéro qu'une fois que la
  session a atteint le shell (la première sortie standard du shell distant pour
  le client intégré et Plink, la première touche tapée pour une session
  `ssh.exe` natif ou Telnet) : un refus d'authentification qu'aucun
  classificateur ne nomme ne peut donc pas être réessayé sans fin.

### Comparaison des empreintes de clé d'hôte

`HostKeyStore.Verify` et `HostKeyTrustService.Verify` / `Trust` / `Import`
comparent l'empreinte stockée et l'empreinte présentée avec l'assistant partagé
`HostKeyStore.ConstantTimeEquals`, qui délègue à
`CryptographicOperations.FixedTimeEquals` après une garde d'égalité de longueur
sans risque ici, puisque les empreintes de clé d'hôte OpenSSH sont de taille
fixe : `SHA256:` suivi de 43 caractères base64. Les empreintes de clé d'hôte ne
sont pas secrètes (les serveurs les publient, `ssh-keyscan` les récupère, les
enregistrements DNS SSHFP les exposent) : il s'agit donc de défense en
profondeur, pas d'une mesure d'atténuation porteuse. Le motif est local à
`HostKeyStore` et ne doit pas être recopié tel quel pour comparer des secrets
de longueur variable.

### Import de known_hosts - bornes anti-déni de service

`KnownHostsParser` applique deux plafonds stricts lorsqu'il consomme des
fichiers `known_hosts` fournis de l'extérieur :

- **`MaxLineLength = 65 536`** - les lignes de plus de 64 Ko sont ignorées avec
  un diagnostic `MalformedLine` ; cela protège contre une ligne géante unique
  forçant une allocation importante.
- **`MaxFileSizeBytes = 50 MB`** - les fichiers de plus de 50 Mo sont refusés
  d'emblée avec un diagnostic typé `FileTooLarge`. L'importeur du coeur comme
  l'importeur côté application lisent en flux via `StreamReader` plutôt que
  `File.ReadAllText`, et encadrent les entrées/sorties d'un `try/catch` afin que
  les fichiers verrouillés ou illisibles se dégradent en diagnostics
  `FileReadError` au lieu de remonter des exceptions vers l'interface.

### Durée de vie du fichier de mot de passe SSH

Lorsqu'une session SSH interactive s'authentifie par mot de passe, ce mot de passe est écrit dans un
fichier éphémère transmis au lanceur via `-pwfile`, parce que l'alternative consiste à le placer sur
une ligne de commande que tout processus de la machine peut lire. Ce fichier vivait auparavant
jusqu'à la fin de la session : un secret nécessaire à une seule poignée de main pouvait donc rester
sur le disque pendant des heures.

Il est désormais supprimé au premier octet que le lanceur écrit sur stdout ou stderr - **mais
uniquement pour un lanceur dont le comportement de `-pwfile` a été mesuré**. Dans PuTTY 0.83,
`-pwfile` est traité à l'intérieur de `cmdline_process_param` pendant l'analyse de la ligne de
commande - une ligne lue, handle refermé aussitôt - strictement avant toute activité réseau : la
moindre sortie intervient donc après la lecture du mot de passe. Mesuré sur ce binaire : un
`-pwfile` illisible vers un hôte injoignable signale immédiatement l'erreur de fichier, là où un
fichier lisible vers le même hôte consomme au contraire l'intégralité du délai réseau.

Ce lanceur mesuré ne reçoit plus du tout de fichier : son mot de passe passe désormais par un tube
nommé, en session terminal comme en tunnel, comme décrit plus bas. Tout autre lanceur reçoit
encore le fichier, conservé toute la session terminal, ou jusqu'à ce que le port soit lié pour un
tunnel.

Cette conclusion vaut pour ce build et pour aucun autre. Heimdall laisse l'utilisateur pointer
`PlinkPath` vers n'importe quel exécutable : le lanceur est donc identifié par le SHA-256 de ses
octets, comparé au build mesuré livré dans `Assets/Tools/plink.exe`. Un autre build peut très bien
afficher quelque chose avant de lire le fichier ; pour tout autre exécutable - octets inconnus,
chemin illisible, échec quelconque - la suppression anticipée est retenue et le fichier est libéré à
la fin du processus, comme auparavant. Rien n'est accordé sur la foi d'un nom de fichier, d'un
répertoire, d'une ressource de version ou d'une chaîne affichée par `-V` : aucun de ces éléments ne
dit quoi que ce soit du moment où le fichier est lu.

Quand le lanceur n'est pas identifié comme le build fourni et qu'un mot de passe passe par le
fichier, la barre d'état le dit une fois la connexion établie : le mot de passe reste dans un
fichier temporaire jusqu'à la fin de la session.

Pour le build fourni, dans les sessions de terminal et dans les tunnels, le mot de passe ne passe plus du tout par un
fichier : il est remis par un tube nommé. Le tube porte un nom aléatoire, une seule instance créée de
façon qu'un processus qui détient déjà le nom fasse échouer la création, et une liste d'accès qui
n'autorise que l'utilisateur courant et refuse les ouvertures de session réseau. Heimdall
n'écrit le mot de passe qu'après avoir lu l'identifiant du processus client connecté et constaté qu'il
est égal à celui du lanceur démarré ; tout autre client, ou aucune connexion en 30 secondes, ne reçoit
rien, et le tube n'est jamais proposé une seconde fois. Un échec de création du tube fait échouer la
connexion : il ne bascule jamais vers le fichier. Tout lanceur qui n'est pas le build fourni
garde le fichier et la durée de vie décrite plus haut, pour les sessions de terminal comme pour les tunnels.

Identifier les octets ne suffit pas à lui seul à décrire **l'image qui s'exécute**, pour deux
raisons distinctes.

La première est le temps. Le gestionnaire peut attendre sur une boîte de dialogue interactive de mot
de passe, et cette attente n'est pas bornée ; une mise à jour légitime arrivant dans cette fenêtre
attribuerait le verdict précédent à un build non mesuré. Le mot de passe est donc résolu
intégralement d'abord, dialogue compris, et c'est seulement ensuite que l'exécutable est ouvert une
fois, haché depuis ce même handle et - en cas de correspondance - maintenu ouvert avec un partage
qui refuse l'écriture et la suppression jusqu'à ce que le lancement soit émis. Mesuré sur une copie
temporaire : tant que cet épinglage est tenu, l'image démarre toujours, tandis que la remplacer et y
écrire sont l'une comme l'autre refusées. L'épinglage est relâché dès que le lancement retourne, si
bien qu'une mise à jour ultérieure n'est pas bloquée pour toute la session.

La seconde est le chemin. **Un chemin absolu n'identifie pas un fichier.** Le handle ouvert épingle
le fichier, pas les répertoires nommés sur le trajet qui y mène : une jonction située n'importe où
dans le chemin peut être supprimée et recréée en pointant ailleurs pendant que le handle est tenu,
et la chaîne absolue identique se résout alors vers une autre image. Cela a été reproduit, pas
théorisé - avec un plink attesté et épinglé sous `...\current\plink.exe`, repointer la jonction
`current` puis lancer la même chaîne a exécuté un autre exécutable. `Path.GetFullPath` n'y change
rien : la chaîne était déjà absolue et déjà normalisée.

Un bail attesté porte donc aussi le chemin obtenu **depuis le handle lui-même**, par
`GetFinalPathNameByHandle`, tous les points d'analyse déjà suivis, et c'est ce chemin qui est lancé.
Mesuré : la forme retournée préfixée par `\\?\` démarre l'image, et démarre bien l'image attestée
même après que la jonction a été repointée. Si ce chemin ne peut pas être résolu, rien n'est
attesté : la connexion se poursuit sur le chemin configuré et le fichier de mot de passe attend la
fin du processus.

Ce n'est **pas** une défense contre un binaire hostile. Heimdall confie le mot de passe à
l'exécutable vers lequel on l'a pointé : un exécutable choisi pour le voler a déjà gagné. Ce que la
vérification d'identité établit est plus étroit : déterminer si une conclusion temporelle tirée d'un
build mesuré peut être appliquée au binaire réellement lancé.

**L'exposition est réduite, et le cas résiduel est plus étroit que ce qui était écrit ici au
départ.** Mesuré contre une cible OpenSSH 9.6p1 réelle dont la commande forcée est `sleep 600` - une
session qui se connecte puis ne dit plus rien du tout - le lanceur écrit malgré tout `Using username
"..."` sur stderr dès qu'il dispose d'un nom de connexion. Cela atteint la barrière via le flux de
sortie fusionné, et le fichier de mot de passe est supprimé 93 ms après le retour de la connexion,
alors que le processus tourne encore et que la fin du processus n'est pas survenue. Une commande
distante silencieuse est donc couverte.

**Un profil sans nom d'utilisateur configuré est désormais refusé plutôt que laissé exposé.** Dans
ce cas, le lanceur attend un nom de connexion et n'écrit rien sur l'un ou l'autre flux - mesuré :
zéro octet après trois secondes, processus toujours vivant - de sorte qu'aucun premier octet
n'arrive et que le fichier de mot de passe vivrait jusqu'à la fin du processus. Heimdall refuse donc
la connexion avant la boîte de dialogue de mot de passe, avant toute sonde de clé d'hôte ou mutation
de confiance, avant que le lanceur ne soit identifié et avant que le fichier n'existe, en demandant
à l'utilisateur de renseigner un nom d'utilisateur ou de se connecter par clé.

Le refus est limité aux connexions qui déposeraient un mot de passe sur le disque : un mot de passe
stocké, avec ou sans clé, ou bien ni mot de passe ni clé, puisque ce chemin va ensuite en réclamer
un. **Un profil qui s'authentifie par clé et sans mot de passe n'est pas concerné** - il n'écrit
jamais le fichier, il n'a donc rien à protéger ici, et rien n'est affirmé ici au sujet des
connexions par clé seule.

**Une réponse vide au mot de passe n'écrit aucun fichier.** Quand une session a un nom d'utilisateur mais ni mot de passe enregistré ni clé, la demande de mot de passe peut recevoir une réponse vide, pour se connecter avec Kerberos ou une clé Pageant. Heimdall n'écrit alors aucun fichier de mot de passe et aucun mot de passe n'est envoyé. Plink démarre toujours en mode batch (`-batch`), quels que soient les identifiants : il tourne sur une console que personne ne voit, donc une invite à laquelle il ne peut pas répondre (une clé refusée, un mot de passe enregistré erroné, une phrase secrète de clé, un second facteur, un nouveau mot de passe) attendrait indéfiniment. En mode batch, Plink se termine aussitôt et le terminal en donne la raison ("Échec de l'authentification." avec le motif). Le mot de passe enregistré parvient au Plink fourni et attesté par un tube nommé, sous Windows, quand il y a un mot de passe à envoyer ; le fichier de mot de passe, que Plink lit avant le contrôle du mode batch, ne sert que pour un lanceur non attesté, comme un `PlinkPath` personnalisé.

La fin du processus reste le filet de sécurité, tous les chemins qui libèrent le fichier passent par
une barrière unique afin que la suppression s'exécute exactement une fois, et un lancement qui
échoue ou qui est annulé libère sur-le-champ.

**Ce qui subsiste, et pour combien de temps.** La suppression est liée à la preuve que le lanceur a
lu le fichier, et la preuve diffère selon le chemin :

- Une session interactive ou un tunnel avec le plink fourni et attesté : il n'y a pas de fichier. Le
  mot de passe passe par le tube nommé décrit plus haut, fermé dès que le lanceur l'a lu, quand aucun
  lanceur ne se connecte en 30 secondes, ou quand la session se termine.
- Un tunnel avec un lanceur qui n'est pas le build fourni : le fichier est supprimé dès que le port local
  est lié, ce qui n'est **pas** conditionné par l'attestation ci-dessus. La fenêtre est normalement d'une à quatre secondes, et monte jusqu'à
  trente environ.
- **Dans une session de terminal, un plink personnalisé et non attesté garde le fichier pendant toute la session**, jusqu'à la fin du
  processus. Pointer `PlinkPath` vers un autre exécutable accepte cette exposition. Heimdall le signale
  une fois la session ouverte : "Ce Plink n'a pas pu être vérifié comme la copie fournie : le mot de passe reste dans un fichier temporaire jusqu'à la fin de la session."

Si Heimdall est tué ou plante dans l'une de ces fenêtres, le fichier reste dans le dossier temporaire,
réservé à son propriétaire, avec le préfixe `heimdall_ssh_pw_` (ou l'ancien `heimdall_pw_`). Au
démarrage, Heimdall balaie ses propres fichiers de ce type de plus de 10 minutes, et continue tant
qu'un fichier plus récent attend. L'âge n'est pas inférieur à 10 minutes parce que la garde
d'instance unique est propre à chaque racine de données : une seconde instance partage donc le dossier
temporaire, et les fichiers de clé publique de l'agent partagent le préfixe. Seuls les fichiers
appartenant à l'utilisateur courant sont touchés.

**Limite connue : le calendrier du balayage s'arrête dès qu'un balayage ne trouve rien en attente.**
Un Heimdall qui tourne longtemps ne balaie donc plus avant son redémarrage. Un orphelin laissé par un
plantage n'est récupéré qu'au démarrage suivant : il n'est **jamais** récupéré par Heimdall si Heimdall n'est pas
relancé.

### Profils importés qui exécutent quelque chose

Un profil issu d'un fichier peut démarrer un programme sur cet ordinateur (exécutable du shell local, arguments, répertoire de travail, élévation ; programme externe d'une console web ; fichier ICA Citrix) ou saisir des commandes post-connexion dans une session. L'import met `ExecutionConfirmed` à faux, et tant qu'il l'est, Heimdall énumère chaque valeur qu'il lancerait, commandes post-connexion comprises, comme l'avis de la boîte de dialogue (pour une session dont l'unique valeur de ce genre est un fichier ICA Citrix, il nomme ce fichier en une phrase), et demande confirmation avant de les lancer. L'acceptation à la connexion enregistre l'approbation, et la réponse par défaut, qui est aussi celle prise pendant que Heimdall se ferme, est "Ne pas exécuter". Modifier le profil n'y change rien : la boîte de dialogue de la session affiche au-dessus de ses onglets un avis qui énumère chacune de ces valeurs, étapes post-connexion comprises, même pour un protocole dont la boîte de dialogue ne les montre pas, et le profil n'est marqué comme approuvé que par le bouton "Autoriser l'exécution" de l'avis suivi de l'enregistrement, ou par l'acceptation de cette confirmation. Un profil créé dans la boîte de dialogue est approuvé.

L'import désactive aussi les interrupteurs de confiance de `ImportedTrustFlags` sur chaque profil qu'il crée, quoi que dise le fichier : transfert d'agent SSH, transfert X11 SSH, redirection des lecteurs RDP, redirection USB RDP, redirection de la webcam RDP, capture audio RDP (micro) et redirection des ports COM RDP. L'import OpenSSH lit `ForwardAgent` et `ForwardX11` et désactive les deux, le rapport d'import liste ce qui a été désactivé, et un import qui remplace un profil existant ne désactive que les interrupteurs que le fichier activerait, de sorte qu'un interrupteur que l'utilisateur avait déjà activé reste activé. `RemoteCommand` et `SetEnv` sont conservés, mais seule l'approbation `ExecutionConfirmed` ci-dessus permet de les exécuter ; une reconnexion automatique ne la demande jamais et s'arrête à la place (voir la règle de reconnexion automatique plus haut). NLA est importé tel que le fichier l'indique, mais l'aperçu d'import signale un profil dont le fichier le désactive. Quand un fichier `.rdp` remplace un profil existant et change son protocole, son hôte, son port, sa passerelle Bureau à distance ou son compte, les mots de passe enregistrés pour cet hôte sont effacés, pour qu'un fichier ne puisse pas détourner un mot de passe stocké vers une autre machine ; le récapitulatif d'import dit combien ont été effacés.

Un export JSON ne contient aucun secret. Quand un import JSON remplace un profil, chaque
secret enregistré n'est gardé que si ce pour quoi il a été donné n'a pas changé : pour un
mot de passe, le protocole, l'hôte, le port, le compte et le transport, ainsi que la route
par passerelle SSH (réglages de dossier appliqués, identifiants de passerelle réconciliés),
et la passerelle Bureau à distance pour celui du RDP ; pour une phrase secrète de clé, le
fichier de clé ; pour un mot de passe de proxy, le proxy ; pour une commande de lancement
Citrix, le StoreFront et l'application. Un identifiant de passerelle enregistré qui ne désignait
aucune passerelle sur cet ordinateur compte comme une route modifiée. Sinon il est effacé, et le
récapitulatif dit combien l'ont été, les commandes de lancement Citrix à part des mots de passe.
Un fichier à l'ancien format brut, qui range la phrase secrète d'une clé dans le champ du mot de
passe, garde ce sens.

Une redirection distante (`RemoteForward`, `ssh -R`) demande au serveur d'ouvrir un port qui revient vers cet ordinateur : un profil issu d'un fichier est donc soumis au même contrôle que les commandes ci-dessus. Tant que `ExecutionConfirmed` est faux, Heimdall demande avant d'ouvrir toute redirection distante, quel que soit le mode SSH (client intégré, PuTTY externe, Plink, OpenSSH natif, tunnel de passerelle), même si le profil ne porte aucune commande : la question nomme le port du serveur et le port local atteint, et quand une commande de démarrage est aussi en attente, pour un profil de cet ordinateur une seule question liste les deux, tandis qu'une session partagée est interrogée séparément sur la redirection. L'import OpenSSH conserve la redirection et la liste dans son aperçu. Refuser connecte sans la redirection et le dit dans la barre d'état ; accepter enregistre l'approbation sur le profil enregistré. Une session partagée est interrogée à chaque connexion et rien n'est enregistré. Une reconnexion automatique ne pose jamais la question : elle s'arrête sur la redirection, l'onglet le dit, et son bouton Reconnecter (interactif) la pose. Les outils d'analyse des clés, de rotation des clés et d'`authorized_keys` n'ouvrent jamais la redirection d'un profil non approuvé, et un profil non approuvé d'un autre protocole n'en ouvre jamais.

### Durcissement des arguments de sous-processus

`PlinkTunnelRunner` construit la liste d'arguments de plink via
`ProcessStartInfo.ArgumentList` (pas de concaténation de chaînes), et la tâche
de vidage de stderr est **jointe** au moment du `Stop()`, avant
`Process.Kill()`, de sorte que le lecteur en arrière-plan ne peut pas survivre
au tube auquel il était rattaché. Le sanitiseur de vidage (`SanitizeForLog`)
masque les affectations mot de passe / phrase secrète sur un seul jeton, les
affectations token / bearer jusqu'à la fin de ligne, ainsi que les options
`-pw` / `-pwfile`, afin qu'un écho inattendu de plink sur stderr ne puisse pas
faire fuiter des identifiants dans le journal applicatif.

### Source des mises à jour intégrées et relance

Le dépôt que le programme de mise à jour interroge est une constante de
compilation (`UpdateSource`), pas un réglage. C'était une paire de chaînes
dans le `settings.json` de l'utilisateur, non validées et affichées dans
aucune interface : quiconque pouvait écrire ce fichier pouvait rediriger le
programme de mise à jour vers un dépôt à lui, et le contrôle SHA-256 passait
parce qu'il est calculé contre le fichier de sommes de ce même dépôt. SHA-256
est un contrôle d'intégrité contre un transfert corrompu, pas un contrôle
d'authenticité ; tant que l'installateur n'est pas signé, la source est le
seul contrôle d'authenticité, elle est donc fixée. Les URL d'actifs et de
sommes lues dans le JSON de la release sont refusées si elles ne sont pas en
`https` sur `github.com`, `githubusercontent.com` ou un sous-domaine de l'un
des deux.

Le relanceur détaché tourne sous Windows PowerShell via un amorçage en mémoire
qui relit le script sous un handle interdisant l'écriture et vérifie son
SHA-256 épinglé avant de l'exécuter. L'amorçage a son propre chemin d'échec :
un script altéré ou impossible à analyser est refusé, enregistré comme un
échec de préparation, et l'application est relancée. Le script refuse
d'exécuter l'installateur tant que l'application tourne encore (un
installateur lancé sur un processus vivant le ferme de force en pleine
session), passe à l'installateur le répertoire de la copie en cours, et
enregistre une invite d'élévation refusée comme une annulation plutôt qu'un
échec. Un installateur n'est proposé qu'à une copie que l'installateur a
enregistrée en place ; une archive portable ou un déploiement MSI se voit
présenter la page de publication à la place.

Risque résiduel connu, consigné plutôt que corrigé : sur le chemin élevé,
l'installateur s'exécute en administrateur depuis un répertoire de
préparation que l'utilisateur non privilégié peut écrire. Le fichier
installateur lui-même est maintenu sous un bail interdisant l'écriture de la
vérification au lancement, il ne peut donc pas être substitué ; un fichier
voisin déposé à côté pourrait encore être résolu par le chargeur de
l'installateur.

La formule sur laquelle ce paragraphe se terminait était fausse et elle est
corrigée ici. "L'UAC n'est pas une frontière de sécurité" ne tranche pas la
question, parce que l'élévation n'est choisie que lorsque le répertoire
d'installation n'est pas accessible en écriture, c'est-à-dire pour une
installation par machine. Quand la personne qui exécute Heimdall n'est pas
administratrice, le consentement qu'elle voit est une demande d'identifiants
et l'installateur s'exécute sous un *autre compte, plus privilégié*. Cette
frontière-là, Microsoft la maintient.

Deux remèdes ont été mesurés le 2026-09-07 et les deux sont consignés, parce
que leur coût est la raison pour laquelle ceci reste un risque résiduel et non
un correctif. Une DACL n'accordant l'accès qu'aux administrateurs et à SYSTEM
est réécrite par son propre créateur non privilégié, qui possède le répertoire
et conserve `WRITE_DAC` (mesuré deux fois sans élévation, avec un contrôle
positif qui passe). Une entrée `Deny` sur `OWNER RIGHTS` tient - et son vrai
coût n'est pas d'être contournable, mais de retirer à la mise à jour sa propre
capacité à supprimer le répertoire de préparation et son script dans le
`finally`, ce qui échangerait un durcissement contre un répertoire abandonné
après chaque mise à jour.

### Entrées distantes dont le type ne peut pas être déterminé

Un listage classe chaque entrée distante : fichier régulier, répertoire, lien symbolique, tube,
socket, périphérique. Lorsque chacun de ces tests échoue, l'entrée est rapportée comme
**inclassable** plutôt que comme un fichier régulier. Cette valeur est le zéro de l'énumération : une
valeur non initialisée ou non mappée est donc la valeur non transférable, et une branche oubliée
échoue en fermeture plutôt qu'en ouverture.

Une entrée inclassable est refusée par l'orchestration applicative comme par le chemin SFTP gardé :
elle est exclue de l'inventaire transférable, elle n'est donc ni écrasée par une remontée, ni
téléchargée, ni collée, ni dupliquée, et la garde de remontée SFTP la refuse explicitement. Elle est
affichée avec une icône distincte afin de ne pas être prise pour un fichier. Le renommage reste
disponible, comme pour un tube ou un socket, car un renommage déplace un nom et ne lit ni n'écrit le
contenu de l'objet.

La borne exacte : cela couvre la classification propre au listage SFTP et le mappeur de listage FTP.
En FTP, une chaîne de permissions de neuf caractères est un mode seul et ne porte pas de caractère de
type : elle n'est donc pas lue comme telle ; une chaîne de dix caractères ou plus en porte bien un en
tête (le caractère supplémentaire des formes ACL `-rw-r--r--+` et SELinux `.` vient en dernier), et
un caractère de type que ce build ne reconnaît pas rend l'entrée inclassable. Ce que cela n'ajoute
**pas**, c'est une garde de type sur le chemin de remontée FTP lui-même :
`EnsureUploadTargetSupported` n'est toujours appelé que depuis le navigateur SFTP, si bien qu'une
remontée FTP ne consulte pas du tout le type de la destination. Cette lacune est antérieure à ce
changement, s'applique de la même façon aux liens, tubes, sockets et périphériques ; elle est suivie
séparément et n'est pas refermée ici.

Le listage basé sur `ls` utilisé pour la navigation sudo n'est pas concerné : il ignore déjà toute
ligne dont le caractère de type n'est pas l'un de ceux qu'il reconnaît. Ces lignes sont entièrement
écartées du listage ; elles ne sont pas classées comme inclassables, et cet écart ne doit pas être
lu comme produisant ce type.

### Ouvrir un lien hors de Heimdall

Trois surfaces confient une URL au shell : la bannière de mise à jour, depuis un flux de release
GitHub ; le terminal, quand vous faites Ctrl+clic sur une URL ou un lien que l'hôte distant a
affiché ; et l'éditeur de diagramme, quand une cellule d'un fichier possiblement importé porte un
lien. Les trois aboutissent à `Process.Start` avec `UseShellExecute = true`, l'appel qui laisse
Windows choisir un gestionnaire d'après le schéma : un `javascript:` ou un `file:` qui l'atteint est
un gestionnaire que Heimdall n'a jamais choisi.

Une seule décision se tient devant les trois. `ExternalUrlPolicy.TryResolveLaunchable` analyse la
chaîne comme une URI **absolue**, exige que le schéma soit `http` ou `https`, et rend la forme
absolue analysée. Le shell reçoit cette chaîne résolue, jamais le texte arrivé. Deux conséquences
à dire : une URL relative ou malformée est refusée avant même que l'analyse aboutisse, et la
comparaison de schéma est ordinale parce qu'`Uri` a déjà mis en minuscules ce qu'il a analysé.

**La surface du terminal est celle qui compte le plus.** Son URL vient de ce que la machine à
laquelle vous êtes connecté a choisi d'imprimer : c'est la seule des trois dont un attaquant
choisit l'entrée. C'était aussi la plus loin de l'attention de tous, la barrière ayant été
trouvée en regardant la bannière de mise à jour.

Le texte d'un lien de terminal peut nommer une adresse et mener à une autre. Un
simple clic n'ouvre donc rien, et le survol affiche l'adresse réelle : la partie
nom d'utilisateur est omise, les caractères cachés sont écrits sous forme de
codes, et l'adresse est coupée après 300 caractères. Le lecteur de sessions
enregistrées affiche l'adresse et n'ouvre rien.

La décision s'épelait autrefois trois fois, une par site, et le commentaire de classe décrivait
cette duplication comme la reprise du "canonical open-url pattern from the views". Réparer une
copie aurait laissé les deux autres, ce qui est la défaillance que ce dépôt a rencontrée plus
d'une fois. Les trois sites appellent désormais le même prédicat, et chaque appel est épinglé par
une garde qui lit la source, parce qu'aucun des trois n'est atteignable depuis un test.

Ce que cela ne fait pas : la décision porte sur le seul schéma. Une URL `https` bien formée vers
un hôte hostile est lancée, comme elle le serait depuis n'importe quel navigateur. Rien ici
n'inspecte la destination.

### Coller dans un terminal

Tout collage dans un terminal intégré (Ctrl+V, Ctrl+Shift+V, Shift+Insert, clic
droit, touche Coller) est lu et examiné par Heimdall avant tout envoi. Les
séquences qui ouvrent ou ferment un collage encadré sont retirées : un
presse-papiers piégé ne peut pas sortir du collage et faire passer la suite pour
une saisie au clavier. Heimdall demande d'abord une confirmation quand le texte
contient un saut de ligne, correspond à une commande destructrice connue, ou
contient un caractère de contrôle autre qu'une tabulation ou un saut de ligne.
La boîte de dialogue dit combien il y a de ces caractères de contrôle, et son
aperçu les écrit sous forme de codes.

Ce que cela ne fait pas : une fois le collage confirmé, les autres caractères de
contrôle sont collés tels quels. Les caractères de mise en forme invisibles
(largeur nulle, sens du texte) ne sont pas recherchés. Un aperçu long est coupé,
et le dit. La liste des commandes destructrices est une liste de motifs et
laisse passer ce qu'elle ne décrit pas. Une session ouverte dans PuTTY externe a
sa propre fenêtre, et un collage n'y est pas examiné.

### Collage du presse-papiers entre endpoints distincts

Un collage entre deux endpoints distants différents télécharge chaque fichier source et le dépose sur
le serveur de destination. Chaque noeud qu'il y crée, fichier comme répertoire, passe par une
primitive **exclusive** : un fichier est mis en attente puis publié par un lien physique, un
répertoire est réservé par un `mkdir` sans `-p`. Les deux échouent lorsque quelque chose occupe déjà
le nom, et c'est le serveur qui tranche, pas le client.

Un transport incapable d'offrir une telle primitive ne colle pas. FTP n'a aucune opération au moment
de la validation qui échoue lorsque la destination existe (tout se réduit à une vérification
d'existence côté client suivie d'un renommage) : il décline donc la capacité, et un collage entre
endpoints vers lui est refusé **avant** la création du moindre répertoire et avant l'envoi du moindre
octet.

Ce refus anticipé se décide par transport, pas par session. Une session SFTP qui annonce la capacité
mais ne peut pas atteindre son canal exec épinglé refuse plus tard, au premier noeud qu'elle tente de
publier : un fichier source peut alors déjà avoir été récupéré dans un temporaire local. Rien n'est
créé ni remplacé sur la destination dans ce cas, et le temporaire est supprimé ; ce qui est perdu,
c'est l'effort de transfert, pas des données.

Atteindre ce refus suppose que les deux volets soient reconnus comme des endpoints différents :
l'identité d'endpoint du presse-papiers est donc résolue par un point d'extension dédié que les
décorateurs propagent, et non en testant le type concret du navigateur. Un test de type répond au
sujet de l'enveloppe dès que le décorateur de journal d'opérations est en place, ce qui donnerait à
chaque volet FTP la même clé vide et ferait passer deux serveurs FTP *différents* pour un seul
endpoint. Les endpoints FTP distincts sont donc identifiés à travers le décorateur, et un collage
entre eux emprunte le chemin inter-endpoints et rencontre la barrière.

Une identité d'endpoint totalement indéterminable n'est jamais traitée comme une correspondance non
plus. Deux identités inconnues sont deux serveurs que personne ne saurait nommer : le collage est
donc routé vers le chemin inter-endpoints et publie de façon exclusive ou bien est refusé. Perdre
les métadonnées d'endpoint peut dégrader l'expérience ; cela ne peut pas rouvrir silencieusement un
écrasement.

Cela referme le contournement inter-endpoints. Cela ne change rien au contrat des opérations qui
sont réellement intra-endpoint : un renommage ou une copie au sein d'un même serveur se comporte
comme il l'a toujours fait.

Les listages de répertoires sont lus en direct depuis la destination plutôt que depuis ce que le
volet a affiché en dernier, mais ils servent **uniquement** à choisir un nom qui n'est pas déjà pris.
Un listage ne fait autorité sur rien : il est déjà périmé à l'instant où il revient. La garantie
provient de la réservation exclusive de chaque noeud, jamais d'une sonde préalable.

Ni une collision, ni une annulation, ni un résultat non confirmé n'autorisent jamais la suppression
de la source d'un couper. Une annulation, en particulier, n'est pas la preuve que rien n'a atterri :
un lien ou une création de répertoire peut prendre effet juste avant que la réponse ne soit perdue.
Heimdall demande le rechargement de la destination et, lorsque la session et le listage sont encore
disponibles, l'état rafraîchi est ce que vous voyez ; un rafraîchissement en échec ne change rien au
verdict. La source est conservée et l'entrée de presse-papiers est conservée dans les deux cas, car
un rechargement en échec ne transforme jamais une issue non confirmée en succès et n'autorise jamais
la suppression de la source.

Une fois chaque noeud publié et si rien n'a été laissé de côté, la source du
couper est supprimée. Une source SFTP ou FTP ne perd que les fichiers copiés,
puis chaque dossier copié qui est vide : un fichier ajouté pendant la copie, ou
un fichier caché qu'une liste FTP ne montrait pas, reste avec son dossier, et le
volet dit que le dossier source n'a pas pu être supprimé. SFTP conserve aussi un
fichier dont la taille ou la seconde de modification a changé avant que vienne son
tour d'être supprimé : il redemande chaque fichier au serveur juste avant la
suppression, de sorte que seule une écriture entre cette réponse et la demande de
suppression, ou qui conserve les deux valeurs, passe inaperçue. Un fichier seul
conservé ainsi est signalé comme modifié. FTP ne compare pas. La suppression d'un dossier interrompue (annulation, session
perdue, délai dépassé) arrête le collage avec son propre avertissement, car une
partie de la source a peut-être déjà disparu, et laisse l'entrée dans le
presse-papiers.

L'atomicité est par noeud, pas transactionnelle à l'échelle d'une arborescence. Un collage interrompu
en cours de route peut laisser une arborescence partielle sur la destination. C'est délibéré :
nettoyer récursivement un répertoire créé par le collage pourrait supprimer des entrées qu'un tiers y
a ajoutées entre-temps.

#### Ce contre quoi cela ne protège pas

La protection vise la **concurrence accidentelle** : deux volets, une vue périmée, un collègue qui
écrit dans le même répertoire au même moment.

Elle n'établit pas la provenance du contenu publié face à un acteur malveillant disposant du droit
d'écriture dans le même répertoire. Les chemins de mise en attente sont nommés, et un attaquant
capable de substituer l'entrée de mise en attente entre deux opérations par nom peut faire publier un
contenu que ce client n'a pas écrit. Le nettoyage par nom partage cette limite. Rien ici ne doit être
lu comme une défense contre une partie qui peut déjà écrire là où vous écrivez.

Les tests couvrent le contrat, le câblage et les commandes générées. **Aucun serveur SFTP réel n'est
sollicité nulle part dans la suite.** En particulier, qu'un `ln` ou un `mkdir` distant accepte `--`
comme marqueur de fin d'options est une propriété des utilitaires de ce serveur, pas quelque chose
qui soit démontré ici, ni une garantie universelle. Un utilitaire qui rejette ces formes fait échouer
la commande, et l'appelant refuse : il n'existe pas de repli vers une primitive susceptible de
remplacer la destination.

### Modifications distantes non enregistrées conservées sur cet ordinateur

Quand un volet de fichiers est détruit alors que son éditeur intégré contient des changements que vous n'avez ni enregistrés ni acceptés de perdre (une reconnexion, un verrouillage de l'espace de travail, une fermeture de session ou un arrêt de Windows), Heimdall garde le texte pour qu'il ne parte pas avec la session. Une fermeture de session ou un arrêt de Windows conserve le texte de chaque éditeur ouvert avant la fin de l'application.

- **Le magasin est chiffré pour votre compte Windows.** Le texte, le nom du fichier et le chemin sont protégés par DPAPI dans la portée de l'utilisateur courant, avec une entropie d'usage propre à cette fonction. Le dossier et chaque fichier portent une seule entrée d'accès, celle de l'utilisateur courant, et rien d'autre : ni administrateurs, ni SYSTEM. Les entrées sont supprimées après 7 jours.
- **Les copies libérées d'un éditeur externe ne sont surveillées que tant que l'application tourne.** Une copie conservée dans son dossier temporaire marqué parce que la fenêtre de son éditeur peut encore être ouverte (son volet a été reconnecté ou fermé, l'espace de travail verrouillé, ou le fichier rouvert) est surveillée pendant que Heimdall tourne, et un enregistrement fait ensuite dans cette fenêtre est stocké chiffré dans le même magasin, dans une entrée par copie que l'enregistrement suivant remplace. Rien n'est envoyé au serveur. Un enregistrement fait après la fermeture de Heimdall, ou dans une copie libérée par un lancement précédent, reste en clair dans le dossier temporaire marqué jusqu'au premier démarrage qui suit ces 7 jours, qui le supprime.
- **La copie de repli n'est pas chiffrée.** Quand le magasin ne peut pas être écrit, une copie est écrite à la place dans le dossier temporaire de l'éditeur, lisible par le seul utilisateur courant par la même entrée d'accès unique, dans l'encodage du fichier. C'est du texte en clair. Le nettoyage au démarrage suivant la supprime dès qu'elle a au moins 24 heures.

Limites résiduelles, dites franchement :

- Un plantage ou l'arrêt forcé du processus perd le texte : rien n'est écrit tant qu'une destruction de volet ou une fermeture de session n'a pas eu lieu.
- Un vidage mémoire du processus peut contenir le texte, et les chaînes en mémoire ne peuvent pas être mises à zéro.
- Une liste d'accès n'arrête jamais un administrateur. Hors ligne, seul DPAPI protège le texte stocké, et la copie de repli n'est pas protégée par lui du tout.
- Quand le dossier de données n'est pas sur NTFS, ou est un dossier portable dont le volume ne garde pas de listes d'accès, le magasin échoue et seule la copie de repli non chiffrée est utilisée.
- Storage Sense ou un outil de nettoyage peut supprimer la copie temporaire avant la fin des 24 heures.
- Une fermeture de l'application par le gestionnaire de redémarrage de Windows ou par un installeur passe par le même chemin de fermeture de session : le texte est conservé de la même façon, avec les mêmes limites.
- Une fermeture de session conserve ce que chaque éditeur contient à cet instant, dans un court budget de temps : un éditeur atteint après l'épuisement du budget n'est pas conservé.

### Copie masquée de la sortie d'un terminal

**Copier la sortie, secrets masqués** (Ctrl+Shift+M) copie le texte d'une session de terminal après un masquage par motifs, pour pouvoir le coller dans un ticket ou une discussion. Tout s'exécute sur la machine : pas de réseau, pas de service extérieur, rien d'écrit sur le disque. La fonction échoue de façon fermée : si une règle dépasse son délai, rien n'est copié, et le texte n'arrive dans le presse-papiers que lorsque vous appuyez sur **Copier** dans l'aperçu. Les règles sont des motifs et ratent ce qu'elles ne décrivent pas (noms d'utilisateur, chemins, un mot de passe tapé sans invite devant) ; les journaux de session ne sont pas masqués.

### Enregistrement de macros et variables d'environnement de démarrage

Une macro enregistrée conserve ce que vous avez tapé : deux protections s'appliquent.

- **Les invites de mot de passe ne sont pas enregistrées.** Le shell distant coupe l'écho sans prévenir le client, donc Heimdall lit l'invite : quand la ligne en cours d'écriture se termine par une invite de mot de passe (`password`, `passphrase` et leurs équivalents français, allemands et espagnols, avec un éventuel `for <utilisateur>`), ce que vous tapez est écarté de la macro jusqu'à Entrée, Ctrl+C ou Ctrl+D. Une saisie faite pendant qu'une commande s'exécute encore est retenue, puis libérée une ligne par invite fraîche du shell : une invite est une ligne qui commence après l'envoi de la commande, se termine par `$`, `#` ou un chevron épais suivi d'une espace, et ne contient aucun mot de passe (`%` et `>` ne comptent que si la ligne affichée au début de l'enregistrement s'y terminait). Une ligne affichée qui n'est pas une invite du shell entache la retenue, et une retenue entachée écarte ce qu'elle garde à l'invite suivante ; une invite de mot de passe l'écarte aussitôt. Rien n'est jamais enregistré sur un délai, et une saisie encore retenue à l'arrêt de l'enregistrement est écartée. Une seule garde couvre le client SSH intégré, `ssh.exe` natif et Plink.
- **Le fichier de macro est réservé à son propriétaire.** Les macros sont enregistrées par l'écrivain restreint : le dossier des macros et chaque fichier ne sont lisibles que par l'utilisateur courant, les administrateurs et SYSTEM, et un enregistrement remplace le fichier de façon atomique. Un fichier enregistré par une version antérieure garde ses anciens droits jusqu'au prochain enregistrement de la macro, et un dossier de macros créé par une version antérieure garde ses droits existants (le dossier n'est restreint que lorsque Heimdall le crée).
- **Les variables d'environnement de démarrage arrivent dans le shell sur une ligne précédée d'une espace.** Le client SSH intégré tape la ligne `export` avec une espace en tête, que bash (`HISTCONTROL=ignorespace` ou `ignoreboth`) et zsh (`HIST_IGNORE_SPACE`) laissent hors de l'historique du shell. Le canal d'environnement SSH n'est **pas** encore utilisé : la bibliothèque SSH employée n'expose pas cette requête, donc le client intégré prend toujours la ligne précédée d'une espace. `ssh.exe` natif transmet déjà `SetEnv` par le protocole ; Plink n'envoie aucune variable.

Limites résiduelles, dites franchement :

- Coûts acceptés de cette règle, qui échoue en fermé par conception : les invites à droite (powerlevel10k sur une ligne, invite droite de fish, format droit de starship, `RPROMPT` de zsh) et toute invite qui ne se termine pas par `$`, `#` ou le caractère sur lequel l'enregistrement a démarré ne sont pas reconnues, donc après la première touche Entrée plus rien n'est enregistré. La saisie anticipée répercutée pendant une longue commande, et la saisie dans vim, un REPL ou tout programme que Heimdall ne reconnaît pas, sont écartées. Après un abandon dû à une retenue entachée, l'enregistrement peut avoir une invite de retard. Un mot de passe tapé à l'avance qui s'exécute comme une commande du shell (un `sudo` en cache) ne peut pas être détecté.
- Une invite sans écho qui ne contient aucun mot d'invite (un code PIN, `read -s -p "Secret?"`) n'est pas détectée, et ce qui s'y tape est enregistré lorsque l'invite apparaît sans Entrée pressée depuis la dernière invite du shell ; une invite de PIN qui apparaît pendant l'exécution d'une commande entache la retenue et est écartée.
- Une ligne d'invite qui contient un mot de passe (par exemple un répertoire courant comme `~/.password-store`) n'est jamais reconnue comme invite du shell.
- Les lignes tapées à l'avance et écartées comme entachées peuvent quand même s'exécuter dans le shell après l'invite ; si l'une d'elles demande un mot de passe, ce qui est tapé entre l'invite du shell et cette invite de mot de passe est enregistré.
- Une ligne de sortie qui se termine comme une invite du shell (`$`, `#` ou le caractère sur lequel l'enregistrement a démarré, suivi d'une espace, sans mot de passe sur la ligne) compte pour une invite : ce qui est tapé après elle est enregistré.
- Un shell qui garde les lignes préfixées d'une espace dans son historique (bash sans `ignorespace`, zsh sans `HIST_IGNORE_SPACE`) enregistre quand même la ligne `export`.
- La ligne `export` est renvoyée par le terminal distant : elle reste dans le défilement, dans une transcription automatique de session et dans un enregistrement `.cast` en cours à la connexion.
- Avec `ssh.exe` natif, les valeurs de `SetEnv` figurent sur la ligne de commande locale du processus `ssh.exe`.

## Tests de sécurité

- Tests unitaires de la vérification TOFU :
  `tests/Heimdall.Ssh.Tests/HostKeyStoreTests.cs` et
  `tests/Heimdall.Ssh.Tests/IHostKeyVerifierIntegrationTests.cs`, dont un test
  de non-régression anti-interblocage qui exécute le callback de clé d'hôte sous
  un `SynchronizationContext` mono-thread avec un vérificateur lent et vérifie
  que le callback retourne en moins de 50 ms.
- Orchestration du service de confiance et aller-retour known_hosts :
  `tests/Heimdall.Ssh.Tests/KnownHostsImportExportTests.cs`.
- Protocole et IPC de l'agent SSH :
  `tests/Heimdall.Ssh.Tests/OpenSshAgentProtocolTests.cs` (encodage/décodage de
  protocole pur) et `tests/Heimdall.Ssh.Tests/OpenSshPipeAgentTests.cs`
  (transport par tube nommé utilisant un tube de test suffixé par un GUID,
  indépendant du véritable service Windows OpenSSH Agent).
- Assistant de nouvelle tentative de bind local :
  `tests/Heimdall.Ssh.Tests/TunnelManagerStartRetryTests.cs`, dont un test qui
  retient un vrai port TCP via `Socket.Bind` et confirme que l'assistant de
  nouvelle tentative échoue toujours en fermeture avec `AddressAlreadyInUse`.
- Tests de caractérisation de `TunnelManager` et identité de réutilisation
  tenant compte de la passerelle :
  `tests/Heimdall.Ssh.Tests/TunnelManagerTests.cs` et
  `tests/Heimdall.App.Tests/TunnelReuseIdentityTests.cs`.
- Couverture des décisions fail-closed de Plink :
  `tests/Heimdall.App.Tests/PlinkFailClosedTests.cs`.
- Fabrique de `SECURITY_ATTRIBUTES` Pageant et constructeur de SDDL self-only :
  `tests/Heimdall.Ssh.Tests/PageantClientTests.cs`
  (`BuildSelfOnlySddl_*`, `CreateSelfOnly_ManyAllocations_DoNotLeakOrThrow`).
- Comparaison d'empreinte à temps constant :
  `tests/Heimdall.Ssh.Tests/HostKeyStoreTests.cs`
  (`ConstantTimeEquals_*`).
- Distribution des événements de sécurité en cours de session et démontage du
  shell : `tests/Heimdall.Ssh.Tests/SshSessionFailureDispatcherTests.cs` et
  `tests/Heimdall.Ssh.Tests/SshShellSessionTeardownTests.cs`.
- Masquage des secrets sur stderr :
  `tests/Heimdall.Ssh.Tests/PlinkTunnelRunnerTests.cs`
  (`SanitizeForLog_RedactsBearerToEndOfLine`,
  `SanitizeForLog_RedactsTokenToEndOfLine`,
  `SanitizeForLog_RedactsSingleTokenPassword`,
  `SanitizeForLog_RedactsPlinkCredentialFlags`).
- Plafonds anti-déni de service de known_hosts et dégradation gracieuse des
  entrées/sorties : `tests/Heimdall.Core.Tests/Ssh/KnownHostsParserTests.cs` et
  `tests/Heimdall.Ssh.Tests/KnownHostsImportExportTests.cs`, plus
  `tests/Heimdall.App.Tests/KnownHostsImporterStreamingTests.cs`
  (`ImportFile_OversizedFile_RejectedWithoutThrowing`, cas de ligne trop
  longue).
- Escalade sudo SFTP, rotation de clé d'hôte en édition distante et cycle de vie
  des tâches de remontée :
  `tests/Heimdall.App.Tests/IsPermissionDeniedTests.cs`,
  `tests/Heimdall.App.Tests/RemoteFileEditorRotationTests.cs` et
  `tests/Heimdall.App.Tests/RemoteFileEditorTaskTrackingTests.cs`.
- Construction des commandes sudo et durcissement du lancement d'éditeur
  externe : `tests/Heimdall.App.Tests/SudoUploadCommandsTests.cs` et
  `tests/Heimdall.App.Tests/ResolveEditorPathTests.cs`.
- Analyseur FTP, validation hôte/port et couverture de l'avertissement en clair :
  `tests/Heimdall.App.Tests/FtpBrowserParsingTests.cs` et
  `tests/Heimdall.App.Tests/FtpHandlerValidationTests.cs`.
- Tests de non-régression sur l'injection shell : couverture d'`InputValidator`
  dans `tests/Heimdall.Core.Tests`.
- Assainissement de la génération de fichiers RDP :
  `tests/Heimdall.Rdp.Tests/RdpFileGeneratorTests.cs`.
- La CI impose : une compilation sans aucun avertissement sous
  `TreatWarningsAsErrors`, `dotnet format --verify-no-changes`, la lane de tests
  bloquante (la suite moins les cas marqués `CIUnstable` ou `RequiresDesktop`,
  qui tournent dans deux autres lanes signalant leurs échecs sans faire rougir
  l'exécution), la parité des locales JSON (chaque catalogue porte exactement
  le jeu de clés anglais, actuellement 7 800+ clés) et une analyse informative
  `dotnet list package --vulnerable`.
- Analyse des dépendances pour revue manuelle : `dotnet list Heimdall.slnx
  package --vulnerable --include-transitive`. La CI émet des avertissements mais
  ne bloque pas sur les résultats de vulnérabilité, car les avis contiennent
  parfois des faux positifs ou des entrées sans chemin de mise à niveau.
