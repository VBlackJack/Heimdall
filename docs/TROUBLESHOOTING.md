<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->
# Heimdall - Troubleshooting Guide

*Also available in French: [fr/TROUBLESHOOTING.md](fr/TROUBLESHOOTING.md).*

Index of all issues encountered during development and their solutions.

## Table of Contents

1. [RDP Embedded - White Screen](#rdp-embedded-white-screen)
2. [RDP Embedded - Disconnect Code 4360](#rdp-embedded-disconnect-code-4360)
3. [RDP Embedded - COM RCW Crash on Tab Close](#rdp-embedded-com-rcw-crash-on-tab-close)
4. [RDP Embedded - Resize HRESULT Error](#rdp-embedded-resize-hresult-error)
5. [RDP CredUI Autofill - Dialog Not Detected](#rdp-credui-autofill-dialog-not-detected)
6. [SSH - Pageant Keys Not Recognized by SSH.NET](#ssh-pageant-keys-not-recognized)
7. [SSH Terminal - Arrow Keys Not Working](#ssh-terminal-arrow-keys-not-working)
8. [SSH Terminal - No Colors, Strange Characters](#ssh-terminal-no-colors-strange-characters)
9. [SSH Terminal - Cursor Blinks Too Fast](#ssh-terminal-cursor-blinks-too-fast)
10. [WebView2 - DLL Not Found](#webview2-dll-not-found)
11. [Tab Navigation - Tabs Blocked by Active Sessions](#tab-navigation-blocked-by-sessions)
12. [WPF - DynamicResource in BasedOn](#wpf-dynamicresource-in-basedon)
13. [WPF - XAML Click Handler in Style Setter](#wpf-xaml-click-handler-in-style-setter)
14. [Build - Version Number Overflow](#build-version-number-overflow)
15. [Build - Ambiguous Type References](#build-ambiguous-type-references)
16. [TOFU - HostKeyFingerprint on PSCustomObject](#tofu-hostkeyfingerprint-on-pscustomobject)
17. [Passwords - Not Saved After Edit](#passwords-not-saved-after-edit)
18. [Pageant - AGENT_COPYDATA_ID Wrong Value](#pageant-agent_copydata_id-wrong-value)
19. [Pageant - RSA-SHA2 Algorithm Registration](#pageant-rsa-sha2-algorithm-registration)
20. [Pageant - Sign() Returns Raw Bytes Instead of Blob](#pageant-sign-returns-raw-bytes-instead-of-blob)
21. [SFTP - CheckBox Fires During XAML Parse](#sftp-checkbox-fires-during-xaml-parse)
22. [SFTP - Context Menu Intercepted by MainWindow](#sftp-context-menu-intercepted-by-mainwindow)
23. [Citrix - storebrowse.exe Not Found](#citrix-storebrowseexe-not-found)
24. [Theme Switching - Stale Colors After Swap](#theme-switching-stale-colors-after-swap)
25. [Multi-Exec - Broadcast Sends to Wrong Terminals](#multi-exec-broadcast-sends-to-wrong-terminals)
26. [RDP Embedded - Resize Flicker](#rdp-embedded-resize-flicker)
27. [VNC - noVNC Library Unavailable](#vnc-novnc-unavailable)
28. [VNC - WebSocket Proxy Port Conflict](#vnc-websocket-port-conflict)
29. [X11 Forwarding - No Display](#x11-no-display)
30. [Telnet - Connection Hangs](#telnet-connection-hangs)
31. [FTP - Passive Mode Failures](#ftp-passive-mode)
32. [Tab Detach - WebView2 Session Lost](#tab-detach-webview2)
33. [Ephemeral Server - Port 69 Access Denied](#tftp-port-access-denied)
34. [Quick Connect - Ad-Hoc SSH Fails](#quick-connect-ad-hoc-ssh-fails)
35. [RDP Resize - Still Reconnecting (Delta/Debounce Tuning)](#rdp-resize-still-reconnecting-deltadebounce-tuning)
36. [SFTP - Sudo Fallback Permission Denied (Auth Failure)](#sftp-sudo-fallback-auth-failure)
37. [SFTP - Sudo ls Parser Shows Empty Directory](#sftp-sudo-ls-parser-empty)
38. [SFTP - Sudo Fallback Uses Typed Permission Denied Only](#sftp-typed-permission-denied-only)
39. [WebView2 - Side-by-Side Configuration Error (0x800736B1)](#webview2-sxs-error)
40. [HTTP Traversal - Sibling Prefix Bypass](#http-traversal-sibling-prefix)
41. [Tool Tunnel Scan - Few or No Hosts Found](#tool-tunnel-scan-few-hosts)
42. [SSH - TestEnv Gateway Dropdown Empty After Import](#ssh-testenv-gateway-dropdown-empty)
43. [RDP - IMsRdpExtendedSettings Not Reachable via dynamic Property Access](#rdp-extendedsettings-dynamic-access)
44. [SSH - Host Key Unavailable on Plink Fallback](#ssh-host-key-unavailable-plink)
45. [SSH/SFTP - Host Key Mismatch Mid-Session](#ssh-sftp-host-key-mismatch-mid-session)
46. [FTP - Cleartext Credential Warning](#ftp-cleartext-credential-warning)
47. [WinRM Gateway - HTTP 12152 Invalid Server Response](#winrm-gateway-12152)
48. [KeePassXC Credential Provider - Common Gotchas](#keepassxc-credential-provider)
49. [RDP Embedded - Session Cut Off Shortly After Connecting](#rdp-slow-server-cutoff)
50. [Scheduled Task - Ran But Connected Nothing](#scheduled-task-connected-nothing)
51. [SSH - Server Asks an Interactive Question This Client Cannot Answer](#ssh-keyboard-interactive-unsupported-prompt)
52. [Tunnel - Plink Fallback Refused for a SOCKS Proxy or Reverse Forward](#tunnel-plink-fallback-forwarding-unsupported)
53. [Update - The Banner Says the Update Did Not Apply](#update-did-not-apply)
54. [SSH Terminal (Plink) - Long Lines Wrap at Column 80 or Overwrite the Prompt](#ssh-plink-terminal-width)
55. [WinRM - The Session Ends as Soon as It Opens](#winrm-session-ends-at-sign-in)
56. [WinRM - The Execution Policy Refused the Sign-in Script](#winrm-execution-policy-refused)
57. [SSH - A Host That Does Not Answer Fails After 15 Seconds](#ssh-unresponsive-host-timeout)
58. [FTP/SFTP - Uploading a New File Is Refused](#upload-new-file-refused)
59. [Settings - Save Is Greyed Out, or Refuses to Save](#settings-save-greyed-or-refused)
60. [Settings - An Imported Settings File Is Refused or Changes Nothing](#settings-import-refused)
61. [Settings - "Configuration restored" at Startup](#settings-restored-from-backup)
62. [Tunnel - "Plink exited before opening the tunnel"](#tunnel-plink-exited-early)
63. [VNC - The Server Asks for a Username or a Password](#vnc-credentials-required)
64. [WebView2 - The Pointer Disappears When a Terminal Is Closed](#webview2-pointer-hidden-after-close)
65. [SSH - "Too many authentication failures"](#ssh-too-many-authentication-failures)
66. [SSH - "The agent key chosen for this session ... is not loaded"](#ssh-agent-key-not-loaded)
67. [SSH - A Session With a Chosen Agent Key Is Refused on the Plink Path](#ssh-agent-key-plink-refused)
68. [SSH - Signing in with Kerberos or a Pageant Key Through Plink](#ssh-plink-kerberos-pageant)
69. [Antivirus - Heimdall Is Reported as a Threat](#antivirus-flags-heimdall)
70. [FTP - "Refused: the name ... cannot be sent to the FTP server unchanged"](#ftp-name-refused)
71. [Terminal - Selecting Text No Longer Copies It, or Ctrl+C Copies Instead of Interrupting](#terminal-copy-on-select-changed)
72. [SSH - "The server host certificate is invalid, expired, or does not match the hostname"](#ssh-host-certificate-refused)
73. [SSH - "The SSH agent did not answer the signing request in time"](#ssh-agent-sign-timeout)
74. [SSH - OpenSSH Refuses a Private Key Generated by an Older Heimdall](#ssh-old-private-key-refused)
75. [RDP External - "A launch to this host ... is still in progress"](#rdp-external-launch-in-flight)

---

<a id="rdp-embedded-white-screen"></a>
## RDP Embedded - White Screen

**Symptom**: RDP ActiveX control connects (OnConnected fires) but the display area stays white.

**Root Cause**: WPF `WindowsFormsHost` airspace problem. The ActiveX control's rendering surface is not properly bound to the visible HWND because WPF hasn't flushed its layout pipeline before `Connect()` is called.

**Solution**: Apply the proven layout flush pattern before AND after `Connect()`:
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

**Key Insight**: The `FormsHost` MUST be in the visible visual tree with a valid size BEFORE `Connect()`. Use retry loop if surface is not ready (up to 10 attempts, 120ms intervals).

**Files**: `EmbeddedRdpView.xaml.cs` - `FlushLayoutPipeline()`, `BeginConnect()`

---

<a id="rdp-embedded-disconnect-code-4360"></a>
## RDP Embedded - Disconnect Code 4360

**Symptom**: after a reconnect attempt, the RDP session disconnects with reason code 4360.

**Meaning**: Code 4360 means that reconnecting to the session failed (3592 has the same meaning). It is a symptom, not a cause: the code does not say why the reconnect failed, and it is not a display resolution error.

**What to check**: the server is still reachable and the session still exists, the network did not drop, and the credentials and the server policy still allow the connection. The reconnect overlay offers, in this order, Reconnect, Copy error, Copy anonymized report, Edit profile and Close.

**Resize stabilization delay**: after `OnConnected`, Heimdall holds back resolution updates for a delay, so a session that is still negotiating its geometry is not resized at once. Keyboard and mouse input are not blocked during this delay.
- Default: 10000 ms (`AppSettings.RdpResizeEnableDelayMs`).
- Change it globally in the settings ("Resolution stabilization delay after connect") or per server in the server dialog; a per-server value overrides the global one.
- A value of 0 turns the delay off.
- The delay applies only when dynamic resolution updates are on for the server. The per-server field is shown for the "Fit window" and "Fixed" resolution modes.

**Resize before sign-in**: while the remote logon screen is shown, the session refuses a seamless resize. Heimdall used to fall back to a full reconnect at that point, and that reconnect failed with 4360 when the delay ended before the user had signed in. Since this fix, a resize refused before the sign-in is kept pending: it is applied 5 seconds after the remote sign-in, without a reconnect. When you choose a resolution before signing in, or toggle full screen in a session that has no chosen or fixed resolution, a notice says so. A chosen or fixed resolution is kept in full screen, so the toggle itself shows no notice. A server that never reports the sign-in gets the reconnect fallback back 3 minutes after the connect.

**Files**: `EmbeddedRdpView.xaml.cs` - `EnableResolutionUpdatesAsync()`

---

<a id="rdp-embedded-com-rcw-crash-on-tab-close"></a>
## RDP Embedded - COM RCW Crash on Tab Close

**Symptom**: `COM object that has been separated from its underlying RCW cannot be used` when closing a session tab.

**Root Cause**: WPF's `ArrangeOverride` tries to resize the ActiveX control AFTER it's been disposed. The `WindowsFormsHost` still references the COM object during layout.

**Solution**: Hide the `FormsHost` and remove its child BEFORE disposing the COM object:
```csharp
// CRITICAL ORDER:
FormsHost.Visibility = Visibility.Collapsed;  // Stop layout
FormsHost.Child = null;                       // Remove COM from tree
_rdpHost.Disconnect();                        // Then disconnect
_rdpHost.DetachEventSink();                   // Remove event sink
_rdpHost.Dispose();                           // Finally dispose
```

**Files**: `EmbeddedRdpView.xaml.cs` - `Dispose()`

---

<a id="rdp-embedded-resize-hresult-error"></a>
## RDP Embedded - Resize HRESULT Error

**Symptom**: `Unexpected HRESULT has been returned from a call to a COM component` during resize.

**Root Cause**: `SetDisplay()` or `UpdateResolution()` called while the RDP session is in a connecting state (not yet fully connected).

**Solution**: Only call `UpdateResolution` when `IsConnected == true` AND after the stabilization delay.

**Files**: `EmbeddedRdpView.xaml.cs` - `OnResizeTimerTick()`

---

<a id="rdp-credui-autofill-dialog-not-detected"></a>
## RDP CredUI Autofill - Dialog Not Detected

**Symptom**: CredUI autofill scans find only 8 top-level windows, never detecting the "Windows Security" credential dialog.

**Root Cause**: The CredUI dialog from an embedded ActiveX control is NOT a top-level window - it's a child/owned window spawned by the RDP control's thread. `EnumWindows` only finds top-level windows.

**Solution**: In addition to `EnumWindows`, also scan all threads of the current process with `EnumThreadWindows`:
```csharp
foreach (ProcessThread thread in Process.GetCurrentProcess().Threads)
{
    EnumThreadWindows((uint)thread.Id, callback, IntPtr.Zero);
}
```

Also use UI Automation (`System.Windows.Automation`) for modern XAML-based CredUI dialogs, with Win32 `SendMessage`/`BM_CLICK` as fallback for classic dialogs.

When autofill silently fails, enable Debug-level logging for `CredentialAutofill` and inspect the broker enumeration entry added in `1d7c78c`: candidate window titles, process names, and rejection reasons show why a prompt was rejected. These diagnostics include metadata only; credential fields and edit-field contents do not appear in the log.

**External mode on Windows 11**: the prompt of mstsc.exe is drawn by `CredentialUIBroker` and its title is always "Windows Security", without the name of the machine. Heimdall cannot tell which machine the prompt is for (it can also be the RD Gateway), so it leaves it to you: the log says `host-title-mismatch`, or `host-name-not-whole` when the name of the machine is only a part of the title. `owner-unknown` and `owned-by-another-process` mean that the title named the machine but the prompt could not be tied to this mstsc.exe. The stored password still reaches mstsc.exe through the Windows entry, except where Credential Guard forbids its use.

**Profile with an RD Gateway**: Heimdall does not watch for the prompt of this session, embedded or external, because it can be the gateway's while the saved password is the server's. None of the reasons above is logged for it; the log says `RDP prompts left to the user`. Type the gateway password yourself. The security guide states the one limit of this rule.

**Files**: `CredentialAutofill.cs` - `GetVisibleWindows()`, `InjectPassword()`

---

<a id="ssh-pageant-keys-not-recognized"></a>
## SSH - Pageant Keys Not Recognized

**Symptom**: `Server rejected the SSH key` or `No suitable authentication method found` even with Pageant running and keys loaded.

**Root Cause**: SSH.NET 2026.0.1 does not have built-in Pageant agent support. The `NoneAuthenticationMethod` fallback doesn't trigger Pageant negotiation.

**Solution**: Two-pronged approach:
1. **Pageant IPC client**: Custom `PageantClient` communicates with Pageant via Win32 shared memory (`CreateFileMapping` + `WM_COPYDATA`). Each key becomes a `PageantAgentKey`, which `SshAgentKeyWrapper` wraps as an `IPrivateKeySource` for SSH.NET (signing goes through `SshAgentHostAlgorithm`).
2. **Plink fallback**: When `SshConnectionFactory.RequiresPlinkFallback()` finds agent forwarding enabled on the profile and a Plink-compatible agent (Pageant) running, use `PlinkTunnelRunner` for tunnels and `PipeModeSession` for interactive SSH. Plink communicates with Pageant natively.

**Files**: `Pageant/PageantClient.cs`, `SshConnectionFactory.cs`, `ConnectionService.cs`

---

<a id="ssh-terminal-arrow-keys-not-working"></a>
## SSH Terminal - Arrow Keys Not Working

**Symptom**: Arrow keys don't navigate command history in bash. Pressing Up shows `^[[A` instead.

**Root Cause**: ConPTY (`CreatePseudoConsole`) converts VT input sequences to Windows console key events, then reconverts back. This double-conversion breaks arrow key escape sequences.

**Solution**: Use **pipe mode** (NOT ConPTY) for SSH terminals. `PipeModeSession` redirects stdin/stdout directly without a pseudo-console. Combined with plink's `-t` flag (forces remote PTY allocation), VT sequences pass through raw.

```
xterm.js → ESC[A → stdin pipe → plink -t → remote PTY → bash
bash → ESC[A response → stdout pipe → xterm.js
```

**Key Rule**: NEVER use ConPTY for SSH terminals that go through plink. ConPTY is for local shells only.

**Files**: `PipeModeSession.cs`, `ConnectionService.cs` - `ConnectSshViaPlinkAsync()`

---

<a id="ssh-terminal-no-colors-strange-characters"></a>
## SSH Terminal - No Colors, Strange Characters

**Symptom**: Terminal shows raw ANSI escape codes like `[?2004h`, `[0;32m` instead of colors. No cursor.

**Root Cause**: Initial implementation used a WPF `TextBlock` with ANSI stripping. A TextBlock cannot render terminal escape sequences.

**Solution**: Replace with **WebView2 + xterm.js** - the industry standard terminal renderer:
- xterm.js handles ALL VT100/xterm rendering (colors, cursor, scrollback, mouse)
- Binary-safe base64 data transfer between process and xterm.js
- `PostWebMessageAsString` for C# → JS, `WebMessageReceived` for JS → C#

**Files**: `EmbeddedSshView.xaml`, `EmbeddedSshView.xaml.cs`, `Assets/terminal.html`

---

<a id="ssh-terminal-cursor-blinks-too-fast"></a>
## SSH Terminal - Cursor Blinks Too Fast

**Symptom**: The xterm.js cursor blinks extremely rapidly, much faster than normal.

**Root Cause**: WPF and WebView2 fighting over focus. `GotFocus` and `PreviewMouseDown` handlers on the UserControl call `FocusTerminal()` which sets focus to WebView2, which triggers WPF `LostFocus`, which triggers `GotFocus` again → infinite focus loop.

**Solution**:
1. Remove `GotFocus` and `PreviewMouseDown` handlers
2. Apply focus only ONCE after xterm.js sends the `ready:` message
3. Slow cursor blink via CSS: `animation-duration: 1.2s`

**Files**: `EmbeddedSshView.xaml.cs`, `Assets/terminal.html`

---

<a id="webview2-dll-not-found"></a>
## WebView2 - DLL Not Found

**Symptom**: `Unable to load DLL 'WebView2Loader.dll'` at runtime.

**Root Cause**: `WebView2Loader.dll` is a native (non-managed) DLL that `dotnet publish` doesn't copy to the output directory. It gets placed in `lib/webview2/` subfolder instead of alongside the exe.

**Solution**: Copy it explicitly in `Build.ps1` after publish:
```powershell
Copy-Item "src\Heimdall.App\lib\webview2\WebView2Loader.dll" $outputDir -Force
```

**Files**: `Build.ps1`

---

<a id="tab-navigation-blocked-by-sessions"></a>
## Tab Navigation - Tabs Blocked by Active Sessions

**Symptom**: When an SSH or RDP session is open, clicking Tunnels/Scheduled/Settings tabs does nothing.

**Root Cause**: Multiple layout architectures were tried:
1. **Sessions as global overlay** (`Panel.ZIndex=10`): Blocks all tabs underneath
2. **Sessions in separate Grid**: Sessions hidden when switching tabs but not restored

**Solution** (from Gemini architecture audit): Sessions live INSIDE the Servers Grid Column 2. When switching tabs, the entire Servers Grid is hidden (`Visibility=Collapsed`) - sessions are NOT destroyed, just visually suspended. Returning to Servers restores them.

Additional fixes:
- Toolbar `Panel.ZIndex=100` ensures clicks reach RadioButtons above WebView2
- `ClipToBounds=True` on content Grid prevents WebView2 overflow
- Focus management: no focus cycling between WPF and WebView2

**Key Rule**: Sessions are children of the Servers tab, never a global overlay.

**Files**: `MainWindow.xaml`, `MainWindow.xaml.cs`

---

<a id="wpf-dynamicresource-in-basedon"></a>
## WPF - DynamicResource in BasedOn

**Symptom**: `A 'DynamicResourceExtension' cannot be set on the 'BasedOn' property of type 'Style'`

**Root Cause**: WPF limitation - `BasedOn` only accepts `StaticResource`, not `DynamicResource`.

**Solution**: Replace `BasedOn="{DynamicResource ...}"` with `BasedOn="{StaticResource ...}"`.

---

<a id="wpf-xaml-click-handler-in-style-setter"></a>
## WPF - XAML Click Handler in Style Setter

**Symptom**: `Set connectionId threw an exception` when loading a window with a ContextMenu defined inside a Style Setter that uses `Click` event handlers.

**Root Cause**: WPF cannot resolve event handlers in XAML when the ContextMenu is defined inside a `<Setter.Value>` - the handler method is not in scope.

**Solution**: Build the ContextMenu programmatically in code-behind instead of XAML.

**Files**: `MainWindow.xaml.cs` - `OnSessionTabRightClick()`

---

<a id="build-version-number-overflow"></a>
## Build - Version Number Overflow

**Symptom**: `Arithmetic operation resulted in an overflow` during Win32 resource generation.

**Root Cause**: `<Version>2026.031614</Version>` - the segment `031614` exceeds the Win32 version field limit of 65535.

**Solution**: Use separate version properties:
- `<Version>1.Y.MMDD.N</Version>` for Win32 compatibility (AssemblyVersion), `Y` being the year minus 2026
- `<InformationalVersion>YYYY.MMDDxx</InformationalVersion>` for display

**Files**: `Build.ps1`, `Heimdall.App.csproj`

---

<a id="build-ambiguous-type-references"></a>
## Build - Ambiguous Type References

**Symptom**: `'Point' is an ambiguous reference between 'System.Drawing.Point' and 'System.Windows.Point'`

**Root Cause**: `UseWindowsForms=true` in the csproj imports System.Drawing types alongside System.Windows types.

**Solution**: Fully qualify ambiguous types: `System.Windows.Point`, `System.Windows.DataObject`.

---

## Build - Build.ps1 -SkipTests with dotnet test --no-build

**Symptom**: After running `Build.ps1 -SkipTests`, invoking `dotnet test --no-build` runs stale test assemblies, or fails to find them outright.

**Root Cause**: `-SkipTests` skips both the test pass and the rebuild of test assemblies. `--no-build` then reuses whatever is already on disk.

**Solution**: When iterating on tests after a `-SkipTests` build, run an explicit `dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false` before `dotnet test`.

---

## Build - MSB3026 File Locks from Heimdall / testhost

**Symptom**: `dotnet build` or `dotnet test` emits `MSB3026: Could not copy ...` or `MSB3027: Could not copy ...` on `Heimdall.App.dll`, `Heimdall.App.Tests.dll`, or similar output assemblies. The lock persists across retries.

**Root Cause**: One of two processes is holding the output file open:
- A running `Heimdall.exe` from a previous debug or run session.
- A lingering `testhost.exe` left behind by a previous `dotnet test` invocation (common when the suite was cancelled, crashed, or when parallel build and test runs overlapped).

**Solution**:
1. Kill the offenders:
   ```powershell
   Get-Process Heimdall, testhost -ErrorAction SilentlyContinue | Stop-Process -Force
   ```
2. Rebuild explicitly:
   ```bash
   dotnet build Heimdall.slnx -c Debug -p:nodeReuse=false
   ```
3. Rerun tests sequentially:
   ```bash
   dotnet test Heimdall.slnx --no-build
   ```

**Prevention**: Avoid launching `Build.ps1` or `dotnet test` while a debug instance of Heimdall is still running. If the suite was cancelled mid-run, sweep `testhost.exe` before the next attempt.

---

<a id="tofu-hostkeyfingerprint-on-pscustomobject"></a>
## TOFU - HostKeyFingerprint on PSCustomObject

**Symptom**: `The property 'HostKeyFingerprint' cannot be found on this object` (Heimdall v1 legacy issue).

**Root Cause**: Gateway/server objects from JSON deserialization are `PSCustomObject`, not C# class instances. New properties added to the C# model don't exist on deserialized objects.

**Solution**: Add `Add-Member` guard before setting:
```powershell
if (-not $gateway.PSObject.Properties['HostKeyFingerprint']) {
    $gateway | Add-Member -MemberType NoteProperty -Name 'HostKeyFingerprint' -Value $null
}
$gateway.HostKeyFingerprint = $fingerprint
```

**Files**: `ConnectionManager.psm1`, `EmbeddedSsh.psm1`, `HeimdallSftpPanel.ps1`

---

<a id="passwords-not-saved-after-edit"></a>
## Passwords - Not Saved After Edit

**Symptom**: Password field appears empty when re-opening server edit dialog after saving.

**Root Cause**: `ServerDialogViewModel.ToDto()` didn't map `RdpPassword`/`SshPassword` to `RdpPasswordEncrypted`/`SshPasswordEncrypted` via DPAPI.

**Solution**:
1. Encrypt new passwords in `ToDto()`: `DpapiProvider.Protect(password)`
2. Preserve existing encrypted passwords on edit (if user didn't change the field)
3. Store `ExistingRdpPasswordEncrypted`/`ExistingSshPasswordEncrypted` in ViewModel

**Files**: `ServerDialogViewModel.cs`

---

<a id="pageant-agent_copydata_id-wrong-value"></a>
## Pageant - AGENT_COPYDATA_ID Wrong Value

**Symptom**: `PageantClient` sends a request to Pageant but receives no response. Pageant appears running with keys loaded, but SSH.NET authentication fails with "no suitable method found".

**Root Cause**: The `COPYDATASTRUCT.dwData` field must be set to the exact value `0x804e50ba` (`AGENT_COPYDATA_ID`). Any other value causes Pageant to silently ignore the `WM_COPYDATA` message.

**Solution**: Ensure the constant is correct:
```csharp
private const uint AGENT_COPYDATA_ID = 0x804e50ba;
```

**Files**: `Pageant/PageantClient.cs`

---

<a id="pageant-rsa-sha2-algorithm-registration"></a>
## Pageant - RSA-SHA2 Algorithm Registration

**Symptom**: Pageant keys are loaded into SSH.NET but the server rejects authentication. Server logs show "no matching host key type found" or similar.

**Root Cause**: Modern SSH servers disable legacy `ssh-rsa` (SHA-1) and require `rsa-sha2-256` or `rsa-sha2-512`. SSH.NET does not automatically register these algorithms when using custom `IPrivateKeySource` implementations.

**Solution**: Offer the RSA-SHA2 algorithms from the key source itself. For an `ssh-rsa` agent key, `SshAgentKeyWrapper` returns three host algorithms, the first two signing with the matching agent flag:
```csharp
new SshAgentHostAlgorithm("rsa-sha2-256", key, SshAgentSignFlags.RsaSha2_256),
new SshAgentHostAlgorithm("rsa-sha2-512", key, SshAgentSignFlags.RsaSha2_512),
new SshAgentHostAlgorithm("ssh-rsa", key),
```

**Files**: `Agents/SshAgentKeyWrapper.cs`, `Agents/SshAgentHostAlgorithm.cs`

---

<a id="pageant-sign-returns-raw-bytes-instead-of-blob"></a>
## Pageant - Sign() Returns Raw Bytes Instead of Blob

**Symptom**: SSH authentication starts (key is offered) but fails during the signature exchange. Server rejects the signature.

**Root Cause**: SSH.NET expects the full SSH wire-format signature blob: `[4 bytes: algorithm name length][algorithm name][4 bytes: signature length][signature bytes]`. `PageantClient.SignData()` already returns that full blob from Pageant. Stripping the algorithm prefix, wrapping the blob a second time, or returning only raw signature bytes corrupts the signature.

**Solution**: `SshAgentHostAlgorithm.Sign()` must return the blob from `PageantAgentKey.Sign()` unchanged. `SshAgentKeyWrapperTests.RsaAlgorithms_PassExpectedSignFlags` pins that contract: the signature handed back by the agent key comes out of `Sign()` unchanged.

**Files**: `Agents/SshAgentHostAlgorithm.cs`, `Pageant/PageantAgentKey.cs`

---

<a id="sftp-checkbox-fires-during-xaml-parse"></a>
## SFTP - CheckBox Fires During XAML Parse

**Symptom**: `NullReferenceException` on startup when `EmbeddedSftpView` is loaded, originating from a `CheckBox.Checked` event handler.

**Root Cause**: A XAML `CheckBox` with `IsChecked="True"` fires the `Checked` event during `InitializeComponent()`, before class fields and other controls are initialized.

**Solution**: Guard event handlers with null checks on fields that may not be initialized yet:
```csharp
private void OnShowHiddenChecked(object sender, RoutedEventArgs e)
{
    if (_sftpClient == null) return; // Not yet initialized
    RefreshDirectory();
}
```

**Files**: `EmbeddedSftpView.xaml.cs`

---

<a id="sftp-context-menu-intercepted-by-mainwindow"></a>
## SFTP - Context Menu Intercepted by MainWindow

**Symptom**: Right-clicking an SFTP session tab opens the generic session context menu (disconnect/close) instead of the SFTP-specific context menu, or causes unexpected behavior.

**Root Cause**: `MainWindow.OnSessionTabRightClick()` intercepts right-click on all session tabs and builds a generic context menu. SFTP tabs have their own context menu (with file operations), but the MainWindow handler fires first and overrides it.

**Solution**: In `OnSessionTabRightClick()`, check the session type and skip context menu creation for SFTP tabs:
```csharp
if (sessionTab.ConnectionType == ConnectionType.Sftp)
    return; // SFTP view handles its own context menu
```

**Files**: `MainWindow.xaml.cs` - `OnSessionTabRightClick()`

---

<a id="citrix-storebrowseexe-not-found"></a>
## Citrix - storebrowse.exe Not Found

**Symptom**: Citrix connection fails immediately with an error indicating `storebrowse.exe` cannot be located.

**Root Cause**: Citrix Workspace App is either not installed or installed in a non-standard location. Heimdall looks for `storebrowse.exe` in `%ProgramFiles(x86)%\Citrix\ICA Client\AuthManager` and `%ProgramFiles(x86)%\Citrix\ICA Client` (and the same folders under `%ProgramFiles%`), then for `SelfService.exe`, then searches `PATH`.

**Solution**:
1. Verify Citrix Workspace App is installed (download from Citrix)
2. If `storebrowse.exe` is installed elsewhere, add its folder to `PATH`; no setting overrides its location. The `SelfService.exe path (optional)` setting under `Settings > Advanced > Tools & integrations` serves only the launch from the local Citrix cache
3. Ensure the Citrix Workspace App version is current - older versions may lack the `storebrowse.exe` CLI

**Files**: `Services/Handlers/CitrixHandler.cs`

---

<a id="theme-switching-stale-colors-after-swap"></a>
## Theme Switching - Stale Colors After Swap

**Symptom**: After switching themes at runtime, some controls appear with incorrect colors, missing borders, or unstyled backgrounds.

**Root Cause**: WPF `ResourceDictionary` merge order matters. ThemeForge injects the active palette dictionary at runtime, then Heimdall's bridge dictionary maps app brush keys onto ThemeForge color slots. A shared `SolidColorBrush` resource does not live-update a `DynamicResource` assigned to its `Color`; it must be recreated after the palette swap. Converters that resolve brushes via `TryFindResource` at convert time also snapshot the result and do not re-run on theme swap unless their binding inputs change.

**Solution**:
1. Keep the ThemeForge palette injected by `ThemeForge.Theme.ThemeService`; do not statically merge a ThemeForge palette in `App.xaml`
2. Keep `HeimdallThemeBridge.xaml` merged after the active palette, and let `HeimdallThemeService.RefreshHeimdallBridge` re-merge it after each theme or accent tint change
3. Ensure all theme-dependent styles in `CommonControls.xaml` and `DialogCommonStyles.xaml` use `DynamicResource` for brush properties
4. `BasedOn` must always use `StaticResource` (WPF limitation), but the referenced style itself should use `DynamicResource` for its brush properties
5. For converters that resolve brushes via `TryFindResource`, bind them through a `MultiBinding` that adds `DataContext.ThemeRevision` (ElementName=`MainWindowRoot`) as a trailing trigger value so WPF re-runs the converter after each swap
6. For UI built in code-behind, use `element.SetResourceReference(DP, "BrushKey")` instead of assigning a concrete `Brush` from `FindResource`

**Files**: `Services/HeimdallThemeService.cs`, `Themes/HeimdallThemeBridge.xaml`, `Themes/CommonControls.xaml`, `Themes/DialogCommonStyles.xaml`, `Themes/IconGeometries.xaml`, `Theming/WindowThemeHelper.cs`, NuGet package `ThemeForge.Theme`. The old `Services/ThemeService.cs` and legacy `*Theme.xaml` palettes were removed.

---

<a id="multi-exec-broadcast-sends-to-wrong-terminals"></a>
## Multi-Exec - Broadcast Sends to Wrong Terminals

**Symptom**: Broadcast keystrokes appear in terminals that should not be receiving them, or do not appear in terminals that are opted in.

**Root Cause**: The broadcast subscription list is keyed by session ID. If a session tab is closed and a new one is opened, the old session ID may linger in the broadcast list, or the new session may not be registered.

**Solution**:
1. Verify each terminal's broadcast toggle state in the session toolbar (broadcast icon should be highlighted when active)
2. On session close, the `EmbeddedSessionManager` must remove the session from the broadcast subscriber list
3. On session open, broadcast opt-in defaults to OFF - the user must explicitly enable it
4. Check that `PostWebMessageAsString` targets the correct `WebView2` instance by session ID, not by tab index

**Files**: `EmbeddedSessionManager.cs`, `EmbeddedSshView.xaml.cs`

---

<a id="quick-connect-ad-hoc-ssh-fails"></a>
## Quick Connect - Ad-Hoc SSH Fails

**Symptom**: Quick Connect (Ctrl+K) opens the overlay and parses the connection string, but the SSH connection fails with authentication errors or "no suitable method found".

**Root Cause**: Ad-hoc connections via Quick Connect create a transient `ServerProfileDto` without saved credentials and without a key file. If the server accepts neither an agent key nor a password typed on request, the connection has no viable auth method.

**Solution**:
1. Ensure Pageant or the Windows OpenSSH Agent is running with the appropriate keys loaded
2. Type the destination as `user@host` or `user@host:port`. Quick Connect takes no password, and a user name that holds `:` is refused
3. For password-based auth, type the password when Heimdall asks for it: when the server requests it, or on the Plink retry
4. For a server that needs a specific key file, save a session profile and set the key on it

**Files**: `Services/Handlers/SshHandler.cs`, `ViewModels/CommandPalette/CommandPaletteViewModel.Search.cs`

---

<a id="rdp-resize-still-reconnecting-deltadebounce-tuning"></a>
<a id="rdp-embedded-resize-flicker"></a>
## RDP Resize - Still Reconnecting (Delta/Debounce Tuning)

**Symptom**: Resizing the application window causes the embedded RDP session to briefly disconnect and reconnect, producing a visible flicker or momentary black screen.

**Root Cause**: With dynamic resolution on, Heimdall sends the new size to the session once the window has stopped changing for 1 second, and only when the width or the height moved by at least 50 px. When the server cannot apply the change in place, the session reconnects.

**Solution**:
1. There is nothing to tune: the 1 second wait and the 50 px threshold are fixed
2. A session that uses the global RDP defaults (the default for a profile) follows `Dynamic resolution` in the RDP settings. For one session only, clear `Use global RDP defaults` in its dialog first, then clear `Allow dynamic resolution updates`
3. Right after a connection, resizes are held back for `RdpResizeEnableDelayMs` (default 10000 ms) while the session settles

**Files**: `EmbeddedRdpView.xaml.cs` - `OnResizeTimerTick()`, `UpdateResolution()`

---

<a id="vnc-novnc-unavailable"></a>
## 27. VNC - noVNC Library Unavailable

**Symptom**: VNC tab shows "noVNC Library Unavailable" error instead of the remote desktop.

**Root Cause**: The noVNC JavaScript library ships with Heimdall (`Assets/vnc/`, imported by `Assets/vnc.html`), so no internet access is needed. The error means these files could not be loaded, for example after an incomplete copy or a file removed by another program.

**Solution**:
1. Check that `Assets\vnc\core\rfb.js` exists in the Heimdall installation folder
2. If files are missing, reinstall Heimdall or extract the zip again
3. The error panel shows the reason reported by the import

**Files**: `Assets/vnc.html`, `Views/EmbeddedVncView.xaml.cs`

---

<a id="vnc-websocket-port-conflict"></a>
## 28. VNC - WebSocket Proxy Port Conflict

**Symptom**: VNC connection fails with a port binding error.

**Root Cause**: The `WebSocketVncProxy` binds to a random local port. In rare cases, the port may already be in use.

**Solution**: Retry the connection - a new random port will be selected. If the issue persists, check for processes hogging ephemeral ports.

**Files**: `Services/WebSocketVncProxy.cs`

---

<a id="x11-no-display"></a>
## 29. X11 Forwarding - No Display

**Symptom**: X11 forwarded applications fail with "Cannot open display" or similar errors.

**Root Cause**: No X11 server (VcXsrv, Xming, X410) is installed or running on the Windows host.

**Solution**:
1. Install VcXsrv from `https://sourceforge.net/projects/vcxsrv/` or Xming
2. Heimdall auto-detects and auto-starts the X server when X11 forwarding is enabled
3. If auto-start fails, set the X server path manually in `Settings > SSH & SFTP > SFTP & X11 > X11 server path`
4. Verify the `DISPLAY` environment variable is set (Heimdall sets `localhost:0.0` automatically)
5. When no X server is available at connect time, the session's status text says so and the session is launched without forwarding; fix the server, then reconnect

**Files**: `Services/X11ServerManager.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="telnet-connection-hangs"></a>
## 30. Telnet - Connection Hangs

**Symptom**: Telnet connection appears to connect but no prompt appears.

**Root Cause**: Some Telnet servers require specific IAC negotiation responses. Heimdall's Telnet implementation handles basic DO/WILL/DONT/WONT negotiation but may not satisfy all server requirements.

**Solution**:
1. Verify the target port is correct (default: 23)
2. Test with a standard Telnet client to confirm the server works
3. When a server asks for the terminal type, Heimdall answers `xterm-256color`; there is no setting to report another type

**Files**: `Terminal/TelnetSession.cs`

---

<a id="ftp-passive-mode"></a>
## 31. FTP - Passive Mode Failures

**Symptom**: FTP directory listing works but file transfers fail or time out.

**Root Cause**: FTP uses separate data connections. Passive mode (default) requires the server to open a port that the client connects to. Firewalls may block these ports.

**Solution**:
1. Ensure the FTP server's passive port range is accessible
2. Heimdall uses FluentFTP `AutoPassive` when passive mode is enabled
3. Disable passive mode in the FTP profile when the server requires active mode; Heimdall then uses FluentFTP `AutoActive`

**Files**: `Sftp/FtpBrowser.cs`

---

<a id="tab-detach-webview2"></a>
## 32. Tab Detach - WebView2 Session Lost

**Symptom**: After detaching an SSH tab to a floating window and re-docking it, the terminal may lose its WebView2 state.

**Root Cause**: WebView2 controls can behave unpredictably when re-parented between WPF visual trees. The control maintains its internal state but the rendering context may need re-initialization.

**Solution**:
1. If the terminal appears blank after re-docking, the session is still alive - try clicking in the terminal area
2. For RDP sessions, detach is one-way (ActiveX controls cannot be safely re-parented)
3. Split sessions cannot be detached (by design). A split tab dragged out of the strip stays there, and the status bar says to unsplit it first

**Files**: `Views/FloatingSessionWindow.xaml.cs`, `MainWindow.xaml.cs`

---

<a id="tftp-port-access-denied"></a>
## 33. Ephemeral Server - Port 69 Access Denied

Before troubleshooting connectivity, ensure TFTP is enabled in Settings > Security > File sharing, and that the change was saved: ticking the box does nothing until Save settings is pressed and its confirmation accepted. TFTP is opt-in since Phase 3.7 and the share runs HTTP-only by default.

**Symptom**: TFTP server fails to start with "access denied" on port 69.

**Root Cause**: Ports below 1024 require elevated privileges on Windows.

**Solution**:
1. Run Heimdall as Administrator if TFTP is needed
2. The HTTP server (port 8080) starts without elevation, but then listens on localhost only: Windows grants the all-interfaces prefix only to an elevated process or to a user holding a URL ACL (`netsh http add urlacl url=http://+:8080/ user=<user>`, run once as Administrator). Heimdall then says that only this PC can reach the share and shows the command for the port in use; the share log says "localhost-only fallback"
3. For non-elevated usage, TFTP is not available (this is a Windows security restriction)

**Files**: `Services/EphemeralFileServer.cs`

---

<a id="sftp-sudo-fallback-auth-failure"></a>
## 36. SFTP - Sudo Fallback Permission Denied (Auth Failure)

**Symptom**: SFTP operations on root-owned files show "Permission denied" even though sudo fallback should trigger. Log shows `SshAuthenticationException` with its HResult (the log keeps the exception type and codes, not the server's "Permission denied (publickey,password)" text).

**Root cause**: The sudo helper methods (`DownloadViaSudoAsync`, `UploadViaSudoAsync`) were creating a raw `new SshClient(connInfo)` without Pageant/SSH agent integration or TOFU host key verification. The SSH connection itself failed before the sudo command could execute.

**Solution**:
1. Create a shared `CreateSudoSshClientAsync()` factory that uses `SshConnectionFactory.Create()` (same auth as main session: Pageant, keys, password)
2. Attach host key verification via `SshConnectionFactory.AttachHostKeyVerification()` using the stored `_hostKeyStore`
3. Store `_hostKeyStore` field in `EmbeddedSftpView` (was only passed to `RemoteFileEditor`)

**Key lesson**: Any secondary SSH connection (for sudo, health monitoring, etc.) MUST use the same factory and auth chain as the primary connection. Raw `SshClient` instances bypass Pageant, keyboard-interactive prompts, and TOFU verification.

**Files**: `Views/EmbeddedSftpView.xaml.cs`, `Ssh/SshConnectionFactory.cs`

---

<a id="sftp-sudo-ls-parser-empty"></a>
## 37. SFTP - Sudo ls Parser Shows Empty Directory

**Symptom**: Enabling "Browse as root" (sudo mode) shows an empty or nearly-empty directory listing. Only symlinks (like `/bin -> usr/bin`) appear.

**Root cause**: `ls -la --time-style=long-iso` produces **8 columns** per line:
```
drwxr-xr-x 2 root root 4096 2026-03-18 14:30 dirname
```
The parser used `Split(null, 9)` and checked `parts.Length < 9`, which skipped ALL entries with simple filenames (they only produced 8 tokens). Symlinks like `bin -> usr/bin` produced enough tokens to pass.

**Solution**: Changed to `Split(null, 8)` so the filename (which may contain spaces) stays intact as `parts[7]`. Check `parts.Length < 8`.

**Key lesson**: Always verify the actual column count of command output before writing a parser. Test with real server output, not assumptions.

**Files**: `Views/EmbeddedSftpView.xaml.cs` (`ParseLsOutput` method)

---

<a id="sftp-typed-permission-denied-only"></a>
## 38. SFTP - Sudo Fallback Uses Typed Permission Denied Only

**Symptom**: Uploading/downloading a root-owned file shows a generic transfer error instead of triggering sudo fallback. The log may show `SshException` (the log keeps the exception type and codes, not its "Failure" text).

**Root cause**: Heimdall intentionally no longer treats generic `Failure` strings as permission denied. That heuristic could trigger privileged sudo operations on non-permission failures such as channel errors, network drops, or server-side policy failures.

**Solution**: `EmbeddedSftpViewModel.IsPermissionDenied()` accepts typed REMOTE permission-denied signals only: `SftpPermissionDeniedException`, and the recursive delete's own permission refusal. A local `UnauthorizedAccessException` is no longer one of them: it is the local file system refusing (a read-only folder, an ACL), and escalating on it ran a privileged remote transfer that failed on the same local path with a message blaming the server. If a server returns an ambiguous generic failure for a real permission issue, retry manually with "Browse as root" or inspect the server logs; do not reintroduce substring matching.

**Key lesson**: False negatives are safer than privileged false positives. Sudo escalation must be based on typed errors, not message text.

**Files**: `Views/EmbeddedSftpView.xaml.cs` (`IsPermissionDenied` method)

---

<a id="webview2-sxs-error"></a>
## 39. WebView2 - Side-by-Side Configuration Error (0x800736B1)

**Symptom**: Embedded SSH terminal shows "WebView2 initialization failed: The application has failed to start because its side-by-side configuration is incorrect (0x800736B1)".

**Root cause**: The bundled WebView2 Fixed Version Runtime was an incomplete subset of files (cherry-picked DLLs). The `msedgewebview2.exe` manifest references specific VC++ runtime versions and SxS assemblies that must be present in the same directory.

**Solution**: Copy the FULL runtime directory from `C:\Program Files (x86)\Microsoft\EdgeWebView\Application\{version}\` instead of cherry-picking files. Trim only non-essential Edge bloat (Copilot, identity, extensions) but keep manifests, EBWebView, and all DLLs.

**Key lesson**: WebView2 Fixed Version Runtime is not a simple collection of DLLs. It requires SxS manifests and a specific directory structure. Always copy the complete runtime and trim conservatively.

**Files**: `Services/WebView2Helper.cs`, `Build.ps1`, `runtimes/webview2/`

---

<a id="http-traversal-sibling-prefix"></a>
## 40. HTTP Traversal - Sibling Prefix Bypass

**Symptom**: Security audit found that the EphemeralFileServer `StartsWith` check could be bypassed with sibling directory names. E.g., serving `/data` would also allow access to `/data-other/secret.txt`.

**Root cause**: `fullPath.StartsWith(_servingDirectory)` matches any path that starts with the same prefix, including sibling directories with similar names.

**Solution**: Append a trailing `Path.DirectorySeparatorChar` to the comparison base, and add an exact-root match fallback:
```csharp
var safeBase = _servingDirectory.EndsWith(Path.DirectorySeparatorChar)
    ? _servingDirectory
    : _servingDirectory + Path.DirectorySeparatorChar;
if (!fullPath.StartsWith(safeBase) && !string.Equals(fullPath, _servingDirectory))
```

Applied to both HTTP and TFTP handlers.

**Files**: `Services/EphemeralFileServer.cs`

<a id="tool-tunnel-scan-few-hosts"></a>
## 41. Tool Tunnel Scan - Few or No Hosts Found

**Symptom**: Network Cartography (or Port Scanner, Banner Grabber, Firewall Tester, Default Credential Scanner) via "Route via" SSH gateway finds only the gateway host or very few hosts, while a direct scan from the same subnet returns dozens.

**Root cause** (two issues):

1. **No per-probe timeout on `/dev/tcp`**: The bash built-in `echo >/dev/tcp/HOST/PORT` blocks for the kernel's full TCP retransmit timeout (20-127 seconds) on filtered ports (packets silently dropped by a firewall). With a 10-35 second `CommandTimeout` on the SSH channel, a single filtered port caused the entire scan command to be killed before reaching later ports.

2. **No host discovery phase** (Network Cartography only): The tunnel scan went straight to port probing without ping sweep or ARP table lookup. Only hosts with open ports on the exact scanned list were returned - hosts responding to ICMP but with no matching open ports were invisible.

Additionally, `/dev/tcp` is a bash-only feature. If the gateway's login shell is `dash` or `sh`, all probes silently fail.

**Solution** (applied):

- **Per-probe timeout**: All 5 tool views now use `timeout 2 bash -c "echo >/dev/tcp/HOST/PORT"` instead of bare `(echo >/dev/tcp/HOST/PORT)`. The `timeout` command sends SIGTERM after 2 seconds (clean process cleanup), and explicit `bash -c` ensures `/dev/tcp` support.

- **Network Cartography 3-phase tunnel scan**: (1) batch ping sweep via parallel background jobs + ARP table read, (2) batch reverse DNS in a single SSH command, (3) parallel `/dev/tcp` probes per host bounded by `sleep 5; kill $(jobs -p); wait`.

**Files**: `Views/Tools/NetworkCartographyView.xaml.cs`, `Views/Tools/PortScannerView.xaml.cs`, `Views/Tools/BannerGrabberView.xaml.cs`, `Views/Tools/FirewallTesterView.xaml.cs`, `Views/Tools/DefaultCredentialView.xaml.cs`

---

<a id="ssh-testenv-gateway-dropdown-empty"></a>
## 42. SSH - TestEnv Gateway Dropdown Empty After Import

**Symptom**: After importing `Heimdall-TestEnv` sessions, editing a tunneled SSH/SFTP/RDP session shows an empty gateway dropdown even though the imported profile has an `SshGatewayId`.

**Root cause**: `servers.testenv.json` contains server profiles, not `SshGatewayDto` entries. Heimdall stores SSH gateways in the runtime build's `config\settings.json` under `AppSettings.SshGateways`, while server profiles in `servers.json` only hold references to those gateway ids. If the active build configuration has no matching gateway in `settings.json`, the edit dialog has nothing to list and gateway-chain resolution cannot bind the referenced id.

This is easy to miss because the build output also has a `config` folder, but a Debug launch does not read settings from it: the app reads `settings.json` from its data root, `%LOCALAPPDATA%\Heimdall\` by default, or the `--data-dir` folder when Heimdall is started with that option.

**Solution**: Inject the TestEnv gateway into the exact runtime settings file used by the executable, then restart Heimdall:

```powershell
& 'G:\_Projects\Tests\Heimdall-TestEnv\scripts\Inject-Gateway.ps1' `
  -SettingsPath 'G:\_dev\SnapConnect\Heimdall\src\Heimdall.App\bin\Debug\net10.0-windows\config\settings.json'
```

Alternatively, create the gateway manually in Settings > SSH & SFTP > SSH gateways and save settings. External edits to `settings.json` are not live-reloaded; restart the app after running the script.

**Files**: `G:\_Projects\Tests\Heimdall-TestEnv\scripts\Inject-Gateway.ps1`, runtime `config\settings.json`

---

<a id="rdp-extendedsettings-dynamic-access"></a>
## 43. RDP - `IMsRdpExtendedSettings` Not Reachable via `dynamic` Property Access

**Symptom**: Code accessing `ax.ExtendedSettings` where `ax` is the AxHost-wrapped OCX throws a runtime binder error similar to:

```text
RuntimeBinderException: 'System.__ComObject' does not contain a definition for 'ExtendedSettings'
```

This can happen even on Windows 10/11 machines where `MsTscAx.MsTscAx.10` is registered.

**Root cause**: The AxHost wrapper's `System.__ComObject` IDispatch surface does not expose the `ExtendedSettings` property, even though the underlying RDP OCX supports `IMsRdpClient10` / `IMsRdpExtendedSettings` through vtable QueryInterface.

**Solution**:

1. Declare a typed interop interface:

```csharp
[ComImport]
[Guid("302D8188-0052-4807-806A-362B628F9AC5")]
internal interface IMsRdpExtendedSettings
{
    void put_Property(string name, object value);
}
```

2. Get the real OCX object from `AxHost.GetOcx()`.
3. Use direct QI via a CLR COM cast:

```csharp
var extendedSettings = ocx as IMsRdpExtendedSettings;
```

4. Keep an explicit `Marshal.QueryInterface` fallback with the same IID for diagnostics on unusual COM environments.

Do **not** use `IServiceProvider.QueryService` for this case. On `MsTscAx.MsTscAx.10`, it returns `E_NOINTERFACE` for sibling COM interfaces and is the wrong acquisition pattern.

**Key lesson**: For MsTscAx sibling COM interfaces, trust direct QueryInterface on the OCX, not the dynamic IDispatch surface exposed by the AxHost wrapper.

**Files**: `Heimdall.Rdp/ActiveX/ComInterfaces.cs`, `Heimdall.Rdp/ActiveX/RdpActiveXHost.cs`

---

<a id="ssh-host-key-unavailable-plink"></a>
## 44. SSH - Host Key Unavailable on Plink Fallback

**Symptom**: An SSH or tunneled session on the Plink fallback (agent forwarding enabled with Pageant running) fails before launching plink with a localized host-key-unavailable message.

**Root cause**: Heimdall could not resolve a host-key fingerprint through its own trust model. This can happen when there is no stored fingerprint and the `IPlinkHostKeyProbe` cannot parse a presented key, times out, or is unavailable. Heimdall deliberately refuses to fall back to PuTTY/Plink's registry cache because that would bypass the app's TOFU store.

**Solution**:

1. Start a normal interactive SSH/SFTP connection path that can complete the Heimdall host-key prompt, or import the key through `Settings > SSH & SFTP > Trusted host keys`.
2. Verify that the configured plink path is valid and that `PlinkHostKeyProbe` can execute it.
3. For tests, inject `IPlinkHostKeyProbe`; do not spawn `plink.exe` from unit tests.

**Key lesson**: `SshFailureCode.HostKeyUnavailable` means no trustworthy comparison could be made. It is not a mismatch; do not remap it to `HostKeyMismatch`.

**Files**: `Services/PlinkHostKeyDecider.cs`, `Services/IPlinkHostKeyProbe.cs`, `Services/TunnelService.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="ssh-sftp-host-key-mismatch-mid-session"></a>
## 45. SSH/SFTP - Host Key Mismatch Mid-Session

**Symptom**: An existing SSH/SFTP session disconnects and the UI shows a security warning instead of a generic reconnect prompt. SSH auto-reconnect does not start.

**Root cause**: A secondary connection or read-loop path observed `HostKeyRejectedException` after the session was already established. Heimdall routes this through typed security events so a possible MITM is not hidden behind "Disconnected".

**Solution**:

1. Treat the warning as a security event. Compare the presented fingerprint with an out-of-band trusted source.
2. If the host was legitimately re-keyed, update the trusted host key through the explicit trust UI.
3. Do not auto-reconnect or silently accept from this path.

**Key lesson**: `SshSessionSecurityEvent` and `HostKeyRotatedDuringUpload` are additive signals. Existing `Disconnected` events still fire for compatibility, but security UI must preserve the typed event.

**Files**: `SshSessionFailureDispatcher.cs`, `SshSessionSecurityEvent.cs`, `SftpBrowser.cs`, `SshShellSession.cs`, `RemoteFileEditor.cs`, `Views/EmbeddedSftpView.xaml.cs`, `Views/EmbeddedSshView.xaml.cs`

---

<a id="ftp-cleartext-credential-warning"></a>
## 46. FTP - Cleartext Credential Warning

**Symptom**: Connecting to FTP succeeds but the status area warns that the channel is cleartext.

**Root cause**: The profile uses FTP with `FtpUseSsl=false` and a non-empty username. In this mode, FTP transmits credentials without encryption.

**Solution**:

1. Prefer SFTP when the server supports SSH.
2. If FTP is required, enable FTPS (`FtpUseSsl=true`) and verify the server certificate path.
3. Leave anonymous cleartext FTP for public, non-sensitive endpoints only.

**Key lesson**: This is a non-blocking `ConnectionResult.Warning`, not a connection failure. It should route to status text rather than a modal so legacy FTP workflows remain possible.

**Files**: `Services/Handlers/FtpHandler.cs`, `Services/ProtocolSessionResults.cs`, `Services/ConnectionService.cs`, `Sftp/FtpBrowser.cs`

---

<a id="winrm-gateway-12152"></a>
## 47. WinRM Gateway - HTTP 12152 Invalid Server Response

**Symptom**: A WinRM profile routed through an SSH gateway fails with WinHTTP error `12152` ("the server returned an invalid or unrecognized response"). The Heimdall log shows the tunnel established cleanly; the error surfaces inside the PowerShell terminal.

**Root cause**: Environmental, not a Heimdall fault. A hand-built `plink` tunnel reproduces the failure outside Heimdall - the TCP forward opens (`TcpTestSucceeded: True`) but the HTTP/WinRM exchange is closed by the target service or an application-layer device on the `bastion → target` path. An RDP profile through the same bastion works, confirming the tunnel machinery is sound.

**Solution**: No code fix in Heimdall. Diagnose the environment path (bastion forwarding policy, target WinRM listener, intermediate IPS/proxy). Full isolation procedure and `plink` console reading grid: see [winrm-gateway-12152-diagnostic.md](winrm-gateway-12152-diagnostic.md).

**Files**: none (environmental).

---

<a id="keepassxc-credential-provider"></a>
## 48. KeePassXC Credential Provider - Common Gotchas

**Symptom**: The external credential provider returns nothing, reports "not found", or the Settings Test button fails when using KeePassXC.

**Root cause**: Almost always a configuration mismatch rather than a bug. The usual suspects:

- **`keepassxc-cli` is not installed or not found.** It must be on `PATH`, or installed at `C:\Program Files\KeePassXC\` (the bundle ships `keepassxc-cli.exe`). Install KeePassXC if it is missing.
- **The vault entry title does not match.** The lookup uses the per-profile "Vault entry name" and falls back to the server display name. The KeePassXC entry **title** must match that value exactly. This is the number one cause of "not found".
- **Wrong preset for the database type.** Pick the preset that matches the database: "KeePassXC (key file)" for password + key file, "KeePassXC (key file only)" for a key-file-only database (`--no-password`), or "KeePassXC" for a master-password-only database.
- **Unlock secret confusion.** The Unlock secret field is the database **master password**, fed to the tool over stdin. Leave it empty for key-file-only databases (the preset uses `--no-password` and never reads stdin).

**Solution**:

1. Confirm `keepassxc-cli --version` runs (PATH or the full install path).
2. Make the vault entry title equal the profile's "Vault entry name" (or display name).
3. Select the preset matching the database, and set the Key file path when the preset includes `{KeyFile}`.
4. Set the Unlock secret to the master password, or leave it empty for key-file-only databases.
5. Use the Settings Test button to confirm retrieval before connecting.

**Key lesson**: KeePassXC itself does not need to be running or unlocked - `keepassxc-cli` opens the `.kdbx` file directly using the master password and/or key file supplied by Heimdall.

**Files**: `Security/CommandCredentialProvider.cs`, `Security/CredentialProviderFactory.cs`, `Services/CredentialProviderPresetService.cs`, `ViewModels/SettingsViewModel.cs`

---

<a id="rdp-slow-server-cutoff"></a>
## 49. RDP Embedded - Session Cut Off Shortly After Connecting

**Symptom**: A server whose Windows session loads slower than usual is dropped by Heimdall shortly after it has already reported "Connected". The session is visibly up first, then cut on its own.

**Root cause**: Unconfirmed. Three candidates remain: a forced resize about ten seconds after connect, an exhausted auto-reconnect, or a premature credential cleanup. No log of a slow reproduction exists yet, which is why none of them has been ruled out.

**Solution**: None yet. What settles it is one clean capture covering the whole sequence, with the cutoff time noted by hand: see [repro/capture-rdp-slow-server-cutoff-log.md](repro/capture-rdp-slow-server-cutoff-log.md). The procedure is written for whoever can reproduce the failure, and one capture following it is enough to tell the three candidates apart.

**Files**: none until the cause is confirmed.

<a id="scheduled-task-connected-nothing"></a>
## 50. Scheduled Task - Ran But Connected Nothing

**Symptom**: The Scheduled tab shows a recent run for a task, no session was opened, and the log holds a line beginning with `Scheduled task '<name>' (serverId=<id>) connected nothing:`.

**Root cause**: The task matched no profile. The rest of the line says which of three cases it was: no profile carries the identifier the task records (the profile was deleted or re-created, and a profile with the same name is never assumed to be its replacement); the task records no identifier and no profile carries its name; or the task records no identifier and several profiles carry its name, so which one it means cannot be established. The last-run time is stamped before the task runs, which is why the tab shows a run.

**Solution**: Edit the task and point it at the profile you mean. A task saved from the current version records that profile's identifier and no longer depends on its name.

**Files**: `src/Heimdall.App/ViewModels/Scheduled/ScheduledTaskServerResolver.cs`, `src/Heimdall.App/ViewModels/Scheduled/ScheduledTasksViewModel.cs`

---

<a id="ssh-keyboard-interactive-unsupported-prompt"></a>
## 51. SSH - Server Asks an Interactive Question This Client Cannot Answer

**Symptom**: Connecting with a password fails with a message saying the server asked an interactive question this client cannot answer, naming the question (for example `Verification code:`).

**Root cause**: The server authenticates through keyboard-interactive and asks for a second factor, on a connection that cannot ask you: the file browser, gateways and the route test have no dialog for it (the embedded SSH terminal does, and asks you instead). On those paths Heimdall answers a round that asks a single question with the stored password unless that question names a one-time code (one-time, OTP, verification code, token, passcode, and their French, German and Spanish forms), and in a round that asks several it answers only the prompts that read as a password request. Once the server has accepted the `password` method as a first factor, the password is not offered again. Everything else is left empty and recorded; the refusal that follows an unanswered prompt is reported as that unanswered question (`SshFailureCode.KeyboardInteractiveUnsupportedPrompt`) rather than as a rejected password. Before the 2026-09-30 audit, a server whose only question was the second factor received the stored password as its answer, which spent one of the code's attempts; before this classification existed, the same refusal was blamed on the password.

**Solution**:

1. Open the session in the SSH terminal, which asks you the question in a dialog.
2. For the file browser or a gateway, authenticate with a key the server accepts without a challenge.
3. If the server is yours, exempt the client's source or account from the second factor, or enable public key authentication.

**Key lesson**: A password refusal reported after a keyboard-interactive round must be read together with what the round asked; the classifier does that from `SshConnectionParams.KeyboardInteractive`.

**Files**: `Heimdall.Ssh/SshConnectionFactory.cs` (`AnswerKeyboardInteractivePrompts`), `Heimdall.Ssh/FailureClassifier.cs`, `Heimdall.Ssh/KeyboardInteractiveObservation.cs`

---

<a id="tunnel-plink-fallback-forwarding-unsupported"></a>
## 52. Tunnel - Plink Fallback Refused for a SOCKS Proxy or Reverse Forward

**Symptom**: A tunneled session whose gateway sign-in was refused by the built-in SSH client fails with a message saying the Plink fallback cannot provide the SOCKS proxy or remote port forward the profile needs.

**Root cause**: The Plink fallback only opens a plain local forward (`-L`). A profile with `SocksProxyPort` or `RemoteBindPort` set used to get that plain forward and a reported success while the forward it needed did not exist; the fallback now refuses such a profile before launching plink.

**Solution**:

1. Fix the gateway sign-in for the built-in client (usually the agent or key the gateway expects), which serves every forwarding mode.
2. Or remove the SOCKS proxy / reverse forward from the profile if the session does not need it.

**Files**: `Services/TunnelService.cs` (`EstablishPlinkTunnelAsync`), `Heimdall.Ssh/Plink/PlinkTunnelRunner.cs`

---

<a id="update-did-not-apply"></a>
## 53. Update - The Banner Says the Update Did Not Apply

**Symptom**: After accepting an update, Heimdall comes back on the previous version and the banner reports that the update was not applied, was cancelled, or could not start because Heimdall was still running.

**Root cause**: The relauncher records the stage it reached before it stopped, and the next start reports it. The three most frequent causes, each with its own wording: the elevation prompt was declined (reported as a cancellation, not a failure); Heimdall had not exited within two minutes, so the relauncher refused to run the installer over a live process; or the installer itself reported an error. A copy the installer did not put in place (portable zip, MSI) is never offered an installer any more and is shown the release page instead.

**Solution**:

1. Read the relauncher transcript: `Heimdall_relaunch_<date>.log` in the log folder shown in the About panel. It names the stage and, for an installer error, the exit code.
2. If Heimdall was still running, close every window (detached session windows included) and try again; a session close prompt that stayed open is the usual reason.
3. If the copy is a portable zip or an MSI deployment, download the new archive or package from the release page.

**Files**: `Heimdall.Core/Updates/UpdateRelaunchScript.cs`, `Heimdall.Core/Updates/UpdateOutcomeClassifier.cs`, `Services/UpdateRelaunchOutcomeText.cs`

---

<a id="ssh-plink-terminal-width"></a>
## 54. SSH Terminal (Plink) - Long Lines Wrap at Column 80 or Overwrite the Prompt

**Symptom**: On a session that runs through the Plink fallback (agent forwarding enabled on the profile with Pageant running, or the retry after a refused sign-in), bash wraps at column 80 although the terminal is wider, and a long command line overwrites its own beginning.

**Root cause**: Windows plink takes the remote PTY size only from its configuration (`TermWidth`/`TermHeight`), never from a console, and never sends a window change. Heimdall carries the initial size in a temporary PuTTY saved session (`HKCU\Software\SimonTatham\PuTTY\Sessions\HeimdallPtySize-p<pid>-t<start time>-<guid>`) passed with `-load`. The name records the process that created it: when Heimdall starts it removes only the size sessions whose process has gone (same id and same start time), and those left by versions before the 2026-09-30 audit, which record no owner. Before that change, starting another copy of Heimdall (a portable one beside an installed one, for example) deleted a session the first copy had just created, before its plink had read it, and that launch opened at 80x24. When the registry refuses that session, the launch falls back to 80x24 and a warning `[PlinkSizeSession] Could not create the Plink size session` is written to the log. The launch also waits for the terminal page's first size report: `PlinkInitialSizeWaitMs` (default 3000 ms) is the base wait. When it ends with no report, the launch uses the size the previous terminal of the same pane showed, else the size the window last showed, else 80x24, and logs `SSH opening the PTY at the default 80x24: <reason>`. Plink cannot resize after launch, so while the terminal surface is still starting (WebView2 slow to start, which the log shows as a large `EnsureCoreWebView2Async returned after <n> ms`) the wait goes on, up to 30 seconds in total: the previous view's size is used at once, the window's size only after 10 seconds in total (so a real size that arrives a little late wins), and the wait ends at once when the page reports, when the surface fails or when the tab is closed. The log then says `SSH waited <n> ms for the terminal page's first size because its surface was still starting`, but only when the page did report its size; after a failure, a closed tab or the 30 seconds with no report, that line is not written. A tab whose surface never started (a background tab) does not wait longer, and the native OpenSSH path keeps the base wait because it can resize after launch. The page also no longer reports xterm's built-in 80x24 when it could not measure its cells: it reports once it can.

**Solution**:

1. Check the log. `at the reported <cols>x<rows>` followed by `[PlinkSizeSession] Created Plink size session ... carrying <cols>x<rows>` means the size was sent. `at the default 80x24: the terminal page did not report its size within ... ms` means the page did not report within the wait, extended or not; `EnsureCoreWebView2Async returned after <n> ms` and `terminal reported its first size ... ms after the surface initialisation started` give the real delays of the WebView2 start. For the warning above: if it is there, check that the current user can write under `HKCU\Software\SimonTatham\PuTTY\Sessions` (a policy or security product may block it).
2. Resize before connecting, not after: the size is taken once, at launch. Resizing the window after start cannot reach the remote PTY on this path, so the terminal keeps its grid at the launch columns and rows (blank area to the right and below when the pane is larger; a smaller font, then scrolling, when it is smaller) and a long command line stays on the rows the shell expects; reconnect to apply a new size, which is the size of the pane at that moment. The "Width fixed: N cols" badge in the header says exactly that. A session that retries through Plink after a failed embedded sign-in no longer raises it by itself: the pending SFTP panel is withdrawn first, so the terminal starts at the full tab width when the tab is displayed while it connects (a tab connecting in the background or in a minimised window can still start at the split width and show the badge: reconnect it once displayed; see entry 68).
3. Do not use `stty cols <n> rows <m>` in a session that runs through Plink: the terminal keeps its grid at the launch size, so a size set by hand makes the remote shell wrap at a width the screen does not show, which is the defect this behaviour prevents. Reconnect instead to get a session at the current size of the pane.

**Files**: `Services/Handlers/PlinkSizeSession.cs`, `Services/PlinkSizeSessionJanitor.cs`, `Heimdall.Ssh/Plink/PlinkSizeSessionNaming.cs`, `Services/Handlers/SshHandler.cs` (`ConnectSshViaPlinkAsync`, `BuildPipeModeArguments`), `Heimdall.Terminal/PipeModeSession.cs`

---

<a id="winrm-session-ends-at-sign-in"></a>
## 55. WinRM - The Session Ends as Soon as It Opens

**Symptom**: A WinRM tab prints a PowerShell error (access denied, a Kerberos or TrustedHosts error, WinHTTP `12152`, a host that cannot be reached), then `Process exited with code 1`, and offers to reconnect. After `exit` is typed in a working session, or when its connection drops, the tab ends the same way with code 0.

**Root cause**: By design since the 2026-09-30 audit. Both WinRM launches run PowerShell with `-NoExit`. When `Enter-PSSession` failed, or the remote session ended, PowerShell used to fall back to a prompt on the local machine, inside a tab titled with the remote host, where broadcast, the Command Library and macros then ran their commands locally. A global `prompt` function defined before `Enter-PSSession` now ends the host at the first local prompt: exit code 1 when the remote session was never entered, 0 once it was. WinRM never reconnects on its own after a process exit, so a refused sign-in cannot loop.

**Solution**:

1. Read the error printed above the end marker. It is PowerShell's own and names the cause; for WinHTTP `12152` through a gateway, see [47](#winrm-gateway-12152). When Heimdall recognizes the error it adds a localized explanation below it.
2. Through an SSH gateway no reachability check runs before the launch (it would only reach the local end of the tunnel), so an unreachable target shows here, as the `Enter-PSSession` error.
3. Under Constrained Language Mode the guard cannot end the host, and a local prompt still follows a failure. Close the tab instead of typing in it.

**Files**: `Services/WinRm/WinRmPowerShellLaunchBuilder.cs`, `Services/WinRm/WinRmCredentialBootstrap.cs`, `Services/WinRm/WinRmEarlyOutputDiagnostic.cs`, `Services/Handlers/WinRmHandler.cs`

---

<a id="winrm-execution-policy-refused"></a>
## 56. WinRM - The Execution Policy Refused the Sign-in Script

**Symptom**: A WinRM profile that uses a stored credential ends at once with "The PowerShell execution policy refused the WinRM sign-in script. Your organization may require signed scripts: use the current Windows identity for this host, or ask your administrator."

**Root cause**: Stored-credential mode runs a local sign-in script with `-ExecutionPolicy Bypass`. An execution policy enforced at machine or user policy scope (`AllSigned`, or `RemoteSigned` applied that way) overrides the command-line value, and the unsigned script is refused before it runs. Heimdall recognizes the refusal in PowerShell's early output, which names the `about_Execution_Policies` help topic untranslated in every host language. The current Windows identity mode runs no script and is not affected.

**Solution**:

1. Switch the profile to the current Windows identity (Kerberos) if the host accepts it.
2. Otherwise ask the administrator who sets the execution policy; Heimdall does not work around it.
3. `Get-ExecutionPolicy -List` in a local PowerShell shows which scope sets the policy.

**Files**: `Services/WinRm/WinRmEarlyOutputDiagnostic.cs`, `Services/WinRm/WinRmCredentialBootstrap.cs`, `Services/WinRm/WinRmPowerShellLaunchBuilder.cs`

---

<a id="ssh-unresponsive-host-timeout"></a>
## 57. SSH - A Host That Does Not Answer Fails After 15 Seconds

**Symptom**: An embedded SSH session to a host that is switched off or filtered reports a network timeout after about 15 seconds. Before the 2026-09-30 audit the same failure took two minutes.

**Root cause**: The embedded SSH path used the two-minute bound meant for answering a verification-code question as its connect timeout, and SSH.NET applies one timeout to every phase: the TCP connect, the banner, the key exchange and each authentication wait. The connect now keeps the normal 15-second bound until the server's host key has been received; the two minutes apply only to the authentication waits after that point, when a question can reach you.

**Solution**:

1. A timeout at 15 seconds means the host did not complete the key exchange: check the address, the port and the firewall.
2. A question that takes long to answer, such as a code read on another device, still has two minutes.

**Files**: `Heimdall.Ssh/SshConnectionFactory.cs` (`ConnectWithTransportBoundAsync`), `Heimdall.Ssh/SshConnectionParams.cs` (`AuthenticationTimeout`), `Heimdall.Ssh/SshShellSession.cs`, `Services/Handlers/SshHandler.cs`

---

<a id="upload-new-file-refused"></a>
## 58. FTP/SFTP - Uploading a New File Is Refused

**Symptom**: Uploading a file that does not exist on the server yet fails with "The upload could not be confirmed without replacing a file. Refresh the destination before retrying. Safe creation requires SFTP with a working SSH command channel; FTP cannot guarantee it." Over FTP and FTPS this happened to every new file from v2026.090801 on; over SFTP, on accounts restricted to `internal-sftp`, on Windows OpenSSH and behind SFTP gateways.

**Root cause**: Since v2026.090801 a new file is uploaded with no replacement consented to, and the only commit that honoured that was an `ln` command run over an extra SSH exec channel. FTP has no such channel, and restricted SFTP servers refuse exec. Fixed by the 2026-09-30 audit: each transport now commits a new file itself. SFTP uses the protocol version 3 rename, which fails on an existing name and needs no exec channel; FTP checks the name again just before the final move and refuses an occupied one.

**Solution**:

1. Update to a version that carries the fix.
2. If the message is now "The destination is now occupied and was not replaced", another client created that name during the upload: refresh the folder and retry with a new name or an explicit replacement choice.
3. Over FTP, a file created in the instant between that last check and the move can still be overwritten, because FTP has no command that prevents it. Use SFTP where that matters.

**Files**: `Heimdall.Sftp/SftpAtomicUpload.cs` (`CommitCreate`), `Heimdall.Sftp/FtpAtomicUpload.cs` (`CommitCreateAsync`), `Heimdall.Sftp/SftpBrowser.cs`, `Heimdall.Sftp/FtpBrowser.cs`

---

<a id="settings-save-greyed-or-refused"></a>
## 59. Settings - Save Is Greyed Out, or Refuses to Save

**Symptom**: Save settings cannot be clicked, Ctrl+S does nothing, or pressing Save shows a red banner instead of "Settings saved".

**Root cause**: Save is enabled only while edits are pending. A card marked "Saved immediately, not by Save" (Session tree, Application PIN, Master password, trusted host keys, trusted RDP certificates, trusted web and FTPS certificates) has already written its change, and the Git sync access token is written as soon as it is entered, so neither leaves anything for Save. A refusal means a value failed its check: a number that is not a whole number or is out of its range, or a resolution preset line that is not `WIDTHxHEIGHT` within 200 to 7680 by 200 to 4320.

**Solution**:

1. Nothing to do when Save is greyed out after a change on one of those cards: it is already saved.
2. On a refusal, read the banner: it names the first setting in error and counts the others. The focus is on the first field in error; its tooltip gives the reason. The red badge on each tab counts that tab's errors.
3. If a confirmation about TFTP or session transcripts was declined, nothing was written and the edits are still pending: press Save settings again and accept, or turn the option back off.

**Files**: `ViewModels/SettingsViewModel.cs`, `MainWindow.xaml`

---

<a id="settings-import-refused"></a>
## 60. Settings - An Imported Settings File Is Refused or Changes Nothing

**Symptom**: Import settings... says the file is not a Heimdall settings file, or that it holds the settings you already have; or the imported values disappear.

**Root cause**: Import reads only a file written by Export settings..., in a version this Heimdall can read. A file that matches the saved settings has nothing to change. An accepted import loads the values as pending edits: they are written only by Save settings, and Undo changes, Reset defaults or leaving the Settings tab with Discard drops them.

**Solution**:

1. Export again from the source computer with Export settings..., and import that file.
2. After the import, check the listed changes, starting with those under "Check these first", which decide what Heimdall runs on this computer and how it protects your connections and secrets, then press Save settings.
3. Secrets never travel in the file (master password, PIN, Git access token, credential provider unlock secret, SSH gateways): set them again on the new computer. Paths inside the user profile travel only when you agreed to include them at export.

**Files**: `ViewModels/Settings/SettingsTransfer.cs`, `ViewModels/SettingsViewModel.cs`

---

<a id="settings-restored-from-backup"></a>
## 61. Settings - "Configuration restored" at Startup

**Symptom**: At startup Heimdall shows "Configuration restored": `settings.json` or `servers.json` could not be read and was loaded from its last good copy, and changes saved after that copy was made may be missing.

**Root cause**: The named file is no longer readable JSON: empty, zeroed or cut short, typically after a power cut or a crash during a write. Every save of these files first keeps the document it replaces as `<name>.bak` beside it (only when that document is readable, so a damaged file never overwrites the good copy), and the load falls back to it. Before this, a damaged `settings.json` stopped startup and took the trusted host keys, the vault material and the HMAC key with it.

**Solution**:

1. Check the most recent changes: a session, gateway or setting saved just before the damage may be missing; add it again.
2. Nothing else is needed: the next save replaces the damaged file.
3. If startup fails with no such message, no usable `.bak` exists either; restore the file from a backup of your own.

**Files**: `Heimdall.Core/Configuration/ConfigManager.cs`, `Heimdall.Core/Security/SecureFileWriter.cs`, `App.xaml.cs`

---

<a id="tunnel-plink-exited-early"></a>
## 62. Tunnel - "Plink exited before opening the tunnel"

**Symptom**: A session that runs through a Plink tunnel fails at once with "Plink exited (code N) before opening the tunnel:" followed by a line from plink.

**Root cause**: plink stopped before it opened the forwarded port: the gateway refused the sign-in or the key, the key file or its passphrase was wrong, the gateway's host key did not match, or the gateway refused, reset or did not answer the connection. Heimdall now stops waiting as soon as plink has exited and quotes plink's own last line. Before, it waited out the whole port check (about 28 seconds) and then reported that plink did not open the forwarded port itself.

**Solution**:

1. Read the quoted line: it is plink's own description of the failure.
2. For a sign-in or key failure, check the gateway's account, key and passphrase; for a host key mismatch, do not accept the new key before checking why it changed (see the host key warning in the User Guide); for a refused or unanswered connection, check the gateway address, port and firewall.
3. When plink names no cause, or another process holds the port, the port check's own message is shown as before.

**Files**: `Heimdall.Ssh/Plink/PlinkTunnelRunner.cs`, `Heimdall.Ssh/Plink/PlinkStderrClassifier.cs`, `Heimdall.Ssh/Plink/PlinkProcessJob.cs`

---

<a id="vnc-credentials-required"></a>
## 63. VNC - The Server Asks for a Username or a Password

**Symptom**: A VNC tab ends the connection with "This VNC server asks for a username and a password" or "This VNC server asks for a password, and the profile has none", and offers to reconnect. Before, the tab stayed on Connecting.

**Root cause**: The server asked for credentials the session cannot give. Some servers want a username as well as a password: macOS Screen Sharing (Apple Remote Desktop authentication), VeNCrypt Plain, TightVNC's Unix login, UltraVNC's MS-Logon. Heimdall stores only a VNC password, never a VNC username. Other servers simply want a password the profile does not hold.

**Solution**:

1. For the password message, add the VNC password to the session (VNC Authentication in the session dialog) and reconnect.
2. For the username message, switch the server to plain VNC password authentication if you control it (on macOS, the Screen Sharing option that lets VNC viewers control the screen with a password), or use another client for that server.

**Files**: `Services/VncCredentialsPolicy.cs`, `Views/EmbeddedVncView.xaml.cs`, `Assets/vnc.html`

---

<a id="webview2-pointer-hidden-after-close"></a>
## 64. WebView2 - The Pointer Disappears When a Terminal Is Closed

**Symptom**: The pointer disappears while typing in an embedded terminal, and closing that tab leaves it invisible over the whole window, including the buttons that would close it. Clicks still land where they are aimed, so the application works, but nothing points at what it is about to click until the pointer moves back over another embedded view.

**Root cause**: Every embedded view is a WebView2, and Chromium hides the pointer while the user types when Windows asks for it, which the "Hide pointer while typing" setting of the Mouse control panel does by default. The pointer comes back only when a mouse event reaches the same window that hid it, and the browser hides it through a counter that belongs to its own thread, so nothing on Heimdall's side can restore it: closing the view that hid it removes the one thing that would have. The regression reached the WebView2 runtime in 152 and its own fix in 155, and the Fixed Version Runtime bundled with the Self-Contained edition does not update on its own.

**Solution**:

1. Every embedded view now starts with `--disable-features=HideCursorWhileTyping`: the pointer is never hidden while typing, so the state cannot be left behind, whatever runtime version the machine carries.
2. On an older build, update the WebView2 runtime to 155 or later, or turn the Windows setting off (Control Panel > Mouse > Pointer Options > Hide pointer while typing) and restart Heimdall.
3. A pointer already lost comes back as soon as it moves over another embedded view. The application needs no restart and no session is lost.

**Files**: `Services/WebView2Helper.cs`

---

<a id="ssh-too-many-authentication-failures"></a>
## 65. SSH - "Too many authentication failures"

**Symptom**: Connecting to a server fails with "Too many authentication failures", although the right key is loaded in Pageant or in the Windows OpenSSH Agent. The message says how many keys the agent offered when that number is known.

**Root cause**: The server limits how many sign-in attempts one connection may make (`MaxAuthTries` in `sshd_config`, 6 by default, often lowered to 3) and closes the connection when the limit is reached. Every key an agent offers that the server does not accept spends at least one attempt, and an RSA key spends up to three: Heimdall offers it as `rsa-sha2-512`, then `rsa-sha2-256`, then `ssh-rsa`, because servers differ on which of these they accept. Heimdall tries the first choice of every key before the second choice of any key, so a wrong RSA key at the head of the agent no longer uses up the budget before the later keys are tried, but an agent holding many keys can still reach the limit. A password or a key file stored on the session is tried before the agent and also counts against the limit.

**Solution**:

1. Load fewer keys in the agent: remove the keys the server does not know.
2. Name the one key the server accepts in the session dialog (the "Agent key" list on the SSH/SFTP credentials card). Only that key is offered, so the others spend no attempt. See [entry 66](#ssh-agent-key-not-loaded) if the connection is then refused because the key is not loaded.
3. Give the session its own key file in the session dialog, so the agent is not needed for that server.
4. If the server is yours, raise `MaxAuthTries` in `sshd_config` and reload `sshd`.
5. If the session also stores a password, check that it is the right one: a refused password spends at least one attempt before the agent keys are tried.

**Files**: `Heimdall.Ssh/Agents/SshAgentAlgorithmSource.cs`, `Heimdall.Ssh/SshConnectionFactory.cs` (`TryCreateAgentAuth`), `Heimdall.Ssh/FailureClassifier.cs`

---

<a id="ssh-agent-key-not-loaded"></a>
## 66. SSH - "The agent key chosen for this session ... is not loaded"

**Symptom**: Connecting an SSH or SFTP session fails at once, before any host key question or password prompt, with "The agent key chosen for this session (SHA256:...) is not loaded in any SSH agent Heimdall is set to use. Load it, or choose another key in the session's settings." The message names the fingerprint of the key the session asks for. The same message appears on the SFTP side panel of the session.

When the key is named by a gateway, the message is "The agent key chosen for this gateway (SHA256:...) is not loaded in any SSH agent Heimdall is set to use. Load it, or choose another key in the gateway's settings." It appears for a session, a tunnel or most network tools that go through that gateway, and the key is then chosen in the gateway dialog, not in the session dialog. For a session or a tunnel, the gateway's host key can be checked before this refusal, and in a chain the earlier gateways can have signed in first. With a single gateway, a tool only looks at the stored host key; in a chain, it also connects to the earlier gateways first.

**Root cause**: The session names one agent key (the "Agent key" list in the session dialog) and Heimdall found no key with that fingerprint. It does not fall back to the other keys of the agent, because the point of the choice is to offer that key only. The usual causes are:

- The key is not loaded: the agent was restarted, the machine was rebooted, or the key was never added.
- The agent that holds the key is not one Heimdall is set to use. The choice is made in `Settings > SSH & SFTP > Connection > SSH agent preference`.
- The agent did not answer within the short wait Heimdall allows before it dials, so the key was treated as not loaded. Try again.
- The configuration was copied from another machine as a whole file: the key was chosen from the agent of that machine. An import never sets the choice, but a copied settings file can carry it.
- The stored fingerprint was edited by hand and is not of the form `SHA256:` followed by 43 characters.

**Solution**:

1. Load the key in the agent (Pageant: Add Key; Windows OpenSSH Agent: `ssh-add`), then connect again.
2. Check `Settings > SSH & SFTP > Connection > SSH agent preference` and make sure the agent that holds the key is allowed.
3. Open the session in the session dialog and look at the "Agent key" list. A saved key that is not loaded stays listed as "Not loaded now: ...". Pick the key you want, or "Any key (default)" to offer every key of the agent again.
4. If the server closes connections after a few attempts, see [entry 65](#ssh-too-many-authentication-failures): naming the key is the remedy, and it needs the key to be loaded.

**Files**: `Services/Handlers/SshAgentKeyPreflight.cs`, `Services/Handlers/SshHandler.cs`, `Services/Handlers/SftpHandler.cs`, `Heimdall.Ssh/SshConnectionFactory.cs` (`ResolveChosenAgentKey`), `Heimdall.Ssh/Agents/SshAgentRegistry.cs` (`FindIdentity`)

---

<a id="ssh-agent-key-plink-refused"></a>
## 67. SSH - A Session With a Chosen Agent Key Is Refused on the Plink Path

**Symptom**: A session that names one agent key fails to open and the message is one of these:

- "The agent key chosen for this session (SHA256:...) is not loaded in Pageant, which this connection needs. Load it in Pageant, or choose another key in the session's settings."
- "The agent key chosen for this session (SHA256:...) is of a type Plink cannot be limited to, and this connection goes through Plink. Turn off agent forwarding, or choose another key."
- "This session names one agent key and also a key file, and this connection goes through Plink, which takes only one of the two. Remove the key file, clear the chosen agent key, or turn off agent forwarding."
- "This session names one agent key, and the Plink program in use is not the one shipped with Heimdall, so it cannot be trusted to offer only that key. Use the bundled Plink, or clear the chosen agent key."
- "This session names one agent key, and the program used for this connection cannot be limited to it. Switch the session to the embedded terminal, or clear the chosen key."

**Root cause**: Plink is used when agent forwarding is on (it forwards Pageant) and as the retry after a failure of the embedded client. Plink can only reach Pageant, and Heimdall limits it to the chosen key by handing it that key's public half through `-i`. It refuses to start when it cannot guarantee that only that key is offered, rather than offering every key of Pageant:

- The key is in the Windows OpenSSH Agent but not in Pageant.
- The key is a type Plink cannot read from a public key file, such as a hardware "sk" key. Among certificates, only an Ed25519 certificate is accepted on the Plink path.
- The session also has a key file: Plink takes one `-i` only.
- The Plink in use is not the build shipped with Heimdall (a different `plink.exe` path in `Settings > SSH & SFTP`).
- The session is set to external PuTTY, which cannot be told which agent key to use.

After a failure of the embedded client, the retry through Plink is simply skipped when Plink cannot be limited to the chosen key, and the embedded client's own error is shown. A gateway that names an agent key is never retried through Plink, so a gateway that names a key and refuses it is no longer reached by a Kerberos sign-in of Plink; set the gateway back to "Any key (default)" for that.

**Solution**:

1. Load the key in Pageant, or turn off agent forwarding so the embedded client is used.
2. For a key type Plink cannot be limited to, turn off agent forwarding or choose another key.
3. Remove the key file from the session, or clear the chosen agent key.
4. Point `Path to plink.exe` back to the Plink shipped with Heimdall (or reset the field to its default), or clear the chosen agent key.
5. For external PuTTY, switch the session to the embedded terminal, or clear the chosen key.

**Files**: `Services/Handlers/SshAgentKeyPreflight.cs` (`RefusalForPlink`), `Services/Handlers/SshHandler.cs`

---

<a id="ssh-plink-kerberos-pageant"></a>
## 68. SSH - Signing in with Kerberos or a Pageant Key Through Plink

**Symptom**: One of these:

- A session with a user name, no stored password and no key file shows "SSH password required" although your Windows sign-in (Kerberos) or a Pageant key would be enough.
- On an older version, answering that prompt with nothing ends with "Connection was cancelled", unless Pageant holds a key.
- The terminal shows "This connection was started without a password, for Kerberos or a Pageant key. If the server refused the sign-in, connect again and type your password, or store it in the session."

**Root cause**: The prompt appears when the connection goes through Plink: after the embedded client failed to authenticate, or with agent forwarding and Pageant. The prompt always says "Leave it empty to sign in with Kerberos (your Windows sign-in) or a key held by Pageant." Plink always runs in batch mode (`-batch`), and an empty answer launches it with no password file. Plink then tries Kerberos (GSSAPI through Windows SSPI) and the keys of Pageant (with an agent key chosen on the session, only that key is offered). No password is written to disk and none is sent to the server. Batch mode makes Plink exit at once ("FATAL ERROR: Cannot answer interactive prompts in batch mode") when the server accepts neither; without it Plink would wait forever on a prompt that is shown nowhere, and the terminal would stay blank. The failure line above is Heimdall's explanation of that exit. Before this behavior, an empty answer cancelled the connection unless Pageant held a key, so a Kerberos user had to type a dummy password.

**Solution**:

1. For Kerberos or a Pageant key, leave the prompt empty and confirm.
2. If the server refused the sign-in (the failure line above), connect again and type your password, or store it in the session.
3. Cancel still cancels, and a typed password behaves as before.

**Limits**:

- A server that asks a second factor (keyboard-interactive) after Kerberos is not supported with an empty answer: Plink runs in batch mode and cannot answer it.
- On the Plink path, a second factor, a key passphrase or a new password cannot be answered whatever the credentials, because Plink always runs in batch mode. The sign-in ends at once as "Authentication failed." with the sentence "The server asked for more than Heimdall can answer for this session (a second factor, a key passphrase or a new password), so the sign-in was stopped." A wrong stored password and a refused key end the same way, with their own reason. A real one-time-code prompt was not measured.
- The embedded client and the SFTP side panel do not do Kerberos, and the panel cannot ask for a password or a one-time code either: it uses the same embedded client and the same credentials. So when the retry through Plink starts, Heimdall withdraws the SFTP side panel that "Auto-open SFTP panel on SSH connection" had put in the tab (it is not opened), and, when the tab is displayed, the terminal takes the full width of the tab before Plink starts: no "Width fixed" badge. A tab that connects in the background (bulk connect, sessions restored at startup, or after switching to another tab before the retry starts) or in a minimised window is not laid out again: the session can still start at the width of the split and show the badge. Reconnect it once the tab is displayed to apply the full width. Once connected, the status bar says that the SFTP panel was not opened because the embedded client could not sign in to this server. Sessions that go through Plink only because of agent forwarding with Pageant keep their SFTP panel, which signs in with the agent. An SFTP session can still be opened by hand, in its own tab or split beside the terminal; with Kerberos it cannot sign in either. Splitting the tab by hand makes the terminal pane narrower than the width Plink started with, so the "Width fixed: N cols" badge appears: reconnect to apply the new width.
- A session with no user name is still refused before the prompt: set a user name in the session.

**Files**: `Services/Handlers/SshHandler.cs`, `Views/EmbeddedSshView.xaml.cs`, `Services/TerminalReconnectPolicy.cs`

---

<a id="antivirus-flags-heimdall"></a>
## 69. Antivirus - Heimdall Is Reported as a Threat

**Symptom**: Windows Defender or another antivirus reports a Heimdall file, puts it in quarantine, and Heimdall no longer starts or disappears.

**Root cause**: not established. We have not been able to reproduce such a detection. A likely explanation is that Heimdall releases are not code-signed yet (see [CODE-SIGNING-POLICY.md](CODE-SIGNING-POLICY.md)) and that few machines have seen a new version, which can make an antivirus suspicious. With Microsoft Defender, a detection name that ends in `!ml` is generally understood to come from machine learning rather than from a known signature. It can be a false positive, but the name does not prove it: check the file first.

**Solution**:

1. Leave the reported file in quarantine. Note the detection name and the name of that file. In Windows: `Windows Security > Virus & threat protection > Protection history`.
2. Check that your download is the published one. Take the installer, zip or MSI you installed from. If you no longer have it, download the same version again from the [Releases](https://github.com/VBlackJack/Heimdall/releases) page: this checks the new file, not the one you installed. Then run this in PowerShell, replacing the file name with yours (and the folder, if the file is not in Downloads):

   ```powershell
   Get-FileHash "$HOME\Downloads\Heimdall_2026.121101_Standard_Setup.exe" -Algorithm SHA256
   ```

   If the antivirus blocks or removes the file, do not turn the antivirus off and do not install that file: it has not been checked. Tell us in an [issue](https://github.com/VBlackJack/Heimdall/issues), with the details listed in step 5, and stop there.
3. Compare the result with the line for exactly the same file name in `SHA256SUMS.txt`, published with each release. Upper or lower case does not matter.
4. If the two values differ, do not run the file. Delete it and download it again from the Releases page: an incomplete download is one possible cause. If they still differ, use the private report described in [SECURITY.md](SECURITY.md).

   If you had already run or installed a file that does not match, treat the machine as possibly compromised, even if a new download matches. Stop using Heimdall on it, run a full antivirus scan, change from another machine the passwords and keys you had saved in Heimdall, and send us the private report. On a managed machine, tell your administrator at once.
5. If they match, the file you checked is the one we published. This says nothing about the copy already on your machine: do not restore that copy from quarantine. Tell us in an [issue](https://github.com/VBlackJack/Heimdall/issues) the Heimdall version, the edition, the antivirus, the detection name and the name of the reported file. Leave out the full path: it can contain your Windows account name. You can also report a false positive to Microsoft: [submit a file for analysis](https://www.microsoft.com/en-us/wdsi/filesubmission). Microsoft asks for the reported file itself, not the installer; if you do not have it, the issue is enough.
6. To use Heimdall again, update the antivirus definitions, scan the file you checked, then install again from it (or unzip it again). Your sessions and settings are kept outside the program folder. If the antivirus still reports it, stop there, do not force it, and tell us in the issue. On a managed machine, ask your administrator first.

**What to avoid**: do not add an antivirus exclusion for the Heimdall folder, however you installed it. By default, the installer puts Heimdall in a folder that any program running under your account can write to, so the exclusion would also cover whatever else is put there.

**Limits**: the checksums cover the files of the Releases page, not each file inside them, so they cannot be used to check `Heimdall.dll` or `Heimdall.exe` once installed. A match proves that the download is the published file. It is not an antivirus scan, and because `SHA256SUMS.txt` is on the same page as the files, it would not reveal a problem with the release itself.

---

<a id="ftp-name-refused"></a>
## 70. FTP - "Refused: the name ... cannot be sent to the FTP server unchanged"

**Symptom**: Over FTP or FTPS, a delete, rename, move, upload, download, new folder or the opening of a folder is refused with "Refused: the name "..." cannot be sent to the FTP server unchanged. Trying again will not help: change the name, on the server if the entry is already there." A delete can also be refused with "Refused: the server lists the name "..." more than once (names that differ only by spaces look alike)."

**Root cause**: The FTP client library changes some paths before it sends them (a space at the end of a name, a backslash) and rejects others (a path that contains `%`, `;`, `|`, `..` or a text direction mark). Versions up to v2026.121401 could act on another file (`notes.txt` when you chose the same name with a space at the end), or stop in the middle of a folder. Heimdall now checks the whole path first, so everything inside a folder with such a name is refused too. Opening is the exception: a folder below one whose name ends in a space still opens. Versions up to v2026.122301 did not check the opening of a folder and could show another one. This can still happen on a server without MLSD: a folder whose name ends in a space is shown there without that space, so opening it asks for the name without the space and can show another folder.

On a server that does not announce UTF8, the library also sends every character outside ASCII as `?`. Versions up to v2026.122301 could then act on `?.txt` when the name was `é.txt`. Heimdall now refuses these names there. Servers that announce UTF8 accept them.

**Solution**:

1. If the entry is on the server, rename it with another tool: Heimdall cannot rename it over FTP.
2. If you are uploading, rename the local file and start the batch again. The batch stopped at that file, and the files sent before it are on the server. When the name is that of a folder with files in it, the batch is refused before anything is sent.
3. If the server also offers SFTP, use an SFTP session. It accepts these names, except a backslash, which Heimdall does not show.
4. When a name is listed twice, rename one of the two entries on the server, then delete.
5. For an accented name, turn on UTF8 in the FTP server's settings if it has that option, then reconnect. Without it, accented names already on the server are listed with `?` or `??` in place of each accented letter and Heimdall cannot reach them.
6. If you typed the path or opened a bookmark, write the path with `/`: `/pub`, not `\pub`. A bookmark saved with a backslash cannot be edited: remove it, open the folder with the right path, then add it again.

**Files**: `Heimdall.Sftp/FtpBrowser.cs` (`ThrowIfRewritten`, `SurvivesEncoding`, `ReadCheckedChildrenAsync`), `Heimdall.Sftp/RemoteNameRefusedException.cs`

---

<a id="terminal-copy-on-select-changed"></a>
## 71. Terminal - Selecting Text No Longer Copies It, or Ctrl+C Copies Instead of Interrupting

**Symptom**: After an update, selecting text in a terminal copies nothing. Or a right-click copies when you expected a paste, or Ctrl+C does not stop the running program.

**Root cause**: The default changed. A selection you made that is still visible is now copied by right-click or Ctrl+C, then cleared. Without such a selection, right-click pastes and Ctrl+C interrupts.

**Solution**:

1. To interrupt while text is selected, press Ctrl+C twice: the first press copies and clears the selection.
2. To get the previous behaviour back, turn on **Copy text as soon as it is selected** in `Settings > Terminal`, save the settings, then open the terminal again.

---

<a id="ssh-host-certificate-refused"></a>
## 72. SSH - "The server host certificate is invalid, expired, or does not match the hostname"

**Symptom**: A session, a tunnel or a tool that used to connect is refused with "The server host certificate is invalid, expired, or does not match the hostname for a trusted certificate authority. The connection was blocked."

**Root cause**: The server presents a host certificate signed by a certificate authority you trust in Heimdall (`@cert-authority`), and the certificate is expired, not yet valid, or issued for another name. This check applies to every connection, even when the host key is already trusted. The usual case is a session set to an IP address while the certificate lists only the full name of the host.

**Solution**:

1. Put the name written in the certificate in the session, instead of the IP address or a short name.
2. Otherwise, ask the server's administrator to renew the certificate or to add the address to its names (`ssh-keygen -L -f <certificate>` shows them).
3. If this authority should not vouch for this host, remove its rule in `Settings > SSH & SFTP > Trusted host keys` and, if needed, add it again with a narrower host pattern.

A still valid certificate that lists only a matching pattern (`*.example.com`) or no name is not refused: the stored key or the prompt decides.

---

<a id="ssh-agent-sign-timeout"></a>
## 73. SSH - "The SSH agent did not answer the signing request in time"

**Symptom**: A connection or a tunnel fails after about 30 seconds with "The SSH agent did not answer the signing request in time. Check for a confirmation window of the agent, then try again."

**Root cause**: The agent received the request and never answered. It is usually waiting for you: a confirmation window hidden behind another one, a PIN, or a touch on a hardware key. Heimdall waits 30 seconds, then gives up. A tunnel set to reconnect automatically stops there.

**Solution**:

1. Look for the window of the agent (Pageant or the hardware key software), answer it, then connect again.
2. For a tunnel, use **Reconnect tunnel** on its row.
3. If no window appears, restart the agent and load the key again.

---

<a id="ssh-old-private-key-refused"></a>
## 74. SSH - OpenSSH Refuses a Private Key Generated by an Older Heimdall

**Symptom**: `ssh`, `ssh-keygen` or `ssh-add` refuses a private key file in OpenSSH format created by Heimdall (key generator or guided rotation), although Heimdall's built-in client connects with it.

**Root cause**: Older versions wrote the file without a line break after its last line, and OpenSSH requires one. Keys generated now have it; existing files are not changed.

**Solution**: Run this once in PowerShell, with the full path of the private key:

```powershell
[IO.File]::AppendAllText("C:\path\to\private_key", "`n")
```

A text editor works only if it adds a Unix line break (LF): OpenSSH also refuses the file with a Windows one (CRLF). You can also rotate the key.

---

<a id="rdp-external-launch-in-flight"></a>
## 75. RDP External - "A launch to this host ... is still in progress"

**Symptom**: A session in External mode (mstsc.exe) does not open, and Heimdall says "A launch to this host with the same account but another password is still in progress. Retry in a few seconds." or "A launch to this host with another account is still in progress. Retry in a few seconds."

**Root cause**: Another external session to the same address was launched just before. Windows keeps one password per address, without the port, so two machines behind one address share it. Heimdall refuses the second launch until the first password is removed, instead of sending that password to the second machine. Nothing starts again by itself. By default this takes 10 seconds after the first launch.

**Solution**:

1. Wait about ten seconds, then connect again.
2. With **Connect all**, the refused session is only counted among the failures: connect it again on its own.
3. If you often open both together, use the Embedded mode for one of them, or give each machine its own name (two DNS names for the same address). If the certificate of the machine does not carry that name, mstsc.exe can show a warning, or refuse the connection when strict server authentication is on.

The delay is in `Settings > RDP > Behavior`, in the closed section **Advanced timeouts**: **.rdp file and credential cleanup delay (external mode)**. A shorter delay leaves mstsc.exe less time to read the password.

A session with no stored password is never refused: mstsc.exe asks for the password, unless you saved one in Windows for this address or a policy signs you in.
