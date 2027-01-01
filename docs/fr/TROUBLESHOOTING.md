<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
*Ce document est la version française de [../TROUBLESHOOTING.md](../TROUBLESHOOTING.md). / This document is the French version.*

# Heimdall - Guide de diagnostic

Index de tous les problèmes rencontrés pendant le développement et de leurs solutions.

## Sommaire

1. [RDP embarqué - écran blanc](#rdp-embedded-white-screen)
2. [RDP embarqué - code de déconnexion 4360](#rdp-embedded-disconnect-code-4360)
3. [RDP embarqué - plantage du RCW COM à la fermeture d'un onglet](#rdp-embedded-com-rcw-crash-on-tab-close)
4. [RDP embarqué - erreur HRESULT au redimensionnement](#rdp-embedded-resize-hresult-error)
5. [Remplissage automatique CredUI RDP - boîte de dialogue non détectée](#rdp-credui-autofill-dialog-not-detected)
6. [SSH - clés Pageant non reconnues par SSH.NET](#ssh-pageant-keys-not-recognized)
7. [Terminal SSH - touches fléchées inopérantes](#ssh-terminal-arrow-keys-not-working)
8. [Terminal SSH - aucune couleur, caractères étranges](#ssh-terminal-no-colors-strange-characters)
9. [Terminal SSH - le curseur clignote trop vite](#ssh-terminal-cursor-blinks-too-fast)
10. [WebView2 - DLL introuvable](#webview2-dll-not-found)
11. [Navigation par onglets - onglets bloqués par les sessions actives](#tab-navigation-blocked-by-sessions)
12. [WPF - DynamicResource dans BasedOn](#wpf-dynamicresource-in-basedon)
13. [WPF - gestionnaire Click XAML dans un Setter de Style](#wpf-xaml-click-handler-in-style-setter)
14. [Build - débordement du numéro de version](#build-version-number-overflow)
15. [Build - références de types ambiguës](#build-ambiguous-type-references)
16. [TOFU - HostKeyFingerprint sur un PSCustomObject](#tofu-hostkeyfingerprint-on-pscustomobject)
17. [Mots de passe - non enregistrés après modification](#passwords-not-saved-after-edit)
18. [Pageant - mauvaise valeur d'AGENT_COPYDATA_ID](#pageant-agent_copydata_id-wrong-value)
19. [Pageant - enregistrement des algorithmes RSA-SHA2](#pageant-rsa-sha2-algorithm-registration)
20. [Pageant - Sign() renvoie des octets bruts au lieu du blob](#pageant-sign-returns-raw-bytes-instead-of-blob)
21. [SFTP - la CheckBox se déclenche pendant l'analyse du XAML](#sftp-checkbox-fires-during-xaml-parse)
22. [SFTP - menu contextuel intercepté par MainWindow](#sftp-context-menu-intercepted-by-mainwindow)
23. [Citrix - storebrowse.exe introuvable](#citrix-storebrowseexe-not-found)
24. [Changement de thème - couleurs obsolètes après la bascule](#theme-switching-stale-colors-after-swap)
25. [Multi-Exec - la diffusion atteint les mauvais terminaux](#multi-exec-broadcast-sends-to-wrong-terminals)
26. [RDP embarqué - scintillement au redimensionnement](#rdp-embedded-resize-flicker)
27. [VNC - bibliothèque noVNC indisponible](#vnc-novnc-unavailable)
28. [VNC - conflit de port du proxy WebSocket](#vnc-websocket-port-conflict)
29. [Redirection X11 - aucun affichage](#x11-no-display)
30. [Telnet - la connexion se fige](#telnet-connection-hangs)
31. [FTP - échecs en mode passif](#ftp-passive-mode)
32. [Détachement d'onglet - session WebView2 perdue](#tab-detach-webview2)
33. [Serveur éphémère - accès refusé sur le port 69](#tftp-port-access-denied)
34. [Connexion rapide - échec d'une session SSH ad hoc](#quick-connect-ad-hoc-ssh-fails)
35. [Redimensionnement RDP - reconnexions persistantes (réglage delta/anti-rebond)](#rdp-resize-still-reconnecting-deltadebounce-tuning)
36. [SFTP - permission refusée sur le repli sudo (échec d'authentification)](#sftp-sudo-fallback-auth-failure)
37. [SFTP - le parseur de sudo ls affiche un répertoire vide](#sftp-sudo-ls-parser-empty)
38. [SFTP - le repli sudo n'utilise que les erreurs typées de permission refusée](#sftp-typed-permission-denied-only)
39. [WebView2 - erreur de configuration side-by-side (0x800736B1)](#webview2-sxs-error)
40. [Traversée HTTP - contournement par préfixe frère](#http-traversal-sibling-prefix)
41. [Scan par tunnel des outils - peu ou pas d'hôtes trouvés](#tool-tunnel-scan-few-hosts)
42. [SSH - liste des passerelles TestEnv vide après import](#ssh-testenv-gateway-dropdown-empty)
43. [RDP - IMsRdpExtendedSettings inaccessible par un accès de propriété dynamic](#rdp-extendedsettings-dynamic-access)
44. [SSH - clé d'hôte indisponible sur le repli Plink](#ssh-host-key-unavailable-plink)
45. [SSH/SFTP - clé d'hôte discordante en cours de session](#ssh-sftp-host-key-mismatch-mid-session)
46. [FTP - avertissement d'identifiants en clair](#ftp-cleartext-credential-warning)
47. [Passerelle WinRM - réponse serveur invalide HTTP 12152](#winrm-gateway-12152)
48. [Fournisseur d'identifiants KeePassXC - pièges courants](#keepassxc-credential-provider)
49. [RDP embarqué - session coupée peu après la connexion](#rdp-slow-server-cutoff)
50. [Tâche planifiée - exécutée mais rien de connecté](#scheduled-task-connected-nothing)
51. [SSH - le serveur pose une question interactive à laquelle ce client ne peut pas répondre](#ssh-keyboard-interactive-unsupported-prompt)
52. [Tunnel - repli Plink refusé pour un proxy SOCKS ou une redirection distante](#tunnel-plink-fallback-forwarding-unsupported)
53. [Mise à jour - la bannière dit que la mise à jour ne s'est pas appliquée](#update-did-not-apply)
54. [Terminal SSH (Plink) - les lignes longues reviennent à la ligne en colonne 80 ou écrasent l'invite](#ssh-plink-terminal-width)
55. [WinRM - la session se termine dès son ouverture](#winrm-session-ends-at-sign-in)
56. [WinRM - la stratégie d'exécution a refusé le script de connexion](#winrm-execution-policy-refused)
57. [SSH - un hôte qui ne répond pas échoue au bout de 15 secondes](#ssh-unresponsive-host-timeout)
58. [FTP/SFTP - le téléversement d'un nouveau fichier est refusé](#upload-new-file-refused)
59. [Paramètres - Enregistrer est grisé, ou refuse d'enregistrer](#settings-save-greyed-or-refused)
60. [Paramètres - un fichier de paramètres importé est refusé ou ne change rien](#settings-import-refused)
61. [Paramètres - "Configuration restaurée" au démarrage](#settings-restored-from-backup)
62. [Tunnel - "Plink s'est arrêté avant d'ouvrir le tunnel"](#tunnel-plink-exited-early)
63. [VNC - le serveur demande un nom d'utilisateur ou un mot de passe](#vnc-credentials-required)
64. [WebView2 - le pointeur disparait à la fermeture d'un terminal](#webview2-pointer-hidden-after-close)
65. [SSH - "Trop d'échecs d'authentification"](#ssh-too-many-authentication-failures)
66. [SSH - "La clé d'agent choisie pour cette session ... n'est chargée"](#ssh-agent-key-not-loaded)
67. [SSH - Une session avec une clé d'agent choisie est refusée sur le chemin Plink](#ssh-agent-key-plink-refused)
68. [SSH - Se connecter avec Kerberos ou une clé Pageant par Plink](#ssh-plink-kerberos-pageant)
69. [Antivirus - Heimdall est signalé comme une menace](#antivirus-flags-heimdall)
70. [FTP - "Refusé : le nom ... ne peut pas être envoyé tel quel au serveur FTP"](#ftp-name-refused)
71. [Terminal - Sélectionner du texte ne le copie plus, ou Ctrl+C copie au lieu d'interrompre](#terminal-copy-on-select-changed)
72. [SSH - "Le certificat d'hôte présenté par le serveur est invalide, expiré ou ne correspond pas au nom d'hôte"](#ssh-host-certificate-refused)
73. [SSH - "L'agent SSH n'a pas répondu à temps à la demande de signature"](#ssh-agent-sign-timeout)
74. [SSH - OpenSSH refuse une clé privée générée par une ancienne version de Heimdall](#ssh-old-private-key-refused)
75. [RDP externe - "Un lancement vers cet hôte ... est encore en cours"](#rdp-external-launch-in-flight)

---

<a id="rdp-embedded-white-screen"></a>
## RDP embarqué - écran blanc

**Symptôme** : le contrôle ActiveX RDP se connecte (OnConnected se déclenche) mais la zone d'affichage reste blanche.

**Cause racine** : problème d'airspace du `WindowsFormsHost` WPF. La surface de rendu du contrôle ActiveX n'est pas correctement liée au HWND visible parce que WPF n'a pas vidé son pipeline de layout avant l'appel à `Connect()`.

**Solution** : appliquer le motif éprouvé de vidage du layout avant ET après `Connect()` :
```csharp
// Before Connect()
FormsHost.UpdateLayout();
SurfaceContainer.UpdateLayout();
WinForms.Application.DoEvents();
Dispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));

// EnsureHostHandle - force handle creation
if (!_rdpHost.IsHandleCreated) { _ = _rdpHost.Handle; }

// After Connect()
FormsHost.UpdateLayout();
WinForms.Application.DoEvents();
```

**Point clé** : le `FormsHost` DOIT se trouver dans l'arbre visuel visible avec une taille valide AVANT `Connect()`. Utiliser une boucle de nouvelles tentatives si la surface n'est pas prête (jusqu'à 10 tentatives, intervalles de 120 ms).

**Fichiers** : `EmbeddedRdpView.xaml.cs` - `FlushLayoutPipeline()`, `BeginConnect()`

---

<a id="rdp-embedded-disconnect-code-4360"></a>
## RDP embarqué - code de déconnexion 4360

**Symptôme** : après une tentative de reconnexion, la session RDP se déconnecte avec le code de raison 4360.

**Signification** : le code 4360 signifie que la reconnexion à la session a échoué (3592 a le même sens). C'est un symptôme, pas une cause : le code ne dit pas pourquoi la reconnexion a échoué, et ce n'est pas une erreur de résolution d'affichage.

**À vérifier** : le serveur est toujours joignable et la session existe encore, le réseau n'a pas coupé, et les identifiants et la stratégie du serveur autorisent toujours la connexion. La surimpression de reconnexion propose, dans cet ordre, Reconnecter, Copier l'erreur, Copier le rapport anonymisé, Modifier le profil et Fermer.

**Délai de stabilisation du redimensionnement** : après `OnConnected`, Heimdall retient les mises à jour de résolution pendant un délai, pour qu'une session encore en train de négocier sa géométrie ne soit pas redimensionnée aussitôt. Le clavier et la souris ne sont pas bloqués pendant ce délai.
- Valeur par défaut : 10000 ms (`AppSettings.RdpResizeEnableDelayMs`).
- Modifiable globalement dans les paramètres ("Délai de stabilisation de la résolution après connexion") ou par serveur dans la boîte de dialogue du serveur ; la valeur par serveur remplace la valeur globale.
- La valeur 0 désactive le délai.
- Le délai ne s'applique que lorsque les mises à jour dynamiques de résolution sont activées pour le serveur. Le champ par serveur s'affiche pour les modes de résolution "Adapter à la fenêtre" et "Fixe".

**Redimensionnement avant l'ouverture de session** : tant que l'écran de connexion distant est affiché, la session refuse un redimensionnement en direct. Heimdall se rabattait alors sur une reconnexion complète, et cette reconnexion échouait avec le code 4360 quand le délai prenait fin avant que l'utilisateur ait ouvert sa session. Depuis ce correctif, un redimensionnement refusé avant l'ouverture de session reste en attente : il est appliqué 5 secondes après l'ouverture de la session distante, sans reconnexion. Si vous choisissez une résolution avant d'ouvrir la session, ou basculez en plein écran dans une session sans résolution choisie ni fixe, un message vous le signale. Une résolution choisie ou fixe est conservée en plein écran : la bascule elle-même n'affiche donc aucun message. Un serveur qui ne signale jamais l'ouverture de session retrouve la reconnexion de secours 3 minutes après la connexion.

**Fichiers** : `EmbeddedRdpView.xaml.cs` - `EnableResolutionUpdatesAsync()`

---

<a id="rdp-embedded-com-rcw-crash-on-tab-close"></a>
## RDP embarqué - plantage du RCW COM à la fermeture d'un onglet

**Symptôme** : `COM object that has been separated from its underlying RCW cannot be used` lors de la fermeture d'un onglet de session.

**Cause racine** : l'`ArrangeOverride` de WPF tente de redimensionner le contrôle ActiveX APRÈS sa libération. Le `WindowsFormsHost` référence encore l'objet COM pendant le layout.

**Solution** : masquer le `FormsHost` et retirer son enfant AVANT de libérer l'objet COM :
```csharp
// CRITICAL ORDER:
FormsHost.Visibility = Visibility.Collapsed;  // Stop layout
FormsHost.Child = null;                       // Remove COM from tree
_rdpHost.Disconnect();                        // Then disconnect
_rdpHost.DetachEventSink();                   // Remove event sink
_rdpHost.Dispose();                           // Finally dispose
```

**Fichiers** : `EmbeddedRdpView.xaml.cs` - `Dispose()`

---

<a id="rdp-embedded-resize-hresult-error"></a>
## RDP embarqué - erreur HRESULT au redimensionnement

**Symptôme** : `Unexpected HRESULT has been returned from a call to a COM component` pendant un redimensionnement.

**Cause racine** : `SetDisplay()` ou `UpdateResolution()` appelé alors que la session RDP est en cours de connexion (pas encore totalement établie).

**Solution** : n'appeler `UpdateResolution` que lorsque `IsConnected == true` ET après le délai de stabilisation.

**Fichiers** : `EmbeddedRdpView.xaml.cs` - `OnResizeTimerTick()`

---

<a id="rdp-credui-autofill-dialog-not-detected"></a>
## Remplissage automatique CredUI RDP - boîte de dialogue non détectée

**Symptôme** : les balayages du remplissage automatique CredUI ne trouvent que 8 fenêtres de premier niveau et ne détectent jamais la boîte de dialogue d'identifiants "Windows Security".

**Cause racine** : la boîte de dialogue CredUI issue d'un contrôle ActiveX embarqué n'est PAS une fenêtre de premier niveau - c'est une fenêtre enfant/possédée créée par le thread du contrôle RDP. `EnumWindows` ne trouve que les fenêtres de premier niveau.

**Solution** : en complément d'`EnumWindows`, balayer aussi tous les threads du processus courant avec `EnumThreadWindows` :
```csharp
foreach (ProcessThread thread in Process.GetCurrentProcess().Threads)
{
    EnumThreadWindows((uint)thread.Id, callback, IntPtr.Zero);
}
```

Utiliser également UI Automation (`System.Windows.Automation`) pour les boîtes de dialogue CredUI modernes basées sur XAML, avec `SendMessage`/`BM_CLICK` Win32 en repli pour les boîtes de dialogue classiques.

Lorsque le remplissage automatique échoue silencieusement, activez la journalisation de niveau Debug pour `CredentialAutofill` et examinez l'entrée d'énumération des brokers ajoutée dans `1d7c78c` : les titres des fenêtres candidates, les noms de processus et les motifs de rejet expliquent pourquoi une invite a été rejetée. Ces diagnostics ne contiennent que des métadonnées ; les champs d'identifiants et le contenu des champs de saisie n'apparaissent pas dans le journal.

**Mode Externe sous Windows 11** : l'invite de mstsc.exe est dessinée par `CredentialUIBroker` et son titre est toujours "Sécurité Windows", sans le nom de la machine. Heimdall ne peut pas savoir pour quelle machine elle est affichée (cela peut aussi être la passerelle RD) et vous la laisse donc : le journal indique `host-title-mismatch`, ou `host-name-not-whole` quand le nom de la machine n'est qu'un morceau du titre. `owner-unknown` et `owned-by-another-process` signifient que le titre nommait la machine, mais que l'invite n'a pas pu être rattachée à ce mstsc.exe. Le mot de passe enregistré parvient toujours à mstsc.exe par l'entrée Windows, sauf quand Credential Guard en interdit l'usage.

**Profil avec une passerelle RD** : Heimdall ne surveille pas l'invite de cette session, en mode embarqué comme en mode externe, car elle peut être celle de la passerelle alors que le mot de passe enregistré est celui du serveur. Aucune des raisons ci-dessus n'est journalisée pour elle ; le journal indique `RDP prompts left to the user`. Saisissez vous-même le mot de passe de la passerelle. Le guide de sécurité indique la seule limite de cette règle.

**Fichiers** : `CredentialAutofill.cs` - `GetVisibleWindows()`, `InjectPassword()`

---

<a id="ssh-pageant-keys-not-recognized"></a>
## SSH - clés Pageant non reconnues

**Symptôme** : `Server rejected the SSH key` ou `No suitable authentication method found` alors même que Pageant tourne avec des clés chargées.

**Cause racine** : SSH.NET 2026.0.1 n'intègre pas de prise en charge de l'agent Pageant. Le repli `NoneAuthenticationMethod` ne déclenche pas la négociation Pageant.

**Solution** : approche en deux volets :
1. **Client IPC Pageant** : le `PageantClient` maison dialogue avec Pageant via la mémoire partagée Win32 (`CreateFileMapping` + `WM_COPYDATA`). Chaque clé devient une `PageantAgentKey`, que `SshAgentKeyWrapper` encapsule en `IPrivateKeySource` pour SSH.NET (la signature passe par `SshAgentHostAlgorithm`).
2. **Repli Plink** : quand `SshConnectionFactory.RequiresPlinkFallback()` trouve le transfert d'agent activé sur le profil et un agent compatible Plink (Pageant) en cours d'exécution, utiliser `PlinkTunnelRunner` pour les tunnels et `PipeModeSession` pour le SSH interactif. Plink dialogue nativement avec Pageant.

**Fichiers** : `Pageant/PageantClient.cs`, `SshConnectionFactory.cs`, `ConnectionService.cs`

---

<a id="ssh-terminal-arrow-keys-not-working"></a>
## Terminal SSH - touches fléchées inopérantes

**Symptôme** : les touches fléchées ne parcourent pas l'historique des commandes dans bash. Appuyer sur Haut affiche `^[[A` à la place.

**Cause racine** : ConPTY (`CreatePseudoConsole`) convertit les séquences d'entrée VT en événements clavier de la console Windows, puis les reconvertit. Cette double conversion casse les séquences d'échappement des touches fléchées.

**Solution** : utiliser le **mode pipe** (PAS ConPTY) pour les terminaux SSH. `PipeModeSession` redirige stdin/stdout directement, sans pseudo-console. Combiné à l'option `-t` de plink (qui force l'allocation d'un PTY distant), les séquences VT passent en brut.

```
xterm.js → ESC[A → stdin pipe → plink -t → remote PTY → bash
bash → ESC[A response → stdout pipe → xterm.js
```

**Règle clé** : ne JAMAIS utiliser ConPTY pour des terminaux SSH qui passent par plink. ConPTY est réservé aux shells locaux.

**Fichiers** : `PipeModeSession.cs`, `ConnectionService.cs` - `ConnectSshViaPlinkAsync()`

---

<a id="ssh-terminal-no-colors-strange-characters"></a>
## Terminal SSH - aucune couleur, caractères étranges

**Symptôme** : le terminal affiche des codes d'échappement ANSI bruts comme `[?2004h`, `[0;32m` au lieu des couleurs. Pas de curseur.

**Cause racine** : l'implémentation initiale utilisait un `TextBlock` WPF avec suppression des séquences ANSI. Un TextBlock ne sait pas rendre les séquences d'échappement d'un terminal.

**Solution** : remplacer par **WebView2 + xterm.js**, le moteur de rendu de terminal standard du marché :
- xterm.js prend en charge TOUT le rendu VT100/xterm (couleurs, curseur, historique de défilement, souris)
- transfert de données binaire-safe en base64 entre le processus et xterm.js
- `PostWebMessageAsString` pour C# → JS, `WebMessageReceived` pour JS → C#

**Fichiers** : `EmbeddedSshView.xaml`, `EmbeddedSshView.xaml.cs`, `Assets/terminal.html`

---

<a id="ssh-terminal-cursor-blinks-too-fast"></a>
## Terminal SSH - le curseur clignote trop vite

**Symptôme** : le curseur xterm.js clignote extrêmement vite, bien plus rapidement que la normale.

**Cause racine** : WPF et WebView2 se disputent le focus. Les gestionnaires `GotFocus` et `PreviewMouseDown` du UserControl appellent `FocusTerminal()`, qui donne le focus à WebView2, ce qui déclenche `LostFocus` côté WPF, qui redéclenche `GotFocus` → boucle de focus infinie.

**Solution** :
1. Supprimer les gestionnaires `GotFocus` et `PreviewMouseDown`
2. N'appliquer le focus qu'UNE SEULE fois, après l'envoi du message `ready:` par xterm.js
3. Ralentir le clignotement du curseur via CSS : `animation-duration: 1.2s`

**Fichiers** : `EmbeddedSshView.xaml.cs`, `Assets/terminal.html`

---

<a id="webview2-dll-not-found"></a>
## WebView2 - DLL introuvable

**Symptôme** : `Unable to load DLL 'WebView2Loader.dll'` à l'exécution.

**Cause racine** : `WebView2Loader.dll` est une DLL native (non managée) que `dotnet publish` ne copie pas dans le répertoire de sortie. Elle est placée dans le sous-dossier `lib/webview2/` au lieu d'être à côté de l'exécutable.

**Solution** : la copier explicitement dans `Build.ps1` après la publication :
```powershell
Copy-Item "src\Heimdall.App\lib\webview2\WebView2Loader.dll" $outputDir -Force
```

**Fichiers** : `Build.ps1`

---

<a id="tab-navigation-blocked-by-sessions"></a>
## Navigation par onglets - onglets bloqués par les sessions actives

**Symptôme** : lorsqu'une session SSH ou RDP est ouverte, cliquer sur les onglets Tunnels/Scheduled/Settings ne produit aucun effet.

**Cause racine** : plusieurs architectures de layout ont été essayées :
1. **Sessions en superposition globale** (`Panel.ZIndex=10`) : bloque tous les onglets situés dessous
2. **Sessions dans une Grid séparée** : les sessions sont masquées au changement d'onglet mais jamais restaurées

**Solution** (issue de l'audit d'architecture Gemini) : les sessions vivent À L'INTÉRIEUR de la colonne 2 de la Grid Servers. Au changement d'onglet, la Grid Servers entière est masquée (`Visibility=Collapsed`) - les sessions ne sont PAS détruites, seulement suspendues visuellement. Le retour sur Servers les restaure.

Correctifs complémentaires :
- `Panel.ZIndex=100` sur la barre d'outils garantit que les clics atteignent les RadioButtons au-dessus de WebView2
- `ClipToBounds=True` sur la Grid de contenu empêche le débordement de WebView2
- Gestion du focus : pas de va-et-vient de focus entre WPF et WebView2

**Règle clé** : les sessions sont enfants de l'onglet Servers, jamais une superposition globale.

**Fichiers** : `MainWindow.xaml`, `MainWindow.xaml.cs`

---

<a id="wpf-dynamicresource-in-basedon"></a>
## WPF - DynamicResource dans BasedOn

**Symptôme** : `A 'DynamicResourceExtension' cannot be set on the 'BasedOn' property of type 'Style'`

**Cause racine** : limitation de WPF - `BasedOn` n'accepte que `StaticResource`, pas `DynamicResource`.

**Solution** : remplacer `BasedOn="{DynamicResource ...}"` par `BasedOn="{StaticResource ...}"`.

---

<a id="wpf-xaml-click-handler-in-style-setter"></a>
## WPF - gestionnaire Click XAML dans un Setter de Style

**Symptôme** : `Set connectionId threw an exception` au chargement d'une fenêtre contenant un ContextMenu défini dans un Setter de Style qui utilise des gestionnaires d'événement `Click`.

**Cause racine** : WPF ne sait pas résoudre les gestionnaires d'événement en XAML lorsque le ContextMenu est défini à l'intérieur d'un `<Setter.Value>` - la méthode du gestionnaire n'est pas dans la portée.

**Solution** : construire le ContextMenu par programmation dans le code-behind plutôt qu'en XAML.

**Fichiers** : `MainWindow.xaml.cs` - `OnSessionTabRightClick()`

---

<a id="build-version-number-overflow"></a>
## Build - débordement du numéro de version

**Symptôme** : `Arithmetic operation resulted in an overflow` pendant la génération des ressources Win32.

**Cause racine** : `<Version>2026.031614</Version>` - le segment `031614` dépasse la limite de 65535 des champs de version Win32.

**Solution** : utiliser des propriétés de version distinctes :
- `<Version>1.Y.MMDD.N</Version>` pour la compatibilité Win32 (AssemblyVersion), `Y` étant l'année moins 2026
- `<InformationalVersion>YYYY.MMDDxx</InformationalVersion>` pour l'affichage

**Fichiers** : `Build.ps1`, `Heimdall.App.csproj`

---

<a id="build-ambiguous-type-references"></a>
## Build - références de types ambiguës

**Symptôme** : `'Point' is an ambiguous reference between 'System.Drawing.Point' and 'System.Windows.Point'`

**Cause racine** : `UseWindowsForms=true` dans le csproj importe les types System.Drawing en plus des types System.Windows.

**Solution** : qualifier complètement les types ambigus : `System.Windows.Point`, `System.Windows.DataObject`.

---

## Build - Build.ps1 -SkipTests avec dotnet test --no-build

**Symptôme** : après un `Build.ps1 -SkipTests`, l'appel à `dotnet test --no-build` exécute des assemblies de test obsolètes, ou ne les trouve pas du tout.

**Cause racine** : `-SkipTests` saute à la fois la passe de tests et la reconstruction des assemblies de test. `--no-build` réutilise ensuite ce qui se trouve déjà sur le disque.

**Solution** : lorsque vous itérez sur les tests après un build `-SkipTests`, lancez explicitement `dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false` avant `dotnet test`.

---

## Build - verrous de fichiers MSB3026 dus à Heimdall / testhost

**Symptôme** : `dotnet build` ou `dotnet test` émet `MSB3026: Could not copy ...` ou `MSB3027: Could not copy ...` sur `Heimdall.App.dll`, `Heimdall.App.Tests.dll` ou d'autres assemblies de sortie. Le verrou persiste malgré les nouvelles tentatives.

**Cause racine** : l'un de ces deux processus maintient le fichier de sortie ouvert :
- une instance de `Heimdall.exe` encore en cours, issue d'une session de débogage ou d'exécution précédente ;
- un `testhost.exe` résiduel laissé par un `dotnet test` antérieur (fréquent quand la suite a été annulée, a planté, ou quand un build et une exécution de tests se sont chevauchés).

**Solution** :
1. Tuer les fautifs :
   ```powershell
   Get-Process Heimdall, testhost -ErrorAction SilentlyContinue | Stop-Process -Force
   ```
2. Reconstruire explicitement :
   ```bash
   dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false
   ```
3. Relancer les tests séquentiellement :
   ```bash
   dotnet test Heimdall.slnx --no-build
   ```

**Prévention** : évitez de lancer `Build.ps1` ou `dotnet test` pendant qu'une instance de débogage de Heimdall tourne encore. Si la suite a été annulée en cours d'exécution, faites le ménage des `testhost.exe` avant la tentative suivante.

---

<a id="tofu-hostkeyfingerprint-on-pscustomobject"></a>
## TOFU - HostKeyFingerprint sur un PSCustomObject

**Symptôme** : `The property 'HostKeyFingerprint' cannot be found on this object` (problème hérité de Heimdall v1).

**Cause racine** : les objets passerelle/serveur issus de la désérialisation JSON sont des `PSCustomObject`, pas des instances de classes C#. Les nouvelles propriétés ajoutées au modèle C# n'existent pas sur les objets désérialisés.

**Solution** : ajouter une garde `Add-Member` avant l'affectation :
```powershell
if (-not $gateway.PSObject.Properties['HostKeyFingerprint']) {
    $gateway | Add-Member -MemberType NoteProperty -Name 'HostKeyFingerprint' -Value $null
}
$gateway.HostKeyFingerprint = $fingerprint
```

**Fichiers** : `ConnectionManager.psm1`, `EmbeddedSsh.psm1`, `HeimdallSftpPanel.ps1`

---

<a id="passwords-not-saved-after-edit"></a>
## Mots de passe - non enregistrés après modification

**Symptôme** : le champ mot de passe apparaît vide à la réouverture de la boîte de dialogue d'édition du serveur après enregistrement.

**Cause racine** : `ServerDialogViewModel.ToDto()` ne mappait pas `RdpPassword`/`SshPassword` vers `RdpPasswordEncrypted`/`SshPasswordEncrypted` via DPAPI.

**Solution** :
1. Chiffrer les nouveaux mots de passe dans `ToDto()` : `DpapiProvider.Protect(password)`
2. Conserver les mots de passe chiffrés existants à l'édition (si l'utilisateur n'a pas modifié le champ)
3. Stocker `ExistingRdpPasswordEncrypted`/`ExistingSshPasswordEncrypted` dans le ViewModel

**Fichiers** : `ServerDialogViewModel.cs`

---

<a id="pageant-agent_copydata_id-wrong-value"></a>
## Pageant - mauvaise valeur d'AGENT_COPYDATA_ID

**Symptôme** : `PageantClient` envoie une requête à Pageant mais ne reçoit aucune réponse. Pageant semble en cours d'exécution avec des clés chargées, mais l'authentification SSH.NET échoue avec "no suitable method found".

**Cause racine** : le champ `COPYDATASTRUCT.dwData` doit valoir exactement `0x804e50ba` (`AGENT_COPYDATA_ID`). Toute autre valeur amène Pageant à ignorer silencieusement le message `WM_COPYDATA`.

**Solution** : vérifier que la constante est correcte :
```csharp
private const uint AGENT_COPYDATA_ID = 0x804e50ba;
```

**Fichiers** : `Pageant/PageantClient.cs`

---

<a id="pageant-rsa-sha2-algorithm-registration"></a>
## Pageant - enregistrement des algorithmes RSA-SHA2

**Symptôme** : les clés Pageant sont chargées dans SSH.NET mais le serveur refuse l'authentification. Les journaux du serveur indiquent "no matching host key type found" ou un message similaire.

**Cause racine** : les serveurs SSH modernes désactivent l'ancien `ssh-rsa` (SHA-1) et exigent `rsa-sha2-256` ou `rsa-sha2-512`. SSH.NET n'enregistre pas automatiquement ces algorithmes lorsqu'on utilise une implémentation personnalisée d'`IPrivateKeySource`.

**Solution** : proposer les algorithmes RSA-SHA2 depuis la source de clé elle-même. Pour une clé d'agent `ssh-rsa`, `SshAgentKeyWrapper` renvoie trois algorithmes d'hôte, les deux premiers signant avec le drapeau d'agent correspondant :
```csharp
new SshAgentHostAlgorithm("rsa-sha2-256", key, SshAgentSignFlags.RsaSha2_256),
new SshAgentHostAlgorithm("rsa-sha2-512", key, SshAgentSignFlags.RsaSha2_512),
new SshAgentHostAlgorithm("ssh-rsa", key),
```

**Fichiers** : `Agents/SshAgentKeyWrapper.cs`, `Agents/SshAgentHostAlgorithm.cs`

---

<a id="pageant-sign-returns-raw-bytes-instead-of-blob"></a>
## Pageant - Sign() renvoie des octets bruts au lieu du blob

**Symptôme** : l'authentification SSH démarre (la clé est proposée) mais échoue pendant l'échange de signature. Le serveur rejette la signature.

**Cause racine** : SSH.NET attend le blob de signature complet au format SSH : `[4 bytes: algorithm name length][algorithm name][4 bytes: signature length][signature bytes]`. `PageantClient.SignData()` renvoie déjà ce blob complet en provenance de Pageant. Retirer le préfixe d'algorithme, réencapsuler le blob une seconde fois ou ne renvoyer que les octets bruts de signature corrompt la signature.

**Solution** : `SshAgentHostAlgorithm.Sign()` doit renvoyer inchangé le blob issu de `PageantAgentKey.Sign()`. `SshAgentKeyWrapperTests.RsaAlgorithms_PassExpectedSignFlags` fige ce contrat : la signature renvoyée par la clé de l'agent ressort de `Sign()` inchangée.

**Fichiers** : `Agents/SshAgentHostAlgorithm.cs`, `Pageant/PageantAgentKey.cs`

---

<a id="sftp-checkbox-fires-during-xaml-parse"></a>
## SFTP - la CheckBox se déclenche pendant l'analyse du XAML

**Symptôme** : `NullReferenceException` au démarrage lors du chargement d'`EmbeddedSftpView`, provenant d'un gestionnaire d'événement `CheckBox.Checked`.

**Cause racine** : une `CheckBox` XAML avec `IsChecked="True"` déclenche l'événement `Checked` pendant `InitializeComponent()`, avant l'initialisation des champs de classe et des autres contrôles.

**Solution** : protéger les gestionnaires d'événement par des tests de nullité sur les champs qui ne sont peut-être pas encore initialisés :
```csharp
private void OnShowHiddenChecked(object sender, RoutedEventArgs e)
{
    if (_sftpClient == null) return; // Not yet initialized
    RefreshDirectory();
}
```

**Fichiers** : `EmbeddedSftpView.xaml.cs`

---

<a id="sftp-context-menu-intercepted-by-mainwindow"></a>
## SFTP - menu contextuel intercepté par MainWindow

**Symptôme** : le clic droit sur un onglet de session SFTP ouvre le menu contextuel générique de session (déconnexion/fermeture) au lieu du menu contextuel propre au SFTP, ou provoque un comportement inattendu.

**Cause racine** : `MainWindow.OnSessionTabRightClick()` intercepte le clic droit sur tous les onglets de session et construit un menu contextuel générique. Les onglets SFTP possèdent leur propre menu contextuel (avec les opérations sur fichiers), mais le gestionnaire de MainWindow se déclenche en premier et le supplante.

**Solution** : dans `OnSessionTabRightClick()`, tester le type de session et sauter la création du menu contextuel pour les onglets SFTP :
```csharp
if (sessionTab.ConnectionType == ConnectionType.Sftp)
    return; // SFTP view handles its own context menu
```

**Fichiers** : `MainWindow.xaml.cs` - `OnSessionTabRightClick()`

---

<a id="citrix-storebrowseexe-not-found"></a>
## Citrix - storebrowse.exe introuvable

**Symptôme** : la connexion Citrix échoue immédiatement avec une erreur indiquant que `storebrowse.exe` est introuvable.

**Cause racine** : Citrix Workspace App n'est pas installé, ou l'est dans un emplacement non standard. Heimdall cherche `storebrowse.exe` dans `%ProgramFiles(x86)%\Citrix\ICA Client\AuthManager` et `%ProgramFiles(x86)%\Citrix\ICA Client` (et les mêmes dossiers sous `%ProgramFiles%`), puis `SelfService.exe`, puis parcourt le `PATH`.

**Solution** :
1. Vérifier que Citrix Workspace App est installé (téléchargement chez Citrix)
2. Si `storebrowse.exe` est installé ailleurs, ajouter son dossier au `PATH` ; aucun réglage ne remplace son emplacement. Le réglage `Chemin de SelfService.exe (optionnel)` sous `Paramètres > Avancé > Outils et intégrations` ne sert qu'au lancement depuis le cache Citrix local
3. Vérifier que la version de Citrix Workspace App est à jour - les versions anciennes peuvent ne pas fournir la CLI `storebrowse.exe`

**Fichiers** : `Services/Handlers/CitrixHandler.cs`

---

<a id="theme-switching-stale-colors-after-swap"></a>
## Changement de thème - couleurs obsolètes après la bascule

**Symptôme** : après un changement de thème à l'exécution, certains contrôles apparaissent avec des couleurs incorrectes, des bordures manquantes ou des fonds non stylés.

**Cause racine** : l'ordre de fusion des `ResourceDictionary` WPF compte. ThemeForge injecte le dictionnaire de palette actif à l'exécution, puis le dictionnaire pont de Heimdall mappe les clés de pinceaux applicatives sur les emplacements de couleurs ThemeForge. Une ressource `SolidColorBrush` partagée ne met pas à jour en direct un `DynamicResource` affecté à sa `Color` ; il faut la recréer après la bascule de palette. Les convertisseurs qui résolvent des pinceaux via `TryFindResource` au moment de la conversion figent également le résultat et ne sont pas réexécutés lors d'un changement de thème, sauf si leurs entrées de binding changent.

**Solution** :
1. Laisser la palette ThemeForge être injectée par `ThemeForge.Theme.ThemeService` ; ne pas fusionner statiquement une palette ThemeForge dans `App.xaml`
2. Garder `HeimdallThemeBridge.xaml` fusionné après la palette active, et laisser `HeimdallThemeService.RefreshHeimdallBridge` le refusionner après chaque changement de thème ou de teinte d'accent
3. Vérifier que tous les styles dépendants du thème dans `CommonControls.xaml` et `DialogCommonStyles.xaml` utilisent `DynamicResource` pour les propriétés de pinceau
4. `BasedOn` doit toujours utiliser `StaticResource` (limitation WPF), mais le style référencé doit lui-même utiliser `DynamicResource` pour ses propriétés de pinceau
5. Pour les convertisseurs qui résolvent des pinceaux via `TryFindResource`, les brancher au travers d'un `MultiBinding` qui ajoute `DataContext.ThemeRevision` (ElementName=`MainWindowRoot`) comme valeur de déclenchement finale, afin que WPF réexécute le convertisseur après chaque bascule
6. Pour l'interface construite en code-behind, utiliser `element.SetResourceReference(DP, "BrushKey")` plutôt que d'affecter un `Brush` concret obtenu par `FindResource`

**Fichiers** : `Services/HeimdallThemeService.cs`, `Themes/HeimdallThemeBridge.xaml`, `Themes/CommonControls.xaml`, `Themes/DialogCommonStyles.xaml`, `Themes/IconGeometries.xaml`, `Theming/WindowThemeHelper.cs`, paquet NuGet `ThemeForge.Theme`. L'ancien `Services/ThemeService.cs` et les palettes historiques `*Theme.xaml` ont été supprimés.

---

<a id="multi-exec-broadcast-sends-to-wrong-terminals"></a>
## Multi-Exec - la diffusion atteint les mauvais terminaux

**Symptôme** : les frappes diffusées apparaissent dans des terminaux qui ne devraient pas les recevoir, ou n'apparaissent pas dans des terminaux pourtant abonnés.

**Cause racine** : la liste d'abonnement à la diffusion est indexée par identifiant de session. Si un onglet de session est fermé puis un nouveau ouvert, l'ancien identifiant peut subsister dans la liste de diffusion, ou la nouvelle session peut ne pas y être enregistrée.

**Solution** :
1. Vérifier l'état du bouton de diffusion de chaque terminal dans la barre d'outils de session (l'icône de diffusion doit être mise en évidence lorsqu'elle est active)
2. À la fermeture d'une session, `EmbeddedSessionManager` doit retirer la session de la liste des abonnés à la diffusion
3. À l'ouverture d'une session, l'adhésion à la diffusion est désactivée par défaut - l'utilisateur doit l'activer explicitement
4. Vérifier que `PostWebMessageAsString` cible la bonne instance de `WebView2` par identifiant de session, et non par index d'onglet

**Fichiers** : `EmbeddedSessionManager.cs`, `EmbeddedSshView.xaml.cs`

---

<a id="quick-connect-ad-hoc-ssh-fails"></a>
## Connexion rapide - échec d'une session SSH ad hoc

**Symptôme** : la connexion rapide (Ctrl+K) ouvre la superposition et analyse correctement la chaîne de connexion, mais la connexion SSH échoue avec des erreurs d'authentification ou "no suitable method found".

**Cause racine** : les connexions ad hoc par connexion rapide créent un `ServerProfileDto` transitoire sans identifiants enregistrés ni fichier de clé. Si le serveur n'accepte ni une clé d'agent ni un mot de passe saisi à la demande, la connexion n'a aucune méthode d'authentification viable.

**Solution** :
1. Vérifier que Pageant ou l'agent OpenSSH de Windows tourne avec les clés appropriées chargées
2. Saisir la destination sous la forme `user@host` ou `user@host:port`. La connexion rapide ne prend pas de mot de passe, et un nom d'utilisateur contenant `:` est refusé
3. Pour l'authentification par mot de passe, saisir le mot de passe quand Heimdall le demande : à la requête du serveur, ou lors de la nouvelle tentative via Plink
4. Pour un serveur qui exige un fichier de clé précis, enregistrer un profil de session et y renseigner la clé

**Fichiers** : `Services/Handlers/SshHandler.cs`, `ViewModels/CommandPalette/CommandPaletteViewModel.Search.cs`

---

<a id="rdp-resize-still-reconnecting-deltadebounce-tuning"></a>
<a id="rdp-embedded-resize-flicker"></a>
## Redimensionnement RDP - reconnexions persistantes (réglage delta/anti-rebond)

**Symptôme** : redimensionner la fenêtre de l'application provoque une brève déconnexion/reconnexion de la session RDP embarquée, avec un scintillement visible ou un écran noir momentané.

**Cause racine** : quand la résolution dynamique est active, Heimdall envoie la nouvelle taille à la session une fois que la fenêtre a cessé de changer pendant 1 seconde, et seulement si la largeur ou la hauteur a varié d'au moins 50 px. Quand le serveur ne peut pas appliquer le changement à chaud, la session se reconnecte.

**Solution** :
1. Il n'y a rien à régler : l'attente de 1 seconde et le seuil de 50 px sont fixes
2. Une session qui utilise les valeurs RDP globales (le cas par défaut d'un profil) suit `Résolution dynamique` dans les paramètres RDP. Pour une seule session, décocher d'abord `Utiliser les valeurs par défaut globales` dans sa boîte de dialogue, puis `Autoriser la résolution dynamique`
3. Juste après une connexion, les redimensionnements sont retenus pendant `RdpResizeEnableDelayMs` (10000 ms par défaut), le temps que la session se stabilise

**Fichiers** : `EmbeddedRdpView.xaml.cs` - `OnResizeTimerTick()`, `UpdateResolution()`

---

<a id="vnc-novnc-unavailable"></a>
## 27. VNC - bibliothèque noVNC indisponible

**Symptôme** : l'onglet VNC affiche l'erreur "noVNC Library Unavailable" au lieu du bureau distant.

**Cause racine** : la bibliothèque JavaScript noVNC est livrée avec Heimdall (`Assets/vnc/`, importée par `Assets/vnc.html`), aucun accès à Internet n'est donc nécessaire. L'erreur signifie que ces fichiers n'ont pas pu être chargés, par exemple après une copie incomplète ou un fichier retiré par un autre programme.

**Solution** :
1. Vérifier que `Assets\vnc\core\rfb.js` existe dans le dossier d'installation de Heimdall
2. Si des fichiers manquent, réinstaller Heimdall ou extraire de nouveau le zip
3. Le panneau d'erreur affiche la raison remontée par l'import

**Fichiers** : `Assets/vnc.html`, `Views/EmbeddedVncView.xaml.cs`

---

<a id="vnc-websocket-port-conflict"></a>
## 28. VNC - conflit de port du proxy WebSocket

**Symptôme** : la connexion VNC échoue avec une erreur de liaison de port.

**Cause racine** : `WebSocketVncProxy` se lie à un port local aléatoire. Dans de rares cas, ce port peut déjà être utilisé.

**Solution** : relancer la connexion - un nouveau port aléatoire sera choisi. Si le problème persiste, chercher des processus qui monopolisent les ports éphémères.

**Fichiers** : `Services/WebSocketVncProxy.cs`

---

<a id="x11-no-display"></a>
## 29. Redirection X11 - aucun affichage

**Symptôme** : les applications redirigées par X11 échouent avec "Cannot open display" ou une erreur similaire.

**Cause racine** : aucun serveur X11 (VcXsrv, Xming, X410) n'est installé ou en cours d'exécution sur l'hôte Windows.

**Solution** :
1. Installer VcXsrv depuis `https://sourceforge.net/projects/vcxsrv/` ou Xming
2. Heimdall détecte et démarre automatiquement le serveur X lorsque la redirection X11 est activée
3. Si le démarrage automatique échoue, définir manuellement le chemin du serveur X dans `Paramètres > SSH & SFTP > SFTP et X11 > Chemin du serveur X11`
4. Vérifier que la variable d'environnement `DISPLAY` est définie (Heimdall positionne `localhost:0.0` automatiquement)
5. Quand aucun serveur X n'est disponible au moment de la connexion, le texte d'état de la session le dit et la session est lancée sans redirection ; corriger le serveur, puis se reconnecter

**Fichiers** : `Services/X11ServerManager.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="telnet-connection-hangs"></a>
## 30. Telnet - la connexion se fige

**Symptôme** : la connexion Telnet semble aboutir mais aucune invite n'apparaît.

**Cause racine** : certains serveurs Telnet exigent des réponses de négociation IAC spécifiques. L'implémentation Telnet de Heimdall gère la négociation DO/WILL/DONT/WONT de base, mais ne satisfait pas nécessairement toutes les exigences serveur.

**Solution** :
1. Vérifier que le port cible est correct (par défaut : 23)
2. Tester avec un client Telnet standard pour confirmer que le serveur fonctionne
3. Quand un serveur demande le type de terminal, Heimdall répond `xterm-256color` ; aucun réglage ne permet d'annoncer un autre type

**Fichiers** : `Terminal/TelnetSession.cs`

---

<a id="ftp-passive-mode"></a>
## 31. FTP - échecs en mode passif

**Symptôme** : le listage des répertoires FTP fonctionne mais les transferts de fichiers échouent ou expirent.

**Cause racine** : FTP utilise des connexions de données séparées. Le mode passif (par défaut) impose au serveur d'ouvrir un port auquel le client se connecte. Les pare-feu peuvent bloquer ces ports.

**Solution** :
1. Vérifier que la plage de ports passifs du serveur FTP est accessible
2. Heimdall utilise `AutoPassive` de FluentFTP lorsque le mode passif est activé
3. Désactiver le mode passif dans le profil FTP lorsque le serveur exige le mode actif ; Heimdall utilise alors `AutoActive` de FluentFTP

**Fichiers** : `Sftp/FtpBrowser.cs`

---

<a id="tab-detach-webview2"></a>
## 32. Détachement d'onglet - session WebView2 perdue

**Symptôme** : après avoir détaché un onglet SSH vers une fenêtre flottante puis l'avoir réancré, le terminal peut perdre son état WebView2.

**Cause racine** : les contrôles WebView2 peuvent se comporter de façon imprévisible lorsqu'ils changent de parent entre arbres visuels WPF. Le contrôle conserve son état interne mais le contexte de rendu peut nécessiter une réinitialisation.

**Solution** :
1. Si le terminal apparaît vide après réancrage, la session est toujours vivante - essayez de cliquer dans la zone du terminal
2. Pour les sessions RDP, le détachement est irréversible (les contrôles ActiveX ne peuvent pas changer de parent en toute sécurité)
3. Les sessions fractionnées ne peuvent pas être détachées (par conception). Un onglet fractionné que l'on fait glisser hors de la barre d'onglets y reste, et la barre d'état indique d'annuler d'abord la division

**Fichiers** : `Views/FloatingSessionWindow.xaml.cs`, `MainWindow.xaml.cs`

---

<a id="tftp-port-access-denied"></a>
## 33. Serveur éphémère - accès refusé sur le port 69

Avant de diagnostiquer la connectivité, vérifiez que TFTP est activé dans Paramètres > Sécurité > Partage de fichiers, et que la modification a été enregistrée : cocher la case ne fait rien tant qu'Enregistrer n'a pas été pressé et sa confirmation acceptée. TFTP est optionnel depuis la phase 3.7 et le partage fonctionne en HTTP uniquement par défaut.

**Symptôme** : le serveur TFTP ne démarre pas, avec un "access denied" sur le port 69.

**Cause racine** : les ports inférieurs à 1024 exigent des privilèges élevés sous Windows.

**Solution** :
1. Exécuter Heimdall en tant qu'administrateur si TFTP est nécessaire
2. Le serveur HTTP (port 8080) démarre sans élévation, mais n'écoute alors que sur localhost : Windows n'accorde l'écoute sur toutes les interfaces qu'à un processus élevé, ou à un utilisateur titulaire d'une ACL d'URL (`netsh http add urlacl url=http://+:8080/ user=<utilisateur>`, à exécuter une fois en administrateur). Heimdall dit alors que seul ce PC peut atteindre le partage et affiche la commande pour le port utilisé ; le journal du partage indique "localhost-only fallback"
3. Sans élévation, TFTP n'est pas disponible (restriction de sécurité Windows)

**Fichiers** : `Services/EphemeralFileServer.cs`

---

<a id="sftp-sudo-fallback-auth-failure"></a>
## 36. SFTP - permission refusée sur le repli sudo (échec d'authentification)

**Symptôme** : les opérations SFTP sur des fichiers appartenant à root affichent "Permission denied" alors que le repli sudo devrait s'activer. Le journal indique `SshAuthenticationException` avec son HResult (le journal garde le type de l'exception et ses codes, pas le texte "Permission denied (publickey,password)" du serveur).

**Cause racine** : les méthodes utilitaires sudo (`DownloadViaSudoAsync`, `UploadViaSudoAsync`) créaient un `new SshClient(connInfo)` brut, sans intégration Pageant/agent SSH ni vérification TOFU de la clé d'hôte. La connexion SSH elle-même échouait avant que la commande sudo puisse s'exécuter.

**Solution** :
1. Créer une fabrique partagée `CreateSudoSshClientAsync()` qui s'appuie sur `SshConnectionFactory.Create()` (même authentification que la session principale : Pageant, clés, mot de passe)
2. Attacher la vérification de clé d'hôte via `SshConnectionFactory.AttachHostKeyVerification()` en utilisant le `_hostKeyStore` stocké
3. Conserver le champ `_hostKeyStore` dans `EmbeddedSftpView` (il n'était transmis qu'à `RemoteFileEditor`)

**Leçon clé** : toute connexion SSH secondaire (pour sudo, la supervision de santé, etc.) DOIT utiliser la même fabrique et la même chaîne d'authentification que la connexion principale. Les instances brutes de `SshClient` court-circuitent Pageant, les invites keyboard-interactive et la vérification TOFU.

**Fichiers** : `Views/EmbeddedSftpView.xaml.cs`, `Ssh/SshConnectionFactory.cs`

---

<a id="sftp-sudo-ls-parser-empty"></a>
## 37. SFTP - le parseur de sudo ls affiche un répertoire vide

**Symptôme** : activer "Browse as root" (mode sudo) affiche un listage de répertoire vide ou quasi vide. Seuls les liens symboliques (comme `/bin -> usr/bin`) apparaissent.

**Cause racine** : `ls -la --time-style=long-iso` produit **8 colonnes** par ligne :
```
drwxr-xr-x 2 root root 4096 2026-03-18 14:30 dirname
```
Le parseur utilisait `Split(null, 9)` et testait `parts.Length < 9`, ce qui écartait TOUTES les entrées à nom de fichier simple (elles ne produisent que 8 jetons). Les liens symboliques comme `bin -> usr/bin` produisaient assez de jetons pour passer.

**Solution** : passage à `Split(null, 8)` pour que le nom de fichier (qui peut contenir des espaces) reste intact dans `parts[7]`. Tester `parts.Length < 8`.

**Leçon clé** : toujours vérifier le nombre réel de colonnes de la sortie d'une commande avant d'écrire un parseur. Tester avec une vraie sortie serveur, pas avec des suppositions.

**Fichiers** : `Views/EmbeddedSftpView.xaml.cs` (méthode `ParseLsOutput`)

---

<a id="sftp-typed-permission-denied-only"></a>
## 38. SFTP - le repli sudo n'utilise que les erreurs typées de permission refusée

**Symptôme** : l'envoi ou le téléchargement d'un fichier appartenant à root affiche une erreur de transfert générique au lieu de déclencher le repli sudo. Le journal peut indiquer `SshException` (le journal garde le type de l'exception et ses codes, pas son texte "Failure").

**Cause racine** : Heimdall ne considère volontairement plus les chaînes génériques `Failure` comme un refus de permission. Cette heuristique pouvait déclencher des opérations sudo privilégiées sur des échecs sans rapport avec les permissions, comme des erreurs de canal, des coupures réseau ou des refus de stratégie côté serveur.

**Solution** : `EmbeddedSftpViewModel.IsPermissionDenied()` n'accepte que des signaux typés de permission refusée DISTANTS : `SftpPermissionDeniedException`, et le refus de permission propre à la suppression récursive. L'`UnauthorizedAccessException` locale n'en fait plus partie : c'est le système de fichiers local qui refuse (un dossier en lecture seule, une ACL), et escalader dessus lançait un transfert distant privilégié qui échouait sur le même chemin local avec un message accusant le serveur. Si un serveur renvoie un échec générique ambigu pour un vrai problème de permission, réessayez manuellement avec "Browse as root" ou consultez les journaux serveur ; ne réintroduisez pas de correspondance par sous-chaîne.

**Leçon clé** : les faux négatifs sont plus sûrs que les faux positifs privilégiés. L'escalade sudo doit reposer sur des erreurs typées, pas sur le texte des messages.

**Fichiers** : `Views/EmbeddedSftpView.xaml.cs` (méthode `IsPermissionDenied`)

---

<a id="webview2-sxs-error"></a>
## 39. WebView2 - erreur de configuration side-by-side (0x800736B1)

**Symptôme** : le terminal SSH embarqué affiche "WebView2 initialization failed: The application has failed to start because its side-by-side configuration is incorrect (0x800736B1)".

**Cause racine** : le WebView2 Fixed Version Runtime embarqué n'était qu'un sous-ensemble incomplet de fichiers (DLL sélectionnées à la main). Le manifeste de `msedgewebview2.exe` référence des versions précises du runtime VC++ et des assemblies SxS qui doivent être présentes dans le même répertoire.

**Solution** : copier le répertoire de runtime COMPLET depuis `C:\Program Files (x86)\Microsoft\EdgeWebView\Application\{version}\` au lieu de sélectionner des fichiers à la main. N'élaguer que le superflu Edge non essentiel (Copilot, identité, extensions), mais conserver les manifestes, EBWebView et toutes les DLL.

**Leçon clé** : le WebView2 Fixed Version Runtime n'est pas une simple collection de DLL. Il exige des manifestes SxS et une arborescence de répertoires précise. Copiez toujours le runtime complet et élaguez avec prudence.

**Fichiers** : `Services/WebView2Helper.cs`, `Build.ps1`, `runtimes/webview2/`

---

<a id="http-traversal-sibling-prefix"></a>
## 40. Traversée HTTP - contournement par préfixe frère

**Symptôme** : un audit de sécurité a révélé que le test `StartsWith` d'EphemeralFileServer pouvait être contourné avec des noms de répertoires frères. Par exemple, servir `/data` autorisait aussi l'accès à `/data-other/secret.txt`.

**Cause racine** : `fullPath.StartsWith(_servingDirectory)` correspond à tout chemin commençant par le même préfixe, y compris des répertoires frères aux noms proches.

**Solution** : ajouter un `Path.DirectorySeparatorChar` final à la base de comparaison, et prévoir un test de correspondance exacte avec la racine :
```csharp
var safeBase = _servingDirectory.EndsWith(Path.DirectorySeparatorChar)
    ? _servingDirectory
    : _servingDirectory + Path.DirectorySeparatorChar;
if (!fullPath.StartsWith(safeBase) && !string.Equals(fullPath, _servingDirectory))
```

Appliqué aux gestionnaires HTTP et TFTP.

**Fichiers** : `Services/EphemeralFileServer.cs`

<a id="tool-tunnel-scan-few-hosts"></a>
## 41. Scan par tunnel des outils - peu ou pas d'hôtes trouvés

**Symptôme** : la cartographie réseau (ou le scanner de ports, le banner grabber, le testeur de pare-feu, le scanner d'identifiants par défaut) via une passerelle SSH "Route via" ne trouve que l'hôte passerelle ou très peu d'hôtes, alors qu'un scan direct depuis le même sous-réseau en renvoie des dizaines.

**Cause racine** (deux problèmes) :

1. **Aucun délai d'expiration par sonde sur `/dev/tcp`** : la primitive bash `echo >/dev/tcp/HOST/PORT` bloque pendant tout le délai de retransmission TCP du noyau (20 à 127 secondes) sur les ports filtrés (paquets silencieusement rejetés par un pare-feu). Avec un `CommandTimeout` de 10 à 35 secondes sur le canal SSH, un seul port filtré suffisait à faire tuer la commande de scan entière avant d'atteindre les ports suivants.

2. **Aucune phase de découverte d'hôtes** (cartographie réseau uniquement) : le scan par tunnel passait directement au sondage de ports, sans balayage ping ni lecture de la table ARP. Seuls les hôtes ayant des ports ouverts dans la liste exacte scannée étaient renvoyés - les hôtes répondant à ICMP mais sans port ouvert correspondant restaient invisibles.

Par ailleurs, `/dev/tcp` est une fonctionnalité propre à bash. Si le shell de connexion de la passerelle est `dash` ou `sh`, toutes les sondes échouent silencieusement.

**Solution** (appliquée) :

- **Délai d'expiration par sonde** : les 5 vues d'outils utilisent désormais `timeout 2 bash -c "echo >/dev/tcp/HOST/PORT"` au lieu du `(echo >/dev/tcp/HOST/PORT)` nu. La commande `timeout` envoie SIGTERM au bout de 2 secondes (nettoyage propre du processus), et le `bash -c` explicite garantit la prise en charge de `/dev/tcp`.

- **Scan par tunnel en 3 phases de la cartographie réseau** : (1) balayage ping par lots via des tâches d'arrière-plan parallèles + lecture de la table ARP, (2) résolution DNS inverse par lots en une seule commande SSH, (3) sondes `/dev/tcp` parallèles par hôte, bornées par `sleep 5; kill $(jobs -p); wait`.

**Fichiers** : `Views/Tools/NetworkCartographyView.xaml.cs`, `Views/Tools/PortScannerView.xaml.cs`, `Views/Tools/BannerGrabberView.xaml.cs`, `Views/Tools/FirewallTesterView.xaml.cs`, `Views/Tools/DefaultCredentialView.xaml.cs`

---

<a id="ssh-testenv-gateway-dropdown-empty"></a>
## 42. SSH - liste des passerelles TestEnv vide après import

**Symptôme** : après l'import des sessions `Heimdall-TestEnv`, l'édition d'une session SSH/SFTP/RDP tunnelée affiche une liste déroulante de passerelles vide, alors même que le profil importé possède un `SshGatewayId`.

**Cause racine** : `servers.testenv.json` contient des profils de serveur, pas des entrées `SshGatewayDto`. Heimdall stocke les passerelles SSH dans le `config\settings.json` de la build d'exécution, sous `AppSettings.SshGateways`, tandis que les profils de serveur dans `servers.json` ne contiennent que des références aux identifiants de ces passerelles. Si la configuration de build active n'a pas de passerelle correspondante dans `settings.json`, la boîte de dialogue d'édition n'a rien à lister et la résolution de la chaîne de passerelles ne peut pas lier l'identifiant référencé.

Ce point passe facilement inaperçu car la sortie de build contient elle aussi un dossier `config`, mais un lancement en Debug n'y lit pas les paramètres : l'application lit `settings.json` dans sa racine de données, `%LOCALAPPDATA%\Heimdall\` par défaut, ou le dossier `--data-dir` quand Heimdall est démarré avec cette option.

**Solution** : injecter la passerelle TestEnv dans le fichier de paramètres d'exécution exact utilisé par l'exécutable, puis redémarrer Heimdall :

```powershell
& 'G:\_Projects\Tests\Heimdall-TestEnv\scripts\Inject-Gateway.ps1' `
  -SettingsPath 'G:\_dev\SnapConnect\Heimdall\src\Heimdall.App\bin\Debug\net10.0-windows\config\settings.json'
```

Autre possibilité : créer la passerelle manuellement dans Settings > SSH & SFTP > SSH gateways et enregistrer les paramètres. Les modifications externes de `settings.json` ne sont pas rechargées à chaud ; redémarrez l'application après avoir exécuté le script.

**Fichiers** : `G:\_Projects\Tests\Heimdall-TestEnv\scripts\Inject-Gateway.ps1`, le `config\settings.json` d'exécution

---

<a id="rdp-extendedsettings-dynamic-access"></a>
## 43. RDP - `IMsRdpExtendedSettings` inaccessible par un accès de propriété `dynamic`

**Symptôme** : le code accédant à `ax.ExtendedSettings`, où `ax` est l'OCX encapsulé par AxHost, lève une erreur de binder à l'exécution du type :

```text
RuntimeBinderException: 'System.__ComObject' does not contain a definition for 'ExtendedSettings'
```

Cela peut survenir même sur des machines Windows 10/11 où `MsTscAx.MsTscAx.10` est enregistré.

**Cause racine** : la surface IDispatch du `System.__ComObject` de l'encapsuleur AxHost n'expose pas la propriété `ExtendedSettings`, alors même que l'OCX RDP sous-jacent prend en charge `IMsRdpClient10` / `IMsRdpExtendedSettings` par QueryInterface sur la vtable.

**Solution** :

1. Déclarer une interface d'interopérabilité typée :

```csharp
[ComImport]
[Guid("302D8188-0052-4807-806A-362B628F9AC5")]
internal interface IMsRdpExtendedSettings
{
    void put_Property(string name, object value);
}
```

2. Récupérer l'objet OCX réel via `AxHost.GetOcx()`.
3. Faire un QI direct par transtypage COM du CLR :

```csharp
var extendedSettings = ocx as IMsRdpExtendedSettings;
```

4. Conserver un repli explicite par `Marshal.QueryInterface` avec le même IID, pour le diagnostic dans les environnements COM inhabituels.

N'utilisez **pas** `IServiceProvider.QueryService` dans ce cas. Sur `MsTscAx.MsTscAx.10`, il renvoie `E_NOINTERFACE` pour les interfaces COM soeurs et constitue le mauvais motif d'acquisition.

**Leçon clé** : pour les interfaces COM soeurs de MsTscAx, faites confiance au QueryInterface direct sur l'OCX, pas à la surface IDispatch dynamique exposée par l'encapsuleur AxHost.

**Fichiers** : `Heimdall.Rdp/ActiveX/ComInterfaces.cs`, `Heimdall.Rdp/ActiveX/RdpActiveXHost.cs`

---

<a id="ssh-host-key-unavailable-plink"></a>
## 44. SSH - clé d'hôte indisponible sur le repli Plink

**Symptôme** : une session SSH ou tunnelée sur le repli Plink (transfert d'agent activé avec Pageant en cours d'exécution) échoue avant le lancement de plink, avec un message localisé de clé d'hôte indisponible.

**Cause racine** : Heimdall n'a pas pu résoudre une empreinte de clé d'hôte via son propre modèle de confiance. Cela arrive lorsqu'aucune empreinte n'est stockée et que l'`IPlinkHostKeyProbe` ne parvient pas à analyser la clé présentée, expire, ou n'est pas disponible. Heimdall refuse délibérément de se rabattre sur le cache de registre de PuTTY/Plink, car cela contournerait le magasin TOFU de l'application.

**Solution** :

1. Démarrer un chemin de connexion SSH/SFTP interactif normal, capable de mener à bien l'invite de clé d'hôte de Heimdall, ou importer la clé via `Settings > SSH & SFTP > Trusted host keys`.
2. Vérifier que le chemin plink configuré est valide et que `PlinkHostKeyProbe` peut l'exécuter.
3. Pour les tests, injecter `IPlinkHostKeyProbe` ; ne lancez pas `plink.exe` depuis des tests unitaires.

**Leçon clé** : `SshFailureCode.HostKeyUnavailable` signifie qu'aucune comparaison digne de confiance n'a pu être faite. Ce n'est pas une discordance ; ne le remappez pas sur `HostKeyMismatch`.

**Fichiers** : `Services/PlinkHostKeyDecider.cs`, `Services/IPlinkHostKeyProbe.cs`, `Services/TunnelService.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="ssh-sftp-host-key-mismatch-mid-session"></a>
## 45. SSH/SFTP - clé d'hôte discordante en cours de session

**Symptôme** : une session SSH/SFTP existante se déconnecte et l'interface affiche un avertissement de sécurité au lieu d'une invite de reconnexion générique. La reconnexion automatique SSH ne démarre pas.

**Cause racine** : une connexion secondaire ou une boucle de lecture a observé une `HostKeyRejectedException` alors que la session était déjà établie. Heimdall achemine ce cas par des événements de sécurité typés afin qu'un MITM éventuel ne soit pas masqué derrière un simple "Disconnected".

**Solution** :

1. Traiter l'avertissement comme un événement de sécurité. Comparer l'empreinte présentée avec une source de confiance hors bande.
2. Si l'hôte a légitimement changé de clé, mettre à jour la clé d'hôte de confiance via l'interface de confiance explicite.
3. Ne pas reconnecter automatiquement ni accepter silencieusement depuis ce chemin.

**Leçon clé** : `SshSessionSecurityEvent` et `HostKeyRotatedDuringUpload` sont des signaux additifs. Les événements `Disconnected` existants sont toujours émis pour compatibilité, mais l'interface de sécurité doit préserver l'événement typé.

**Fichiers** : `SshSessionFailureDispatcher.cs`, `SshSessionSecurityEvent.cs`, `SftpBrowser.cs`, `SshShellSession.cs`, `RemoteFileEditor.cs`, `Views/EmbeddedSftpView.xaml.cs`, `Views/EmbeddedSshView.xaml.cs`

---

<a id="ftp-cleartext-credential-warning"></a>
## 46. FTP - avertissement d'identifiants en clair

**Symptôme** : la connexion FTP aboutit mais la zone d'état avertit que le canal est en clair.

**Cause racine** : le profil utilise FTP avec `FtpUseSsl=false` et un nom d'utilisateur non vide. Dans ce mode, FTP transmet les identifiants sans chiffrement.

**Solution** :

1. Préférer SFTP lorsque le serveur prend en charge SSH.
2. Si FTP est imposé, activer FTPS (`FtpUseSsl=true`) et vérifier le chemin du certificat serveur.
3. Réserver le FTP anonyme en clair aux points d'accès publics et non sensibles.

**Leçon clé** : il s'agit d'un `ConnectionResult.Warning` non bloquant, pas d'un échec de connexion. Il doit être acheminé vers le texte d'état plutôt que vers une fenêtre modale, afin que les flux FTP historiques restent possibles.

**Fichiers** : `Services/Handlers/FtpHandler.cs`, `Services/ProtocolSessionResults.cs`, `Services/ConnectionService.cs`, `Sftp/FtpBrowser.cs`

---

<a id="winrm-gateway-12152"></a>
## 47. Passerelle WinRM - réponse serveur invalide HTTP 12152

**Symptôme** : un profil WinRM routé via une passerelle SSH échoue avec l'erreur WinHTTP `12152` ("the server returned an invalid or unrecognized response"). Le journal Heimdall montre un tunnel établi proprement ; l'erreur apparaît dans le terminal PowerShell.

**Cause racine** : environnementale, ce n'est pas un défaut de Heimdall. Un tunnel `plink` construit à la main reproduit l'échec en dehors de Heimdall - la redirection TCP s'ouvre (`TcpTestSucceeded: True`) mais l'échange HTTP/WinRM est fermé par le service cible ou par un équipement de couche applicative sur le chemin `bastion -> cible`. Un profil RDP passant par le même bastion fonctionne, ce qui confirme la solidité de la machinerie de tunnel.

**Solution** : aucun correctif de code dans Heimdall. Diagnostiquer le chemin environnemental (stratégie de redirection du bastion, écouteur WinRM cible, IPS/proxy intermédiaire). Procédure d'isolation complète et grille de lecture de la console `plink` : voir [winrm-gateway-12152-diagnostic.md](winrm-gateway-12152-diagnostic.md).

**Fichiers** : aucun (environnemental).

---

<a id="keepassxc-credential-provider"></a>
## 48. Fournisseur d'identifiants KeePassXC - pièges courants

**Symptôme** : le fournisseur d'identifiants externe ne renvoie rien, signale "not found", ou le bouton Test des paramètres échoue lors de l'utilisation de KeePassXC.

**Cause racine** : presque toujours une incohérence de configuration plutôt qu'un bug. Les suspects habituels :

- **`keepassxc-cli` n'est pas installé ou introuvable.** Il doit se trouver dans le `PATH`, ou être installé dans `C:\Program Files\KeePassXC\` (le paquet fournit `keepassxc-cli.exe`). Installez KeePassXC s'il est absent.
- **Le titre de l'entrée du coffre ne correspond pas.** La recherche utilise le champ "Vault entry name" du profil et se rabat sur le nom d'affichage du serveur. Le **titre** de l'entrée KeePassXC doit correspondre exactement à cette valeur. C'est la première cause de "not found".
- **Mauvais préréglage pour le type de base.** Choisissez le préréglage correspondant à la base : "KeePassXC (key file)" pour mot de passe + fichier de clé, "KeePassXC (key file only)" pour une base à fichier de clé seul (`--no-password`), ou "KeePassXC" pour une base à mot de passe maître uniquement.
- **Confusion sur le secret de déverrouillage.** Le champ Unlock secret correspond au **mot de passe maître** de la base, transmis à l'outil via stdin. Laissez-le vide pour les bases à fichier de clé seul (le préréglage utilise `--no-password` et ne lit jamais stdin).

**Solution** :

1. Vérifier que `keepassxc-cli --version` s'exécute (via le PATH ou le chemin d'installation complet).
2. Rendre le titre de l'entrée du coffre identique au "Vault entry name" du profil (ou à son nom d'affichage).
3. Sélectionner le préréglage correspondant à la base, et renseigner le chemin du fichier de clé lorsque le préréglage contient `{KeyFile}`.
4. Renseigner le secret de déverrouillage avec le mot de passe maître, ou le laisser vide pour les bases à fichier de clé seul.
5. Utiliser le bouton Test des paramètres pour confirmer la récupération avant de se connecter.

**Leçon clé** : KeePassXC lui-même n'a pas besoin d'être lancé ni déverrouillé - `keepassxc-cli` ouvre directement le fichier `.kdbx` avec le mot de passe maître et/ou le fichier de clé fournis par Heimdall.

**Fichiers** : `Security/CommandCredentialProvider.cs`, `Security/CredentialProviderFactory.cs`, `Services/CredentialProviderPresetService.cs`, `ViewModels/SettingsViewModel.cs`

---

<a id="rdp-slow-server-cutoff"></a>
## 49. RDP embarqué - session coupée peu après la connexion

**Symptôme** : un serveur dont la session Windows se charge plus lentement que d'habitude est coupé par Heimdall peu après qu'il a déjà annoncé "Connecté". La session est visiblement active d'abord, puis coupée d'elle-même.

**Cause racine** : non confirmée. Trois candidats subsistent : un redimensionnement forcé environ dix secondes après la connexion, une reconnexion automatique épuisée, ou un nettoyage prématuré des identifiants. Aucun journal d'une reproduction lente n'existe encore, et c'est pourquoi aucun d'eux n'a été écarté.

**Solution** : aucune pour l'instant. Ce qui trancherait est une capture propre couvrant toute la séquence, avec l'heure de coupure notée à la main : voir [repro/capture-rdp-slow-server-cutoff-log.md](repro/capture-rdp-slow-server-cutoff-log.md). La procédure est écrite pour quiconque peut reproduire la panne, et une seule capture qui la suit suffit à départager les trois candidats.

**Fichiers** : aucun tant que la cause n'est pas confirmée.

<a id="scheduled-task-connected-nothing"></a>
## 50. Tâche planifiée - exécutée mais rien de connecté

**Symptôme** : l'onglet Scheduled affiche une exécution récente pour une tâche, aucune session ne s'est ouverte, et le journal contient une ligne commençant par `Scheduled task '<nom>' (serverId=<id>) connected nothing:`.

**Cause racine** : la tâche n'a correspondu à aucun profil. La suite de la ligne dit lequel des trois cas s'est produit : aucun profil ne porte l'identifiant enregistré par la tâche (le profil a été supprimé ou recréé, et un profil du même nom n'est jamais présumé le remplacer) ; la tâche n'enregistre aucun identifiant et aucun profil ne porte son nom ; ou la tâche n'enregistre aucun identifiant et plusieurs profils portent son nom, si bien que celui qu'elle vise ne peut pas être établi. L'heure de dernière exécution est écrite avant que la tâche s'exécute, ce qui explique l'exécution affichée.

**Solution** : modifiez la tâche et pointez-la sur le profil voulu. Une tâche enregistrée depuis la version courante mémorise l'identifiant de ce profil et ne dépend plus de son nom.

**Fichiers** : `src/Heimdall.App/ViewModels/Scheduled/ScheduledTaskServerResolver.cs`, `src/Heimdall.App/ViewModels/Scheduled/ScheduledTasksViewModel.cs`

---

<a id="ssh-keyboard-interactive-unsupported-prompt"></a>
## 51. SSH - le serveur pose une question interactive à laquelle ce client ne peut pas répondre

**Symptôme** : une connexion par mot de passe échoue avec un message disant que le serveur a posé une question interactive à laquelle ce client ne peut pas répondre, en nommant la question (par exemple `Verification code:`).

**Cause racine** : le serveur authentifie par keyboard-interactive et demande un second facteur, sur une connexion qui ne peut pas vous le demander : l'explorateur de fichiers, les passerelles et le test de parcours n'ont pas de boîte de dialogue pour cela (le terminal SSH intégré en a une, et vous pose la question). Sur ces chemins, Heimdall répond avec le mot de passe stocké à un tour qui ne pose qu'une seule question, sauf si cette question nomme un code à usage unique (one-time, OTP, code de vérification, token, passcode, et leurs formes française, allemande et espagnole), et dans un tour qui en pose plusieurs il ne répond qu'aux demandes qui se lisent comme une demande de mot de passe. Dès que le serveur a accepté la méthode `password` comme premier facteur, le mot de passe n'est plus proposé. Tout le reste est laissé vide et enregistré ; le refus qui suit une demande sans réponse est signalé comme cette question sans réponse (`SshFailureCode.KeyboardInteractiveUnsupportedPrompt`) plutôt que comme un mot de passe rejeté. Avant l'audit du 2026-09-30, un serveur dont la seule question était le second facteur recevait le mot de passe stocké en réponse, ce qui consommait une des tentatives du code ; avant cette classification, le même refus était imputé au mot de passe.

**Solution** :

1. Ouvrir la session dans le terminal SSH, qui vous pose la question dans une boîte de dialogue.
2. Pour l'explorateur de fichiers ou une passerelle, s'authentifier avec une clé que le serveur accepte sans défi.
3. Si le serveur vous appartient, exempter la source ou le compte du client du second facteur, ou activer l'authentification par clé publique.

**Leçon clé** : un refus de mot de passe signalé après un tour keyboard-interactive doit se lire avec ce que le tour a demandé ; le classifieur le fait à partir de `SshConnectionParams.KeyboardInteractive`.

**Fichiers** : `Heimdall.Ssh/SshConnectionFactory.cs` (`AnswerKeyboardInteractivePrompts`), `Heimdall.Ssh/FailureClassifier.cs`, `Heimdall.Ssh/KeyboardInteractiveObservation.cs`

---

<a id="tunnel-plink-fallback-forwarding-unsupported"></a>
## 52. Tunnel - repli Plink refusé pour un proxy SOCKS ou une redirection distante

**Symptôme** : une session tunnelisée dont l'authentification à la passerelle a été refusée par le client SSH intégré échoue avec un message disant que le repli Plink ne peut pas fournir le proxy SOCKS ou la redirection de port distante dont le profil a besoin.

**Cause racine** : le repli Plink n'ouvre qu'une simple redirection locale (`-L`). Un profil avec `SocksProxyPort` ou `RemoteBindPort` obtenait cette redirection simple et un succès annoncé alors que la redirection nécessaire n'existait pas ; le repli refuse désormais un tel profil avant de lancer plink.

**Solution** :

1. Corriger l'authentification à la passerelle pour le client intégré (en général l'agent ou la clé que la passerelle attend), qui sert tous les modes de redirection.
2. Ou retirer le proxy SOCKS / la redirection distante du profil si la session n'en a pas besoin.

**Fichiers** : `Services/TunnelService.cs` (`EstablishPlinkTunnelAsync`), `Heimdall.Ssh/Plink/PlinkTunnelRunner.cs`

---

<a id="update-did-not-apply"></a>
## 53. Mise à jour - la bannière dit que la mise à jour ne s'est pas appliquée

**Symptôme** : après avoir accepté une mise à jour, Heimdall revient sur la version précédente et la bannière signale que la mise à jour ne s'est pas appliquée, a été annulée, ou n'a pas pu démarrer parce que Heimdall tournait encore.

**Cause racine** : le relanceur enregistre l'étape atteinte avant de s'arrêter, et le démarrage suivant la rapporte. Les trois causes les plus fréquentes, chacune avec sa formulation : l'invite d'élévation a été refusée (rapportée comme une annulation, pas un échec) ; Heimdall n'était pas sorti au bout de deux minutes, et le relanceur a refusé d'exécuter l'installateur sur un processus vivant ; ou l'installateur lui-même a signalé une erreur. Une copie que l'installateur n'a pas mise en place (zip portable, MSI) ne se voit plus proposer d'installateur et est renvoyée vers la page de publication.

**Solution** :

1. Lire la transcription du relanceur : `Heimdall_relaunch_<date>.log` dans le dossier de journaux indiqué dans le panneau À propos. Elle nomme l'étape et, pour une erreur de l'installateur, le code de sortie.
2. Si Heimdall tournait encore, fermer toutes les fenêtres (fenêtres de session détachées comprises) et réessayer ; une invite de fermeture de session restée ouverte est la raison habituelle.
3. Si la copie est un zip portable ou un déploiement MSI, télécharger la nouvelle archive ou le nouveau paquet depuis la page de publication.

**Fichiers** : `Heimdall.Core/Updates/UpdateRelaunchScript.cs`, `Heimdall.Core/Updates/UpdateOutcomeClassifier.cs`, `Services/UpdateRelaunchOutcomeText.cs`

---

<a id="ssh-plink-terminal-width"></a>
## 54. Terminal SSH (Plink) - les lignes longues reviennent à la ligne en colonne 80 ou écrasent l'invite

**Symptôme** : sur une session qui passe par le repli Plink (transfert d'agent activé sur le profil avec Pageant en cours d'exécution, ou nouvel essai après une connexion refusée), bash revient à la ligne en colonne 80 alors que le terminal est plus large, et une longue ligne de commande écrase son propre début.

**Cause racine** : plink sous Windows prend la taille du PTY distant uniquement dans sa configuration (`TermWidth`/`TermHeight`), jamais dans une console, et n'envoie jamais de changement de taille de fenêtre. Heimdall transporte la taille initiale dans une session PuTTY enregistrée temporaire (`HKCU\Software\SimonTatham\PuTTY\Sessions\HeimdallPtySize-p<pid>-t<heure de démarrage>-<guid>`) passée avec `-load`. Le nom enregistre le processus qui l'a créée : au démarrage, Heimdall ne supprime que les sessions de taille dont le processus a disparu (même identifiant et même heure de démarrage), ainsi que celles laissées par les versions antérieures à l'audit du 2026-09-30, qui n'enregistrent aucun propriétaire. Avant ce changement, démarrer une autre copie de Heimdall (une copie portable à côté d'une copie installée, par exemple) supprimait une session que la première venait de créer, avant que son plink l'ait lue, et ce lancement s'ouvrait en 80x24. Quand le registre refuse cette session, le lancement retombe en 80x24 et un avertissement `[PlinkSizeSession] Could not create the Plink size session` est écrit dans le journal. Le lancement attend aussi la première taille rapportée par la page du terminal : `PlinkInitialSizeWaitMs` (3000 ms par défaut) est l'attente de base. Quand elle se termine sans rapport, le lancement prend la taille qu'affichait le terminal précédent du même volet, sinon celle que la fenêtre a montrée en dernier, sinon 80x24, et journalise `SSH opening the PTY at the default 80x24: <raison>`. Plink ne peut pas redimensionner après le lancement : tant que la surface du terminal démarre encore (WebView2 lent à démarrer, ce que le journal montre par un `EnsureCoreWebView2Async returned after <n> ms` élevé), l'attente continue, jusqu'à 30 secondes au total : la taille du terminal précédent est prise aussitôt, celle de la fenêtre seulement après 10 secondes au total (une vraie taille qui arrive un peu en retard l'emporte donc), et l'attente s'arrête aussitôt quand la page répond, quand la surface échoue ou quand l'onglet est fermé. Le journal dit alors `SSH waited <n> ms for the terminal page's first size because its surface was still starting`, mais seulement quand la page a bien rapporté sa taille ; après un échec, un onglet fermé ou les 30 secondes sans rapport, cette ligne n'est pas écrite. Un onglet dont la surface n'a jamais démarré (un onglet en arrière-plan) n'attend pas plus longtemps, et le chemin OpenSSH natif garde l'attente de base parce qu'il peut redimensionner après le lancement. La page ne rapporte plus non plus le 80x24 intégré à xterm quand elle n'a pas pu mesurer ses cellules : elle rapporte dès qu'elle le peut.

**Solution** :

1. Lire le journal. `at the reported <cols>x<rows>` suivi de `[PlinkSizeSession] Created Plink size session ... carrying <cols>x<rows>` signifie que la taille a été transmise. `at the default 80x24: the terminal page did not report its size within ... ms` signifie que la page n'a pas répondu dans l'attente, prolongée ou non ; `EnsureCoreWebView2Async returned after <n> ms` et `terminal reported its first size ... ms after the surface initialisation started` donnent les délais réels du démarrage de WebView2. Pour l'avertissement ci-dessus : s'il est présent, vérifier que l'utilisateur courant peut écrire sous `HKCU\Software\SimonTatham\PuTTY\Sessions` (une stratégie ou un produit de sécurité peut le bloquer).
2. Redimensionner avant de se connecter, pas après : la taille est prise une seule fois, au lancement. Redimensionner la fenêtre après le démarrage ne peut pas atteindre le PTY distant sur ce chemin, donc le terminal garde sa grille aux colonnes et lignes du lancement (zone vide à droite et en bas quand le volet est plus grand ; police réduite, puis défilement, quand il est plus petit) et une longue ligne de commande reste sur les lignes que le shell attend ; se reconnecter pour appliquer une nouvelle taille, qui est celle du volet à ce moment. Le badge "Largeur fixe : N col." de l'en-tête le signale. Une session qui retente par Plink après un échec du client intégré ne le déclenche plus d'elle-même : le panneau SFTP en attente est retiré d'abord, donc le terminal démarre à toute la largeur de l'onglet quand celui-ci est affiché pendant la connexion (un onglet qui se connecte en arrière-plan ou dans une fenêtre réduite peut encore démarrer à la largeur du volet partagé et afficher le badge : reconnectez-le une fois affiché ; voir l'entrée 68).
3. Ne pas utiliser `stty cols <n> rows <m>` dans une session qui passe par Plink : le terminal garde sa grille à la taille du lancement, donc une taille fixée à la main fait revenir à la ligne le shell distant à une largeur que l'écran ne montre pas, ce que ce comportement évite. Se reconnecter à la place pour obtenir une session à la taille actuelle du volet.

**Fichiers** : `Services/Handlers/PlinkSizeSession.cs`, `Services/PlinkSizeSessionJanitor.cs`, `Heimdall.Ssh/Plink/PlinkSizeSessionNaming.cs`, `Services/Handlers/SshHandler.cs` (`ConnectSshViaPlinkAsync`, `BuildPipeModeArguments`), `Heimdall.Terminal/PipeModeSession.cs`

---

<a id="winrm-session-ends-at-sign-in"></a>
## 55. WinRM - la session se termine dès son ouverture

**Symptôme** : un onglet WinRM affiche une erreur PowerShell (accès refusé, erreur Kerberos ou TrustedHosts, WinHTTP `12152`, hôte injoignable), puis `Le processus s'est terminé avec le code 1`, et propose de se reconnecter. Après un `exit` tapé dans une session qui fonctionne, ou quand sa connexion tombe, l'onglet se termine de la même façon avec le code 0.

**Cause racine** : voulu depuis l'audit du 2026-09-30. Les deux lancements WinRM exécutent PowerShell avec `-NoExit`. Quand `Enter-PSSession` échouait, ou que la session distante se terminait, PowerShell retombait sur une invite de la machine locale, dans un onglet qui porte le nom de l'hôte distant, où la diffusion, la Command Library et les macros exécutaient alors leurs commandes en local. Une fonction globale `prompt` définie avant `Enter-PSSession` met désormais fin à l'hôte à la première invite locale : code de sortie 1 quand la session distante n'a jamais été ouverte, 0 une fois qu'elle l'a été. WinRM ne se reconnecte jamais seul après la fin du processus, une connexion refusée ne peut donc pas boucler.

**Solution** :

1. Lire l'erreur affichée au-dessus du marqueur de fin. C'est celle de PowerShell, et elle nomme la cause ; pour WinHTTP `12152` à travers une passerelle, voir [47](#winrm-gateway-12152). Quand Heimdall reconnaît l'erreur, il ajoute une explication localisée en dessous.
2. À travers une passerelle SSH, aucun test d'accessibilité ne précède le lancement (il n'atteindrait que l'extrémité locale du tunnel) : une cible injoignable apparaît donc ici, comme l'erreur de `Enter-PSSession`.
3. En Constrained Language Mode, la garde ne peut pas mettre fin à l'hôte, et une invite locale suit encore un échec. Fermer l'onglet plutôt que d'y taper.

**Fichiers** : `Services/WinRm/WinRmPowerShellLaunchBuilder.cs`, `Services/WinRm/WinRmCredentialBootstrap.cs`, `Services/WinRm/WinRmEarlyOutputDiagnostic.cs`, `Services/Handlers/WinRmHandler.cs`

---

<a id="winrm-execution-policy-refused"></a>
## 56. WinRM - la stratégie d'exécution a refusé le script de connexion

**Symptôme** : un profil WinRM qui utilise un identifiant stocké se termine aussitôt avec "La stratégie d'exécution PowerShell a refusé le script de connexion WinRM. Votre organisation exige peut-être des scripts signés : utilisez l'identité Windows actuelle pour cet hôte, ou contactez votre administrateur."

**Cause racine** : le mode identifiant stocké exécute un script de connexion local avec `-ExecutionPolicy Bypass`. Une stratégie d'exécution imposée au niveau machine ou utilisateur (`AllSigned`, ou `RemoteSigned` appliquée de cette façon) l'emporte sur la valeur de la ligne de commande, et le script, qui n'est pas signé, est refusé avant de s'exécuter. Heimdall reconnaît ce refus dans la première sortie de PowerShell, qui nomme la rubrique d'aide `about_Execution_Policies` sans la traduire, quelle que soit la langue de l'hôte. Le mode identité Windows courante n'exécute aucun script et n'est pas concerné.

**Solution** :

1. Passer le profil sur l'identité Windows courante (Kerberos) si l'hôte l'accepte.
2. Sinon, s'adresser à l'administrateur qui fixe la stratégie d'exécution ; Heimdall ne la contourne pas.
3. `Get-ExecutionPolicy -List` dans un PowerShell local indique quelle portée fixe la stratégie.

**Fichiers** : `Services/WinRm/WinRmEarlyOutputDiagnostic.cs`, `Services/WinRm/WinRmCredentialBootstrap.cs`, `Services/WinRm/WinRmPowerShellLaunchBuilder.cs`

---

<a id="ssh-unresponsive-host-timeout"></a>
## 57. SSH - un hôte qui ne répond pas échoue au bout de 15 secondes

**Symptôme** : une session SSH intégrée vers un hôte éteint ou filtré signale une expiration réseau au bout d'environ 15 secondes. Avant l'audit du 2026-09-30, le même échec prenait deux minutes.

**Cause racine** : le chemin SSH intégré utilisait comme délai de connexion la borne de deux minutes prévue pour répondre à une question de code de vérification, et SSH.NET applique un seul délai à toutes les phases : la connexion TCP, la bannière, l'échange de clés et chaque attente de l'authentification. La connexion garde désormais la borne normale de 15 secondes jusqu'à la réception de la clé d'hôte du serveur ; les deux minutes ne s'appliquent qu'aux attentes de l'authentification après ce point, quand une question peut vous parvenir.

**Solution** :

1. Une expiration à 15 secondes signifie que l'hôte n'a pas terminé l'échange de clés : vérifier l'adresse, le port et le pare-feu.
2. Une question longue à traiter, comme un code lu sur un autre appareil, dispose toujours de deux minutes.

**Fichiers** : `Heimdall.Ssh/SshConnectionFactory.cs` (`ConnectWithTransportBoundAsync`), `Heimdall.Ssh/SshConnectionParams.cs` (`AuthenticationTimeout`), `Heimdall.Ssh/SshShellSession.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="upload-new-file-refused"></a>
## 58. FTP/SFTP - le téléversement d'un nouveau fichier est refusé

**Symptôme** : le téléversement d'un fichier qui n'existe pas encore sur le serveur échoue avec "Le téléversement sans remplacement n'a pas pu être confirmé. Actualisez la destination avant de réessayer. Une création sûre exige SFTP avec un canal de commandes SSH fonctionnel ; FTP ne peut pas la garantir." En FTP et FTPS, cela touchait chaque nouveau fichier depuis v2026.090801 ; en SFTP, les comptes restreints à `internal-sftp`, Windows OpenSSH et les passerelles SFTP.

**Cause racine** : depuis v2026.090801, un nouveau fichier est téléversé sans remplacement consenti, et la seule validation qui respectait cela était une commande `ln` exécutée sur un canal exec SSH supplémentaire. FTP n'a pas ce canal, et les serveurs SFTP restreints refusent exec. Corrigé par l'audit du 2026-09-30 : chaque transport valide désormais lui-même un nouveau fichier. SFTP utilise le renommage de la version 3 du protocole, qui échoue sur un nom existant et n'exige aucun canal exec ; FTP vérifie de nouveau le nom juste avant le déplacement final et refuse un nom occupé.

**Solution** :

1. Passer à une version qui contient la correction.
2. Si le message est désormais "La destination est maintenant occupée et n'a pas été remplacée", un autre client a créé ce nom pendant le téléversement : actualiser le dossier et réessayer avec un autre nom ou un choix explicite de remplacement.
3. En FTP, un fichier créé entre cette dernière vérification et le déplacement peut encore être écrasé, car FTP n'a aucune commande qui l'empêche. Utiliser SFTP là où cela compte.

**Fichiers** : `Heimdall.Sftp/SftpAtomicUpload.cs` (`CommitCreate`), `Heimdall.Sftp/FtpAtomicUpload.cs` (`CommitCreateAsync`), `Heimdall.Sftp/SftpBrowser.cs`, `Heimdall.Sftp/FtpBrowser.cs`

---

<a id="settings-save-greyed-or-refused"></a>
## 59. Paramètres - Enregistrer est grisé, ou refuse d'enregistrer

**Symptôme** : Enregistrer ne se clique pas, Ctrl+S ne fait rien, ou appuyer sur Enregistrer affiche un bandeau rouge au lieu de "Paramètres enregistrés".

**Cause racine** : Enregistrer n'est actif que tant que des modifications attendent. Une carte marquée "Enregistré aussitôt, sans passer par Enregistrer" (Arborescence des sessions, PIN d'application, Mot de passe maître, clés d'hôtes de confiance, certificats RDP de confiance, certificats web et FTPS de confiance) a déjà écrit sa modification, et le jeton d'accès de la synchronisation Git est écrit dès sa saisie : ni l'une ni l'autre ne laisse rien à enregistrer. Un refus signifie qu'une valeur n'a pas passé sa vérification : un nombre qui n'est pas entier ou qui sort de sa plage, ou une ligne de préréglage de résolution qui n'est pas `LARGEURxHAUTEUR` dans les bornes 200 à 7680 sur 200 à 4320.

**Solution** :

1. Rien à faire quand Enregistrer est grisé après une modification sur l'une de ces cartes : elle est déjà enregistrée.
2. Sur un refus, lire le bandeau : il nomme le premier réglage en erreur et compte les autres. Le focus est sur le premier champ en erreur ; son infobulle donne la raison. La pastille rouge de chaque onglet compte les erreurs de cet onglet.
3. Si une confirmation sur TFTP ou sur la transcription des sessions a été refusée, rien n'a été écrit et les modifications attendent toujours : appuyer de nouveau sur Enregistrer et accepter, ou désactiver l'option.

**Fichiers** : `ViewModels/SettingsViewModel.cs`, `MainWindow.xaml`

---

<a id="settings-import-refused"></a>
## 60. Paramètres - un fichier de paramètres importé est refusé ou ne change rien

**Symptôme** : Importer des paramètres... dit que le fichier n'est pas un fichier de paramètres Heimdall, ou qu'il contient les réglages que vous avez déjà ; ou les valeurs importées disparaissent.

**Cause racine** : l'import ne lit qu'un fichier écrit par Exporter les paramètres..., dans une version que ce Heimdall sait lire. Un fichier identique aux réglages enregistrés n'a rien à changer. Un import accepté charge les valeurs comme modifications en attente : seul Enregistrer les écrit, et Annuler les modifications, Valeurs par défaut ou quitter l'onglet Paramètres en abandonnant les modifications les efface.

**Solution** :

1. Exporter de nouveau depuis l'ordinateur d'origine avec Exporter les paramètres..., et importer ce fichier.
2. Après l'import, vérifier les modifications énumérées, en commençant par celles placées sous "Vérifiez d'abord ceux-ci", qui décident de ce que Heimdall exécute sur cet ordinateur et de la protection de vos connexions et de vos secrets, puis appuyer sur Enregistrer.
3. Les secrets ne voyagent jamais dans le fichier (mot de passe maître, PIN, jeton d'accès Git, secret de déverrouillage du fournisseur d'identifiants, passerelles SSH) : les renseigner de nouveau sur le nouvel ordinateur. Les chemins du profil utilisateur ne voyagent que si vous avez accepté de les inclure à l'export.

**Fichiers** : `ViewModels/Settings/SettingsTransfer.cs`, `ViewModels/SettingsViewModel.cs`

---

<a id="settings-restored-from-backup"></a>
## 61. Paramètres - "Configuration restaurée" au démarrage

**Symptôme** : au démarrage, Heimdall affiche "Configuration restaurée" : `settings.json` ou `servers.json` était illisible et a été chargé depuis sa dernière copie valide, et des changements enregistrés après cette copie peuvent manquer.

**Cause racine** : le fichier nommé n'est plus du JSON lisible : vide, rempli de zéros ou tronqué, en général après une coupure de courant ou un plantage pendant une écriture. Chaque enregistrement de ces fichiers garde d'abord le document qu'il remplace sous `<nom>.bak`, à côté de lui (seulement quand ce document est lisible, si bien qu'un fichier endommagé n'écrase jamais la bonne copie), et le chargement se rabat sur cette copie. Auparavant, un `settings.json` endommagé bloquait le démarrage et emportait avec lui les clés d'hôtes de confiance, les éléments du coffre et la clé HMAC.

**Solution** :

1. Vérifier les changements les plus récents : une session, une passerelle ou un réglage enregistré juste avant l'incident peut manquer ; l'ajouter de nouveau.
2. Rien d'autre à faire : l'enregistrement suivant remplace le fichier endommagé.
3. Si le démarrage échoue sans ce message, aucun `.bak` utilisable n'existe non plus ; restaurer le fichier depuis une sauvegarde personnelle.

**Fichiers** : `Heimdall.Core/Configuration/ConfigManager.cs`, `Heimdall.Core/Security/SecureFileWriter.cs`, `App.xaml.cs`

---

<a id="tunnel-plink-exited-early"></a>
## 62. Tunnel - "Plink s'est arrêté avant d'ouvrir le tunnel"

**Symptôme** : une session qui passe par un tunnel Plink échoue aussitôt avec "Plink s'est arrêté (code N) avant d'ouvrir le tunnel :" suivi d'une ligne de plink.

**Cause racine** : plink s'est arrêté avant d'ouvrir le port redirigé : la passerelle a refusé la connexion ou la clé, le fichier de clé ou sa phrase secrète était incorrect, la clé d'hôte de la passerelle ne correspondait pas, ou la passerelle a refusé, réinitialisé ou laissé sans réponse la connexion. Heimdall cesse désormais d'attendre dès que plink s'est arrêté et cite la dernière ligne de plink lui-même. Auparavant, il attendait toute la vérification du port (environ 28 secondes) puis indiquait que plink n'avait pas ouvert lui-même le port redirigé.

**Solution** :

1. Lire la ligne citée : c'est la description de l'échec par plink lui-même.
2. Pour un échec de connexion ou de clé, vérifier le compte, la clé et la phrase secrète de la passerelle ; pour une clé d'hôte différente, ne pas accepter la nouvelle clé avant d'avoir vérifié pourquoi elle a changé (voir l'avertissement sur la clé d'hôte dans le Guide utilisateur) ; pour une connexion refusée ou sans réponse, vérifier l'adresse, le port et le pare-feu de la passerelle.
3. Quand plink ne nomme aucune cause, ou qu'un autre processus occupe le port, le message de la vérification du port s'affiche comme avant.

**Fichiers** : `Heimdall.Ssh/Plink/PlinkTunnelRunner.cs`, `Heimdall.Ssh/Plink/PlinkStderrClassifier.cs`, `Heimdall.Ssh/Plink/PlinkProcessJob.cs`

---

<a id="vnc-credentials-required"></a>
## 63. VNC - le serveur demande un nom d'utilisateur ou un mot de passe

**Symptôme** : un onglet VNC met fin à la connexion avec "Ce serveur VNC demande un nom d'utilisateur et un mot de passe" ou "Ce serveur VNC demande un mot de passe et le profil n'en contient pas", et propose de se reconnecter. Auparavant, l'onglet restait sur Connexion.

**Cause racine** : le serveur a demandé des identifiants que la session ne peut pas fournir. Certains serveurs veulent un nom d'utilisateur en plus du mot de passe : le Partage d'écran de macOS (authentification Apple Remote Desktop), VeNCrypt Plain, la connexion Unix de TightVNC, MS-Logon d'UltraVNC. Heimdall n'enregistre qu'un mot de passe VNC, jamais de nom d'utilisateur VNC. D'autres serveurs veulent simplement un mot de passe que le profil ne contient pas.

**Solution** :

1. Pour le message sur le mot de passe, ajouter le mot de passe VNC à la session (Authentification VNC dans la boîte de dialogue de session) et se reconnecter.
2. Pour le message sur le nom d'utilisateur, passer le serveur à l'authentification VNC par simple mot de passe si vous le maîtrisez (sur macOS, l'option du Partage d'écran qui autorise les visualiseurs VNC à contrôler l'écran avec un mot de passe), ou utiliser un autre client pour ce serveur.

**Fichiers** : `Services/VncCredentialsPolicy.cs`, `Views/EmbeddedVncView.xaml.cs`, `Assets/vnc.html`

---

<a id="webview2-pointer-hidden-after-close"></a>
## 64. WebView2 - le pointeur disparait à la fermeture d'un terminal

**Symptôme** : le pointeur disparaît pendant la frappe dans un terminal embarqué, et fermer cet onglet le laisse invisible sur toute la fenêtre, y compris sur les boutons qui serviraient à la fermer. Les clics atteignent bien leur cible, donc l'application reste utilisable, mais rien n'indique où le clic va tomber tant que le pointeur n'est pas revenu sur une autre vue embarquée.

**Cause racine** : chaque vue embarquée est un WebView2, et Chromium masque le pointeur pendant la frappe quand Windows le demande, ce que fait par défaut l'option "Masquer le pointeur pendant la frappe" du panneau de configuration de la souris. Le pointeur ne revient que lorsqu'un événement de souris atteint la même fenêtre que celle qui l'a masqué, et le navigateur le masque par un compteur qui appartient à son propre thread : rien du côté de Heimdall ne peut le rétablir, et fermer la vue qui l'a masquée supprime la seule chose qui l'aurait fait. La régression est arrivée avec le runtime WebView2 152 et son correctif avec le 155, et le Fixed Version Runtime embarqué dans l'édition Self-Contained ne se met pas à jour tout seul.

**Solution** :

1. Chaque vue embarquée démarre maintenant avec `--disable-features=HideCursorWhileTyping` : le pointeur n'est plus masqué pendant la frappe, donc l'état ne peut plus rester derrière, quelle que soit la version du runtime présente sur la machine.
2. Sur une version plus ancienne, mettez à jour le runtime WebView2 vers 155 ou plus, ou désactivez l'option Windows (Panneau de configuration > Souris > Options du pointeur > Masquer le pointeur pendant la frappe), puis relancez Heimdall.
3. Un pointeur déjà perdu revient dès qu'il passe sur une autre vue embarquée. L'application n'a pas besoin d'être relancée et aucune session n'est perdue.

**Fichiers** : `Services/WebView2Helper.cs`

---

<a id="ssh-too-many-authentication-failures"></a>
## 65. SSH - "Trop d'échecs d'authentification"

**Symptôme** : la connexion à un serveur échoue avec "Trop d'échecs d'authentification", alors que la bonne clé est chargée dans Pageant ou dans l'agent OpenSSH de Windows. Le message indique combien de clés l'agent a présentées quand ce nombre est connu.

**Cause racine** : le serveur limite le nombre de tentatives d'authentification d'une même connexion (`MaxAuthTries` dans `sshd_config`, 6 par défaut, souvent abaissé à 3) et ferme la connexion quand la limite est atteinte. Chaque clé présentée par un agent que le serveur n'accepte pas consomme au moins une tentative, et une clé RSA en consomme jusqu'à trois : Heimdall la présente en `rsa-sha2-512`, puis `rsa-sha2-256`, puis `ssh-rsa`, parce que les serveurs diffèrent sur ceux qu'ils acceptent. Heimdall essaie le premier choix de toutes les clés avant le deuxième choix d'aucune, donc une mauvaise clé RSA placée en tête de l'agent n'épuise plus le budget avant que les clés suivantes soient essayées, mais un agent qui porte beaucoup de clés peut encore atteindre la limite. Un mot de passe ou un fichier de clé enregistré sur la session est essayé avant l'agent et compte aussi dans la limite.

**Solution** :

1. Chargez moins de clés dans l'agent : retirez celles que le serveur ne connaît pas.
2. Désignez la seule clé que le serveur accepte dans la fenêtre de la session (la liste "Clé d'agent" de la carte des identifiants SSH/SFTP). Seule cette clé est présentée, donc les autres ne consomment aucune tentative. Voir l'[entrée 66](#ssh-agent-key-not-loaded) si la connexion est ensuite refusée parce que la clé n'est pas chargée.
3. Donnez à la session son propre fichier de clé dans la fenêtre de la session, pour que l'agent ne soit pas nécessaire sur ce serveur.
4. Si le serveur est le vôtre, augmentez `MaxAuthTries` dans `sshd_config` puis rechargez `sshd`.
5. Si la session enregistre aussi un mot de passe, vérifiez qu'il est correct : un mot de passe refusé consomme au moins une tentative avant que les clés de l'agent soient essayées.

**Fichiers** : `Heimdall.Ssh/Agents/SshAgentAlgorithmSource.cs`, `Heimdall.Ssh/SshConnectionFactory.cs` (`TryCreateAgentAuth`), `Heimdall.Ssh/FailureClassifier.cs`

---

<a id="ssh-agent-key-not-loaded"></a>
## 66. SSH - "La clé d'agent choisie pour cette session ... n'est chargée"

**Symptôme** : la connexion d'une session SSH ou SFTP échoue aussitôt, avant toute question sur la clé d'hôte ou demande de mot de passe, avec "La clé d'agent choisie pour cette session (SHA256:...) n'est chargée dans aucun agent SSH que Heimdall est réglé pour utiliser. Chargez-la, ou choisissez une autre clé dans les paramètres de la session." Le message nomme l'empreinte de la clé que la session demande. Le même message apparaît sur le panneau latéral SFTP de la session.

Quand la clé est désignée par une passerelle, le message est "La clé d'agent choisie pour cette passerelle (SHA256:...) n'est chargée dans aucun agent SSH que Heimdall est réglé pour utiliser. Chargez-la, ou choisissez une autre clé dans les paramètres de la passerelle." Il apparaît pour une session, un tunnel ou la plupart des outils réseau qui passent par cette passerelle, et la clé se choisit alors dans la fenêtre de passerelle, pas dans la fenêtre de la session. Pour une session ou un tunnel, la clé d'hôte de la passerelle peut être vérifiée avant ce refus, et dans une chaîne les passerelles précédentes peuvent s'être authentifiées d'abord. Avec une seule passerelle, un outil ne fait que consulter la clé d'hôte enregistrée ; dans une chaîne, il se connecte aussi d'abord aux passerelles précédentes.

**Cause racine** : la session désigne une clé d'agent (la liste "Clé d'agent" de la fenêtre de la session) et Heimdall n'a trouvé aucune clé avec cette empreinte. Il ne se rabat pas sur les autres clés de l'agent, car le but du choix est de ne présenter que cette clé. Les causes habituelles :

- La clé n'est pas chargée : l'agent a été redémarré, la machine a redémarré, ou la clé n'a jamais été ajoutée.
- L'agent qui détient la clé n'est pas un de ceux que Heimdall est réglé pour utiliser. Le choix se fait dans `Settings > SSH & SFTP > Connexion > SSH agent preference`.
- L'agent n'a pas répondu dans la courte attente que Heimdall s'accorde avant de se connecter, donc la clé a été traitée comme non chargée. Réessayez.
- La configuration a été copiée d'une autre machine en tant que fichier entier : la clé avait été choisie dans l'agent de cette machine. Un import ne pose jamais le choix, mais un fichier de réglages copié peut le porter.
- L'empreinte enregistrée a été modifiée à la main et n'a pas la forme `SHA256:` suivi de 43 caractères.

**Solution** :

1. Chargez la clé dans l'agent (Pageant : Add Key ; agent OpenSSH de Windows : `ssh-add`), puis reconnectez-vous.
2. Vérifiez `Settings > SSH & SFTP > Connexion > SSH agent preference` et assurez-vous que l'agent qui détient la clé est autorisé.
3. Ouvrez la session dans la fenêtre de la session et regardez la liste "Clé d'agent". Une clé enregistrée mais non chargée reste listée sous la forme "Non chargée actuellement : ...". Choisissez la clé voulue, ou "N'importe quelle clé (par défaut)" pour présenter de nouveau toutes les clés de l'agent.
4. Si le serveur ferme les connexions après quelques tentatives, voir l'[entrée 65](#ssh-too-many-authentication-failures) : désigner la clé est le remède, et il exige que la clé soit chargée.

**Fichiers** : `Services/Handlers/SshAgentKeyPreflight.cs`, `Services/Handlers/SshHandler.cs`, `Services/Handlers/SftpHandler.cs`, `Heimdall.Ssh/SshConnectionFactory.cs` (`ResolveChosenAgentKey`), `Heimdall.Ssh/Agents/SshAgentRegistry.cs` (`FindIdentity`)

---

<a id="ssh-agent-key-plink-refused"></a>
## 67. SSH - Une session avec une clé d'agent choisie est refusée sur le chemin Plink

**Symptôme** : une session qui désigne une clé d'agent ne s'ouvre pas et le message est l'un de ceux-ci :

- "La clé d'agent choisie pour cette session (SHA256:...) n'est pas chargée dans Pageant, dont cette connexion a besoin. Chargez-la dans Pageant, ou choisissez une autre clé dans les paramètres de la session."
- "La clé d'agent choisie pour cette session (SHA256:...) est d'un type auquel Plink ne peut pas être limité, et cette connexion passe par Plink. Désactivez le transfert d'agent, ou choisissez une autre clé."
- "Cette session désigne une clé d'agent et aussi un fichier de clé, et cette connexion passe par Plink, qui n'accepte que l'un des deux. Retirez le fichier de clé, retirez le choix de clé d'agent, ou désactivez le transfert d'agent."
- "Cette session désigne une clé d'agent, et le programme Plink utilisé n'est pas celui fourni avec Heimdall : rien ne garantit qu'il ne propose que cette clé. Utilisez le Plink fourni, ou retirez le choix de clé d'agent."
- "Cette session désigne une seule clé d'agent, et le programme utilisé pour cette connexion ne peut pas être limité à cette clé. Passez la session au terminal intégré, ou retirez le choix de clé d'agent."

**Cause racine** : Plink est utilisé quand le transfert d'agent est activé (il transfère Pageant) et comme nouvel essai après un échec du client intégré. Plink ne peut joindre que Pageant, et Heimdall le limite à la clé choisie en lui remettant la moitié publique de cette clé par `-i`. Il refuse de démarrer quand il ne peut pas garantir que seule cette clé est présentée, plutôt que de présenter toutes les clés de Pageant :

- La clé est dans l'agent OpenSSH de Windows mais pas dans Pageant.
- La clé est d'un type que Plink ne sait pas lire dans un fichier de clé publique, comme une clé matérielle "sk". Parmi les certificats, seul un certificat Ed25519 est accepté sur le chemin Plink.
- La session a aussi un fichier de clé : Plink n'accepte qu'un seul `-i`.
- Le Plink utilisé n'est pas la version fournie avec Heimdall (un autre chemin de `plink.exe` dans `Settings > SSH & SFTP`).
- La session est réglée sur PuTTY externe, à qui l'on ne peut pas dire quelle clé d'agent utiliser.

Après un échec du client intégré, le nouvel essai par Plink est simplement ignoré quand Plink ne peut pas être limité à la clé choisie, et l'erreur propre du client intégré est affichée. Une passerelle qui désigne une clé d'agent n'est jamais réessayée par Plink : une passerelle qui désigne une clé et la refuse n'est donc plus jointe par une connexion Kerberos de Plink ; remettez la passerelle sur "N'importe quelle clé (par défaut)" pour cela.

**Solution** :

1. Chargez la clé dans Pageant, ou désactivez le transfert d'agent pour que le client intégré soit utilisé.
2. Pour un type de clé auquel Plink ne peut pas être limité, désactivez le transfert d'agent ou choisissez une autre clé.
3. Retirez le fichier de clé de la session, ou retirez le choix de clé d'agent.
4. Remettez `Chemin de plink.exe` sur le Plink fourni avec Heimdall (ou remettez le champ à sa valeur par défaut), ou retirez le choix de clé d'agent.
5. Pour PuTTY externe, passez la session au terminal intégré, ou retirez le choix de clé.

**Fichiers** : `Services/Handlers/SshAgentKeyPreflight.cs` (`RefusalForPlink`), `Services/Handlers/SshHandler.cs`

---

<a id="ssh-plink-kerberos-pageant"></a>
## 68. SSH - Se connecter avec Kerberos ou une clé Pageant par Plink

**Symptôme** : l'un de ceux-ci :

- Une session avec un nom d'utilisateur, sans mot de passe enregistré ni fichier de clé affiche "Mot de passe SSH requis" alors que votre session Windows (Kerberos) ou une clé Pageant suffirait.
- Sur une version plus ancienne, répondre à cette demande par rien se termine par "La connexion a été annulée", sauf si Pageant détient une clé.
- Le terminal affiche "Cette connexion a été lancée sans mot de passe, pour Kerberos ou une clé de Pageant. Si le serveur a refusé l'authentification, reconnectez-vous et saisissez votre mot de passe, ou enregistrez-le dans la session."

**Cause racine** : la demande apparaît quand la connexion passe par Plink : après un échec d'authentification du client intégré, ou avec le transfert d'agent et Pageant. La demande indique toujours : "Laissez-le vide pour vous connecter avec Kerberos (votre session Windows) ou une clé chargée dans Pageant." Plink tourne toujours en mode batch (`-batch`), et une réponse vide le lance sans fichier de mot de passe. Plink essaie alors Kerberos (GSSAPI via Windows SSPI) et les clés de Pageant (avec une clé d'agent choisie sur la session, seule cette clé est présentée). Aucun mot de passe n'est écrit sur le disque et aucun n'est envoyé au serveur. Le mode batch fait quitter Plink aussitôt ("FATAL ERROR: Cannot answer interactive prompts in batch mode") quand le serveur n'accepte ni l'un ni l'autre ; sans lui, Plink attendrait indéfiniment une question affichée nulle part et le terminal resterait vide. La ligne d'échec ci-dessus est l'explication de Heimdall pour cette sortie. Avant ce comportement, une réponse vide annulait la connexion sauf si Pageant détenait une clé : un utilisateur Kerberos devait saisir un faux mot de passe.

**Solution** :

1. Pour Kerberos ou une clé Pageant, laissez la demande vide et validez.
2. Si le serveur a refusé l'authentification (la ligne d'échec ci-dessus), reconnectez-vous et saisissez votre mot de passe, ou enregistrez-le dans la session.
3. Annuler annule toujours, et un mot de passe saisi se comporte comme avant.

**Limites** :

- Un serveur qui demande un second facteur (authentification interactive au clavier) après Kerberos n'est pas pris en charge avec une réponse vide : Plink tourne en mode batch et ne peut pas y répondre.
- Sur le chemin Plink, un second facteur, une phrase secrète de clé ou un nouveau mot de passe ne peuvent pas recevoir de réponse, quels que soient les identifiants, car Plink tourne toujours en mode batch. La connexion s'arrête aussitôt avec "Échec de l'authentification." et la phrase "Le serveur demande plus que ce que Heimdall peut fournir pour cette session (un second facteur, une phrase secrète de clé ou un nouveau mot de passe) : la connexion a été arrêtée." Un mot de passe enregistré erroné et une clé refusée se terminent de la même façon, avec leur propre motif. Une vraie invite de code à usage unique n'a pas été mesurée.
- Le client intégré et le panneau latéral SFTP ne font pas Kerberos, et le panneau ne peut pas non plus demander un mot de passe ou un code à usage unique : il utilise le même client intégré et les mêmes identifiants. Donc, quand le nouvel essai par Plink démarre, Heimdall retire le panneau latéral SFTP que "Ouvrir le panneau SFTP automatiquement lors d'une connexion SSH" avait placé dans l'onglet (il n'est pas ouvert), et, quand l'onglet est affiché, le terminal prend toute la largeur de l'onglet avant le lancement de Plink : pas de badge "Largeur fixe". Un onglet qui se connecte en arrière-plan (connexion en masse, sessions restaurées au démarrage, ou changement d'onglet avant le début du nouvel essai) ou dans une fenêtre réduite n'est pas remis en page : la session peut démarrer à la largeur du volet partagé et afficher le badge. Reconnectez-la une fois l'onglet affiché pour appliquer toute la largeur. Une fois connecté, la barre d'état indique que le panneau SFTP n'a pas été ouvert parce que le client intégré n'a pas pu s'authentifier sur ce serveur. Les sessions qui passent par Plink uniquement à cause du transfert d'agent avec Pageant gardent leur panneau SFTP, qui s'authentifie avec l'agent. Une session SFTP peut toujours être ouverte à la main, dans son propre onglet ou à côté du terminal ; avec Kerberos, elle ne peut pas non plus s'authentifier. Diviser l'onglet à la main rend le volet du terminal plus étroit que la largeur avec laquelle Plink a démarré, si bien que le badge "Largeur fixe : N col." apparaît : reconnectez-vous pour appliquer la nouvelle largeur.
- Une session sans nom d'utilisateur est toujours refusée avant la demande : renseignez un nom d'utilisateur dans la session.

**Fichiers** : `Services/Handlers/SshHandler.cs`, `Views/EmbeddedSshView.xaml.cs`, `Services/TerminalReconnectPolicy.cs`

---

<a id="antivirus-flags-heimdall"></a>
## 69. Antivirus - Heimdall est signalé comme une menace

**Symptôme** : Windows Defender ou un autre antivirus signale un fichier de Heimdall, le met en quarantaine, et Heimdall ne démarre plus ou disparaît.

**Cause racine** : non établie. Nous n'avons pas pu reproduire une telle détection. Une explication probable est que les versions de Heimdall ne sont pas encore signées (voir [CODE-SIGNING-POLICY.md](CODE-SIGNING-POLICY.md)) et qu'une nouvelle version n'a été vue que sur peu de machines, ce qui peut la rendre suspecte pour un antivirus. Avec Microsoft Defender, un nom de détection qui se termine par `!ml` est généralement compris comme issu de l'apprentissage automatique et non d'une signature connue. Ce peut être un faux positif, mais le nom ne le prouve pas : vérifiez d'abord le fichier.

**Solution** :

1. Laissez le fichier signalé en quarantaine. Notez le nom de la détection et le nom de ce fichier. Dans Windows : `Sécurité Windows > Protection contre les virus et menaces > Historique de protection`.
2. Vérifiez que votre téléchargement est bien le fichier publié. Prenez l'installeur, le zip ou le MSI qui a servi à l'installation. Si vous ne l'avez plus, téléchargez à nouveau la même version depuis la page [Releases](https://github.com/VBlackJack/Heimdall/releases) : vous vérifiez alors le nouveau fichier, pas celui que vous aviez installé. Lancez ensuite ceci dans PowerShell, en remplaçant le nom du fichier par le vôtre (et le dossier, si le fichier n'est pas dans Téléchargements) :

   ```powershell
   Get-FileHash "$HOME\Downloads\Heimdall_2026.121101_Standard_Setup.exe" -Algorithm SHA256
   ```

   Si l'antivirus bloque ou supprime le fichier, ne désactivez pas l'antivirus et n'installez pas ce fichier : il n'a pas été vérifié. Dites-le-nous dans une [issue](https://github.com/VBlackJack/Heimdall/issues), avec les informations listées à l'étape 5, et arrêtez-vous là.
3. Comparez le résultat avec la ligne portant exactement le même nom de fichier dans `SHA256SUMS.txt`, publié avec chaque version. Les majuscules et les minuscules ne comptent pas.
4. Si les deux valeurs diffèrent, ne lancez pas le fichier. Supprimez-le et téléchargez-le à nouveau depuis la page Releases : un téléchargement incomplet est une cause possible. Si elles diffèrent encore, utilisez le signalement privé décrit dans [SECURITY.md](SECURITY.md).

   Si vous aviez déjà lancé ou installé un fichier qui ne correspond pas, considérez la machine comme peut-être compromise, même si un nouveau téléchargement correspond. N'y utilisez plus Heimdall, lancez une analyse antivirus complète, changez depuis une autre machine les mots de passe et les clés enregistrés dans Heimdall, et envoyez-nous le signalement privé. Sur une machine gérée, prévenez tout de suite votre administrateur.
5. Si elles sont identiques, le fichier que vous avez vérifié est bien celui que nous avons publié. Cela ne dit rien de la copie déjà présente sur votre machine : ne la restaurez pas depuis la quarantaine. Indiquez-nous dans une [issue](https://github.com/VBlackJack/Heimdall/issues) la version de Heimdall, l'édition, l'antivirus, le nom de la détection et le nom du fichier signalé. N'indiquez pas le chemin complet : il peut contenir le nom de votre compte Windows. Vous pouvez aussi signaler un faux positif à Microsoft : [envoyer un fichier pour analyse](https://www.microsoft.com/en-us/wdsi/filesubmission). Microsoft demande le fichier signalé lui-même, pas l'installeur ; si vous ne l'avez pas, l'issue suffit.
6. Pour utiliser à nouveau Heimdall, mettez à jour les définitions de l'antivirus, analysez le fichier que vous avez vérifié, puis réinstallez à partir de celui-ci (ou décompressez-le à nouveau). Vos sessions et vos réglages sont conservés en dehors du dossier du programme. Si l'antivirus le signale encore, arrêtez-vous là, ne forcez pas, et dites-le-nous dans l'issue. Sur une machine gérée, demandez d'abord à votre administrateur.

**À éviter** : n'ajoutez pas d'exclusion d'antivirus pour le dossier de Heimdall, quelle que soit la façon dont vous l'avez installé. Par défaut, l'installeur place Heimdall dans un dossier où tout programme lancé sous votre compte peut écrire : l'exclusion couvrirait aussi tout ce qui y serait déposé.

**Limites** : les empreintes couvrent les fichiers de la page Releases, pas chaque fichier qu'ils contiennent. Elles ne permettent donc pas de vérifier `Heimdall.dll` ou `Heimdall.exe` une fois installés. Une empreinte identique prouve que le téléchargement est le fichier publié. Ce n'est pas une analyse antivirus, et comme `SHA256SUMS.txt` se trouve sur la même page que les fichiers, elle ne révélerait pas un problème dans la version publiée elle-même.

---

<a id="ftp-name-refused"></a>
## 70. FTP - "Refusé : le nom ... ne peut pas être envoyé tel quel au serveur FTP"

**Symptôme** : en FTP ou FTPS, une suppression, un renommage, un déplacement, un téléversement, un téléchargement, un nouveau dossier ou l'ouverture d'un dossier est refusé avec "Refusé : le nom "..." ne peut pas être envoyé tel quel au serveur FTP. Réessayer ne changera rien : changez le nom, sur le serveur si l'élément s'y trouve déjà." Une suppression peut aussi être refusée avec "Refusé : le serveur liste le nom "..." plusieurs fois (des noms qui ne diffèrent que par des espaces se ressemblent)."

**Cause racine** : la bibliothèque cliente FTP modifie certains chemins avant de les envoyer (une espace à la fin d'un nom, une barre oblique inverse) et en rejette d'autres (un chemin qui contient `%`, `;`, `|`, `..` ou une marque de sens d'écriture). Les versions jusqu'à v2026.121401 pouvaient agir sur un autre fichier (`notes.txt` alors que vous aviez choisi le même nom avec une espace à la fin), ou s'arrêter au milieu d'un dossier. Heimdall vérifie désormais tout le chemin d'abord : tout ce que contient un dossier portant un tel nom est donc refusé aussi. L'ouverture fait exception : un dossier situé sous un dossier dont le nom finit par une espace s'ouvre toujours. Les versions jusqu'à v2026.122301 ne vérifiaient pas l'ouverture d'un dossier et pouvaient en montrer un autre. Cela peut encore arriver sur un serveur sans MLSD : un dossier dont le nom finit par une espace y est affiché sans cette espace ; l'ouvrir demande donc le nom sans l'espace et peut montrer un autre dossier.

Sur un serveur qui n'annonce pas UTF8, la bibliothèque envoie aussi chaque caractère hors ASCII sous la forme `?`. Les versions jusqu'à v2026.122301 pouvaient alors agir sur `?.txt` quand le nom était `é.txt`. Heimdall y refuse désormais ces noms. Les serveurs qui annoncent UTF8 les acceptent.

**Solution** :

1. Si l'élément est sur le serveur, renommez-le avec un autre outil : Heimdall ne peut pas le renommer en FTP.
2. Pour un téléversement, renommez le fichier local et relancez le lot. Le lot s'est arrêté sur ce fichier, et les fichiers envoyés avant lui sont sur le serveur. Quand ce nom est celui d'un dossier qui contient des fichiers, le lot est refusé avant tout envoi.
3. Si le serveur propose aussi SFTP, utilisez une session SFTP. Elle accepte ces noms, sauf une barre oblique inverse, que Heimdall n'affiche pas.
4. Quand un nom est listé deux fois, renommez l'une des deux entrées sur le serveur, puis supprimez.
5. Pour un nom accentué, activez UTF8 dans les réglages du serveur FTP s'il propose cette option, puis reconnectez-vous. Sans elle, les noms accentués déjà présents sur le serveur sont listés avec `?` ou `??` à la place de chaque lettre accentuée et Heimdall ne peut pas les atteindre.
6. Si vous avez saisi le chemin ou ouvert un favori, écrivez le chemin avec `/` : `/pub`, et non `\pub`. Un favori enregistré avec une barre oblique inverse ne peut pas être modifié : supprimez-le, ouvrez le dossier avec le bon chemin, puis ajoutez-le à nouveau.

**Fichiers** : `Heimdall.Sftp/FtpBrowser.cs` (`ThrowIfRewritten`, `SurvivesEncoding`, `ReadCheckedChildrenAsync`), `Heimdall.Sftp/RemoteNameRefusedException.cs`

---

<a id="terminal-copy-on-select-changed"></a>
## 71. Terminal - Sélectionner du texte ne le copie plus, ou Ctrl+C copie au lieu d'interrompre

**Symptôme** : après une mise à jour, sélectionner du texte dans un terminal ne copie rien. Ou bien un clic droit copie alors que vous attendiez un collage, ou Ctrl+C n'arrête pas le programme en cours.

**Cause racine** : le comportement par défaut a changé. Une sélection que vous avez faite et qui est encore visible est maintenant copiée par le clic droit ou Ctrl+C, puis effacée. Sans sélection de ce type, le clic droit colle et Ctrl+C interrompt.

**Solution** :

1. Pour interrompre alors que du texte est sélectionné, appuyez deux fois sur Ctrl+C : la première fois copie et efface la sélection.
2. Pour retrouver l'ancien comportement, activez **Copier le texte dès qu'il est sélectionné** dans `Paramètres > Terminal`, enregistrez les paramètres, puis rouvrez le terminal.

---

<a id="ssh-host-certificate-refused"></a>
## 72. SSH - "Le certificat d'hôte présenté par le serveur est invalide, expiré ou ne correspond pas au nom d'hôte"

**Symptôme** : une session, un tunnel ou un outil qui se connectait est refusé avec "Le certificat d'hôte présenté par le serveur est invalide, expiré ou ne correspond pas au nom d'hôte pour une autorité de certification approuvée. La connexion a été bloquée."

**Cause racine** : le serveur présente un certificat d'hôte signé par une autorité de certification approuvée dans Heimdall (`@cert-authority`), et ce certificat est expiré, pas encore valide ou émis pour un autre nom. Ce contrôle s'applique à chaque connexion, même quand la clé d'hôte est déjà approuvée. Le cas habituel est une session réglée sur une adresse IP alors que le certificat ne porte que le nom complet de l'hôte.

**Solution** :

1. Mettez dans la session le nom inscrit dans le certificat, au lieu de l'adresse IP ou d'un nom court.
2. Sinon, demandez à l'administrateur du serveur de renouveler le certificat ou d'ajouter l'adresse à ses noms (`ssh-keygen -L -f <certificat>` les affiche).
3. Si cette autorité ne doit pas se porter garante de cet hôte, retirez sa règle dans `Paramètres > SSH & SFTP > Clés d'hôtes approuvées` et, si besoin, ajoutez-la de nouveau avec un motif d'hôte plus étroit.

Un certificat encore valide qui ne porte qu'un motif correspondant (`*.example.com`) ou aucun nom n'est pas refusé : la clé enregistrée ou l'invite décide.

---

<a id="ssh-agent-sign-timeout"></a>
## 73. SSH - "L'agent SSH n'a pas répondu à temps à la demande de signature"

**Symptôme** : une connexion ou un tunnel échoue après environ 30 secondes avec "L'agent SSH n'a pas répondu à temps à la demande de signature. Cherchez une fenêtre de confirmation de l'agent, puis réessayez."

**Cause racine** : l'agent a reçu la demande et n'a jamais répondu. En général, il vous attend : une fenêtre de confirmation cachée derrière une autre, un code PIN, ou un contact sur une clé matérielle. Heimdall attend 30 secondes, puis abandonne. Un tunnel réglé pour se reconnecter automatiquement s'arrête là.

**Solution** :

1. Cherchez la fenêtre de l'agent (Pageant ou le logiciel de la clé matérielle), répondez, puis reconnectez-vous.
2. Pour un tunnel, utilisez **Reconnecter le tunnel** sur sa ligne.
3. Si aucune fenêtre n'apparaît, redémarrez l'agent et chargez de nouveau la clé.

---

<a id="ssh-old-private-key-refused"></a>
## 74. SSH - OpenSSH refuse une clé privée générée par une ancienne version de Heimdall

**Symptôme** : `ssh`, `ssh-keygen` ou `ssh-add` refuse un fichier de clé privée au format OpenSSH créé par Heimdall (générateur de clés ou rotation guidée), alors que le client intégré de Heimdall se connecte avec.

**Cause racine** : les anciennes versions écrivaient le fichier sans saut de ligne après sa dernière ligne, et OpenSSH en exige un. Les clés générées maintenant l'ont ; les fichiers existants ne sont pas modifiés.

**Solution** : lancez ceci une seule fois dans PowerShell, avec le chemin complet de la clé privée :

```powershell
[IO.File]::AppendAllText("C:\chemin\vers\cle_privee", "`n")
```

Un éditeur de texte ne convient que s'il ajoute un saut de ligne Unix (LF) : OpenSSH refuse aussi le fichier avec un saut de ligne Windows (CRLF). Vous pouvez aussi faire tourner la clé.

---

<a id="rdp-external-launch-in-flight"></a>
## 75. RDP externe - "Un lancement vers cet hôte ... est encore en cours"

**Symptôme** : une session en mode Externe (mstsc.exe) ne s'ouvre pas, et Heimdall indique "Un lancement vers cet hôte avec le même compte mais un autre mot de passe est encore en cours. Réessayez dans quelques secondes." ou "Un lancement vers cet hôte avec un autre compte est encore en cours. Réessayez dans quelques secondes."

**Cause racine** : une autre session externe vers la même adresse vient d'être lancée. Windows garde un seul mot de passe par adresse, sans le port : deux machines derrière une même adresse le partagent. Heimdall refuse le second lancement tant que le premier mot de passe n'est pas retiré, au lieu d'envoyer ce mot de passe à la seconde machine. Rien ne redémarre tout seul. Par défaut, cela prend 10 secondes après le premier lancement.

**Solution** :

1. Attendez une dizaine de secondes, puis reconnectez-vous.
2. Avec **Tout connecter**, la session refusée est seulement comptée parmi les échecs : reconnectez-la seule.
3. Si vous ouvrez souvent les deux ensemble, utilisez le mode Intégré pour l'une d'elles, ou donnez à chaque machine son propre nom (deux noms DNS pour la même adresse). Si le certificat de la machine ne porte pas ce nom, mstsc.exe peut afficher un avertissement, ou refuser la connexion quand l'authentification serveur stricte est activée.

Le délai se trouve dans `Paramètres > RDP > Comportement`, dans la section repliée **Timeouts avancés** : **Délai de nettoyage du fichier .rdp et des identifiants (mode externe)**. Un délai plus court laisse moins de temps à mstsc.exe pour lire le mot de passe.

Une session sans mot de passe enregistré n'est jamais refusée : mstsc.exe demande le mot de passe, sauf si vous en avez enregistré un dans Windows pour cette adresse ou si une stratégie ouvre la session pour vous.
