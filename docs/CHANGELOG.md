<!--
  Copyright 2026 Julien Bombled

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0
-->

# Changelog

All notable changes to Heimdall are documented in this file.

## 2027-01-01: The remaining findings of the full review

Only the fixes are listed here; no new feature is added. They come from the full review of 2026-12-31.

### Lock, vault and Windows Hello

- A lock that fired while the session, gateway or bulk password dialog was open left the form readable over the locked workspace with no way to unlock, and the dialog now hides the form and asks for the master password itself.
- Saving a session or gateway with a newly typed password after the workspace locked raised an unhandled error and lost the form, and the dialog now stays open with its fields and says the workspace is locked.
- A recording player left open stayed usable above the lock screen, and it now closes when the workspace locks.
- A failed attempt to enable or disable Windows Hello unlock was immediately replaced by the 'available' status, and Settings now says that the change failed.
- A failed Windows Hello re-enrolment after a master password unlock disappeared with the unlock screen, and it is now reported once the workspace is unlocked.
- An unlock that failed because a data file could not be read or written was reported as a wrong password, and it now says the data files are the problem.
- A PC that slept longer than the auto-lock delay could wake unlocked, and the idle check now also locks after such a gap (hardening, not yet reproduced on a real sleep).
- A workspace lock during an SSH key rotation made the profile save fail after the new key was already on the server, and the rotation now completes the save.

### Connections, tabs and panes

- When you split a pane or reconnected one pane of a split, the external vault and the remembered shared-session passwords were not used; they are now, without any extra password question.
- When a split connection attempt threw an error, the new pane stayed on Connecting for good; it now shows the failure with Reconnect and Close.
- When you typed in a detached window with broadcast on Current tab, the text went to the terminals of the main window's selected tab; it now stays with the tab you type in.
- When you closed a tunnel used by a session in a detached window, you were not warned; the session is now counted and the confirmation asked.
- When you detached an SSH tab that was still connecting, its window stayed on connecting and closing it later cut the real session; the connection now arrives in the detached window.
- When you clicked Edit profile in a detached quick-connect window, you got 'Session not found in the inventory'; the session dialog now opens.
- When you renamed a tab, close prompts and Merge with lists still showed the profile name; they now show your name.
- When the view of a quick connection could not be created, the live connection was left behind a tab stuck on Connecting; it is now closed and the error is reported.
- When you quit with sessions in detached windows, they were left out of the sessions offered for restore; they are now handed back before the window closes.
- When you rotated an SSH key, the updated rows lost their gateway badge, route and project until a reload; they now keep them.
- When a scheduled connection came due while the workspace was locked, it failed with a modal error and was not retried; it now runs after you unlock, a scheduled failure is reported without a dialog, and when several ran the last status line names those that failed.
- When a session dropped or reconnected while you were typing somewhere else, its overlay or surface could take the keyboard; it now leaves the keyboard where you are typing.
- When a Citrix session ended, its tab still showed it as connected; the tab now shows it as disconnected, and shows it as connected again, in the session list too, if the application window appears afterwards.
- When the process behind the VNC viewer crashed, the tab stayed as if connected; the session now ends, says the viewer stopped and offers to reconnect, without uncovering the dead viewer, and a crash while still connecting is reported as a failed connection.
- When a credential prompt had no recognised confirmation button, autofill pressed another button; it now presses nothing and asks you to finish the sign-in by hand.
- When the confirmation button of a credential prompt was not yet enabled, autofill could report the saved password as sent although nothing was submitted; it now waits a few seconds without writing the password again or taking the focus, presses the button only if you touched neither keyboard nor mouse in the meantime, and otherwise leaves the prompt to you.
- When you declined a split or a pane reconnection, an earlier vault error could be shown instead of the message about your refusal; the right message now stays.
- When quitting was blocked by a tab you had renamed, the message used its old name; it now uses the title of the tab.
- Internal: the log source guard now also refuses a user name or a domain in any log call.
- When the SSH tunnel under an RDP session was lost, the session could keep retrying a closed local port; once the loss is detected the retries stop and the message says the tunnel was lost.
- After leaving full screen, the session tabs stayed glued to the top and left edges until a restart; they now get their usual spacing back.
- On the Tunnels page, the State column showed English code names in every language; it now uses the same translated words as the status mark, and screen readers announce them.
- Closing Heimdall while in full screen made it start maximized next time even if the window had a normal size before; it now keeps the state from before full screen.
- The About page showed the session and gateway counts read at startup; they are now read again each time the page is opened.
- A split resized with the arrow keys went back to its previous size after a tab change; the new size is now kept and remembered, as with the mouse.
- In full screen with a single session, the row of folder headers stayed above the session; it is now hidden with the tab strip and comes back on exit.
- A tunnel that was reconnecting showed the red Interrupted mark; it now shows the Reconnecting mark, and screen readers announce it as such.

### SSH and gateways

- A key or temporary file path containing a dollar sign or a backtick, or located on a network share, no longer reaches Plink altered, so sign-in no longer fails for a key kept on a share.
- The SSH keep-alive interval now applies to terminals and gateway tunnels that run through Plink, which previously sent no keep-alive.
- Cancelling while Heimdall reads a host key through Plink now cancels the connection instead of showing a host key error.
- A server that cannot be reached through Plink or PuTTY is now named with its port, instead of being reported as an unverifiable gateway host key.
- The startup command hint now says that Native OpenSSH runs the command in place of the shell, and how to keep the session open.
- In Native OpenSSH and external PuTTY modes, the profile editor now says the saved password cannot be sent, the hint follows a switch between SSH and SFTP, and a missing vault entry no longer warns or skips the server.
- A Plink or PuTTY launch of a profile with an SSH user certificate now says that the certificate is not sent.
- An IPv6 target written with brackets now connects through an SSH gateway instead of opening a tunnel that carries nothing.
- An exported ssh_config now keeps the two leading backslashes of a key path on a network share.
- The server health panel now says a metric is not available, with its bar greyed out, instead of showing it as zero.
- The gateway route test now leaves a gateway 2 minutes to sign you in, so a key waiting for confirmation is no longer reported as a network timeout, and an unreachable destination still ends the test after about 15 seconds.

### Terminal

- When you pasted a large block into an SSH terminal whose server was slow to accept it, every tab of Heimdall froze; input is now sent in order in the background, and the terminal says when some of it could not be sent.
- When a terminal received a very large output, for example in a hidden tab, the newest lines could be silently lost; the oldest waiting output is now dropped instead and the terminal says so.
- With highlighting rules on, text the program had coloured could lose its colour partway through; the program's colours are now kept.
- After a disk write failure, a session transcript could show lines out of order or lose them; the lines are now kept and written in order.
- When you stopped a macro recording that saved nothing, the status bar still said it was recording; it now says why nothing was saved.
- Pressing Ctrl+Shift+S on a terminal, remote desktop or web console copied an image without its content, and only one pane of a split tab; the whole session area is now copied.
- Prompt marks, Ctrl+Shift+Up and Ctrl+Shift+Down, the duration of a long command, and "Copy last command output" never worked, because the terminal page registered them in a place the terminal library does not have; they work now, with a shell that emits OSC 133.
- The directory reported by the shell (OSC 7) was never received for the same reason: following the SSH directory and the drop target now use it. Only the SFTP pane of the same profile follows, and only when the directory changes.
- The opt-in clipboard write from a server (OSC 52) never ran either; it now works when you allow it. Turning it off applies to open sessions at once, it is refused while the workspace is locked, and limited to one per second.
- A directory reported by a server is validated before use, and the upload confirmation spells out any hidden character in it.
- When a transcript had dropped output, the note about it could come after the closing line, or the closing line could be lost; both are now written, in order.

### Files and FTPS

- Connecting to an FTPS server whose certificate had expired or could not be overridden offered to trust it, and every later connection was then refused; Heimdall now refuses it at the first connection, stores nothing and says why, with the validity dates when the certificate is outside them.
- Opening in the integrated editor a remote file whose name holds a character Windows forbids failed; the local working copy now gets a cleaned name and the remote name is unchanged.
- Declining the offer to download a binary file left the file pane on "Loading..."; it now shows "Ready".
- Replacing many files of one SFTP folder listed that folder twice for each file; the first check now reads it once for the whole batch, which halves the listings.
- When a folder delete failed on a locked or read-only file, the local pane only said the folder could not be deleted; it now also says the rest of its content may already be deleted.
- After a folder failed to load, a screen reader announced the local pane's error with the same priority as an item count; errors in that status bar, and in the remote file view, are now announced as assertive.
- When the clipboard was busy, Copy in the local pane failed silently and the next Paste used older files; the status line now says the files were not copied.
- Pasting files from a share or drive that had become unreachable did nothing and said nothing; the missing items are now named.
- Files cut in Explorer and pasted into the local pane were silently copied; they are still copied, and the status line now says the originals were left in place.
- Replacing a file with a copy that failed half way destroyed the previous version; the previous version is now kept until the new copy is complete and in place. If neither can be put in place, the error names where both are; if the previous version cannot be removed, for example a running program, the pane says under which name it was kept.
- A large paste into the local pane showed no progress and could not be stopped; the pane now shows that it is copying, offers Cancel, refuses a second paste, and asks before quitting while a copy runs. If that exit does not complete, the pane says how many files were copied.

### Command palette and recipes

- Typing a host name such as nas in the palette often showed only command snippets and tools; SSH and RDP are now offered right after the matches on a name, and looser matches follow under Other matches.
- After connecting to a typed host over RDP, the palette still proposed SSH first; it now proposes the protocol last used for that host.
- Opening the palette decoded the whole command library on the interface thread; that work now runs in the background, and the row you selected stays selected when it arrives.
- Opening a recipe saved in the session tree without a host, or needing a port, asked you to select a session, which could not help; it now says what to do.
- A recipe whose program printed an empty line before its CSV header showed a single column and lost the other values; the header is now read correctly.
- A single JSON object from a recipe showed accents, apostrophes and plus signs as \u codes; they are now shown as printed.
- A quoted CSV cell containing a line break was cut into two wrong rows; it now stays one cell.
- When the list of imported recipes could not be read, Settings said no recipe was imported and an import blamed the disk; Settings now says the list could not be read.
- Importing a recipe file that repeats a slow-pattern field many times kept the import busy for a very long time; each value is now checked once.
- When a recipe output was cut, a screen reader heard only that the run succeeded; the warning is now announced.
- Importing a recipe with an invalid pattern on a field with a default showed the unexpected error window; it is now refused with the reason.

### Command library

- Command library: the new option field of a template is written only when it is set, so an older Heimdall sharing the same repository can read the files again.
- Command library: a pull that follows a stopped export starts from a clean managed copy. Before, it failed on the leftover files every time.
- Command library: a pull conflict obeys the push option and the message says that the remote version was taken. Before, the changes could be pushed with push turned off.
- Command library: a login written in the repository URL is the one sent with the token. Before, the author name was sent.
- Command library: a Git sync URL or branch with stray spaces is saved as it was tested. Before, the sync used a different value.
- Command library: an imported copy of a shipped action no longer stops later updates of the shipped catalogue; your copy is kept and the rest is refreshed.
- Command library: a list accepts up to 10 examples and the dialog states its limits while it is open. Before, duplicating some shipped commands was refused after the dialog had closed, and the edits were lost.
- Command library: exporting the current filter in French or Spanish writes the stored English text. Before, it wrote the translation over it.
- Opening a large command library or the palette built a row for every command; the grouped lists now create rows as they scroll into view.
- A damaged or locked command library database, or an unreadable command file or folder, stopped Heimdall from starting; Heimdall now starts, and says when the library is unavailable, including when the damage is found while the shipped commands are being updated.
- A command file that could be read only once during startup could drop its shipped command until the next catalogue change; each file is now read once.

### Import, export and trust

- Importing a connection that asked for microphone redirection used to leave the microphone on; every import now turns it off and lists it in the import summary.
- Importing from mRemoteNG or RDCMan used to put user@domain in the login of SSH, SFTP, Telnet and web sessions; the login is now bare and the domain goes only to the RDP domain field (profiles already imported are not rewritten).
- When Heimdall stayed open past midnight, it kept writing to the previous day's log file; it now starts the current day's file.
- A JSON file with two entries sharing an identifier used to import only one of them; both are now imported.
- Choosing Replace for several imported rows with the same name used to keep only the last one; each row of the file is now kept.
- The log of an .rdp import used to record the renamed profile name and whether a saved password was present; it records neither now.
- The column headers of the session and known_hosts import previews were empty; they are now shown.
- The settings import confirmation did not show a tool's arguments, working folder or hidden window; it now shows them when set.
- When saving the removal of a host key or certificate authority, or a revocation, failed, it was trusted again at the next start without notice; Heimdall now retries, saves at exit and warns if the save fails while it is running (a failure during exit is only logged).
- The exported fleet key report still showed revoked keys as matches and had no date; it now marks them REVOKED and carries the scan time.
- Exporting the fleet key report to a locked or read-only target raised an unhandled error; it now says the report could not be written.
- Removing every terminal highlight rule brought the built-in rules back; the list now stays empty.
- A refused highlight pattern was explained in English whatever the interface language; the reason is now translated.

### Network tools

- Scanning a network with reverse DNS records listed addresses as live hosts although nothing there answered; an address is now live only when it answered, and the ones that did not are marked as such.
- Testing common SNMP communities with a gateway selected did not go through the gateway and could end with no message; it now runs on the gateway and says whether a community was found, nothing answered or nothing could be tested, with the cause when there is one.
- A security audit of a plain HTTP port failed it for lacking HSTS even when it redirected to HTTPS; a redirect to HTTPS now passes.
- A TLS audit could grade a server A+ without having tried its ECDSA and DHE CBC suites or all old protocol versions; those suites are now probed and an untested old version caps the grade at A.
- A certificate that had ended less than a day earlier was shown as still valid; it is now shown as expired from the moment it ends.
- An SNMP walk started from an OID with a leading dot returned nothing; it now returns the same entries as without the dot.
- An SNMP walk through a gateway that failed was shown as a finished walk with no result; it now shows the error, and keeps partial results as incomplete.
- A ping through a gateway set to another language reported a timeout for a host that answered; it is now read as a reply.
- Scanning again with the knowledge base restamped cached hosts as just seen, so a host that was gone could stay listed; cached data now keeps its own age.
- The firewall tester showed a mistyped host name as blocked on every port; it now says the name cannot be resolved, shows Blocked only for a refused connection, and still tests the ports when the gateway is too slow to look a name up.
- A direct traceroute showed 0 ms for every intermediate hop; each hop now shows the time it took to answer.
- Two network map tabs scanning at once lost the results of the first scan to finish from the knowledge base; both are now kept, and a clear made during a scan stays.

### Other tools

- Renaming or duplicating a note that had no title overwrote a '#' comment inside a code block, and each rename added an empty line; comments are now left alone and the ending is kept. A line of an indented code block is no longer taken as the title either.
- Pasting a crontab with @daily, @reboot or similar lines dropped them or read them as a wrong schedule; they are now listed, and the status says how many lines could not be read.
- Pasting a crontab with a variable written with spaces around '=' counted it as an unreadable line, and a tab-separated job containing an assignment was silently dropped; variables are now ignored and the job is listed.
- Clearing the Hash Generator while a file was being hashed showed 'Could not hash the file'; clearing now just empties the panel.
- Asking the Certificate Generator for a CA and leaf longer than ten years failed with a raw .NET message; the CA is now made long enough to sign the certificate.
- Going back after deleting a note opened an empty page under its name, and typing there recreated the file; deleted notes are now skipped.
- Opening another file or a template after discarding a diagram left its draft, which was later offered as unsaved work; the draft is now removed.
- The Cron Job Manager help promised to manage cron jobs on servers over SSH; it now describes pasted crontabs and this PC's scheduled tasks.
- Sharing a folder while the HTTP port was taken showed nothing, or a dead address with TFTP on; Heimdall now says that HTTP could not start, on which port and why.
- Sharing a folder without administrator rights gave commands pointing to localhost as if a server could use them; Heimdall now says only this PC can reach the share and gives the command that opens it to the network.

### Updates, installers and release

- Using a portable ZIP or MSI copy, you were never told a newer version existed; the startup banner now says so and offers to view the release.
- Updating while another copy of the same installation was running could replace files under it; Setup now asks you to close every running installed copy first, and a copy counts as running until it has completely finished exiting.
- A release publish could include changes made after the checks ran; it now stops if the tree or the commit changed, says how to undo the version bump, and commits only the version file.
- Publishing again under an existing version could replace binaries built from another commit; it now stops unless the tag matches the commit being released.
- Updating from inside an application started with --data-dir brought it back on your usual profile; it now comes back on the same data directory.
- The installers and ZIP files shipped without licence texts; they now include the Heimdall licence, the third-party notices and the licences of what is redistributed.
- Upgrading the MSI without naming the folder moved Heimdall back to Program Files; the chosen folder is now remembered, once it has been given again on the first upgrade to this version.
- A test project that ran no test at all left CI green; it now fails the run.
- Dependency updates were requested against a dev branch that is not kept up to date; they now target the default branch.
- The SFTP tests for root file operations were skipped everywhere; a separate Linux workflow now runs them and fails if one is skipped.

## 2027-01-01: Heimdall no longer fills the Windows password prompt of a session that goes through an RD Gateway

### Connections, tabs and panes

- Remote Desktop through an RD Gateway: Heimdall no longer watches for the Windows password prompt of these sessions, in Embedded or External mode. When the prompt was drawn inside the client itself, nothing checked which machine it was for, so the saved password of the server could be typed in the prompt of the gateway. This was found by reading the code: on Windows 11 the prompt is drawn by another program of Windows, and Heimdall already left it alone. What the client receives for the server itself does not change. In Embedded mode, if the profile has a saved password and no user name, Heimdall no longer types that password either: you type it, as External mode already required. The security guide states one limit, with several embedded sessions open.
- An Embedded session through an RD Gateway now gets the longer sign-in wait even when it has no saved password, because you have to type the gateway password. Heimdall then gives up on a gateway that does not answer after 105 seconds instead of 45, with the default settings.
- The architecture guide and the smoke tests no longer say that an RD Gateway forces the External mode: it does not.

## 2027-01-01: An external Remote Desktop session no longer signs in with another session's account

### Connections, tabs and panes

- External Remote Desktop: a session with no stored password no longer signs in with the account of another session. When another external session to the same address had just been opened with a stored password, mstsc.exe could use that account and that password for this one, without asking, whatever the order of the two launches and even if its own warning window stayed open for a while. mstsc.exe now asks for the password, as it does when nothing is stored. A password you saved yourself in Windows for this address is still used without a question. Some cases are not covered, and the security guide lists them: for example a session opened first and still waiting on the warning window of mstsc.exe when the other one is opened, on a computer where a policy lets Windows sign in with your Windows account, or where you saved a password for the bare name of the machine.
- External Remote Desktop: the automatic filling of the Windows password prompt no longer accepts the prompt of another session or of another program. It could, when the name of the machine was also found in the title of the prompt, for example `win` in "Windows Security". The same check applies to the Embedded mode.

### Installer

- MSI: the file version of Heimdall.exe and Heimdall.dll now carries the year, 1.1 in 2027 instead of 1.0. Without the year, the first release of 2027 would have had a lower file version than those of December. Windows Installer does not replace a file by a lower version, so an upgrade with the MSI would have ended without these two files, and Heimdall would not have started. No published release has this defect. An automatic check now covers the order of these versions from one year to the next.

## 2026-12-31: Two external Remote Desktop launches no longer mix their passwords

### Connections, tabs and panes

- External Remote Desktop: two machines behind one address, on two ports, with the same user name and two passwords, no longer mix their passwords. Launched one right after the other, the second machine could be sent the password of the first, and refuse the sign-in. The second launch is now refused with a message asking you to retry in a few seconds. With Connect all, that session is counted among the failures, without the reason. Two launches with the same password are unaffected.
- The troubleshooting guide explains the two messages that refuse such a launch, and what to do.

## 2026-12-31: The tree no longer freezes, probes off by default, and a full review

### Session tree

- The window no longer freezes while you scroll, open a folder or resize it with many sessions in folders of very different sizes. Each new row was laid out too high and then corrected, and the tree could go on correcting itself without end. Rows now have their final height from the start. The defect dates from v2026.090902.
- Page Down, End and the arrow keys no longer get stuck on an open folder. With the last folder open, Page Down and End reach its last session. Down enters a folder that holds more sessions than the tree can show at once. From such a folder, Page Up goes up instead of down into it, and in a subfolder Up goes to the row above instead of the parent folder. These were two known limits of v2026.123001. Not fixed here: Shift and Page Down pressed twice in a row still jumps near the top of the tree.
- Copy SSH command, Copy address and Test reachability use the port of the session's own protocol. Before, they used 3389 for SSH and the other non-RDP sessions.
- Renaming a folder while a filter is on also renames its hidden subfolders. Before, they stayed on the old path.
- Saving the settings or reorganising the tree no longer marks open sessions as disconnected.
- Cancel on the host question, while editing a saved tool, changes nothing. Before, it erased the host.
- A session that was never probed says whether it is connected, in its tooltip and to a screen reader, instead of an unknown state.

### Connections, tabs and panes

- Split panes: the Reconnect of an SSH pane runs the post-connect steps of the profile again, and so does a split opened with an SSH server. Before, the pane came back without running them and said nothing. Steps you have not approved are not run.
- Split panes: an automatic reconnect makes every configured attempt. Before, it made only one. It ends at once on a host key or certificate warning, a refused sign-in, a configuration refusal or a refused Windows Hello verification.
- Windows Hello: a split with a server and the reconnect of a pane ask for the verification when it is required before connecting. Before, they skipped it.
- Quick connect (Ctrl+K): a tab keeps its place when a reconnect fails, with the reason and a Reconnect button. Before, the tab disappeared.
- Quick connect: typing `user:password@host` offers nothing. Before, it offered a connection that showed the password and sent it as part of the login name.
- Reconnect pressed on two tabs of one server at about the same time reconnects both. Before, the second tab closed.
- Reconnect, in the tab of an SFTP or shared session whose password had been typed, asks for the password again. Before, it failed with an authentication error. In a pane of a split tab, it still does not ask.
- Opening a session from the command palette, Duplicate or Reopen closed tab no longer cancels a connection still in progress.
- Connection warnings stay in the status: a setting that Plink, PuTTY or Windows OpenSSH cannot honour, or an external RDP launch that did not hand over the saved password. Before, they were overwritten at once.
- Tunnels: the tunnel of a session that ended on its own is released when its pane is closed or reconnected. A tunnel that drops while the vault is locked waits and reconnects after you unlock.
- RDP: turning off Dynamic resolution in Settings applies to the embedded sessions that follow the global defaults.
- Closing an RDP or Citrix session releases its view and its tab. Before, they stayed in memory until Heimdall was closed.

### Terminal

- Drag and drop: the upload goes on while you look at other tabs. Before, switching tabs stopped it without a message.
- Macros: a step that waits for a text that does not arrive no longer marks the connected session as failed.
- Recordings: a `.cast` recording that could not be saved is kept, and can be saved with Export the last recording.
- Server health: a reading that times out says there is no answer and tries again. Before, the panel said Unsupported and stopped for good.
- Log: a post-connect step that cannot be sent no longer writes its command text to the log.

### Remote files (SFTP and FTP)

- Deleting names its buttons, Delete and Cancel, and Enter cancels. Before, Enter erased the files.
- Cutting a folder from an SFTP server to another server removes only what was copied and has not changed since. Each file is checked again just before it is removed, and the pane says when something stayed. Before, the whole source folder was deleted, including files that arrived or changed during the copy. An FTP source is not compared: a file that changes during the copy is still removed.
- Cutting files you may read but not delete: the other files are pasted, and the pane says the source could not be deleted. Before, the whole paste stopped.
- Cancelling, or losing the connection, while a cut folder is being removed from its source: the pane says that the copy is complete and that part of the source may already be deleted.
- Uploading into a folder your account cannot list, or a folder into a folder owned by root: Heimdall offers to do it as root, following your sudo setting.
- A file whose SFTP source changed, or was replaced by a link or a folder, during a cut is reported as changed and kept. Before, the pane said that the source could not be deleted.
- An unsupported login shell met before an upload shows its own message. Before, the pane blamed the connection.
- FTPS: a stored server certificate can be forgotten under `Settings > Security > FTPS certificates`. Before, a server that renewed its certificate was refused for good, with no way to accept the new one.

### Local file browser

- Deleting asks once for the whole selection, and Enter cancels. Before, it asked for each item and Enter erased it for good. Replacing a file by renaming onto it asks with Replace and Cancel.
- Only a double-click on a row opens a file. Before, a double-click on a column header or the scroll bar opened or ran the selected one.
- Pasting goes on after a file that cannot be copied, and a summary gives the numbers. It stops when the disk is full, or when the drive or share is gone, and says how many links and junctions were left out.
- Copying a folder and pasting it in the same place creates a second folder named `name (copy)`. Before, the copies were written inside the original.
- Pasting to a network share and typing an unreachable folder in the path bar no longer freeze the window.

### Notes

- An image pasted, dropped or uploaded is stored inside the note: PNG, JPEG, GIF or WebP, up to 2 MB. Another image is refused with a message. Before, the note kept a temporary address and the image was lost when the note was closed. Images already lost this way cannot be recovered.
- The formatting entries of the right-click menu format the text. Before, they typed Markdown characters.
- A note open in two tabs: a tab that held an older copy saves its own text as a second note, and names the note that was changed elsewhere. Before, it silently overwrote what the other tab had written. An unchanged tab shows the newer text when you come back to it.
- The search ignores the data of the images stored in a note, and so does the tooltip.
- `New > Daily` keeps the daily note in its date folder.
- Creating a note, following a note link or dropping Markdown files while a search or a tag filter is on no longer closes the open note.
- Export to HTML or Confluence no longer freezes on a list item with an indented second line, and keeps an image that has a caption.

### Command library and Git sync

- Syncing on another PC brings the actions with their command. Before, they arrived without it, and the command was then removed from the shared repository. An install already affected is repaired at its next pull while the repository still holds the reference.
- A deleted action or runbook stays deleted, unless someone edited it after the deletion. One restored from an export file keeps its content.
- Changing the repository address or branch in Settings, or a user name or token inside the address, is refused with the reason, and the token is not sent to the old server. Before, the change was silently ignored. An https address that only lost its user name and token, as after a settings export and import, is still accepted.
- The access token is no longer sent over plain http: the sync asks for HTTPS or SSH.
- A push refused by a protected branch fails with the server's reason. Before, it was reported as successful. After a failed push, the next sync sends the waiting commits.
- A sync that could not take in or send some entries says how many, with a few names.
- Importing an exported library on another installation keeps the links between runbook steps and their actions.
- The seed files of the library, read after an update, are read several at a time.

### Tools

- HTTP Header Analyzer: a site that was never read is reported as an error. Before, it got grade F.
- DNS Security Checker: DNSSEC and MX pass only when the answer holds the record. A DNSSEC check that could not be made, or that the DNS server did not answer, reads as not checked. The other checks still read as missing in that case.
- Security audit (ACC-03): every listed target is asked for the default SNMP communities, and silence is reported as not tested.
- TLS audit: the protocol and cipher results are kept when the certificate cannot be read, and the report says so.
- Ping Monitor: it never switches from the selected gateway to the direct route, and stops retrying when your approval is needed or a sign-in is refused.
- Traceroute, Firewall Rule Tester and Network Cartography through a gateway: Stop ends a traceroute at once, a filtered port is told apart from a refused one, and addresses that never answered are no longer listed as live.
- Network Cartography: the knowledge base is kept per network, so two sites that use the same addresses are no longer mixed up. Entries saved by earlier versions are not reused by a scan that knows its network.
- Recipes and network tools get the port of the session's own protocol, and the session selected in the tree. Before, many got 3389.
- Diagram: Edit diagram opens the scan in a new tab when a Diagram tab is open, and each unsaved diagram keeps its own recovery draft, removed when you answer Discard.
- JSON and Base64: a large document no longer ends with an error dialog. URL-safe Base64 is one line that decodes back.
- Certificate generator: the PEM file no longer starts with a byte order mark.
- Password Generator: presets saved in another tab are no longer erased or brought back.
- Sidebar Tools list: a click or Enter opens a tool once, and the arrow keys only move. Before, they opened every tool they passed.

### Security, settings and import

- Background reachability probes are off by default, and this update turns them off once on an existing install. Enable background reachability probes, in Settings > Advanced > Diagnostics, turns them on, and that choice is then kept. Test reachability still checks one session on request.
- An administrator who wants the probes on for new users writes `sessionHealthProbesEnabled` in `config/settings.default.json`. The former key, `sessionHealthMonitorEnabled`, is ignored, also in a settings file exported by an earlier version.
- Importing a JSON file with Replace keeps the saved secrets of a profile whose destination is unchanged, and clears them when it changed, the SSH gateway included; the summary says how many. Before, it erased them all. The key passphrase of an old file is no longer taken for a login password.
- Settings no longer erase the stored unlock secret of the credential provider when it cannot be decrypted: it is kept as it is until a new one is typed, or until the vault is turned off.
- Settings export: an ssh:// Git address keeps its user name, which it needs to connect, and loses only its password.
- Settings export: a Git address that holds more than one `@`, or that cannot be read with certainty, is left out of the file. Before, a mistyped address could travel with its password. An import then keeps the address already on that computer.
- A password of a shared session that cannot be remembered after a successful connection no longer shows a connection error.
- Vault: the dialog that enables, changes or removes the master password stays open until it shows how the work ended.
- Lock: an open command palette closes when the workspace locks. Before, it stayed usable above the lock screen.
- PIN: after too many wrong codes, the startup window opens again by itself at the end of the delay.
- A damaged `servers.json` replaced by its backup at startup is announced, with the name of the file.
- Sessions, notes or macros deleted after an update from the old folder layout no longer come back at the next start.
- A session with unreadable text in a port, size or delay box is refused at Save, and the box is named. Before, the previous number was kept without a word.
- Local Shell: the Elevation mode list offers its four modes. Before, it was empty.
- Full screen: Escape and F11 pressed in a dialog, a detached window or the command palette stay with that window.

### Memory and log

- While the window does not respond, reachability checks no longer pile up in memory: only the latest state of each session is kept.
- A session row removed before it has finished loading no longer stays in memory when an accessibility tool reads the tree.
- The warnings about `servers.json` and `settings.json` are written to the log once, then again only when they change.

### Documentation

- The troubleshooting, security, architecture, feature and settings pages, in both languages, no longer describe settings and behaviour that do not exist, and the README gives the measured download sizes.
- Accents are restored in the French texts of Windows Hello, the macro editor, splits, terminal errors and the firewall tester.

## 2026-12-30: The session tree: safer deletion, keyboard and hover

- Deletion: the confirmation for a session, a multiple selection or a folder names its buttons, **Delete** (**Remove** for a tool) and **Cancel**, and Enter cancels. Before, Yes was the default button, so Delete then Enter deleted.
- Undo bar: deleting a session withdraws the offer to undo the previous change, as deleting a folder already did. Before, the bar still offered it for up to 30 seconds, as if it undid the deletion.
- Hover: only the row under the pointer is highlighted. Before, the folders above it were highlighted too. The trees of the Tools list and of Notes have the same fix.
- Drag and drop: after a drop, the keyboard focus is on the dropped session, or on its closed folder, which stays closed; a multiple selection is kept. A moved folder takes the focus too, including from its menu. Before, the arrow keys did nothing until the next click in the tree.
- Arrow keys: Up and Down, pressed alone, start from the row that has the focus, a folder included. Before, on a folder, or right after a Shift+Up or Shift+Down selection, they jumped to the first row of the tree, so they could not go past a folder. Page Down no longer jumps to the first row from there either, but it can still stop on an open folder without reaching the rows below it. Down can also stop on an open folder that holds more sessions than the tree can show at once; from there Page Up first goes down into the folder and, in a subfolder, Up goes to the parent folder. Clicking a session inside the folder gets past it.
- Escape on a row of the tree brings a multiple selection back to one session, then, pressed again, clears the search. The other filters stay. Before, it did nothing.
- Status bar: the number of sessions follows an add, a delete and a duplicate. Before, it changed only when the configuration was loaded again.
- Add Session: once the protocol is chosen, the focus is on the name; going back puts it on the first protocol. Saving an open quick connection as a profile starts on the name too. Before, what was typed right after the choice was lost.
- A new install opens the sidebar at 320 px, as documented. Its default file said 220, so it opened at the minimum, 243. A width already saved is kept.

## 2026-12-30: An organisation can turn the background probes off

- Policy: the DWORD value `SessionHealthMonitor` set to `0` under `HKLM\Software\Policies\Heimdall` forbids the background reachability probes for every user of a machine. Meant for a shared jump host, where each running Heimdall probes its own list of sessions at every interval (60 s by default). The box in `Settings > Advanced > Diagnostics` then shows off and greyed out, with a line saying the organisation set it. Each user's own choice is kept and comes back when the policy is lifted: neither a reset to defaults nor a settings import changes it meanwhile.
- The veto holds when a setting changes: a new check interval does not start the probes again. The value is read once per run, so a change needs a restart.
- A value of another type or another number is ignored, and the log says so.
- Log: one line says whether the probes run, who decided it (the user or the organisation), the interval and the number of sessions probed. It is written at startup and when one of these changes, and names no host, user or session. Before, the log did not say whether the probes ran.
- No change without the policy: the probes and their default settings stay as they were.

## 2026-12-30: A splash image of the size it is shown at

- Startup: the splash image is 1200x896 instead of 2400x1792, enough for a display at 200%. Decoded, the old one held 16 MB that stayed allocated after the splash closed. At rest, Heimdall uses about 11 MB less private memory, precompilation included (223 MB instead of 234 on the development machine, 200 sessions, no session open).

## 2026-12-30: Releases are precompiled

- Startup: a release is published precompiled (ReadyToRun), so Heimdall and its libraries are no longer compiled from scratch at every start. On the development machine, with 200 sessions, the main window shows in 3.9 s instead of 4.8 (medians of 6 starts), and in 8.5 s instead of 10.9 on the first start from a new folder.
- The installed size grows by about 36 MB. The Windows API library, used for Windows Hello only, is left out: it would have added 29 MB more.
- No change to a Debug build.

## 2026-12-30: Saving a setting no longer repaints the whole interface

- Every saved setting applied the theme again to every window, even an unchanged one: switching the sidebar tab, or opening a category or a folder, held the interface for about 0.1 s, sometimes more than 0.2. The theme is now refreshed only when it changes.
- Theme and accent color: after a change, some accents (text, outlines, the selected row, the hovered primary button) could keep the previous color until the next saved setting. They follow at once. The views that rebuild their colors on a theme change now read the new ones.

## 2026-12-23: FTP names the server's encoding cannot carry are refused

- FTP: on a server that does not announce UTF8, a name with an accent (or any other character outside ASCII) is refused for a delete, a rename, a move, an upload, a download and a new folder, before anything is sent. Before, each of these characters was sent as `?`, so the operation reached another name: deleting `é.txt` deleted `?.txt`, and a new folder `été` was created as `?t?`.
- FTP, on every server: opening a folder whose path cannot be sent unchanged (a space at the end of its name, `%`, `;`, a backslash, or an accent on a server that does not announce UTF8) is refused with the same explanation. Before, the pane could show the content of another folder, or a folder that looked empty.
- On servers that announce UTF8, accents work as before.
- Known limit, not changed: a server that does not announce UTF8 and already holds accented names lists them with `?` or `??` in place of each accented letter. Such an entry cannot be told from one really named that way, and the delete of a folder that holds one can stop halfway. A server without MLSD lists a folder whose name ends in a space without that space, so opening it from the pane still asks for the name without the space.

## 2026-12-23: A leftover host key file no longer stops Heimdall from starting

- Native OpenSSH: at startup, Heimdall removes the temporary host key files left by a run that did not close normally. When Windows had since given the process number of that run to a program Heimdall may not inspect (a system process, for example), the cleanup failed and Heimdall did not start. That file no longer blocks the start: it is left alone for 12 hours, then removed at the next start.

## 2026-12-23: The host key files of native OpenSSH follow the data directory

- Native OpenSSH: an instance started with `--data-dir` writes its temporary host key files in that directory, and cleans up only there. It used the user's own data folder. Without the option, the location does not change.
- With `--data-dir`, native OpenSSH now refuses to connect when the directory is on a network share (`\\server\share`) or has a `%` in its path. The other SSH modes are not affected.

## 2026-12-23: FTP deletes and cancelled uploads checked against real servers

- FTP: a folder that holds a symbolic link the server leaves out of its listing (Pure-FTPd, or a broken link on ProFTPD) is deleted completely and the target is not touched. Before, the delete stopped halfway.
- FTP: on a server without MLSD, a folder with an entry whose name ends in a space is refused before anything is deleted. Before, the delete stopped halfway.
- FTP: the temporary `.part` file of an upload cancelled in mid-transfer is now also removed on servers that need a moment to end the transfer, and when the pane is closed during the upload. Before, it could stay on the server.

## 2026-12-23: A unit test can no longer start Heimdall on the user's data

- Every test project that references the application now starts isolated: the product startup is off and the data directory is a temporary folder, normally removed at the end of the run. Until now each test had to switch the startup off itself, and twice a new test that did not started Heimdall on the developer's own data folder.
- No change in the application itself.

## 2026-12-23: Corrections to the changes of 2026-12-22

- SSH key tools (deploy, authorized keys, guided rotation, fleet scan): a default key of the folder that cannot be loaded (missing file, locked key, damaged file) no longer stops them when a password, an agent key or a typed answer can sign in. A key named by the profile is still reported.
- Gateway test: "Stop test" also ends the wait for an SSH agent that is asked to sign.
- Network tools through a gateway: a refused host certificate, a revoked or changed host key, a silent agent and a declined signature on the last gateway are described in the interface language.
- Terminal: with a remote program that uses the mouse (tmux, vim, htop), text selected with Shift+drag stays selected until it is copied, and the right click copies it. The right click asked to paste the previous clipboard instead.
- Terminal: selecting the same text a second time counts as a selection again. Ctrl+C interrupted the program and the right click pasted the previous clipboard.
- RDP import: replacing a profile with a file that writes the same IPv6 address another way keeps its saved passwords.

## 2026-12-23: Tool texts already on screen follow a language change

- ARP Monitor, Banner Grabber, SSL/TLS Certificate Inspector, Default Credential Scanner, Firewall Rule Tester, SMB Enumerator, SNMP Walker, TCP Traceroute, Hosts File Editor, HTTP Status Codes, Network Calculator, Subnet Calculator, Crontab Builder, Privilege Launcher and the external tools: changing the interface language while the tool is open now also translates its results, status and error lines, buttons and lists. Nothing is run, reloaded or saved again, and the choices made in the tool are kept.
- Password Generator and Network Cartography: the lines and lists that stayed in the previous language are translated too. The passwords on screen do not change.
- SecNumCloud audit: the results on screen, and the exports made afterwards, are in the language of the interface. Before, they stayed in the language of the audit. The CSV file keeps its English column names and statuses. The progress lines of a running audit keep the language they were written in.
- The gateway list of every tool, and the open help of HTTP Security Headers, SSH Server Audit, SSH Key Generator and SSH Config Generator, are translated too.
- Other tools still keep some texts in the previous language until the next run, such as the fleet summary of SSH Server Audit and the results of SSL/TLS Auditor and Port Scanner. The findings of SSH Server Audit are always in English. A message that says a gateway was removed keeps its language, except in SSH Server Audit, where a language change hides it.
- Password Generator: with a masked batch, the copy button of a row copies the password of that row. It copied the first password of the same length. A failed export is no longer shown after a later export succeeded.
- TCP Traceroute: a failure that comes after the "gateway removed" message is shown. Firewall Rule Tester: the error of an earlier attempt no longer stays above new results.
- SSL/TLS Certificate Inspector: the copied report and the CSV file name of a port scan name the scanned host, not the content of the host box. A scan that finds no certificate says so, unless it was stopped before its last port, and a scan whose gateway cannot be opened shows why, instead of an empty area.

## 2026-12-22: Texts, presets and stop buttons after a language change

- Network Cartography: changing the interface language translates the knowledge base, statistics and comparison lines and the "No comparison" entry. A comparison you closed no longer comes back.
- SecNumCloud Audit: the "Detected" line and the gateway note are translated, and the button still reads "Stop" during an audit.
- Password generator: the chosen preset stays selected. The list went back to "Custom", although the settings had not changed.
- Ping Monitor: the button still reads "Stop" during a ping, and the count of sent pings is no longer erased.

## 2026-12-22: Three tools keep a choice when the language changes

- DNS Lookup: changing the interface language while the tool is open keeps the chosen DNS server. It went back to "System" without a word, so the next lookup was sent to another server.
- SecNumCloud Audit and Network Cartography: the chosen depth is kept too. It went back to "Standard" and to "Quick".

## 2026-12-22: Two network tools show their errors, and the agent key list its choice

- Ping Monitor and Traceroute: when the gateway fails, the reason is shown. Both showed an empty error.
- Traceroute: when the gateway answers but returns no route, the message says so. It showed an empty error too.
- Ping Monitor: stopping while the gateway connects is no longer treated as a failure.
- Gateway and session dialogs: the "SSH agent key" list shows the chosen key. It was blank in the gateway dialog as soon as a key was chosen, and in the session dialog when that key was loaded. The saved choice was not affected.

## 2026-12-22: A gateway says which agent key is missing

- SSH gateways: when the agent key chosen for a gateway is loaded in no agent, the message names the key and the gateway's settings, instead of "Connection failed." or, with no agent running, the advice to configure a password. This covers sessions, tunnels and most tools that go through a gateway, which showed an English sentence about the session.
- Gateway test: the same case is reported as a failed sign-in, instead of an unavailable diagnostic.

## 2026-12-22: A gateway limited to one agent key is never retried through Plink

- SSH gateways: when a gateway names one agent key and refuses the sign-in, the connection is no longer tried again through Plink, which offered every key held by Pageant. The refusal is shown at once. A gateway that names a key and refuses it, but would accept a Kerberos sign-in from Plink, has to be set back to "Any key".
- SSH gateways and tunnels: the refusal message of a gateway that names a key speaks of that key only, instead of counting every key of the agent.

## 2026-12-22: SFTP and FTP panes keep transfers, text and bookmarks

- Editor: saving a file opened as Latin-1 no longer loses the characters Latin-1 cannot hold. The editor asks whether to save it as UTF-8.
- SFTP and FTP: a transfer that waited behind a delete, a move or a paste no longer fails when a name already exists. Cancelling it closes its question.
- SFTP and FTP: a waiting batch can no longer stay stuck after another operation ends, and several failed transfers can be retried without waiting for each other.
- SFTP and FTP: Ctrl+V pastes the files copied in Explorer when they were copied after the remote copy or cut.
- SFTP and FTP: two panes on the same server no longer erase each other's bookmarks. A bookmark is announced only once it is stored, and a bookmarks file that cannot be read is not overwritten.
- SFTP and FTP: the folder is refreshed after a paste or a duplicate on the same server fails or is cancelled. Success messages stay visible after the refresh, and do not hide a refresh that failed.
- SFTP and FTP: a filter typed while a listing fails or is cancelled now applies to the list kept on screen.
- File panes: "Copy path" says in the status line that the clipboard is busy, instead of opening the error window.

## 2026-12-22: SFTP says what really happened, and saves only once

- SFTP: a folder delete that runs over the time limit says so, and warns that it may still be running and that the folder may be partly deleted, instead of reporting a cancellation. After a cut between two servers, such a source folder is reported as one to check.
- SFTP external editor: the same save is no longer sent twice, and you can save again while the previous save is still being sent.
- SFTP as root: saving a file works on servers with a `sync` command older than coreutils 8.24, such as RHEL 7. A file with an out-of-range date no longer stops a folder from being listed.
- SFTP as root: a wrong sudo password when opening a file counts as one failed attempt instead of two.
- SFTP: on servers that allow one session per connection, commands run on a separate connection instead of failing.
- SFTP: deleting several items of a folder reads that folder once.

## 2026-12-22: Key rotation keeps the limits of the old key, and SSH agents get time to answer

- SSH key rotation: the restrictions of the old key on the server (`from=`, `restrict`, `no-pty`, expiry date and others) are copied to the new key. When that cannot be done safely, the rotation stops before changing anything on the server and says why.
- SSH key rotation: when the old key is still present in `authorized_keys2`, the result says so.
- SSH key tools (deploy, fleet scan, rotate, manage) use the user, key and port inherited from the folder, and ask for a password when the only key is the one of the folder. A rotation no longer preselects the removal of a key that the folder still uses.
- SSH agents: an agent that asks for a confirmation has 30 seconds to answer. A silent agent is reported as such, for tunnels too, instead of "Connection cancelled". A tunnel does not reconnect on it, and cancelling a connection or a tool stops the wait.
- SSH server audit: cancelling an audit no longer lets one more probe start through a shared gateway.
- YamlDotNet 18.1.2, which fixes a crash on a crafted YAML document (CVE-2026-142212). Heimdall does not call the function concerned.

## 2026-12-22: Host certificates apply to every connection, and generated keys work with OpenSSH

- SSH keys: a private key generated by Heimdall now ends with a line feed, so the OpenSSH tools accept the file.
- SSH and SFTP: the `@cert-authority` and `@revoked` rules now apply to real connections. A host certificate that is revoked or issued for another name is refused, even when its key is already trusted.
- SSH and SFTP: a host certificate from a trusted authority is accepted without a prompt. If the certificate lists only the full name of the host, connecting by IP address is refused. If it lists a matching pattern, or no name, the trusted key or the prompt decides.
- SSH and SFTP: a server that presents a host certificate no longer has its known key reported as changed. Entries saved under a certificate name are repaired where the stored key allows it.
- Tools and the route diagnostic can use a gateway trusted only through a certificate authority, and say why when its key or certificate is refused.
- Trusted host keys: the key of a host written as a bracketed IPv6 address is kept after a restart and can be removed in Settings.
- known_hosts export: every approved key type of a host is written, the lines of revoked keys are removed, and the lines Heimdall has nothing to replace with are kept. A second key of the same type that cannot be written is reported.

## 2026-12-22: SSH audits say what they know, and a settings import shows what protects you first

- SSH fleet compliance: one damaged key file no longer makes the whole scan fail. The file is reported as unreadable.
- SSH key audit: an encrypted key whose strength cannot be read is now "Not evaluated" instead of "Acceptable".
- SSH fleet compliance: a pinned RSA host key is judged on its size when it is known. From 2048 bits it is no longer flagged as a legacy algorithm, and a shorter one is reported as too short.
- SSH server fleet audit: two machines with the same address behind different gateways no longer share one baseline.
- Settings import: the settings that change how connections and secrets are protected are now listed first and in full (RDP authentication and redirections, locks, Windows Hello, host key checks, session logging, the update check and others).
- SSH fleet compliance findings and SSH server fleet verdicts are shown in the interface language. The findings of a single server audit and the CSV and HTML exports stay in English.

## 2026-12-22: Tunnels to IPv6 targets, health panel and local terminal closing

- Tunnels: the Plink fallback now works towards an IPv6 address. A destination with a port written inside the address field is refused instead of losing that port.
- Server health: opening the panel no longer freezes the window while the first reading is taken.
- Session dialog: an SSH session without a gateway now shows the SOCKS proxy and remote forward saved on it, so they can be changed or removed. Emptying a port box saves no port.
- Local terminal: closing a tab that prints a lot should no longer hang the window on Windows builds older than 26100 (not reproduced here).
- User guide: a gateway with its own agent key offers only that key. The key chosen on the session does not apply to gateways.

## 2026-12-22: FTP deletes, moves and cuts touch only what was selected

- FTP: deleting a link to a folder no longer empties the folder it points to. A folder that holds a link can now be deleted: the link goes with it, and what the link points to is not touched. Before, that delete stopped halfway, without touching the target.
- FTP: a name the FTP client would change or reject (a trailing space, `%`, `;`, `|` or `..`) is now refused with an explanation, for delete, rename, move, upload, download and new folder, instead of acting on another file or stopping halfway.
- FTP: deleting is refused when the server's listing shows the same name twice, instead of possibly emptying the wrong folder.
- FTP: cutting to another server now deletes from the source only what was copied. Hidden or newly added files stay, with their folder, and a warning says so.
- FTP: renaming and moving folders now works. An existing file or folder at the destination is still refused, and so is moving a folder into itself.
- FTP: cancelling an upload at the moment of replacement can no longer leave only the `.bak` file.
- FTP: when a folder delete fails part way, the pane is refreshed to show what is left. Over SFTP, this happens only when the delete ran over the time limit.

## 2026-12-22: OpenSSH config import and export say what they cannot carry

- A crafted or very large SSH config file can no longer crash, stall or exhaust memory in the OpenSSH import, and limits that are reached are reported.
- A host whose jump host could not be understood or applied, including one set by a later `Host` line or an empty `ProxyCommand`, is now listed unticked, with a warning naming it. Before, it was imported as a direct connection.
- The OpenSSH import reads quoted `Host` names and patterns as OpenSSH does, reads `ssh://` and bracketed IPv6 jump hosts, and keeps a `#` that is part of a value, such as a key file name.
- The OpenSSH import reports the first jump host's own `ProxyJump` or `ProxyCommand` as not imported.
- The SSH config export now includes the gateway, user, key and port inherited from the folder, and warns about what it cannot express, including environment variables and remote commands it has to leave out.
- The exported SSH config is no longer refused by OpenSSH because of an apostrophe or a `%`, and names containing characters such as `@` or `:` no longer change where `ProxyJump` points.
- Exported remote commands get a terminal and import back unchanged.

## 2026-12-22: RDP import, cancel, full screen and refused passwords

- Importing an .rdp file with "Replace" now clears the saved passwords when the host, port, RD gateway or account changes, and says how many were cleared. Before, the password of the old destination was sent to the new one.
- Launching the external Remote Desktop client now stores the Windows credential with the domain when the profile keeps it in a separate field.
- Cancelling an RDP connection during the certificate check now ends on a disconnected session with a visible Reconnect button.
- Toggling full screen keeps the resolution chosen for the RDP session, including in background tabs, and no longer resends an unchanged size.
- RDP automatic reconnect works again after a cancel that arrived too late to stop a reconnection.
- After a server refuses a saved RDP password, the next connection to the same host, account and gateway does not send it, and leaves time to type it.

## 2026-12-22: Terminal paste, copy and link safety

- Security: a pasted clipboard can no longer break out of bracketed paste and run a command. Paste-boundary sequences are removed, and any other control character is shown in the preview and must be confirmed.
- Broadcast mode no longer asks for confirmation each time Enter is typed.
- Selecting the same terminal text again right after copying it with Ctrl+C is recognised, so Ctrl+C copies instead of interrupting. Selecting it again after typing in between is still not recognised.
- The terminal and the recording player now say when text could not be copied to the clipboard, and the terminal says when a selection is too large to copy.
- A terminal hyperlink now shows its real address on hover and opens only with Ctrl+click. In the recording player it shows the address only.

## 2026-12-16: Terminal copy gestures follow the Windows Terminal style

- Terminal: selecting text no longer copies it by default. Right-click copies the selection and clears it when you made one that is still visible on screen, and pastes otherwise; Ctrl+C copies and clears it in that same case and otherwise reaches the shell and interrupts as usual. Ctrl+Shift+C still copies; Ctrl+V, Ctrl+Shift+V and Shift+Insert still paste with the existing confirmation for multi-line or dangerous text; Shift+right-click still opens the Heimdall menu. A short "Copied" indicator appears after a copy by right-click, Ctrl+C or Ctrl+Shift+C.
- Settings, Terminal: new **Copy text as soon as it is selected** option, off by default. Turn it on to get the previous behaviour back: selecting copies at once, right-click pastes and Ctrl+C always interrupts. It applies to terminals opened after the change. This is a default change on upgrade: anyone who relied on select-to-copy must turn the option back on.

## 2026-12-14: Fewer lost changes, results you can trust, a hardened core (v2026.121401)

- Workspace lock: while the lock overlay is shown, the keyboard no longer reaches the sessions behind it (masked copy with Ctrl+Shift+M, edit, new, close and delete, the command palette, fullscreen). The keyboard shortcut service has a suspension predicate wired to the lock state; the low-level hook and the thread preprocessor return early while locked; a preview gate on the window takes any key from outside the overlay and gives focus back to its password box; keys typed inside the overlay reach only its controls. Alt+F4 keeps working. Masked copy is refused while locked, on the Ctrl+Shift+M path and on the OSC 133 "last command output" path, and a review dialog already open closes without copying when the workspace locks.
- Markdown export and preview: links and images keep only safe schemes (http, https, mailto, relative paths; images also accept `data:image/png|jpeg|gif|webp`). `javascript:`, `data:text/html`, `file:`, drive letters and protocol-relative or UNC URLs (`//host`, `\\host`) are refused.
- Shared sessions: the post-connect approval now covers the gateway route (direct, or which bastion) and the Telnet port. Existing approvals are asked once more after the upgrade.
- Macros: a macro id read from a file can no longer point outside the macros folder; the id is taken from the file name.
- Vault: a secret blob with a wrong nonce or tag length is refused cleanly instead of crashing the disable step; locking waits for an in-flight seal or unseal, so a secret can never be sealed under a zeroed key; enabling the vault records the master unlock time, and removing Windows Hello is serialised with the other vault operations; the credential provider unlock secret is cleared from memory on lock, restored on unlock, and the settings page loads while locked. A stored secret that cannot be decrypted stays untouched.
- Recipes: a renamed .NET shell (original file name `pwsh.dll`) and `powershell_ise` are refused by the seat belt.
- SSDP discovery: the device description is fetched only over HTTP and only from the device that answered.
- Atomic byte writes: on a volume without ACL support they fall back like text writes instead of failing.
- Logs: a sibling account name after the profile path, a UNC `Users` path and external tool paths no longer appear in log lines.
- MobaXterm re-import: importing the same file again now merges instead of replacing. Fields owned by the file are updated in place; fields owned by the user (saved passwords, key paths, favourites, sort order, modes, post-connect steps, the folder the profile was moved to) are kept. Saved passwords are cleared and the credential lookup approval is reset when the host, the protocol port (SSH and SFTP, Telnet, VNC), the login or the gateway route changed; the credential lookup approval is also reset when the name changed; a different post-connect command removes the profile's execution approval. The confirmation prompt is updated in English, French and Spanish. The `.rdg` and `.xml` imports go through the same call and mint fresh ids, so their behaviour is unchanged.
- Notes: a pending edit never lands in another note. The editor has a single cancellable debounce (there were two of 200 ms), each content load carries a revision the editor echoes back with every change and the host drops out-of-date ones, and switching, creating, renaming or duplicating a note asks the editor to flush first, with a bounded timeout. Closing a tab right after typing can still lose up to 400 ms of typing (documented in the code). The Milkdown bundle is rebuilt and both `VENDORED.json` manifests are updated.
- Diagram editor: a recovery draft is written as soon as the document becomes dirty, including after a template is applied and after a scan is merged.
- Update install: unsaved editor and tool work is confirmed before an update installs, and Cancel stops the update. The exit consent is withdrawn on every failure path.
- Scheduled tasks: the Enabled checkbox is saved; a re-enabled task skips to its next slot instead of catching up; a scheduled connect no longer cancels a connect that is already running; stopping the scheduler while a tick is running no longer raises an unobserved exception.
- Shared sessions: the secret store no longer overwrites a file it could not read (IO or access error) or a file written by a newer version; it logs and keeps the file as it is.
- Session logs: a flush that fails no longer loses the pending lines. A retry reopens the file and writes from the last committed point, so lines are delivered at least once, also across a rollover.
- Session restore: tabs of local profiles whose id is not a GUID are kept on restore instead of dropped.
- Update relaunch: an error log path on a UNC share (`\\?\UNC\...`) is kept as a full UNC path, so Heimdall restarts after the update. A relative path is refused and the safe fallback is used.
- Web sessions through a gateway: the password is decrypted before the gateway tunnel opens, so a locked vault no longer leaves a tunnel lease behind.
- Tabs: a tab whose content cannot be created is closed and its session disposed; a failed tool tab no longer stays active; moving a folder with the keyboard clears a stale undo offer.
- TLS audit: each TLS 1.2 suite is now offered with a raw ClientHello through the probe shared with the SecNumCloud audit. The previous check used `CipherSuitesPolicy`, which Windows does not support, so every suite came back as refused and a server could be graded A+ untested. The weak suites (EXPORT, DES, 3DES, RC4, NULL, anonymous) are offered in multi-suite hellos at the highest supported protocol up to TLS 1.2; an accepted one is reported as Weak and lowers the grade, and the cipher classifier now rates DES, NULL, EXPORT, anonymous and RC2 as Weak. When the suites could not be tested (TLS 1.2 accepted with zero suites accepted, TLS 1.2 not tested or only another protocol supported, an incomplete weak-suite probe), the grade is capped at A and a finding says "Some cipher suites could not be tested, so the grade is capped at A" (English, French, Spanish). Through an SSH gateway the weak-suite probe reports "not tested", because the gateway's OpenSSL cannot offer those suites, so a tunnelled audit is capped at A. The OpenSSL output check no longer relies on `ssl_choose_client_version`, the probe sentinels are named constants and the protocol test status is required.
- SecNumCloud audit, CRY-03: a certificate signed with SHA1 or MD5 now fails the check, with its own localized summary (English, French, Spanish).
- Web view, Trust Once: a certificate that differs from the one trusted once for the session is reported as changed instead of unknown. A durable pin still wins when it matches.
- RDCMan import: logon credentials and gateway settings are inherited through every ancestor group up to the file, not only the direct parent. A gateway whose `enabled` flag is false is no longer imported.
- Crontab builder: a loaded expression keeps its text; the next runs use the core calculator, which applies the standard rule (day of month OR day of week when both are restricted); strict validation refuses out-of-range values, inverted ranges, empty parts and a zero step; an empty field set no longer spins through a year of minutes.
- Certificates: expiry and validity times are computed and shown in UTC (they were local times labelled UTC); a wildcard name no longer matches an IP address; chain element certificates are disposed.
- SNMP: Counter64 values above 2^63 and OIDs whose first arc is 2 with a multi-byte value decode correctly; an oversized sub-identifier is refused.
- Tabular tool results: grid columns bind by ordinal through the typed `DataRowView` indexer, so headers with dots, spaces or brackets, or a column named "1", display correctly. The column builder is shared by both views.
- TPM detection: TPM 2.0 is detected through `Tbsi_GetDeviceInfo`, so it no longer depends on the Windows display language. `tpmtool.exe` stays as a fallback.
- Certificate generator: the fingerprint shown and the PFX exported are those of the current mode only.
- Settings: `TerminalHighlightRules` is now included in portable exports; an unknown `SshCryptoPolicy` value no longer fails the whole settings load.
- Host validation: `host:port` forms and unmatched IPv6 brackets are refused as host names.
- Import: a gateway with an invalid host or a port above 65535 is skipped, and imported hosts are stored in their canonical form.
- Import: a null entry in a JSON file (servers, gateways, command library, runbooks) is skipped instead of failing the whole import; a MobaXterm port above 65535 falls back to the default.
- Citrix import summary: it no longer repeats the same issue, and the scan warnings are logged.
- Keyboard: the command palette lets Enter activate a focused button or link; the recipe tool follows the visual tab order; the command history Copy and Replay buttons are reachable with Tab, left to right.
- Snippets: a snippet with missing required parameters is not sent, and a literal example always asks for confirmation.
- Settings: the PuTTY, Plink, OpenSSH and external editor paths are checked when the field loses focus instead of on every keystroke, and network paths are never probed. The About tab and a tool launched from the sidebar ask about unsaved settings first, once; cancelling leaves the tool unselected.
- Server list: an unsaved inline edit is settled (the usual question) when a folder takes the properties panel or when the full edit dialog opens on the same server.
- Notes: Rename, Duplicate and Delete from the tree act only on the clicked note.
- Command palette and session panes: an ad-hoc SSH port must be between 1 and 65535 (a huge number no longer throws); Edit profile is hidden on ad-hoc panes and follows the focused pane in a split.
- Port scanner and tools: Open in Browser brackets IPv6 addresses (zone ids escaped) and uses the scanned host, not the text typed since.
- Command library and sessions: Broadcast re-enables when the command becomes valid; a failed macro recording or save and a failed file-drop copy no longer crash.
- VNC: the reason an attempt ended (authentication failure, security failure) stays on screen instead of being replaced by "disconnected", and the error is no longer wrapped twice.
- Citrix and local shell: the Citrix status survives a language change; the elevated shell process handle is disposed.
- Recipes: a forged index file name cannot inject control characters into log lines; removing or replacing a recipe that is running now cancels its run, and the change is applied on the UI thread.
- Ephemeral file server: file names with `+` are served over HTTP, listing links work in nested folders, and a stray or foreign TFTP datagram no longer aborts a transfer.
- Localized messages: the Citrix cache scan, the RDCMan import and the scheduled task status show localized text (English, French, Spanish) instead of raw diagnostic strings. The Citrix scan carries typed issues and the raw warnings stay for diagnostics. An RDCMan parse error is replaced by its localized line by exact match, so per-server warnings are kept whatever their order.
- Privilege launcher: a failure shows a localized status and logs the diagnostic; the launch runs off the UI thread; the elevated process handle is disposed.
- Web view: a failed external launch shows a complete localized message.
- Dependencies: YamlDotNet 18.1.0 to 18.1.1, Xunit.StaFact 1.1.11 to 1.2.69 and a group of seven Microsoft patch updates, with the lock files of the projects that reference them refreshed.
- Documentation: the features page, the shared sessions guide, the settings FAQ and the user guide (English and French) describe the shared session approvals, the MobaXterm re-import merge, the RDCMan and JSON imports, scheduled tasks, the workspace lock, the provider unlock secret cleared on lock, and the update asking about unsaved work first.

## 2026-12-11: Folders of the same name told apart on the session tabs (v2026.121102)

- Session tabs arranged by folder: two folders of the same name (a `VDM` folder in two projects) can now be told apart. A folder's menu in the session tree offers **Name on the tabs...** to give it a name of its own on the tab strip (up to 60 characters; not offered on shared folders; stored with the folder's colour, never inherited by its sub-folders), and a tab's menu offers **Name shown for a folder**: the folder name (the default, as before), the folder name behind its parents only where two names would read the same, or the full path. The tooltip and the name a screen reader reads follow, as `name (path)` for a folder with a name of its own; a folder without one reads as before.
- Session tabs arranged by folder: a shared folder is now announced under its source's name and path, marked as shared, instead of its internal key.
- Documentation: the user guide no longer says that tool tabs are never arranged by folder; tool tabs that belong to no folder are gathered behind one chip named Tools.
- Documentation: the troubleshooting guide says what to do when an antivirus reports Heimdall: how to check a download against `SHA256SUMS.txt`, what to do when the values differ, how to reinstall, what to send us, and why not to add an exclusion (issue 281).

## 2026-12-11: SSH terminals that keep pasted commands readable, a log that stops repeating what others wrote (v2026.121101)

- SSH through Plink: a long command line no longer redraws over the prompt after the pane is resized. Plink never sends a window change, so the remote shell keeps the launch size while xterm used to refit to the new pane (a 267 character command took 3 rows for the shell and 2 on screen). The terminal now holds its grid at the launched columns and rows for as long as the session cannot follow a resize, for an SSH tab over Plink only (not the local shell, WinRM, the built-in SSH client or ConPTY). A larger pane leaves a blank area to the right and below; a smaller pane shrinks the font down to its minimum, then scrolls and keeps the cursor in view; a zoom you apply yourself wins over the shrink, and the shrink is never saved as your font size. The size the terminal reports stays the capacity of the pane, so a reconnection, the other tabs and the "Width fixed" badge still use the real pane size. A cast recording of a held session records the launch size, and no resize after it (a recording started while connecting gets one resize event with the held size when the hold is applied). A reconnection starts at the size of the pane at the current zoom. The hold ends when the session ends (troubleshooting entry 54).
- Log: a `FileLogger` call no longer names a connection by a display name, a window or tab title, a host or a raw id any more. WinRM, web and Citrix launches, the server list (including bulk connect), scheduled tasks, session, split and tab handling, the RDP autofill and certificate prompt, shared sessions, macros and the working-area clamp write the short id of the profile, session, task, shared source or macro (`profile=3f9a1b2c`, `task=...`, `source=...`, `macro=...`), `tool tab` for a tool tab, or the window class and process name for a foreign window. A guard now refuses names, titles, hosts and raw ids in every `FileLogger` call of the source, also through a local variable, a later assignment or a chain of variables. Not covered yet: text that reaches the log through a parameter, a result, a logging delegate or an `ILogger`, and the TFTP client address (see docs/SECURITY.md).
- SSH through Plink: a session no longer starts at 80x24 when WebView2 starts slowly. The launch now keeps waiting for the terminal page's first size, up to 30 seconds in total, while the terminal surface is starting. If the previous terminal of the same pane had a size, that size is used at once; the size the window last showed is used only after 10 seconds, so a real size that arrives a little late wins. The wait ends at once if the surface fails or the tab closes. The terminal page also stops reporting xterm's built-in 80x24 when it could not measure its cells. The log gives the time spent starting WebView2 and until the first size (troubleshooting entry 54).
- Log: a failure Heimdall handled is now logged as the type of each exception in its chain, its HResult, a few codes that name no one (the native error of a Win32 failure, the socket error name, the HTTP error and status, the line and column of a JSON error) and the method it was thrown from, not as the text the library, the system or the server wrote, which can name a host, a path or an account. The detailed variants add the stack. A crash (an unhandled error on the interface thread or on any other thread, or a failure while starting) keeps the full error text and stack, with the account segment of paths masked: read it before sending a log. Calls that wrote an exception's text directly now pass the exception instead, and a guard over every source file refuses a new one outside the crash path. The same holds for the lines that reach the log through a callback, a result or an `ILogger` argument (the WinRM preflight, the NDJSON and session logs, the exit and teardown steps, the Plink size session, the SFTP view, the Git sync), and the guard now checks those calls too; the WinRM preflight no longer writes the host, the port or the message of a failed probe, a connection warning is logged as a fixed line with the profile's short id, the stale RDP credential sweep no longer names its `TERMSRV` target, the session log names a folder and never a transcript file, and the Git sync no longer writes the remote URL. The remote text of a VNC session and the `sudo` error output are no longer written either: the VNC view keeps the level and length of a console line (plus the phase, connecting or connected, when the line is one of the library's failure lines, and the close code when it is a socket close while connecting, the only case where the library reports it), the close code and clean flag of a disconnect detail when one is sent, the length of an error and the message key of a refused sign-in, and the SFTP view model keeps the operation, the exit status, the reason when it recognised one and the length of a refused `sudo` script's output, never the text (other SFTP lines can still name a remote or local path, of which the log masks only the account segment); a guard refuses the standard streams of a remote command and the page message text in a log call. Known to remain, among others: the address of the TFTP client; `docs/SECURITY.md` lists them. The guard follows the calls it lists, not every route a text can take to the log.
- Command library: when the library reloaded twice at once (for example the interface language changed twice quickly, or changed while a sync, import or edit was finishing), the selected action and the search text could be lost. Both are now kept, and a search you type or clear, or an action you pick, while it reloads is the one that stays. An action your search hides is not kept selected.
- Log: when the log file cannot be written, waiting flushes no longer pile up. The periodic flush now returns at once when another flush is still running, instead of waiting for it, and the entries it leaves are written by the next flush. An explicit flush, and the one at shutdown, still wait.

## 2026-12-10: Passwords held back without NLA, Credential Guard for every RDP session, a toolbox that keeps paths and host names to itself (v2026.121001)

- Embedded VNC: closing a VNC tab during a live session could freeze the application. Closing cancelled the pending read of the page's WebSocket, which aborted the WebSocket on the closing thread while the session was closing it from another one, and each waited on a lock the other held (read from a memory dump of a blocked test host). The session's own shutdown is now the only code that ends the WebSocket: an abort when the tab closes or a relay fails, a close frame when the server ends the session or the page closes, and a close the page does not answer within 5 seconds is aborted. The proxy's log lines no longer name the target host and port.
- Tests: the Credential Guard timeout tests and the VNC proxy tests no longer depend on real elapsed time or on a port released before use.
- Notes: renaming a note so that only the letter case changes (`todo` to `Todo`) now renames the file and its heading. It used to do nothing.
- Diagram editor: the `.drawio` file and its draft are now written through a temporary file that replaces the old one in one step, so a failed save leaves the previous file as it was.
- Port scanner: a host name that does not resolve now shows an error instead of listing every port as closed. The name is resolved once before the scan, to its IPv4 address when it has one.
- SNMP walker: "Test common communities" now works with a host name, and a name that does not resolve, or that has no IPv4 address, shows an error instead of "no community found".
- SNMP walker: when the agent stops answering, the entries collected so far are kept and an error says there was no answer, with the number of OIDs retrieved. A walk also stops when the agent returns an OID that does not move forward, keeping what was collected.
- Security, embedded RDP: when a profile turns NLA off, the saved password is now sent only when you trusted the server's certificate. In every other case (no TLS, unreachable probe, failed handshake, RD Gateway route) the session opens with the user name filled in, the password is not sent, and a notice says so. It used to be handed to a server whose identity nobody had checked.
- Embedded RDP: Heimdall no longer closes when the remote desktop control shows a message box, for example on a connection without NLA. The application now uses version 6 of the Windows common controls, which provides that kind of message box; as a side effect, the few native Windows message boxes and folder pickers shown by Heimdall follow the current Windows theme.
- Security, RDP: "Require Credential Guard" now applies to external sessions (mstsc) as well as embedded ones. It used to be skipped by connecting externally. With the setting on, any RDP session is refused when Credential Guard is not running on this computer or its state cannot be read. The setting has a help text, and the FAQ no longer describes it as Remote Credential Guard, which it is not.
- Privacy, toolbox errors: 27 places showed the raw text of an error that can name a folder under the user profile or a configuration file: 18 in Notes, the SSH key deployment, the SSH fleet audits, the diagram editor's start-up and the knowledge-base clear. They now say the cause in a fixed sentence (disk full, access refused, file in use by another program, file gone, name refused or already taken, network location unreachable), or give the error's type and code. The SSH key deployment uses the same descriptions as the server list. Network diagnostics and exports to a file you chose keep the raw text, which is their useful output. A guard caps these files.
- Default credential scanner: stopping a scan while a check was waiting on the server could end with "scan failed" instead of the stopped summary, mostly on SSH. A stop is now reported as a stop. On SSH the stop still waits until the pending connection attempt times out.
- Privacy, toolbox logs: the tools no longer write the text of an error into the log file. 86 log lines in 43 files wrote it, and with it sometimes a host name, an address or a path under the user profile; they now write the error's type and code. Lines that named a note, a diagram file, a knowledge-base file, a host or an IP address lost that too. What the tools show on screen is unchanged. A guard now covers these files (60 files, 263 log calls).
- Tools tab: a search that matches tools in a pack you turned off says so, with the number of matches and a pointer to Settings. The tools are not named, and a pack forbidden by an organisation policy is never counted. Recipes are not counted either: turning their pack off unregisters them. The command palette, the sidebar and the tool picker do not show the hint.
- Import: the import preview flags a profile whose file turns NLA off, next to the RD Gateway marker. The setting is kept as the file says. A profile that follows the application's default is not flagged.
- SecNumCloud audit: a web port that accepts the connection and then does not answer within the probe's timeout is now reported as not read for that check. It used to end the whole audit silently, as if you had cancelled it.
- Default credential scanner: the result list and the summary are now always complete when the scan ends. With several services scanned at once, a row could be missing while the progress showed 100%.
- Toolbox wording: counts now take a singular in the three languages across about fifty status lines ("1 byte", "1 hop", "1 entry parsed", French "0 octet", "1 envoyé"), in the certificate inspector, TLS audit, SSH audits, password tools, Base64, hash, HMAC, JSON, text diff, date converter, ARP monitor, SNMP walker, firewall tester, ping, traceroute, cron tools, network cartography, the SecNumCloud audit and the tool count of the Tools tab.
- Certificate inspector and TLS audit: an expired certificate now reads "expired 12 days ago" instead of "-12 days remaining", on screen and in the copied report. The CSV export is unchanged.
- Network cartography: a scan of a minute or more shows its duration as "1 min 30 s" instead of "1.5m", the uptime follows the language, and the certificate line reads "valid until" with the date, since the date is the expiry date.
- Crontab builder and cron job viewer: `*/1` reads "Runs every minute" instead of "Runs every 1 minutes".
- SSH keys from the server list: when deploying a public key, rotating a key or opening the authorized keys manager fails, the status line now shows the application's own sentence (the cause when it is recognized, a plain "could not be completed" otherwise) instead of the raw error text of the underlying library.
- Security, SSH: the clean Plink session now turns GSSAPI key exchange off (`AuthGSSAPIKEX=0`), so the pinned host key is always checked. GSSAPI sign-in is unchanged.
- Security, import: webcam and COM port redirection are now turned off on every imported profile, like drives and USB, whatever the import source (.rdp file, JSON, OpenSSH config, PuTTY), and the import summary lists them.
- Security, logs: more SSH and RDP log lines carry the type and code of a failure instead of its text, and a profile's short id instead of its display name (host pool, Credential Guard check, size sessions janitor, SSH key actions). The external RDP launch shows a fixed sentence by kind of failure instead of the text of an exception.
- Confirmations: deleting a note, a Command Library action, a runbook or the command history, removing the keys of the SSH agents, clearing the network map knowledge base and terminating a Citrix session no longer confirm on Enter: the default button declines, and the confirm button names the action. The note deletion message says the file is deleted permanently.
- SSH server audit: when `chacha20-poly1305` is the only recommended cipher a server offers and strict key exchange is missing, the suggested configuration now says the server stays open to Terrapin until it offers another cipher or strict key exchange.
- Tools: the run button of the ARP monitor, banner grabber, certificate inspector, default credential, HTTP header, SMB and TCP traceroute tools keeps its colour after a run. Several status colours now follow a theme change without reopening the tool.
- Hosts file editor: a hosts file that cannot be read now shows an error instead of an empty list: access denied and file not found are named, any other read error shows a general message.
- Settings: the terminal highlight colour names are translated.
- SecNumCloud audit: an address with a zone id (`fe80::1%12`) is refused as a target.
- SecNumCloud audit: a URL, a path or a host with a port (including a bracketed address such as `[::1]:443`) in the scope is now refused with its own message (host name or IP address, one per line) instead of being called an invalid subnet, and the hint under the scope box no longer announces a subnet for such a line.
- Network map: no gateway is named on a /31 or /32 scan any more, since the segment holds one host or a point-to-point pair.
- SecNumCloud audit and network map: a scope of `/31` or `/32` (a point-to-point link or a single host) is now accepted. It used to find no host, silently. The network map error message now says it supports `/16` to `/32`.
- SecNumCloud audit: a subnet the audit cannot read (malformed, wider than `/16`, or not IPv4) and a scope that mixes a subnet with host lines, or holds more than one subnet, are now refused with a message before the audit starts, instead of running an audit that finds nothing or dropping lines silently.
- Network map: an IPv6 address is no longer read as an IPv4 one.
- SecNumCloud audit: the Pass, Warning and Fail counters of the results headline and the status rows of the HTML report summary now count the scored checks only, and an Error counter is shown, so they agree with the compliance percentage. The report summary adds a row for the informational checks, and the chapter headers still describe every check of their chapter.

## 2026-12-08: A SecNumCloud audit that says what it tested, RDP resize before sign-in, safer SSH and RDP logs (v2026.120801)

- SecNumCloud audit: a scope made of a host list now reads the TLS certificate of each open TLS port, so CRY-03 (certificate validity) and OPS-01 / OPS-02 (domains found in certificates) are no longer always skipped in that mode. An IP address in a SAN, such as an IPv4-mapped one, is no longer taken for a domain.
- Network scan: the network map and the SecNumCloud audit now read the Subject Alternative Names of a certificate without depending on the language of Windows (they came back empty on a non-English system).
- Security: the vault dialogs and Windows Hello, the WinRM credential bootstrap and its janitor, the command credential provider, the server list's credential lookup, the ephemeral file server, the VNC view and proxy, the Citrix view, the default credential tool and the SSH host key prompt and persistence no longer write the text of an exception in the log: a failure is logged with its type and code. A static guard covers these files.
- Security: SSH, SFTP and RDP log lines, and the shared connect path, now name a connection by the short id of its profile and gateway (`profile=3f9a1b2c`), never by the profile's display name, the host, the RD Gateway or the `TERMSRV` credential target. A connection without a saved profile is written `quick connect`. A static guard keeps it that way. The post-connect failure line no longer writes the text of an exception.
- Security: the embedded RDP view's status line and failure tooltip no longer show the text of an exception, which could carry a host, a gateway, a path or library English. They show a fixed sentence by kind of failure, in English, French and Spanish: a control error with its code, a timeout, an access refusal, the failed gateway check step, or an unexpected error with its type and code.
- Security: the Plink host key probe (the fallback when SSH.NET cannot read the server's key) now loads a clean temporary PuTTY session with GSSAPI authentication and GSSAPI key exchange turned off, so Kerberos can no longer sign in during the probe and nothing from PuTTY's "Default Settings" reaches it. The session is removed after the probe, and the probe does not run when the session cannot be created. The clean session warnings no longer write the text of an exception.
- Security: an external RDP launch with NLA off now writes `authentication level:i:2` into the generated `.rdp` file instead of `0`, so mstsc checks the server certificate and warns when it cannot authenticate the server. The embedded view keeps level 0 with its own certificate check, the password is still not handed to mstsc without NLA, and the file still re-imports with NLA off.
- SSH server audit: a fleet audit of several servers behind the same gateway no longer changes the shared gateway connection's port forwards from several probes at once. Adding and removing each probe's forward now waits for the gateway's lock (SSH.NET keeps them in an unsynchronized list, which could give random "Error" rows or leave a forward behind), the probes themselves still run in parallel, and a gateway connection that dropped is replaced without being closed under another probe that still uses it.
- SSH server audit: the proposed `00-heimdall-hardening.conf` no longer keeps `chacha20-poly1305@openssh.com` when the server does not offer strict KEX. It now leaves it out with a comment that says to update OpenSSH (9.6 or later, or a distribution build with the strict KEX backport), so a server hardened with the file is no longer reported as exposed to Terrapin (CVE-2023-48795) on the next audit.
- SSH server audit: a server that announces SSH-1 only (`SSH-1.5-`, not `SSH-1.99-`) is now graded F with the critical "Legacy SSH-1 protocol" finding instead of showing a probe error.
- SSH server audit: the RFC 10042 hybrid key exchanges `mlkem768nistp256-sha256` and `mlkem1024nistp384-sha384` are now rated post-quantum like `mlkem768x25519-sha256`, Dropbear's `kexguess2@matt.ucc.asn.au` marker is no longer rated as a key exchange, and an algorithm that Heimdall does not know is labelled "not in Heimdall's algorithm tables" with an information finding that says it keeps the server from A+ and from the ANSSI pass.
- Fixed the Plink password pipe logging "Client did not read within the timeout" when the launcher had read the password and the deadline only ended right after.
- Security: the application's SSH, SFTP, tunnel and known_hosts log lines (terminal view, SFTP browser, key and audit tools, known_hosts import) no longer write the text of an exception: a failure is logged with its type and HResult, as in the SSH and SFTP libraries, and a source guard covers every such file of the application by name.
- Security: RDP log lines no longer write the text of an exception. The RDP library, the RDP launch handler, the embedded RDP view, the certificate trust screens, the profile resolver and the keyboard hook now log a failure with its type and HResult only, the credential broker diagnostic records the HResult instead of the message, and a source guard keeps it that way. Connect lines are covered by the profile id rule above.
- Documentation: the credential logging section of SECURITY.md (English and French) no longer says that connect log lines may name the target host just above the paragraph that lists the SSH and SFTP lines that never do.
- SecNumCloud audit: CRY-01 and CRY-02 now ask for SSL 3.0, TLS 1.0, TLS 1.1 and the weak cipher suites (RC4, 3DES, DES, NULL, EXPORT, anonymous) with a hand-built ClientHello instead of this computer's TLS stack, which Windows may set to refuse them: such a computer used to pass every server. CRY-02 lists every weak suite a server accepts.
- SecNumCloud audit: CRY-04 now reads the host key algorithms each SSH server offers in its key exchange and the size of its RSA key (no credential is sent), on every port identified as SSH: DSA, SHA-1 RSA signatures and RSA keys under 2048 bits fail. It used to look for "dsa" in the banner, which never lists algorithms, so it always passed.
- SecNumCloud audit: ACC-01 tests HTTP Basic like the Default Credential Scanner. A public page no longer fails as "default credentials accepted", and a 404 or 500 no longer passes as a refused login; a page without authentication is listed and not counted.
- SecNumCloud audit: the Operations checks (OPS-01 to OPS-04) are informational and no longer count in the score. A failed DNS lookup is reported as not read instead of a missing record, OPS-01 checks SPF and DMARC on the organizational domain (no more guessed DKIM selector), OPS-02 accepts a CAA record on a parent domain, and a CVE match on a banner version is a warning to verify. The score now counts only the checks that were tested; when none was, no score is shown instead of a red 0 %.
- Fixed a settings save published while the startup load or the reload after a settings save was reading the saved sessions: the older document the load had read no longer overwrites it, in the main window state or in the settings panel.
- SecNumCloud audit: what this computer could not reach or read is now reported as not tested instead of passed. A listed target that does not answer gives a warning on the port inventory (a skipped line when no target answers at all). A web, TLS, SSH or SMB endpoint that answers but cannot be read is listed as not tested: a check that read nothing is skipped, and a check that read only some endpoints with no finding is a warning (a finding still fails). A web port that does not answer in HTTP is now not tested instead of reported as missing every security header.
- SecNumCloud audit: the screen, the help and the HTML report now say that the checks run from this computer. Selecting an SSH gateway only fills the scope with a subnet it can see; no check goes through it, so a host this computer cannot reach shows no open service and its checks pass or are skipped without being tested. The gateway picker is labelled "Subnets from" instead of "Route via", the help no longer promises an audit of internal networks through the gateway, and the feature list no longer says "gateway routing".
- Fixed embedded RDP sessions dropping with code 4360 when the resize stabilization delay ended at the remote logon screen: a resize the session refuses before the sign-in no longer falls back to a full reconnect, it is applied 5 seconds after the sign-in instead, and a manual resolution or full-screen toggle made before signing in says so (issue 1041).
- Fixed the message shown after importing a recipe while the Recipes pack is off: it now names the real settings path (Settings > Advanced > Tools & integrations > Tool packs) in English, French and Spanish, instead of a tab that does not exist.
- Fixed a settings notification race: `SettingsChanged` is now delivered in the order the saves reached disk, one at a time, so two quick saves (for example two tab grouping toggles) can no longer leave a subscriber on the older snapshot.
- Hardened the recipe work folder cleanup: folder deletions are now serialized, so a tab close from another thread can no longer return before the run's folder is gone.
- Fixed the main window applying an older settings snapshot: the tab grouping choice, the reload after a settings save and the startup load now take the newest snapshot the configuration has published instead of an earlier echo or a load that a save overtook, so tabs no longer regroup briefly with a previous choice.

## 2026-12-06: SSH subsystem audit, recovered edits, native OpenSSH backend, safer logs and trust (v2026.120601)

- Fixed the Plink password pipe and the OpenSSH version probe waiting without a limit: a Plink launcher that connects and does not read now loses the pipe when the timeout ends (the unread password is discarded), and the ssh.exe probe now gives up shortly after its timeout when a child process keeps its output open.
- Documentation: corrected the RDP disconnect code 4360 text (it means a failed reconnect, and the resize stabilization delay neither causes nor prevents it; default 10000 ms, configurable, 0 turns it off) and the Plink/gsudo command-construction claim (only Plink tunnels use an argument list; the Plink terminal path joins validated arguments into one string, and the gsudo wrapper joins the profile's own shell arguments, which are not validated and need the execution confirmation).
- Security: terminal sessions and tunnels that use the bundled verified Plink now pass the SSH password through a named pipe readable by the current user only and served to the launcher process alone, instead of a temporary file; other Plink builds still use the password file.
- FTP: when deleting a folder fails on a server without MLSD, Heimdall now retries once with a full listing (LIST -a), so hidden files no longer block the delete. Tested live on proftpd with MLSD disabled; IIS and vsftpd not tested live.
- Added a status-bar notice when Plink is not the bundled verified build and a password is used: the password file stays in a temporary file until the session ends.
- Fixed folders listed as root (sudo mode or the automatic sudo fallback) not saying how many entries with refused names are not shown: the "N entries not shown" count now appears for them like for ordinary listings.
- Security: Plink's stderr lines are no longer copied to the log; only their length is recorded.
- Security: SSH connection log lines no longer write the profile name, host, port, gateway id, key fingerprint or exception text.
- Security: log lines no longer write the path of Plink, PuTTY, ssh.exe, the X11 server, the local shell or a credential command, nor the host, port or fingerprint seen by the host-key probe; the SSH mode is logged only as a known value.
- Fixed tunnel failures showing the text of the exception that ended the opening: a host key refusal (with the host, port and fingerprints), a refused or reset connection, a proxy error and any unclassified failure now show a fixed sentence in the user's language chosen from the failure, and a failed opening is now logged with only the exception type and HResult. A host key mismatch shows the usual sentence with the stored and presented fingerprints, and a refused, reset or timed out connection has a new sentence that names no host, in English, French and Spanish. A refused sign-in still shows the server's own refusal sentence, now with control characters removed.
- Fixed a failed pane swap in a split tab showing the split connection failure sentence followed by the raw exception message: it now shows its own fixed sentence, in English, French and Spanish.
- A download that left out refused names now stays in the transfer queue marked completed with skips until cleared.
- External editor: a save made in an editor window whose copy was already released (after its pane was reconnected or closed, the workspace locked, or the file re-opened) is no longer silent: while Heimdall runs, that copy is watched, each later save is kept encrypted in Recovered edits (one entry per copy, replaced by the next save) and the status line says so once by file name; nothing is sent to the server, and copies released by an earlier run are not covered.
- Security: interactive Plink SSH sessions and host key probes now end with Heimdall if it crashes or is killed, as tunnels already did.
- Security: the log file no longer records tab, pane or session titles (which hold server and profile names) in the split view lines (split, merge, close, reconnect, swap and orientation change), which now name the internal session, pane or tool id instead, and a failed pane disconnect is now logged as the exception type and HResult instead of its text (the stack is kept). The swap error log lines now carry only the exception type and HResult, and the swap status text the user sees is unchanged.
- Security: the log file no longer records the target host and port of a tool gateway connection, the display name of a server refused for an over-long external command, the error text of a failed SFTP auto-open (it keeps the failure stage and message key), the error text of a failed sensitive-file sweep or tunnel cleanup at exit (they keep only the exception type and HResult), the error text of a failed SFTP auto-open exception or plink stderr drain fault (they keep only the exception type and HResult), and the Plink tunnel runner's own failure lines no longer repeat the plink path, the bind host and port, or the last plink stderr line (they keep the failure code).
- Security: the log file no longer records the server host on the line written before the command credential provider runs its command, which now carries a fixed message, and a static guard now covers the file.
- Security: the log file no longer records the exception text of the Plink tunnel runner's remaining error lines (the stop, exit-log, password file removal and process reaper lines now keep only the exception type and HResult), nor the gateway host and port on the launch-without-host-key warning.
- Security: the Plink fallback failure is logged at debug level with its failure code only, no longer with the server, the gateway or Plink's message.
- Security: log lines of the SSH and SFTP libraries, the SSH host-key probe and resolver, the SSH agent preflight and the SFTP connect path no longer write the host, remote port, user name, key fingerprint or exception text (they keep the exception type and HResult); the SFTP browser host-key refusal lines and the headless host-key dialog rejection line still write host:port and the legacy credential mapping line still writes the server's display name, and a static guard now covers these files.
- Changed the start-up sweep of leftover Plink password files to remove the user's own files older than 10 minutes instead of 60, and stopped the password-file janitor's own log lines quoting the error text (they keep only the exception type and HResult). The sweep schedule still stops once a sweep finds nothing waiting, so a long-running session does not sweep again until restart; this is documented in SECURITY.md.
- Changed SFTP and sudo overwrites (uploads, inline and external editor saves) to date the replaced file with the time of the write instead of keeping the old modification time; owner, group, mode and extended attributes are still preserved.
- Changed SFTP, FTP and sudo downloads to date each downloaded file with the modification time the server listed for it, instead of the time of the download; folders, and files whose listed time is unknown, before 1970 or in the future, keep the time of the download. On an FTP server that does not support MLSD, the time is only as precise as its listing (to the minute or the day) and can be off by the server's time zone. Editor copies are unchanged.
- Changed the remote delete confirmation to say that a folder is deleted on the server with everything inside, including entries Heimdall does not show (hidden files and names it cannot show). On an FTP server without MLSD, hidden files are not listed, so the first delete attempt can fail and is retried once with a full listing.
- Added a count in the status bar of the SFTP and FTP browse pane for the entries the listing leaves out because Heimdall refuses their names (a backslash or a control character, for example): "1 entry not shown" or "N entries not shown", in English, French and Spanish, with a tooltip that explains it, and a folder that holds only such entries now says so instead of reading as empty. Not counted yet: a folder listed as root (sudo mode, or the automatic sudo fallback after a permission error) shows no count.
- Changed the SFTP pane status bar to show an operation warning (for example names refused and skipped after a paste, a transfer, a delete or a permissions change) with a warning icon and warning color instead of looking like a success message; a listing or a refresh no longer wipes it, and the next operation you start replaces it.
- Fixed the SFTP inline editor wiping an operation warning raised while the file was loading or while the editor was open: opening and closing the editor now return the status line to the ready text only when no warning is pending (opening the editor still replaces an earlier warning, like any operation you start).
- Fixed a default-credential scan treating an HTTP port that closed the unauthenticated check without answering as answered, which then reported every later credential on that port as an error instead of testing it.
- Updated the DOMPurify bundled in the Notes Markdown editor to 3.5.1, for advisories GHSA-hrxw-jjj6-2g2j (high) and GHSA-qm7q-q8h9-jg8q (medium).
- Fixed uploads, downloads and FTP overwrites of a file with a very long name failing because the temporary .part or .bak name went past 255 characters: past that length the temporary name is now shortened with a short fingerprint of the original, and the file still lands under its own name.
- Fixed a recursive SFTP, FTP or sudo download reporting Done while leaving out remote entries whose name contains a backslash or a control character: the walk now counts them and the summary says how many were skipped (singular and plural, in English, French and Spanish); such names are still never transferred.
- Fixed a cross-server paste leaving out remote entries whose name contains a backslash or a control character, and a cut then deleting them from the source: the paste now counts them, says how many were skipped, and keeps the source folder.
- Fixed the Telnet session log lines (keepalive, write, read loop, close and dispose failures) carrying the exception message, which can name the remote host or library English: they now keep only the exception type and its HResult.
- External editor: opening a file that already has an earlier unsent copy (in Recovered edits or kept on this computer) now says so once, by file name; nothing is restored or deleted automatically; an FTP copy is no longer filed under the session's display name.
- External editor: a copy whose editor may still be open when its session ends (a hand-off editor such as Notepad, Notepad++, VS Code or Sublime Text, or a script launcher, including the old copy after a re-open) is now kept marked for 7 days even with nothing unsent, so a later save is not swept, and the editor logs no longer carry file paths or error text.
- External editor: a save that never reached the server is now kept encrypted in Recovered edits (sudo files included) and offered at the next launch; a file over 32 MiB stays a marked local copy for 7 days.
- Fixed an external-editor file that was replaced or closed while its save dialog was still on screen: the dialog is now closed with the session that asked (and only that dialog, never another pane's), a session that was given up no longer asks, retries, sends or reports a failed save whatever the late answer was, and a server stat that failed is retried with the copy kept instead of being taken for a change on the server (a privileged stat that sudo itself refused, for a wrong password, an account outside sudoers or a missing sudo, is not retried, so the timer cannot pile up failed logins); re-opening a file whose previous editor window is still open now says, once, that the previous copy is no longer sent and is kept on this computer (in English, French and Spanish); and the auto-upload log lines for a failed, refused, cancelled or unanswered save, and for a copy left in place, now carry the exception type and its HResult only, with no remote path.
- Fixed the tunnel logs (tunnel manager including its build part, tunnel service and tunnels view) carrying the exception message, a server id or a relayed error text (they can name a host, a path or library English): the exception log lines, including the ones that handed the exception to the logger, now keep only the exception type and its HResult, and the tunnel established and SSH.NET fallback lines no longer name the server, the port or the error text (some lines still give a local loopback port or the remote forward port).
- Fixed the tunnel failure report lines in the log naming the server id and the gateway id and quoting the server's refusal or the tunnel error text: they now carry the failure code, a per-run number for the gateway chain and for the diagnosis, and Heimdall's own diagnosis sentences (agent observation, Plink fallback refusal). The tunnel start lines, the Plink fallback refusal lines and the bulk connect warning no longer name the server, the gateway or the target either.
- Fixed the session disconnect log lines carrying the pane title (the started line) and the exception message (the host dispose failure line): the title is gone, and the failure line now keeps the exception type, its HResult and the stack, with no message. The monitor enumeration and library capture failure lines keep only the exception type and HResult.
- Fixed the VNC and web console log lines carrying the error text (it can name a host or library English): the error lines now keep the server id and the length of the text, and the init failure lines keep the exception type, its HResult and the stack, with no message.
- Fixed the status bar after a tunnel closed with a failure appending the raw exception text in brackets (it can carry a host, a path or library English): it now shows one localized sentence (the tunnel closed but releasing it reported an error, in English, French and Spanish), and the log keeps only the exception type and its HResult.
- Fixed a failed split or pane reconnect showing the exception text after the sentence in the status line, storing it as the pane diagnostic detail, and writing it with the profile display name to the log: the status is now the localized sentence alone, the diagnostic detail is a fixed localized sentence, and the log keeps only the exception type and its HResult.
- Fixed a pane reconnect that raises while connecting showing the exception text after the sentence in the status line: it now shows the localized sentence alone. The split and reconnect failure, cancel, question and success log lines no longer carry the profile display name or the connection error text, and the split teardown and disposal warnings now keep only the exception type and its HResult (swapping panes still shows and logs the exception text, and some split log lines still name the tab or pane title, to be fixed separately).
- Fixed the fleet authorized_keys scan and revocation carrying raw exception text in the row of a failed host: that text is now kept out of the fleet rows and out of the CSV and Markdown exports, which show only the fixed reason code (for example ConnectionFailed), and the failure is logged with the exception type and HResult only.
- Fixed the FTP and SFTP browsers writing remote paths, local temporary paths, host names, server error text and exception messages to the log: the transfer, rollback, listing, disconnect and server-side copy warnings now carry only the exception type and HResult, counts or fixed text, and a source guard fails when a log call in these files interpolates a path, a host or an exception message (the SFTP no-clobber and host key refusal warnings still name the host and port for now).
- Fixed a failed Telnet connection showing the raw exception text (and, in the log, the host name and port) in the status line and the pane diagnostic: it now shows a fixed sentence by kind (host name not found, host unreachable, or the generic one, in English, French and Spanish) and the log carries the exception type and HResult only.
- Fixed the notice that the last save of a file open in an external editor was kept on this computer disappearing when the Reconnect button of the SSH terminal overlay rebuilt the tab: the new SFTP pane has a new identifier, and the connected status that carried the sentence is rewritten by the next change to the tab, so the sentence is now left to the SFTP pane of the same profile (found by its profile when no identifier matches), said once there, and carried by the connected status when the new session is not planned to open an SFTP pane, or by the main status when the planned pane does not open or cannot show it; another profile gets nothing and nothing outlasts its two minutes.
- The Settings known_hosts import status now words its imported and already-known counts by their own number ("1 key imported" instead of "1 keys imported"), says how many keys were refused because they are revoked (singular and plural sentence, in English, French and Spanish) instead of dropping them silently, and the import log lines no longer carry a host name, a hashed token or a fingerprint (the revoked-key, conflict, match and first-connection lines, and the unsupported-pattern diagnostic now give a line number or a count only).
- Fixed the notice that the last save of a file open in an external editor was kept on this computer disappearing when the overlay Reconnect of a split SSH and SFTP tab replaced the SFTP pane: the sentence is now recorded for the pane that held the file, shown in the status line of the pane that comes back (with the inline-edit sentence when both apply), and is no longer left behind for a later connection of the same profile.
- Fixed re-opening a file that is already open for editing losing the open session when the new download fails: the previous session and its staged copy now stay in place until the new copy is downloaded and the editor has started, the previous session stops starting uploads and waits for one already running before the new download, an open conflict question is cancelled and its copy kept, a failed re-open gives the previous session its watcher back and re-sends a save made meanwhile, and the swap is one step in the session list.
- Fixed the log of a refused editor working-directory restriction carrying the exception message (it can name a path): it now keeps only the exception type and its HResult; internal groundwork for a keyed identity of kept editor copies (not used by the editors yet) is added, with no change to how kept copies are marked or swept today.
- Fixed the log of an automatic SSH reconnect chain reading as if the first refused attempt were final: each attempt now logs its number out of the maximum when it starts, the chain logs why it ended (restored, cancelled, maximum reached, needs your answer), and an attempt that is not reported yet says so and logs only the failure kind, never the message that carries the host; the reconnect itself is unchanged
- The known_hosts import preview no longer lists a key that a @revoked rule refuses as "New": a row the import would refuse as revoked (the same check the import applies, a hashed row being asked on any port) now shows as "Revoked" with a reason, cannot be ticked, and is counted apart from the conflicts in the summary; the import itself is unchanged.
- Fixed the default-credential SNMP community check accepting any well-formed SNMP reply: a reply is now accepted only when its request id is the one the check sent, a reply with another id is ignored (the check goes on waiting, and ends as "no reply" without marking the host as answering).
- Fixed a Plink launch whose preparation failed (for example while writing the temporary key file) showing the raw exception text in the status and the tab diagnostic, and the PuTTY launch log line naming the executable path: the status is now one dedicated localized sentence (Heimdall could not prepare the connection files), the log keeps only the exception type and its HResult, and the PuTTY line no longer carries the path.
- Fixed a window in which a program started by a recipe could start a child before the program was placed in its kill-on-close job (and so leave it running after the run): the program is now created suspended, placed in the job, and only then allowed to run, and it inherits only its three pipe ends; a start failure is still reported as a Win32Exception.
- A refused chown or chmod during a privileged (sudo) replacement now ends with the same refusal as a refused attribute copy (exit 76, file unchanged) instead of a generic failure, and the built-in editor names it and no longer retries it on a timer.
- Fixed Disconnect and Reconnect being cut off in the SSH session header when the pane is narrow (for example an 800 px window with the SFTP companion): they now sit in a panel of their own that is never clipped, the status keeps its text and the title a minimum width, and the session icons that do not fit leave the strip, lowest priority first, for a More menu that runs the same commands; the terminal surface is now asked to re-position itself when it is shown again, to clear a connecting veil left over it.
- Fixed a failed PuTTY or Plink launch showing the raw exception text (it names the executable path) in the status and the tab diagnostic: the message is now a fixed localized sentence chosen by the kind of failure (tool not found, access denied, other), and the log keeps only the exception type and its HResult.
- Fixed the SSH server audit tool showing the raw exception text for a failed probe, in the single-host message and in each fleet row (and its export): both now show a fixed localized sentence chosen by the kind of failure (timeout, refused, authentication, other), and the log keeps only the exception type and its HResult.
- The known_hosts import now refuses a line whose key-type label does not match the type its key carries (for example an ed25519 key labelled ssh-rsa) and says so in the import preview and in the Settings import status (the automatic startup sync only logs the refusal), instead of storing the key under the wrong type.
- Fixed the SFTP Edit command showing the raw exception text in the status bar when the editor could not be opened (it can carry a remote path or an English library message): the status is now a fixed localized sentence by kind of failure ("Could not open this file for editing.", or one that names the editor setting when the external editor could not be started), and the log keeps only the exception type and its HResult.
- Fixed the authorized_keys, fleet authorized_keys, key rotation and key deploy dialogs showing the raw exception or remote text when an operation failed (it can carry a host, a path or a server message): a connection, authentication or host-key failure now reads as the usual localized sentence of its own kind (also when a service caught it), a refused remote command, a primary authorized_keys file that was not inspected (nothing was changed) and a failed new-key verification (the old key was left unchanged) each have their own sentence, any other failure is a fixed localized sentence, and the log keeps only the exception type and its HResult.
- Settings > Import known_hosts now asks which file to import through an Open dialog that starts on your OpenSSH known_hosts file when it exists (Cancel imports nothing), instead of always reading that one file; the chosen file goes through the same import, and no host key matching or storage changes.
- The SecNumCloud ACC-01 evidence now says why an SSH server that does not offer password login was not tested ("the server does not offer the authentication method this check uses"), instead of "the check failed for an unexpected reason"; the status of ACC-01 is unchanged.
- The known_hosts import now refuses a hashed row when a @revoked rule holding the same key names that host on the same port (or its bare port-22 form), or names a wildcard host or port (a hashed row hides its host and port, so the check used to assume port 22 and missed port-scoped and literal-host rules); plain rows and connections are unchanged.
- Fixed the tab of an automatic SSH reconnect disappearing between two attempts (for the whole delay, about 25 s with the default delays, then a failed tab appearing from nowhere): the tab of a failed attempt now stays in the strip until the next attempt's tab, or the single failed tab of the last attempt, replaces it, and closing it or pressing Cancel on it ends the chain. A failed reconnect also no longer shows the raw exception text in the status bar: it is a fixed localized sentence chosen by the kind of failure (timeout, connection lost, other), and the log keeps only the exception type and code.
- The Trusted host keys list and its details dialog no longer show a hashed known_hosts entry as ":22" (the hashed name hides its real port, and the 22 was only a placeholder): they now say the port is in the hashed name; nothing stored and no host key matching changes.
- Fixed the connection status in the SSH session header collapsing to a few pixels at an 800 px window width (so "Connected" was invisible): the status is now docked next to the buttons and keeps its full text width, and the title and endpoint trim first.
- Fixed the notice of an edit kept for a reconnect being lost when another profile's session connected first: the held notice is now kept for its own profile's connected status and dropped only once taken or expired.
- Fixed a failed drag-and-drop upload to a terminal showing the raw exception text in the status bar (it can carry a remote path or a server message): the status is now a fixed localized sentence chosen by the kind of failure (timeout, permission denied, connection lost, other), and the log keeps only the exception type and its HResult.
- The copy of an unsaved inline edit that is kept in the editor's working folder (when the encrypted store cannot be written) is now named `unsaved-` followed by a random identifier and `.txt`, no longer with the remote file name.
- The question asked when you close an SFTP pane that has a file open in an external editor now has its own title, "File Open In An External Editor", instead of "Transfer In Progress" although no transfer was running.
- Fixed the Lock workspace command staying unavailable after the master password was enabled in Settings until the next start: it is now available as soon as the vault is enabled, and goes away again (without leaving the workspace locked) when the vault is disabled.
- After a Reconnect, the notice that an unsaved edit was kept is no longer overwritten by the "Connected to" status of the new session: the status now carries it as a suffix, once, for two minutes at most (nothing is shown while the workspace is locked), and the close question about unsaved editor changes now has its own title, "Unsaved Changes", instead of "Transfer In Progress".
- The unsaved inline edits that an earlier session kept when the application exited or the workspace was locked are now offered once at the next start: the Recovered edits dialog opens by itself after the main window has loaded (never over a lock screen, the onboarding overlay or another dialog; a lock waits for the unlock, another dialog skips that start), and each offered edit is marked only once the dialog is up, so it is offered once and then stays in the menu until you save or discard it.
- The notice that an unsaved inline edit was kept now also says how many were kept when another one is only in a temporary copy or lost, a warning is shown for those two cases (never while the workspace is locked or the application is closing), notices raised while the workspace is locked wait until it is unlocked, and a split pane that reconnects shows the notice in its own file view.
- Unsaved edits in the inline SFTP editor are now also kept when Windows signs out or shuts down, before the application ends, and a workspace lock records "locked" as the reason even when the pane is disposed after you unlock; the limits of this storage (a crash loses the text, the fallback copy is not encrypted, an administrator is not stopped by the access list) are listed in the security notes.
- Fixed a tunnel auto-reconnect that kept retrying after the SSH agent refused to sign (`SSH_AGENT_FAILURE`, `SshAgentRefusedException`, also when wrapped): the refusal is a deliberate answer, so the tunnel now stops and is reconnected manually, like the other non-retriable errors.
- Fixed the default-credential scan labels that still claimed more than was tested: an HTTP success to a credential is now a default credential only when the same port refuses a request without one (401, 403 or 407), any other answer to that request (redirect, 404, 5xx, nothing, non-HTTP text, a failed probe) leaves the row "Not tested" without stopping the port, and a VNC server that offers neither "None" nor VNC authentication (TLS, VeNCrypt, ARD, ...) is "Not tested" with its port stopped, instead of a changed credential.
- Fixed an SSH agent that answers a signing request with its own refusal (`SSH_AGENT_FAILURE`) ending the whole sign-in: the connection now moves on to the next agent key and the profile's other methods, without counting the refusal as a declined confirmation (no decline classification, no retry blocked); with nothing left to try the failure is reported as before, and a batch of privileged writes stops on it like it does on a decline.
- Fixed the default-credential gateway checks for HTTP, FTP, Telnet and Redis reading an empty answer as the service's: they now read the exit status of `nc` first (a gateway without `nc` leaves the row "Not tested", a connection `nc` could not make and a command that is late are error rows, none a refusal), HTTPS through a gateway is "Not tested" because `nc` cannot speak TLS, a failure of the gateway connection is reported without the exception message, and a scan-level failure shows a fixed sentence with the kind of error instead of the exception text.
- Fixed default-credential scan labels that claimed more than was tested: a PostgreSQL password request or VNC authentication (the scanner sends no password) is now "Not tested" instead of a changed credential, an HTTP port that answers a success with and without credentials is "Not tested" (no authentication required) instead of a default credential, SNMP auto-detect probes UDP 161 instead of TCP (a closed UDP port is skipped, a gateway always tests it), and the summary of a running scan no longer says the services appear secured.
- Fixed the default-credential SNMP community check treating a socket error while connecting or sending (no route, host unreachable, address not usable) as a failure after the community was sent: the community never left the machine, so the row is now a connection failure that stops the port.
- Fixed the default-credential scan reading SNMP silence and an unreachable agent as a changed community: a valid SNMP reply is now a default credential, any other datagram a changed one, the host's ICMP unreachable stops the port, and silence is reported as not tested unless the host already answered another community in the same scan.
- Fixed the default-credential scan counting a reply that is not the service's as a refused credential: FTP (a greeting other than 220), Redis (`-ERR`, `-LOADING`), PostgreSQL (errors outside SQLSTATE class 28), VNC (no banner, no security type), Telnet (option negotiation only) and an SSH server that offers no password login are now reported as not tested; FTP multi-line replies and a 230 on the user name are now read correctly, and the direct and gateway FTP checks read the same transcript.
- Fixed the SecNumCloud audit passing ACC-01 for services it never reached: an SSH or HTTP Basic check that was refused, unreachable, timed out or got no answer counted as a checked credential, so a run against unreachable hosts could pass. Such a service is now reported as not tested (a fixed reason per service, no failure text), a failure before any credential was sent stops that port, and a run with services that were not tested ends as a Warning, never a Pass or a Skipped (a Fail still wins and names the count).
- Fixed the default-credential scan sending SSH and SNMP checks straight to the host when a gateway was selected: SSH now logs in over a loopback forward opened on the gateway (host key pinned against the real target) and SNMP is asked by the gateway's own `snmpget`, reported as not supported when the gateway has none.
- Fixed accepted-changed-key handling in the host key trust store: accepting a changed host key replaced only the primary pin, so pins of the host's other key types stayed trusted and a server presenting the old key of another type was accepted with no prompt. A changed-key accept now removes every algorithm pin of that host and port (as `ssh-keygen -R` does), so the other key types are asked again the next time a server presents them; an accept of an unchanged key keeps them. The `LastSeen` refreshes done while verifying a key can no longer bring a removed pin back or overwrite a key accepted at the same moment. While the host has no plain (non-hashed) entry, hashed `known_hosts` entries of several key types for one host are now all consulted, so the right key of another type no longer raises a false "changed" prompt, and a changed-key accept removes every hashed twin of the host. Once a plain entry exists it alone decides, as before. The key types that are asked again after a changed-key accept get the "host key changed" dialog.
- Fixed an HTTP page that answers without authentication being shown as "Error" in the default-credential scan, with the summary saying "a check failed": its row now reads "Not tested" (the page has no login to test), keeps its detail, and the summary shows the "Some checks could not be run" head instead of "all tested services appear secured".
- Fixed a PostgreSQL or VNC server that asks for a password the check does not send, or an SSH server that offers no password login, being shown as "Error" in the default-credential scan, with the summary saying "a check failed": its row now reads "Not tested", keeps its detail, and the summary shows the "Some checks could not be run" head instead of "all tested services appear secured".
- Fixed an endless auto-reconnect of a native OpenSSH (`ssh.exe`) terminal session that exited with an error inside the connect window before anything was typed: it is now treated like a plink session (the reconnect panel is shown and nothing is retried automatically), and the passwordless sign-in hint stays limited to plink sessions. Covered by tests on a fake terminal session; not checked against a live `ssh.exe` run. Known residual: a native password prompt left unanswered until the server closes the connection still restarts the attempt count.
- Fixed a revocation that reported success without removing anything: removing a key from a remote `~/.ssh/authorized_keys` (single-host manager, fleet revocation, and old-key removal during key rotation) now uses one shared script that replaces the file only when a line was really removed. A key that is not there is reported as not found (and the single-host list is refreshed), a host without `awk` is reported, and an unusable exact line is refused. The script carries no CR or LF, is sent Base64-encoded and works whatever the remote login shell, lines are matched after the same trimming as the local parser (so CRLF files and indented lines work), and every other line is kept byte for byte. Known limits: lines whose edges hold non-ASCII whitespace never match, and a last line without a final newline gets one.
- Fleet revocation now serializes per remote host (normalized host and port, user left out) instead of per profile, runs only identical (profile, line) selections once (another user or profile on the same address gets its own removal), keeps rows that could not be removed with a localized reason, and honors "confirm agent signing" (prompt shows the profile's host and port, bound to the operation's cancellation token, one operation at a time while it is on).
- A certificate authority is now trusted only with explicit consent. `@cert-authority` lines of `~/.ssh/known_hosts` were loaded silently at startup, by the startup sync and by the Settings "Import known_hosts" button, and the import dialog trusted every CA of the file whatever was ticked while calling the marker unsupported. Now only `@revoked` rules (which can only narrow trust) load without asking, at every startup whatever `KnownHostsPoliciesManagedByHeimdall` says; the Settings import reports how many CA rules it left out; the import dialog lists every rule in its own section with the full fingerprint and a copy action, revocations ticked, CA rows unticked with a warning (stronger for patterns such as `*`), a CA revoked in the same file or in your stored revocation list not selectable, and Confirm enabled only with a ticked row; adding a CA in Trusted host keys asks for confirmation. A CA line that fails to parse now yields a `PolicyLineInvalid` diagnostic instead of "not supported". The trust service gained `LoadRevokedFromKnownHosts` (no default body) and lost `LoadPolicyFromKnownHosts`. If you ran a dev build, review your CA list in `Settings > SSH & SFTP > Trusted host keys`: a CA loaded silently by an earlier dev build may have been saved with your settings.
- Documented the native OpenSSH launch rules (Windows-build-only client, `SetEnv` 7.8 gate and value filtering, `StrictModern` algorithm intersection with `ssh -Q`, `IdentitiesOnly`, refused path forms) in the security, architecture and features guides and their French mirrors.
- Fixed two defects in tunnel auto-reconnect supervision. A background reconnect used to show the interactive host-key dialog when the server presented a key that was not already trusted; it now refuses such a key without asking, stops as degraded, and says so in the status bar (`StatusTunnelReconnectStoppedHostKey`), and the user opens the tunnel again to review the key. Losses are now matched to their tunnel by tracking key (new `TunnelManager.TunnelLossNoticed` event) instead of by the displayed port, so a supervised `-R` tunnel reconnects, the loss of a `-R` tunnel no longer redials an unrelated local tunnel on the same port number, and a tunnel the user closes while a reconnect is dialling is no longer left open.
- Fixed a `.cast` export that could go out unmasked by accident: the export prompt was a yes/no question where No, Esc or closing the window exported the recording with secrets included. It is now a three-way choice (`CastExportMaskDecision`): "Mask secrets" (default), "Export unmasked", or Cancel; Esc, close, Cancel and an unexpected answer all cancel, and the status line says the recording was discarded (the file dialog's Cancel says the same).
- Fixed an OpenSSH config import that retargeted a `RemoteForward` silently: `RemoteForward 9000 db.internal:5432` was imported as remote 9000 to local `127.0.0.1:5432`, and a target without a valid port fell back to the listener port. A forward is now imported only when it listens on a port (optional bind address) and targets a loopback host (`localhost`, `127.0.0.0/8`, `::1`) with a valid port, or a bare port. Other targets, unix sockets, a one-argument dynamic `RemoteForward <port>` and a target without a valid port are reported with a Warning (`RemoteForwardNotImported`) and not imported; a rejected line leaves room for a later valid one, and any `RemoteForward` line after an imported one gets an Info (`RemoteForwardExtraIgnored`) because Heimdall keeps one forward per host. Both diagnostics are localized in the import preview (EN/FR/ES).
- Kept usernames out of plink tunnel messages and logs, and the gateway and remote host out of the plink runner's validation errors: `PlinkTunnelRunner` validation errors no longer carry the username, the gateway or remote host, or the key path and reach the application as a locale key (new `ErrorPlinkInvalidKeyPath`; the existing invalid-username, host, port and key-file keys otherwise), and plink's `Using username "..."` stderr line is redacted before it is logged. Key paths still appear where the key-file sentence names them.
- Fixed the Windows OpenSSH agent pipe client trusting whatever process served `\\.\pipe\openssh-ssh-agent`. The pipe is now opened at identification level, so a pipe server can no longer impersonate the user, and its owner is checked after connecting and before anything is sent: only LocalSystem (the Win32 OpenSSH agent service), BUILTIN\Administrators or the current user may serve it. Any other owner, or an owner that cannot be read, makes the agent unavailable instead of receiving requests or private keys (typed `OpenSshAgentPipeUntrustedException`, category-only log, once per category per process).
- Fixed the sudo offer of a recursive SFTP folder delete: it was triggered by the words "permission denied" anywhere in the command's stderr, so an entry name or a login-shell message could raise the root prompt. Only a stderr line in `rm`'s error format (it starts with `rm: ` and ends with `: permission denied`, the ending compared case-insensitively) now classifies the failure as a permission error; every other failure stays a plain failure with no root prompt. Exit 127 handling is unchanged.
- Fixed several ways an OpenSSH config import read a file differently from OpenSSH. `Keyword=value` lines (`HostName=x`, `Port = 2222`, `Host=b`, `Include=conf.d/*`) are now understood, with one `=` accepted as the separator. A gateway is reused only when the parent it hangs below is the parent the chain expects (ids compared without regard to case), so `ProxyJump A,B` no longer reuses a `B` that belongs to another chain, in the same import or among the existing gateways. Jump hosts, including a jump host with no Host block, inherit the `Host *` port and user (own value first, then the Host block, then `Host *`, then 22). A jump host whose `HostName` uses a token Heimdall cannot expand now skips every host that jumps through it: the host is skipped (never imported without its gateway, which would bypass the jump host) and the preview names it. A diagnostic raised inside an included file now names that file and its own line instead of a line of the merged text. Nested ProxyJump (a jump host that has its own ProxyJump) is not included in this change.
- The OpenSSH import preview now reports what it used to drop or change silently: a `LocalForward` that cannot be imported, a `DynamicForward` with a non-loopback bind address (the port is kept and always listens on loopback), without a valid port, or repeated (the first wins), an `IdentityFile` or `CertificateFile` that keeps a `%` token Heimdall does not expand, and an `Include` that was refused (network path, outside the config or home folder, link or junction, file-count or size limit) or that matched no file. Boundary tests now cover the Include depth, file-count and size limits and the junction guards.
- Aligned the SSH documentation and three locale strings with what the code does. The agent-signing confirmation (`SshConfirmAgentSigning`) is described as covering the built-in SSH client only: connections that run through plink (including the plink retry of a single SSH gateway), external PuTTY or Windows OpenSSH (`ssh.exe`) are signed by the agent without it. The host-key, agent-pipe, remote-forward, import and plink size-session sections now match the code, every import is documented as turning agent forwarding, X11 forwarding and the RDP drive and USB redirections off (the OpenSSH import reads `ForwardAgent` and `ForwardX11` and turns both off), `DiagIncludeDirectiveIgnored` no longer says the directive is unsupported, and the audit evidence line no longer says a fingerprint was verified when nothing is compared.
- A native OpenSSH (`ssh.exe`) launch whose key or certificate path is on a network share or is a device path (`\\server\share\id`, `//server/share/id`, `\\?\...`, `\??\...`) is now refused (`OpenSshLaunchFailure.NetworkPathNotAllowed`, shown with the existing launch-arguments message) instead of leaving the path out of the `ssh.exe` arguments, which made ssh offer the agent and default keys instead of the chosen one. Copy the key to a local folder to use it.
- Fixed remote names that Windows cannot store safely reaching the local download path: an entry whose name holds a colon (such as Maildir files), a character Windows forbids (`<>"|?*`), a trailing dot or space, or a reserved device name (`aux.c`, `nul.txt`, `COM1`) is now skipped with the existing "cannot be saved safely" warning instead of writing an alternate data stream, losing its last character or opening a device. The external editor stages such a file under a cleaned name (forbidden characters become `_`, and a device name or trailing dot or space gets a `_`), and the upload still goes to the real remote path. The integrated editor's temp file name is a known follow-up and is unchanged.
- Fixed native OpenSSH (`ssh.exe`) sessions that still reconnected endlessly after the connect-window fix: ConPTY's focus-mode switch made the terminal send a focus report through the same channel as keystrokes, and the view counted it as typed input, so the connect-time suppression never applied. Replies the terminal generates on its own (focus, device attributes, cursor position (except a row-1 cursor report shaped like a modified F3), mode and status reports) are now written to the session but no longer counted as typed input, recorded in a macro or broadcast to other terminals. Side effects: the early-output diagnostic of a WinRM session may now appear where such a reply used to silence it, and an SSH.NET shell session no longer counts replies to a remote program's terminal queries as input for its connect window.
- Fixed the generated `sshd_config.d` hardening drop-in: it is now named `00-heimdall-hardening.conf` so it wins under sshd's first-value-wins rule (the old `99-` name lost to any earlier setting), and its `KexAlgorithms`, `Ciphers` and `MACs` lists keep only the recommended algorithms the audited server offered, in recommended order (the old fixed list put `mlkem768x25519-sha256` first, which made `sshd -t` fail before OpenSSH 9.9). A keyword with no recommended algorithm offered is written as a comment. `PubkeyAcceptedAlgorithms` now also accepts ECDSA keys (plain, certificate and `sk-`) and RSA SHA-2 certificates, so their users are not locked out. `HostKeyAlgorithms` follows the host keys the server offers (see the next entry).
- Fixed the generated `sshd_config.d` hardening drop-in locking out a server whose host keys are not Ed25519 or RSA: `HostKeyAlgorithms` is no longer a fixed list but keeps only the recommended host key algorithms (Ed25519, ECDSA and RSA SHA-2, with their certificate variants, in OpenSSH default order) that the audited server offered in its key exchange init. It is written only when at least one kept name is Ed25519 or RSA SHA-2; a server offering only ECDSA host keys, or none of the recommended ones, gets a comment line instead of a directive. Names are matched case-sensitively against Heimdall's own list, so nothing the server announced is ever copied into the file.
- Fixed a background tunnel reconnect that could open a sign-in (one-time code) question or an SSH agent signing confirmation with nobody there to answer it. A reconnect that runs in the background now answers no sign-in question (the stored password still goes to a plain password prompt) and refuses the agent signature when the confirmation setting is on. It then stops retrying and the tunnel is shown as `Degraded` with the reason (sign-in needed or agent confirmation needed) and a **Reconnect** button on its row. One attempt started by that click is the only time those prompts can open, as for a tunnel you open yourself. Residual: the SSH session auto-reconnect (opt-in) and a keyboard-interactive question that precedes an agent signature in the gateway's method order are not covered by this change.
- Fixed an SSH key rotation that locked out every other profile and SSH gateway using the same key: removing the old key from the server's `authorized_keys` hit them all while only the rotated profile was saved. Before the removal the dialog now lists the other saved profiles and gateways that reach the same server, port and account with the old key (compared as the connection sees them, group defaults included) and asks whether to update them too or to keep the old key on the server; cancelling keeps it, and shared read-only entries can only keep it. The rotation order moved into a tested workflow, so the old key leaves the server only after every chosen save succeeded, a cancel or a failure after the save is reported as what it was instead of as a failed rotation, and the new key is persisted as an absolute path.
- Fixed Plink tunnels that could listen beyond loopback or inherit the user's PuTTY settings: the forward is now always bound to an explicit `127.0.0.x` address, `-a` and `-x` forbid agent and X11 forwarding, and plink loads a temporary clean session (`-load`) that copies nothing from "Default Settings"; a tunnel whose session cannot be written is refused before plink starts. The listener ownership check is now exact: a listener on `0.0.0.0` is no longer taken for the loopback endpoint and the tunnel is refused as not attested (new `ListeningBeyondBindAddress` outcome). The reason of `-no-antispoof` is now documented.
- The SSH agent signing confirmation now says when it does not apply: while the setting is on, a profile that uses Plink, external PuTTY, native OpenSSH (`ssh.exe`) or agent forwarding shows a warning in its editor and the connected status repeats it (nothing is refused), and the key-lifetime wording is true for every agent (the Windows OpenSSH agent keeps a key without a limit until it is removed), with an agent that refuses a timed key reported as having refused the lifetime instead of the key.
- Fixed the OpenSSH config import resolving settings in the wrong order. OpenSSH keeps the first value obtained for each keyword across the matching `Host` blocks in file order; the import let a `Host *` block lose to a specific block whatever their order, and dropped the directives written before the first `Host` as unknown. It now applies the first-match rule (a `Host *` block counts at its position, lines before the first `Host` apply to every host, `LocalForward` lines accumulate), and a jump host that has its own `ProxyJump` is imported flat with a warning naming the target, the jump host and its parent instead of passing silently.
- A known host that presents a key of a type with no stored key (for example an RSA key when only its Ed25519 key is stored) no longer reads as a changed key: the prompt is titled "New SSH host key type", names the key types already trusted, defaults to Reject and offers "Add this key", which adds the key without replacing the stored ones; a different key of a type the host already holds is still "host key changed". The SSH "Trust this session" button is now "Trust until Heimdall closes". Removing the last trusted key of a host also clears the matching gateway `HostKeyFingerprint` so the next start does not seed it back, a gateway edit keeps the persisted fingerprint, and the Trusted host keys list refreshes when a key type is added. The prompt consumers (SSH.NET, Plink, native OpenSSH) handle the new verdict; an implementation that does not know it keeps seeing a changed key. Known residual: a `known_hosts` startup sync can import a removed key again while it is still in that file.
- The default-credential scanner and the SSH check of the SecNumCloud audit now decide on the host key before any password is sent: a key that is revoked or that differs from the stored key of the same type refuses the host (reported as a host key mismatch, remaining credential pairs skipped, nothing sent), and an unknown host or a new key type is pinned for the scan only, with its fingerprint in the result (trailing `Host key` CSV column, audit evidence line). The trust store is only read, never written.
- Fixed a `.cast` recording being lost when its session disconnected or its tab closed while recording. The stopped recording is now kept in memory only (one slot, never written to disk, never logged) with no dialog, and an "Export the last recording" action in the sidebar overflow menu and the command palette runs the same mask-by-default export prompt; cancelling that prompt keeps the recording, and it is dropped when exported, replaced by a later recording, or when the app exits.
- Fixed two sudo and shell-quoting defects in the SFTP remote scripts. A sudo delete of a folder could cross onto another file system and remove what is mounted below it: it now refuses the whole delete, before anything is removed, when the folder is a mount point or any folder inside it is on another device, and `rm` runs with `--one-file-system` as a second barrier (GNU find is now required for a sudo folder delete; a same-device bind mount is not detected). And fish, which reads a backslash inside single quotes as an escape and so breaks the quoting of a name ending in a backslash, is now detected once per connection and the operations that send a path through the login shell (server-side copy, no-overwrite and replacing uploads, recursive delete over exec, sudo operations) are refused with a clear message; browsing, plain uploads and downloads keep working. The remote editor's sudo read and save are not covered yet.
- Fixed the interactive Plink terminal inheriting the user's PuTTY "Default Settings": its temporary size session is now a clean session carrying the same fixed safe values as the tunnel session (no port acceptance beyond loopback, no agent, X11 or port forwarding, no proxy, no remote command, no logging) plus the initial terminal size, and copies nothing from "Default Settings". The profile's agent forwarding, compression and X11 options still apply through `-A`, `-C` and `-X`. If the session cannot be written, the terminal starts without `-load` at the default size, as before. Anything else set in PuTTY's "Default Settings" (proxy, key file, user name, keepalives, algorithm preferences, X11 forwarding) no longer applies to this terminal; set it on the profile.
- Fixed the remote and fleet `authorized_keys` managers inspecting only `~/.ssh/authorized_keys`: they now work on the files the server really reads (the effective `AuthorizedKeysFile`, read with an unprivileged `sshd -T` when possible, else `authorized_keys` and `authorized_keys2`), show the inspected files in the dialogs and in the CSV/Markdown exports, count other files for the last-key guard only when the effective configuration was read, and no longer claim a clean revocation for files that were not inspected. Adding a key that is already present with other options now offers to replace the line with the restricted one (the old copies in other inspected files are removed afterwards), a line that is not valid UTF-8 can be removed with an explicit "remove every line with this key", and cancelling the fleet last-key warning now cancels the whole revocation instead of revoking the entries that keep a key. Keys supplied by `AuthorizedKeysCommand` are not inspected. A file that cannot be read, is a symbolic link or is larger than 512 KiB is reported as not inspected instead of being silently skipped.
- Fixed the opt-in SSH auto-reconnect opening a sign-in, SSH agent confirmation or host key prompt nobody asked for: an automatic attempt (the session, its gateway tunnel and its SFTP companion pane) now refuses those questions, records which one was needed, and stops the chain; the tab stays with a reason (a changed host key is worded as changed, not as a generic failure) and **Reconnect**, whose click is an ordinary interactive connect. Quick-connect tabs are kept the same way. Prompts typed inside a native `ssh.exe` or Plink terminal are the program's own and are not affected.
- Fixed host key lookups that never normalized the host name: a profile spelled `WEB01.corp` against a `known_hosts` line for `web01.corp` (OpenSSH lowercases before it writes or hashes) was a first use that Accept would pin, a different case, a trailing dot or another spelling of an IPv6 address hid the stored key, and a revocation written under one spelling did not block another. Names are now compared in a canonical form at lookup time (ASCII lowercase, one trailing dot dropped, IPv6 formatted canonically, an IPv4-mapped address folded, hashed lines matched under every spelling) and the stored data is never rewritten: a key found under another spelling is trusted and refreshed where it is stored, and a revocation wins under any spelling. Two spellings that hold different keys of the same type are one changed host key for the trust service, the Plink and native OpenSSH decision, the gateway tool connector and the SFTP probe shortcut, and accepting a key forgets every other pin of the host. Gateway fingerprints are no longer seeded next to a stored spelling of the same host and are cleared under every spelling. Replacing a host key now also forgets the additional pins kept under hashed `known_hosts` tokens of that host.
- Logs now mask the account segment of paths: every log line goes through one masker in the file logger, so a profile path becomes `%USERPROFILE%\...`, another account's `X:\Users\name` becomes `X:\Users\<user>`, a path segment equal to the current user name becomes `%USERNAME%`, and a remote `/home/name`, `/Users/name` or `~name` becomes `~`, with the rest of the path kept. Exception messages and stack traces are masked the same way, and the masker never drops or fails a line. Known residuals: URLs such as `sftp://host/home/bob`, custom roots such as `/u01/jdoe`, a OneDrive root outside the profile that carries no user name, and `/root` (kept). The operations journal is not covered.
- Fixed macro recording and startup environment variables leaking secrets. A macro recording now leaves out what is typed at a password prompt (`sudo`, `ssh`, key passphrase: detected from the prompt text, with typeahead held until the next shell prompt), the macro file and its folder are written readable only by the current user, Administrators and SYSTEM, and the embedded SSH client sends the startup `export` line with a leading space so bash (`ignorespace`) and zsh (`HIST_IGNORE_SPACE`) keep it out of the shell history. Not done: the SSH env channel (the SSH library in use does not expose it, so the embedded client always takes the space-prefixed line); a no-echo prompt with no prompt word (a PIN) is not detected, and the `export` line is still echoed in the scrollback, a transcript and a running `.cast` recording. Typeahead typed while a command runs is recorded only once the next shell prompt is drawn, one line per prompt, so a prompt that is not recognised (a right-hand prompt, an unusual ending) records nothing after the first Enter: this fails closed on purpose.
- Fixed a `RemoteForward` from an untrusted profile opening a listener on the server that reaches back into this computer without asking. The OpenSSH import keeps the forward (and lists it in the import preview as one the first connection asks about), but a profile that came from a file now needs the same `ExecutionConfirmed` approval as a `RemoteCommand` before any remote forward opens, whatever the SSH mode (built-in client, external PuTTY, Plink, native OpenSSH, gateway tunnel). The connect question names the server port and the local port, and a profile that carries only a forward is asked too. Declining connects without the forward and says so in the status bar; allowing records the approval like the other connect-time questions, and a shared session is asked at every connection. The key scan, key rotation and `authorized_keys` tools open their tunnels without the forward of an unconfirmed profile, and an unconfirmed profile of any other protocol never opens one.
- Fixed the embedded SSH terminal never noticing a server that dies without closing the session (a killed `sshd`, a restarted container, a cut cable): the tab stayed "Connected" for ever, because SSH.NET ends neither the shell stream nor reports a disconnect when the connection is lost. The session now ends itself when the library reports the lost transport on the shell stream, when a write finds the connection closed, when the keepalive tick finds the session gone, and when the connection was already lost as the shell came up, and it announces one transient failure, so the existing reconnect (the automatic one when enabled, the Reconnect panel otherwise) takes over. A shell the user exits is unchanged, and a user close that wins the race stays a clean end. Residuals: with `TMOUT=0` there is no terminal keepalive tick, so detection relies on the SSH.NET keepalive (5 to 600 s, default 30) and the check at connect; a silent black hole is detected only as fast as TCP gives up; a drop inside the connect window, with the reconnect setting off, or classified as unknown still lands on the Reconnect panel; and the SFTP connect-time "Client not connected." is still classified as unknown (separate lot).
- Fixed remote file editing overwriting a change made on the server: both editors now record the size and modification time of the remote file before reading it (SFTP attributes, or `stat` on the same privileged connection for a sudo edit) and read them again before each save. A save over a changed file asks Overwrite, Reload or Cancel (Enter reloads, Cancel sends nothing and the local copy is not asked about again until it is saved again); after each save the stamp is read again so a save is never taken for a change. A sudo edit also reads the sudo setting again at every save instead of keeping the consent given at the open (Never refuses the save with a message, Ask asks once), and both privileged editor connections now refuse a fish login shell. The SFTP sudo fallback now defaults to Never when no setting is wired, instead of Automatic.
- Fixed a `known_hosts` import that silently replaced a trusted key when the file listed one host under two spellings (`[localhost]:2222` and `[LOCALHOST.]:2222`, case and trailing dot): the preview said "2 new, 0 conflicting" and the second key replaced the first one, whose settings row was then deleted. A host is now one host whatever its spelling, in the preview and in the import (both use one classifier): two different keys of the same type for it are both a conflict and nothing is written; a key of another type is an additional pin of the host; a key that differs from one stored under another spelling (primary, additional pin, orphan pin, legacy settings pin) is a conflict that names the stored spelling; a revoked key is never written. An import adds a host only when nothing is stored for it under any spelling (`TryImportNew`), never through the changed-key path that forgets the host's other pins, and a settings row that the store refuses is withdrawn again. A hashed entry is compared with the plain entries of the file and of the store by hashing each plain host (bounded: past 4 million hashes the hashed rows are shown as conflicts, with a warning), and the same key written both ways is merged into the plain line. The startup sync and the Settings import (`KnownHostsImporter` in `Heimdall.Ssh`) follow the same rules. The dialog shows "in the hashed name" in the port column of a hashed row instead of the parser's placeholder port 22. Known residuals: hashed entries of one host with different keys cannot be told apart at import (a hashed name is only comparable with a host that is written in clear); the settings and the store are not written atomically, so a concurrent trust of the same host under another spelling makes the import refuse that host loudly instead of merging; a crash between the settings merge and its withdrawal leaves a loud conflict, not a silent replacement. The Replace button of the conflict dialog still replaces every spelling, as the user asked.
- Fixed a session being cut by a plain letter: in the main window and in a floating session window, a button with the keyboard focus pressed the button whose label carries an access key when that letter was typed without Alt (typing `d` on a focused button pressed **Disconnect**, with no confirmation; `r`, `c` and `v` did the same for **Reconnect**, **Cancel**, **Close** and **View output**). These two windows now require Alt for access keys (`AccessKeyAltGateBehavior`): Alt plus the letter still works, Enter and Escape still press the default and cancel buttons, text boxes and menus still take plain letters, and dialogs are unchanged. A letter alone no longer presses a labelled button in those two windows.
- Fixed a session or profile port forward bound to the IPv6 loopback (`::1`, also written `[::1]`) failing the whole connect or hot forward with an error: the forward bind host was checked against IPv4 loopback addresses only. `::1` is now accepted for a session forward and a profile `LocalForward`, any other IPv6 address is still refused, and the gateway tunnel registry, the Plink runner and the ownership probe keep their IPv4-only rule. Saving a session forward to its profile also keeps the bind address it used instead of always writing `127.0.0.1`.
- The broadcast of a generated command to several open terminals no longer offers PowerShell and WinRM terminals (a local shell counts as PowerShell unless it is known to be cmd or a POSIX shell) when the active template is not a Windows one, because Linux text pasted there is read as PowerShell. The panel says how many terminals were left out, and the send checks the live terminals once more.
- A remote forward (`-R`) dialog now says that the server decides where the listener binds: Heimdall asks for `127.0.0.1`, `GatewayPorts yes` makes the server listen on every interface and `clientspecified` honours the loopback request. The hint shows in the new-tunnel dialog, the hot port forward dialog and next to the remote bind port of the server dialog.
- Fixed the key and account name of the SSH key actions of the Command Library (`ssh-copy-id`, show `authorized_keys`, `ssh-keygen`) accepting a value that starts with a dash or holds `..`: a leading dash was read as an option of the tool and `..` walked out of `~/.ssh` or `/home`. These parameters now carry an opt-in `refuseOptionOrTraversal` rule, applied by both validation paths and kept on edit, duplicate and sync; choice parameters and every other parameter are unchanged.
- Fixed the default-credential scanner reading as all clear when an SSH host key was not accepted: the summary now says which SSH ports were not tested: their host key was not accepted, so no credential was sent (also when the check itself failed), a refused port now shows one row instead of one per credential and no longer waits between them, and the progress bar still reaches the end. The status text of a failed session tab now wraps instead of being cut, the two host key prompt warnings point to the fingerprint "above" (it is shown over the warning), and the macro menu entries read "Start macro recording" and "Stop macro recording".
- Fixed the `known_hosts` import preview and the `authorized_keys` dialogs showing less than they knew: a long host name is now trimmed with its full text in a tooltip and a long note wraps instead of being cut, the select-all box is disabled (and no longer reads "all selected") when every row is a conflict or already known, an import refused because other pins of the host exist now reports a stored key that really differs from the presented one (it used to report the presented key itself, also when the stored pin sat under a hashed name), the last-key warning names the file the key is in instead of always saying `authorized_keys` (a file-neutral wording when the server reads every file), the files that could not be inspected go on a line of their own, and a removal target holding a carriage return or a NUL character now says so in the single-host and fleet dialogs instead of the generic "cannot be used" message (new error code `InvalidTargetControlCharacter`).
- Fixed the tunnel grids hiding where a tunnel really goes: the Local column now shows the bind address with the port (`127.0.0.2:8080`, `[::1]:22`; the bare port for the default `127.0.0.1` bind and for a remote forward) and sorts by the port, and the Gateway column shows the gateway route, also for a tunnel that is reconnecting or degraded (it showed the final host when active and the profile name otherwise). The text a screen reader falls back to for a tunnel row no longer carries its last error. The automatic tunnel reconnect now writes a log line (port and reason only) when it stops because a sign-in, an agent confirmation or a host key decision is needed. A `.cast` recording that stopped without any event is no longer dropped in silence: the status bar says it was not kept, and stopping an empty recording no longer opens an export.
- Fixed a rejected SSH or SFTP host key, or a cancelled SSH or SFTP connection (a cancelled Plink password prompt included), opening an error dialog on top of the failed tab: refusing the key or cancelling is an answer, so the tab now reports it alone (a revoked key and every other failure keep their dialog).
- Fixed the session header and the reconnect overlay of an SSH tab both offering Reconnect with the access key R, so the key moved focus between the two buttons instead of reconnecting: the header button now hides while the overlay carries the action.
- Fixed a second click on the close button of a connected tab, made while the confirmation was open, stacking another confirmation: a tab asks its close question once.
- Fixed the Plink retry after a refused sign-in being made with a key file Plink cannot read: when the profile's key file is certainly not a PuTTY key (an OpenSSH or PEM key), no password is stored and Pageant is not available, the embedded client's failure is now shown with a sentence explaining why Plink was not tried, instead of a second, later failure from Plink. An unreadable, empty or short key file, a stored password, Pageant or a server that offered GSSAPI (Plink then falls back to Kerberos) keep the retry as before.
- Fixed an SFTP sudo question that never returned after its caller was cancelled: the wait for the answer now ends with the cancellation, so the next question is asked. Known residual: the question's dialog stays open until it is answered, so a later question can stack behind it.
- Fixed the remote file editor's auto-upload failure log line carrying the text of the failure, which can hold remote content: it now records the exception type only.
- Fixed two misleading statuses in the SFTP browser. A sudo delete refused because the folder is a mount point, or holds a folder on another file system, now says so instead of the generic "the entry could not be verified" message (the script text is unchanged; the browser reads the refusal sentence at the start of a line). Opening a file as root no longer shows "Editing: file - save in your editor to auto-upload" before the "Edit as root?" question is answered: the status appears once the editor is open, and the inline editor shows "Loading..." while it prepares.
- Fixed the default-credential summary running under the export buttons (it now wraps), an SSH port whose host key changed after some credentials were already tried being reported as not tested (it is now reported as partly tested), the remote file editor's upload drain log line carrying the text of a fault (it now logs the type only), and the embedded SSH header status now gets more room. Documented that GPU overlay software can capture `Alt+R` before it reaches Reconnect.
- Fixed an intermittent failure of the default-credential scanner host key tests: their fake SSH server gave the whole key exchange 600 ms, which a loaded machine could exceed, so the scan saw a dropped connection instead of the host key. The exchange now has its own 30 s budget; the 300 ms pause after the reply is unchanged. Test harness only.
- Fixed the default-credential summary still saying "all tested services appear secured" when a check ended with status Error. A port whose check ended that way (a gateway SQL timeout or failure, a tunnel failure part-way through the scan, an unexpected exception) is now named in the summary as not fully tested, and the summary no longer claims that every tested service appears secured. A refused SSH host key keeps its own sentences.
- A trusted host key's last-seen time is now saved at most once an hour per host instead of on every connect, so connecting no longer writes the settings file each time. Any change of what is trusted (new or replaced key, changed algorithm) is still saved at once, and a refresh that is not saved no longer resets the first-seen time of an additional key.
- The source-reading guard (`SourceReadingScan`) now also recognises a read through any `SourceStatements.*` member and sanctions every anchor of a `SourceStatements.AssertStatementChain` call, in a second pass applied to the test files edited from now on. Six files that already carried such findings are exempt only until their next edit (a content hash recorded in the guard test, non-renewable); the baseline file and today's pass are unchanged, and only the sanctioned-statement counter moves.
- Fixed the last-key protection of `~/.ssh/authorized_keys2`: when the server reads the default files, removing the last key of `authorized_keys2` is no longer warned about or refused while `authorized_keys` still holds a key, in the dialogs, the fleet manager and the server-side guard (the reverse still counts per file, and a configuration that names files outside the home keeps the per-file check). A symbolic link, a directory or an unreadable `authorized_keys` does not count.
- Fixed a Plink sign-in that was refused showing as a dropped connection and being retried with the same refused credentials. The embedded Plink terminal now keeps the last lines Plink wrote to standard error (a bounded copy, not logged: it carries the account name). When Plink ends with exit code 1 and its last line is one of its closing authentication sentences (no supported authentication methods, the batch-mode prompt refusal, or the three-line "Too many authentication failures" disconnect), with nothing written to standard output after it, the panel now says "Authentication failed." with the specific reason (key refused, sign-in rejected, no accepted authentication method, too many failures) above the exit code, the reason is written in red in the terminal, the session ends with that reason alone, and no automatic reconnect is started. Any other end of the same session keeps the generic message and the retry. Fixed the status bar letting a long status message push the tunnel and session badges left over it: the message and the shortcut hint now trim inside the space the badges leave, and the full message is the tooltip.
- Fixed an automatic SSH reconnect opening the question about a profile's post-connect commands with nobody there to answer it: when the startup command, the `SetEnv` variables or the post-connect steps of a profile have not been approved (its `ExecutionConfirmed` flag, or for a shared session the stored approval of its current commands), the chain now stops before it connects, the tab says its post-connect commands need confirmation, and **Reconnect** asks the usual question. It never asks in the background, not even after an automatic reconnect has connected: unconfirmed steps are skipped and the declined status says so. Approved profiles are unaffected, and opening the saved sessions at launch still asks. The steps run only on the built-in client, so a profile whose only unconfirmed commands are post-connect steps still reconnects with OpenSSH or an external client.
- Added groundwork for keeping unsaved remote edits that a session teardown would otherwise lose: an encrypted store in the application data (DPAPI for the current user, a folder and files only the current account can open, no Administrators or SYSTEM entry) that deletes entries after 7 days. Nothing uses it yet, so behavior is unchanged.
- Replacing a file that belongs to another account (an SFTP upload or a save in the built-in editor) now goes to the SFTP sudo setting instead of ending as a hard refusal. The metadata check reports a destination owned by another account before its security label, other extended attributes or ACL (capabilities are still reported first and stay refused), so Ask first asks whether to write it as root keeping its owner (once per transfer job or document, and a yes covers every refusal reason of that scope), Automatic writes it as root and Never keeps the refusal with the line saying root was not tried. A file the connecting account owns is never offered to root because of a security label, capabilities, extended attributes or an ACL, in any mode. A privileged write that cannot keep the owner and attributes now says so in a localized message instead of a generic failure. Whether the SELinux context is kept was not measured; no live server was exercised. The probe order is covered by tests that run the real script in `sh` with fake tools.
- Fixed a declined SSH agent signature ending the whole connection with no way on: the key file and the password are tried before the agent keys, and declining an agent key now moves on to the next agent key and to any method of the profile that the server still accepts and that has not run yet; otherwise the connection fails as a declined signature. A key you declined is never offered or asked about again in that connection. After a decline no retry signs the declined key without a prompt: an authentication refusal that follows it is reported as the decline, the plink retry of a session, the plink fallback of a single gateway and the SFTP password retry are withheld, and the decline stays on the connection settings for their whole life. The prompt is no longer shown when the server has stopped offering public keys, and a declined signature stops a sudo batch. A decline after the server accepted the key can still cost the next key a prompt, and a refusal by the agent itself is not covered.
- Changed Plink in pipe mode to always run with `-batch` (this reverses the earlier rule that a key file or a stored password stays without it). A refused key, a wrong stored password, a key passphrase, a second factor or a new password used to hang on a console nobody can see; Plink now exits at once and the tab shows "Authentication failed." with the reason, without a retry loop. The stored password still travels through the password file. Measured against the bundled Plink 0.83: a correct password opens the session, a wrong one ends with "Configured password was not accepted" (now classified as a rejected password), a refused key ends with the batch closing line, and a passphrase-protected key ends the same way with or without a stored password (the password file does not supply a key passphrase). A real one-time-code prompt was not measured. A launch that carried credentials and ends on the batch closing line shows a new sentence (the server asked for more than Heimdall can answer) instead of "no password is configured".
- Fixed an automatic SSH reconnect that could repeat without end when a sign-in failed after the process had started: the attempt count was restarted by the attach of the session, so a refusal that nothing classified counted as the first attempt every time. The count now restarts only once the shell is reached: the first output of the remote shell for the built-in client and Plink, the first key typed for a native OpenSSH (`ssh.exe`) or Telnet session. A chain that never gets that far stops after the configured number of attempts and shows the disconnected panel with **Reconnect**, in tabs, quick-connect tabs, Telnet and split panes. This closes the residual noted for the native OpenSSH fix above (a native password prompt left unanswered until the server closes the connection). Covered by tests on fake sessions; not checked against a live server. Known residuals: input sent for you (broadcast, macros) counts as typing on a native OpenSSH or Telnet session, and a session whose forced command prints nothing never restarts the count.
- Fixed an automatic reconnect attempt that stayed queued when the new terminal view could not be built (a pane reconnect keeps its tab, so the next host of that tab started its reconnect count from the stale value instead of from zero): the queued attempt is now cleared whenever the host creation ends, and every path seeds the count under the same rule.

### Phase 8: Post-Phase-7 SSH audit hardening, native Windows OpenSSH ConPTY backend, fleet `authorized_keys` manager, enriched `.cast` replay, and opt-in tunnel auto-reconnect

- Hardened SSH trust, proxy, certificate, and OpenSSH config/key boundaries following the post-Phase-7 audit: enforced fail-closed outbound HTTP CONNECT / SOCKS proxy routing and suppressed DNS `SSHFP` leaks whenever a proxy is active; enforced `SshCryptoPolicy` and `@revoked` parity in `SshSessionDiagnosticFactory` and `GatewayDialog` preflight checks; carried the startup command / `SetEnv` approval from `ConnectionService` to `SshHandler` via `SshStartupTrustGate`; added single-connection `SshAuthorizedKeysSession` CRUD, option/symlink/lockout guards in `SshAuthorizedKeysService`, `SshKeyRotator`, and key deployment; fixed `-R` remote forward detection in tunnel preset promotion; surfaced `NotYetValid` and gateway user-certificate expiry warnings; imported OpenSSH `ForwardX11` alongside `RemoteCommand`/`SetEnv`; and added async `.cast` loading, WebView2 zoom scaling, and responsive timeline seek in `AsciinemaPlayerDialog`.
- Added an opt-in **Native Windows OpenSSH (`ssh.exe`) ConPTY backend** (`SshMode`, `ConPtySession`, per-profile override vs global `Settings > SSH & SFTP` default, host key decided by Heimdall before launch with the same revocation, stored-pin, trusted-CA and dialog rules as the other modes, `StrictHostKeyChecking=yes` against an ephemeral owner-only ACL `known_hosts` holding only the decided key, and localized capability notices).
- Added **Fleet `authorized_keys` Search & Selective Revocation** (`SshFleetAuthorizedKeysService`, `SshFleetAuthorizedKeysDialog`) to search `authorized_keys` across saved SSH profiles, selectively remove keys with symlink and last-key lockout protection, and export CSV/Markdown fleet inventories.
- Added **Enriched `.cast` v2 Replay** (`AsciinemaCastPlayerEngine`, `AsciinemaPlayerDialog`) with OSC 133 command chapter extraction and quick-jump navigation, ANSI-stripped full-text event search, and fail-closed `TextRedactor` masked transcript export.
- Added **Opt-in Tunnel Auto-Reconnect & Live Forwarding Metrics** (`TunnelReconnectPolicy` with bounded exponential backoff `2s`-`32s` and `AppSettings.TunnelAutoReconnectMaxAttempts` configurable 1-20, fail-closed abort on host-key/authentication/revoked/cancellation errors, per-tunnel/preset `AutoReconnect` toggle, live `ForwardedPort.RequestReceived` connection counters and activity timestamps, and `TunnelLifecycleState` visibility in the Tunnels panel).

### Phase 7: Proactive SSH cert expiry alerts, `sshd_config.d` drop-in & fleet drift, HTTP/SOCKS5 SSH proxy, `RemoteCommand`/`SetEnv`, built-in `.cast` v2 player, and expanded `sshd` lab

- Added proactive SSH user certificate expiry alerts (`SshCertificateExpiryEvaluator`) on SSH and SFTP connections (non-blocking warning when an explicit or sibling `-cert.pub` certificate is expired or expires within 30 days, blocking UNC/device paths and bounding reads to 64 KiB).
- Added ready-to-deploy `sshd_config.d/99-heimdall-hardening.conf` generation (`SshServerAuditEngine.GenerateHardeningDropIn`, with `sudo sshd -t` validation header and banner sanitization) and persisted fleet audit baseline drift tracking (`CompareAgainstBaseline`, `BuildBaseline`, Drift column & summary) in `SshServerAuditView`.
- Added outbound HTTP CONNECT, SOCKS5, and SOCKS4 proxy support (`SshProxyType`) on SSH profiles and gateways (`ServerDialog`, `GatewayDialog`, `SshConnectionFactory.BuildConnectionInfo` including host-key pre-probes, `GatewayChainResolver`, `TunnelService.BuildGatewayChainKey`, `ImportedProfileValidator`, and shared-profile exclusion).
- Added validated SSH startup commands (`RemoteCommand`) and POSIX `SetEnv` environment variables (`SshStartupCommandPolicy`, single-quoted export escaping, `SshConfigExporter` export, `ServerDialog` editor with inline validation, `ProfileExecutionTrust.CarriesPostConnectPayload` + `ExecutionConfirmed` trust gate, and shared-profile exclusion).
- Added a built-in read-only asciinema v2 (`.cast`) replay player (`AsciinemaCastPlayerEngine`, `AsciinemaPlayerDialog`) powered by the embedded xterm.js WebView2 surface with play/pause, restart, `0.5x`-`4x` speed, `<= 2s` idle-time compression, and instant timeline seeking, accessible from the SSH terminal toolbar.
- Extended opt-in real-`sshd` Docker lab integration tests (`RealSshdIntegrationTests`, `[SshdLabFact]`) covering `SshKexInitProbe` + `SshServerAuditEngine`, `SshAuthorizedKeysService` (options, dedup, removal), `SshKeyRotator` end-to-end isolated rotation, `SshShellSession` `StrictModern` diagnostics, hot `-L` forwarding, and `SetEnv`/`RemoteCommand` execution.
- Hardened Phase 7 security and UI contracts: preserved gateway hop proxy settings across `TunnelService`, `ToolGatewayConnector`, `TunnelsViewModel`, and companion SFTP profiles; wired `SshProxyPasswordEncrypted` into `VaultMigrationEngine`, export/import/`CloneWithoutSecrets` secret stripping, gateway credential preflight, `ServerDialog` memory clearing, and `SensitiveLoggingGuardTests`; surfaced `SshStartupCommand` and `SshEnvironmentVariables` visibly in `ExecutionTrustDescriber`; applied `WebView2Lockdown.Apply` and post-load navigation blocking to `AsciinemaPlayerDialog` with localized parser error codes; added inline proxy and startup-command validation with focus routing in `ServerDialog`/`GatewayDialog`; deduplicated shared endpoints in fleet drift comparison; and skipped double-quoted `SetEnv` values in `SshConfigExporter`.

### Phase 6: Post-Phase-5 SSH audit remediation, batch fleet server audit, gateway parity, remote `authorized_keys`, OSC 133 v2, and forward promotion

- Hardened SSH security boundaries across all connection paths: wired `HostKeyStore`, `SshCryptoPolicy`, `@revoked` enforcement, and agent sign confirmation into `ToolGatewayConnector` and multi-hop `RouteVerifier`; fixed cold-start null settings in `TunnelService`; made `SshAgentSignConfirmHelper` fail-closed (`primaryIsDefault: false`, shutdown-safe) and passed logical SSH/SFTP ports into sign prompts; blocked `LegacyCompatible` crypto downgrades in `ImportedProfileSanitizer`; added `SshCryptoPolicy` and `SshConfirmAgentSigning` to `SettingsImportPreview.SensitiveKeys`; and surfaced an explicit notice whenever a `StrictModern` session runs through Plink or external PuTTY.
- Hardened DNS `SSHFP`, Plink host-key resolution, and key rotation/deployment: added QNAME/QTYPE/QCLASS and bounded CNAME answer-owner verification to `SshfpMatcher`, per-server 1 500 ms failover timeouts in `SshfpLookupService`, and an `AppSettings.SshVerifyHostKeyDnsSshfp` opt-out toggle; updated `PlinkHostKeyDecider` to honor multi-algorithm pinned keys and propagate `isViaGateway`; added typed error codes and guaranteed temp-file cleanup on `chmod`/`grep` errors in `SshKeyRotator`; wired gateway routing, external credential provider lookup (KeePass/Bitwarden/WCM), UNC/device path rejection, and full localization into `SshPublicKeyDeployUiHelper` and `SshKeyRotationDialogViewModel`.
- Fixed cast redaction timestamps, PPK/FIDO2 auditing, ANSSI strictness, ReDoS bounds, and UX edge cases: made `AsciinemaCastRecorder` cross-chunk redaction span-aware so unaffected events retain original timestamps; added FIDO2 (`sk-*`) and PuTTY PPK v2/v3 parsing to `SshKeyAuditEngine`; tightened `SshServerAuditEngine` `IsAnssiCompliant` and `A+` grading to require all advertised algorithms to be `PostQuantum` or `Strong`; added ReDoS static guards (`HasUnsafeRegexConstruct`) and 4 096-char segment caps on custom terminal highlights; persisted deleted `~/.ssh/known_hosts` policies via `KnownHostsPoliciesManagedByHeimdall`; and localized Plink drag-and-drop refusal and `SshKeyAuditView` fleet reports.
- Added **Batch Fleet SSH Server Audit** (`Audit SSH Fleet` with bounded concurrency, gateway auto-routing, and HTML/CSV fleet reports in `SshServerAuditView`), **Gateway User Certificate & Crypto Policy parity** (`SshCertificatePath` and `SshCryptoPolicy` on `SshGatewayDto`, `GatewayDialog`, `GatewayChainResolver`, `SshConfigExporter`, and `SshFleetComplianceAnalyzer`), a **Remote `authorized_keys` Manager** (`SshAuthorizedKeysService`, `SshAuthorizedKeysDialog` with Base64-safe atomic symlink-refusing updates and last-key lockout protection), **OSC 133 v2 long-command completion duration & background bell alerts** (>= 10 s), and **Promote Live Forward to Profile / Preset** (`SaveAsPresetCommand` in the Tunnels panel and Tunnels tab context menus).

### Phase 5: Hot forwarding, terminal drop upload, SSH Server Audit, DNS SSHFP, FIDO2 UX, key rotation, OSC 133, asciinema `.cast` v2, and fleet compliance

- Added runtime hot port forwarding (`-L`/`-D`/`-R`) on live `SshShellSession` connections (`HotPortForwardDialog`, `SessionForwardsChanged`, individual close from `TunnelsViewModel`) executed off the UI thread, and confirmed drag-and-drop SFTP file upload onto connected SSH terminals with OSC 7 path validation (`TerminalDropPathValidator`), UI-thread overwrite prompts, and tab-unload cancellation.
- Added the 59th built-in tool: **SSH Server Cryptographic Audit** (`SSHSERVERAUDIT`, `ToolPack.Audit`) performing an unauthenticated RFC 4253 banner and `SSH_MSG_KEXINIT` probe (`SshKexInitProbe`, `SshServerAuditEngine`), ANSSI/SecNumCloud/Terrapin strict-KEX/post-quantum grading, `sshd_config` hardening guidance, gateway routing, IPv6 host handling, and localized HTML/CSV export.
- Added non-blocking advisory DNS `SSHFP` verification (RFC 4255/6594/8709 wire codec with EDNS0 DO bit, connected UDP socket, and AD flag display) in `HostKeyPromptDialog` (skipped for gateway-routed sessions to prevent split-horizon DNS leaks), full FIDO2 (`sk-*`) hardware-key and certificate UX with 30 s timeouts (omitting Win32 `SMTO_ABORTIFHUNG` on Pageant), and opt-in SSH agent signing confirmation (`AppSettings.SshConfirmAgentSigning`, `SshAgentSigningDeclinedException`) wired across sessions, SFTP, multi-hop chains, tool gateways, manual tunnels, deploy, and key rotation.
- Added a 5-phase **Guided SSH Key Rotation Wizard** (`SshKeyRotator`, `SshKeyRotationDialog`) from the SSH server context menu: refuses existing/clobbering paths, cleans up orphaned generated files on pre-save failure or cancellation, deploys via `SshPublicKeyDeployer` (with gateway support), verifies isolated authentication with ONLY the new key (`DisableAgentAuthentication`), persists the updated profile before cleanup, and atomically removes the old key from `~/.ssh/authorized_keys` with symlink, `grep` exit-code, and non-empty invariants.
- Added `OSC 133` shell integration prompt marks (green/red status markers, full marker cleanup on scroll-off, `Ctrl+Shift+Up`/`Down` navigation, Shift+right-click masked copy of the last command's output with truncation propagation and log redaction) and thread-safe asciinema v2 (`.cast`) session recording (`AsciinemaCastRecorder`) with multi-byte UTF-8 buffering across arbitrary chunk splits and optional fail-closed `TextRedactor` secret masking.
- Added an offline **SSH Fleet Compliance** panel (`SshFleetComplianceAnalyzer`) inside `SshKeyAuditView` auditing local SSH profiles, gateways, certificates (explicit and sibling `-cert.pub`), local key files (blocking `\\` and `//` UNC paths and flagging corrupt keys), and pinned/revoked host keys with sanitized CSV export.

### Phase 1: Core SSH hardening, key generation, agents, tunnels, and terminal UX

- Removed SSH username logging across connection paths and added a static logging guard test; hardened Plink host-key probing and temporary `PlinkSizeSession` cleanup.
- Upgraded SSH Key Generator (`SSHKEY`) to support Ed25519, ECDSA (P-256/P-384/P-521), and RSA in OpenSSH (`openssh-key-v1` with `bcrypt`) and PKCS#8 PEM formats, plus OpenSSH config export (`SshConfigExporter`).
- Added gateway keyboard-interactive 2FA with transport bounds, per-host agent key memory, `gpg-agent` support (Pageant compatibility), `SshAgentInspector`, public-key deployment (`SshPublicKeyDeployer` / `ssh-copy-id`), and multi-algorithm host-key storage.
- Upgraded `ServerHealthMonitor` to a single multiplexed `LC_ALL=C` shell exec collecting CPU, RAM, swap, disk, uptime, and load average across GNU/Linux and BusyBox/Alpine hosts; added manual SOCKS5 (`-D`) and Remote (`-R`) tunnels in the Tunnel Panel.
- Added configurable terminal scrollback, case-sensitive and regex terminal search, background-tab bell alert, and decomposed `EmbeddedSshView` and `SshHandler` into focused partial classes.

### Phase 2: OpenSSH certificates, active agent management, presets, companion SFTP, and highlights

- Added per-gateway agent key picker in `GatewayDialog`, per-algorithm Known Hosts revocation, and localized public-key deployment from `SshKeyAuditView`.
- Added saved tunnel presets (`SavedTunnelPresetDto`) in `TunnelsViewModel` and direct SSH session port forwards (`-L`/`-D`/`-R`, `SshLocalForwardSpec` with IPv6 round-trip support).
- Shared the active companion `SshClient` for SFTP exec channels (`SharedSshClientExecCommandRunner`), reused pinned host keys, and added SFTP keyboard-interactive 2FA support.
- Added OpenSSH v01 host certificate parser (`OpenSshCertificateParser`) and cryptographic verifier (`OpenSshCertificateVerifier`), `@cert-authority` auto-trust, `@revoked` enforcement (certificate, CA, and subject-key fingerprints), startup and import policy loading, and certificate auditing in `SshKeyAuditEngine`.
- Added active SSH agent management (`IMutableSshAgent`, `SshAgentManager`, `SshAgentKeyPayloadBuilder`) for OpenSSH Agent and Pageant (add key with optional TTL, remove key, remove all) with explicit zeroing of private-key wire and shared-memory buffers.
- Added safe real-time terminal regex log highlights with configurable color rules in Settings and a live toolbar toggle, further split `EmbeddedSshView` (`Broadcast`, `LocalizationAndStatus`, `WebViewMessaging`), and added opt-in Docker `sshd` integration tests (`RealSshdIntegrationTests`, `[SshdLabFact]`).

### Phase 3: Crypto diagnostics, direct `-L` editor, zero-reprobe companion SFTP, `Include` expansion, and polish

- Added live SSH session crypto diagnostics (`SshSessionDiagnostics`, `SshShellSession.GetDiagnostics()`, `SessionInfoButton` tooltip/copy with weak-algorithm warning) and active ON/OFF visual state on `HighlightsToggleButton`.
- Added a direct SSH local port forwards (`-L`) multiline editor with inline validation in `ServerDialog`, preserving `SshLocalForwards` for non-SSH profiles.
- Wired `PreResolvedHostKeyVerifier` for zero-reprobe companion SFTP handoff (still enforcing `@revoked`) and hardened trusted-CA certificate verification to hard-reject invalid, expired, or tampered certificates with zero TOFU fallback.
- Surfaced an active `@cert-authority` and `@revoked` policy summary badge with tooltip in `Settings > SSH & SFTP > Trusted host keys`.
- Added safe recursive `Include` expansion (`OpenSshConfigParser.ParseFile` in `OpenSshConfigParser.Includes.cs`) with globbing and depth, file-count, size, cycle, traversal, ancestor-reparse-point, UNC (`\\` and `//`), and `Match`-scope guards.
- Added a confirmed **Clear Agent** action in `SshKeyAuditView` and classified Pageant TTL refusals distinctly (`LifetimeNotSupported`).

### Phase 4: Audit remediation, crypto policies, PKI management, user certificates, PPK v3, OSC 52, and live agent inspector

- Enforced fail-closed `@revoked` checks on Plink host-key decisions and hashed `known_hosts` tokens (`IHostKeyTrustService.IsRevoked`, `OpenSshHostPatternMatcher`), tightened OpenSSH certificate principal matching to exact case-insensitive comparison, added non-reconnectable `HostKeyRevoked` and `HostCertificateInvalid` failure codes, persisted `@cert-authority`/`@revoked` policy rules and multi-algorithm additional host keys in `AppSettings`, removed parse-time trust mutation from `KnownHostsImporter`, and pinned CA-trusted `HostKeyBlob` across companion SFTP handoffs.
- Scoped `OpenSshConfigParser` `Include` directives so trailing `Host`/`Match` blocks cannot leak into parent directives, wired direct `-L`/`-D`/`-R` arguments on Plink/PuTTY sessions, isolated remote-only `-R` tunnel tracking keys in `TunnelManager`, tore down session port forwards on remote disconnect with failure warnings, added `CommandTimeout` and `csh`/`tcsh`-safe `env LC_ALL=C` execution to `ServerHealthMonitor` and `SshPublicKeyDeployer` (with gateway tunnel support and `<keyType> <keyBlob>` deduplication).
- Enabled native SSH.NET `zlib@openssh.com` compression, added configurable `SshCryptoPolicy` (`Standard`, `StrictModern` SecNumCloud/ANSSI, `LegacyCompatible`) globally and per profile, surfaced a post-quantum hybrid KEX badge in the SSH toolbar, and unified SSH agent error localization.
- Added interactive `@cert-authority` and `@revoked` PKI management in `Settings > SSH & SFTP > Trusted host keys`, OpenSSH user certificate (`-cert.pub` / `CertificateFile`) authentication with auto-discovery and config import/export, and PuTTY PPK v3 (`Argon2id` + `aes256-cbc` + `HMAC-SHA-256`) export in `SshKeyPairGenerator`.
- Added configurable terminal regex highlight rules (`TerminalHighlightRuleDto`) in Settings, opt-in write-only OSC 52 clipboard bridging (strictly blocking `?` read queries and capping payload at 128 KiB), session-bound direct forwards visibility in the Tunnels panel, and `/proc/net/dev` network RX/TX rates plus configurable poll interval in `ServerHealthMonitor`.
- Added configurable SSH agent lookup timeout (`SshAgentLookupTimeoutMs`), context-menu **Deploy SSH public key...** on SSH profiles, and a live **Loaded SSH Agents** inspector panel in `SshKeyAuditView`.
- Fixed the metadata check of a replacing SFTP upload refusing every file on Debian and on any server where an ordinary user has no `sbin` directory on its PATH: `getcap` (installed in `/usr/sbin`) was reported missing. The probe now looks for `getcap`, `getfattr`, `getfacl`, `stat` and `id` only in a fixed list of absolute directories (`/usr/sbin`, `/usr/bin`, `/sbin`, `/bin`, `/usr/local/sbin`, `/usr/local/bin`, system directories first), never on the PATH or in the shell functions of the remote account. A server without `attr` or `acl` installed is still refused, and the message now names those directories. Each refusal also writes one log line with the verdict and the exit status, without the path or the server's text. A failed save of the integrated editor is now shown in the editor's own notice area (it appeared only in the pane status line, which is collapsed while the editor is open), with one log line that holds the exception type and the masked path, never the remote message or the file content; a failed reload after an edit conflict is shown there too.
- Fixed a known_hosts import that counted a key as already trusted when the only thing holding it was a pin under a hashed token with no main key (an unattached hashed pin), a pin that never trusts a key on a connection. The import preview now shows such a key as a refused conflict (no stored key shown, note to confirm it on the first connection), the import writes nothing for it and counts it as skipped, and the startup sync and the Settings import report it in a separate count with no Keep or Replace row. A hashed line whose own token holds the pin is refused the same way, and the Settings Replace choice can no longer trust a key through a row that compares a stored key with itself. A line re-hashed with a new salt (`ssh-keygen -H`) cannot be correlated with the old token and still imports as a new host.
- Fixed the default-credential scanner reporting a service it could not reach as a changed (secured) credential (TCP services; SNMP is unchanged). A connection that is refused, unreachable, times out, fails DNS or TLS, or closes before the service answers is now an `Error` row saying the credentials were not tested, the summary names its port and never says the services appear secured, and a failure before any credential was sent stops that port instead of trying every pair. An HTTP answer other than 401, 403 or 407 (a 503, a 404, an empty reply) is no longer a rejection, and a failed check on the gateway route no longer puts the exception message, which can carry the tested password, in the Detail column, the copied report or the CSV export.
- Unsaved edits in the inline SFTP editor are now kept, encrypted for your Windows account, on this computer when their pane is torn down without your consent (a reconnect, a workspace lock, an application exit that did not ask you about that edit): the text you typed is no longer dropped with the session. A close or an exit you confirmed by answering the unsaved-changes question still discards it, as before. If the encrypted copy cannot be written, a temporary copy readable only by you is kept beside the editor working copy for about a day. This release keeps the text and says so on the status line.
- Added the **Recovered edits** dialog (sidebar menu and command palette) to open the unsaved remote edits kept on this computer: a list of file, server, folder, time and reason, a read-only preview of the selected text, **Save as** (written in the file's own encoding and byte order mark, the kept copy deleted only after the file was written, kept with a message if the write fails) and **Discard** (asks first). The entry is available only while something is kept and the workspace is unlocked, and the dialog closes when the workspace locks.
- Fixed tunnel failures showing English library or gateway-chain text (a circular or too deep gateway chain, an unexpected error while preparing a tunnel or reconnecting it) in the status bar and the connection state: they now show a fixed sentence in your language chosen by the kind of failure, and the log keeps only the exception type and its code.
- Fixed Settings > Import known_hosts counting a conflict you chose to replace as "replaced" when the import refused it (its key does not match its key-type label): such a conflict now stays as it was and is counted as kept.
- Fixed a save made in the external editor being silently lost when it had not reached the server yet (a failed or refused upload, a save inside the two-second debounce, a conflict answered Cancel, a rejected host key, or an upload still running) and the pane was closed, the file was opened again, the connection was reconnected or the workspace was locked: the staged copy is now kept on this computer for 7 days (the retention of recovered edits) instead of being deleted, the status says so with the file name, and closing the pane asks a stronger question when a save is unsent; a copy that was sent, or answered for with Reload, is deleted as before.
- Fixed the SFTP no-clobber failure warning naming the server host and port in the log: it now carries only the failing step, the exception type and HResult, and the source test now requires the host and port to be absent.

## 2026-11-27: Reused RDP controls, keyboard after a tab close, self-update relaunch waits on the application (v2026.112701)

Merged as #906 to #909. The user-facing summary is in the release notes.

### Relaunch test sandbox keeps exited stand-ins (#906)

- The relaunch script test sandbox keeps the exited stand-in processes until it is disposed, so Windows cannot hand
  their ids to another process while a test waits on them. Fixes the intermittent
  `Execute_HashMismatch_RefusesAtTheMandatoryGate` failure that recorded `ApplicationStillRunning`. Test harness only.

### Self-update relaunch waits on the application itself (#907)

- `UpdateRelaunchSpec` gets a required `ProcessStartTimeUtc` (FILETIME); `Build` refuses a value <= 0 and a wait
  timeout whose milliseconds do not fit an int. `IUpdateInstallerHost` supplies the start time.
- The script opens the process once, reads its handle first, compares its start time (one second tolerance) and
  waits with `WaitForExit`. An id that belongs to another process, or a process that cannot be opened, counts as
  exited, and the transcript says so. `Wait-Process -Id` is gone.
- The CI flaky test inventory (EN and FR) lists the new `CIUnstable` case.

### Reuse of RDP controls that carried a password (#908)

- `IReusableHost.IsDisconnectSettled` (COM `Connected == 0`). `ReusableHostPool` keeps a reusable but unsettled host
  in a settling list, resets and pools it once settled, and disposes it if it became unusable or is still connected
  after 10 s. `PooledRdpHostProvider` polls every 250 ms while anything settles.
- `IHostParking<T>`: a settling host is parked in one hidden, never shown tool window, its handle forced, and
  `Disconnect()` repeated. Every exit from the settling list unparks first; a throw disposes the host. Idle plus
  settling hosts count against the capacity.
- Diagnostics: the `Disconnect()` HRESULT, `DescribeSettleState()`, `OnHandleDestroyed`, and the handle state around
  `FormsHost.Child = null`.

### RDP teardown follow-ups (#909)

- `DisconnectIssueTracker` records whether `Disconnect()` returned since the last `Connect()` or reset; parking calls
  `RdpActiveXHost.EnsureDisconnectIssued()`, which repeats the call only when none was issued. Removes the
  `hr=0x80004005` warning logged on every close.
- `EmbeddedRdpView.ClearHostChild` gives the focus to the owning window before `FormsHost.Child = null` when it sits in
  the host or a child (`RdpHostFocusPolicy`). `GetFocus`, `IsChild` and `SetFocus` move to `WindowNative`.
- Not changed: a session abandoned by the connect watchdog still times out after 10 s and is disposed.

## 2026-11-26: Language switch fixes, import preview hardening, folder move undo rank (v2026.112601)

Merged as #901 to #904. The user-facing summary is in the release notes.

### Recipe leftovers (#901)

- `RecipeToolViewModel` and `RecipeFieldViewModel` keep errors as a wording (a function, not a finished string), so
  a language switch rewords the row count, the truncation line, the general error and the field errors. An edit
  that clears a field error also forgets its wording; a queued rewording after the tab closed does nothing.
- `SidebarViewModel.RefreshLocalization()` rebuilds the tool list (category headings and tool rows) on a switch;
  expansion state, favorites and a typed filter are kept.
- `SettingsImportPreview` passes imported and current string values (single values, lists, tool name and program,
  shared source name and path) through `UntrustedText.MakeVisible`, so a line break or a bidi control cannot fake a
  line in the confirmation. A value is still cut at 60 characters and an escape is never split.
- `SettingsViewModel.RecipeFolders`: the final path of an added program folder is resolved off the UI thread; the
  button is disabled meanwhile and a neutral line shows (new key `RecipeFolderChecking` in en, fr, es). The folder
  is checked again against the current list afterwards, nothing is added if the panel was closed, and there is no
  timeout that could accept a folder as written. Nine existing folder tests now await the async command.
- Not reproduced: the unsaved-changes prompt after a language switch and Save, twice, also with the Recipes card
  shown first. Most likely caused by the exception #899 fixed.

### Texts that kept the old language (#902)

- `ConnectionViewModel.RefreshLocalizedText()` rewords tab accessible names, group labels and the session load
  notice; the shell calls it on every switch. The close button name used to lag one switch behind.
- `SessionPaneModel` carries how a tool tab title and its ready status are worded. On a switch a pane is reworded
  only while it still shows the last text that wording produced, so a renamed tab or a status written since is
  kept. The wording is an explicit opt-in: a title that is user data never gets one. Split and floating panes are
  covered. One failing pane wording is logged and skipped.
- The main status bar "<tool>: Ready..." line is reworded; a status a feature wrote itself is kept. The settings
  search is run again after a switch, so the count and the position hint match.
- Known, unchanged: free-text statuses a feature writes itself stay in the old language.

### Language change on the UI thread (#903)

- Cause: `LocalizationManager.SwitchLocaleAsync` raised `LocaleChanged` on the pool thread that finished reading the
  language file; views writing their controls from the event threw, the exception stopped the later subscribers,
  and the settings panel treated it as a failed switch ("Language not changed").
- The load is now awaited without `ConfigureAwait(false)`, so the event is raised on the caller's context (the
  dispatcher in the app, inline without a context). The file is still read off the UI thread.
- Each subscriber runs on its own: one that throws is logged (target, type, method) and the others still run. Only a
  load or precondition failure still fails the switch, before the string table is swapped. The existing
  per-subscriber dispatcher marshalling is kept.
- `WpfTestHost.SwitchLocale` would now deadlock when blocking inside the dispatcher: it pumps a nested frame on the
  dispatcher thread and uses `InvokeAsync` from other threads. One markup test runs its switch through
  `Task.Run`, assertions unchanged.
- Not changed: the swap of the string table and the current locale is still not atomic for a reader on another
  thread; this predates the change.

### Folder move undo keeps the manual rank (#904)

- Moving a folder still drops its rank, as the existing tests pin. The dropped entry and the sibling entry that
  followed it are now captured inside the settings merge, under the settings lock (`FolderOrdering`).
- After the reverse migration succeeds, undo inserts the folder before that sibling; if the sibling is gone, after
  the last ranked sibling; if the old level has no ranks left, nothing is restored, so the folder never outranks
  siblings that became alphabetical. A refused undo restores nothing. Sort A-Z and rename undo are unchanged.
- The two settings writes of an undo are separate: a failure between them leaves the previous behaviour (unranked).

### Verification

- Build with no warning, format check clean. `Heimdall.App.Tests`: 14513 passed at the last PR.
  `Heimdall.App.UiTests`: 344 passed, 3 skipped as before (last run in #903). `Heimdall.Core.Tests` green except
  `HttpHealthProbeTests.AnUnknownName_IsADnsFailure`, which depends on the DNS of the machine.
- Seen on screen with a test data folder: #901 recipe tab and sidebar reworded, a program folder added through the
  async path; #902 and #903 Hash Generator tab, status bar and settings search reworded, no failure dialog.
  Not seen on screen: the import preview with a control character (#901) and the folder move undo (#904).

## 2026-11-25: Tool packs, recipes, and packages without the Notes editor source (v2026.112501)

Merged as #887 to #899. The user-facing summary and the upgrade notes are in the release notes.

### Tool packs (#889, #890)

- `ToolPack` on `ToolDescriptor`: Core (Command Library, Notes, permanent), Essentials (26), Network diagnostics
  (15), Administration (5), Audit and reconnaissance (10). The registry keeps the full catalogue, so a saved entry
  of a hidden tool still resolves its name and icon.
- `IToolAvailability` is the one decision, checked before anything is opened, reused or built:
  `MainViewModel.OpenToolTabAsync`, `SplitService.SplitSessionWithTool`, and a backstop in
  `EmbeddedSessionManager.CreateToolControl`. Listings read one projection (`ToolAvailabilityExtensions`).
- `ToolPackPolicy` reads `ToolPack<Name>` = `0` under `HKLM\Software\Policies\Heimdall`; the switch then reads off
  and locked, and the stored user choice is left untouched. The privilege launcher refuses under a policy that
  forbids the Audit pack.
- `config/settings.default.json` disables the Audit pack on a fresh install; an existing settings file has no
  `disabledToolPacks` key and keeps every pack on. No settings schema change.
- A saved tree entry of an unavailable tool is dimmed, with the reason in its tooltip, spoken name and detail pane;
  the detail pane disables "Open in Tab" and the command palette dims the row (#890).
- A tool whose open fails is no longer recorded as recent. Documented in `docs/SECURITY.md` as a convenience for
  administrators, not a security boundary, with its known limits.

### Recipes (#891 to #896, #899)

- New pack Recipes (policy value `ToolPackRecipes`), off on fresh and existing installs. Import, replace, export
  and remove from Settings behind a preview of the resolved program and every argument. A settings import cannot
  turn the pack on silently, nor under a policy that forbids it.
- Program resolution: under the Windows folder, Program Files, or a user-added folder. Under Windows and Program
  Files the file and every parent are refused when a non-administrator can write them or when their owner is not
  the system, the Administrators or the installer service (#893). A user-added folder is checked in its written
  and final form; a link to a drive root and a mapped network drive are refused (#893). A notice says when an
  added folder equals, lies under or contains one of the protected roots (#892).
- One token is one argument; no shell, no command line built by concatenation, an interpreter deny-list as a seat
  belt. Only `{Host}` and `{Port}` come from the session. Values and the program name are checked for separators,
  control characters and look-alike characters in the ANSI code page (#894).
- A run is placed in a job object with a timeout and an output cap, in a work folder per data directory. The
  program is compared with the one stored at import off the UI thread; Stop, a pack turned off, a replaced recipe
  and a closed tab prevent the start, and Stop shows "Stopping..." at once (#894, #896).
- The validator counts the tokens the expander can produce, not the tokens written. Recipe files are read once,
  capped, on one handle, for the import, the stored file and the index; a failed replacement no longer writes an
  empty file (#894).
- File format settled before release (#895): `whenFalse`, `min` and `max` compared exactly, translatable `hint`,
  `csvSeparator`, output encodings `ansi` and `utf16le` (one leading byte order mark dropped per stream); `labels`
  renamed `translations` with `fieldLabels` and `fieldHints`; an unknown icon key of valid shape shows the default
  icon. Refused: `required` on a switch or next to a default, an unused field, an optional field without default
  inside a switch, standard error merged into `csv` or `json`, case-only duplicate language tags, duplicate
  success codes, non-canonical numbers, a blank default.
- `tests/Heimdall.Core.Tests/Recipes/FormatLock/v1/` pins 37 accepted and 71 refused samples with what they parse
  and expand to, guarded by `MANIFEST.sha256`.
- `TabularOutput.SanitizeCell`: copied cells and headers that a spreadsheet would read as a formula get a leading
  apostrophe (a leading double quote too), embedded tabs and line breaks become spaces. External tool tables go
  through the same rule (#893).
- Settings names why a stored recipe did not load: file changed, not accepted by this version, missing,
  unreadable (#896).
- The settings panel, the recipe list and a recipe tool reword through `IUiDispatcher` after a language change:
  the localizer raises it on a pool thread, and rebuilding the bound recipe list there failed the switch (#899).
- `docs/TOOLS.md` holds the format; `docs/SECURITY.md` the threat model and its limits, including the trusted
  accounts, the conditional and deny entries, and double-byte code pages (#898). README, user guide and
  architecture describe packs and recipes in English and French (#897).

### Shared dialog (#896)

- `MessageDialog` sets its window title from the caller's title, or the application name when blank, so screen
  readers and UI automation name every confirmation.

### Packaging (#888)

- `Build.ps1` no longer copies the working-tree `Assets` folder over the published one, which put back
  `Assets\milkdown-editor` and the build machine's `node_modules` (6591 files, 70 MB per edition in
  v2026.112201). The project's `Content` items are the only list.
- `scripts/StagedPayloadGate.ps1` stops the build in every mode, before anything is archived, if the staged folder
  holds a tree the project excludes or any `node_modules`. `scripts/Test-StagedPayloadGate.ps1` runs in CI.
- `installer/innosetup.iss` removes `{app}\Assets\milkdown-editor` on upgrade; `InstallerStaleFileGuardTests`
  requires that line. The MSI needs nothing (`MajorUpgrade`). ZIP users are not cleaned.
- A Debug build through `Build.ps1` no longer carries `Assets\drawio`. Release is unaffected.

### Tests (#887)

- `SensitiveLoggingGuardTests` states its two credential logging regimes in the comments instead of citing a
  file outside the repository.

## 2026-11-22: Notes no longer lose text typed during a save, updates check every redirect, and closing sessions is safer (v2026.112201)

Merged as #862 to #885. The user-facing summary and the upgrade notes are in the release notes.

### Notes (#863)

- `NotesToolViewModel.TrySaveCurrentNoteAsync` no longer sets `IsDirty = false` unconditionally. A document
  revision (`_documentRevision`) is bumped on every content or path change; a save marks the note clean only when
  the path and the revision are unchanged, and repeats (up to 3 passes) while edits keep arriving. Pre-switch flows
  carry the edits.
- A mutation gate (`_noteMutationGate`) serialises saves with delete, rename and move of the open note. The
  synchronous close path skips a note being deleted (clean) and refuses one being renamed or moved (existing
  discard dialog). Rename and move load the rewritten file when no edit arrived meanwhile, so the next autosave no
  longer reverts the rewritten heading.
- `NotesToolView`: editor content read after an await is dropped when another note was opened; the plain editor
  goes through `TryApplyEditorMarkdown`.
- `NoteFileWriter` writes through a hidden temporary file in the same folder (`*.md.<8hex>.tmp`, UTF-8 without BOM,
  flushed) swapped in with `File.Replace`; after retries it falls back to `File.Move(overwrite)`, then to an
  in-place write. No ACL change, so notes in shared or synced folders keep their permissions. Orphaned temporary
  files older than a day are swept on the first listing.
- `NotesStorageService` picks the unique names for new, duplicated and linked notes, and for move and rename,
  inside the storage write lock.

### Log viewer and terminal (#862, #864, #865)

- `LogFileScanner` (Heimdall.Core/LogFiles) streams the log file on a background task. `LogCursor` keeps a
  persistent decoder, detects and skips the BOM, keeps the unterminated last line provisional, and returns
  `LogScanStatus.Reset` when the file shrinks or its first 1 KB changes. Lines are capped at `MaxLineChars` (4096),
  only the last `MaxLines` (10000) matching lines are kept with their highlight ranges, and a filter timeout stops
  the scan (`LogScanStatus.FilterTimeout`).
- `LogViewerView` loads, filters and tails through the scanner with a generation counter and cancellation, drops
  stale results, keeps no file handle, re-filters when the case option changes and turns undo off on the read-only
  view. Locale keys `ToolLogViewLoading`, `ToolLogViewErrorRegexTimeout` and `ToolLogViewLineTruncated` (en/fr/es).
- `TerminalOutputCoalescer`: terminal output bytes are appended under a lock and one flush is scheduled when the
  buffer becomes non-empty; the flush posts the concatenated bytes in slices of at most
  `DefaultMaxRawBytesPerMessage` (256 KB). No timer, so echo latency is unchanged. `PostTerminalMessage` drains
  pending output before any control message, and the coalescer is closed on dispose and when the WebView becomes
  unavailable. `base64ToBytes` in `terminal.html` and `vnc.html` uses `Uint8Array.fromBase64` when available.
- `TerminalFontFamilyFormatter` quotes each family, leaves CSS generic keywords bare, drops names that could break
  out, and fills `TERMINAL_FONT_FAMILY_JSON` (script) and `TERMINAL_FONT_FAMILY_CSS` (style) in `terminal.html`: a
  quoted font list such as `'Cascadia Code', Consolas` no longer breaks every terminal tab.
- Airspace: the RDP `TransientToast` now lives in a `Popup` (`TransientToastPopup`) anchored on `SurfaceContainer`,
  made click-through and non-activating through `WindowNative`, and closed when the surface hides, on tick, and
  when the window is deactivated, moved or minimized. The VNC and web loading bars moved into the header row.
  `MainViewModel.IsSessionHostVisible` is also false while onboarding is visible or an .rdp file is dragged over
  the window. The airspace rule in `docs/ARCHITECTURE.md` (and `docs/fr/ARCHITECTURE.md`) records the popup
  caveats.

### Sessions (SSH, VNC, Citrix) (#866, #867, #868, #873, #879)

- `SshShellSession.ReadLoopAsync` awaits the read through `WaitAsync(cancellationToken)`: SSH.NET's `ShellStream`
  inherits `Stream.ReadAsync`, which ignores the token once the blocking read is parked, so closing an idle session
  logged "read loop is still running". Teardown now runs inline in `Disconnect` and `Dispose`.
- `HostKeyStore.RemoveKey` raises the new `KeyRemoved` event when a durable key is actually removed, and `App`
  forwards it to the host key persistence next to the existing wiring, so a replaced hashed known_hosts entry no
  longer comes back at the next start.
- `TunnelLease` (IDisposable): `Dispose()` releases the gateway tunnel reference once unless `Transfer()` handed
  ownership away; `Release()` is idempotent and thread-safe. `SshHandler.ConnectAsync` takes it with `using` and
  transfers it only after the `Connected` transition, so a throw between the tunnel setup and the try block no
  longer leaks the reference; `ConnectSshExternal` and `ConnectSshViaPlinkAsync` take the lease too.
- `EmbeddedVncView`: `_disposed` (volatile) is checked after each start-up await, first in the catch, in and after
  the `EndAttempt` dispatcher call, in `ShowReconnectOverlay` and in `OnWebMessageReceived`; the reconnect overlay
  takes keyboard focus. `vnc.html` gets a meta Content-Security-Policy (`default-src 'none'`, loopback websocket
  only). The web console starts its initialisation only when none is in flight (`_initTask`), so Reload can retry a
  failed one and `CertificateRemoved` is subscribed once.
- `EmbeddedCitrixView`: `if (_disposed) return;` is the first statement of the four window-capture lambdas and
  precedes `StartAuthWatch`; the timeout fallback goes through `ShowExternalFallbackUnlessDisposed`. `Dispose` runs
  its 8 teardown steps through `RunDisposeStep`, each in its own try/catch, order unchanged; failures are logged
  with the full exception (session terminate as an error).

### SFTP (#869, #881, #882)

- `PrivilegedFileTransfer.BuildShellBody` (atomic write and no-follow read) escapes the path with
  `PathEscaper.EscapeForLoginShell`, so a `!` in the path no longer triggers history expansion under csh and tcsh.
- Refactors, byte-identical output: the five inline `EscapeForShell(x).Replace("!", ...)` copies in
  `PrivilegedFileTransfer` and the sudo rename probes (`SudoRenameCommands.BuildExistenceProbe` /
  `BuildDirectoryProbe`, in `EmbeddedSftpViewModel`) call `EscapeForLoginShell`; the private `EscapeHeldArgument`
  is removed.

### Security hardening: updater (#872)

- The updater `SocketsHttpHandler` sets `AllowAutoRedirect = false`.
  `GitHubReleaseClient.SendFollowingAllowedRedirectsAsync` (release lookup, asset text, asset stream) follows at
  most `MaxRedirectHops` (5) hops by hand: relative `Location` resolved, each hop https and allowed (GitHub asset
  hosts for assets, exactly `api.github.com` for the lookup), the final URI re-checked, refusals raised as
  `RedirectRefusedException`.
- `UpdateService` caps the download at the asset size from the release JSON (declared length and bytes copied),
  with a 1 GiB ceiling when the size is unknown. When the cap is hit because the release was republished during the
  download, the existing "release superseded" diagnosis still runs and reports it.

### Security hardening: file share (#874)

- `EphemeralFileServer` sends `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer` on every
  response (listing, files, 401/403/404/405/500). `.html`, `.htm`, `.svg`, `.xml` and `.xhtml` (any case) also get
  `Content-Security-Policy: sandbox; default-src 'none'`; PDF is not sandboxed, so the inline viewer keeps working.
- `ConfigManager` reads the live document through `OpenSharedRead` (`FileShare.ReadWrite | FileShare.Delete`), so
  an atomic save of `servers.json` succeeds while a read is in progress.

### Security hardening: WebView2 (#873)

- New `WebView2Lockdown.Apply`, used by the SSH, VNC, web console, Diagram and Milkdown hosts: DevTools, autofill
  and password autosave off, host objects off, external protocol launches cancelled (logged), popups handled and
  delegated to the host's own policy. Re-applying disposes the previous subscription. See also the VNC items under
  Sessions.

### Security hardening: privilege launcher (#870, #876, #885)

- `PrivilegeLauncher` no longer trusts a process by name alone: the candidate token is opened with `TOKEN_DUPLICATE
  | TOKEN_QUERY` and checked by `IsAcceptableToken` (via `TokenMatchesLevel`): the user must be LocalSystem, and
  for the TrustedInstaller level the TrustedInstaller service SID must be among the groups. A failed candidate is
  skipped (debug log: pid and level only).
- `LaunchAsTrustedInstaller` acquires a SYSTEM impersonation token (`SystemImpersonationCandidates`), impersonates
  it on the current thread, and opens and duplicates the TrustedInstaller token inside that context
  (`AcquireTokenWhileImpersonating`), because the TrustedInstaller token's DACL refuses `TOKEN_DUPLICATE` to an
  elevated administrator on Windows 11 build 26300. `RevertToSelf` always runs in `finally`; if it fails the launch
  fails closed and the probed token is disposed.
- `PrivilegeLauncherView.FindUnder` enumerates with `MaxRecursionDepth = 1` (named constant
  `FallbackSearchMaxDepth`) and `IgnoreInaccessible = true`, so the pwsh fallback search is one folder deep as
  documented.

### Network diagnostics (#871)

- `InputValidator.IsValidDiagnosticHost`: any `IPAddress.TryParse` value, or a trimmed name matching the
  `DiagnosticHost` pattern (`^[A-Za-z0-9_][A-Za-z0-9_.\-]*$`), IDN names through their ASCII form (`IdnMapping`); a
  leading `-` is refused. New `SnmpOid` pattern: numeric OIDs or symbolic names with an optional `MODULE::` prefix.
- Validation in `PingStatsEngine` and `SnmpWalkerViewModel`, and again at the sinks (`PingService.PingAsync` with a
  gateway, `PingViaTunnelAsync`, `SnmpWalkerService.WalkViaTunnelAsync`), which throw `ArgumentException` before
  connecting. A symbolic OID without a gateway is refused with the new `ErrorInvalidSnmpOid` (en/fr/es).

### Reliability (#878)

- `FileLogger` caps its queue (`DefaultMaxQueuedEntries`, 10,000): the oldest entries are evicted and counted. On a
  final write failure only the newest entries that fit are re-queued. The next successful write is preceded once by
  `[WARN] [FileLogger] N entries dropped while the log could not be written`. The ACL is applied after the write in
  its own try/catch, so an ACL failure cannot re-queue a batch already on disk. An early flush is requested at half
  the cap.

### Import and clipboard (#877, #883)

- The TOTP code (`TotpGeneratorView`) and the file-share URL (`MainWindow`) are copied through `SetSensitiveText`.
- Each session import flow in `ServerListViewModel` runs inside one guard (IOException,
  UnauthorizedAccessException, JsonException, SecurityException, ConfigurationValidationException,
  ConfigurationSchemaVersionException): the full exception is logged and `StatusImportFailed` is shown. The list
  reload after an import loads both files first and applies them only if both succeeded; a failure shows the new
  `ErrorImportReloadFailed` (en/fr/es).
- `DialogSnapshotRestoreWarning` (en/fr/es) now says that top-level session tabs are restored and tool tabs are
  not.

### Tests and guards (#875, #880, #884)

- `PlinkProcessJob.JobHandleForTests` and `PlinkProcessJobTests`: a child process is assigned to the job, and the
  job carries `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.
- `EphemeralFileServer.TftpBindAddress` (internal, init-only, default `IPAddress.Any`) and `FileShareService`'s own
  `TftpBindAddress`: the TFTP tests bind 127.0.0.1, so test runs no longer raise a Windows Firewall prompt for
  `testhost.exe`. Production behaviour is unchanged.
- `SourceReadingScan` treats `File.ReadAllText`, `File.ReadAllLines` and `File.ReadLines` as source reads and
  tracks `string[]`, `IEnumerable<string>`, `IReadOnlyList<string>` and `List<string>` locals. Three guards that
  looped over `File.ReadAllLines` (`CloneFidelityConvention`, `DiagramEditor`, `MainWindowDetailPaneBinding`) now
  read through `ViewSource.WithoutCommentsAndLiterals` and assert absence; `WebView2LockdownGuardTests` compares
  the host file names as one set. No exemption or baseline entry was added.

## 2026-11-21: The SFTP pane beside an SSH session takes the share you choose, and the splitter keeps where you drag it (v2026.112101)

Merged as #858, #859 and #860, with the dependency updates #845, #847 and #849 to #857. The user-facing summary and the
upgrade notes are in the release notes.

### SFTP companion width (#858)

- `AppSettings.SftpCompanionWidthPercent`, `[SettingRange(25, 80)]`, default 33 (also in
  `config/settings.default.json`), edited under Settings > SSH & SFTP > SFTP & X11 and editable only when the SFTP
  browser and its auto-open on SSH are both on.
- `SplitRatio` is the terminal's share: both companion sites in `SessionCoordinator` store the complement of the
  clamped setting, read from the connect's own settings snapshot.
- `SplitContainerModel.ResetRatio`: the split a double-click restores, the configured share for the SFTP
  companion and 50/50 for a user split.

### Splitter drag, double-click and swap (#858, #859, #860)

- `OnSplitterDragCompleted` reads the star lengths the splitter has just written instead of `ActualWidth` /
  `ActualHeight`, which still held the split from before the drag, and ignores a cancelled or motionless
  completion (the second press of a double-click).
- `ApplyLayout` keeps the row and column definitions when their shape matches and only updates their lengths
  (`EnsureDefinitions`): rebuilding them under a drag started by a double-click left the splitter measuring
  detached definitions and threw in `GridSplitter.RemovePreviewAdorner`.
- `SplitContainerModel.SwapChildren` exchanges the children and mirrors `SplitRatio` and `ResetRatio` (clamped);
  `SwapSplitPanesAsync` calls it. The layout memory needs no new record, since `FindRatio` returns the
  complement for the reversed pair.

### Dependencies

- SSH.NET 2026.0.1 (#847), YamlDotNet 18.1.0 (#849), Microsoft.Extensions.TimeProvider.Testing 10.11.1 (#845),
  coverlet.collector 10.1.1 (#850 to #857); lock files refreshed where the transitive graph changed.

## 2026-11-17: The master password protects every stored secret, and root browsing works under stricter servers (v2026.111703)

Fixes merged as #763 and #843. The user-facing summary and the upgrade notes are in the release notes.

### Master password migration (#763)

- `IVaultSecretStore` (forward, reverse, holds-vault-secrets) with three stores: shared-session secrets, password
  presets, command history rows; gateways go through the settings pass. Enable seals every store; every unlock
  seals what an older version or a late legacy write left (servers and settings written only on change);
  disable reverses every store.
- Disable is journaled (`VaultDisableJournal`, two-phase erase, recovery at start), checks before and after the
  erase that nothing is still sealed, and on residue or failure puts the key back, seals everything again and
  names the store; a journal is never applied over an enabled vault, and enable is refused while a readable
  journal exists. Last-good copies are refreshed only while the vault is on with its key on disk, and the
  migration is marked complete only once they are.
- A failed unlock migration step locks again; the orphaned vault blob refusal falls back to the in-memory vault
  flag when settings cannot be read. Vault operations are serialised and a lock during one is deferred.

### Root listing, sudo-rs and login shells (#843)

- `SudoDirectoryListing.Build` gives sudo `find` itself (no `LC_ALL=C` on sudo's command line).
- sudo-rs needles added to the shared lists; `PrivilegedFileTransfer.IsPasswordRejectedMessage` /
  `IsPasswordUnavailableMessage` back both classifiers.
- `PathEscaper.EscapeForLoginShell` (`!` escaped for csh/tcsh); `RemoteDeleteCommand` and `SftpMetadataPreflight`
  use `env LC_ALL=C`; server-side copy and the no-clobber publish run constant `sh -c` scripts with positional
  parameters.
- `VaultDisableSealedCopiesWarning` in the disable dialog.
- Existing assertions that pinned the old command texts were changed as approved.

## 2026-11-17: Root folder creation and rename check the folders on their way (v2026.111702)

Fixes merged as #840 and #841. The user-facing summary and the upgrade notes are in the release notes.

### Root create-folder and rename (#840)

- `PrivilegedFileCommands.BuildHeldMkdirBody(path)` and `BuildHeldRenameBody(path, newName, replace)` share
  `HeldEntryPrologue` with the held delete: they reach the parent through `HeldParentWalk` and act from the held
  folder (`mkdir --`, `mv -nT` / `mv -T`). An existing name exits 78 (`DestinationExistsExitStatus`), mapped to
  `SudoDestinationExistsException` for create-folder and `SudoRenameCollisionException` for rename; `-p` is gone.
- The rename destination is computed from the entry's own folder; the outcome probe after the move is removed;
  the existence probes escape `!`. `SudoRenameCommands.BuildMove` and its tests are removed.
- Refusals go through one `DescribeTransferError` branch for `SudoEntryRefusedException` (keys
  `SftpRootRefusedEntry`, `SftpRootRefusedChanged`, `SftpErrorMkdirExists`).
- Existing assertions that pinned the old `mv` text, the dropped probe and the sudo call count were changed as
  approved.

### New root file mode and sudo locale (#841)

- The root atomic write script publishes a new file with mode 0644 (best effort), only when neither the work
  directory nor the payload lists an ACL and the payload is still 0600; a replaced file keeps owner, mode,
  timestamps and xattrs.
- `PrivilegedFileCommands.SudoProgram` (`env LC_ALL=C sudo`) starts every sudo of the SFTP browser
  (`BuildPasswordSudoInvocation`, `BuildNonInteractiveSudoInvocation`, `EmbeddedSftpViewModel.BuildSudoInvocation`);
  the staged outer script already exported `LC_ALL=C`. Four assertions that pinned the sudo text now carry the
  prefix, as approved.
- SECURITY and ARCHITECTURE (EN, FR) describe both changes.

## 2026-11-17: Root actions in the SFTP browser check the folders on their way (v2026.111701)

A fix merged as #838, documentation as #837, plus the root path checks merged with these notes. The
user-facing summary and the upgrade notes are in the release notes.

### Root path checks

- The root scripts of `PrivilegedFileCommands` (write, read, permission change, and the new
  `BuildHeldDeleteBody(remotePath, recursive)`) reach the entry's folder through `HeldParentWalk`: one folder
  at a time from `/`, a symbolic link followed only when the link and the folder holding it belong to root or
  the caller (`SUDO_UID`), the folder having no group or other write bit, at most 40 links.
- A write, read or permission change refuses an entry with more than one link when its folder is open to
  accounts other than root, the caller and the entry's owner.
- Refusals print `HEIMDALL-TRANSFER-REFUSED <reason>` (write 73, read 74) or `HEIMDALL-ENTRY-REFUSED
  <reason>` (permission change and delete, 73), read at the start of a line only
  (`ParseTransferRefusal`, `HasEntryRefusalMarker`); `PrivilegedTransferRefusedException` and
  `EntryRefusalReason.PathLink` / `HardLink` map to localized messages (`SftpRootRefusedPathLink`,
  `SftpRootRefusedHardLink`, `SftpDeleteRootRefusedEntry`). They are never batch-fatal and the editors do not
  retry them.
- Root delete runs the held delete script: `rm -f` for a file (refused, untouched, when the name is a folder),
  `rm -rf` for a folder, by the entry's last name from the held folder. Three assertions that pinned the old delete
  command text now check that this builder is used. SECURITY and ARCHITECTURE (EN, FR) describe the rules.

### Selection after a new folder (#838)

- `EmbeddedSftpViewModel.ApplyFilterAndSort`: the entry requested by `RequestSelectAfterRefresh` replaces the
  selection instead of being added to the kept one.

### Documentation (#837)

- SECURITY (EN, FR) describes the verified work directory of the root transfers, earlier versions, and limits.

## 2026-11-16: Heimdall asks before it acts as root, and four questions decline by default (v2026.111601)

Features merged as #825, #833 and #835, fixes as #829, #830, #831, #832 and #834, plus the hardening of
the privileged transfer scripts merged with these notes. The user-facing summary and the upgrade notes are
in the release notes.

### Consent before a root retry (#835)

- **Before.** Eleven sites of the SFTP browser caught `IsPermissionDenied` and retried through sudo with no
  question, except delete (`SudoEscalationConsent`, once per batch).
- **Change.** `AppSettings.SftpSudoFallback` (`Never`, `Ask`, `Automatic`; default `Ask`, also for an
  existing settings file, through `TolerantEnumConverter`). `SftpSudoFallbackPolicy` reads the DWORD
  `SftpSudoFallbackMax` under `HKLM\Software\Policies\Heimdall` once, on first use; the effective mode is the
  stricter of the two and reaches the panes as a live `Func<SftpSudoFallbackMode>` through
  `EmbeddedSessionManager` and `Initialize`. An unwired view model behaves as `Automatic`.
- `SftpSudoFallbackGate` decides before every sudo call; `SftpSudoConsentScope` (action, job, batch, edit
  session, editor document) asks at most once, declining by default, one question at a time per pane, and
  carries a `SudoBatchGuard` so uploads and downloads stop sudo after a batch-fatal failure. Delete asks in
  `Ask` and `Automatic`. Listings the pane starts by itself (mount, follow-SSH-directory, refresh after an
  operation, `RefreshAfterOperationAsync`) never ask. A yes to a listing question sets `SudoMode`; the toggle
  lists only, and is cleared and disabled under `Never`, refreshed in open panes on `SettingsChanged`.
- Refusals throw `SftpSudoNotRunException`, shown as the server's refusal plus a note. The security posture
  card gains a line (`Automatic` is the risky state) and a `Managed` state when the cap lowers the choice.
- Tests: a funnel guard keeps every escalation site behind the gate, a wiring guard on
  `EmbeddedSessionManager`, the gate matrix, per-site behaviour, the policy reader, settings and posture.

### Root activity badge (#833)

- `SftpRootActivityLog` and `SftpPrivilegedActRecorder`, the only code allowed to pass `privileged: true` to
  `SessionOperationEmitter`; every escalation site goes through it. A badge after the sudo toggle shows the
  count of acts attempted as root and the latest twenty; listings are counted apart. No behaviour change.

### Root permission change and batch stop (#832)

- Root chmod no longer runs `sudo chmod <mode> <path>`: `PrivilegedFileCommands.BuildNoFollowChmodBody`
  changes a directory from inside it after comparing device and inode, and a regular file through a hard link
  in a verified private directory beside it; a link, a special file or a changed entry exits 73 with
  `HEIMDALL-ENTRY-REFUSED`, mapped to `SudoEntryRefusedException`.
- `SudoBatchGuard`: in delete and chmod batches, after a batch-fatal sudo failure, sudo is not called again;
  the summary counts the entries not tried as root.

### Privileged transfer scripts

- The root scripts behind sudo upload, save, download and open-for-edit are hardened. A server where their
  temporary folder cannot be verified refuses the transfer ("Transfer failed.", reason in the log).

### Questions that decline by default (#830, #831)

- The web console's external program question, the SFTP delete-as-root question, the dangerous command
  question and the broadcast question use the labeled confirm: decline is the default, Escape, the close box
  and a shutdown decline. Remote names go through `ExecutionTrustDescriber.Visible`; the broadcast command is
  shown through `UntrustedText.MakeVisible` and read once.

### Trust question follow-ups (#829)

- `ConnectionResult.Declined` for a confirm answered no: no error dialog, row state kept, one status line;
  bulk connect counts it as skipped. The confirm accent follows the default button. Post-connect rows listed
  for every session type with a note row. No ":3389" and no lookup notice for protocols without a
  saved-password lookup.

### Underscores shown as they are (#834)

- `LiteralAccessText` doubles the underscores of data headers and sets the automation name to the real
  text; `LiteralTextTemplate` for buttons and check boxes keeps the content a string; the themed combo item
  no longer recognises access keys.

### mRemoteNG empty folders (#825)

- `MRemoteNgImporter.ImportResult.Containers` and `ImportSourceOrder.EmptyFoldersToCreate`: a container with
  no session becomes an empty folder in the file's order; a folders-only file asks first.

## 2026-11-15: Imported sessions stay untrusted until you allow them, and mRemoteNG imports keep their order (v2026.111501)

Fixes merged as #814, #816, #817, #818, #822, #826 and #828, features as #819 and #820, test work as
#815, dependency updates as #813, a CI change as #824. The user-facing summary and the upgrade
notes are in the release notes.

### Execution trust (#817)

- **Defect.** `ServerDialogViewModel.ToDto()` wrote `ExecutionConfirmed = true` on every save and
  `FromDto` never read the flag, so an imported profile (the sanitizer resets the flag at import)
  became trusted when it was opened for an unrelated edit and saved. The gated values are those of
  `ProfileExecutionTrust`: LOCAL executable, arguments, working directory, elevation; WEB external
  program when the profile opens externally; Citrix ICA path; enabled post-connect steps, for
  every protocol (shared profiles are approved against their commands instead,
  `SessionCoordinator.AuthorizePostConnectAsync`).
- **Change.** The dialog carries the flag (field default true, seeded in `FromDto`, written as it
  is). While it is false and the probe (`ToDto()` then `PostConnectMigration.Migrate`) carries a
  payload, `ShowExecutionTrustNotice` is true and `ExecutionTrustNoticeText` lists every gated
  value through `ExecutionTrustDescriber`; `AllowExecutionTrustCommand` sets the flag, refused when
  a web command is too long to show. The notice is refreshed from the `OnPropertyChanged` override
  and from the post-connect step handlers before their `_isInitializing` guard.
- `SaveAdHocAsProfileAsync` confirms a template that carries no payload. `LocalShellExecutableToStore`
  keeps an absent LOCAL executable absent, so a rename adds no payload.
- Display: values whole, through `UntrustedText.MakeVisible` with `UntrustedText.NoLengthLimit`,
  a backslash doubled before the quote in the describer. The connect-time prompt passes the ICA
  path and the local command through the same visibility.
- The bar sits above the tabs of `ServerDialog.xaml`, capped at `ServerDialogNoticeMaxHeight` with
  its own scrolling, with no live region: the text changes at every keystroke while the profile is
  untrusted.
- Left as it is: the LOCAL row and the connect-time prompt escape a quote without doubling a
  backslash (`ServerListViewModel.MakeVisible`); the connect-time prompt for post-connect steps
  shows a count, not the commands: that last point is the subject of #822 below.

### Connect-time trust questions (#822)

- **Defect.** Accepting a connect-time question sets and persists `ExecutionConfirmed`
  (`ConfirmAndTrustExecutionAsync`, `ConfirmAndTrustPostConnectAsync`), but the post-connect
  question showed only a count. Both used the Yes/No confirm, whose default is Yes and which
  answers true without asking while the application shuts down.
- **Change.** Both questions list every gated value through `ExecutionTrustDescriber`
  (`ConfirmExecutionTrustBody`, `ConfirmPostConnectTrustBody`), on a copy migrated by `AsLoaded`
  so a legacy `PostConnectCommand` is a row. `ConfirmSharedPostConnectAsync` uses the same rows;
  `SharedPostConnectTrust` is unchanged. All three call the labeled confirm
  (`ConfirmExecutionTrustAllow`, `ConfirmExecutionTrustDecline`), where declining is the default
  and the answer during shutdown.
- `VisibleProfileName` escapes the name with the describer's `Visible`.
  `PersistExecutionTrustAsync` saves only when the stored profile's `GatedValues` equal those of
  the profile shown. `LoadLinkedTitlesAsync` looks the titles of linked steps up off the UI
  thread within `LinkedTitleLookupTimeout`, through the new
  `IPostConnectStepResolver.GetLinkedTitlesAsync`.
- A profile whose only gated payload is an ICA path keeps the one-sentence body
  (`IsSingleIcaFilePayload`): two existing tests pin that sentence.
- Left as it is: one flag covers every kind of payload; a linked step is approved by title and
  parameters; `RemoteOs`, which picks the template of a linked entry, is neither shown nor part of
  the shared fingerprint.

### External clients and WinRM (#816, #818, #828)

- **External client tab (#816).** `ConnectionResult.ExternalClientExited` is completed by
  `RdpHandler`'s `Exited` handler after the tunnel is released; `SessionReady` carries it;
  `SessionCoordinator.FollowExternalClient` writes `Disconnected` when the pane still reads
  `LaunchedExternalClient` and the tab is open. At exit the handler calls `TryEndSession`: the
  pipeline has already torn the state entry down, and the former transition re-created an entry
  that nothing removed. A client whose end cannot be observed keeps its status.
- **Overlay (#816).** `SessionPaneControl.ShowsLoadingOverlay` and `ShowsDisconnectedOverlay` treat
  a hostless pane that is `Disconnected` as disconnected; `OffersReconnect` hides Reconnect for
  such a pane in a split tab, where a pane reconnect cannot relaunch an external client.
- **One loading overlay (#828).** The tab template (`SessionLoadingOverlay`) and the pane
  (`LoadingOverlay`) drew a loading overlay under the same conditions, stacked.
  `SessionPaneControl.ShowsOwnLoadingOverlay` leaves the tab overlay alone for the sole pane of
  an unsplit tab; a pane in a split, or with no known owner, keeps its own. A test pins the tab
  triggers in `MainWindow.xaml` to that decision. Left as it is: in a split tab the tab overlay
  follows the primary pane and covers the whole split.
- **Quit census (#818).** `ShutdownDecisions` counts `Connected` and `RemoteSessionHandedOff`, the
  two statuses that quitting ends, with an ordinal match on the status tokens.
  `LaunchedExternalClient` is left out on purpose. This is not the set of
  `ConnectionStateSets.IsConnected`, which the close-tab prompts use.
- **Late WinRM diagnostic (#818).** `ObserveWinRmEarlyOutput` could write `RemoteSessionHandedOff`
  over `Disconnected` when the error text was delivered after the process exit.
  `TerminalReconnectPolicy.MayWriteHandedOffDiagnostic` refuses the write once the pane reads
  `Disconnected` or `Error`.

### Import order and tree sort (#819, #820)

- **mRemoteNG order (#819).** The parser kept the document order; nothing wrote it where the tree
  reads it. `ImportSourceOrder.ArrangeSessions` ranks the imported rows of a group after the
  existing ones, which keep their visible order, and writes nothing when the result equals what
  the tree would show or the group holds one row; a name tie counts as a difference.
  `MergeFolderOrder` does the same per parent for `AppSettings.FolderOrder`, in the shape of
  `FolderOrdering.Nudge`. Imported groups are stored through `FolderPath.Canonicalize`, the tree's
  own split. The folder order is saved after the servers, in its own try/catch.
- **Palette order (#819).** `InventoryInTreeOrder` walks the real tree through
  `_treeOrderServers`; `_stableServerOrder` and the flat list are unchanged.
- **Sort A to Z (#820).** `SortFolderAlphabeticallyAsync` and `SortTopLevelAlphabeticallyAsync`
  clear one level: the `SortOrder` of direct sessions and the `FolderOrder` entries whose parent
  is the level. `TreeOrganizationHistory.ExecuteAsync` takes an optional folder-order restore;
  undo refuses when the level has entries again, restores the rows, then appends the entries.
  The menu items are added only where something is arranged.

### Listener ownership probe (#814)

- `WindowsTcpListenerOwnershipProbe.LoadTable` takes the row size and `ReadBoundedRowCount`
  refuses a header count that is negative or runs past the capacity (the smaller of the allocated
  and the reported size) with `Win32Exception(ERROR_INVALID_DATA)`; `Probe` answers Indeterminate.

### Dependencies (#813)

- JsonSchema.Net 7.0.4 to 7.4.0 (JsonPointer.Net 5.0.0 to 5.3.1, Json.More.Net 2.0.1.2 to 2.1.1),
  ThemeForge.Theme 2.1.0 to 2.2.0; in the test projects, FluentAssertions 6.12.2 to 7.2.2,
  xunit.runner.visualstudio 3.1.4 to 4.0.1 and Microsoft.Extensions.TimeProvider.Testing 10.8.0 to
  10.11.0. Licenses read in each package: MIT or Apache-2.0.

### Untrusted text (#826)

- `UntrustedText.MakeVisible` also escapes unassigned code points, lone surrogates (by their own
  value), space separators other than U+0020 (a lone U+00A0, U+202F or U+3000 is kept; inside a
  run of two or more it is escaped), the hand list `InvisibleCodePoints`, and a variation
  selector that does not follow a non-ASCII non-mark rune or a keycap base (a supplementary one:
  a letter of category Lo). A run of more than `MaxPlainSpaceRun` spaces, or of more than
  `MaxRepeatedEscapesWrittenOut` identical escapes, is written once with its count inside the
  braces. No normalization: the text shown is the text that runs.
- `UntrustedText.EscapeForDoubleQuotes` applies the Windows command-line rule (a backslash run is
  doubled before a quote, and at the end of a value that a quote closes). The local command row
  uses it; the program position is not quoted and keeps a trailing backslash single.
- `WebExternalLaunch.ShownProgram` quotes a program that holds a space separator or a quote;
  `FitsDescription` measures the text `DescribeCommand` shows. `ConfirmationBody` escapes the
  profile name, which `EmbeddedWebView` passed raw.
- No existing test is changed. Left as it is: a row forged with visible filler that wraps (a row
  marker would close it); full backslash doubling in the local row; a lone typographic space
  inside a path.

### CI (#824)

- The blocking test step passes `--blame-hang-timeout 10m --blame-hang-dump-type none`: a test
  that hangs ends its test host and is named, instead of costing the step timeout with no name.

### Tests (#815)

- `TerminalSessionLifecycleTests.TelnetSession_StartAsync_AfterFailedConnect_CanBeRetried` keeps a
  socket bound without listening for the failed attempt instead of connecting to a released port.
- The fake Plink process id of `PlinkTunnelRunnerTests` skips the test host's own process id.

## 2026-11-14: The Open Ports tool reads a table again when it grows while it is read (v2026.111401)

Fixes merged as #796 and #806, test work as #796, #804 and #805, Dependabot rules as #797 and #808,
a CI action update as #798. The
user-facing summary is in the release notes.

### System table reads (#796, #806)

- **Listener ownership probe (#796).** `WindowsTcpListenerOwnershipProbe.LoadTable` called
  `GetExtendedTcpTable` for the size, then once with that size. Connections added in between give
  ERROR_INSUFFICIENT_BUFFER, the probe answered Indeterminate, and `WaitForPortBindAsync` keeps the
  last answer, so a port owned by another process could be reported as
  `TunnelPortOwnershipIndeterminate` instead of `TunnelPortOwnedByDifferentProcess`. Both codes map
  to the same message key (`ErrorSshTunnelPortOwnershipUnattested`, also used for
  `TunnelPortNotListening`); the one visible difference is that with Indeterminate an exited Plink
  whose stderr names a known cause is reported by that cause instead. A healthy tunnel was only
  delayed: the loop probes again after `_portCheckInterval`. The sized read is retried at the size
  the API reports, up to `MaxTableReadAttempts` (4), behind the internal seam
  `WindowsTcpListenerOwnershipProbe.ITcpTableNative`.
- **Open Ports tool (#806).** `OpenPortsService` had the same pattern in four copies (TCP and UDP,
  IPv4 and IPv6), and a failed read gave an empty list for that table with no log. One generic
  `LoadRows<TRow>` over `TryReadTable` now retries the same way, frees every buffer on every path,
  and refuses a header row count that would run past the buffer. Internal seam
  `OpenPortsService.IOpenPortsTableNative`. The ownership probe has no such row-count check yet.

### Dependabot and CI (#797, #798, #808)

- FluentAssertions 8 and later and every major update of JsonSchema.Net are ignored: both moved to
  a license that asks for payment in commercial use (Xceed community license, Open Source
  Maintenance Fee agreement). FluentAssertions 7.x stays open. Same rule as WiX 7.
- Major updates of `Microsoft.*` and `System.*` are ignored while the solution targets net10.0:
  their 11.x line belongs to the move to .NET 11, one decision for the whole solution (#808).
- `actions/setup-dotnet` 6.0.0 to 6.1.0 in the CI and packaging workflows (#798).

### Tests (#796, #804, #805)

- `PlinkTunnelRunnerTests.StartAsync_ProcessStartFails_ResetsStateAndAllowsRetry` started a text
  file named `.exe`; on 64-bit Windows that raises a "16-bit application" dialog owned by the test
  host, which held an unattended run for twenty minutes. The file is now held with an exclusive
  lock, so the start fails on open with a sharing violation and no dialog appears (#796).
- `ConPtySessionTests.DataReceived_SubscriberAddedAfterBootstrapOutput_ReplaysBufferedOutput`
  awaits the new internal `ConPtySession.BootstrapOutputBuffered`, backed by
  `OutputReplayGate.FirstChunkBuffered`, instead of sleeping 1.5 s. It keeps its
  `CIUnstable` tag for now (#804).
- `SshShellSessionTeardownTests.Disconnect_StuckReadLoop_DoesNotBlockCallerForFinalWait` asserts an
  order on the fake clock instead of a 1.5 s wall-clock bound. With a substituted clock
  `SshShellSession` runs its graceful wait on that clock; with the real clock the wait is the same
  timed task wait as before. Two tests added: the two bounds keep their values, and a stuck read
  loop on the real clock (#804).
- `PlinkTunnelRunnerDrainReproTests`, control C-04: cause of its occasional failure under load not
  established. The failure message now carries the read counters, the thread-pool state and the
  child's state (#804).
- `PlinkTunnelRunnerTests.TunnelPasswordFile_ForeignListenerFailsClosed` binds its foreign listener
  first, on a system-assigned port, instead of on a port it had released (#805).
- `TcpListenerOwnershipProbeTableTests` and `OpenPortsServiceTableTests` drive the two readers
  through their native seams with real table layouts.

## 2026-11-13: Plink terminals start at the full width of their pane (v2026.111302)

Fixes merged as #790, dependency updates as #791. The user-facing summary and the upgrade notes are
in the release notes.

### SSH through Plink (#790)

- **Hidden-surface width.** While a session connects the terminal surface is hidden and the
  WebView2 keeps its creation box. The host sends the page the pane box (`viewport:W,H`) and the
  page sizes `#terminal` to it before fitting. `#terminal` is a flex item of a `body` as wide as
  the window, with the default shrink, so a box wider than the window was shrunk back and the fit
  addon, which reads the computed width of the terminal's parent, measured the window. Measured:
  `page box 1066x1225@1; host WebView 1439x1024 visible=False`, Plink launched at 149 columns,
  `first shown size 203x59 vs host-derived 149x59: MISMATCH`. `flex-shrink: 0` on `#terminal` in
  `terminal.html`; after it, 203 columns and `match`. Present since the viewport protocol of
  v2026.111201 for any pane wider than the creation box. Rows are the cross axis and were not
  clamped.
- **Pending SFTP companion on a Plink retry.** `SshHandler.PlinkRetryStarting`, relayed by
  `ConnectionService`, fires when the embedded client failed to authenticate and the connect is
  retried through Plink; not on the direct Plink path of agent forwarding with Pageant.
  `SessionCoordinator.OnPlinkRetryStarting` withdraws the placeholder pane and the companion
  profile, and `CompleteReadySession` skips `AutoOpenSftpAsync` for that session and sets
  `StatusSftpCompanionNotOpenedAfterPlinkRetry`. The companion could not connect: same SSH.NET
  client, same credentials, `AllowCredentialPrompt` false.
- **Waiting for the wider size.** For the selected tab whose page had already reported,
  `TerminalSizeReport.ArmWiderReport()` is armed before the tree changes, and
  `ResolveConnectingTerminalSizeAsync` awaits it within the caller's wait
  (`PlinkInitialSizeWaitMs`). It completes on a usable report with strictly more columns than the
  size held when armed, because a report of the split width can still be in flight. The zero-wait
  read of the embedded dial does not consume it. A tab that is not selected is not waited for.

### Dependencies (#791)

- Microsoft.EntityFrameworkCore.Sqlite, Microsoft.Extensions.Caching.Memory,
  Microsoft.Extensions.DependencyInjection and its Abstractions,
  Microsoft.Extensions.Logging.Abstractions, System.Management and
  System.Security.Cryptography.ProtectedData 10.0.14 to 10.0.15; Microsoft.NET.Test.Sdk 17.14.1 to
  17.14.2; FluentFTP 54.2.0 to 55.1.0; LibGit2Sharp 0.31.0 to 0.32.0. Each update is followed by a
  commit refreshing the lock files of the dependent projects: restore runs in locked mode and
  Dependabot refreshes only the lock file of the project it touches (NU1004).

### Tests (#790)

- `TerminalHtmlViewportLayoutTests` reads the page: the `#terminal` rule, the sizing it protects in
  `handleViewportMessage`, and what the vendored fit addon measures.
- `SshHandlerPlinkRetryStartingTests`, and additions to `TerminalSizeReportTests` and
  `SessionCoordinatorCompanionLayoutTests`.
- Seen failing once in CI and passing on rerun, left as it is:
  `SshShellSessionTeardownTests.Disconnect_StuckReadLoop_DoesNotBlockCallerForFinalWait`.

## 2026-11-13: Kerberos through Plink, bundled Plink first, first output kept for every terminal (v2026.111301)

Fixes merged as #776, #777, #778, #781, #782 and #783. The user-facing summary and the upgrade notes
are in the release notes.

### SSH through Plink (#776, #781, #782, #783)

- **Bundled Plink first (#781).** `ConnectionHelpers.ResolvePlinkPath` returned the `PlinkPath`
  setting whenever that file existed, and the setting defaults to
  `C:\Program Files\PuTTY\plink.exe`, so a machine with PuTTY installed never ran the bundled,
  attested build. `AppSettings.LegacyPlinkPath` now counts as not chosen: the bundled Plink comes
  first, a user-chosen existing path still wins, and the legacy default is the last fallback when
  the bundled copy is missing. `SettingsViewModel.IsPlinkPathMissing` is false for the legacy
  default. `settings.default.json` is pinned to the constant by a test. In external PuTTY mode the
  host key probe now runs the bundled Plink while `putty.exe` is still resolved from the raw
  setting.
- **First output kept on an attested launch (#781).** `PlinkPasswordFileRelease` and
  `PlinkSizeSession` subscribed to `PipeModeSession.DataReceived` before the process started. As the
  first subscriber they disarmed the bootstrap buffer of the output gate, so the view got no replay.
  `IFirstOutputSignal.FirstOutputReceived` (`Heimdall.Terminal`) is latched, raised once after the
  first chunk is delivered or buffered, and independent from the replay; both handles listen to it.
  A late subscriber is invoked inside the add. Proven by a test on the real session, red on the
  previous handles.
- **Empty answer to the Plink prompt (#776, #782).** With a user name, no stored password and no
  key file, the prompt carries `SshPlinkPasswordPromptPasswordlessHint` and an empty answer launches
  Plink with no password file and with `-batch` (`TerminalSessionResult.CredentialFreeLaunch`).
  Measured with the bundled Plink 0.83 launched with redirected streams and no window: without
  `-batch`, a refused sign-in leaves Plink waiting on a console nobody sees, having written only its
  user name line; with `-batch` it exits 1 with "Cannot answer interactive prompts in batch mode".
  #776 first allowed the empty answer only when Pageant held an identity and without `-batch`; #782
  replaced that rule and removed `SshAgentKeyPreflight.AgentHoldsAnyIdentityAsync` and
  `SshAgentRegistry.HoldsAnyIdentity`. A session with no user name is still refused before the
  prompt. A typed or stored password and a key file are unchanged, without `-batch`.
- **Refusal explained (#782, #783).** A non-zero exit of a credential-free launch inside the
  connect-time window, not asked by the user, prints `ErrorSshPasswordlessSignInFailed` in the
  terminal (`TerminalReconnectPolicy.ResolveCredentialFreeExitMessageKey`) and puts it in the
  detail of the disconnected panel, above the exit code (`ComposePanelDetail`). The detail is a
  polite live region. Both view materialization paths carry the flag.
- **Password file lifetime (#776).** The release of the temporary password file is also tied to
  `PipeModeSession.Disposed`.
- Kerberos was measured on a Windows Server 2022 domain controller with OpenSSH for Windows 8.1 and
  GSSAPI, client and server on the same machine. Not measured: a Linux sshd, delegation, a gateway
  tunnel.

### Terminals (#776, #777)

- **One output gate for every session type (#777).** `ShellOutputGate` (`Heimdall.Ssh`) became
  `OutputReplayGate` in `Heimdall.Core/Terminal` and is used by `SshShellSession`, `TelnetSession`,
  `ConPtySession` and `PipeModeSession`. Telnet now buffers output produced before the first
  subscriber (it dropped it); ConPTY and pipe sessions already buffered it but kept appending after
  an overflow, and the buffer now closes for good at the first overflow so the replay is a
  contiguous prefix. A throwing subscriber is logged and no longer skips the others.
  `TelnetSession` latches its end of session (`ExitLatch<T>`), so a late subscriber still learns
  that the device closed. Verified on scripted streams.
- **WebView2 user data folder per install (#776).** `WebView2Helper.EmbeddedUserDataFolderFor`
  keys the folder by data root, install folder and runtime
  (`%TEMP%\Heimdall\WebView2\<12 hex>\<subfolder>`). Folders of previous versions are left in place.

### Tests (#778, #781, #782)

- Three load-sensitive tests are deterministic (#778):
  `SftpCompanionReconnect_BringsTheRowBackToConnected` waits for the attached companion pane, not
  the placeholder; `StartAsync_StderrReadLateAfterTheExit_StillNamesTheRefusal` drives a
  `TimeProvider` injected in `PlinkTunnelRunner` and a gated stream; `DialogInitialFocusTests`
  asserts logical focus, takes the thread's Win32 focus, then keeps the keyboard focus assertion.
- Two tests that pinned the release handles on `DataReceived` now assert the first-output
  subscription and no data subscription (#781). The tests of #776 that pinned "an empty answer
  cancels unless Pageant holds a key" follow the new rule (#782).
- Seen failing once each under heavy load and passing alone, left as they are:
  `PlinkTunnelRunnerTests.TunnelPasswordFile_ForeignListenerFailsClosed`,
  `ConPtySessionTests.DataReceived_SubscriberAddedAfterBootstrapOutput_ReplaysBufferedOutput`,
  `PlinkTunnelRunnerDrainReproTests.C04_Control_WhileTheConnectTokenIsLive_AStderrBurstIsDrainedAndTheChildKeepsRunningCommands`.

## 2026-11-12: Tools tab group, agent key per session, terminal width, credential lookup confirmation (v2026.111201)

Fixes and additions, merged as #764, #766, #769, #770, #771, #772, #773 and #774. The user-facing
summary and the upgrade notes are in the release notes.

### Tab strip (#772)

- `ConnectionViewModel.TabGroups`: with tab grouping on, tool tabs that the folder resolver leaves
  ungrouped and that are not pinned get the `/tools` group. A local folder key never starts with `/`
  and a shared one starts with `::shared:`, so no folder can collide, whatever its name. Dedicated
  accessible names and menu wording (`SessionTabGroupTools*`, en/fr/es). In the own-row layout the
  group has its header and folds with the others; tool tabs used to stay visible whatever folder was
  shown.

### SSH (#771, #772, #773, #774)

- **Early shell output (#772).** `SshShellSession` raised `DataReceived` before the terminal view
  could subscribe, so a device that prints its prompt once showed a blank terminal until Enter.
  `ShellOutputGate` (`Heimdall.Ssh`) buffers output until the first subscriber, capped at 256 KiB as
  a contiguous prefix, and replays it in order under one delivery lock.
  `SshShellSession.Disconnected` is latched and delivered once to a late subscriber. A throwing
  `DataReceived` subscriber no longer ends the read loop; it is logged once. Verified on a scripted
  stream, not on real equipment.
- **Auto-reconnect (#772).** `TerminalReconnectPolicy.SuppressesConnectTimeShellDisconnect`, called
  from `EmbeddedSshView`: an SSH.NET shell that disconnects within `SshConnectTimeExitWindowSeconds`
  (15 by default) with nothing typed is not redialled, the rule plink sessions already had.
- **Agent key per session (#773).** `ServerProfileDto.SshAgentKeyFingerprint` (`SHA256:` plus 43
  base64 characters), null meaning every key. The SSH.NET shell, SFTP and the SFTP companion offer
  only that key. A key no agent holds is refused before any tunnel, host key prompt or password
  prompt (`SshFailureCode.AgentKeyNotLoaded`, never retried, never auto-reconnected). Plink gets the
  key as a one-line public key file through `-i`, only when the key is in Pageant, is one of the
  seven base types or the Ed25519 certificate (the set measured against the bundled plink 0.83; any
  other type is refused because plink tries every Pageant key when it cannot read the file), no key
  file is configured and plink is the attested bundled build. External PuTTY with a chosen key is
  refused. Agent lookups before the dial are bounded and run off the calling thread. The shared
  sanitizer drops the field, every import clears it, the settings export strips it. A cancellation
  while deciding whether plink can honour the key now releases the tunnel reference.
  `PipeModeSession` raises `Disposed` exactly once under concurrent disposal, and one failing
  subscriber no longer skips the next. Troubleshooting entries 66 and 67 (and 65 pointing to the
  Agent key list), English and French. `SharedProfileSanitizerTests` lists the property among those
  dropped from shared files.
- **Plink launch width (#774).** A plink pipe session keeps its launch size for good. It was
  launched at 80x24 whenever the terminal page had not reported a size, and otherwise at a size
  measured while the terminal surface was hidden behind the connecting veil (see the next item),
  which was not the pane's. The full tab width, when the SFTP side panel then split the tab, was an
  additional mismatch. An SSH tab that will open the panel is now split
  before the connect, the panel shown as loading, filled in place when SFTP connects and removed
  when it does not. Layout commands (split, swap, toggle, merge, detach) are refused while the panel
  loads, and a merge from a tab still connecting is refused. When the page did not report in time,
  the fallback is the size of the replaced terminal, then the last size reported by any terminal
  (application wide), then the default; sizes under 20x5 are never kept, and the log names the
  source. The page no longer reports xterm's built-in 80x24 when it had nothing to measure.
- **Hidden surface (#774).** While a session connects the terminal surface is hidden behind the
  connecting veil; WPF arranges a hidden element but does not position its native window, so the
  WebView2 kept its creation bounds and the page fitted to that box (243x81 reported for a pane of
  76 columns). The host now sends the pane's box (`viewport:W,H`, computed from the layout with each
  edge rounded to a device pixel) while the surface is hidden and `viewport:` once shown; `ready:`
  never carries a size. The log compares the first size from real bounds with the size derived while
  hidden (`match` or `MISMATCH`). A pipe session whose width differs from its launch width shows a
  badge in the session header, full sentence in the tooltip. Hand tested on a debug build against
  OpenSSH 9.2 at 100% display scaling; 125% and 150% and a startup restore of many tabs were not
  tried. Bulk connect keeps its previous sequence.
- **Plink host key probe (#771).** The probe passed no manual host key, so on a host cached in
  PuTTY's registry plink accepted the key, authenticated through Pageant and held a shell until its
  timeout. It now runs `-v -batch -noagent -noshare -N -ssh -P <port> -hostkey SHA256:<43 x A>`:
  plink prints the presented key, refuses it and exits before user authentication, with standard
  input closed at once. The output is read strictly (one fingerprint line, the key on the next line,
  the refusal after it, the fatal error last, nothing past the key exchange, a process that ended by
  itself); otherwise no result, and a first connection is refused as before. Measured on the bundled
  plink 0.83 against OpenSSH 9.2 in a container; that transcript is the fixture of the tests. With
  GSSAPI key exchange no host key is sent and plink can still authenticate with Kerberos during the
  probe; the result is discarded then. A host cached in PuTTY's registry was not measured. The
  previous parser is kept with its tests and no longer called.

### Session tree and import (#769)

- Moving a session up or down rebuilt the whole tree. A change of order alone now moves the row in
  place; a move to another folder still rebuilds. After a move the row is scrolled into view only
  when its own line is not visible, measured on the line and not on a folder with all its content.
  The scrolling itself is not covered by a test.
- The KeePass 2 (KPScript) and KeePassXC credential provider presets start with the quoted path
  under Program Files when the program is there, and with the bare name otherwise. A saved command
  is still recognised as its preset whatever folder its path names.
- The import preview showed the RDP port field (3389 by default) for a session that is not RDP; it
  shows the port the session uses.

### Credential lookup (#764)

- With an external credential provider, a profile's password is looked up under its vault entry
  name or its display name. An imported file chooses both and the host, and can supply the gateway;
  the network scanner names a session after a reverse DNS answer.
  `ServerProfileDto.CredentialLookupConfirmed` (true by default, so existing profiles and files
  without the field are unchanged) is cleared by every import (JSON, mRemoteNG, MobaXterm, RDCMan,
  .rdp including Replace, PuTTY, OpenSSH config), the network scanner and the Citrix cache scanner.
  While false, the profile makes no lookup in the provider on connect, restore, reconnect, bulk
  connect or the SFTP companion; shared sessions are unchanged. An earlier revision looked the
  profile up by host; that was still open to a crafted file.
- "Confirm credential lookup..." on a session, a selection or a folder lists the entry and the
  destination (protocol, host, port, user, gateway chain, RD Gateway) for at most ten profiles at a
  time; a row is confirmed only if the stored profile still matches what was shown. Declining is the
  default. Values are shown with control and format characters made visible and long values cut.
- The session dialog keeps the state it loaded and shows a notice with an "Allow lookup" button.
  Renaming an unconfirmed profile no longer freezes the file's name as its vault entry. The line
  saying the lookup is off is the last status once an interactive connect has ended; restore,
  reconnect, bulk connect and the SFTP companion stay silent.
- Not covered: profiles imported before this change keep the lookup by name; shared sessions are
  still looked up by host with a gateway the shared file can supply; a command preset built on
  `{Host}` instead of `{Title}`. Hand tested through the UI on an empty data directory with a logging
  command provider: 7 of 8 checks passed, 1 partial (the status line, fixed afterwards).

### SFTP (#766)

- A privileged write sent the sudo password and then the content on the remote standard input, and
  the sudo running the write could read its password from that stream; with a wrong password sudo
  read lines of the content as further attempts. The write is now one remote command, a constant
  outer script and a constant inner script, every value a positional parameter. As the connecting
  user, the content is staged in a private 0700 directory under `$TMPDIR`, its size is checked, then
  ONE sudo runs: first `sudo -n`, and only if that did not start the installer is the password piped
  to `sudo -S`, so sudo's input never carries the content. As root, the installer opens the staged
  file and checks on the open descriptor that it is a regular file owned by the caller with a single
  link in a directory only the caller can write, then the existing atomic replace runs. A truncated
  content is refused before install. Failures are told apart (rejected password, password or
  terminal required, not in sudoers, sudo missing, no temporary space, installer refusals). The
  remote editor reports a rejected password once, without retry on the debounce timer, and a local
  write failure no longer hides it when the remote side exited before reading. A first revision
  (`sudo -v` then `sudo -n`) failed under `timestamp_timeout=0` and `verifypw=any`.
- Limits: the descriptor check needs GNU `stat` and `/proc`, otherwise the write is refused; the
  staged content sits in a 0600 file of the connecting user until the install ends and a killed
  connection or a power loss can leave it there; a POSIX `sh` is needed on the server.
- `SudoInvocations_ConsumePasswordBeforeStreamingPayload` was updated with the owner's approval and
  keeps its name; it pins the new script. 21 tests run the real scripts in `sh` against a fake
  `sudo`. `PrivilegedSudoRealHostTests` (opt-in, `HEIMDALL_SUDO_TEST_CONTAINER`) ran 15 of 15
  against sudo 1.9.13p3 in a Debian 12 container; a real SSH session from the application, fish or
  tcsh as login shell, other sudo versions and SELinux were not exercised.

### Work that is no longer lost, and safeguards (#770)

- `JsonSyncService`: a pending update of a template that belongs to a built-in action is skipped,
  counted and reported; the title and danger level stayed while the command was rewritten.
- The SSH key generator deleted the existing file before writing; keys are now written beside the
  target and put in place once complete, and an IO error is shown in the tool instead of escaping.
- `NotesToolViewModel`: moving the open note with unsaved edits wrote them to the old place and
  showed stale text. It is saved first, then moved; the back and forward history follows a move and
  a rename.
- Web session external program: the description shown before the start makes control characters
  visible; a program on a network or device path, given as a file URI or wrapped in quotes, is
  refused, and so is a command too long to be shown in full. A portable browser started from a
  network share is therefore refused, as for the Citrix SelfService path.
- Session restore dialog: with a filter active, hidden and shared sessions were listed as an unknown
  server; names are resolved from the whole inventory and the shared sessions.
- Not changed: IPv6 targets in the gateway tools. The report was checked and is wrong: those tools
  have never accepted an IPv6 literal, so supporting it would be a feature.

### Tests (#766, #771, #774)

- The staging-directory test of #766 defines a `stat` shell function around the installer instead
  of putting a fake `stat` first on PATH, which the CI runner's real `stat` bypassed, and fails if
  the simulation has no effect.
- `SessionCoordinatorPreMountTests.SftpCompanionReconnect_BringsTheRowBackToConnected` timed out
  once (5 s) in a full run made on a loaded machine; it passed five times alone and in the next full
  run. `PlinkTunnelRunnerTests.TunnelPasswordFile_ForeignListenerFailsClosed` failed once in a full
  run of #771 and passed on the rerun.

## 2026-11-11: data-loss and safeguard fixes, SSH agent key attempts (v2026.111101)

Fixes only, merged as #760, #761, #762, #765 and #767. The user-facing summary and the upgrade notes
are in the release notes.

### Session tree (#760)

- `MainWindow.OnTreeViewSelectedItemChanged` cleared the native selection flag of a folder inside
  the `IsExpanded` change that had just selected it; WPF then dereferenced a null selected container
  and the binding update swallowed the exception, so the template never hid the children.
  `ClearNativeSelection` now clears a folder's flag once the notification has returned, and skips a
  row re-bound to another item. A session row is still cleared at once.

### SSH (#761)

- Agent keys are offered algorithm-major (`SshAgentAlgorithmSource`): every key with rsa-sha2-512,
  then rsa-sha2-256, then ssh-rsa; a non-RSA key once, in the first pass. Same set of attempts as
  before. SSH.NET 2026.0.0 sends one unsigned query per entry and has no `server-sig-algs` support.
- `FailureClassifier.FormatMessage` and `SshFailureLocalizer.Localize` take the number of keys the
  agent held at dial; `TooManyAuthFailures` uses a counted message for SSH sessions. SFTP and
  tunnels keep the plain message. TROUBLESHOOTING entry 65, English and French.

### Data loss (#762, #765)

- `EmbeddedEditorViewModel.CanSave` is false after a load that failed for any reason other than a
  missing file; `SaveAsync` refuses and the editor is read-only. A missing file opens an empty
  buffer.
- `PasswordPresetStorage`: a store that failed to load is flagged unreadable and is never saved over
  the file.
- `NotesToolViewModel`: a failed save aborts open, new, rename, duplicate, back and forward; the
  user may discard the changes.
- `ServerListViewModel.RestoreServerAsync` resolves the profile from the whole inventory, not the
  filtered projection.
- `SessionSnapshotService.IsValidEntry` accepts shared profile ids.
- `ExitCloseGuardSweep` runs the close guards (`ICloseGuard`, then `IToolView.CanClose`) over every
  open session at window close, through a new optional delegate of
  `WindowClosingFlow.TryPrepareCloseAsync`, after the existing prompts and before state persistence.
  Busy tools, tools implementing `IRecoverableUnsavedWork` and a locked workspace are not asked.

### Safeguards (#762, #767)

- Workspace lock: `ISessionWindowService.HideDetachedWindows` / `ShowDetachedWindows`
  (`LockHiddenWindows<T>`); a window opened while locked stays hidden; disconnect-on-lock walks
  every open session.
- Web sessions: `WebExternalLaunch.RequiresConfirmation` gates `WebExternalProgram` on the profile's
  `ExecutionConfirmed`; asked once per tab.
- `ServerListViewModel.DescribeLocalShellExecution`: elevation, arguments and working directory in
  the execution trust prompt, control characters shown as escapes.
- `JsonSyncService`: an incoming action or batch matching a system one is skipped, counted and
  reported; `IsUserCreated` is never flipped.
- `SettingsImportPreview.SensitiveKeys` gains `X11AutoStart`, `CitrixSelfServicePath` and
  `PowerShellExecutionPolicy`; `CitrixHandler.ResolveEffectiveSelfServicePath` refuses network and
  device paths.
- Private keys: `TimedSecretClipboard` over `SecretClipboardGuard` (30 s, tool close, application
  exit); `GeneratedFileWriter` with `SecureFileWriter.WriteBytesAtomic` / `WriteTextAtomic`.
- `TunnelProbeCommands`: port scan, firewall tester and banner grab pass host and port as positional
  parameters of a constant remote script; each service validates them.

### Tests (#760, #761, #767)

- `SessionTabContextMenuFactoryTests`: the folder row test waits for the stored preference and the
  view model to agree. `FrenchLocaleWordingGuardTests`: an accent escape that lost its backslash is
  refused. File logger state restored by the two classes that switched it off.
  `PrivilegeLauncherTests`: argument handling and command line quoting, refusal reason asserted.

## 2026-11-10: close fix, session tree and tab strip ergonomics (v2026.111001)

Two fixes and six ergonomics changes from discussion #500, merged as #752 to #758. The user-facing
summary and the upgrade notes are in the release notes.

### Fixes (#752)

- **Exit confirmation.** `MainWindow.OnClosing` formatted `ConfirmCloseAllTabsMessage` with one
  argument for two placeholders; the `FormatException` cancelled the close. The prompt is now built
  by `ShutdownDecisions.BuildExitConfirmation` from `ConfirmCloseSessionGroupTitle` and
  `ConfirmCloseSessionGroupMessage`. `WindowClosingFlow.TryPrepareCloseAsync` reports a prompt that
  throws through `CloseNotConfirmedTitle` / `CloseNotConfirmedMessage`.
- **SSH.** `FailureClassifier.ClassifyConnectionException` maps a disconnect whose reason is
  `ProtocolError` or `None` and whose message carries "too many authentication failures" to
  `TooManyAuthFailures`. `ErrorSshTooManyAuthFailures` mentions agent keys.

### Session tree (#753, #754, #755)

- `AppSettings.CompactSessionTree` (default false): row metrics are named resources applied by
  `SessionTreeDensity`; the row pitch goes from 30 (session) and 36 or 37 (folder) to 24 pixels.
- `AppSettings.ActivateOpenSessionOnTreeClick` (default false): `TreeClickActivationDecision`
  resolves a plain click released on the row it was pressed on; a detached tab is raised through
  `ISessionWindowService.BringDetachedSessionToFront`.
- `AppSettings.FolderOrder`: a flat list of local folder paths whose position is the rank, compared
  ignoring case. `FolderOrdering` sorts siblings; Alt+Up, Alt+Down, `TreeCtxMoveUp` and
  `TreeCtxMoveDown` nudge a folder or a session. Rename and delete rewrite the list. Known limits: an
  undo of a move does not restore the rank, and a nudge under a filter can swap with a hidden
  sibling.

### Tab strip (#756, #758)

- The strip is 37 pixels high instead of 55 (`SessionTabHeight`, `SessionTabItemPadding`,
  `SessionTabHeaderPadding`); pointer targets stay at 24 pixels. `ThemedTabItemStyle` is unchanged.
- `AppSettings.SessionTabGroupsOnOwnRow` (default false), effective with tab grouping on:
  `ConnectionViewModel.TabGroupHeaders` feeds a header row above the strip. The shown folder is
  recomputed on every refresh from the selected tab; every other folder is collapsed, its head
  included. Each folder remembers its last selected tab for the life of the window. A hidden folder
  carries `SessionTabGroupAttention` (Disconnected or Failed, Failed wins). Closing the last tab of
  the shown folder selects a visible tab. The row is one tab stop with arrow navigation.

### Properties panel (#757)

- `SessionPropertiesEditViewModel` edits display name, host, port, username and folder in the panel.
  The save re-finds the profile by id, refuses when the connection type changed meanwhile, validates
  the merge of typed and stored values, and writes only the changed fields. The read-only summary is
  hidden while the form is open.

## 2026-11-05: missing MobaXterm variables (v2026.110502)

One fix and one test fix, merged as #750 and #749. The user-facing summary and the upgrade notes are
in the release notes.

### Shared session import report (#750)

- **One finding per unresolved variable.** `SharedSessionImportReportBuilder.GroupUnresolvedVariables`
  folds the `Unresolved` findings of one source by variable name (case-insensitive) into one Warning
  whose `SharedSessionReportEntry.Sessions` lists the affected sessions, sorted by folder then name.
  The folded entry keeps its folder only when every session shares it, and takes the place of the
  first finding it folds. The badge and the header count variables.
- **Copy and CSV per session.** Plain text lists each affected session on an indented line; the CSV
  writes one row per session with the same explanation.
- **No wrap inside a gateway token.** `SharedSessionImportReportFormatter.KeepOnOneLine` joins the
  characters of a whitespace-free token with U+2060 for the dialog only (`DisplayExplanation`); Copy,
  CSV and `AutomationProperties.Name` keep the plain text.

### Settings: MobaXterm import variables (#750)

- `MobaXtermImporter` records every `[NAME]` token met in a login field in
  `MobaXtermImportResult.ReferencedVariables`, resolved or not; `SharedSessionSourceState.Variables`
  carries them, sorted.
- The variables card lists each name an enabled, loaded shared source uses and no row defines
  (trimmed, case-insensitive), with an Add button per name. The button adds a row with that Name and
  an empty Value and focuses Value through `FocusRequestBehavior`; nothing is saved, and a polite
  live-region status says what was added. A row with an empty value counts as defined.
- `MOBAXTERM-SHARED-SESSIONS.md` (en, fr) explains Name vs Value with the DAS example.

### Tests (#749)

- `ServerDialogAgentProbeTests`: the `SshDialog` helper waits for the probe started by the RDP to SSH
  switch before returning. Without a UI thread its continuation could write the "agent off" text over
  a chip the test had just cleared. Test-only; in the app the continuation runs on the UI thread.

## 2026-11-05: shared import report and SFTP upload fixes (v2026.110501)

Two fixes, merged as #746 and #747. The user-facing summary and the upgrade notes are in the release
notes.

### Shared session import report (#747)

- **Likely copy error.** `SharedSessionImportReportBuilder.CorrelateCopyErrors` folds a duplicate
  pair whose one session is a name and host mismatch and whose other is named after the host into
  one `LikelyCopyError` on the mismatched session; that mismatch and both duplicates are dropped. A
  group of three or more, a pair of two mismatches and a plain duplicate are unchanged.
- **Severity.** `SharedSessionReportEntry.SeverityOf`: `GatewayOutlier` is Info, every other check
  Warning, and the check order lists the warnings first. `SharedSessionSourceState.WarningCount`
  drives the tree root badge and the reload status line (`SharedSessionSourceReload.PreviousWarningCount`);
  the Settings Report button still shows for any finding. The header reads "N warnings, M info",
  group headings name the severity, and the CSV gains a first Severity column.
- **Gateway as written.** `MobaXtermImportResult.GatewayWrittenNames` keeps each gateway's name with
  its login unresolved; the report shows it instead of the resolved name.
- **Wording.** A duplicate reads "Reaches {host}, same host as session {other}." (en, fr, es).

### SFTP uploads (#746)

- A selected or dropped local root that vanished, or that the existence probes cannot access, is
  collected in `UploadPlanOutcome.SkippedUnavailableSources`, logged and surfaced as a non-blocking
  status warning; the job stays Completed, since a retry cannot bring back a missing source. A
  conflict-dialog Skip is an explicit choice and is not reported.

## 2026-10-29: audit hardening release (v2026.102901)

The full audit of 2026-10-27 (lots A to J, then the P3 lots K to S and the follow-ups F2 to F10),
merged as #712 to #744 (#732 closed, #737 left open). The user-facing summary and the upgrade notes
are in the release notes.

### Trust at the import boundary (#716)

- **Citrix ICA path.** `CitrixHandler.TryNormalizeIcaFilePath` refuses a UNC or device path, an
  alternate data stream and any extension but `.ica` before any file system call;
  `ProfileExecutionTrust.CarriesLocalExecutionPayload` now covers a Citrix profile with an ICA file,
  so an imported one asks for confirmation.
- **Network paths.** `ImportedPathPolicy.IsNetworkOrDevicePath` is the one textual predicate;
  `ImportedProfileSanitizer` clears such values (SSH key, ICA, local shell, web program, gateway key
  path) and the import summary lists each dropped field.
- **External tool values** that would not stay one argument are refused (#716), and so is a
  credential command value (#740, F3).

### Command Library sync and generator (#714, #718, #731)

- **Deterministic public ids** (UUIDv5 of the seed id) for the shipped catalogue; schema steps 10 to
  12 add the `SyncTombstones` table, rewrite seed ids and give a lower-case original with an
  upper-case twin a new id.
- **Only user content travels** (`SharedLibraryContent.IsShared`); tombstones (`_deleted.json`)
  replace authoritative orphan removal; templates follow their action; categories are newer-wins;
  runbook steps are keyed by `actionPublicId`; a conflicted pull takes the remote and a push is
  refused mid-merge; shipped actions are soft-retired.
- **Generator.** One pass over the original pattern, so an inserted value is never rescanned (S-04);
  value regexes end with `\z`, numbers parse under the invariant culture and type names lower-case
  invariantly (D3-1, D3-2); `TemplateParameter.Flag` drops the flag of an empty optional parameter
  (D3-3, 29 parameters of 19 shipped actions declare one).

### Persistence and shutdown (#713, #715, #731, #743)

- **`OnExit` is synchronous** and waits for the exit tail in one bounded nested frame
  (`BoundedDispatcherWait`); logoff defers the window state to that tail. A missing `settings.json`
  or `servers.json` is restored from a readable `.bak`; a Notes close that cannot take the write lock
  is refused.
- **Hosts editor.** The file is a list of lines (`HostsFileDocument`, `HostsFileStore`): comments,
  aliases and encoding round-trip, backups go under the data root (`hosts-backups`, newest 10 plus
  `hosts.original`), a changed file is refused by SHA-256, dirty tracking guards Reload and close.
- **Smaller stores.** Scan history uses the atomic restricted writer, a corrupt network knowledge
  base is set aside, the diagnostic log is bounded by age and size, and sync history keeps 500
  entries per remote.
- **Notes.** The editor reports a change only for a user transaction, `TryApplyEditorMarkdown`
  refuses identical markdown while clean, `[[links]]` are written unescaped, and the Milkdown bundle
  is rebuilt with patched npm dependencies (#739).

### Protocols (#717, #727, #729, #740)

- **Telnet.** A server FIN is exit code 0 (no reconnect); a connect timeout is told from a cancel;
  TCP keepalive and a single ordered write queue; ECHO, SGA and TTYPE are accepted.
- **FTP** starts in the working directory and classifies connect failures. **VNC** carries clipboard
  text as UTF-8, requires a per-proxy random token and the exact page origin, types connect failures
  and survives an aborted upgrade.
- **Citrix** window capture no longer throws on multi-user hosts.
- **Credential checks.** Direct MySQL and MSSQL and gateway VNC return `CredTestStatus.NotSupported`
  ("Not tested") and send nothing; gateway SQL clients print `RC=n` first and are accepted only on
  exit 0 and the expected result line (`ClassifyTunnelQuery`); Telnet shares `IsTelnetLoginAccepted`;
  the FTP, HTTP, PostgreSQL and VNC replies are read strictly; the SMB server name is read from the
  `srvinfo` header line.

### Imports, discovery and cron (#718, #733, #723)

- **Imports.** MobaXterm byte order mark, RDCMan 2.7 names (servers without a name are reported),
  mRemoteNG inheritance resolved and unknown protocols skipped (D3-7).
- **Hostile input.** Bounds on the tunnel, NetBIOS, SNMP and NTLM parsers; the SMB info survives a
  failed probe.
- **Cron.** Day fields are ORed, `a-b/n` is honoured, month and day names are accepted, and the
  next-run preview says it is in local time.

### Installer, build and CI (#712, #730, #742, #723, #739, #741)

- **MSI ProductVersion** is `<yy>.<M>.<DD*100+seq>` (`ConvertTo-MsiProductVersion`); the assembly
  version is unchanged. Per-machine components are keyed under HKLM with new GUIDs.
- **Release gates.** `ReleasePreflight.ps1` (clean tree, master, HEAD equals origin, green push run),
  `WebView2RuntimeGate.ps1` (60-day age of the fixed runtime, signed CAB), `-AcceptCiFailure
  "<reason>"` as the one override, `gh release create --target`, and informational CI lanes appended
  to the generated notes. The edition is stamped as assembly metadata so a Standard build never uses
  a leftover runtime.
- **Inno Setup.** `[InstallDelete]` for each vendored tree, HKCU and HKLM install records,
  `innosetup.iss` saved as UTF-8 with a byte order mark, compiler output kept on failure.
- **CI.** Actions pinned to commits, read-only token, job timeouts, a packaging workflow on master,
  `Test-VerifiedInstaller.ps1` in the blocking lane, an npm audit of the Milkdown bundle, vendored
  components pinned by version and SHA-256, a `CIUnstable` inventory guard, a blocking test that
  loads `MainWindow.xaml` whole, Dependabot kept off WiX major updates, `Build.bat` and `Test.bat`
  exit with the status of what they wrap. Unused Polly, Serilog and Logging.Abstractions references
  are gone and Microsoft.* and System.* packages are at 10.0.14.

### Security hardening (#728, #729, #730)

- **Password generator** copies through `SetSensitiveText` (history and cloud clipboard excluded),
  arms the clear for the phonetic copy and finishes a pending clear on close.
- **Paste staging** folder is created restricted and swept after 24 h; the WebView2 bootstrapper
  signature is verified before it runs.
- **`SharedPostConnectTrust`** stores a versioned fingerprint (`v2:`) of the commands plus host,
  ports and users, so every existing approval is asked once more.

### Accessibility and focus (#720, #734, #725)

- Notes tree, palette, post-connect steps, regex matches, tunnel gateways, RDP chips, tag filters and
  the batch copy button are named for UIA; a census guard names item containers.
- Vault dialogs refocus after a failed attempt; five dialogs get an initial focus; save-time
  validation summaries are live regions; tall dialogs fit a 768 px working area.
- Tab order of the Web, SSH and RDP headers and of four forms; SFTP queue buttons name their
  transfer; Spanish columns widened; the hosts editor Problem cell is readable when selected.

### Localization (#719, #722, #724, #735, #736)

- Scheduled-task schedule text, macro escape errors, certificate texts, durations, quick file server
  pages, runbook variable help and the VNC page read from the catalogue; view model validation
  carries locale keys.
- The 527 seed actions have Spanish titles and descriptions and the debloat pack is English with fr
  and es blocks.
- 1,304 dead locale keys are deleted; the dead-key detector learned every runtime composition, and a
  missing lookup is recorded and logged. The documented key count is quoted as a floor rounded down
  to the hundred.

### Smaller fixes (#721, #738, #744, #742, #733)

- Closed tool tabs release their view model; startup skips hashing the seed files while their
  metadata is unchanged and logs per-stage timings.
- The action editor keeps a parameter's quoting mode on save, and its Platform and Risk combos match
  by `Tag`; a detected tool's name is no longer looked up as a locale key.
- The HTML audit report writes the interface language in `lang`; Pageant dead code removed; a
  settings write refused in a sidebar handler is contained; the SSH agent probe runs off the UI
  thread; converter brushes are cached.

### Documentation (#719, #726)

- Release notes may have an optional French mirror under `docs/fr/release-notes/`, linked by an
  absolute tag URL; relative links are refused; the typography guards cover own scripts, pages and
  release notes.

## 2026-10-27: Command Library finishing touches (v2026.102702)

The rest of the 2026-10-26 UX/UI audit of the Command Library (P2-3, the seven P3, and the
plausible Enter point), plus a Notes defect found on the way. The audit is now fully addressed.

### Button weight and on states (#706)

- **The primary style follows the terminal.** Without a terminal, Send to Terminal kept the filled
  primary style while disabled, beside a secondary Copy. The view now gives the primary style to
  Copy when `HasTerminalSink` is false and to Send otherwise, by `SetResourceReference` (a style
  cannot be swapped by a trigger on the button itself). Send stays visible: a gesture hidden on a
  state read once becomes unreachable when a terminal appears later.
- **History, Runbooks and the favorites filter show their on state** with an `AccentBorderBrush`
  outline and an accessible name ending in ", on" (`ToolCmdLibToggleOnFormat`, en/fr/es). They stay
  `Button`s: a `ToggleButton` beside a command can be flipped through UIA without the view model.
  Pinned by `CommandLibraryButtonStateTests`.

### Finishing points (#707)

- **No required-field error before the first edit**, unless the shipped default itself is wrong:
  the message is held back only when the error count equals the count of empty required fields.
- **Rows named for UIA** (parameters, examples, links, broadcast targets, runbook variables) through
  each `ItemContainerStyle`; set in the data template the name is inert.
- **Risk badge minimum width** (64 px, fits EJECUTAR), so titles start in one column; **Duplicate
  uses `F413`** instead of the Copy glyph; **unique tab indices** following the screen;
  `Consolas` x7 becomes `FontFamilyMonospace`.
- Pinned by `CommandLibraryFinishingTests` and `CommandLibraryValidationDisplayTests`.

### Hidden-generator shortcuts and the Notes width (#708)

- **Enter in a runbook variable copied the hidden generator's command, and Ctrl+Enter sent it.** A
  single-line `TextBox` does not handle Enter, so it bubbled to the view's `InputBindings`. Copy,
  Send and Insert now require `IsGeneratorVisible`. Pinned by
  `CommandLibraryHiddenGeneratorShortcutTests`, with a real Return raised in the variable.
- **The Notes sidebar width was never restored**: the view asked DI for `AppSettings`, which is not
  registered. It reads `ConfigManager.CurrentSettings`; `AppSettingsServiceLookupGuardTests` refuses
  `GetService<AppSettings>` in the sources.

### Runbook editor and run panel (#709)

- **Runbook editor rows named for UIA**: variables by reference, steps by command or action title,
  parameters by label (`RunbookDialogRowNameTests`).
- **The run panel weighs Copy and Send on the run's `HasTerminal`**, like the command detail.
- **Design tokens**: theme tokens replace the literal paddings and margins equal to them in the view
  and the runbook dialog; repeated values without a token are named once as local resources.
  `CommandLibraryDesignTokenGuardTests` refuses a written-out font family or a token-equal spacing in
  those two files.

### Test stability (#710)

- `SessionCoordinatorPreMountTests` joins the protector collection: loading the shell unseals saved
  secrets, which the runtime guard reported only when the settings read completed synchronously.
- The grip drag test sizes its drag to the room the rendered body leaves, and prints the measured
  heights when there is none; one runner laid the body out shorter than the window asked for.

## 2026-10-27: a Command Library that fits a laptop screen, with a resizable panel (v2026.102701)

From a UX/UI audit of the Command Library on 2026-10-26 (1 P1, 4 P2, 7 P3; the P1 and P2 are in
this release, the P3 remain open). Each defect was measured on the running build before the fix.

### Layout of the bottom of the tool (#701)

- **The list and the command bar stay on screen in a short window.** The generator, history and
  runbook panels sat in auto rows under the list; a `Grid` measures an auto row against infinity,
  so the generator took its full 450 px cap whatever was left. At 1024x768 the list got 0 px and
  Copy / Insert / Send were clipped below the tool. The body is now a `DockPanel` (a docked panel
  is measured against the height really left) and each panel's `MaxHeight` comes from the new
  `RemainingHeightConverter`: `min(cap, body - 128 px)`, the 128 px being the list's two-row reserve.
  Pinned by `CommandLibraryBottomPanelLayoutTests` (rendered at 520 px: red with `Copy ends at 579 px
  in a view 520 px high`) and `RemainingHeightConverterTests`.
- **History rows span the panel.** The collapsed empty-state text was the history `DockPanel`'s last
  child and took the fill, leaving the list docked left at the width of its content (160 px of 900).

### Generator after the history or the runbooks (#702)

- **Closing the history or the runbooks shows the selected action's generator again.** Opening them
  hid it without clearing the selection, and clicking the still-highlighted row changed nothing.
- **Replaying a history row of the action already selected works.** `SelectedEntry = target` was a
  no-op, so the generator stayed hidden and the replay returned with the history still open. The
  eight existing replay tests all started with no selection. Pinned by four new tests in
  `CommandLibraryHistoryReplayTests`, three of them red before the fix.

### Resizable bottom panel (#703)

- **A grip on the top edge of the open panel** sets its height by mouse drag, or by Up / Down
  (16 px) once focused; a double-click restores the automatic height. One height for the three
  panels, saved as `CmdLibBottomPanelHeight` in `settings.json` (0 = automatic) and read back from
  `ConfigManager.CurrentSettings`. A chosen height lifts the panel's cap but never the list's
  reserve. The grip overlays the bottom edge of the list so the list keeps its whole reserve.
- Two defects of the first version were caught only on the running app, while every event-driven
  test was green: the grip was drawn in the tool header, and the saved height was never restored
  because `AppSettings` is not registered in DI. `TheGripSitsOnTopOfTheOpenPanel` now pins the
  position.

## 2026-10-26: clearer Settings sections, and the last contrast gaps closed (v2026.102602)

### Settings (#694)

- **The rail's group names read as headings**, the way Heimdall-rs draws them: upper case through
  the new `UpperCaseTextConverter` (interface language casing; the automation name keeps the name as
  written), 24 px above a group (was 14), sections indented 10 px under it, rail 210 to 220 px.
  Colour unchanged (`TextTertiaryBrush`). Pinned by `AGroupHeadingStandsOutFromItsSections` and
  `TheUpperCaseFollowsTheInterfaceLanguage`.

### Contrast follow-up (#693, #695, #696, #698, #699)

A second pass on 2026-10-26: the static audit re-run on master with the colours the C# code itself
derives (every pair under the 9 accents), the 14 themes not yet seen measured on screen (280 of 280
regions at their threshold), and the terminal page read live over CDP.

- **Pressed primary outline** (#693). In `PrimaryButtonStyle` the `IsPressed` trigger now follows
  `IsFocused`: a press focuses the button and the later trigger wins, so the focus border hid the
  pressed outline. Pinned by `APressedPrimaryButtonsOutlineWinsOverItsFocusBorder`.
- **RDP import status chips** (#695). The status cell is a vertical `StackPanel` of left-aligned
  chips whose text wraps, instead of a `WrapPanel` that cut a chip wider than the column; the three
  text columns give 50 px to it. Pinned by `StatusChips_StackAndWrapInsideTheColumn` and
  `HeaderAndRows_ShareTheirColumnWidths`.
- **Terminal scrollbar and loading text** (#696). They were fixed Dracula colours; they now take
  `TerminalSearchChrome`'s derived colours: the scheme's background for the track, the 3 to 1 border
  for the thumb, the 4.5 to 1 text for the hovered thumb and the loading text.
- **Input outline and status outlines** (#698). `InputBorderBrush` paints the new derived
  `InputBorderColor` (3 to 1 on the window and on a card; Dracula was 1.94 on a card). 38
  `BorderBrush` / `Fill` / `Stroke` sites move from the raw semantic brushes to the `*IndicatorBrush`
  colours (2.91 on a Dracula card); an outline on its own fill keeps the raw brush. Guarded by
  `StatusOutlinesAndGlyphsUseTheDerivedIndicators`.
- **Last gaps** (#699). No `Opacity` on secondary or tertiary text anywhere (eight sites at 0.85,
  4.48 to 1 on Parchment; the guard now covers every view, not only the Notes tool). The JWT part
  colours are derived to 4.5 to 1 on the window and a card (4.00 on a Drakul card). The RDP health dot
  paints the derived indicators, the neutral one at rest (was `TextDisabledBrush`, 1.85).
- Not changed, on purpose: the pressed primary outline measures 2.11 to 1 against the window; forcing
  3 to 1 would merge it back into the accent fill, which #693 just fixed.

### SSH (#697)

- **A refused plink sign-in is named correctly under load.** When plink exited before opening the
  tunnel, the start joined the stderr drain for 500 ms and then cancelled it; on a loaded machine the
  drain had not read "Access denied" yet, and the result was `TunnelPortNotListening` instead of
  `AuthRejected`. The start now awaits the drain of an exited plink for up to 5 s (no blocked
  thread), still bounded for a pipe another process holds open. Pinned by
  `StartAsync_StderrReadLateAfterTheExit_StillNamesTheRefusal` and
  `StartAsync_StderrThatNeverCloses_StillReturns`; found by running the suite with one CPU burner per
  core.

- Tests: App.Tests 11,333, Core.Tests 4,552, UiTests 240, Ssh 646, Sftp 525, Rdp 576, Terminal 134,
  TwinShell 207 (18,213 passed).

## 2026-10-26: Magellan by default, and contrast that holds on every theme (v2026.102601)

### Theme (#684)

- **Magellan is the default theme** (owner decision 2026-10-25). `HeimdallThemeService.DefaultTheme`,
  the new `AppSettings.FactoryDefaultTheme` (which `AppSettings.DefaultTheme` and the Settings panel
  start from) and `config/settings.default.json` now name `Magellan` instead of `Drakul`. It applies
  only when no theme is set: a fresh install, a settings file or an imported legacy file without
  `DefaultTheme`, or an unknown name that falls back. A recorded choice, `Drakul` included, is kept
  and not migrated. The theme's per-setting marker and reset compare with `Magellan`; the full
  "Reset to defaults" still keeps the current theme, as before. Pinned by
  `TheDefaultThemeIsMagellanEverywhereADefaultIsStated` and `TheThemeMarkerComparesAgainstMagellan`.

### Contrast (#685 to #691)

A contrast audit of the 17 themes and 9 accents (2026-10-25) measured every foreground and ground
pair the XAML draws; these fixes close what it found.

- **Screens that failed on Magellan** (#685). Status-line separators move from the decorative
  `BorderBrush` to `TextTertiaryBrush` (1.27 to 1 before); the ARP alert dismiss glyph, the external
  tool provider badge, the inactive onboarding dots, the active broadcast pill and the RDP import
  "skipped" chip get readable colours; Notes tool text is no longer dimmed with `Opacity`; a pressed
  primary button keeps the accent fill and outlines it with the pressed shade, since no label colour
  reaches 4.5 to 1 on that shade in every theme. Pinned by `ThemeScreenPairContrastTests`.
- **Derived text over hovered and selected rows** (#686). `ThemeTextColours` derives the semantic
  and accent text colours against four grounds (window, card, hovered row, selected row) instead of
  two; Magellan's error text was 4.06 to 1 on a hovered row, Cinder's 3.63. New
  `AccentHoverFillBrush`: the primary button's hover fill is the hover shade where the label reads on
  it, the pressed shade where it does not (Parchment and Folio).
- **Semantic text on the derived `*TextBrush` keys** (#687). About 60 sites (XAML Foregrounds,
  converters, view-model keys, code-behind) painted text with the raw `ErrorBrush`, `WarningBrush`,
  `SuccessBrush`, `InfoBrush` or `AccentBrush`, 2.91 to 1 on a Drakul card. `SemanticTextBrushes`
  maps a shared fill key to its text key; `SemanticTextForegroundGuardTests` replaces
  `AccentForegroundSetterGuardTests` and walks the four doors for all five brushes.
- **Derived secondary text** (#688). `TextSecondaryBrush` and `TextTertiaryBrush` paint the derived
  `SecondaryTextColor`, 4.5 to 1 on the four grounds. Dracula's secondary text was its comment colour
  #6272A4, 3.03 to 1 on the window and 1.94 on a card; it becomes #AFB8D1.
- **Accents follow the accent tint** (#689). ThemeForge applies a tint to the accent brushes only, so
  `ThemeTextColours` now reads the accent the application paints (`ActiveAccentColor`): accent text,
  the selected-row tint, the local badge and the local protocol mark follow the tint. New
  `AccentBorderBrush`, the accent derived to 3 to 1 on the window and a card, for 59 outlines (focus
  rings, focused inputs, selected items, checked toggles).
- **Terminal** (#690). The terminal page asks xterm.js for `minimumContrastRatio` 4.5, so every ANSI
  colour reads on its cell whatever the scheme. The search bar takes its colours from the active
  scheme through `TerminalSearchChrome` instead of fixed Dracula greys (no-match status 3.77 to 1).
- **Status dots and the import chip outline** (#691). The session tree and session properties dots
  paint `Success/Warning/Error/Info/NeutralIndicatorBrush`, derived to 3 to 1 on the four grounds
  (the Dracula error dot was 2.91 on a hovered row); the neutral ring of a local session is now a
  visible grey. The RDP import "partial mapping" chip snaps to device pixels: its 1 px outline was
  drawn as two blended rows, 2.2 to 1 on screen.
- Checked on screen with the master build on Magellan, Dracula and Parchment, default and red
  accents: rows, primary button hover and press, focus rings and the RDP import chips.
- Tests: App.Tests 11,302, Core.Tests 4,552, UiTests 240, Ssh 644, Sftp 525, Rdp 576, Terminal 134,
  TwinShell 207 (18,180 passed).

## 2026-10-23: subscribed Citrix apps, idempotent re-import, and Workspace settings (v2026.102301)

### Citrix Workspace (#680, #681, #682)

- **Subscribed applications only** (#680). `CitrixCacheScanner.ParseCacheFile` now reads the
  `<ServerState>` element of each `<resource>` in Citrix Cloud / Workspace SelfService cache XML
  files and skips resources whose state is present and not `Subscribed` (case-insensitive), while
  keeping legacy on-premises resources that omit `<ServerState>`. `ExtractCitrixId` parses the
  `-CitrixID` token (quoted or unquoted) from `<LaunchCommandLine>` into `CitrixResource.CitrixId`
  and `ServerProfileDto.CitrixId`, preserved across dialog edits and profile sanitizers.
- **Idempotent cache re-import** (#681). `CitrixImportMerger.Merge` matches incoming cache
  profiles against existing Citrix profiles by `CitrixId` (`StringComparison.Ordinal`) instead of
  appending duplicates on every scan. Matched profiles refresh `CitrixLaunchCommandLine`,
  `CitrixStoreFrontUrl`, `CitrixAppName`, and `RemoteServer` while preserving `Id`, `DisplayName`,
  `Group`, notes, favorites, sort order, tags, and `ExtensionData`. Duplicate `CitrixId` entries
  within a single scan keep the first occurrence and log a warning count without exposing IDs;
  unmatched profiles are never deleted.
- **Workspace path, cache folder, and store prefix settings** (#682). Added optional
  `CitrixSelfServicePath`, `CitrixCacheDirectory`, and `CitrixCacheStorePrefix` settings under
  `Settings > Advanced > Tools & integrations`. `CitrixCacheScanner.Scan(cacheDirectory, storePrefix)`
  filters `*_Cache.xml` files by validated store prefix (`OrdinalIgnoreCase`), rejecting path
  separators, wildcards, and invalid file-name characters. `CitrixHandler` uses
  `CitrixSelfServicePath` only when it points to an existing `SelfService.exe` file
  (`OrdinalIgnoreCase`), falling back to the default probe list with a warning otherwise.
  `SettingsViewModel.ImportCitrixAppsAsync` now runs the cache scan off the UI thread via
  `Task.Run` and reports added, updated, and already up-to-date counts in the summary dialog.
- Tests: `CitrixCacheScannerTests`, `CitrixCacheScannerScanDirectoryTests`,
  `CitrixImportMergerTests`, `CitrixHandlerTests`, and `SettingsViewModelTests` (17,966 passed).

## 2026-10-22: a whole outline on the selected tab, no quick add button (v2026.102201)

### Session tabs (#677, #678)

- **Whole outline on the selected tab** (#677). `ThemedTabItemStyle` in `CommonControls.xaml` put
  a right `Margin` on the TabItem itself; inside a `TabPanel` that left the template root `Border`
  at the full slot width, so its right edge was clipped and the selected session tab read as cut
  on one side. The TabItem now has `Margin="0"` and the 4 px gap is the root `Border`'s own
  `Margin="0,0,4,0"`. The selected outline used `BorderBrush`, which equals the card colour on
  every shipped theme, so no outline showed: it is `BorderStrongBrush` (the derived 3:1 border).
  Measured on the running build by reading the pixels at both edges. The ServerDialog sub-tabs use
  the same style and get the same outline.
- **No quick add button** (#678). `Mw_SessionTabQuickAddButton` at the right end of the session
  tab strip called `OnQuickConnectButtonClick`, the same action as the toolbar Quick Connect
  button (Ctrl+K), and is removed. The tab list button stays, shown while the tabs overflow.
  `MainWindow.ComputeTabStripReserve` loses its quick add parameter: the strip reserves
  `listButtonWidth + TabStripButtonGap` only while overflowing, 0 otherwise, and overflow is still
  judged with the list button's share of the current margin added back.
- Tests: `SessionTabOutlineMarkupTests` (`TheTabItemCarriesNoMarginOfItsOwn`,
  `TheTabGapIsTheBorderMargin`, `TheSelectedTabIsOutlinedWithTheStrongBorder`);
  `TabStripReserveTests` follows the 4-argument signature and gains
  `OnlyTheListButtonSitsAtTheStripRightEnd` (list button in its right-aligned row, no element named
  `Mw_SessionTabQuickAddButton`, two Quick Connect click sites left).

## 2026-10-21: one rail for every setting (v2026.102103)

### Settings (#674, #675)

- **Scroll bar at the window edge** (#674). `SettingsRailTabControlStyle` capped its section
  column at 940 px, so the section `ScrollViewer` and its scroll bar stopped there on a wide
  window. The column is a plain star; the cap moved onto the section content. The
  `SettingsRailContentMaxWidth` token is removed.
- **One grouped rail** (#675). `Mw_SettingsSubTabControl` is now the single rail: the six top
  TabItems are gone and every section TabItem carries its group; `SettingsRail` renders a disabled,
  non-focusable heading TabItem per group (the six `Mw_SettingsTab*` ids sit on the headings) and
  scrolls; Up and Down skip the headings. Navigation routes resolve to a section:
  `OnNavigateToGatewaySettings` selects `Mw_SettingsSshSubTabGateways`, `SettingsSearchEntry`
  carries (Target, Section), `RefreshSettingsRailErrorCounts` walks `SettingsRailSections`;
  `OnSettingsRailSelectionChanged` brings the section and, for the first of a group, its heading
  into view (`SettingsRailHeadingAbove`). Terminal gains `Mw_SettingsTerminalSubTabAppearance`.
  `Mw_SettingsResetRdpDefaults` moves to `SettingsRail.ContentFooter`, shown under an RDP section.
- **No card in a card** (#675). The Settings area and the open section lost their rounded
  surfaces; the rail keeps a `BorderStrongBrush` right divider, the section cards keep `CardBrush`.
- **Apply glyph** (#675). `SettingsApplyBadgeStyle` is gone; each card title carries a
  `FontFamilyIcons` glyph (E945 applies immediately, E74E saved immediately, E8A7 applies to new
  connections) in `AccentTextBrush` with a `ToolTip` and `AutomationProperties.Name` from the
  existing keys, and `Mw_SettingsApplyLegend` at the rail foot explains the three.
- **Section width** (#675). Each section `ScrollViewer` holds a `Grid` with one star column capped
  at `SettingsContentMaxWidth` around the section `StackPanel`, so cards fill the cap and stay
  against the rail while the scroll bar stays at the edge (a Left-aligned panel with a `MaxWidth`
  shrank the cards to their content).
- Tests: `SettingsSingleRailMarkupTests` (groups, headings, no top tabs, no card in card, no
  badge, glyph names, legend), `EveryRailSectionTakesTheSameWidth` pins the capped column shape,
  `SettingsRailErrorCountTests.TheFirstSectionOfAGroupNamesTheHeadingAboveIt`; the search index
  and navigation tests follow the (Target, Section) shape. `docs/SETTINGS-FAQ.md` (EN, FR) no
  longer describes the top tabs.

## 2026-10-21: tool icons back, readable text on every theme, dialogs without caption boxes (v2026.102102)

Graphic pass over the interface (checks UI-01 to UI-08 of the project audit, static plus a live
pass on Drakul and Parchment at 1400x900 and 800x600).

### Tools tab and Port Scanner (#666, #672)

- **Tool card icons** (#666). `ToolsTabPopulationService.CreateToolsTabCard` placed the icon
  `Path` inside the tinted `Border` whose `Opacity` was 0.12, so WPF drew the icon at 12 percent on
  every card. The tint and the icon are now siblings in a `Grid` (`ToolCardIconTintOpacity`);
  guarded by `ToolsTabCardIconOpacityTests`, which walks from the `Path` to the card and requires an
  effective opacity of 1.
- **Single colon** (#666). `PortScannerView.FormatStatLabel` adds `:` only when the locale label
  does not already end with one ("Open:" printed "Open:: 0"); `PortScannerStatLabelTests`.
- **SNMP Walker glyph** (#672). `Geo.Tool.SnmpWalker` was line segments with no area, invisible
  under a `Fill`; redrawn filled, and `ToolIconGeometryAreaTests` requires an area for every
  `Geo.Tool.*` geometry.

### Theme bridge and contrast (#668, #670, #672)

- **Derived text colours** (#668). `Theming/ThemeTextColours` derives `ErrorTextColor`,
  `WarningTextColor`, `SuccessTextColor`, `InfoTextColor` and `AccentTextColor` from the theme
  colour of the same meaning, moving HSL lightness one percent at a time until the colour reaches
  4.5:1 on `BackgroundColor` and on `SurfaceAltColor`, and keeping it byte-identical when it already
  does. `HeimdallThemeService` writes them into the application resources in `ApplyTheme` and on
  `OnThemeForgeThemeChanged` (theme and accent tint). New brushes `InfoTextBrush` and
  `AccentTextBrush`; `ErrorTextBrush` and friends now point at the derived colours (Drakul error on
  card 2.91:1 to 4.57:1, accent on card 3.79:1 to 4.69:1). `ThemeSurfaceTokenContrastTests` runs
  over `ThemeForgeNames.All`.
- **Hints** (#668). 23 readable texts painted with `TextDisabledBrush` (TextSecondary at 0.55:
  3.33:1 Drakul, 2.40:1 Parchment) switched to `TextSecondaryBrush`; `TextDisabledBrushGuardTests`
  refuses the brush on prose, with an allow-list for state glyphs and `IsEnabled=False` setters.
  `AccentTextBrush` replaces `AccentBrush` on every text attribute site (93), then on the setters
  and code sites (#672, `AccentForegroundSetterGuardTests`).
- **Strong borders** (#670). `BorderStrongColor` is derived from `BorderColor` to 3:1 on the
  background and on a card (every shipped theme defines `BorderColor` equal to `SurfaceAltColor`:
  1.00:1 on a card, 1.56:1 on the Drakul background, 1.17:1 on Parchment). `BorderStrongBrush` is
  used on the sidebar divider, the toolbar and status bar rules, the 104 tool header and footer
  rules, `ThemedDataGridColumnHeaderStyle`, the `GridViewColumnHeader` style,
  `DialogSectionCardStyle`, the session properties card (#670) and the sidebar properties panel
  divider (#672); `BoundaryLineBrushMarkupTests`. `BorderBrush` is unchanged elsewhere.
- **Overlay and fallbacks** (#671). `OverlayBackground` is `BackgroundColor` at 0.70 instead of
  `#B3000000`; `TextDiffView` tints from `ErrorTextBrush` / `SuccessTextBrush` with no literal
  fallback; `MarkdownLivePreviewTransformer` dims from `TextSecondaryBrush`.
  `HardcodedColorGuardTests` now covers those three files.
- The accessibility checklist (EN and FR) describes the derived brushes and `BorderStrongBrush`.

### Dialogs (#667)

- **No caption boxes on modal dialogs.** `Behaviors/DialogChromeBehavior.HideCaptionButtons`
  clears `WS_MINIMIZEBOX` and `WS_MAXIMIZEBOX` on `SourceInitialized`; applied to the 25 dialogs
  that kept the full chrome (the 10 `ToolWindow` dialogs are unchanged). `DialogCaptionButtonsTests`
  requires one or the other on every `Views/Dialogs/*.xaml` window.
- **Combo boxes fit their values.** 37 `<ComboBox Width=...>` became `MinWidth` after measuring
  the longest EN and FR item with `FormattedText`; `ComboBoxWidthGuardTests` keeps the 15 measured
  exceptions and re-measures them (ES added in #672, which widened `SshAgentPreference`).

### Main window (#669, #671)

- **Scheduled grid** sets `CanUserAddRows="False"` and `CanUserDeleteRows="False"` (the new-item
  placeholder row showed a lone check box); `DataGridPlaceholderRowGuardTests` covers every
  editable grid.
- **Empty states.** Tunnels and Scheduled use `EmptyStateStyle` with a glyph, the title, the hint
  and the action, like Sessions; the gateway link moved into the Tunnels card;
  `TabEmptyStateConsistencyTests`.
- **SSH and local session header** uses a `Grid` with the `SessionHeader*MaxWidth` tokens, so
  `CharacterEllipsis` engages at narrow widths; `SshSessionHeaderLayoutTests`.
- **File panes.** `SftpViewMetrics.FitNameColumnWidth` counts the 12 px of row chrome (border,
  padding and the 2 px `GridViewRowPresenter` adds) and clamps to the minimum name column, shared by
  `LocalFileBrowserView` and `EmbeddedSftpView`; `FileBrowserPaneHorizontalFitTests`.
- **Onboarding card placement.** `MainWindow.OnboardingCardOrigin` places the tour card beside its
  target (centred in the free band), then below, above, and the window centre last;
  `OnboardingCardPlacementTests`.
- **Startup focus.** `RestoreStartupSelection` restores the last selected row and hands focus to
  it, or to `Mw_FilterBox`, when focus sits on the tree container; `StartupTreeFocusTests`.
- **Tokens** (#671). 45 literal font sizes (XAML attributes and setters, `EmbeddedSessionManager`,
  `ToolsTabPopulationService`) read a typography or icon token; `FontSizeTokenGuardTests`.
  `SpacingXxs` (2) and `SpacingMl` (16) added and the uniform `Margin`/`Padding` literals of 2 and
  16 migrated; `SpacingTokenScaleTests`.

## 2026-10-21: shared MobaXterm sessions a team can use on day one, a command library in your language with runbooks, and a masked copy of terminal output (v2026.102101)

### Command Library (#656-#663, #665)

- **A sound catalogue** (#656). Every shipped template generates with its shipped defaults
  (theory `GenerateCommand_EverySeedTemplate_AcceptsItsShippedDefaults`, one row per template);
  four seeds did not and are fixed. The dangerous-character blacklist applies only where quoting
  does not protect: `CommandPatternQuoting.GetPlaceholderQuoteContexts` lexes each placeholder as
  Bare, SingleQuoted or Expanding (PowerShell and bash rules), and `RequiresCharacterBlacklist` is
  one predicate read by both validation paths; control characters stay refused everywhere.
  `IsValidPath` judges a path by shape (not blank, no control character, at most
  `MaxPathLength`); the AppData rule and the `~` / `%` refusals are gone. Two validation messages
  localized. 65 seeds lose 159 filler examples (man / help pages, repeats, more than 10 per list),
  guarded by `SeedExampleListGuardTests`; the import door truncates to `MaxActionExamplesCount`.
  Dead seed fields removed, guarded by `SeedSchemaGuardTests`.
- **The library knows its session** (#657). `CommandHistory.TargetHost` and `IsExecuted` (schema
  step 5), shown in the history panel with a Sent / Copied badge and a "This host only" filter.
  `ServerProfileDto.RemoteOs` (Auto, Windows, Linux) edited in the server dialog and resolved by
  `RemoteOsResolver` for the platform filter, the post-connect step resolver and the picker; a
  library docked beside a terminal reads host, user, protocol and OS from that terminal's profile.
  User parameters (`user`, `username`, `login`, `account`, `samaccountname`) prefilled from the
  session. Command preview under each row (`CommandLibraryActionEntry.CommandPreview`, 96
  characters). **Insert** (`Shift+Enter`, `ITerminalCommandSink.WriteText`) types without
  submitting and records history as not executed. Export asks its scope first
  (`CommandLibraryExportScope`: Mine, CurrentFilter, Everything) through the new
  `IDialogService.ShowChoiceAsync`.
- **The catalogue in English with its French beside it** (#658). `ActionTranslation` carries the
  translated parameter text and example descriptions, read and written as a `translations` object
  keyed by culture (`ActionTranslationsJsonConverter`, columns `ParametersJson` / `ExamplesJson`,
  schema step 5), carried by seeding, the library import and the Git sync DTO. `ActionLocalizer`
  applies the culture at presentation only (library, palette snippets, post-connect picker); a
  row keeps the stored pivot and an edit starts from it; a language switch reloads the library
  keeping filters and selection. Categories are thirteen ASCII keys (`CommandCategories`) resolved
  to glyph and localized label by `CommandPresentationResolver`; `CategoryMigration.Normalize`
  maps the old emoji strings at the import doors; the search matches key and label. Installed
  databases pick up a changed seed: a SHA-256 of the seed directory is compared with the
  `SeedState` table (schema step 6) and `SystemSeedRefresher` rewrites surviving ids in place
  (public id and creation date kept, so favorites and history survive), deletes retired ids and
  leaves user actions alone, in one transaction. The 72 Windows debloat actions move to
  `data/packs/windows-workstation-debloat.json` (import envelope, not seeded; the installer purges
  the old seed files). Sync risk levels accept Info, Run, Dangerous plus the two legacy spellings
  (`CriticalityLevelNames`); sync parameters carry `allowedValues` and `quoting`, and the type list
  is `TemplateParameterTypes`. The 441 seed files are converted to the English pivot with
  `translations.fr`, fragment parameters folded or turned into choices, and the examples that did
  not fit their action dropped (three slices, each checked by a script with a positive control).
- **Capture a command from the terminal** (#659). `terminal.html` posts `library-save:` on
  `Ctrl+Shift+L` and `library-menu:` on Shift+right-click, each with the selection in base64;
  `TerminalLibraryCapture` reads them and builds the one-item menu
  (`TerminalSaveSelectionToLibrary`); `EmbeddedSessionManager` opens `CMDLIB` with a context built
  from the pane's profile plus `ToolContext.InitialCommandText`. `CommandCapture` picks the
  platform (`RemoteOsResolver`, narrowed) and joins the lines with ` ; ` or ` && `.
  `CommandActionDialogViewModel.ForCapturedCommand` prefills the editor; an open library tab gets
  `PrefillNewAction` (`ICommandCaptureTarget`) instead of a second tab; the created category is
  remembered in `CommandLibrarySessionMemory`.
- **95 new actions** (#660): 59 Linux and 36 Windows seed files, English pivot with
  `translations.fr`, typed parameters, three to six examples and official documentation links
  (every URL answered 200). Three existing actions tidied (`dns-query-record` record type as a
  choice, documentation links on `system-uptime` and `process-kill`).
- **Catalogue finishing** (#661). Seven near-duplicate clusters merged into one action each (ten
  ids deleted; the seed refresh removes them, a favorite on one is lost). `sudo` prefixed on 36
  patterns and 116 examples where root is required, with a note in nine files. `sysctl-kernel-params`
  and `hostname-show` become Info; `run-dotnet` moves to `development`; the last flag parameters
  (`ss`, `lvm`, `rsync`, `tar`, `sar`, `scp`, `strace`, `systemd-timer-list`, `ulimit`,
  `unified-delete-local-user`) become choices whose values are one token each. Seed count 527.
- **Runbooks** (#662). A runbook is the TwinShell `CommandBatch`: steps keep their parameter
  values (`BatchCommandItem.Parameters`), the batch keeps variables with defaults (`VariablesJson`,
  schema step 8), steps read back by `Order`. Panel and editor (`RunbookDialog`,
  `RunbookDialogViewModel`): name, failure mode, variables, ordered steps (library action with a
  value per parameter, or literal command with a platform). `RunbookRunViewModel` runs step by
  step: `{{name}}` substituted in action-step values only (`RunbookVariables`), template of the
  session platform, Send under `IsSendEnabled` with the dangerous confirmation (always for a
  literal step), Insert, Copy, Skip, Stop; no automatic advance. History: a sent action step is
  executed, Insert and Copy are not, literal steps write nothing. Export envelope gains `runbooks`
  (Mine and Everything), import merges by `PublicId`, Git sync carries variables and step
  parameters. `MarkExecutedAsync` writes `LastExecutedAt` only, and `BatchRepository.UpdateAsync`
  stores the `UpdatedAt` it is given, so a sync import keeps the remote timestamp. 59 new locale
  keys; documented key count 7,347.
- **Catalogue finishing** (#661). Seven clusters of near-duplicate Linux actions merged into one
  each (ten ids removed; a favorite on one of them is lost at the seed refresh). `sudo` prefixed
  on 36 patterns and 116 examples that need root, with the notes saying so. `sysctl-kernel-params`
  and `hostname-show` are Info, `run-dotnet` is in `development`, and the last flag parameters
  (`ss`, `lvm`, `rsync`, `tar`, `sar`, `scp`, `strace`, `systemd-timer-list`, `ulimit`,
  `unified-delete-local-user`) are choices; the sysctl name stays free text. 527 shipped actions.
- **Generator, import and editor finishing** (#663). An empty optional value is left out of the
  command and the spaces it leaves are collapsed (guard
  `GenerateCommand_EverySeedTemplate_ShippedDefaultsQuoteNothingEmpty`, 37 templates generated
  `''` before). A `ShellQuote` value matching `^[A-Za-z0-9._/:=@+,%-]+$` goes in bare where the
  lexer classes every occurrence Bare, except on Windows a leading `-` or `@` or a comma (a
  parameter name, a splat, an array). `ValidateParameterValue` uses the same `MessageKeys` as the
  validation path, the two template bounds included; unknown parameter types get the
  control-character check; `${x}` is classed Expanding; the import door and the schema migration
  read the lexer (`IsPlaceholderOnlyInSingleQuotedSpans`) and `IsPlaceholderInsideSingleQuotedSpan`
  is gone; the double-wrap theory accepts a choice inside quotes. Add and Duplicate go through
  `CreateAndSelectAsync` and `ReloadAsync(selectActionId)` re-resolves the selection among the
  fresh entries. Post-connect step titles go through `ActionLocalizer`, and
  `InitializePostConnectLinksAsync` no longer sets bound properties after `ConfigureAwait(false)`.
  `TemplateParameterTypes.Offered` gains `number` and `driveletter`.
  `MaxTemplateCommandPatternLength` 4000, `MaxCommandLength` 4096, `MaxParameterLength` 1024,
  the sync schema reading the constant. `GitSyncService` carries the import's kept-local
  conflicts; the library's status line and the sync summary show them. `IGitIdentityReader` /
  `GitConfigIdentityReader` prefill the Git author in Settings from `git config --global` while
  the fields hold the placeholder, as part of the loaded baseline (the panel opens clean).
- **Last touches** (#665). `BatchRepository.UpdateAsync` writes `IsUserCreated`. The picker's
  results list disables horizontal scrolling with one star column, shared-size Auto columns, and
  rows named on their container (`CommandLibraryPickerItem : IAccessibleItemViewModel`). The run
  header is a grid giving the status the star column, the mode line under it and Stop in the
  Auto column. Every `GitOperationResult` message goes through `MessageKeys.GitSyncResult*` (33
  keys in three locales); three results that passed TwinShell keys Heimdall never had are fixed.
  Documented key count 7,384.

### Shared MobaXterm sessions (#646, #648-#652)

- **Telnet, VNC and SFTP sessions are imported** from a shared file (#646), beside SSH and RDP.
  The three layouts were measured on sessions created in the MobaXterm interface, jump host and
  proxy slots included. The shared profile sanitizer accepts the three types and keeps their
  ports; the one-time MobaXterm import in Settings shares the same layout table.
- **Every skipped session is worded** in the import report and in the Settings import summary:
  FTP (`MobaXtermSkippedType.Ftp`, the password travels in clear), WSL (nothing to connect to), any other
  type code, a Telnet or VNC session through an SSH jump host, and a Telnet, VNC or SFTP session
  through a proxy (#646). The SSH layout now reads its proxy slot (fields 18-19), so an SSH session
  through a proxy is skipped with `ProxyNotSupported` too (#649).
- **RD Gateway of an RDP session** (#649, #651). MobaXterm has no proxy for RDP; its other route is
  the RD Gateway, server at field 19 and again in the packed field 30. A session set to Always
  whose gateway sign-in uses a password (same as end server, prompt, or a login) is imported with
  `RdpGateway`; the gateway login is not carried. Smart card, unknown mode or auth, or a field 30
  that names another server is skipped with `RdGatewayNotSupported`; a server that is not a host is
  `InvalidGatewayHost`. Never and Detect store no server, so those sessions connect directly.
  `SharedProfileSanitizer` did not keep `RdpGateway` and would have made such a session direct in
  silence; it is allowlisted, and an invalid gateway host refuses the profile
  (`SharedProfileRefusal.InvalidRdGateway`).
- **Shared SFTP sessions remember their password per user** like SSH sessions (#646). When the
  shared credential plan supplied the password, the SFTP handler no longer retypes it itself, so a
  refused password is forgotten instead of kept.
- **Shared VNC sessions type and remember their password** (#650, #652). noVNC reports `connect`
  only after the security result, and a refused password raises `securityfailure` after
  authentication, so the signal is unambiguous where RDP's is not. The page holds the password and
  sends it on `credentialsrequired`; `VncPasswordFlow` keeps it on `connected:` when Remember was
  ticked and drops it on a refusal that came after the password (a server that blocks the address
  before any password keeps it). `SharedCredentialApplier` fills a remembered VNC password before
  connect (new secret kind `Vnc`, keyed by profile, host and port) and never asks; the overlay
  offers **Enter password** and retries in place. The connection stays open while the password is
  typed: the page keeps the waiting client and answers it with `rfb.sendCredentials`
  (`credentials:`), or reconnects with the typed password when the server left
  (`credentials-late:`), because TigerVNC counts an abandoned VncAuth handshake as a failed sign-in
  and blacklists the address after a few. `SessionPaneControl.HostHandlesFailureOverlay` includes
  `EmbeddedVncView`, so one overlay shows instead of two stacked.
- **Import report**: duplicate hosts compare host and protocol; gateway outliers only count session
  types that can name a jump host in MobaXterm, SSH and RDP (#646).
- **Documented limits** (#648): a shared RDP session asks for its password in the Windows Security
  prompt and Heimdall does not remember it (embedded RDP reports success before the control has
  authenticated, and the only credential-shaped disconnect code also covers "right password, no
  logon right"); network tools route through the user's own gateways only; the VNC sentence that
  named a password prompt Heimdall does not have was corrected. Guide section 8 and FEATURES list
  every skip, in English and French.

### Copy output, secrets masked (#647)

- **`Heimdall.Core/Redaction`**: an offline redactor with a declared rule catalogue (private key
  blocks, Authorization Bearer/Basic/Token/Digest values, URL credentials, key-value secrets such
  as `DB_PASSWORD=` or `"password":`, command-line passwords such as `--password`, `sshpass -p` and
  `PGPASSWORD=`, AWS, GitHub and Slack tokens, JWTs, echoed password prompts). Each mask is a
  literal `[masked:<rule-id>]`, counted per rule; an option replaces host names and IPv4 addresses
  with stable pseudonyms. A rule that hits its regex timeout refuses the whole result.
- **Terminal bridge**: the page answers a numbered request with the normal buffer (not the
  alternate screen), rejoins wrapped rows so a long token is not split, caps at the last 4 MiB and
  encodes in chunks. The host caps the reply, decodes it off the UI thread, discards stale replies,
  fails fast when the terminal cannot answer and never logs the text. A truncated first line is
  dropped so a secret whose key was cut away cannot slip through.
- **Command**: Ctrl+Shift+M, the session tab menu and a Ctrl+K palette entry, through one resolver
  that picks the pane with a terminal, so the command is absent on RDP, VNC, SFTP and web tabs. A
  preview dialog shows the masked text, the count per rule and the host option; Copy is the only
  way to the clipboard, and focus returns to the terminal. The shortcut is not added to the
  low-level router, so it never reaches an RDP desktop. F1 shortcut list in en/fr/es; user guide,
  feature list and security notes in English and French. Session logs are not masked.

### Quick file server (#644, #645)

- **Links out of the shared folder are refused** (#644). `CrossesLink` walks each path component
  below the shared root and refuses a symbolic link or a junction: HTTP answers 403, TFTP "File not
  found"; a component that cannot be inspected is refused rather than followed; the directory
  listing leaves links out. Other reparse points (OneDrive placeholders, deduplicated files) are
  still served. TROUBLESHOOTING #33 says HTTP without elevation is localhost-only and gives the
  `netsh http add urlacl` command.
- **HTTP requests are served concurrently** (#645). Each context runs on its own task, bounded by
  `MaxConcurrentHttpRequests = 8`; while the slots are taken HTTP.sys queues the rest, so nothing is
  rejected. On exit the loop waits for in-flight handlers, still capped by `ShutdownTimeoutMs`.

### Firewall tester (#655)

- A `Progress<FwProbeProgress>` report posted after `TestAsync` had written its final counters
  overwrote them (1 of 2 shown after a finished run; the same race failed
  `TestAsync_ProgressUpdates_UpdateCounters` during the first v2026.102001 release build, which
  aborted before any tag). Each run is numbered, a report of a finished or superseded run is
  dropped, and reports and final state are written under one lock.

### Tests (#653)

- The product-launch E2E tests (masked copy, shared sessions day one) treat a UI Automation timeout
  inside a poll as "not yet" (`UiaTimeout.MissOnTimeout`, `FalseOnTimeout`), search narrower scopes
  (session tree, dialog children, the main window's popups) and keep the original failure message
  when listing diagnostics times out.

## 2026-10-19: a settings panel you can find your way around (v2026.101901)

### Section rail (#640)

- **Every Settings tab with more than one section lists them in a rail on the left**, the open one on
  the right (`SettingsRailTabControlStyle`, `SettingsRailTabItemStyle`). General is split into
  Appearance, Behavior, Updates, Settings file & import, Shared sources and Welcome tour; Security
  into Overview, Master password & PIN, Credential provider, Connection checks, Web certificates and
  File sharing. SSH & SFTP, RDP and Advanced move from the segmented strip to the same rail; Terminal
  keeps one page.
- The rail is one Tab stop and the arrow keys move inside it, like a tab strip (pinned by
  `TheSectionRailIsASingleTabStop`).
- Search, validation jumps and posture links already opened every enclosing tab, so they reach the
  new sections unchanged. `SettingsLabelCatalog` names the new sections in the import preview.

### Section polish (#641)

- **Error badge per section**, with the count in the accessible name. Each box asks
  `SettingsViewModel.FieldHasError`, the rule the tab badges use (text unparsed, or number out of
  range), so a tab's sections add up to its badge.
- **Switch-bound blocks dim as a whole** (`SettingsDependentPanelStyle`, 15 blocks, every one
  guarded); only the inputs dimmed before, and the labels stayed bright.
- Right-docked button stacks no longer stretch to the height of the heading beside them (host keys,
  RDP and web certificates); the three trust list filters show their hint as a placeholder.
- The command library Git sync moves to its own section, "Command library sync".
- Trust lists grow to 440 px and the external tools list to 240 px before scrolling (260 and 120).

### Section layout (#642)

- **One width for every section.** A section sized itself to its content: its scroll viewer could
  scroll sideways and so measured at infinite width, and the rail item's `HorizontalContentAlignment`
  left-aligned the open section. The content column is now one star column capped at the section
  width (pinned by `EveryRailSectionTakesTheSameWidth`).
- The open section sits on the window background, so its cards stand out.
- The third-party tool folders show their label above the field.

### Docs

- The guides that named a place in Settings (properties panel, MobaXterm variables, shared session
  sources, security overview, web console certificates) give its section, in English and French.

## 2026-10-18: external password vaults that work as expected, and a refreshed look (v2026.101801)

### External credential provider (#635-#638)

- **Pipes in UTF-8, OEM as the fallback.** Heimdall has no console, so redirected pipes took the
  ANSI code page: accented passwords came back mangled and an accented unlock secret did not open a
  KeePassXC database (measured with keepassxc-cli 2.7 from a console-less process). stdin, stdout and
  stderr are UTF-8 without BOM; output that is not valid UTF-8 is read in the system OEM code page
  (KPScript, .bat wrappers).
- **The value as stored.** Only the line breaks around the output are removed, spaces stay. In first
  line mode a KPScript status line is no password.
- **Distinct failures.** The command's own timeout raises `CredentialProviderTimeoutException`, a
  tool that cannot start `CredentialProviderLaunchException`; neither is a cancellation any more,
  which had ended a connect silently, stopped a bulk connect and a restore, and escaped "Connect all"
  as an unhandled exception. A quiet failure (restore, failed tab's Reconnect) goes to the status
  line, after the connection's own message.
- **Arguments.** Known vault tools (keepassxc-cli, KPScript, bw, op, pass, gopass) receive every
  character of a placeholder value but `"` and line breaks; trailing backslashes before a closing
  quote are doubled (cmd targets included); placeholders are expanded in one pass; the process tree
  is killed on timeout.
- **SSH.** Key profiles get the vault password as optional (SSH.NET sends both); the SSH username is
  optional in the server dialog when the vault supplies it.
- **Bulk connect** asks the vault one server at a time (a parallel version, briefly merged in #636,
  was reverted in #637: concurrent KDF unlocks ran past the timeout).
- **Settings.** Test button looks up a typed entry, for both providers, coloured result with value
  shape; preset selector shows the saved command's preset and confirms before replacing a custom
  command; KPScript and pass presets turn first line only on, KPScript gets `-FailIfNoEntry`,
  1Password uses `op item get`; KPScript hint only for KPScript; "Custom" localized. Vault entry name
  moves to an External vault card on the server dialog's General tab.

### Shared MobaXterm sessions (#632-#634)

- Vault lookup by host for shared profiles; shared sources flagged in settings import.
- Sources load off the UI thread, dropped watches are re-armed, a refused agent key leads to the
  password question.
- Report thresholds and reload debounce apply without a restart; refusal reasons in the report;
  approvals of a removed source pruned; source read bounded at 16 MB.

### Look and feel (#609, #614, #615, #620-#622, #628)

- One icon font token (Segoe Fluent Icons, MDL2 fallback); surface depth, hover tint and a title bar
  that follows the theme; refreshed tab strip, tree, status bar and launchpad; light syntax palette
  and readable Dracula comments; views follow a runtime language or theme change; one luminance rule
  decides dark or light; unused TwinShell ThemeService removed.

### Accessibility (#610-#613, #626, #627, #629)

- Live regions raised (or no longer declared); Ctrl+Alt+Home leaves SSH, VNC and web sessions;
  24 px targets; named splitters; sidebar tools read their names; destructive confirmations keep
  the work on Enter; findings of a UI Automation event pass.

### Also (#616-#619, #623-#625, #630, #631)

- SFTP local list: hidden files toggle and Explorer drops. Tunnels tab row menu and close button.
  Citrix split from its header. Tool tabs no longer marked as failed. WinRM check box labels wrap.
- Tests: WPF types initialised on one thread before any test (BAML lock-order deadlock), and three
  timing races fixed (SFTP parked job, port scan totals, filter box modifiers).

## 2026-10-17: shared MobaXterm session files, with passwords each person keeps (v2026.101701)

### Shared MobaXterm sessions

- **Read-only shared session sources** (#600). Settings > General > Shared session sources lists
  `.mxtsessions` files (environment variables allowed). Each enabled source is a root of its own
  in the tree; its profiles and gateways go through an allowlist sanitizer and live in a reserved
  `shared-` id namespace that every configuration write refuses. Edit, rename, duplicate, move,
  delete, favorite and drag-drop are refused with a status message; post-connect commands are
  approved per user against a fingerprint, never exported, cleared by Reset defaults. Source files
  are watched (atomic saves included) and reloaded with a debounce and bounded retries; a failed or
  emptied file keeps the previous sessions; an ACL-protected offline copy, re-parsed and
  re-sanitized, stands in when the file is missing. Every read builds an import report (skipped
  sessions, unresolved variables, name and host mismatches, gateway outliers, duplicate hosts),
  shown on the tree root and in Settings, with copy and sanitized CSV export. Guide:
  `docs/MOBAXTERM-SHARED-SESSIONS.md`, in English and French.
- **Per-user remembered passwords** (#600). `SharedSessionSecretStore` keeps DPAPI-sealed secrets
  in `shared-session-secrets.json` under the data root, apart from the settings: never exported or
  imported, untouched by Reset defaults. Keys: a bastion by host, port and resolved login; a
  session by shared profile id, host, port and login, since the profile id alone follows a session
  moved to another host. `SharedCredentialApplier` runs after the Windows Hello gate and the
  external credential provider, asks only when the SSH agent offers no key, and settles after the
  connection: a session password is kept only when SSH.NET signed in, a rejected one is forgotten
  at the hop that rejected it, an unreadable one is forgotten and asked again. Restore and Connect
  all use remembered passwords and never ask. The password dialog gained an unticked remember
  choice; each Settings source row has Forget saved passwords; a removed source loses its secrets.
- **A password refused before the Plink fallback is forgotten** (#601). The SSH.NET credential
  rejection that triggers the Plink retry is carried to the connect outcome, so the remembered
  session password is dropped even though the Plink terminal reports success.
- **The companion SFTP pane of a shared session uses the connection's credentials** (#602)
  instead of a fresh profile lookup that never carried them.

### MobaXterm import

- The session type is read from the field after the icon, not from the icon number; jump hosts
  become SSH gateways; `[NAME]` variables resolve from `MobaXtermUserVariables`; the login command
  becomes a post-connect step; key paths are never imported (#600). **Behavior change:** only SSH
  and RDP sessions are imported; FTP, SFTP, VNC and Telnet sessions are listed as unsupported.

### Sessions

- **SSH and SFTP panes that disconnect end their own state entry** (#604). `EmbeddedSshView` and
  `EmbeddedSftpView` only wrote the pane status, so the tree's aggregate stayed Connected until the
  tab closed. The auto-opened SFTP pane now counts for the row.
- **A pane reconnect brings the tree row back** (#606). `ConnectionStateMachine` keeps one revision
  counter for the whole machine, so a reconnect under the pane's existing key is no longer dropped
  as a late change of the ended connection.
- **One Disconnected overlay on an SFTP pane** (#605): `SessionPaneControl` exempts the SFTP view
  from the generic overlay, as it does the RDP and SSH views.

### VNC

- **View only reaches noVNC** (#596): `vnc.html` sets `rfb.viewOnly` from the `connect:` message;
  it read only the URL, the password and the text before.
- **Display controls in the session header** (#597, carrying #595 by @Anghios, issue #594). The
  view no longer throws `NullReferenceException` on construction: `SelectionChanged` raised inside
  `InitializeComponent` reached a WebView2 not created yet.
- **Quality presets set the JPEG level** (#598) as well as the zlib compression level.

### Onboarding

- **The tour's first three steps spotlight their target again** (#603). They target controls inside
  the Sessions sidebar content, collapsed on a fresh profile that opens the sidebar on Tools; the
  step now switches the sidebar to Sessions before measuring.

### Reliability

- **Config files are replaced with a POSIX rename** (#592), so a reader holding the destination
  with delete sharing no longer fails a save with `UnauthorizedAccessException`.
- Test fixes: the git sync fixture names the lockfile holder (#587); the FTP disconnect bound test
  runs off the thread pool (#593).
- System.Security.Cryptography.ProtectedData 10.0.12 -> 10.0.13 (#599).

## 2026-10-15: a separate data directory for test runs, and clearer build failures (v2026.101501)

### Testing and tooling

- **`--data-dir <path>`** (#588) sets the data root first thing at startup.
  `ApplicationDataPathResolver.UseDataRoot` takes an absolute path once; everything that resolves
  through it follows (settings, profiles, logs, history, update staging, web console profile), and
  so does the single-instance lock, keyed on the data root. The diagram drafts and recent list and
  the TwinShell database now resolve through it too. Without the option, `Resolve()` returns the
  same path as before.
- **The build's test step keeps its output and says why it failed** (#586). It ran under
  `$ErrorActionPreference = 'Stop'` with `2>&1`, so Windows PowerShell turned xUnit's first
  `[FAIL]` line into a terminating error before the failure was printed, and `--verbosity quiet`
  dropped the assertion messages. `Invoke-NativeLogged` runs it under 'Continue' and writes
  `Dist\logs\tests-<version>.log`; the console logger at minimal writes each failure; the screen
  shows each failing test with its message. Guarded in CI by `scripts/Test-NativeCommandLogging.ps1`,
  which also proves the naive form throws.
- **`scripts/Invoke-Mutant.ps1`** (#589): one exact replacement, build, test filter, byte-for-byte
  restore, rebuild whatever happened, retest. Refuses a mutant that does not land, does not build
  or runs no test. CONTRIBUTING points to it.
- **`scripts/Update-DocumentedKeyCount.ps1`** (#590) writes the catalogue's key count into the six
  documents `TheDocumentedKeyCountMatchesTheCatalogue` checks; the test's failure message names it.

## 2026-10-14: session tabs that show their state, and a properties panel you can act from (v2026.101402)

### Session tabs

- **A tab marks a session that needs a look** (#579): a pulsing dot while it connects, reconnects
  or disconnects, a ring once it dropped, a warning glyph when it failed, nothing when connected.
  The shapes differ, so colour is never the only cue. The tab's accessible name says the state
  after the title, and a free-text failure is named by the generic error.
- **The tooltip is composed when it opens** (#579): full title, endpoint and protocol, user,
  folder, and the state, a free-text failure reason as written. The profile is read from the whole
  inventory, not the tree's filtered view.
- **"Close all tabs" in the tab menu** (#579). The command existed and no gesture reached it; its
  confirmation counted the connected tabs and called them the total.
- **The session tab's "Disconnect" item reads "Close tab"** (#579): it has always closed the tab.
- **A dragged tab scrolls the strip** inside a 32 px zone at each end (#579).
- **A refused drop detaches the tab only outside the window or over the session content** (#579);
  over the tree or the toolbar it stays in the strip.
- **The close button names the tab it closes**, with the ordinal that tells two tabs of one
  profile apart (#579).
- **Ctrl+PgDn / Ctrl+PgUp, Ctrl+Shift+PgDn / Ctrl+Shift+PgUp, Ctrl+1..8 and Ctrl+9** (#582): next
  and previous tab, move the tab, go to a tab, the last tab. The page keys are taken from a WebView2
  terminal through the low-level hook and left to a focused RDP view; the digits stay with a
  focused terminal.
- **Ctrl+Shift+R reopens the last close, and a bulk close is one entry** (#582). "Close others"
  over twenty-five tabs used to leave ten single entries. A group reopens through the bulk connect
  path, which applies the session limit and the sign-in gate.
- **"Close others" and "Close to the right" skip a collapsed folder** (#584).
- **A folder chip that cannot fold its group says why** (#584): with no tab left to select outside
  it, the toggle leaves it open, and the chip named no reason.
- **Tab template sizes are tokens**, the drop zone lost its English fallback, the busy mark names
  itself, and the French and Spanish menu wording was corrected (#584).

### Properties panel

- **Connect and Edit in the panel** (#581); the detail pane that holds them hides while a tab is
  open.
- **Project and Origin rows** (#581).
- **Each value is named by its field then its value, and its tooltip opens with the value**
  (#581), through `LocalizedFormatConverter`, which shares its formatting with
  `AccessibleRowNameConverter`; the row-name guard's slot count covers both.
- **The panel is refitted when the sidebar resizes, and its height is saved after the layout
  catches up with the splitter and after a keyboard resize** (#581).
- **Ctrl+Shift+B shows a panel that cannot be seen** (Tools tab, hidden sidebar) instead of
  toggling it (#583).
- **A selected tool is shown as a tool**, the panel is a named region with a heading, the menu
  item is named by its visible label, its shortcut text is localized, the protocol badge shows the
  display name, the splitter is 6 px, and a height from the settings is laid out at once (#583).

### Embedded views

- **Every WebView2 environment starts with `--disable-features=HideCursorWhileTyping`** (#578,
  issue #577, by @Anghios). Runtimes 152 to 154 could leave the window without a pointer after a
  view closed while the pointer was hidden. A guard reads the compiled helper and fails when an
  environment is created without the composed arguments.

### Tests

- **The FTP disconnect lock test is decided by the lock, not by a race between two clocks**
  (#580). A starved thread pool let the 250 ms bound win over a 100 ms timer; `FtpBrowser` takes
  the bound from an internal constructor, as `SftpBrowser` does.

## 2026-10-14: web consoles and a properties panel (v2026.101401)

### Web consoles

- **Web is a connection type** (#562, issue #558). A web console (iLO, iDRAC, switch, NAS admin
  page) is a profile of the tree and opens in a tab rendered by WebView2. The address is built
  from the profile's host and port, HTTPS or HTTP and an optional path, so the tree, the search,
  the reachability check and the external tools read the same host as for every other type. Every
  web tab shares one browser profile kept in the data directory. Navigation is limited to web
  addresses, in the page and its frames; a popup opens in the same tab. An HTTP error, or a link
  that fails after the console has loaded, leaves the session up.
- **Certificates the system does not trust** are shown with their fingerprint and trusted once or
  for good, per host and port, as for FTPS (#562). A changed certificate is asked again with a
  warning and Enter does not accept it. `Settings > Security` lists the pins with search and
  forgets one; every open tab then asks again (#563).
- **The browser's sign-in prompt** (Basic, NTLM) is answered from the profile, for its own scheme,
  host and port only, once per tab (#562). With the credential provider on, a profile that names a
  user and stores no password gets it from the provider (#567).
- **Through an SSH gateway** (#565): the gateway's tunnel opens a SOCKS proxy and the tab goes
  through it with the console's real name. Every console behind one gateway shares one tunnel,
  released with the last tab; each gateway has a browser profile of its own. Opening externally
  through a gateway is refused.
- **Open with an external program**, per profile, for a console no current engine accepts (#562).
  `{Url}`, `{Host}` and `{Port}` are replaced; command interpreters are refused; an imported
  profile that names a program asks for confirmation before running it. A tab header button and
  the load-failure panel open the current page externally, and load errors read in words (#566).
- **A console opens at the zoom it was left at**, kept per profile in the settings, clamped to the
  engine's range; back at 100% the entry is removed (#571).
- **The reachability dot asks for the console's root page** instead of opening its port (#572).
  Below 500 is up, 5xx is down with the code in the tooltip, a handshake the system refuses is up
  with its own reason, and one the peer cuts short is down. The probe sends no credentials,
  cookies or body, follows no redirect, bypasses the proxy and does not check the certificate.
- **mRemoteNG HTTP and HTTPS connections import as web profiles** (#562).

### Properties panel

- **The selected session's properties dock under the tree** (#561, issue #557), opt-in from the
  filter menu, `Settings > General > Session tree` or Ctrl+Shift+B (#568). It follows the
  selection even while a session tab covers the detail pane; drag the bar above it to resize it.
- **A value copies with a click**, or with Tab and Enter (#564).
- **SSH key, latency and last opened** are shown (#569). The last opened time is read once from
  the connection history and kept current when a session opens.
- **A folder under the tree cursor, or a multi-selection, is summarized** (#570): session count,
  connected count and one line per protocol. The panel follows whatever the user touched last.

### SSH gateways

- **One rule decides whether a profile goes through an SSH gateway** (#573, #574): a protocol whose
  handler tunnels, direct connection off, and a gateway on the profile or inherited from its
  folder. The tunnel service, the preflight, the handlers, the embedded RDP view, the
  reachability check, the "via" badge, the gateway overview, the gateway facet and the `$gateway`
  variable of external tools all use it.
- **A split pane and its reconnect inherit the folder defaults** (#573), gateway and SSH user, key
  and port included, as a tab always did.

### Tests

- **Refused-connection tests hold their port** instead of releasing it (#575), which removed a
  race measured under heavy load.

## 2026-10-13: session tabs arranged by folder (v2026.101301)

### Session tabs: arranged by the folder of their profile

- **Tabs can be arranged by folder** (#549, #550). Right-click a tab, "Arrange tabs by folder": the
  tabs of each folder sit side by side behind a chip with the folder's name and colour, and every
  tab of the folder carries a coloured bottom line. Off by default, because turning it on reorders
  the strip; the choice is saved. The arrangement is derived from the tree on every change and
  never stored, so a reconnect, a duplicate, a profile moved to another folder, a folder renamed or
  recoloured, and a workspace restored at startup all land in the right place. Pinned tabs stay at
  the front, outside folders; tool tabs, quick connections and profiles outside any folder are
  never arranged.
- **A folder folds into its chip.** A click on the chip, or "Collapse this folder's tabs" in the
  tab menu, hides the folder's tabs behind the chip. Collapsing the folder that holds the open tab
  selects the nearest tab outside it, and selecting a tab of a collapsed folder, from the keyboard,
  the tree or a new connection, unfolds it.
- **"Collapse the other folders"** (#559, from discussion #500), in the menu of a tab inside a
  folder, folds every other folder at once and keeps this one open: one gesture to switch from one
  set of machines to another. Tabs outside any folder stay visible.
- **"Close this folder's tabs"** in the closing section of the menu of a tab inside a folder (#555).
- **A tab dragged onto a tab of another folder is refused** while tabs are arranged by folder, and
  the refused target is not highlighted (#555).

### Session tabs: a strip that stays usable when it overflows

- **The selected tab scrolls into view** (#551). With more tabs than the window shows, the tab you
  opened or selected could sit past the right edge, selected but invisible.
- **"All open tabs"** (#551): while the tabs overflow, a button at the right end of the strip lists
  every tab, those scrolled out and those folded in a collapsed folder included, with the open one
  in bold and the folder beside each title. The mouse wheel scrolls the strip sideways, and its
  scroll bar is gone.
- **Ctrl+Tab skips a collapsed folder** instead of unfolding it (#551).
- **Dropping a tab on the empty part of the strip moves it to the end** (#551). It used to merge it
  into the displayed session as a split; the content area keeps that gesture.

### Session tabs: menu and keyboard

- **The tab menu goes from the most frequent action to the most destructive** (#552): Reconnect
  first, then display, tab, profile, terminal and split actions, and Disconnect or Close tab last.
  It used to open on Disconnect, under the pointer. No separator is doubled any more.
- **Profile entries stay in the tab menu under a tree filter** (#552). Edit, Copy hostname, Copy
  username and Reveal in tree looked the profile up in the tree's filtered view, so a search or a
  filter that hid it removed them.
- **Apps and Shift+F10 open the menu of the selected tab** (#554), placed under the tab.
  **Shift+F10 was dead everywhere**: WPF reports F10 as a system key, and the window never matched
  it. It now opens the session tree's menu too.
- **Ctrl+F4 closes the active tab, from a terminal too** (#554); a connected session still asks
  first. Ctrl+W stays with the shell in a terminal, and a focused RDP view keeps Ctrl+F4 for the
  remote desktop.
- **Middle-click closes a tab** (#555), with the same confirmation.
- **"Reopen closed tab"** (#555) in the tab menu, once a profile tab was closed: the last ten tabs
  closed by hand are remembered, and profiles deleted since are skipped.
- **Labels** (#555): sentence case in the English menu, the F11 shortcut in the shortcut column
  rather than in the label, French accents restored.
- **The close button of an inactive tab is easier to see** (#555): measured in the default dark
  theme, its contrast goes from 2.37:1 to 4.24:1 (WCAG asks 3:1).

### Sessions: a threshold that warns and counts connections

- **The session limit no longer refuses a session** (#553). Past the threshold, a banner says how
  many embedded sessions are open and can be hidden; it comes back only after the count has gone
  under the threshold and past it again. Most refusals happened after the connection was made, so
  a working connection was thrown away. The setting now reads "Warn above this many open
  sessions".
- **It counts connections, not panes** (#553). The SFTP pane that opens beside an SSH session (on
  by default) and the file pane of a local shell used to count as sessions, so the default of 10
  stopped an SSH user at 5 tabs. A standalone SFTP tab and a split between two hosts still count.

### Tree filters no longer hide profiles from lookups

- **Reveal in tree, the command palette and Duplicate session look in the whole inventory**
  (#555, #556). They read the tree's filtered view, so with a Favorites, Connected, gateway,
  protocol or project filter on, Reveal in tree and Duplicate did nothing, and the palette could
  not find or suggest a profile the filter hid. Reveal now resets the tree filters only when they
  hide the profile. The split palette's partner suggestion and the host shown in a snippet's detail
  use the whole inventory too.

## 2026-10-06: split panes act on their own session, and settings survive a damaged file (v2026.100601)

### Settings: a last good copy, and an import that shows what it runs

- **A damaged settings.json or servers.json no longer stops Heimdall.** Every configuration
  write now first keeps the document it replaces as `<name>.bak`, with the same restricted
  permissions, and only when that document is readable, so a damaged file never overwrites the
  good copy. A file that is empty, zeroed or truncated is loaded from that copy at startup, and a
  "Configuration restored" message names the file and warns that changes saved after the copy
  may be missing. The new file is also flushed to disk before it replaces the old one, so a power
  cut can no longer leave an empty file. Before, the trusted host keys, the vault material and the
  signing key were lost with the file.
- **A settings import leads with what decides what runs on this computer.** Under a "Check these
  first" heading, the confirmation lists in full the credential provider (switch, type, commands,
  database and key file), the Plink, PuTTY, Psftp, X11, editor, Sysinternals, NirSoft and NanaRun
  paths, every external tool by name and executable, flagged when it runs as administrator, and
  the Git sync address. Before, the preview showed the first 20 changes in the order the file's
  author chose, cut at 60 characters, so a credential command placed 21st read as "and 1 more".
  "and N more" now counts only the other changes.
- **An export takes any `user:token@` out of the Git sync address.** The access token field was
  already held back, but a token typed into the address travelled in clear.
- **A null or unknown value no longer stops startup.** A `null` list, list item or dictionary
  value anywhere in settings.json is dropped on load and before each write, and an unknown name or
  number for the SSH agent preference, the broadcast scope, the credential provider type or the
  vault migration state falls back to its default with a warning in the log, as in a file written
  by a newer build. A hand-edited SFTP upload delay is brought back within its range.
- **The legacy migration no longer damages what it finds.** It kept a signing key that already
  protected secrets instead of replacing it, so imported passwords verify and nothing saved after
  it becomes unreadable after a restart. Empty legacy values never clear an existing PIN, and
  gateways and projects are added to the existing ones instead of replacing them. A host key
  trusted only in the old format is carried over instead of being asked for again.

### Citrix: closing a session no longer closes the other applications

- **Terminate and closing the tab leave a shared Citrix session running.** With session sharing,
  a published application opens inside the Citrix process that already hosts the user's other
  applications, and closing the tab killed that process, with every other application and its
  unsaved work. Heimdall now records which processes were already there before the launch; for
  those it only asks the session's own window to close, as its close button would. A process
  started by the launch is ended as before, and a refused kill no longer interrupts the rest of
  the clean-up.
- **The session is logged as Connected when the session window appears.** It was logged when the
  Workspace sign-in window was embedded, so an abandoned sign-in left a session that never
  existed in the event log, and a real one was timed from the sign-in form.
- **A failed embed gives the window back its frame.** When embedding failed, the external
  fallback offered Bring to front for a window with no caption that could not be moved; its
  original style is now put back first. The panel that held the sign-in window is released after
  the swap instead of being kept until Heimdall closes.

### Sessions: Close and Reconnect act on the pane that asked

- **Each pane of a split tab is closed and reconnected on its own.** RDP, SSH and SFTP panes sent
  Close and Reconnect to the tab they were created for, and SSH, Telnet, Local, WinRM and Serial
  panes were never tied to a pane at all. After swapping panes, a dropped SSH session silently
  closed the whole tab and reconnected the other server; after Unsplit or Detach secondary, Close
  on the moved pane closed the original tab without asking, and Reconnect reconnected the wrong
  server; a moved RDP pane stayed on "Disconnecting". Every pane now knows its place, including
  in floating windows, and only that pane is closed or reconnected; a pane that is alone in its
  tab handles the whole tab, as before. Unsplit and Detach secondary move the pane itself, so it
  keeps its broadcast target, its SFTP follow setting and its failure details.
- **VNC and Citrix panes do the same.** In a split, a failing VNC pane wrote its error onto the
  other session's pane and the tab header, its Reconnect closed the tab and reconnected the
  primary server, and VNC or Citrix Close closed the other session too, without asking. The VNC
  status, the VNC Reconnect and the VNC and Citrix Close now act on their own pane only.
- **The tab header follows the pane it shows.** Closing a primary pane inside a nested split left
  the tab on the closed server's title, icon and status; the header is now refreshed after every
  change to the split.
- **A failed pane reconnect can be retried** for every protocol, as it already could for WinRM,
  and every failure records a diagnostic. Edit profile on a failed secondary pane opens that
  pane's profile, not the primary's.
- **Closing the selected tab selects its neighbour,** the next tab, or the previous one when it
  was last. Closing tab 3 of 10 used to jump to tab 10.
- **Split panes count against the session limit.** Only opening a tab checked it, so splitting
  every tab once hosted twice the configured maximum. A split at the limit is now refused with the
  same message on the status bar, and panes in floating windows are counted too.
- **A split tab stays in the strip when it is dragged out.** A floating window shows one pane, so
  the others stayed connected but out of reach until Heimdall closed. The status bar now says "A
  split tab cannot be moved to its own window. Unsplit it first."
- **Floating windows follow their session.** A close guard asks once instead of twice; a session
  closed elsewhere, by a reconnect or its own Close button, closes its window instead of leaving
  an empty frame; splitting a floating session brings it back to the main window first, so the
  new pane is visible.
- **The divider of a split remembers where it was dragged.** The ratio was recorded only when the
  split was made, so a dragged layout always came back at 50/50. It is now kept per pair of
  servers, and reused, mirrored when needed, by a new split or a merge of the same pair.
- **A disconnected SFTP pane with unsaved edits asks before it closes.** Its Close button inside a
  split did nothing.
- **Closed tabs stay closed.** An SSH session that finished its handshake after its tab had been
  closed or cancelled is now closed instead of opening a tab nobody waits for, and reconnects held
  back by a locked vault are dropped on unlock if their tab is gone. A session whose display
  failed to attach closes its tab instead of leaving it on Connecting.
- **One report instead of one dialog per failure.** An automatic reconnect stays silent until its
  last attempt, which marks the tab as failed; a snapshot restore marks the failed tabs and keeps
  its one summary. A connection you asked for still shows its dialog. Connect all carries on when
  one attempt is cancelled and counts that server as skipped, "cancelled".
- **A profile's post-connect steps run.** Their progress and their confirmation were updated from
  a background thread, which failed, so the steps silently never ran.

### Tunnels: shared once, closed when their connection goes, and failures named

- **Sessions that share a gateway and a target, started together, share one tunnel.** A double
  click, a group launch or a reconnect used to open one tunnel each, with two connections to the
  bastion, two local ports and two sign-in or host-key prompts. The second session now waits for
  the first and reuses its tunnel, or opens its own if the first failed. Embedded and external
  sessions to the same target share it too.
- **Closing a tunnel that sessions still use asks first.** Close and Close all in the Tunnels pane
  say how many open sessions run through it and that closing disconnects them.
- **A tunnel whose gateway connection has gone is closed.** A bastion reboot or a network cut left
  the tunnel registered and shown as healthy, holding its port, and the next connection dialled a
  duplicate. Tunnels are now checked every 15 seconds and as soon as a hop reports an error; a
  chained tunnel counts as alive only while every hop is connected. The status bar says "Tunnel on
  port N closed: its connection to the gateway was lost."
- **A tab that gives up a shared tunnel no longer breaks the other tab.** A failed connect on a
  reused tunnel gave its reference back twice, which could close the tunnel under the tab still
  using it, and a late release could take a reference from a newer tunnel on the same port. Each
  reference is now given back once, and only to the tunnel it came from.
- **A Plink tunnel that exits at once says why, in seconds.** A refused sign-in, an unreachable
  gateway or a changed host key used to wait out the whole port check, about 28 seconds, and was
  reported as Plink not opening the port. The message now gives Plink's own last line, "Plink
  exited (code N) before opening the tunnel: ...", and the failure is named from what Plink wrote.
- **Plink no longer outlives Heimdall.** On Windows, tunnel Plink processes end with Heimdall,
  however it ends, instead of leaving an authenticated forward with no owner.
- **Cancelling a tunnel is a cancellation,** not a failed connection, in the log and on screen.
- **The Tunnels pane is up to date and names the right route.** It was updated from background
  threads, so tab badges could stay stale and a closed tunnel could come back in the list. The
  route shown is the one dialled, even when two gateways share a host, and an error while closing
  a tunnel reaches the status bar.
- **Fewer leaks and better hops.** A loopback address is given back when a Plink start fails or a
  chain is empty. Every hop of a chain keeps its own sign-in timeout, keep-alive and host key, and
  a wrong passphrase on any hop is named as one. WinRM over SSL through a gateway is refused before
  the tunnel is dialled, not after its sign-in prompts.
- **The New tunnel dialog checks what is typed.** A port that is not a number blocks Confirm
  instead of keeping the last good one, and the remote host must be a host name or an address
  without a port. Validation errors are read by screen readers.

### SSH gateways: no more loops, removable secrets, and safer imports

- **The parent picker only offers parents that work, and offers none.** It used to leave out only
  the gateway being edited, so a loop or a chain too deep to resolve could be saved and was only
  found when a session failed. Descendants, broken routes and parents that would make the chain
  too long are now left out, the current parent is always kept, and "None (direct connection)" is
  the first entry, so a loop already saved can be broken. When two windows edit gateways at once
  and a save would still make a loop, that parent change is refused with a "Gateway parent not
  changed" message and the rest of the edit is saved.
- **A stored gateway password or passphrase can be removed.** An empty box means "keep what is
  stored", so a gateway switched to a key or an agent kept sending its old password. The dialog
  now has a Clear button for each, as the server dialog does. Enter no longer saves the previous
  Port or Key path, an unreadable port blocks Save, and the window has a title.
- **A password saved on another machine or Windows account is named as such.** Heimdall treated
  it as no password and talked about the SSH agent; it now says which gateway on the route holds a
  password or passphrase that cannot be read, and to enter it again.
- **An imported gateway can no longer replace a host key you trusted.** A shared profile could
  declare its own fingerprint for a host this machine already trusts, and it replaced the trusted
  key at startup. Imported fingerprints are dropped, and a stored key is never overwritten.
- **Saving Settings no longer undoes a gateway edit made from the server dialog.** Only the
  gateways the panel itself changed replace the saved ones, and the panel picks up the others as
  they were saved.
- **Editing an old gateway or session keeps its key usable.** For a profile saved before the
  passphrase field existed, the password is used as the key passphrase. Any edit, even a rename,
  turned that off and the encrypted key no longer loaded; it is now kept unless you type a
  passphrase.
- **Edit gateway from the session dialog** reports a gateway deleted in the meantime instead of
  dropping the edit, shows errors in a translated message, and lists the new name after a rename.
- **Three broken configurations no longer break everything.** A `null` gateway list stopped
  startup. A gateway without an id was saved again on every save until every route failed. A
  self-parented gateway in an imported profile left its servers pointing at nothing; the import
  now breaks the loop and reports the lost link.
- **Gateway timeouts and DNS failures are named.** A connect or banner timeout, a proxy error, a
  missing or wrong key passphrase, a reset and an unknown host all read "Unknown" through a
  gateway. They now get their own message, and timeouts and DNS failures reconnect automatically
  like the other network failures.
- **Smaller fixes.** The gateway overview's Clear button is now "Set direct", which is what it
  does. An SSH user name starting with "-" is refused, since Plink would read it as an option.
  Gateway fields written by a newer build are kept through an edit.

### Session logs: opt-in retention, and a terminal that never waits on the disk

- **Session transcripts can be deleted after a number of days.** Settings > Advanced >
  Diagnostics has a new "Delete transcripts older than" setting under the transcript folder. 0,
  the default, keeps everything; otherwise it takes 7 to 3,650 days. Expired transcripts and
  their continuations are deleted at startup and after each save, and only once the newest part
  has expired. A file counts as a transcript only when it starts with Heimdall's own header, so
  other tools' logs in the same folder, the event log and the file-operations log are never
  touched, and a transcript still being written is skipped.
- **A log folder that stops answering no longer freezes the terminal.** The terminal waited for
  every write, so a dropped network share made it stutter or freeze, and unwritten output piled up
  without limit. Output is now buffered up to a cap, a marker in the transcript says how many
  characters were not recorded, and the file is reopened once it can be written again.
- **Logs stay within their size cap after a restart.** The event log started again at its first
  file on every launch, rolled over to the same continuation and kept growing it past the cap.
- **Smaller fixes.** A log file whose permissions could not be restricted is removed and created
  again, not written with inherited permissions. Transcript file names no longer contain the user
  name, and a user name with an `@` is removed whole from the logs. A VNC password is never written
  to the log. The event and file-operation logs are written without a byte order mark, which
  line-by-line JSON readers refused.

### VNC: a server that wants other credentials says so

- **A VNC server that asks for credentials Heimdall does not have ends the attempt with a reason.**
  The pane hung on Connecting or stacked attempts. It now says either "This VNC server asks for a
  username and a password. Heimdall does not store a VNC username, so it cannot sign in to this
  server." or that the profile has no password, and offers Reconnect.
- **The VNC page's errors are in the interface language**, and a clean disconnect, yours or the
  server's, now marks the session Disconnected; before, only the pane text changed.
- **An open VNC session keeps the machine awake,** as the sleep prevention setting promises for
  embedded sessions.

### SSH and RDP: terminals survive a helper crash, and keep-alives stop with the session

- **A GPU driver reset no longer blanks every terminal.** Every crash of a WebView2 helper process
  was treated as fatal, so a display change replaced every open terminal with "renderer crashed"
  while the SSH connections stayed up. WebView2 restarts those helpers itself, so only a browser
  or page process that exits or stops responding does that now. When the page is really gone,
  the transcript and the macros keep receiving output.
- **A dead SSH session stops keeping the machine awake.** A tab left open on a disconnected
  session kept sleep prevention and its keep-alives going until it was closed.
- **RDP anti-idle survives an automatic reconnect.** A tick during the reconnect stopped it for the
  rest of the session, and the server's idle policy then locked or disconnected it.

### SFTP: the status stays on its pane

- **An SFTP pane next to a terminal writes its own status.** Disconnecting it turned the SSH header
  to "Disconnected" while the terminal still worked, and browsing after the SSH session dropped
  turned it back to "Connected".
- **A disconnect reason stays on screen.** The health check kept running after a disconnect and
  replaced its reason, a host-key mismatch included, with "Connection lost".

### Health dots: no red dot for a server behind a gateway, and every reason named

- **Servers behind an RD Gateway or an inherited SSH gateway are not probed.** They were dialled
  directly, read Down from outside the network, and sent a DNS query and a connection attempt to
  an internal name at each interval. An RD Gateway now shows "Behind RD Gateway - not probed".
- **Every failure in the tooltip is in words.** DNS, unreachable and refused failures are named,
  anything else reads "Connection failed", and a port above 65535 reads as no probe port. Raw
  codes such as "(tryagain)" no longer reach the tooltip.
- **Saving settings no longer delays the next probe.** Every save restarted the monitor, so someone
  who saved often never saw a dot refresh. Only turning it on or off or changing its interval does
  now. Turning the monitor off clears the dots instead of leaving the last ones, Probing included.

### Settings: saved values now apply, and Reset keeps what it should

- **Settings that were saved but never used now apply.** Logging turned off stays off after a
  restart. A new RDP server starts in the default RDP mode instead of always Embedded. Sleep
  prevention turned back on with sessions open keeps the machine awake again, and its interval
  applies without a restart. The update check interval also covers a Heimdall left open. A hint
  says a new session log folder is used after a restart.
- **Reset defaults keeps the external tools, the credential provider unlock secret, the skipped
  update, the declined migration and the sidebar choice,** and Save after a reset with TFTP off
  stops the running share. After Reset or Import, toggling an unrelated box no longer hides the
  pending changes, and an edited gateway keeps the panel unsaved.
- **An import with a `null` value or a fractional version is refused** before it asks to confirm,
  instead of failing after.
- **The path and command fields enable Save as you type,** for Plink, PuTTY, X11, the credential
  provider, the session log folder and the external editor.
- **Go to gateway settings opens the Gateways sub-tab,** and saving no longer re-reads the server
  inventory to place the Tunnels panel.

### Command library: Sync on startup runs, and says when it fails

- **"Sync on startup" syncs.** It was saved and never read. It now runs one sync after the vault
  is unlocked, and a failure shows on the status bar: "Command library: the sync at startup
  failed. Sync from the library to see why." "Auto-push after changes" is renamed "Push local
  changes when syncing", which is what it does.

### Telnet: window size negotiation follows the standard

- **A 255-column window no longer garbles the session.** The size is now escaped, a server that
  refuses window sizes stops receiving them, repeated requests are answered once, and an
  unterminated negotiation can no longer grow without limit.

## 2026-10-03: Edit profile works on a quick connection (v2026.100302)

### Quick connect: Edit profile opens the session dialog

- **Edit profile on a Ctrl+K session opens the session dialog on what was typed.** Such a
  session has no saved profile, and the button sent its identifier to the inventory edit,
  which reported "Session not found in the inventory." It now opens the dialog the tab
  menu's Save as profile opens, filled from the session's own snapshot. The tab is found
  among the open sessions rather than by the identifier's prefix, which a saved profile may
  share.

## 2026-10-03: the SSH end-of-session message shows again (v2026.100301)

### SSH: the veils are no longer drawn under the terminal

- **The end-of-session message is visible.** The terminal is a WebView2, a native window
  that covers every WPF element drawn over it, and the end-of-session message (Reconnect,
  Edit profile, View output, Close), the reconnect countdown and the connecting veil were
  all drawn under it: measured on v2026.100201, a clean exit and a server-side kill both
  showed the bare terminal. The terminal surface is now hidden while any of them is up,
  and kept at its size so the terminal sends the server no resize; View output brings it
  back.

### Quick connect: Reconnect from the session works

- **Reconnect in the session and in its header reconnects a Ctrl+K session.** Such a
  session is not in the inventory. The tab menu reconnected it from its own snapshot, but
  the button went through the inventory, found nothing, closed the tab and reported
  "Session not found in the inventory." Both now use the snapshot.

## 2026-10-03: folders download over SFTP, and the session tree answers to typing (v2026.100201)

### SFTP and FTP: folder download, a transfer queue and progress for the whole batch

- **A folder can be downloaded with everything it contains.** Download (toolbar, right-click menu,
  Ctrl+Shift+D) now takes folders. Links are never followed, and links, pipes and devices are
  left out and counted, as are names that cannot be saved safely in the destination folder. Entries can also be
  dragged from the remote list into the local browser to download them.
- **Transfers queue instead of being refused.** A batch started while another runs waits in a
  transfer queue below the list, with its own cancel action. A batch that failed or was cancelled
  stays listed with its reason and can be run again; the retry plans again from the original
  request, and the conflict dialog then lets you skip what already arrived. A batch handed in at
  the moment the queue empties is run, not reported as waiting behind another operation.
- **The bar measures the whole batch.** It used to run from zero to a hundred percent once per
  file. It now adds up the bytes of the whole batch, shows a smoothed rate and the time left, and
  never steps back, even for a file that sends more than its listed size. While a download is
  being planned, the bar runs indeterminate and says so.
- **The conflict dialog compares the two copies.** Each collision shows the size and date of the
  incoming and the existing file and which one is newer, a bulk action replaces only what is
  newer, and a line explains that Cancel stops the whole batch.
- **Moving by drag.** Entries dragged onto a folder row of the same server are moved there; a
  name already in use gets a new name, and nothing is replaced.
- **Clearer errors and states.** A failed batch says how many files had arrived, and a lost
  connection is named as such; a navigation error names the path and the cause; an empty list says
  why it is empty; a disconnected session shows an overlay; a deletion shows its progress and can
  be cancelled; a binary file opened by double click offers a download instead of the editor.
- **Lists that keep their place.** The list keeps its selection and scroll position across a
  refresh, the path bar is a breadcrumb, bookmarks are kept per server, and columns sort. Keyboard
  shortcuts act only while the focus is in the list, in the local browser as in the remote one,
  where Backspace goes to the parent folder.

### Sessions tree: type-ahead and a folder that stays marked

- **Typing the first letters of a name moves to the next row that starts with them.** The same
  letter typed again steps through those rows, and a one-second pause starts a new search. A space
  typed after a pause reaches the tree instead of starting a search.
- **The folder under the keyboard cursor stays marked** when the focus moves to a menu or the
  filter box, with the hover fill rather than the selection accent.
- **Easier to see and to aim.** The focus ring is 2 px wide, folder names use the same size as
  their sessions, the status dot has a larger hover target, the drop hint sits above the tree
  instead of covering the zone that takes an item out of its folder, and drag scrolling speeds up
  toward the edge.
- **The status dot fills when a session connects** and empties when it ends. Its fill follows a
  value that was never announced when the session state changed, so the dot kept its previous
  shape, under a tooltip already giving the new state, until the list was scrolled or filtered.

### Settings: the Git token is written when its field is left

- **The Git sync access token is no longer written on each keystroke.** It is written when its
  field is left: by clicking elsewhere, pressing Ctrl+S, switching to another tab, or closing
  Heimdall. Writes are serialised, so a slow earlier write cannot land after a later one.
- **Cards and lists.** Credential Guard and the Windows Hello requirement have their own card,
  behaviour settings are out of Appearance, and SFTP and X11 have titled cards. The Git sync
  fields are disabled while sync is off. A field in error shows a glyph. The gateway and tool
  lists answer Enter, Delete and double click, and removing an external tool asks first. The
  settings search also finds section headers and keeps the match highlighted longer.

### SSH: terminal search, the connecting overlay and clearer endings

- **Search in the terminal works again.** It steps through the matches with a counter, and plain
  URLs open with Ctrl+click.
- **The connecting overlay stays until the session is attached and offers Cancel.** A clean exit
  and a real failure each have their own message, and the overlay can be dismissed to read the
  output. The header shows the gateway route and the full title of a truncated session.
- **Smaller fixes.** A rejected host key is named, the agent indicator is a button, long
  authentication prompts scroll, and the tunnel status and the authentication timeout read more
  clearly.

### RDP: a reconnect button and disconnect messages with a next step

- **A Reconnect button in the header** for endings that leave no overlay. Six disconnect messages
  that ended there now say what to do next, and the technical detail moves to the tooltip.
- **Smaller fixes.** The status line is trimmed with the full text in its tooltip, Escape on the
  overlay no longer ends anything, Ctrl+Alt+Home reaches any visible header control, the
  redirection icons have tooltips, the shortcut help names keys in the interface language, and the
  stabilization countdown explains itself.

### WinRM: authentication failures say what to do

- **An authentication failure is explained by its cause:** a refused password, access denied, a
  TrustedHosts refusal or a Kerberos principal problem, each with the step that fixes it. A
  refused password is never reported as a TrustedHosts problem, although its message lists
  TrustedHosts among the possible remedies.
- **The session editor warns before connecting** when a gateway downgrades HTTPS, when the
  certificate check is skipped, when an off-domain host over HTTP needs TrustedHosts, and when no
  password is stored. The skipped-certificate warning takes its warning colour as soon as the box
  is ticked, and loses it when the box is cleared.

### Broadcast: the count of targeted panes follows every change

- **In Selected panes mode, "Selected panes (N)" and the broadcast button's tooltip follow the
  selection.** Selecting a pane or a tab, closing a tab by any of the five paths that remove one,
  and closing a pane inside a split now update both. The tooltip used to keep the count from
  before, and the chip kept it after a tab or a pane closed.

### Interface language: more text follows a switch without a restart

- **Text worded once and never re-read now follows a language switch:** the status lines in
  Settings (PIN, master password, auto-lock, credential provider, skipped update), the broadcast
  scope and its tooltip, the undo bar under the session tree, the suffix of an RDP tab opened in a
  forced mode, and the window title.
- **The Command Library follows a switch.** It was the one tool tab with no language path: its
  result counter, Send and Copy tooltips, broadcast button, filters, help text and command badges
  stayed in the opening language. The filters keep their selection when they are reworded.

### Tests: the suites no longer touch the developer's own profile

- **The UI test host no longer runs Heimdall's startup.** WPF queues the startup event from the
  application's constructor, so the host that builds the application for the UI tests ran the
  whole product startup in the test process, against the developer's own data directory: the
  scheduled task engine, the health monitor and every writer of the profile. One run executed an
  overdue scheduled task and opened an RDP session to a host on the network. The host now
  switches the startup and exit sequences off, provides its own main window and a container
  holding only the UI dispatcher, and a test fails if the product container is ever built in it.
- **The cartography tests no longer write into the user's scan history.** Every scan saves a
  snapshot and then trims the history to its 20 most recent files, and the history directory
  defaulted to the user's own. Each run of these tests added two snapshots there and deleted the
  two oldest. The directory is now a required parameter, and the tests use a temporary one.
- **The test that launches the real executable is opt-in.** `ShellLaunchTests` starts
  `Heimdall.exe`, which cannot be pointed at another data directory, so every local run wrote to
  the developer's log and started the scheduled task engine for a few seconds. It is now skipped
  unless `HEIMDALL_UITESTS_LAUNCH_PRODUCT` is `1`. The CI desktop lane sets it, and a guard fails
  any test file that launches the product with a plain fact.
- **The update relauncher tests no longer delete a stand-in that is still starting.** One case
  returned before its relaunched stand-in had started, and the sandbox was deleted under it, which
  left a .NET Runtime error in the event log on every run. The case now waits for the relaunch,
  and the sandbox deletes the stand-in executables first and retries while one is still in use.
- **The update relauncher tests no longer fail when test runs overlap.** The stand-in for the
  relaunched application was a console executable, so Windows had to create a console for it
  before its first line; under many concurrent console creations that failed with 0xc0000142 and
  the stand-in died without recording its marker. It is now a GUI executable, like the
  application and the installer it stands for, and a test checks its subsystem.

## 2026-10-01: updates no longer stay closed over an apostrophe (v2026.100104)

### Updates: the installer host runs on Windows PowerShell's own modules

- **An update started from a PowerShell 7 session no longer runs on PowerShell 7's modules.**
  Heimdall started from a PowerShell 7 session handed PowerShell 7's module directories to the
  Windows PowerShell that installs an update, which then ran on PowerShell 7's core modules, a
  combination neither PowerShell supports. The installer's signature and SHA-256 checks still ran,
  because the Security module is loaded from Windows PowerShell's own directory by path. It now
  gets the inherited module path without PowerShell 7's entries, every other entry kept, as the
  WinRM tab already does. The Service Status Dashboard tool lists services with the same module path.

### Services: Start, Stop and Restart run on Windows PowerShell's own modules

- **A service action started from a PowerShell 7 session no longer loads PowerShell 7's modules.**
  Start, Stop and Restart in the Service Status Dashboard run an elevated Windows PowerShell,
  which cannot be given an environment, so it inherited PowerShell 7's module directories and
  loaded PowerShell 7's Management module for the service cmdlet. Its script now sets the same
  module path as the listing before anything else runs.
- **Paths and names with a typographic apostrophe no longer break or alter the update and
  service scripts.** PowerShell ends a quoted string on a typographic single quote as well as on
  an apostrophe, and Heimdall escaped only the apostrophe. A Windows profile named like O'Brien
  but typed with a typographic apostrophe made the update relauncher fail to start, which left
  Heimdall closed after an update. The same applied to the service actions, the WinRM launch,
  the PowerShell cd command sent from a file path, and Windows commands generated from the
  command library. All of them now escape every kind of single quote.

## 2026-10-01: settings show what you changed, and a security overview (v2026.100103)

### Settings: see what you changed, and put one setting back

- **A changed setting says so.** A setting whose value differs from its factory default shows a
  "Modified" badge after its field, which a screen reader reads with the default value, and a
  Reset button that puts that one default back as a pending edit: nothing is written until Save,
  and Undo changes takes it back. Language, theme and accent can be put back this way too, which
  Reset defaults does not do. The credential provider unlock secret, the external tools list and
  the settings saved immediately carry no badge.
- **Find modified settings**, beside the search box, counts the settings that differ from their
  default and walks through them with Enter.
- **Changing a setting back clears the pending state.** Ticking a box and unticking it again left
  Save enabled and the unsaved dot on the Settings tab, over a panel identical to the saved one.
  The panel now compares what it holds with what is saved.

### Settings: a security overview

- **The Security tab opens on a summary of the choices that affect security.** NLA and strict
  server authentication, TFTP sharing, session transcripts, the PowerShell execution policy, the
  master password, auto-lock, disconnect on lock, Credential Guard, Windows Hello, update checks
  and the known_hosts import each get a line with their state. A documented insecure choice is
  flagged with a warning icon, says why, and has a Go to setting link to it. The card follows
  unsaved edits as you make them and marks them unsaved; the line counting what needs attention
  is announced to screen readers when it changes.

### Settings opens from the keyboard

- **Ctrl+, opens the Settings tab.** No shortcut reached Settings; Ctrl+, now opens it from
  anywhere in the window, the same way a click on its tab does, and the F1 help lists it.

### A settings import says what it changes in the words of the Settings screen

- **The import preview names each setting by its label.** Before loading a settings file,
  Heimdall listed the settings that would change by their internal names ("TerminalFontSize",
  "SftpBrowserEnabled"), in English whatever the language, with no value. Each line now gives
  where the setting lives and its current and new value: "Terminal > Terminal Appearance > Font
  size: 14 -> 18", "On -> Off" for a checkbox. With one change it says "1 setting will change"
  rather than "1 settings".

### The session tree counts zero the French way

- **"0 / 0 session" in French.** The filter result under the sessions search, the hint shown while
  dragging sessions and the status after moving them into a folder chose singular or plural by
  "is it one?", so French read "0 sessions" where zero takes the singular. They now follow each
  language's rule, as the status bar does.

### Every count says its number in the right form

- **No more "(s)" anywhere in the interface.** The last 81 texts that wrote a count as "1
  certificate(s)", "2 correspondance(s)" or "1 servidor(es)" now take the singular or the plural
  their number calls for, in each language: French also uses the singular for 0. This covers the
  SecNumCloud audit summaries and evidence, the tool tabs (WiFi, routes, interfaces, open ports,
  DNS batch, TCP ping, regex, notes, certificates, CVE lookup, default credentials, the command
  library import), the import summaries and dialogs (profiles, RDP files, OpenSSH, PuTTY,
  known_hosts, migration), the SFTP partial results and the session restore warning.
- **A sentence with several counts words each one on its own.** "1 imported, 0 replaced, 2
  skipped" agrees each participle with its own number in French and Spanish, where one shared
  "(s)" used to cover them all. Partial results such as "1 item out of 3 could not be deleted" are
  counted by the items they report.
- **The WiFi tab no longer shows a template before the first scan.** Its empty panel read
  "{0} network(s) at {1}"; it now invites you to scan.
- **A bulk password edit that skipped every profile says only that.** When no selected WinRM
  profile had a username, the status read "Password updated on 0 server(s)" before naming what
  was skipped.

### Changelog

- **Four old "Unreleased" blocks now name their release.** Entries from late March and April 2026
  that kept an "[Unreleased]" heading after they shipped are titled with the release that first
  carried them (v2026.032903, v2026.040102, v2026.040204, v2026.042001).

## 2026-10-01: imports keep unsaved Settings, and WinRM from PowerShell 7 (v2026.100102)

### Settings: an import keeps the changes you have not saved yet

- **Importing sessions no longer throws away unsaved settings.** An import started from
  Settings (a .json or .rdp profile file, a MobaXterm, RDCMan or mRemoteNG file, or the Citrix
  cache) reloaded the whole panel from disk: a value typed a moment before came back to its saved
  value, a language or theme being previewed reverted, and the panel no longer counted as
  changed, without a word. An import now reloads the session list only. SSH gateways that a .json
  import brings in still appear in the gateway list at once. Sessions added by the network
  scanner are listed the same way, without touching the Settings panel.

### The delete shortcut is named the same way everywhere

- **The detail pane and the F1 help say Del, like the menus.** The tooltip of the detail pane's
  Delete button, the hint line under its buttons and the F1 help still said Ctrl+Del (Ctrl+Suppr,
  Ctrl+Supr) after the context menus had been corrected to plain Del (Suppr, Supr). All of them
  now show the same label as the menus, in every language. Ctrl+Del keeps working.

### Counts read "1 session", not "1 session(s)"

- **The status bar words its counts by their number.** It read "1 sessions | 1 tunnels"; it now
  reads "1 session | 1 tunnel", and "0 session" in French, where zero takes the singular.
- **Session, import and transfer messages do the same.** Bulk edits and their results, delete
  confirmations, imports and exports, the SSH gateway overview, PIN and vault lockouts, SFTP
  copy, cut, selection and skipped uploads, and the local file browser no longer write "(s)":
  "Duplicated 1 item", "Moved 2 items", "Try again in 1 minute". Messages that count several
  things at once, and the network tools and the security audit, keep their current wording for
  now.

### WinRM: Windows PowerShell no longer stops on an "untrusted publisher" question

- **A WinRM tab signs in when Heimdall was started from PowerShell 7.** Heimdall started from a
  PowerShell 7 session handed PowerShell 7's module directories to the Windows PowerShell that a
  WinRM tab runs. It then loaded PowerShell 7's modules, and under an AllSigned execution policy
  stopped on "Do you want to run software from this untrusted publisher?" before signing in. It
  now gets the inherited module path without PowerShell 7's entries, every other entry kept, the
  way PowerShell 7 itself starts Windows PowerShell.

## 2026-10-01: new files upload again, and a WinRM tab that stays remote (v2026.100101)

### Session tree: a search that finds what you type, and a selection it gives back

- **The search matches every word you type, wherever it is.** "web prod" used to find nothing
  for web01 filed in the Prod folder, because the whole query had to appear as one piece of
  text. Each word now has to occur somewhere in the session's name, address, folder, username,
  protocol, environment, tags or project, in any order. Accents are ignored on both sides, so a
  folder named with accents is found without typing them.
- **The filter box answers Escape, Down and Enter.** Escape clears the search (in an empty box
  the key is left to the rest of the window), Down moves to the first session in the list, and
  Enter opens the session when exactly one matches. With two matches or more, Enter does nothing
  rather than guess.
- **A selection hidden by a search or a closed folder comes back.** A search that hid the
  selected session cleared the selection for good: clearing the search brought the row back
  unselected with the detail pane blank, and closing Heimdall then forgot which session had been
  selected. The selection, several sessions included, is now restored once its rows are visible
  again, unless you select something else in the meantime, and a hidden selection is never saved
  as "nothing selected". Ctrl+A over many sessions is announced once instead of once per row.
- **Right-clicking one of several selected sessions keeps the selection.** It could shrink the
  selection to that one row and open the single-session menu. A Shift or Ctrl+Shift click on the
  row that already had focus no longer makes the next plain click behave as if a key were held.
- **Favorites from the tree.** The context menu, for one session or a selection, offers "Add to
  favorites" or "Remove from favorites", and a favorite row shows a small star; a screen reader
  says "favorite" after its name. A favorite could only be set from the session dialog, one
  session at a time.
- **Move menus follow the folder tree.** "Move to folder", the selection's Move button and a
  folder's "Move to" listed every folder as one flat list of full paths. They now nest like the
  tree: a folder with sub-folders opens a submenu whose first entry, "Into" followed by its name,
  moves into that folder itself.
- **Context menus report failures and explain greyed entries.** Creating or deleting a folder
  that fails, on a locked settings file for example, now says so on the status line instead of
  failing without a word. "Open in split" and "Copy username" say why they are unavailable. The
  Delete entry shows the key that works, Del (Suppr in French), where one menu said Ctrl+Del.
  Pressing Delete on a folder says where folder deletion lives instead of doing nothing.
- **The undo bar names what it undoes, and does not linger.** It read "Organization updated."
  whatever the change. It now says "Sessions moved.", "Folder renamed." and so on, withdraws
  after 30 seconds, and is withdrawn when you delete a folder, since it would otherwise offer to
  undo the change made before the deletion.
- **Rows no longer jump under the pointer.** The selection count, the selection actions and the
  undo bar now appear below the tree instead of above it, where each one pushed every row down
  between two clicks. The "(No Folder)" drop target shows only while you drag, at the bottom, and
  says what it is for: "Drop here to take it out of its folder". When nothing matches, one action
  is offered, Clear search, and only when there is a search to clear.
- **Status reads by shape as well as colour.** An open, opening or failed session shows a filled
  dot, and the result of the background reachability check a ring of the same colour. The dots
  also keep their state when the tree reloads after a move, an undo or a new folder, instead of
  all turning grey until the next check.
- **Long names end in an ellipsis** instead of running off the side of the pane, and the row
  tooltip now opens with the full name. The tree no longer scrolls sideways, and a row takes
  clicks and drops across the whole width of the tree.
- **Counts read properly.** "1 / 1 sessions" and "Moved 1 sessions" are gone: each count has a
  singular and a plural wording. Under a filter, a folder's count reads visible/total, such as
  2/40, instead of the visible number alone, and the selection's Connect button says how many
  sessions it will open.
- **Screen readers hear the product's words.** The tree is named "Sessions". A session's state
  and protocol are read as the rest of the product names them ("Connecting...", "Tool") instead
  of internal names such as LaunchingSsh or TOOL:PING. The no-results message and the drag hint
  are announced. Keyboard focus is a thin outline on the row rather than a frame around a whole
  open folder, a selected row and a drop target have their own tints, distinct from hover, and
  the expand arrow takes a click in a larger area.
- **The empty detail pane gives one hint**, "Ctrl+K connects to a host or opens a tool.", where
  it mentioned Ctrl+K twice, and the status bar's session count sits on the same line as its
  neighbours.

### Settings: Save is the rule, and the panel says when it is not

- **Save is offered only when there is something to save.** It was always enabled, so a panel
  with pending edits looked like one without. Ctrl+S follows the button. After a save, "Settings
  saved" appears beside the buttons, and is announced, until the next edit. The buttons read
  "Save settings", "Undo changes" and "Reset defaults".
- **Each section says when its settings take effect.** A line under a card's title reads
  "Applies immediately, kept on Save" (Appearance), "Applies to sessions opened after Save"
  (Terminal), "Applies to connections opened after Save" (the SSH and RDP defaults, Connection
  security included) or "Saved immediately, not by Save" (PIN, master password, trusted host
  keys and trusted RDP certificates, which Undo changes cannot take back). The Git sync card says
  that its access token is saved as soon as it is entered.
- **Turning TFTP on waits for Save, and asks first.** Ticking "Enable TFTP sharing" wrote the
  setting and restarted a running share on the spot, and Undo changes could not take it back: the
  share went on serving files without a password. It is now saved like the rest: pressing Save
  asks for a confirmation before turning it on, declining writes nothing, and a running share
  restarts with the saved choice. Turning session transcripts on asks in the same way, and the
  check box now warns that transcripts keep what you type, passwords echoed to the terminal
  included.
- **Reset defaults keeps your language, theme and security enrolment.** It switched the language
  and the theme on the spot, and showed the master password, the PIN and Windows Hello as off
  while they stayed on. They are now kept, with your sessions and SSH gateways, and the
  confirmation names the security settings the reset does change. Nothing is written until you
  save. Reset RDP defaults no longer resets the RDP connection watchdog, which lives on Advanced.
- **Export and import your preferences.** A "Settings file" card on General exports the settings
  the panel edits and imports them on another computer. The file never holds a secret: no master
  password, PIN, access token, credential provider unlock secret or gateway. Paths inside your
  user profile stay out unless you ask for them. An import lists what would change and asks, then
  loads the values as pending edits: nothing is written until Save, and Undo changes puts
  everything back.
- **The settings search finds, shows and counts what it matches.** Case and accents are ignored,
  hints shown only as a tooltip are searched, a match hidden by another setting is no longer
  counted, a jump opens the tab and the collapsed section that hold the match, and the hint reads
  "Result 2 of 5" with Enter and Shift+Enter to move. Ctrl+F on the Settings tab goes to the
  settings search.
- **A refused Save says which field, and how many.** "This setting must be a whole number" now
  names the setting, a value out of range turns its box red as well, the box's tooltip gives the
  reason, the banner counts the errors when there are several, and focus moves to the first
  field in error, opening its tab.
- **Resolution presets are checked instead of silently trimmed.** Typing in the presets box
  removed each line it could not read yet, "1920x" included, and accepted 99999x1. Lines are now
  checked when you leave the box: each must be WIDTHxHEIGHT within 200 to 7680 by 200 to 4320,
  and a bad line is quoted in the error and blocks Save.
- **Apply to all saved sessions keeps your other edits.** Applying the RDP or SSH mode to every
  saved session reloaded the panel from disk and threw away the other pending edits, the chosen
  default mode included. They now stay pending. The confirmation counts the sessions that will
  change, and the SSH mode is written to SSH sessions only.
- **Test connection for Git sync tests what you typed**, not the saved URL and branch, and says
  why a test failed: network, token refused, no such repository or branch, or timeout.
- **Tool paths say when nothing is there.** The Plink, PuTTY, external editor, Sysinternals,
  NirSoft and NanaRun fields show "No file at this path." or "No folder at this path." as you
  type, instead of failing at use. The terminal font is picked from the fonts installed on this
  computer, and any name can still be typed.
- **Four settings that only settings.json could change are on screen:** the SSH keep-alive
  interval (SSH & SFTP > Session), importing the OpenSSH known_hosts file at startup (SSH & SFTP >
  Host keys), how long Windows Hello may unlock before the master password is asked again, and the
  credential provider command timeout (both on Security). Three settings that had no effect,
  EnableEventLog, EnableSessionPersistence and EmbeddedIdleTimeoutMs, are retired; a
  settings.json that still carries them loads and keeps them.
- **A Save in Settings no longer erases a project written elsewhere.** The panel wrote back the
  project list it had read when it opened, so a project added meanwhile, by moving sessions from
  the tree for example, was lost at the next unrelated Save. Settings no longer writes projects.
- **Actions that take effect at once no longer count as unsaved changes.** Turning the master
  password on, or testing the credential provider, made Heimdall ask about unsaved settings that
  Save could not act on.
- **The unlock secret box shows what is saved.** It was empty after startup while a secret was
  saved, and kept showing an abandoned one after Undo changes or Reset defaults.
- **Things sit where you look for them.** Appearance is the first card on General and the welcome
  tour the last. NLA and strict server authentication move to a Connection security card on RDP >
  Certificates. Auto-lock and disconnect on lock stay visible while the master password is off,
  greyed out with a line saying why. The two logging options say what they write: the
  application diagnostics log, and session transcripts.
- **Units and zero.** Each unit is shown once and translated, where "(ms)" labels sat above a box
  followed by "ms", and the watchdog, resolution stabilization, anti-idle and auto-lock labels end
  with "(0 = off)".
- **Keyboard and screen readers.** Tab reaches a field before its Browse or Clear button, a Tab
  pressed elsewhere on the Settings tab no longer jumps to the Plink row, and French and Spanish
  labels are no longer cut off. Every input has a name, the tab error badges and the unsaved
  changes dot are spoken, and status lines are announced.

### SSH: a second factor no longer receives your password

- **Cancelling the verification-code dialog now says the connection was cancelled.** Pressing
  Cancel was reported as "SSH authentication timed out after 20 seconds", with advice about
  Pageant that had nothing to do with it. It now reads as a cancellation, and no second attempt
  through Plink is started behind it.
- **The stored password is never sent to a question that asks for a one-time code.** A prompt
  that names one (one-time, OTP, verification code, token, passcode, and their French, German
  and Spanish forms) is asked of you in the SSH terminal, and left unanswered where nobody can be
  asked: the file browser, gateways and the route test. It used to receive the password when it
  was the server's only question, or whenever its wording contained the word "password", as
  pam_oath's "One-time password (OATH)" does. Each such answer spent one of the code's attempts.
- **Once the server has accepted the password as a first factor, it is not sent again.** On a
  server that asks for the password and then a code, the next question that mentioned a password
  was answered with it a second time, and the refusal that followed started a Plink retry that
  sent it once more. A server that refuses the password method outright still receives the
  password at its keyboard-interactive password prompt, as before.
- **The question a server asks is presented as the server's.** The dialog names the server that
  sent the text, quotes it, and says that Heimdall never asks for its master password there.
  Line breaks, invisible characters and text-direction overrides are removed from the text
  first, and it is cut at 256 characters, so a server can no longer lay out a question that reads
  as if Heimdall had written it.

### SSH: an unresponsive host fails in 15 seconds again

- **An embedded SSH session to a host that does not answer now gives up after 15 seconds, like
  every other connection.** The two minutes meant for typing a verification code also bounded
  reaching the host, so a machine that was switched off took two minutes to report it. The two
  minutes now start only once the server has answered, when a question can reach you.
- **One copy of Heimdall no longer resets another's terminal size.** A Plink session carries its
  initial size in a temporary PuTTY saved session, and every Heimdall that started deleted all
  of them, including the one another running copy (a portable one beside an installed one, for
  example) had just created, which then opened at 80x24. Each temporary session now records the
  process that made it, and only those whose process has gone are removed. The ones left by
  earlier versions record no owner and are still removed.

### SSH gateways: the route test judges each hop as the tunnel does

- **Each step of Test route now gets 15 seconds, the time a real tunnel gives each hop.** It used
  to get the host-key probe timeout (8 seconds by default), which is meant for a banner and a key
  exchange alone, so a hop the tunnel reaches in ten seconds was reported as timed out.
- **A destination the gateway cannot reach is now reported as a failure.** Only one SOCKS failure
  code was recognised: "host unreachable" and the others passed as a success, and so did any
  reply the test could not read. The test now waits for the proxy's own answer and treats
  anything other than success as a failure.
- **The route preview and each step line follow your language**, and two refusals that the
  network tools can show (an empty gateway route, gateway services unavailable) are no longer in
  English only.

### RDP: the external client is handed a password only when it checks the server

- **A second external launch to the same host with another account is refused while the first
  is still starting.** Heimdall stages the password for mstsc under the host's name for a short
  while. A second launch to that host inside that window, with a different account, found the
  first one's entry, kept it, and opened the session as the first account, with only a generic
  notice to show for it. It is now refused with a message asking you to retry in a few seconds.
  Launching the same account twice is unaffected.
- **With Network Level Authentication off, the external client is no longer given the stored
  password.** In External or Force-External mode with NLA off, mstsc does not check the server's
  identity, and Heimdall has no certificate check of its own on that path, so supplying the
  password meant signing in to whatever answered at that name or tunnel endpoint. Heimdall now
  neither stages nor fills in the password there: mstsc asks you for it, and a notice says why.
  With NLA on nothing changes.
- **An approved certificate is written before Heimdall exits.** Approving a server certificate
  and closing Heimdall within the moment the settings write takes could lose the approval: the
  next connection asked again, or warned of a mismatch on a pinned server. Exit now waits up to
  five seconds for approvals still being written.
- **Creating a folder or saving a scheduled task can no longer bring back a certificate you
  revoked.** Both wrote back the whole settings file from a copy read a moment earlier, so a
  revocation that landed in between was undone without a word. They now write only their own
  entry.
- **Closing an embedded RDP tab releases each of its resources on its own.** One release that
  failed used to skip every one after it, among them the request that keeps the computer awake,
  which then stayed active for the rest of the run.
- **The reconnect overlay's buttons are reached by Tab in the order they appear.** Copy
  anonymized report came after Close; it now sits between Copy report and Edit profile, as it
  does on screen.
- **A failure to subscribe to the Remote Desktop control's events is reported in your language**
  on the status line, instead of an English sentence.
- An unused path that let the RDP keyboard hook take configurable shortcuts was removed. No
  setting ever fed it; Ctrl+Alt+Home and F11 behave exactly as before.

### File transfers: a new file uploads again over FTP and restricted SFTP accounts

- **Uploading a new file over FTP or FTPS works again.** Since v2026.090801 every upload of a file
  that did not exist yet was refused with "The upload could not be confirmed without replacing a
  file". FTP now uploads it, checks just before moving it into place that the name is still
  free, and refuses rather than replace a file that appeared in the meantime. A file created in
  the instant between that check and the move can still be overwritten: FTP has no command that
  would prevent it.
- **On SFTP, a new file no longer needs a shell on the server.** Each new file was published by a
  command run over an extra SSH connection, which failed on accounts restricted to SFTP
  (`internal-sftp` in a chroot), on Windows OpenSSH and behind SFTP gateways, and cost one more
  connection per file everywhere else. It is now published by the SFTP protocol's own rename,
  which refuses a name that exists, so a file that appeared since the listing is reported as a
  collision and never replaced. Pasting between two servers keeps the server-side command, whose
  promise never to overwrite is strict.
- **A copy made on the server stays private while it is written.** The temporary copy was created
  readable by every user of that server until the copy finished, whatever the source's
  permissions. It is now readable by your account only, until the source's permissions are
  applied at the end.
- **A failed folder copy never deletes a folder it did not create.** When another client created
  the destination folder at the same moment, the cleanup removed that folder and its content. It
  now removes only a folder the copy made itself.
- **A copy can no longer land inside a folder by accident.** If the destination name had become a
  folder, the file was linked inside it and the copy reported success. It now fails. A server
  whose `ln` lacks the `-T` option (an old BusyBox) refuses the copy instead.
- **Browse as root lists a linked folder, and shows owners by name.** Opening a symbolic link to
  a folder in sudo mode showed it empty; it now lists what the link points at. Owners and groups
  are shown as names again instead of numbers, as they were before the privileged listing was
  rebuilt; an ID with no name still shows as its number.
- **Connecting in sudo mode can be cancelled, and privileged commands no longer wait forever.**
  The privileged connection ignored Cancel once it had started. Every privileged command is now
  bounded: ten minutes, plus time in proportion to the data it carries, so a large upload is not
  cut short.
- **An auto-upload the server refuses is reported once, not retried every two seconds.** Saving
  in the external editor a file the server will not accept (permission denied, a file ownership it
  cannot restore, a target it does not support) retried every two seconds for as long as the file stayed
  open, each time with the same generic failure. It now says once why the upload was refused, and
  tries again at your next save. A remote permission refusal also gets its own message instead of
  "Transfer failed".
- **Opening a link while another folder is loading says the pane is busy**, instead of claiming
  that the link does not point at a folder.
- **The editor refuses to open a file in a working folder it cannot protect.** When the local
  working folder could not be restricted to your account, the file, a root-owned one read through
  sudo included, was staged there anyway, readable by other users of the computer. The file is
  now not opened, and a message says why.

### WinRM: a failed session no longer leaves a PowerShell prompt on your own machine

- **When the sign-in fails, the remote session ends or the connection drops, the session now ends
  too.** PowerShell used to fall back to a prompt on this computer, inside a tab named after the
  remote host, where broadcast, the Command Library and macros then ran their commands locally.
  PowerShell now exits at its first local prompt: the error stays on screen and the tab shows the
  session as ended (exit code 1 when the session was never entered, 0 after you type `exit` in
  it). Under Constrained Language Mode this cannot apply and PowerShell behaves as before.
- **The explanation of a known sign-in error now appears.** The message that explains the NTLM
  loopback and WSMan 12152 errors switched itself off when the error and the prompt arrived
  together, which was the usual case.
- **A sign-in script refused by the execution policy is explained.** An execution policy your
  organization enforces (AllSigned, for example) overrides the one Heimdall asks for and refuses
  the stored-credential sign-in script. Instead of PowerShell's raw error, a message now says so
  and offers two ways out: the current Windows identity for that host, or your administrator.
- **Each launch failure has its own message.** A locked vault asks you to unlock it, an unreadable
  stored password says the credential is unavailable, and a terminal that cannot start says the
  launch failed. The first two could read as a generic launch failure, and the third blamed a
  credential that was fine.
- **No reachability check through a gateway.** Through an SSH gateway the check connected to the
  local end of the tunnel, which accepts every connection, so it proved nothing. It is skipped
  there, and an unreachable target shows as the error of `Enter-PSSession`. Direct connections
  still run it.
- **Imported profiles no longer skip the certificate check.** "Skip certificate validation" came
  through an import whenever the profile used SSL, so a file written by someone else could decide
  that this host's TLS certificate need not be validated. It is now cleared on every imported
  profile; turn it back on in the profile if you need it.
- **Editing the username of several sessions at once no longer switches WinRM profiles to a stored
  credential.** A profile that used the current Windows identity was switched to a stored
  credential it did not have, and its next connection failed with "The WinRM stored credential is
  missing". A bulk password edit still switches, since both halves of the credential are then
  there.
- **The session dialog checks the WinRM username when you save**, with the rule the sign-in script
  applies, instead of the connection failing later. Switching a profile to the current Windows
  identity now drops its stored WinRM password when you save, since the field that shows and
  clears it is hidden in that mode.
- **The encrypted password is kept out of the PowerShell event log.** With script-block logging on,
  a common hardening policy, Windows records the text of every script in the
  Microsoft-Windows-PowerShell/Operational log, and the sign-in script carried the password,
  DPAPI-encrypted, in its text. The encrypted value now travels in a separate file beside the
  script, with the same restricted permissions, read and deleted before anything else runs; the
  script text holds only its path.

### Split view: a failed reconnect no longer closes another pane's tunnel

- **Two panes sharing one gateway tunnel no longer lose it when one of them fails to reconnect.**
  The failed attempt's share of the tunnel was released twice, the second time when that pane
  was closed, which closed the tunnel under the other pane. It is now released once.

## 2026-09-29: an SSH terminal stuck at 80 columns (v2026.092901)

### An SSH session through Plink opens at the size of its pane

- **Long command lines no longer overwrite themselves.** A session that goes through Plink (agent
  forwarding with Pageant running, or the retry after a refused sign-in) opened at 80x24 whatever
  the width of the pane, so the remote shell wrapped at column 80. It now opens at the pane's real
  size, handed to Plink through a temporary PuTTY saved session that is removed once Plink runs.
- **The wait for the terminal's size is bounded** by a new setting, `PlinkInitialSizeWaitMs` (3000 ms
  by default, 500 to 30000, 0 turns it off). When the terminal does not answer in time, the session
  opens at 80x24 as before and the log says why.
- **Resizing the pane during a Plink session is still not passed to the server:** reconnect, or
  type `stty cols <width> rows <height>` in the remote shell.

## 2026-09-20: the Command Library, and a local shell that ran nothing (v2026.092001)

### The Command Library ran nothing on a local shell

- **Sending a command to a Local Shell or a WinRM session now runs it.** The command arrived
  in the terminal and stopped there, typed at the prompt and waiting, because it was sent
  without the key that submits a line. Both the Send button and the broadcast panel were
  affected. A shell reached over SSH was unaffected and still is.
- **The same key is now used everywhere a command is sent.** The file browser's "go to this
  folder" and the Command Library each decided the question for themselves, and both decided
  it wrong for a local shell; fixing one would not have reached the other.

### A local shell that ended by itself, and three things around it

- **The local shell no longer ends the moment it starts.** It could open, log that it had
  started, and immediately report "Process exited with code 0" with an empty terminal. The
  shell was being handed the application's own input and output instead of the terminal's,
  read end-of-file on the first and stopped. It now gets the terminal's, every time. Whether
  you saw this depended on how Heimdall itself had been started, which is why it looked
  random.
- **"Go to this folder" and "Run in shell" in the local file browser now run.** They typed
  the command into the shell and never pressed Enter, so it sat there half entered. They send
  the same key a keyboard does.
- **The default shell is taken from the Windows folder.** It used to be looked up by name,
  and that search begins next to Heimdall's own program, so a file with the right name
  sitting there would have been run instead.
- **A local profile that sets a working folder or asks to run as administrator now asks you
  first.** Importing a profile already asked before running a custom command or arguments;
  these two travelled with it unannounced.

### The editor tells you when a command and its parameters disagree

- **A name written in braces that you never declared as a parameter is now pointed out.**
  Nothing substitutes it, so it reaches the terminal with its braces still on. Until now the
  only way to find out was to run it.
- **A parameter that appears nowhere in the command is pointed out too.** It gives you a box
  to fill that changes nothing.
- **It says so, it does not refuse.** Braces are ordinary punctuation in a shell, and the
  rule about which ones look like a parameter is a reading of what you probably meant. It
  would be wrong occasionally, and a guess has no business blocking your work. So the
  message sits under the editor in warning colours and Save still works.
- Deliberately quiet about the braces people actually write: `awk '{print $1}'`,
  `jq '{a: .b}'`, `${HOME}`, `{a,b}`, `{1..10}`, `a{2,3}` and `find -exec {} \;` are all
  left alone.
- The message follows what you type, and names the platform when the action carries both a
  Windows and a Linux command, since a parameter declared for one says nothing about the
  other.

### Duplicate an action instead of retyping it

- **Any action can now be copied into your own library, including the ones Heimdall ships.**
  Those cannot be edited, so until now the only way to get a variant of one was to type it
  out again from what you could see on screen. The copy opens in the editor ready to change,
  keeps everything the original had, and is yours: saving it adds a new action and leaves
  the original exactly as it was.

### Three keyboard shortcuts

- **Enter copies the command, Ctrl+Enter sends it, Ctrl+D duplicates the selected action.**
  The tool had no shortcuts at all, which is a lot of reaching for the mouse in something
  you open twenty times a day.
- Ctrl+Enter still asks before running anything marked dangerous, exactly as the button
  does.
- They only apply while the Command Library has the focus, and none of them takes a key the
  rest of the application already uses.

### The Command Library history remembers what you ran

- **The history shows the command, not the template it came from.** It used to show
  `tail -f {path}`, braces and all, and its copy button handed that back to you. That was
  on purpose: the database is a plain file, and writing what you had typed would have left
  it sitting there in clear. So the safeguard is what changed, not the record. The command
  and the values you filled in are now encrypted before they are stored, under your master
  password if you have one and under your Windows account if you do not. Either way the
  database file is no longer worth reading to someone who takes a copy of it.
- **A row can be put back in the generator.** One button reselects the action, picks the
  Windows or Linux version you actually used, and fills the boxes as they were. You are
  left looking at the command that will run, one click from sending it again.
- **What it does when the library has moved on.** An action you have since deleted says so
  rather than leaving a button that does nothing. A field that has been renamed away is
  dropped and the rest of the row is still restored. A field the row never mentioned keeps
  its usual default instead of being emptied, because the row records what you set, not
  what you left alone.
- **A row it cannot decrypt says so instead of showing an empty line**, and offers neither
  copy nor replay. The action name and the time are deliberately left unencrypted so that
  such a row still tells you what ran and when.
- **Nothing is recorded while your vault is locked.** The history then has a gap, which is
  the honest outcome: the alternative was to quietly write a lesser row that looks like all
  the others.
- **History is kept for ninety days.** Nothing had ever removed an entry, so the table grew
  for as long as the application had been installed. That mattered little when a row held a
  template; it matters now that a row holds what you typed.
- What this does not do: it does not go back and fill in the rows you already have. They
  keep showing the template they were written with, and they stay readable.

### An import that cannot be read says so

- **A file that has moved, or that another program is holding open, now gets its own
  message.** It used to come back as whatever the operating system said, in English,
  with the full path in it. Exporting a library, leaving the file open, and importing it
  back is the way most people meet this.

### Copy explains itself when it is greyed out

- **The Copy button now carries the same kind of tooltip Send already had**, and it stays
  readable while the button is disabled. A greyed-out button with no explanation is the
  same amount of work as no button at all.
- **The progress bar also shows during a Git sync.** Sync reloads the whole library and
  takes longer than anything else in the tool, and the only sign of it was a short line of
  text beside the title.

### The Add and Edit dialog enforces the limits it states

- **An over-long description or note is now refused instead of being saved.** The limits
  were declared, shown in no error message, and checked by nothing, so 5001 characters of
  notes went into the database exactly like 5000.

### Fixed

- Searching a large library no longer re-scans the result list once per row while sorting.
- The result counter no longer walks the whole filtered list twice every time a filter
  changes.
- Removed four command-library texts that nothing had displayed for some time.

### The Command Library keeps the filters you set

- **Platform and Risk no longer empty themselves.** Adding, editing or deleting an action,
  importing a file, or running a Git sync reloads the library, and the reload was rebuilding
  those two dropdowns from scratch. They came back blank and their filters came back off, so a
  list you had narrowed to Linux quietly went back to showing everything. Category was already
  spared, because it alone put its selection back. All three now do.
- What it will not do: remember a filter between sessions. Opening the tool still starts from
  the platform your connection implies, and from All everywhere else.

### Copying an example says so

- **The copy button on an example row now flashes like every other copy button in the tool.** It
  copied correctly and said nothing, which is indistinguishable from not having worked. It is the
  Copy button below the command that flashes, because that is where the text has been staged and
  it is on screen whenever an example is.

### A command library row tells a screen reader what it is

- **Each action in the list now announces its title, its risk and its platform.** The three were
  painted into the row as text a sighted user reads at a glance, but none of it reached a screen
  reader, which was left reading out an internal type name. The risk word is spoken before the
  user acts on the row rather than after.
- The description is left out of what is spoken: for most actions it restates the title, and
  including it would push the risk word to the end of a long sentence.

### An imported action with an unreadable risk now reads as dangerous

- **The library and the confirmation prompt no longer disagree about the same action.** Sending a
  command asks you to confirm anything at or above Dangerous, including a risk level outside the
  three Heimdall defines, which an import file can carry. The list drew that same action with no
  badge and in the colour it uses for informational commands. It now reads as dangerous on both
  sides, and an import that carries such a value is brought back to Dangerous as it is read.
- What this is not: a check on what a command does. A file you import is still a file you chose
  to trust, and the export warning about secrets in free text is unchanged.

### Search results match the search you are looking at

- **A slow query can no longer overwrite a newer one.** Typing quickly could leave two searches
  running at once, and if the earlier one finished last its results were the ones displayed,
  under the newer term. Retyping that term did not help, because the tool believed it was already
  showing it. A result that has been overtaken is now dropped, and a search that fails is not
  remembered as done.

### One library operation at a time

- **Add, edit, delete, import, export and Git sync now wait for each other.** They shared a single
  busy indicator, so starting a second one while the first was working cleared the indicator early
  and let two imports merge into the same library at once. The buttons are disabled while an
  operation runs.

### Fixed

- The command picker used when linking a post-connect step to a library action could fail while
  loading its list, because it finished that load off the interface thread.

## 2026-09-19: the password generator, finished by hand (v2026.091901)

### Asking for a minimum strength now sets the generator to reach it

- **Minimum strength was a question, and is now an instruction.** It used to work out whether the
  settings reached the minimum, generate at a bigger size behind the scenes, and leave the
  controls saying something else. When even the biggest size could not reach it, nothing moved at
  all and you were left to find the combination one slider at a time, with nothing to say which
  one was in the way. Choosing a minimum now puts the controls where they have to be, in one
  move, and they say what is being generated.
- **It can be taken back.** The settings you had are kept, so clearing the minimum puts them back
  exactly, and lowering it lowers them rather than leaving them where a higher one put them. Move
  a control yourself and what is on screen becomes the new starting point.
- **When nothing can reach it, nothing is changed and the line that already said so now says how
  far these settings do reach.** A hundred and twenty eight bits cannot be guaranteed by syllables
  however they are arranged, and being told the ceiling is 118 is the difference between a refusal
  and an answer. It is said once, in the line that has always carried it, rather than twice in two
  colours.
- What it will not do: turn on a class of characters you turned off, change the word list, or take
  away digits you asked for. Those are what the password is made of rather than how much of it
  there is. A passphrase reaches a minimum by taking more words before it takes any punctuation,
  because words are what a passphrase is for.
- **Minimum strength sits with the presets** at the top of the tool, because it has become the
  same kind of thing: a choice that puts the settings somewhere. It was in the middle of the page
  among the per password controls, where it read as one of them.
- Rerolling is still not a change of settings. The search runs when you ask for a minimum, once,
  and twelve passwords in a row leave every control where it was.

### One row at the top, instead of a band of buttons and a drawer at the foot

- **The presets are one list**, beside the mode, with Save and Delete next to it. They were
  eleven buttons across a band of their own, six of them showing at a time and the other five
  hidden because they belonged to another mode, with the ones you had saved on a second row
  underneath.
- **Deleting a saved preset is a button.** It was a right click, mentioned in the tooltip of the
  preset it would delete. The button is there whether or not you think to try the right button,
  and it is greyed out unless what is selected is one of yours.
- **The advanced options open over the page** from a button at the right of the same row, rather
  than sitting in an expander at the foot of it. Clicking anywhere else closes them.
- The list says **Custom** as soon as you move a control, rather than going on naming the preset
  the settings came from. Asking for another password is not moving a control: a reroll leaves
  the preset where it is.

### The character moves while you drag it

- Dragging a cursor no longer draws a new password. The characters the password is already made
  of are put back in the order you are asking for, so one digit travels through a password whose
  other characters hold still, under the mouse rather than after it. What is on screen when you
  let go is what is kept. A batch is rearranged whole, not just the one in the box.
- A password that something else has put on screen is left alone: the characters set aside are
  only used while the password in the box is the one they were taken from, and otherwise the
  position is written the old way and a new password comes out. A fresh password is a fair
  outcome of a drag, a wrong one is not.
- One arrow key press, or one wheel notch, moves a cursor by one place. It used to move a fixed
  two percent of the bar, which lands between two notches on any password shorter than fifty
  characters, and a cursor between two notches is at a position no character can be placed at.
- The notches stayed as they were while you moved the length slider. There were also only ever
  five of them once the places got close together, spread evenly across the bar, and four of the
  five sat where no character could go.

### A preset you can find, and settings the tool keeps only if you ask

- A saved preset appeared as an unlabelled button under the Save button, showing only the ones
  belonging to the mode you were in and saying that nowhere. Saving one in syllable mode and
  coming back in random mode showed an empty row: the preset was on disk and out of reach. The
  row has a heading now, and a line saying how many are saved in other modes.
- **Remember my settings**, off until you ask for it, under Advanced. The tool reopens where you
  left it: the mode, the length, the counts, the placement, everything a preset holds. It is
  written when you turn the switch on and when you leave the tool, not on every change.
- **What the tool keeps between runs is now sealed**, through the same protector as a session's
  password: the vault's key when the vault is unlocked, this Windows account's own otherwise. A
  preset holds no password, but it does describe the shape of the ones you make, your own set of
  special characters, and whatever word you typed for the leet mode. A file written before this
  is read once and written back sealed, so nothing saved is lost.
- A consequence worth knowing: a sealed file belongs to the Windows account that wrote it. Copied
  to another machine or opened under another account, the presets in it cannot be read, and the
  log says so rather than the tool starting empty without explanation.

### Notches on the placement bar, and a panel that holds still

- The placement bar asked for a percentage and what you are placing is a character. The track
  now shows one notch at every place a character can go, and a dragged cursor settles on one.
  The specials row carries two more notches than the digits row when two digits are asked for,
  because the specials are placed into the password the digits are already in. The notches are
  counted from the password on screen, so a longer one has more of them.
- The panel resized itself while you used it. Two causes, both measured on the width of the
  password box: the vertical scrollbar appeared as soon as the content outgrew the panel and
  took its width off every control (579 pixels, one click, 563), and the readouts column sized
  itself to its own contents, so a longer password in the recent list moved everything on the
  left (554 then 562). The scrollbar's place is now always reserved and the readouts column has
  a width of its own. Four generations in a row, the box measures 566 every time.

### The placement bar is one bar again

- The two rows of the placement bar read the same 0 to 100 scale, but they had stopped starting
  at the same place or being the same length, so a cursor at half way on one sat nowhere near
  half way on the other. The label widening released in v2026.091802 had matched a width
  belonging to a column rather than to the label it aimed at, and the specials row's label took
  half the row. Both rows now size that column together, in any language.
- Dragging a cursor wrote its position on every mouse move, which regenerated the password each
  time - twenty of them when a batch had been asked for - and snapped the cursor onto a grid a
  tenth of a percent wide before measuring the next move from it. The cursor now follows the
  pointer, and no password is drawn by a drag at all. The arrow keys and the wheel still act
  immediately, one press being one move.

## 2026-09-18: the password generator, rebuilt (v2026.091802)

### One hour is not one hours

- The crack time had one spelling per unit and used it for a count of one as well as for many,
  in all three languages: `1 hours`, `1 heures`, `1 horas`. Every unit from seconds to
  centuries now takes the spelling its own count calls for.

### The generator uses the width it has

- The panel put 42 to 46 controls in a single column down the left, and in the syllable and
  leet modes it ran past the bottom of the window while a third of the width sat empty.
- What the tool can tell you about the password it produced - the syllables it was built from,
  how it reads aloud, the others in the batch, the ones before it - moves into a second column
  beside the generator. Both modes now fit without scrolling.
- The second column is not a tab and nothing moved behind one. A setting or a reading that is
  in effect but out of sight is how a generator ends up lying to the person using it, which is
  the thing the last three changes were all about.
- Under 980 pixels of panel the second column goes back under the generator, because a tool can
  be opened into a split pane a third of the screen wide. It is the panel's own width that
  decides, not the window's.

### A ticked box is now a promise

- Ticking `Digits (0-9)` put digits in the bag the password was drawn from. It did not put one in
  the password. At eight characters with all four kinds ticked, two passwords in five carried no
  digit at all and one in two was missing one of the four kinds; at the default twenty-four it was
  still one in sixteen. A site that requires a digit refused them, and nothing on screen had
  suggested it might.
- The password is now drawn again until every ticked kind is in it, which is a fair draw among the
  passwords that keep the promise rather than a patch-up of one that does not.
- The strength figure pays for the promise instead of pretending it is free: it drops by the share
  of draws the promise rules out, which is 1.09 bits at eight characters and 0.10 at twenty-four.
  The minimum strength asks the same question the figure answers, so it can no longer stop a
  hundredth of a bit short of the floor it named.
- A length too short to hold one of every ticked kind gets an ordinary draw and says so, rather
  than keeping a promise nobody could have kept.

### The crack time says what it is a crack time for

- `Crack time: 243 days` was one scenario presented as a fact. The same password stands for
  millennia against a hash deliberately made slow to compute, five orders of magnitude further
  down, and the line gave the reader no way to tell which number they were looking at.
- The attack is now named under the figure: average case, at 10^10 guesses per second against a
  stolen hash. The rate is spelled from the constant the arithmetic uses, so the sentence and the
  calculation cannot drift apart.

### The language box says what the language is worth

- The four passphrase word lists are not the same size, and the same four words are worth 47 bits
  in English and 38 in Spanish. The strength figure has always counted this correctly and the
  minimum strength has always enforced it, but neither said why one language needed a longer
  passphrase than another.
- The language box now says how many words it draws from and what one draw is worth, in both the
  passphrase and the leet mode.

### The length you choose is the length you get

- In syllable mode the length was a length before the rest: asking for 16 characters with two
  digits, one special and a separator produced 24. The digits, the specials and the separator
  are characters of the password, so they are now paid for out of the length rather than added
  to it, and 16 means 16. The slider says `Length` where it said `Base length`.
- When the counts ask for more characters than the length holds, the counts are what gives:
  the password stays the size it was asked for, the cut takes from whichever count is larger so
  that neither kind of character disappears entirely, and the notice line says what the length
  had room for. The sliders themselves are left alone.
- The block editor counts the syllables the password actually has rather than halving the
  length, so a pattern still lines up with what it is read against once a separator or a count
  has taken its share.
- A preset saved before this has its counts added back, so it keeps producing passwords of the
  length it used to produce. The separator is not added back: how many separators a password
  carries depends on how its syllables fall, which a preset does not record. The three built-in
  syllable presets are named after the length they produce: `Easy 18`, `Balanced 24` and
  `Strong 30`, which is the same password each of them made before, counted honestly.

### The generator panel reads properly

- Nine labels were sized in pixels and clipped their own text. `Digits (0-9)` read
  "Digits (0-9" in English and lost more in French and Spanish, where the same words are
  longer; `Custom specials:` needed 26 characters of room in Spanish and had 120 pixels. They
  are sized to their longest translation now and measured against all three catalogues.
- The count of passwords to generate sat between the password and the strength figure that
  describes it. It moves down beside the minimum strength, where the two things you ask of the
  generator now sit together.
- Layout-safe joins the other two character restrictions under Advanced. Advanced holds what
  may appear in a password and what happens after copying it; the panel above holds what you
  ask for and what you got.
- One noun for one thing: the box that was labelled `Symbols (!@#$...)` says `Specials`, which
  is what the custom box, the issue line and the leet description have always called them.

### The generator says out loud what it shows

- The password field announced itself as "Password Generator", the name of the whole tool. It
  announces "Generated password".
- Two buttons announced a name that did not carry their visible label, which is what WCAG 2.5.3
  asks for and what a voice command needs: `Generate` announced "Regenerate", and
  `Save Preset` announced "Save custom preset". Both now announce what they show.
- The strength bar is named after the figure it shows and is refreshed on every generation. It
  was initialised to "Strong" before any password existed.

### The diagram editor speaks Spanish

- The embedded draw.io editor carries its Spanish resource file, so a Spanish profile gets a
  Spanish editor: 2009 keys, the same set the English catalogue holds, from draw.io 31.4.5.
  Contributed by Nestor (Anghios).
- This closes a limit the v2026.091702 notes named rather than hid: "the embedded draw.io
  editor ships English and French resources only, so its own menus stay English". Nothing else
  had to be wired: the editor is already opened with the interface language, so the file being
  there is the whole of it.
- The vendoring script lists the new catalogue, so an upgrade to a later draw.io keeps it, and
  the guard that checks the context menu can be translated now runs over all three catalogues
  and fails if the script and the shipped files ever disagree.

### Specials you can type, and a clipboard delay you choose

- A special character has to be ASCII punctuation now. Pasting a euro sign or a typographic
  dash into the custom specials box used to put it in the password, where it may be
  untypeable on the next keyboard, may not survive a terminal, and may not come back the same
  from a field that normalises what it is given. It is the same rule the passphrase word lists
  follow, for the same reason.
- The box is left exactly as typed, and a line under it says what the generator will actually
  use, or that none of it can be used. Rewriting what someone is still typing fights them, and
  dropping half of it silently tells them nothing.
- The clipboard delay is a choice of 30, 10, 60 or 120 seconds where it was thirty seconds in
  the code, and the line under the password counts it down second by second and then says the
  clipboard has been cleared. It used to say "will auto-clear" for three seconds and then go
  back to the keyboard hint, which told you a delay was running but never how much was left.

### One click, as many passwords as you need

- A count beside the output asks for one to twenty passwords. Above one, a list appears under
  the strength figure with every password of the batch, a copy button on each row, Copy all,
  and Export to a text file, one password per line.
- The password in the box is the first of the batch, and the strength figure, the phonetic
  reading and the syllable structure beside it describe that one. The extras are generated
  first and the one on display last, so those figures are never the last of a batch nobody
  asked to see. Every password of a batch is built from the same settings, so the figure holds
  for all of them.
- Only the password on display enters the history. A batch of twenty would otherwise push out
  everything generated before it.
- A Hide box covers the list with dots, for a screen somebody else can see. It hides what is
  shown and nothing else: the copy buttons and the export still carry the passwords, and
  ticking it does not ask for new ones.
- The count is saved with a preset, and a count read back from a file is held to what the
  slider offers.

### Every button is drawn by the theme

- The Refuse button of the certificate question was drawn by WPF's own default template, a
  pale grey slab beside the two themed buttons next to it. It now takes the same style as the
  Trust once button beside it. It was the last one in the application.
- A guard reads every piece of markup and fails on any button that names no style, counting a
  style named as an attribute, as a child element, or inherited from an implicit style an
  ancestor declares. The guard scoped to the password generator is folded into it.
- There is no implicit button style in this theme and there never has been, so a button that
  names none is not a theme problem to be fixed in the theme: it is a button to be fixed. Of
  the 704 buttons the application carries, one was left.

### The passphrase gets the controls the other modes had

- Digits and special characters are counts from zero to six, on a slider each, where there
  were two checkboxes offering one of each. The syllable and leet modes have counted them all
  along.
- The passphrase has a case box of its own, with the same nine entries the other modes have:
  mixed, lower, upper, title, alternating, word case, inverse and the block pattern. It
  replaces the single "Capitalize words" box, which is what word case does.
- A case block covers one word here, as it covers one syllable in the syllable mode, and the
  box that keeps one block per unit says which unit it means.
- Mixed case is credited on a passphrase as it is elsewhere: it is drawn at generation time,
  so it is worth bits. Every other case mode is chosen, and is worth none.
- **Presets saved before this keep meaning what they said.** They carry three flags and no
  counts, so a ticked digit box reads as one digit, a ticked special box as one special, and
  capitalised words as word case. A preset saved now writes both the counts and the old flags,
  so it still says something to a build that predates them.

### Placing the digits and the special characters by hand

- The placement box of the syllable, passphrase and leet modes offers a fifth entry, By
  position. It opens a bar with one cursor per character the mode inserts: one row for the
  digits, one for the specials. Each cursor sits where its character will go, as a percentage
  of the password, and drags along the bar.
- A cursor also takes the keyboard once it has focus, with the arrows moving it two percent at
  a time and Home and End sending it to either end, and the wheel while the pointer is over it.
  A button spreads every cursor out again, each one in the middle of its own share of the bar.
- The bar always carries one cursor per character, however that count changed: a slider, a
  preset, or the minimum strength buying a digit of its own. New cursors are spread evenly and
  the ones already placed stay where they were put.
- The digits go in first and the specials are then placed on the password the digits are
  already in, which is what a bar showing one row above the other reads as. Within one row the
  positions are all measured against the same length, so two cursors left at the same percent
  stay next to each other.
- The positions are saved with a preset, and a list read back from a file is held to the bar:
  numbers only, inside its two ends.

### A case pattern, block by block

- The case box of the syllable and leet modes offers a ninth entry, Pattern. It opens an
  editor of blocks, each block saying what its share of the password looks like: `U` in
  uppercase, `l` in lowercase, `T` with a capital first letter. Click a block to move it on to
  the next token. The pattern repeats when the password has more units than the pattern has
  blocks, so `Ul` alternates for as long as the password lasts.
- A block covers one syllable in the syllable mode, which is the unit the structure line
  already shows, and one letter in the leet mode, which has no syllables to hang a pattern on.
  A letter the leet substitution turned into a digit consumes no block: the pattern stays on
  the letters it can actually case.
- The editor adds and removes blocks between one and ten, shuffles them, and sets them all to
  one token at a time. In the syllable mode it keeps one block per syllable while the box
  beside it is ticked, so a pattern read left to right lines up with the password read left to
  right; adding or removing a block by hand unticks it, because you have said what you want.
- **A pattern is worth no entropy and the figure says so.** It is chosen, not drawn, and the
  same is true of the shuffle button, which picks the pattern once rather than picking it per
  password. Mixed case remains the only case mode worth any bits, because it is the only one
  that is decided at generation time.
- The pattern and the state of its sync box are saved with a preset. A pattern read back from
  a file is held to what the editor can produce: one to ten blocks, each one of the three
  tokens, anything else falls back to the default.

### A minimum strength the generator will not go under

- The generator takes a minimum strength: none, 60, 80, 100 or 128 bits. Under it, the password
  is generated at the size the floor needs rather than the size you set: a random password gains
  characters, a passphrase gains words, a syllable password gains syllables, a leet password
  gains digits and then specials. It takes the smallest size that carries the floor, and a line
  under the strength figure says what it used and what you had set.
- Your own setting is never written to. The slider stays where you put it, and clearing the
  minimum returns the tool to what you asked for without you having to put the value back.
- Nothing is appended to make the arithmetic work. genpwd-pro, where the idea comes from,
  reached its floor by adding random characters to whatever had been generated, which turns a
  passphrase someone asked for into a passphrase with a random tail. Here the password keeps
  the shape its mode promises.
- The size is decided from the settings, never from the password that came out. A leet
  password's mixed case and a syllable password's closed syllables are worth real bits, but a
  different number of them on every draw, so a floor that read them would move the size on a
  click meant only to reroll. They stay out of the decision, which therefore holds for every
  password those settings can produce, and stay in the figure on display, which describes the
  one password on screen.
- When even the maximum cannot carry the floor, nothing is changed at all and the issue line
  says so. Two words drawn from a four-word list cannot be made to carry 128 bits, and a tool
  that maxed out every control on its way to discovering that would leave you to put them back.
- The floor never lowers anything: a configuration already above it is left alone. It is saved
  with a preset like every other setting.

### Latin passphrases

- The passphrase and leet modes offer a fourth language, Latin, 3649 words, 11.8 bits each.
  It is the largest list of the four. No interface language selects it on its own: it is there
  to be chosen, for a passphrase of words that belong to no password list anyone maintains.
- The list is Latin-flavoured and curated, not scholarly. It comes from genpwd-pro, ten plainly
  English entries were removed on the way in, and about a hundred of the words it keeps are
  spelled the same in English, mostly because English took them from Latin. What a passphrase
  word has to be is typeable, countable and distinct, and these are.
- The language is appended to the table, never inserted, so the index every saved preset holds
  still points at the language it was saved with.

### Larger passphrase word lists

- The English and French word lists grow from 515 and 507 words to 3525 and 2774. A word is
  worth 11.8 bits in English and 11.4 in French, against 9.0 before, so a four-word passphrase
  gains about eleven bits without getting one character longer. The added words come from the
  dictionaries of genpwd-pro, the same author's password generator, kept only where they are
  plain lowercase ASCII of four to twelve letters: that is what the loader keeps, and what a
  passphrase read off one screen and typed on another keyboard needs.
- The Spanish list is unchanged at 725 words, and is now the smallest of the three rather than
  the largest. A Spanish passphrase is worth about two bits less per word than an English one.
  The strength figure the tool shows is computed from the list actually in use, so it says so,
  but the release note of v2026.091801 stated the opposite ordering and that ordering no longer
  holds.
- Each list now carries a size floor of its own in the test suite. The floor that existed only
  caught a list that had collapsed to its fifty-word fallback, so either list could have been
  reverted to its five-hundred-word version, at a cost of nearly three bits per word, without a
  single test failing.

### A fourth generation mode: leet

- The generator has a leet mode: one word, rewritten through the usual substitution table (a
  becomes @, e becomes 3, l becomes !), cased, then given digits and special characters at the
  placement of your choice. The mode comes from genpwd-pro, where it already existed.
- The word is drawn from the word list of the selected language unless you type one yourself,
  and the tool shows which word it drew, so a password you are about to memorise is readable.
- The strength figure credits what was drawn at random and nothing else. A word drawn from the
  list is worth the size of that list. A word you typed is worth zero bits, and the issue line
  under the figure says so: an attacker guesses the word, not its spelling. The substitution
  table is public, so applying all of it is worth nothing either; applying it letter by letter
  on a coin toss, which is what leaving the second box unticked does, is worth one bit for each
  letter the table covers. This mode produces the weakest passwords of the four, and the figure
  says so rather than counting the result as though every character had been drawn at random.
- CLI-safe keeps the l to ! substitution out of the result, since the point of that box is a
  password that can be pasted into a shell, and ! is history expansion in an interactive one.
- Layout-safe is no longer offered in passphrase mode or in leet mode. It restricts the letters
  a generator picks, and neither of those two picks its own letters: the box promised a
  restriction that the passphrase mode has never applied.

## 2026-09-18: the passphrase generator speaks Spanish (v2026.091801)

### Spanish passphrases

- The passphrase generator has a Spanish word list, 725 words, and the tool opens on it when
  Heimdall is in Spanish. It used to open on English there, and offered no way to pick Spanish at
  all. The words carry no accent and no n tilde: they were chosen to need none, rather than
  accented words with the accent stripped off, which would simply be misspelled. A passphrase is
  read off one screen and typed on whatever keyboard is in front of the person.
- The list is larger than the English and French ones, so a Spanish passphrase of the same length
  is worth about half a bit more per word. The strength figure the tool shows is computed from the
  list actually in use, so it already says so.

### The language a passphrase is built in

- Three places decided which word list to use and they disagreed as soon as a third language
  existed. The tool read the interface language to pick the initial entry, the view filled the
  language box by hand, and the generator itself forked on "is the second entry selected": French,
  or else English. A third language selected in the box produced English passphrases, and nothing
  failed. The three now read one table.
- The English and French lists each repeated a handful of words, eleven and seven. The loader was
  already discarding them, so no passphrase was ever weaker than advertised, but the files
  overstated what they offered. They are deduplicated, and a repeat is now a failure.

## 2026-09-17: Heimdall speaks Spanish (v2026.091702)

### Spanish

- The interface is available in Spanish. All 6370 strings are translated, the language box in
  `Settings > General` offers it beside English and French, and the third-party notices have a
  Spanish edition alongside the English and French ones. Contributed by Néstor (Anghios).
- Two things the translation does not reach, named here rather than discovered: the embedded
  draw.io editor ships English and French resources only, so its own menus stay English, and the
  passphrase generator's word lists are English and French, so a Spanish profile generates English
  passphrases.

### Guarding a third language

- Four guards that read the locale catalogues named their two files by hand, so each covered the
  languages that existed the day it was written. A third catalogue could ship complete and be read
  by none of them: 183 pairs of guillemets went past the typography sweep, and the language box
  could have offered a code the settings validator refuses, with every gate green. They now
  enumerate the catalogues on disk, and each asserts what the enumeration found, because a source
  that returns nothing runs no checks and reports success.
- There was no key-parity guard at all between the catalogues, only tests that enumerated their own
  keys. A key added to one language alone reaches the user as the key name itself, in place of the
  sentence. Parity, orphaned keys and dropped placeholders are now a failure, for every catalogue.
- The feature pages said the interface was bilingual and quoted a key count that had drifted by 98.
  Both are corrected, and the count is now read out of the catalogue and asserted against the pages
  that state it.

## 2026-09-17: the diagram tool keeps your work, and draws a real topology (v2026.091701)

### Network diagrams

- An exported network scan had no links in it. It drew a box per host, arranged them in columns by
  role, and stopped there: a diagram of a network that never said what talks to what. Every host is
  now joined to its network segment, one segment per detected VLAN or one for the scanned subnet,
  each showing its gateway. A host that is itself a gateway is drawn as the centre of its segment
  rather than hanging off it.
- Host nodes now carry the session their open ports call for, and the canvas context menu connects
  to them. Right-click a host, choose Open session, and Heimdall opens the SSH, RDP, VNC or Telnet
  session without a saved profile. It names the protocol and the destination first, because a
  diagram file can come from anywhere and a link in one is an instruction to reach a machine.
- Shapes now follow the role: a cylinder for a database, a hexagon for routing equipment, a cube
  for a hypervisor, and so on.
- A later scan can be merged into a diagram instead of replacing it. Positions, colours and every
  shape you added survive, the data is refreshed, and a host the new scan no longer reports is kept
  and greyed out rather than deleted. This is what identifiers derived from the host address buy:
  the same host is now the same cell from one export to the next.
- The cartography context menu gained the same Connect entry, and its protocol choice now comes
  from the same place as the diagram's, rather than being spelled out again inside a click handler.
- Beside it, Add to servers now adds a server. It used to ask the shell for a tool called
  `__ADD_SERVER__`, which no registry knew, so the click opened a tab reading `Tool: __ADD_SERVER__`
  and the host was never saved. The entry now opens the ordinary Add Server dialog, filled in with
  the host, the name the scan resolved and the session its open ports call for, and it is built only
  when something can carry it out.

### Diagram editor

- Work in progress is now kept on disk. The editor reported every change but only ever held it in
  memory, so a crash took everything since the last save with it. A draft is written beside the
  application's data, removed as soon as the document reaches its file, and offered back when
  Heimdall reopens a diagram it did not finish saving.
- New from template, with three starting points: a network segment, a three tier application and a
  flow chart. An empty canvas is the least useful first screen a diagram tool can show.
- Recently opened diagrams are remembered and offered again.
- Printing.
- The toolbar gave up five buttons to a File menu. It carried fifteen and already scrolled sideways
  in French, and the tool has since gained templates, a merge, recents and printing.
- Pressing Ctrl+S inside the editor saved nothing. The page hosting draw.io treated the editor's
  save event exactly like its autosave event, so both did no more than hand the drawing back to
  Heimdall to hold in memory. The two are now separate: autosave tracks the document, Ctrl+S writes
  it to disk, and both take the same path as the Save button.
- Pressing F5 or Ctrl+R discarded the drawing without asking. Browser shortcuts reloaded the page
  the editor lives in; they are now off, as they already were in the SSH and VNC surfaces.
- A diagram opened from Network Cartography wrote itself back into the Windows temporary folder.
  The scan used to be saved there first and the editor then treated that file as its own, so Save
  wrote somewhere the user never chose and nothing ever cleaned it up. The drawing is now handed
  over as content with no file behind it, and the first save asks where to put it.
- Closing the tab, or replacing the drawing with New or Open, threw away unsaved work in silence.
  Each now asks whether to save, discard or cancel, and the header shows the current file name
  followed by (modified) while there are changes that are not on disk.
- New Save As button, and a new Export SVG button for an export path that the editor already
  supported but no control reached. That path was also broken: the editor returns an SVG the same
  way it returns a PNG, as an encoded image, and the code wrote it through as text. An exported
  SVG would have been a file full of the characters of an encoded image. Nothing had ever reached
  it, which is why nobody had seen it.
- Failing to open, save or export raised the application's crash dialog. Each failure is now
  reported in the tool, next to the toolbar, and written to the log.
- Save could do nothing at all, with no message, when pressed before the editor had reported any
  content. The editor is now asked for the drawing, and the save resumes when it answers. The
  toolbar also stays disabled until the editor itself is ready, not merely until its page loads.

### Security

- The embedded draw.io was two years and seven major versions behind: the tree shipped 24.8.6 while
  every manifest claimed 26.0.9. It is now 31.4.5, which carries upstream's fixes for three defects
  reachable by opening a crafted .drawio file: cross-site scripting through the GraphML importer,
  a tracking beacon through a CSS filter bypass, and a permanent freeze on extreme coordinates.
- The editor could still call out. It is now loaded with draw.io's offline and stealth switches,
  and the vendored page carries a content policy that keeps every request on Heimdall's local
  host. Upstream's policy allowed any image host and the diagrams.net endpoints.
- The editor's WebView2 surface now refuses messages that do not come from its own page, keeps the
  iframe on the local host, hands external links to the default browser instead of opening a
  window, and turns off script dialogs. The other WebView2 surfaces already did all of this.
- The three WebView2 surfaces that serve a local bundle now expose their asset folder only to a
  document of their own origin instead of to any origin. Each was driven under the stricter setting
  first: draw.io loads whole and exports a valid PNG, the Markdown editor renders, which was the one
  in doubt because its bundle loads a module script declared cross-origin, and a VNC session against
  a live target paints its desktop and stays up.

### Internationalization

- The embedded editor followed the Windows language rather than Heimdall's. It now receives the
  application locale and theme.
- The file dialogs of the diagram editor, Network Cartography and the SecNumCloud audit spelled
  their filters in English, three different ways for the same .drawio files. All of them now read
  from the locale catalogue, and a check refuses any new hardcoded filter across the tool views.
- The Draw.io network export wrote its group headings and node lines in English regardless of the
  application language. They now go through the catalogue. Role names stay as the classifier
  produces them, exactly as they appear in the scan results and the CSV export.

### Fixed

- In the Draw.io network export, a swimlane and the hosts inside it could disagree on colour: the
  two were written from separate tables, and six roles were coloured in one and not the other, so
  an SSH Server lane was green with grey hosts. Both now come from one palette per role.
- The export's diagram name used the machine's regional settings to format its timestamp.

### Closing a tool

- Closing a tool that refused always said the same thing: the tool is busy and cannot be closed
  right now. True of the forty-odd tools that refuse while a scan or an export runs. False of the
  two that ask the user something first. Cancelling the diagram editor's save prompt was reported
  as the tool being busy, a moment after the user was the reason; and a note that could not be
  written to disk was reported the same way, so the close was withheld and the failure that
  withheld it was never named.
- A tool now says why it refused. A user who declined is told nothing, because they answered the
  question one gesture ago and a message would only contradict them. A note that could not be
  saved says so, and says the tab was left open. Everything else keeps the message it had,
  including the separate wording a blocked merge uses.

### Corrections to earlier notes

- The entry for 2026-03-26 says draw.io's `mxPopupMenu` dropdowns cannot open inside a WebView2
  iframe, and that its controls only look interactive. Measured against the vendored 31.4.5 and
  false: the editor's own context menu opens, is localized and works. Heimdall disables it
  explicitly, precisely because it worked well enough to open over Heimdall's own menu and swallow
  the click meant for it. Hiding draw.io's chrome remains the right call, but it is a decision
  about having one command surface, not a workaround for a broken one.

### Documentation

- `docs/TOOLS.md` and its French mirror gained a Diagram Editor section: the two ways into the
  tool, what Save and Save As do, the offline guarantee, and how to upgrade the vendored editor.
- `scripts/Vendor-DrawIo.ps1` performs that upgrade: it copies the shipped subset, re-applies the
  two Heimdall edits and rewrites the version in all three manifests.

## 2026-09-14: the file browser no longer closes the application (v2026.091403)

### File browser

- The file browser's locale helper called itself instead of reading the catalogue, so every status
  message it produced ran out of stack and closed the application with no message, no entry in the
  log and no error report. Losing several connections at once, or putting the machine to sleep with
  sessions open, made the file browser report a disconnection and was therefore enough to trigger
  it. Present since v2026.090701.
- A check now refuses any method whose whole body is a call to itself, across the entire source
  tree.

## 2026-09-14: crash evidence survives an update (v2026.091402)

### Updates

- When the session being replaced has its error stream pointed at a file, the relauncher reopens
  that same file, in append mode, for the session that replaces it. A session started through a
  script that redirects its error stream keeps writing to that file across updates; previously the
  relaunched application was given a new console and the file stopped receiving anything.
  Environment variables already traversed the relaunch, so the loss affected only the redirection
  and was silent.
- A session whose error stream is not a file relaunches exactly as before, which is every session
  started normally.
- The paths travel to the command processor in environment variables rather than on its command
  line, so they are unaffected by the quoting differences between Windows PowerShell 5.1 and
  PowerShell 7. A path the command processor cannot carry is declined rather than mangled, and that
  session keeps no diagnostic.
- The installer is still started the other way, which is what lets an update that needs
  administrator rights ask for consent.

## 2026-09-14: embedded RDP stability during connection bursts (v2026.091401)

### Embedded RDP

- A burst of disconnections no longer closes the application without a message. When every
  transport dropped at once, because a network adapter was recreated underneath the tunnels or the
  machine entered sleep with sessions open, each notification could start a connection attempt from
  inside the previous one until the process ran out of stack and Windows ended it. Connection
  attempts that arrive during another one now wait for it to finish instead.

### Dependencies

- `System.Security.Cryptography.ProtectedData` updated from 10.0.11 to 10.0.12, a patch update of
  the package that protects the local credential store. No advisory is attached to it.

## 2026-09-09: session tree navigation and organization (v2026.090902)

### Session tree

- Active filter chips support individual removal and a full reset; empty search results offer recovery actions.
- The search field uses a short placeholder, with its scope and Ctrl+F shortcut in a tooltip.
- Multiple selection exposes Connect, Move, and More actions, and search results show folder paths and host addresses.
- Dragging shows the destination, expands hovered folders, and scrolls near the tree edges.
- A session-local, one-step Undo restores moves, inline renames, and session ordering, with checks for incompatible later edits.
- Alt+Up and Alt+Down now handle WPF system-key events when reordering sessions.
- Delete remains a text-editing key while renaming a folder or session, including with multiple sessions selected.
- Selection notifications expose the updated selection to accessibility clients.
- Moving sessions from different folders preserves their relative order in the tree, including nested folders.

## 2026-09-09: SSH verification-code sign-in (v2026.090901)

### SSH interactive authentication

- Embedded SSH terminals can answer verification-code prompts, including private-key
  authentication followed by keyboard-interactive authentication. Responses are masked,
  scoped to one attempt and never saved to the profile or vault.
- Cancelling a connection closes its authentication dialog. Rejected interactive answers
  end the attempt without retrying Plink, and are reported as authentication refusals.
- Verified the RDP host pool against two live Windows targets: four logins, two control
  reuses and release of both idle controls after the five-minute expiry.

## 2026-09-08: gateway diagnostics, session recovery and safer transfers (v2026.090801)

### Recovery actions in SSH, SFTP and RDP

- Disconnected SSH and SFTP sessions can open their saved profile directly. Split views target
  the clicked pane's inventory profile and keep the recovery controls available while editing.
- RDP adds an anonymized support report containing UTC time, application version and available
  numeric RDP codes. The detailed report remains available separately.

### SSH gateway route diagnostics

- Gateway add/edit dialogs show the complete route and can test the current form without saving.
- Each gateway reports SSH authentication, duration and an actionable failure. An optional destination
  step confirms remote TCP access, including services that send a banner first or remain silent.
- Tests are cancellable, use existing trusted host keys, and release their private route on completion
  or closure. Copied reports exclude hostnames, accounts, key paths and raw exception text.

### SFTP publication and editing safety

- Transfers preserve the explicit replacement choice through publication. New destinations and
  automatically renamed targets refuse late collisions; privileged transfers use the same policy.
  FTP uploads that require exclusive creation are refused because FTP cannot guarantee it.
- SFTP replacements preserve and verify the group owner before restoring permission and special bits.
- Privileged directory browsing uses NUL-delimited GNU find records, preserving literal arrow names
  and excluding unsafe names without creating entries from embedded newlines.
- Closing an external-edit owner cancels pending opens and prevents later watcher or editor creation.

### SSH gateway routing and lifecycle

- New connections stop reusing a tunnel after a gateway endpoint, account, stored credential
  or SSH agent preference changes. Display-name edits preserve sharing; existing sessions remain open.
- Network tools follow the full parent-gateway chain, with a trusted host-key pin at every hop.
  Gateway handshakes are asynchronous and cancellable, including the Ping tool.
- Closing a tool connection or failing its handshake releases its parent route and authentication
  resources. Cancelled tunnel reuse and zero-delay establishment release any acquired reference.
- The configured SSH keepalive interval is applied to every hop of a chained tunnel.

### RDP trust, cancellation and launch safety

- Forgetting a trusted RDP certificate now waits for settings to be saved. A failed save keeps
  the certificate visible and reports an error so the action can be retried.
- RDP credential ownership checks and mutations are serialized within Heimdall. Cleanup rechecks
  the current ownership marker before deleting an entry found by the stale-credential sweep.
- Cancelling an embedded connection also stops its queued start and its continuation after layout
  messages have been processed.
- External RDP launch stops if its temporary connection file cannot be created with a private ACL.

### A server that asks for a second factor after the password is now reachable

When a server asks for your password and then, separately, for a verification code, Heimdall used
to answer the second question with your password as well. That fails, and the server records it as
a failed second-factor attempt. There was no way through: the built-in client has one secret and no
way to ask you for another.

The password is now spent at most once per connection attempt. The second question is refused
instead, and Heimdall retries the connection through the bundled Plink, which runs with a real
console in the terminal pane.

How far that gets you depends on what the server asks next, and this was measured rather than
assumed. If the remaining question is a password, Plink asks it in the pane and waits for your
answer. If the server offers a verification code over keyboard-interactive, the bundled Plink
refuses with "No supported authentication methods available" and the connection ends there. So a
code-based second factor is still not a way in: what changes is that your password is no longer
spent on the question, and the refusal is honest.

Two things this costs, and one thing it does not do.

It costs an extra authentication attempt: the built-in client's and Plink's are counted separately
by the server, which matters on an account with a lockout threshold. And the second question is now
a refusal rather than an answer, so a server that would have accepted the password twice - if any
does - stops working.

The retry only happens when Pageant is available or when no SSH agent is running. With the Windows
OpenSSH agent running and Pageant absent, no retry is attempted and the refusal stands, as before.

Unchanged: a server whose *only* question is a verification code still receives your password as
the answer to it. That round is the first one, and nothing distinguishes it from a password prompt.


## 2026-09-07: five parked findings closed by measurement, nothing waits forever, and the security notes corrected (v2026.090701)

### Cancelling an update now takes effect during verification too

After an update finishes downloading, Heimdall reads the whole file back to check it against the
published checksum. Cancelling during that step used to do nothing until the check had finished.
On a fast disk that is under a second, but the file is a few hundred megabytes and the read is only
as quick as the drive under it.

The check can now be abandoned like the download it follows. Nothing else changes: the same
checksum is computed the same way, and an update that is not cancelled behaves exactly as before.


### A privileged file operation no longer hangs forever on a server that stops answering

In the SFTP pane's sudo mode, every privileged operation - creating a folder, changing
permissions, renaming, deleting, listing a directory you cannot read as yourself - runs as a
single command over its own SSH channel. Those commands had no deadline of their own. The SSH
library leaves a command's timeout infinite unless it is told otherwise, so a server that
accepted the channel and then never answered left the operation running with nothing able to
end it. Measured against a live server whose shell was frozen mid-command, the operation was
still running when the measurement gave up; the same command with a deadline gave up in
seconds.

Nothing outside the command closed that gap. Several of these operations, the sudo folder
creation and the permission change among them, were started without any cancellation at all,
so there was no token to trip even when the pane was closing. And the key-only path ran the
command on a background thread in a way that a cancellation cannot interrupt once it has
started: cancelling would have stopped it from starting, never stopped it from running.

Each privileged command now carries a ten-minute deadline of its own, the same bound the file
browser already uses for a server-side copy. Long enough for a recursive delete over a large
tree, short enough that a channel producing nothing stops holding the operation open. Reaching
it reports a failure, which is what an unproductive channel is. The key-only path was also
rewritten so the command it runs is one it can bound and one the cancellation reaches for as
long as it runs.

What this does not cover: a privileged upload or download. Those are bulk transfers whose
duration is set by the size of the file, and a fixed deadline would abort a legitimate large
one. They keep the cancellation they already had, and no deadline was added to them.

### The FTPS data-channel warning can no longer disappear unnoticed

When you connect over FTPS, Heimdall shows a standing notice that the data channel's identity is
not verified. That notice is not a decoration: the limitation behind it comes from the FTP library
and cannot be fixed inside Heimdall, so the warning is the whole of what Heimdall can offer, and it
is the thing a careful user relies on.

It was raised from a spot in the code where deleting it would have removed the warning from every
FTPS session without a single test noticing. Nothing about the warning changes for you; what
changes is that it is now pinned by tests that fail if it stops appearing, if it appears on a
connection that does not need it, or if it appears with the wrong text.

### Corrected: what Heimdall does with a server's interactive questions

The security notes and the troubleshooting guide both said that Heimdall answers only a password
prompt with your stored password, and leaves any other question - a verification code, a challenge
- empty. That was not true, and the true behaviour is the one worth knowing about.

When a server asks a single question, Heimdall answers it with the stored password whatever the
question is. Only when a server asks several at once does it pick out the one that reads as a
password request and leave the rest empty. A server whose only question is a verification code
therefore receives your password as the answer to it: the attempt fails, and the server records a
failed second-factor attempt. Second-factor entry is still not supported, and this release does not
change that behaviour - it changes the four places that described it wrongly.

### A refused interactive login is filed as an authentication failure

When a server refused a login because it asked something Heimdall could not answer, the session
diagnostic panel filed it as a generic failure rather than under SSH authentication. It was the
only authentication outcome missing from that list. The panel now says what kind of failure it was;
nothing about the connection attempt itself changes.

### A stalled SFTP server no longer freezes the file browser for good

If an SFTP server stopped answering while the connection stayed open - a hung server process, a
silent middlebox - the file browser waited for it with no time limit at all, and because it holds
its connection while it waits, the whole pane stopped responding until you closed it. Nothing
ended that wait, not even the keepalives, which are sent in a way that ignores its own failure.

Heimdall now gives each SFTP request a quarter of an hour. This is not a limit on how long a
transfer may take: the clock is per request, so a download of any size finishes as long as the
link keeps moving. What it limits is how slow the link may be, and the floor works out at about
3.5 KB/s for a download; below that a transfer now stops instead of continuing.

Two things it does not do, stated because the obvious reading is wrong. It does not make a hung
operation end quickly, only end at all: a wedged pane still takes up to fifteen minutes to free
itself. And the failure looks like any other transfer failure, so you will not be told that
waiting was the cause.

### An update check that fails now says what stopped it

"Update check failed. See the log for details." was the answer to five different questions.
Being offline said it. So did a rate limit, a release page that is not there, an answer
Heimdall could not read, and a connection that could not be secured. The advice for those is
not the same advice - connect to the internet, wait a while, check your proxy or your clock,
or do nothing at all because the problem is at the other end and somebody else has to fix
it - and the one thing the message did offer was a log most people never find.

The settings page now names the cause. When the update server says how long to wait, that
goes in the sentence too; when it does not say, Heimdall does not guess, because a waiting
time that turns out to be wrong is worse than none at all.

One case changed behaviour rather than wording. When the update server is refusing requests
because too many have come from your network, Heimdall stops asking on every launch. That
quota is counted per network address, so an office behind one address shares it, and
checking again at every startup is what keeps it empty. Heimdall now waits for its ordinary
check interval instead, which is a day unless you have changed it.

Two things that buys less than it sounds like. It usually waits longer than the server asked
for, because honouring the exact time needs somewhere to remember that time. And it only
recognises the refusals that say so: a server can refuse for this reason without saying which
reason, and Heimdall still asks again at the next launch in that case.

The startup banner is unchanged: a check that fails at launch still says nothing at all,
rather than opening with bad news.

### A republished release is no longer reported as a corrupted download

The checksum of an update is settled when Heimdall checks for one, and the download is
verified against that value. If the maintainer replaces the release in between - uploading
a rebuilt installer over the same tag - the bytes that arrive are sound, freshly published
and correctly signed, but they do not match the checksum that was written down earlier.
Heimdall said "Update verification failed", which is what it also says when a download has
been truncated or tampered with. Same words, two events with nothing in common, and the one
that just needed a second look was dressed up as a security incident.

Heimdall now asks the source what it publishes before downloading, and again if the download
does not match. When the answer shows the release was replaced, it says so and asks you to
check for updates again; the next check picks up the new release honestly, from its own tag
and its own checksum. A download that matches neither the old checksum nor the new one is
still reported as a verification failure, because that is what it is.

The newly published checksum is never adopted. Installing against whatever the source serves
at install time would give away the only thing writing the checksum down buys, and anyone who
could replace the installer could replace the checksum beside it. Asking again tells the two
failures apart; it does not decide what may be installed. If the question cannot be answered
at all - the document is gone, the network is down - the install goes ahead against the
checksum from the check, because an unanswered question is not evidence of anything.

### A release tag Heimdall cannot read no longer reads as a failed update check

Two unrelated things reported the same thing. "GitHub could not be reached" is transient and
must be retried on the next launch. "GitHub answered, and the newest release is tagged in a
way this client cannot act on" is not: nothing about it will change by asking again. Both
said the check had failed, which blamed the network for a decision the maintainer had made,
and suppressed the daily throttle, so every single launch asked GitHub again for an answer
that could not change.

The second case now reports what is true for the user: there is nothing to install. The log
still carries the tag, because a tag the client cannot read is a mistake somebody has to see.

The tag parser is deliberately not taught to ignore a suffix. `v2026.031601-next` was a real
published release of this project, and a release candidate has to stay distinguishable from
its final: inventing a version identity for a tag whose whole purpose is to say "not that
version" would offer the candidate as the update.

### The update relauncher writes down what it decided

When an update finishes, a detached PowerShell script installs it and starts Heimdall again.
On the path where everything works, that script wrote nothing at all: no failure record is
written when nothing throws, so "the application came back" and "the application was never
started" left byte-identical transcripts. A test that watched for the relaunch spent a
fortnight unable to say which of the two had happened, twice on the project's own CI.

The script now records its decision while the transcript is still open: which stage it read,
whether it skipped the relaunch because the application was still running, and the process id
the launch returned - zero included, which is itself the answer when a launch produces
nothing. A failure to describe the relaunch can never become a second failure: reading the
id is guarded exactly like the installer's exit code beside it.

Diagnostic only. Nothing about when Heimdall relaunches, or whether it does, changes.

### The file browser's messages come from the catalogue, not from the code

Two dozen places in the SFTP view resolved a message from the translation catalogue and kept
an English sentence beside it as a fallback. The English half was never displayed, which is
what made it harmful rather than harmless: it was user-facing text living in code, drifting
from the catalogue by construction, because nothing updated it when a message was reworded.
Two had already drifted far enough to fall back to the catalogue's key name.

One of them was worse than dead. A failed automatic upload passed the literal `upload error`
as part of the message, so a French user was told, in French, that their upload failed for
an "upload error". That argument is gone and both catalogues carry the shorter sentence: the
callback is told that the upload failed, not why, and a message should not invent a reason.

One fallback is kept on purpose, in the column headers, where the key is derived from the
column's own identity and falling back to the key would put `SftpColName` above a column.

### A server-side copy can no longer be turned into a link to somewhere else

Copying a file on the remote server without downloading it works by copying to a sibling
name and hard-linking that to the destination, so the destination never exists
half-written. Three things about that were wrong for a user sharing a directory with
someone hostile on the server.

The sibling name was built from the remote shell's process id, a few thousand candidates:
a hostile local user could plant a symlink at every one of them in advance and wait for the
copy to open through it, with no race to win. The name is now drawn by Heimdall, per copy.

The staging file was created by the copy itself, so whatever sat at that name was written
through. It is now reserved first, and the copy refuses if the name is already taken.

And a staging file swapped for a symlink while the copy ran was published as that symlink,
because `ln` links a symlink rather than what it points at, and the whole chain still
reported success. The destination is now checked afterwards; one that came out as a link is
removed and the copy is refused.

The reason the last two were deferred at first is worth recording: they looked like they
would move mode preservation onto the remote `cp`, unmeasurable without a live server.
Measured on three shells and three `cp` implementations, they do not - a staging file
pre-created at 644 comes out 600 after copying a 600 source on all three.

### An interrupted FTP replacement no longer leaves an unexplained file behind

FTP cannot replace a file in one step. Heimdall moves the existing file aside, moves the
upload into place, and deletes the copy it set aside. Interrupt that in the middle - a
dropped connection, a killed application, a server that refuses the second move - and the
destination is gone and a file named after a GUID is sitting in its place, which nothing in
the product ever mentioned.

Listing a directory now names each of those, once per connection, and says which of two
situations it is: the original is missing from the listing, so this copy holds its only
contents; or the original is there, so nothing is lost and this copy holds the version that
was replaced. A file the user made themselves, `notes.txt.bak`, is not claimed as one of
Heimdall's.

It is a report and nothing else. Heimdall does not move the file back, because that rename
would race another client committing a replacement at the same instant - which is exactly
what an orphaned copy suggests may be happening - and the user is the one who can tell the
two apart. Neither message tells them to rename or delete anything, and a test holds that
line in both languages.

### Cancelling an SFTP connection now reaches the handshake

Connecting to an SFTP server ran the blocking SSH.NET connect on a pool thread with the
cancellation token checked once, before the call. SSH.NET assigns a client's session only
once the whole handshake has run, so cancelling changed nothing: the attempt ran on to the
connect timeout while the user waited, whatever they pressed. The four connects of the SFTP
layer - the browser, the exec channel and both privileged editor paths - now go through the
same cancellable connect the SSH side has used for months, which hands the token to the
handshake itself.

This is the whole of the change, and the rest of the finding it comes from was refused
after measurement. Making every SFTP operation natively asynchronous would mean releasing
the client lock with a request still on the wire, so the next caller reuses a session the
server is still answering; and two operations Heimdall performs, writing file attributes
and the POSIX rename that makes an overwrite atomic, have no asynchronous form at all in
the pinned library. Substituting the ordinary rename there would have compiled, taken a
token, and quietly given up atomicity on the path that exists to keep it.

### The updater refuses a checksum list that does not fit, and stops reusing a stale route

Four residues of the 2026-09-06 updater audit, parked then as having no real case and
closed now that they were re-measured against the code.

The checksum list fetched before an update was buffered whole with no ceiling: an allowed
host serving an unbounded body would have been read into memory until something else
stopped it. The response is now read headers-first and refused past one megabyte, which is
three orders of magnitude above the few hundred bytes a real list holds. Both halves of
the bound matter and both are tested: a declared length past the bound is refused before a
byte of body is read, and the copy stops at the bound as well, because a chunked response
declares no length and a declared one can lie.

The updater's HTTP client is a process-lifetime singleton, so its pooled sockets kept the
DNS answer they were opened against for as long as Heimdall ran. A session left open
across a GitHub address change would have kept dialling the old one, and the update check
would have failed for a reason no log explained. Connections are now recycled every two
minutes.

Digest verification states its contract instead of leaving it to be guessed: false means
the file was read and does not match, never that it could not be read. A file that cannot
be opened throws, and a test pins it, because the one caller reports false as tampering
and would otherwise show an antivirus holding the installer as a corrupted download.

### A release no longer risks publishing its own release notes as a download

A publish collects the files of the installer directory carrying the build number. That
directory is also where the run writes the release notes it generates, so publishing the
same build number a second time, from a working copy where the first run left its notes
behind, would have uploaded the release body as a downloadable file. The selection rule
now lives in one place, is shared by the publish list and the build summary, and refuses
generated documents.

### CI says out loud when a test fails in a lane that cannot turn a run red

Two test steps run with `continue-on-error: true`, the `CIUnstable` lane and the
`RequiresDesktop` lane. A test failing there leaves the workflow at
`conclusion: success` with no step marked red, and the only surviving trace is a
TRX inside the `test-results` artifact that somebody has to download and parse on
purpose. Nobody did. Reparsing the 99 green runs between 2026-08-26 and
2026-09-06 turned up 1 179 440 test results and seven failed tests inside runs
GitHub called successful, one of them on master inside a release run.

A new step, `Report informational lane failures`, now reads those TRX after both
lanes and prints every failure under the marker `[INFO-FAIL]`, with its duration,
the head of its message and a workflow warning. Nothing changes about what
blocks: the step always exits 0. It also states how many TRX files it read and
how many results they held, so zero failures over zero results reads as unknown
rather than as clean, and it counts only `UnitTestResult` elements, because the
`ResultSummary` element of a TRX carries an `outcome="Failed"` attribute of its
own that a text search would report as a failing test.

## 2026-09-06: the updater and the application exit audited, then the SFTP, FTP and FTPS layer (v2026.090604)

### The update relauncher brings the application back even when its script never starts

The in-app updater hands over to a detached PowerShell host through a small bootstrap that reads
the relauncher script, verifies its SHA-256 and runs it. The bootstrap had no failure path of its
own: a Security module that would not import (the exact failure documented for Windows PowerShell
5.1, and Windows PowerShell is the only host the updater starts), a script file that had been
tampered with, or a script that did not parse, each ended the host with the application already
exited, nothing relaunched, nothing recorded. The bootstrap now wraps everything in its own
try/catch/finally: the module import is advisory, a failure before the script starts is recorded as
a preparation failure for the next startup to report, and the application is relaunched whenever
the script did not get far enough to do so itself. The script's first statement claims that
responsibility, so a script that starts and then fails is relaunched exactly once. The execution
harness now runs the production `-EncodedCommand` arguments end to end, against a tampered script
and against one that does not parse; until now every execution test used `-File` and the bootstrap
had never been run by a test.

### The relauncher no longer installs over a running application

`Wait-Process` reports a timeout as an error the script had to suppress, because an already-exited
process reports one too, so the two were indistinguishable: after two minutes the installer was
started over the live application, which Inno Setup then force-closed in the middle of a session.
The script now probes the process after the wait and refuses with a new `ApplicationStillRunning`
stage, reported at the next startup in its own words, and does not start a second instance of an
application that is still there. The harness used to wait on the test host itself, which never
exits, so every execution test took the timeout branch and asserted that the installer ran anyway;
it now waits on a stand-in that has already exited.

### Other relauncher fixes

A declined elevation prompt is recorded as its own stage and reported as a cancellation rather
than as a failed update; the Inno Setup exit-code table never sees it, and its documentation
claimed otherwise. A transcript that cannot be started (log path held open, transcription disabled
by policy) no longer aborts the update. The staging directory is removed recursively: without
`-Recurse` a non-empty directory asked for confirmation, which under `-NonInteractive` is a host
error that truncated the rest of the cleanup and left the installer on disk. Paths containing
control characters are refused at the spec boundary. The outcome classifier compares the attempted
and running versions as versions rather than as text, so a spelling difference cannot turn a
successful update into a false "did not apply". The outcome store deletes the previous failure
record before writing a new attempt, so a failed delete cannot pair a new attempt with an old
cause, and takes the pending attempt by rename so two instances starting together cannot both
report it.

### The update source is pinned and asset downloads are confined to GitHub origins

The repository the updater checked was a pair of strings in `settings.json`, unvalidated and shown
in no interface. Anyone able to write that file could point the updater at a repository of their
own; the SHA-256 check passed, because it is computed against that repository's own checksum file,
the installer is not signed, and on a Program Files install the relauncher started the payload
under an elevation prompt carrying this application's name. The two settings are gone and the
source is a compile-time constant. Asset and checksum URLs taken from the release JSON are now
refused unless they are https on `github.com`, `githubusercontent.com` or a subdomain of either;
only the API origin used to be pinned.

### A portable or MSI copy is no longer offered an installer that cannot replace it

The variant detector only told the standard build from the self-contained one; a portable archive,
an MSI deployment or a build run from its output directory looked like an installed copy, was
offered the Inno Setup installer, got a second copy installed elsewhere, was relaunched unchanged
and read "the update did not apply" on every launch from then on. The updater now checks the
installer's own uninstall registration for the running directory and reports such a copy as not
installable in place, with the release page. The installer is also passed the running copy's
directory explicitly, so its destination no longer depends on a registry lookup that could
disagree with the elevation decision.

### Other update check and download fixes

A download that stalls is cut off after sixty seconds without data and reported as a failed
download: `HttpClient.Timeout` governs the headers only when the body is streamed, and a stalled
body used to block for ever behind a frozen progress bar. The "Check now" button catches the same
faults the startup check already caught instead of crashing the application. A failure to prepare
the relauncher (a full disk, a locked data directory) clears the attempt record instead of leaving
the next startup to announce a failure that never started. Staging directories older than a day
and relauncher transcripts older than thirty days are swept at startup; nothing removed them
before. The relauncher host and the outcome store resolve the same data root. A skipped version is
compared as a version rather than as text. Update staging in tests no longer touches the
operator's profile.

### An update install no longer discards what the ordinary close would have saved

The shutdown an update install requests marks the application as shutting down before it
closes the main window, which is what keeps the close confirmation from blocking the relauncher.
It also made the close pass return before it saved anything: settings edited on the very screen
that holds the install button were gone after the restart, the session tree came back collapsed
and the window jumped to its previously saved bounds. The install flow now persists those three
things silently before it requests the shutdown, through the same steps the close gesture uses.

### Floating session windows no longer prompt during shutdown, and their sessions are restored

A detached session's window had no shutting-down guard: at exit it polled its close guards
interactively, so a prompt could appear while the application was leaving and hold the process,
and it disposed the session without handing it back, so a detached session was missing from the
snapshot restored at the next launch. Both close paths now consult the same shared decision the
main window already applied. The "N sessions open" confirmation counts detached sessions too;
detaching removed a session from the collection it counted, so three detached sessions produced
no question at all.

### Other exit-path fixes

On a Windows logoff or shutdown the application now marks itself as shutting down and persists
its state instead of taking the interactive close pass. An unhandled exception raised while
shutting down is logged and flushed without a modal dialog, which used to keep the process alive
until someone clicked it. The RDP view's dispose runs its COM teardown in a `finally`, so an
exception in the forty statements ahead of it can no longer leak the ActiveX control and its
handles; the teardown's own catch now logs the whole exception with its stack, the last place on
that path that still threw the stack away. The service container's disposal at exit is bounded,
the only unbounded await the exit path had. Every cleanup that touches something outside the
process runs before the first await of the exit, in an application that still exists, and the
log is flushed there too. The trusted host key coalescer's asynchronous disposal awaits its final
write. A second launch no longer flashes a splash window before handing over to the running
instance.

### The update banner offers again after a failed attempt, and stays out of fullscreen

The banner's outcome notice, shown when a previous update did not apply, was never reset: an
update found right after that notice showed the failure text and a Dismiss button with every
offer affordance collapsed, so the offer for the very version that failed was swallowed. An
offer now clears the notice, and dismissing a notice returns the banner to a neutral state. The
banner is suppressed while the window is fullscreen: it lives in its own layout row, and one
arriving after the user went fullscreen inserted a bar into a session meant to fill the screen
and resized the live surface under it. The startup update work no longer delays the runtime
settings bridge (a toggle flipped during the check was silently not applied), is cancelled when
the window closes instead of writing settings during the shutdown sequence, and the banner's
status is re-localized on a language switch like its settings twin.

### Accessibility and wording of the update banner

The banner's progress bar announced itself with the label of the button beside it; it now names
the download status. The banner carries an accessible name and a polite live setting so a
screen reader is told it appeared, and Escape dismisses it. Both progress bars bind one way. A
skipped version, persisted by one click with no confirmation and undone by nothing, is now shown
in the Updates section of Settings with a button that offers it again. The View release command
on the banner shares its settings twin's predicate. Two French messages named the About panel
without its accent while the tab is accented, and one lacked the accent on its preposition; a
guard now holds the whole catalogue to the tab's spelling. An outcome the install mapper does
not know no longer reads as "Download failed": it says nothing, like its relaunch sibling, and
the relaunch mapper gained the test file it never had. The dead `Skipped` check status is gone.

### Tooling guards around the installer

A Release build now fails when Inno Setup is missing or fails, as it already did for WiX: the
`Setup.exe` is the only asset the in-app updater can use, and a publish could ship without it. A
guard pins the four properties of the Inno script the updater depends on (the AppId the install
registration probe reads, `PrivilegesRequired=lowest`, `skipifsilent`, the `WizardSilent` guard)
against the constant the updater uses. The startup failure exit code is 1 rather than -1.

### A chmod on a listed symbolic link no longer changes its target

The SFTP browser classified the entry it was about to chmod through a stat that follows links,
so a chmod on a listed symbolic link changed the mode of whatever the link pointed at, a file the
user had not selected and possibly could not see. The browser now reads the entry without
following it and refuses a symbolic link outright. The server-side copy classifies its source the
same way: a link to a directory used to read as a directory, and `cp -a` then duplicated the
whole target tree under the new name. Only a regular file or a directory is accepted as a copy
source.

### Server-supplied names are validated where they enter

Both browsers trusted the name the server gave each listed entry and joined it into every path
that entry was later used for: delete, download, rename, chmod, and the privileged fallbacks. A
name containing a separator, a `..` segment or a control character is now skipped at the listing
boundary, with a warning in the log, for SFTP and for FTP alike. The child-name guard that every
create, rename and upload already went through refuses control characters as well.

### Uploads work again on servers that allow SFTP but refuse exec

The metadata preflight that protects a replaced file's capabilities, ACLs and extended
attributes ran on every upload, including one to a path that did not exist yet, and let a raw
transport exception escape when the server refused the exec channel. On a ForceCommand
internal-sftp account, a chrooted user or a nologin shell, no file could be uploaded at all and
the user read the generic "transfer failed". The preflight now runs only when the destination
exists, and an exec channel that fails is reported as the "exec unavailable" refusal the
vocabulary already had, with its own localized message. A destination that turns out to be a
directory is refused before staging rather than by the server after the whole file has been
sent.

### A failed server-side directory copy no longer leaves a partial tree

The directory branch of the server-side copy reserved the destination with `mkdir` and then ran
`cp -a`; a copy that failed part way, on a permission, a quota or a full disk, left the reserved
root and a partial tree on the server while the caller reported that nothing had been copied.
The command now removes the reserved root when the copy fails and returns the copy's own status.
The same command escapes both paths through the shell escaper the rest of the file uses, and the
"destination lies inside the source" refusal collapses `.` and `..` segments before comparing, so
a source spelled `/srv/./data` is still the source. The recursive delete runs under the same
per-command timeout every other exec in the browser has; a stalled exec channel used to run for
as long as the connection lived.

### FTP browser: paths, root deletes, rename and disconnect

The FTP browser's path normalizer collapsed repeated slashes but not `..`, so the current
directory grew a `/..` per step up and every listed path inherited the spelling. It now collapses
dot segments and never climbs above the root. `DeleteAsync` refuses the protected root the way
the SFTP browser does; FluentFTP's directory delete is recursive and the FTP one relied on its
callers. A rename onto an existing name is refused rather than left to the server, which most
servers answer by overwriting. The synchronous `Disconnect` waited on the operation lock with no
timeout, pinning a thread for the whole of a stalled transfer, and `Dispose` then disposed that
lock under any waiter; the wait is now bounded, the client is torn down under the operation that
holds the lock, and the lock outlives the browser. Reading the current directory takes the
operation lock asynchronously instead of blocking the calling thread, which on the UI thread was
the dispatcher, for as long as a transfer held it.

### The local download commit retries while the file is briefly held

The atomic download commits by moving the completed `.part` file over the destination. On
Windows an antivirus scanner, the search indexer or a preview handler holds a freshly written
file, or the one about to be replaced, for a moment; a single unretried move turned that moment
into a discarded download. The move is retried three times over about half a second, on a sharing
violation and on the access-denied a held replaced file surfaces as, before the failure
propagates.

### A transient listing failure no longer sends an upload batch as replacements

Before an upload, the browser lists each planned destination directory to find conflicts. Every
failure of that listing was swallowed as "the directory does not exist yet", so a dropped
connection, a timeout or a server error during the inventory produced an empty inventory, no
conflict, no dialog, and every file went out as a replacement of whatever was there. Only a
typed absence is silence now; any other failure refuses the batch before its first byte, and
the message names the directory that could not be listed. The inventory compares names
case-insensitively unless a listing proves the server tells case apart, since on OpenSSH for
Windows, IIS FTP or macOS `Readme.txt` replaced `README.TXT` without a dialog. A directory is
proved by a directory entry in its parent's listing, not by an empty listing of itself: an FTP
LIST on an absent path often answers empty, and a parent "proved" that way let a real mkdir
failure pass as "already exists".

### Upload failures keep their reason, and their count

The metadata preflight carried eight localized refusals, each naming the metadata at stake and
a remedy, and nothing read them: every refusal showed "Transfer failed". They are shown now. An
upload that fails part way says how many of the batch's files had landed before the failure,
and the failure is the last message written: the automatic refresh that follows an upload used
to end with "Ready" on top of it. A local access refusal (a read-only folder, an ACL) is no
longer read as a remote permission denial, which escalated to a privileged remote transfer that
failed on the same local path with a message blaming the server. A local directory at a
download's target is a conflict; the probe used to see only files and the download failed at
the open.

### FTPS trust: revocation, reasons, case and the TLS floor

A pin the system validated is refused, without a prompt, when its chain's revocation status
can no longer be determined: the one adversary a pin exists against holds a stolen,
since-revoked key and blocks OCSP and CRL, and that status let them through. A self-signed pin
the user confirmed never had a checkable status and keeps its behaviour. A pin that expired or
was revoked is reported as such, in its own words; it used to read like a Reject click. The
pin store lower-cases the host, so `FTP.example.com` and `ftp.example.com` are one pin rather
than two with a first-use prompt on the second spelling, and keys stored before the rule are
folded on load. The TLS floor is pinned to 1.2 and 1.3.

The "certificate changed" prompt with Reject as its default button, added on 2026-09-06, is
removed: it could not be reached. A changed FTPS certificate is refused by the browser before
any prompt is asked, and the prompt is a first-use prompt only. `SECURITY.md` says so. The
cleartext warning is shown for anonymous FTP sessions too: no credential travels then, but
every file still does, in clear.

### Chmod: the special bits, and one failure does not abandon the batch

A `4755` binary read as `755`, the chmod dialog offered `755` as its current value and refused
anything above `777`, since it parsed the octal text as a decimal: the set-user-ID, set-group-ID
and sticky bits could be neither seen, nor written, nor removed. The listing renders them
(`rwsr-xr-x`, `rwxrwxrwt`), the dialog accepts four octal digits, and the mode is applied
whole. A chmod over several entries that failed part way abandoned the batch without a
refresh, so the entries already changed were shown with their old mode; it now continues,
refreshes, and summarises what could not be changed. Creating a folder, renaming, deleting and
chmod run under the pane's lifetime token: a batch delete kept issuing commands after the pane
had been torn down.

### Paste, duplicate and delete

A same-endpoint cut publishes by a bare rename, which on FTP many servers answer by
overwriting; the destination names came from what the pane last rendered, so the only thing
between the user and an overwritten file was how old that snapshot was. Names are read live
now, for a paste and for a duplicate. Cancelling a same-endpoint paste or a duplicate is
reported as a cancellation, not as "Transfer failed" in red. The delete confirmation says that
a folder goes with everything it contains and that nothing undoes it, and a multi-selection is
confirmed by its count rather than by a count between the quotes reserved for a name.

### Escaped em dashes

Twenty-five em dashes written as `\u2014` escapes reached users through fallback strings and
placeholders while every literal typography guard stayed green. They are ASCII hyphens now,
and a guard refuses the escape.

### Closing an SFTP pane no longer deletes a file open in an external editor

"Edit in external editor" stages the remote file under the temporary folder, starts the editor
and watches the copy so that every save goes back to the server. The pane's close guard never
consulted the editor, so the pane closed without a question, disposed the editor, and the editor
deleted the staged copy under the editor still open on it: the user's next Ctrl+S recreated a
file that nothing watched, and the remote save silently never happened. The close guard now asks
when a file of the pane is open outside, and a staged copy whose editor is still running is left
in place for the startup sweeper. An editor that cannot be started no longer leaves a session and
a watcher orphaned for the life of the pane; the session is unregistered and the message names
the executable.

### The local editor pane asks before closing on unsaved text

The local file browser swaps in an editor pane. That pane implemented no close guard, and the
arbiter skips every host that is not one: the tab, the split pane and the floating window closed
without a question and the unsaved text was gone. Only the pane's own Close button asked. It has
the same guard the SFTP pane has, in a WPF-free class pinned by tests. The editor also gained
Ctrl+S and Ctrl+W, an accessible name for its text, a ceiling of 16 MiB on the local file it
opens, and an atomic local save through the same staged-rename the downloads use.

### A right-click selects the row it lands on

Every command of the two file browsers' context menus applied to the row selected BEFORE the
right-click, and chmod, duplicate, copy path, download and edit confirm nothing. A right-click
on a row outside the selection selects that row alone; a right-click on a row already selected
keeps the multi-selection, so a batch command still applies to the batch.

### External editor setting, shortcuts, encoding and accessibility

The external editor configured in Settings reached the local browser only; a remote file always
opened in notepad. It reaches the remote editor now, through one policy that also refuses a
shell as an editor on both sides. The browser's shortcuts no longer fire under the inline editor
overlay (F2 renamed a hidden row, F5 refreshed, Ctrl+F swallowed the keystroke), nor while a text
box has focus (Delete in the filter box opened the deletion of the selected file). Keyboard focus
enters the inline editor when it opens and returns to the list when it closes. A file with no
byte order mark that is not valid UTF-8, which is every Latin-1 configuration file with an accent
in it, could not be opened in the editor at all; it opens as Latin-1, the editor says so, and a
save writes the same bytes back. Both editors' working directories are created by one factory
that applies the restrictive ACL; the inline editor's directory used to inherit the temporary
folder's. The rows of both file lists carry the entry name as their accessible name, the Disconnect
button reads "Disconnect" rather than the same "Close" as the tab button, and the security notice
badge keeps its bound accessible name. The escape offered for a stalled save is offered again for
the next stalled save, and the editor's close handler follows the view into a floating window.

### The file browsers, view-model and local side

Navigating back popped the history entry BEFORE the load, which can return without listing
(busy, disconnected, refused), so the place the user wanted back was gone; the entry is popped
only after the listing applied. Two loads started in the gap between reading the loading flag
and setting it both listed and both applied; one atomic gate serialises them. A double-click on
a link to a directory did nothing, since a link is not a directory; it lists the link and
navigates when that succeeds, and says so when it does not. The shared clipboard held a closed
pane's browser for the life of the process; the entries stay, the browser goes. The FTP cleartext
notice stayed in the language of the connect for the whole session; it follows a locale switch.
A chmod left no entry in the operations log, privileged or not; it is journaled like every other
mutation of the server. The local paste walked and probed the whole source tree on the UI thread,
freezing the window on a big tree or a slow share; the walk runs off the UI thread, a root that is
a junction or a link is refused by name rather than copied through, and a file link inside the
tree is skipped rather than copied by value.

### Privileged transfers name the missing tool, and the ownership probe is portable

The privileged read and write scripts are written for GNU coreutils and used to fail on the
first GNU-only flag with a message about the flag. They probe the tooling first and refuse with
their own status and a sentence naming the tool. The metadata preflight's ownership probe tries
BSD stat after GNU stat, so a macOS or FreeBSD server is no longer refused for good on that
step alone; the extended-attribute and ACL tools stay required, since without them the
destination cannot be characterised. The directory reservation of the no-clobber publish uses
the same shell escaper as the file publish and the copy.

## 2026-09-06: the Plink port probe no longer waits first, a disposed connect is abandoned, keyboard-interactive is honest, the known_hosts sync stops hashing hashed tokens (v2026.090603)

### The Plink port probe runs before the first wait

The port bind wait slept a full interval (two seconds by default) before its first probe, so every
Plink fallback connect paid that interval on top of the establishment delay, and the plaintext
password file, already consumed by plink at startup, sat on disk for those two seconds. The loop
now probes first and waits only between attempts; the attempt budget is unchanged. A test with the
port owned at once took 1083 ms before and under 100 ms after. The password-file cleanup on a
failed process start and on a cancelled ownership wait, correct but unpinned, is now asserted by
tests that each fail against the mutant removing their cleanup call.

### A connect whose session was disposed while it awaited is abandoned

`ConnectAsync` checked the disposed flag only at entry. A Dispose issued while the host key prompt
was open, or while the key exchange ran, found nothing to tear down and only marked the session;
the connect then ran on and left a connected client nothing owned. Every await of the connect is
now followed by a check that releases what the teardown could not see and throws. The shell read
loop, never executed by a test until now, is driven through the transport seam by a scripted
stream: data then remote end of stream, transport failure, remote end of stream racing a local
Disconnect, and Dispose while blocked in a read.

### Keyboard-interactive answers only the password prompt

The handler answered every prompt with the stored password, so a server asking for a verification
code after the password got the password twice and the refusal was reported as a rejected
password. Only a password prompt receives the password now (a single prompt whatever its wording,
a localised password prompt by marker); any other prompt is left empty and recorded, and the
refusal that follows is classified `KeyboardInteractiveUnsupportedPrompt` with the question in the
message and a localized key in both locales. Second-factor entry is not supported; the failure is
honest.

### The known_hosts sync no longer hashes hashed tokens, and trust changes are written in batches

Measured first: 2000 hashed store entries against a 2000-line hashed known_hosts took 19055 ms at
startup and raised 2000 persistence events, each a full settings write and settings-changed
broadcast. A lookup whose host is itself a hashed token was hashed under every stored salt, a
comparison that can never match since a hashed token only matches the identical token. The scan is
skipped for hashed candidates, the store is enumerated without copying and the HMAC is one-shot:
the same sync takes 23 ms. Trust store changes now reach the settings through a coalescer that
gathers them for a 250 ms quiet window and merges them in one write, last change per key winning,
flushed at exit. A plain-host miss still costs one HMAC per stored hashed entry, about 2.7 us
each, which is the crypto floor.

## 2026-09-06: tunnels released once, distinct loopback honoured, plink drain outlives the connect (v2026.090602)

### A pane close cannot release a tunnel twice

Two paths release a pane's tunnel: the WinRM process exit handler, which runs on the process's
exit thread, and the pane close, which runs on the UI thread. Each read the port from the
connection state, released it, and only then tore the state down, so a close landing between
the exit handler's read and its teardown released one acquisition twice and closed a tunnel a
third holder still used. Reproduced with the real handler and the real split service parked at
that interleaving. The state machine now hands the port out through `TryTakeTunnelLocalPort`,
which clears it under the lock, and every release site takes it instead of reading it.

### Reuse honours the distinct-loopback preference

An external launch asks for a distinct loopback alias because its CredMan entry is keyed on the
tunnel host, and two launches sharing 127.0.0.1 collide on the same entry. The reuse path never
looked at the bind host, so such a launch was handed an embedded session's default-loopback
tunnel. Reuse now skips default-loopback candidates when the preference is set; an aliased tunnel
is still reused, and otherwise a fresh aliased tunnel is opened as the open path already did.

### The plink stderr drain owns its cancellation

The drain that keeps plink's stderr pipe from filling was linked to the token handed to the
tunnel start, which scopes the connect and not the tunnel. Cancelling that token after the tunnel
was up made the drain exit on its next line while plink kept forwarding, and plink blocks on its
next diagnostic line once the pipe buffer is full, which silently ends the forwarding. Reproduced
against a real child process driven through stdin. No caller cancels that token after
establishment today, so this closes a latent path: the drain now has its own source, cancelled
by Stop as before. The companion suspicion, a Stop paying the whole drain join timeout, was
refuted on the same child: Stop takes about 50 ms, the pipe read observes cancellation.

## 2026-09-06: the SSH layer audited, 34 findings fixed, two of them security fixes (v2026.090601)

### Replacing a host key no longer exports the rejected key

The trust service, when a stored entry was replaced by a new fingerprint without a public key
blob, carried the blob of the entry being replaced over to the new one. Two paths pass no blob:
the Plink accept path and the "Replace" choice of the import conflict dialog. The store then held
the new fingerprint over the old key material, and the known_hosts export wrote the rejected key
back into `~/.ssh/known_hosts` under the host the user had just re-trusted. The blob is now carried
over only while the fingerprint is unchanged; a replaced key gets the caller's blob or none, and an
import conflict carries the imported blob so "Replace" stores the key it refers to. The same
reconciliation now runs through the hashed-aware lookup: a mismatch resolved against a hashed
known_hosts entry used to add a plain entry beside it and leave the old fingerprint effective
again as soon as the plain row was removed; the hashed twin is removed and its removal persisted.

### Reject is the default answer on a changed host key or certificate

The SSH host key prompt and the FTPS certificate prompt made "Trust this session" both the
default and the focused button on a mismatch, so the Enter reflex trained by the first-use prompt,
where Enter accepts, connected and authenticated to a server whose key no longer matched. OpenSSH
refuses outright in that situation. Both dialogs now default to and focus Reject on a mismatch;
only Accept answers Enter on first use.

### The managed VcXsrv keeps its host access control

The X server Heimdall starts for X11 forwarding was launched with `-ac`, which disables host
access control on a display that listens on TCP 6000: any host on the network could open the
forwarded windows, inject input and read the clipboard. The only client Heimdall points at the
display is `localhost:0.0`, which the default host list already admits. The flag is gone.

### known_hosts import, export and generated key files

The import dialog classified a line by an exact `host:port` lookup in the settings dictionary, so
a host already trusted through a hashed entry showed as New, and a plain line with a different key
was written next to it and won every lookup from then on. The importer now also asks the trust
service, which matches hashed entries, before deciding Existing, Conflict or New. The export wrote
a UTF-8 byte order mark that OpenSSH does not strip, so the first line never matched its host and
`ssh` re-prompted on every call; a multi-host line was replaced by a single-host line and its other
alias lost. The key generator saved both files with the same byte order mark and the folder's
inherited permissions, which OpenSSH and PuTTYgen refused to read and Win32-OpenSSH refused as
"permissions too open". All three now write UTF-8 without BOM, and the private key is created
with an owner-only ACL through the writer the Plink password file already used.

### Connecting, cancelling, and the Plink fallback

Cancelling a connect stuck in the key exchange did nothing: the client's session is assigned only
after the handshake returns, so the disconnect registered on the token had nothing to act on, and
the attempt ran on to the connect timeout, which was then shown as an error. The handshake now
runs through the asynchronous connect that observes the token, and a cancelled attempt is always
reported as cancelled. An explicit key passphrase the key refused was swallowed whenever a password
was also stored, the key dropped silently and the next refusal classified as a rejected key; the
password fallback now applies only to a passphrase guessed from the legacy password mapping. The
Plink fallback opened a plain local forward and reported success for a profile that needed a SOCKS
proxy or a reverse forward; it now refuses with a message naming the missing forward. Cancelling
during the establishment delay left a registered tunnel with one reference and no owner; the
reference is released before the cancellation propagates.

### The embedded terminal

A confirmed paste was posted back as raw keystrokes, so bracketed paste never applied and a Windows
`\r\n` submitted an extra empty line; confirmed pastes go through xterm's paste path, and
Shift+Insert reaches the paste guard like Ctrl+V. The TMOUT reset wrote a bare Enter every interval
into whatever was half-typed, into local and WinRM terminals too, and into macro recordings; it now
waits for an idle SSH shell and is never recorded. The size the page reported before the session
was attached was dropped, leaving the PTY at 80x24 until a window resize; it is replayed on attach
and used to create the PTY. When no X server is available the session says so and launches
without forwarding. Disconnect details, tunnel failures composed in the SSH layer and import
diagnostics are translated instead of shown in English.

## 2026-09-05: the sessions tree, audited and reworked, and the colour depth floor is 16 bits (v2026.090505)

### The colour depth floor is 16 bits

The colour depth of a profile and of the RDP defaults accepted anything from 8 to 32 bits, while
the connect-time resolver has always rewritten anything at or below 16 to 16: the control and the
.rdp format know 16, 24 and 32 and nothing lower. A value of 8 was therefore accepted, saved and
silently not delivered. The bound is now 16 to 32, declared once beside the other display limits
and read by the settings loader, the profile validator and the server dialog. The two importers
that could produce a lower depth - the mRemoteNG importer for its 256-colour and 15-bit modes, the
.rdp importer for a `session bpp` below 16 - bring it onto the floor, which is what the session got
before. An existing profile carrying 8 still connects at 16; the dialog asks for a valid value the
next time it is edited.

### A filter pass no longer throws keyboard focus out of the sessions tree

Every folder handed the tree a fresh list of its children after each filter pass, and a new list
is a reset to WPF's container generator: every row under the folder was discarded and rebuilt, and
the row that held keyboard focus went with it. With the Connected filter on, a session connecting
or disconnecting anywhere in the inventory was enough to leave the tree without a focused row,
after which Shift+F10, Enter, Delete and F2 had nothing to act on. Each search keystroke did the
same. A folder now keeps one child collection for its whole life and edits it in place; a test pins
that the focused row survives a pass with its container and its focus.

### The detail pane follows the selection wherever the selection comes from

The tree handlers wrote the detail pane's visibility and the Connect button's label directly, and a
value written that way replaces the binding the markup declares. From the first click on, the pane
only moved when a tree handler moved it: a search with no match emptied the selection but left the
pane open with a blank title and an inert Connect button, and so did collapsing the folder that
held the selected session. After a language change the Connect button kept its old label until the
next click. The two panes now bind to the view model and nothing in the window writes them.

### Names sort by the reader's alphabet

Folders and sessions were ordered by code point, which ranks every accented capital after "z": a
folder or a session whose name starts with an accented letter sat at the bottom of the tree, below
"Zurich". The tree, the folder pickers, the project list and the bulk-delete summary now sort under
the current culture, case-insensitively, through one shared comparer.

### The sessions tree filters by gateway, and the gateway badge can be hidden

The filter menu gains a "Via gateway" facet that keeps only the sessions routed through an SSH
gateway, a missing one included, since a session whose gateway is gone is exactly the one worth
finding. The same menu gains a view preference, "Show gateway badge", persisted in the settings:
an inventory that routes every session through one gateway painted the same badge on every row,
which was noise rather than information. With the badge hidden, the row's hover text names the
gateway instead, and a missing gateway keeps its badge whatever the preference says, because that
badge is a warning.

### Folders take a colour, Ctrl+A selects the visible sessions, and the tool pane follows the selection

A folder's context menu gains a Colour submenu with the eight palette colours project badges
already use, plus a way back to the themed default. The colour paints the folder icon and is
inherited by sub-folders until they choose their own; it is stored with the folder's defaults, so
renaming or deleting the folder carries or drops it like the rest. Ctrl+A in the tree selects
every session inside an expanded branch, the same set a Shift range walks, and the row help text
says so. Screen readers get the selection size as a live region once more than one session is
selected; a single row still announces itself. The tool detail pane's name, category and
description are bound to the view model, so a selection reaching the pane by any path shows the
tool selected rather than the previous one.

### A folder can be moved by dragging it, or from its menu

A folder dragged onto another folder becomes its sub-folder; dropped on the "No group" zone or
on the empty area of the tree, it returns to the top level. Its sub-folders, its sessions, its
colour and its other defaults travel with it, through the same staged migration a rename runs,
so no path is ever left without the settings it inherits. A drop is refused where it makes no
sense: onto the folder itself, onto one of its sub-folders, or onto the parent it already has;
a name already taken under the target is reported the way a rename reports it. The folder menu
gains a "Move to" submenu listing the top level and every folder the drop would accept, so the
same move is one keystroke sequence away.

### Sessions can be arranged by hand within a folder

A session dropped on another session row lands before or after it, depending on which half of
the row the pointer is on, and a thin accent edge shows the side while dragging. Dropped on a row
of another folder, it changes folder and takes that position in the same write. Alt+Up and
Alt+Down move the focused session one step among its siblings from the keyboard, and the row
help text says so. Each arrangement renumbers the folder's sessions by tens and saves them at
once.

The meaning of a sort order of zero changes with this: it used to rank first, so every session
created after a folder had been arranged landed at its top. Zero now means "no manual order" and
ranks after every ordered session, alphabetically among the other unordered ones. An inventory
that mixed hand-typed orders with untouched sessions sees the untouched ones move to the bottom
of their folder; an inventory that never set an order keeps its alphabetical tree.

### The tree opens on the session that was selected at the last close

The session selected in the tree is saved with the tree's expand state, at the same debounced
write and at the close flush, and the next start selects it again, with its detail pane and
WPF's own row selection in place. A selection cleared before closing is remembered as cleared. A
reload after a folder operation keeps whatever is selected at that moment rather than jumping
back to the saved one.

### Three hypotheses from the tree audit, measured and closed

- A row's automation peer kept listening to its session after the tree had discarded the row:
  WPF puts its disconnected sentinel into a discarded row's DataContext without raising the
  event the peer relied on. A session lives as long as the inventory, so every discarded row and
  its visual subtree lived as long, once a UI Automation client had touched the tree. The peer
  now drops the subscription when the row leaves the screen and takes it back when the row
  returns; a test reads the session's listener list before and after the discard.
- Ctrl+Down and Ctrl+Up walked the focus onto a row and dressed it as selected, because WPF
  selects what it focuses, while the selection the modifier was protecting sat elsewhere. Such a
  row now has its native flag cleared, as a folder always had; the focus stays on it and Enter
  keeps refusing it.
- A reveal from the command palette selected the row through the tree's own handler, which reads
  the modifier keys: with Ctrl still down from the gesture, the reveal was taken for a
  multi-selection gesture and the view model never learned of it. Every programmatic selection
  now sets the view model first and the native flag under a suppressed sync.

### Smaller corrections

- Enter on a focused folder opens or closes it, as Left and Right Arrow do and as every other
  tree does; the folder help text says so. A folder holding the focus still never connects a
  session selected elsewhere.
- A session row announces its keyboard gestures to assistive technology: Enter, F2, Ctrl+Space,
  Shift+Up, Shift+Down and Shift+F10. Folders already announced theirs; the rows carrying the
  custom multi-selection announced nothing.
- Every selected row carries the accent edge, not only the one WPF's own selection rests on. A
  second selected row and a hovered row were painted alike.
- Hovering the "No group" folder no longer opens an empty tooltip.

## 2026-09-05: the .rdp import reads what the client writes, and a session torn down mid-connect no longer holds the machine awake (v2026.090504)

### The .rdp import reads the keys the Remote Desktop client itself writes

The 2026-09-05 measurement established that the Remote Desktop client saves drive redirection as
`redirectdrives:i:1` and never writes `drivestoredirect`. The import read only the newer key, so
every file the client had saved - and every file Heimdall's own generator had written since that
measurement - came in with drive redirection off, and the key counted as "unknown" in the preview.
The logon domain had the same fate: `domain:s:` was never read, so a `DOMAIN\user` profile
exported with its domain in the separate key lost it on the way back in.

The parser now reads `redirectdrives`, `domain`, `redirectcomports`, `audiocapturemode`,
`administrative session`, `compression`, `bitmapcachepersistenable`, `autoreconnection enabled`,
`usbdevicestoredirect`, `camerastoredirect` and `dynamic resolution`, and the import maps each onto
the profile field it belongs to. When a file carries both drive keys the newer one wins, which is
the precedence the client applies. A round-trip test now reads a generated file back through the
import and checks every field the format can carry.

The generator writes its seven performance keys for every profile, a zero mask included. A file
silent on them left the client to whatever its own `Default.rdp` remembered from the last session
someone ran by hand, while the embedded host has always written the mask unconditionally.

### A session torn down while it was connecting no longer holds the machine awake

The connected handler flushes the layout after a connect, and that flush pumps messages. A tab
closed inside the pump disposed the view, which released its sleep-prevention count; the handler
then acquired that count again on the disposed view, and nothing released it a second time. The
process kept the machine awake until it exited, one session at a time. The handler re-checks
disposal after the flush and leaves, as the connect path has done since v2026.090502.

### Smaller corrections

- A reconnect keeps the RDP mode the user forced on the tab. A session opened as "force embedded"
  over a profile whose mode is External reconnected from the profile, so the overlay's Reconnect
  button launched the external client and closed the embedded tab under a title that still carried
  the forced suffix.
- The RD Gateway field is trimmed and validated when the profile is saved, by the address rule the
  .rdp generator and the embedded host apply before they route a session through it. A malformed
  host used to be saved as typed and refused at connect time by the attestation sentence.
- The credential autofill recognises the confirmation button and the password field in every
  locale it recognises the dialog in. The title pattern claimed eight locales while the button
  pattern named the labels of two; on the other six the UI Automation path fell through to the
  first enabled button.
- The autofill watcher resolves each process name once for its lifetime instead of opening one
  process handle per visible window on every half-second scan.
- The credential autofill timeout and the resize-enable delay have named defaults on the
  settings type; the four surfaces that restated them as literals read those constants now.
- The anti-idle tick reaches the rendering surface through the same helper the Send Keys menu
  uses, instead of a second copy of the window walk.

## 2026-09-05: idle Remote Desktop controls expire, the disconnect code is ASCII, and the drive key is measured (v2026.090503)

### An idle Remote Desktop control gives its memory back

The pool that keeps Remote Desktop controls alive between sessions, so the next connection does
not re-pay a measured 66 kernel handles for a fresh control, kept two of them for the life of the
process. Each holds about 300 MB, so a Heimdall that had been used sat 600 MB above one just
started after every tab was closed, and stayed there (measured on 2026-08-24, parked as BL-0110).

The pool now reads its capacity and its idle expiry from two settings on the RDP tab's
Performance sub-tab: how many idle controls to keep (0 to 8, default 2) and how many minutes an
idle one is kept (default 5; 0 keeps it until exit, which is what every earlier version did). Both
are read live, so a change applies at the next release and the next expiry check without a
restart. A dispatcher timer trims the pool while anything is idle and stops when nothing is; the
oldest idle control goes first, and a new session takes the most recently released one so the
oldest keeps ageing towards its expiry. The session manager now disposes the pool before the
application's first exit await, so the idle controls are torn down in an application that still
exists.

### The Remote Desktop disconnect code is plain ASCII

The code beside the reconnect message (`RDP_BAD_CREDENTIALS | 2055`, with `| EXT <n>` when an
extended reason exists) used a middle dot between its parts. It is the line people copy from the
clipboard report into a ticket, a mail or a console, and the middle dot was the only non-ASCII
character in that report: it came out as a question mark or a two-byte sequence in a Windows
console and in ticket systems that re-encode what is pasted. The separator is now a vertical
bar. The test that pinned the middle dot now pins the whole code to ASCII, whatever the
separator.

### The drive key in generated .rdp files, measured

The audit asked whether the generated `.rdp` file, which carries `redirectdrives:i:1` and never
`drivestoredirect:s:*`, still redirects drives on a current mstsc whose documentation lists only
the newer key. Measured in the mstsc 10.0.26100 `/edit` dialog: the legacy key alone checks
Drives, `:i:0` and no key leave it clear, and a Save from the dialog writes `redirectdrives:i:1`
with no `drivestoredirect` line. The generator is right as it stands. The newer key is read too
and wins over `redirectdrives:i:0`, so a test now pins that the file never carries it: emitting
it unconditionally would redirect drives on a profile that said no.

## 2026-09-05: the RDP audit closes eleven findings, and the vault tests own their baseline (v2026.090502)

### An interrupted external launch no longer leaves its password in the Credential Manager

An external RDP launch writes a `TERMSRV/<host>` entry with the profile password and releases
it from a deferred task nobody awaits. A crash, a kill or an exit inside that window stranded
the entry, readable through `CredRead` until the Windows session ended. The temporary `.rdp`
files have had a janitor since v2026.090201; the half that carries the password had none.

`CredentialManagerHelper` now enumerates `TERMSRV/*` and deletes the domain-password entries
whose Heimdall marker is older than the live-launch window, whatever process wrote them. A
marker without a timestamp cannot be judged and is left alone. The sweep runs at startup, off
the startup path, and before every external launch beside the file sweep. `RdpHandler` records
each deferred cleanup and releases the ones still pending when the application exits; the
delayed task then finds nothing left to do.

### Two embedded sessions prompting at once each fill their own prompt

Two embedded sessions raising the Windows Security prompt at the same time show two identical
dialogs in one process, and the autofill watcher chose between them by title, then by foreground
window, neither of which names a session. The second session's prompt could receive the first
session's password. The prompt is owned by a window of the control that raised it, so the scan
now records each candidate's owner and, when the session names its surface, only a prompt owned
by that surface is eligible; one owned by another surface is left to its own watcher. When no
candidate carries an owner at all, the process match decides as it did before.

### Replacing a profile from a .rdp file keeps what the file cannot say

The Replace resolution of the `.rdp` import rebuilt the profile from the file field by field,
which reset everything a `.rdp` file cannot express: the fixed resolution the import itself
reports as a skipped mapping, the domain, the aspect ratio, anti-idle, the admin and full-screen
switches, the post-connect steps, and the saved password, while the preview only mentioned the
file's own password blob. The existing profile is now cloned and the file's schema is mapped
onto the clone by the same code the preview used: a field the file names is overwritten, a field
it does not name keeps the value the user had.

### Smaller RDP corrections from the same audit

- A connect attempted while the vault is locked says "unlock the vault" in the session header,
  as the Citrix launcher already did, instead of the generic start failure followed by an
  exception message.
- The status line and the health dot announce to a screen reader once per change. Every handler
  on a transition rewrote them with the same words, and one connection announced six times.
- A tab closed while the connect attempt was flushing its layout no longer dereferences a
  control that has already been handed back to the pool.
- The letterbox hint falls back to its locale key rather than an English sentence.
- `SetResilienceOptions` records its two values instead of re-applying every redirection
  setting, gateway attestation included, that `Connect()` was about to write anyway.
- The vtable slot `put_UseMultimon` is called through is pinned against the control's type
  library, as the event DispIds already were; `ClearPassword`, which had no caller and could not
  have one, is gone.

### A test class no longer inherits the vault mode the previous one left behind

`CredentialProtector` keeps the vault-enabled flag, the borrowed DEK and the legacy HMAC key in
static slots shared by every test in the assembly. The six Core test classes that drive them
share an xUnit collection, which removes concurrency and nothing else: a class ran in whatever
mode the previously scheduled class left behind, and the protection was 23 hand-written reset
calls spread over four writer classes, while the two reader classes had no baseline of their own
(BL-0099). Dropping one `SetVaultEnabled(false)` from one writer and scheduling its locked-vault
test last made two `ConfigManagerTests` cases throw `VaultLockedException`.

Each member now owns a `CredentialProtectorStateScope` that establishes a declared baseline on
entry and re-establishes it on exit: vault disabled, no DEK, the HMAC key the class asks for.
The previous values are deliberately not snapshotted, since inheriting them is the defect. A
guard test keeps both rules closed over the Core test sources, membership and scope, and asserts
it reached the six known classes so an empty scan cannot pass. The same mutant is harmless on
this tree.

The App side had the same shape: five writers with hand-written resets, three readers with no
baseline, and a membership guard that checked the collection and nothing else. It gets a twin of
the scope (the App test project does not reference the Core one, and its collection definition
was already a duplicate for that reason), the same lifetime changes, and the existing guard now
checks the scope rule and its own reach.

## 2026-09-05: certificate trust has two owners, the palette dials a saved profile as a saved profile, and every setting bound is declared once (v2026.090501)

### The line-endings gate measures the bytes

The CI gate that refuses a blob committed with CRLF read one column of `git ls-files --eol`.
A blob git classes as binary from its content is neither normalized nor reported in that
column, and one lone carriage return in a text file is enough for that classification: a 34 KB
data file went into the index with CRLF on every line and the gate said nothing (BL-0100). The
gate is now a script that also reads the bytes of every blob git classed binary without a
declared `binary` attribute, and refuses one that holds no NUL byte and holds a CRLF. Its own
test suite runs in CI beside it, on throwaway repositories, including the lone-carriage-return
case the old grep missed.

### A setting's range is declared once, and the loader and the screen agree on it

A numeric setting's bound was written in four places by hand: in the loader's validator, in the
settings screen's own range annotation, in the map from that annotation's English sentence to a
translation key, and inside the English and French translations themselves. Nothing tied them
together, and they had drifted: the screen refused a tunnel establishment delay above 30 seconds
that the loader accepted up to 60, and the loader warned about an anti-idle interval of 0, which
is the value that turns the timer off and which the screen had always accepted. Six settings had
a bound on the screen and none in the loader at all.

Each ranged setting now carries its bound as one declaration on the setting itself, and every
reader derives from it: the loader's diagnostics, the screen's validation, the message the screen
shows, and both translations, which are now templates the declared numbers are formatted into.
A setting whose "off" value is zero declares that too, so the loader stops warning about it.

Two bounds moved, by decision, where the loader and the screen had disagreed: the tunnel
establishment delay is 0 to 60000 ms on both (the loader's value; the screen used to stop at
30000), and the anti-idle interval is 0 for off or 10 to 3600 seconds on both (the screen's
ceiling; the loader used to warn above 600 and on 0). Six settings the screen bounded on its own
now carry that bound in the loader too, so a hand-edited file outside it is warned about: the
update check interval, the terminal font size, the external tool timeout, and the three session
health monitor settings. Nothing is clamped: the loader still keeps a value outside the range as
written and says so.

### A saved profile and a typed destination no longer share certificate trust

The RDP certificate trust store keyed every approval by one string, the profile identifier. A
destination typed into the command palette runs under `adhoc-rdp-<host>`, and a profile imported
before v2026.090401 reserved that namespace, edited into the inventory by hand, or brought in by
the legacy import, can hold the very same string. Approving a certificate for one silenced the
question for the other, the two questions coalesced into one when both reached the same host at
the same moment, and the settings screen listed the shared entry under whichever name it could
resolve. Four earlier attempts read the identifier's shape to tell the two apart, and each handed
one owner's approval to the other.

Trust is now keyed by an owner: a saved profile, identified by its inventory identifier, or a
destination typed by hand, identified by its host. The owner is decided by the code that builds
the connection, which marks what it mints; nothing reads the identifier's text. The durable
store, the session-only store and the coalescing of questions all carry the owner, so an
approval under one never answers for the other, and one press never writes under both. Typed
destinations' approvals live in a new `trustedRdpCertificatesForTypedDestinations` entry in
settings.json, keyed by the host in lower case, so a quick connect is asked once per host
however its identifier was minted. The trusted certificates screen shows a typed destination
under its host with a "Quick connect" badge, never as a deleted profile, and forgets it without
touching a profile that shares its identifier.

What this costs: approvals given to typed destinations before this version stay under the
profile key they were written with. They are not moved, because nothing on disk says which
owner wrote them and deciding by the identifier's shape is the mistake being ended. A quick
connect to such a host is asked once more; the old entry stays listed on the screen and can be
forgotten there.

### A saved profile with a quick-connect identifier keeps its settings

The command palette told a saved profile from a destination typed by hand by looking at the
identifier: anything beginning with the quick-connect prefix was treated as typed. A saved
profile whose identifier carried that prefix - imported before v2026.090401 reserved the
namespace, edited into the inventory by hand, or brought in by the legacy import - was therefore
connected as a typed destination: the palette rebuilt a bare profile from the row, with the host,
the protocol and its default port, and dropped the saved gateway, ports, credentials and RDP
settings on the way.

The palette now routes by where the row came from. A row minted for a typed destination carries a
mark that only the palette sets and that nothing reading a profile from disk can set, and the
routing reads that mark. A saved profile is dialled through the server list with its whole
profile, whatever its identifier says. A guard test keeps a prefix test out of the palette.

### The legacy import respects the reserved namespace

The import of an old installation copied each profile's identifier verbatim and never passed the
door where the ordinary import turns a quick-connect identifier away, so a first launch that
accepted an old configuration could still create a profile in the reserved namespace. The legacy
mapper now assigns a fresh identifier to such a profile and logs the same sentence the ordinary
import does.

What this does not do: it does not separate the certificate approvals of a saved profile and a
typed destination that share an identifier. That store is still keyed by the identifier alone,
and the separation is a change of its own.

### An out-of-range setting is logged as kept, not as corrected

A setting outside its range, edited into `settings.json` by hand, was logged as "outside the
valid range" and then used exactly as written: a 240 second tunnel delay was warned about and
waited out in full. The loader preserves what the file says by contract, so that a file written
by a newer Heimdall survives an older one, and whether an out-of-range value then bites is decided
at its use site, setting by setting. The sentence was the only part that was wrong: it read as a
correction the loader never made. It now says that the value is outside the recommended range
and that the loader keeps it as written.

What this does not do: it does not clamp anything. The three settings that defer a security
event (the idle lock, the Windows Hello grace period, the master-password deadline) still honour
an out-of-range value. Carrying the bound inside the setting's own type, so that the check and
the value cannot drift apart, is a separate change.

## 2026-09-04: the network tools follow a gateway edit, and a split pane lists the gateways (v2026.090406)

### "Route via" follows the gateway that was edited

The sixteen network tools that can tunnel through an SSH gateway built their "Route via" list
once, from the settings as they stood when the tab was opened, and tagged each entry with that
snapshot. The entry the user picked was the object the tool dialled. A gateway edited while the tab
stayed open therefore kept its old name in the list and, worse, its old host, port and credentials
on the wire, for as long as the tab lived.

v2026.090405 shipped that as a known limit. Its notes said: The "Route via" selectors inside the
network tools still list the gateways as they were when the tool tab was opened; reopen the tab
after editing a gateway. This change lifts that limit, and the notes of the next version must say
so against that sentence.

The sixteen views now share one selector, fed by a live inventory the session manager hands to
every tool. On a save the list is rebuilt from the new inventory and the pick is kept by gateway
id, which is the one thing an edit keeps. A picked gateway that was edited is handed to the tool
again, so the next run dials the new host. A picked gateway that was deleted falls the tool back
to a direct connection and says so on the tool's own error line. A save that leaves the picked
gateway as it was tells the tool nothing: two of these tools answer a gateway change with a
remote subnet probe over SSH, and would otherwise probe on every unrelated save.

What this does not do: a run already in progress keeps the tunnel it opened. Every tool, the
network cartography included, reads the gateway once when the run starts and holds it for the
run; the edited gateway is dialled by the next run, not the current one.

One side effect was removed with the old handlers. Each view raised its own selection event once
while filling the list at initialisation, and the SecNumCloud audit answered that event by
replacing the target host it had just been given with the local subnet. A tool opened from a
server now keeps the host it was opened with.

### A tool opened into a split pane lists the gateways

The split service opened a tool into a pane without handing it the settings, so the "Route via"
list of a tool in a split pane held "Direct connection" and nothing else, whatever the settings
said. The inventory is now read from the configuration itself and shared by every tool, so a
split pane lists the same gateways as a tab and follows the same edits.

A source guard holds the shape: every view that declares a "Route via" combo builds the shared
selector as a step of its initialisation and releases it as a step of its disposal, with none of
the per-view machinery left behind.

## 2026-09-04: sessions closed before exit, gateway renames that reach every row, and a log that names its refusal (v2026.090405)

Three merges that each said they should ride with the next substantive change. The first is
that change.

### Exit closes the sessions before WPF has torn the application down

`App.OnExit` is asynchronous, and WPF calls it from inside its own shutdown, which clears
`Application.Current` and the main window the moment the override returns. For an asynchronous
override that moment is its first incomplete await. The session snapshot save was that await, and
the session close came after it, so every host was torn down inside an application that no longer
existed.

The shipped logs show what that cost: "UI dispatcher is not available" from every connection state
observer, and a NullReferenceException from the one pane control still loaded, whose
main-view-model lookup dereferenced the cleared singleton. The RDP teardown logged a second
NullReferenceException on every pane, with a message that names no reference.

The sessions are now closed before the sequence first yields, and the snapshot entries are
captured before the close empties the collection they come from. The main-view-model lookup is
null-safe on the application itself, not only on the window, through one helper for its four call
sites. The three catch sites on the exit path record the exception's type and stack rather than
its message, so the next fault on this path says where it was.

What this does not claim: the second exception, inside the RDP view's teardown between the trust
prompt being unregistered and the host teardown sequence starting, has not been reproduced and its
site has not been identified. It ran with the application singleton cleared and it no longer will,
but the log line it would leave if it recurs is evidence this change adds, not a fix.

### Renaming a gateway reaches the rows that were not edited

A session row resolved its gateway's name once, against the inventory it was built with, and
nothing re-resolved it afterwards. Renaming a gateway changes that inventory and nothing about the
profiles, so no row was rebuilt and every one of them kept the old name.

Seen live on 2026-09-04: two rows showed two different names for one gateway at the same instant.
The one that happened to have been saved through the session editor had picked up the rename; the
one nobody had touched had not. The name a screen reader announces, the tooltip, the detail pane
line and the external-tool `{gateway}` token all come from that one resolution, so all four said
the old name together.

The list now re-resolves every row when the configuration changes underneath it. It re-resolves
rather than reloading: a reload would rebuild each row and discard what the rows carry and the
configuration does not, which is selection, expansion, health verdicts and connection state.

### The log says which of the three refusals it made

The refusal added last change was right and its explanation was not. A scheduled task can fail to
match a profile in three ways - the identifier it records is gone, it records no identifier and no
profile carries its name, or it records no identifier and several profiles do - and the log
reported all three as a profile that had been deleted or re-identified.

That is a wrong diagnosis, not a vague one: an older task with no identifier and two same-named
profiles, none of them ever deleted, was told its profile had disappeared, sending the reader to
look for something that had not happened.

The resolver now reports which of the three it made, and the log says it. Guessing in the caller
would have been a second copy of the rule; the first version of the sentence is what that guess
looks like.

## 2026-09-04: a unique name is not evidence (v2026.090404)

v2026.090403 made a scheduled task fall back to a display name when its identifier no longer
resolved, provided exactly one profile carried that name. The uniqueness requirement looked like
the safe half of the rule. It is not evidence about anything.

Two profiles both called "Production", on two different machines; a task names one of them by
identifier; the user deletes that profile. The name is now unique - and it names the other machine.
"Deleted and re-created under a new identifier" and "deleted, and an unrelated profile happens to
share the name" leave exactly the same inventory behind, and nothing recorded anywhere separates
them.

A task that records an identifier is now answered by that identifier or not at all. A task that
records no identifier - what an older file holds - is still answered by an unambiguous name, because
there the name is the only thing there is.

The cost is stated rather than discovered: a profile deleted and re-created under a new identifier
stops running its task, and the scheduler stamps the task's last-run time before it runs, so the
grid will say it ran. The log now names the task, the identifier it could not find, and says that
another profile of the same name is deliberately not assumed to be its replacement. That is worse
than a task that keeps working and better than a session opened on a machine nobody chose.

The release notes for v2026.090403 stated that a scheduled task no longer connects to the wrong
machine. With a profile deleted, it still could.

## 2026-09-04: a migration withdrawn, and a scheduled task that stops guessing (v2026.090403)

The startup migration added in the previous entry is removed. It did more harm than it repaired.

It wrote two files with no transaction between them, so an interruption left an approval orphaned
under the old identifier with no reserved profile remaining for it to be noticed by - the fix
manufacturing the residue it claimed to preserve deliberately. And an approval under a reserved
identifier has two possible owners: a typed destination that earned it before the colliding profile
was imported, or the profile. Nothing on disk records which, so moving it to the profile is a
guess, and half the time it is a transfer of trust to a different machine.

Renaming an identifier also breaks what refers to it. A scheduled task recorded the identifier of
the profile it runs, and the lookup fell back to the FIRST profile with a matching display name
when that identifier no longer resolved - so a task could open a session on a different machine,
unattended, on a schedule. Display names are not unique; two profiles are routinely both called
"Production".

The lookup now answers by identifier, and by name only when exactly one profile carries it. That
keeps working the ordinary case - a profile deleted and re-created, or re-identified - and refuses
the ambiguous one, which is where the harm was. Refusing the fallback outright was the first
correction and it was also wrong: the scheduler stamps the task's last-run time before it runs, so
a refusal would have shown the task as having run while nothing connected.

The collision these changes circle - a saved profile and a typed destination sharing one trust key
- is NOT fixed here. It is documented in `local/trust-namespace-collision-open.md` with the three
attempts that failed and the analysis that killed a fourth before it was written.

## 2026-09-04: the reservation, applied to what was already there (v2026.090402)

The previous entry says the quick-connect namespace is reserved at the door foreign identifiers
come through. That door was not the only one, and the entry should not have been written as though
it were.

A profile saved before the reservation existed keeps its identifier across the upgrade, and the
durable approvals granted for it stay filed under that identifier - so a destination typed by hand
still inherits them. The import's Replace branch also kept an existing identifier without
consulting the reservation.

A startup migration now moves any saved profile out of the namespace and takes its approved
certificates with it, removing them from the old identifier rather than leaving them there. A
reserved key with no profile behind it is a typed destination's own approval and is left alone; a
key that belonged to a profile since deleted cannot be told apart from that one, and is left alone
for the same reason. That residue is bounded: from this version, no profile can enter the
namespace, so no new key of that shape belongs to one.

## 2026-09-04: a namespace nobody owned, and a tool that blocked its own cleanup (v2026.090401)

Two defects that predate the certificate work but contradict what v2026.090301 published about it.

### A typed destination could inherit a saved profile's approval

The command palette mints `adhoc-rdp-<host>` for a destination typed by hand, keys that
destination's certificate approval on it, and decides in six places whether an entry is a saved
profile or a typed destination by testing the same prefix. Nothing reserved that namespace, and an
import preserves the identifier its file carried - so a profile could arrive holding
`adhoc-rdp-prod.example` and share both the classification and the trust key with a quick connect
to `prod.example`. Approving a certificate for the imported profile then let the typed destination
connect on it with no question.

Reserving a prefix is not the mistake the three identity fixes above were about. Those tried to
recover a role from a string, which cannot work because the same string can legitimately be two
things. This is the opposite: the palette owns the namespace and mints every identifier in it, so
the only question is whether a foreign identifier may enter - enforced at the one door foreign
identifiers come through, which already reminted a colliding one.

### A busy tool blocked the cleanup that would have stopped it

An external tool pane refuses to close while its process is running, which is right for a close the
user asked for and wrong for the close at application exit: there is nowhere later for the refusal
to be honoured, and nothing cleans up behind it. The tool's own teardown - the one that cancels it
and kills the child process - therefore never ran, and Windows does not end a child with its
parent, so a long-running command outlived the application that started it. The close arbiter
beside this check had always exempted a silent close; this check simply never got the same rule.

## 2026-09-03: three answers to a question a string cannot hold (v2026.090301)

A third review round. Both remaining blockers were places where a fix had closed the case it was
shown and left a sibling open.

### Which profile owns a certificate approval

Three schemes tried to recover, from a session identifier's TEXT, which profile it belonged to.
Reading its shape handed an imported profile's approval to the profile its prefix named. Asking
the inventory fixed that and not a profile deleted while its own connection was still being
established. Keeping a process-wide record of every mint fixed that and not an import arriving
under a string an earlier session had been minted - session identifiers are written to the log,
and an import preserves whatever identifier its file carried.

None of them could work, and the reason is worth stating plainly: the same string can be both a
mint and a profile's own name, so no examination of it can separate the two. What separates them
is the role the object holds it in, and only the code that assigned the identifier ever knows
that.

A profile copy now records the profile it is a copy of, at the instant its identifier is replaced.
Forgetting to record it files the approval under a key that dies with the pane, so the certificate
is asked about again - and no arrangement of the field sends an approval to a profile that did not
earn it. The field is never serialized, so a crafted import cannot supply one.

### The route on the certificate question, on every way a tunnel can open

Recording the route once the tunnel was up covered neither of the two paths that matter most. The
recording ran after the configured establishment delay while the tunnel had been registered and
reusable before it, so a connection reusing it inside that window - thirty seconds, on a profile
configured for one - got nothing. And the successful Plink fallback returns from a branch of its
own, above the recording entirely, so every tunnel opened that way and every reuse of one carried
no route at all.

The route is now set when the tunnel record is built, which is the one instant every opening path
passes through, and it is an init-only property so the copies taken on the way to a caller carry
it. Nothing is stamped afterwards, and the result of an attempt no longer carries a second copy of
it: one field, on the tunnel, read once.

### Every session stayed open at exit, on every exit that had one

Closing a pane tore down its connection state before disconnecting its host, and only the
disconnect was guarded. The teardown publishes a state change and deliberately rethrows whatever
an observer throws - and at exit one reliably does, because the observer's first act is to reach
the UI dispatcher through an `Application.Current` that WPF has already cleared. So the first pane
threw, the disconnect below it never ran, and neither did anything for any pane behind it. The
caller logged one line and moved on to the next cleanup step, which reads exactly like success.

The shipped logs say it happened every time: each exit that saved a session snapshot is followed
by "session cleanup: UI dispatcher is not available." and by no disconnect at all. No host was
closed and no view was disposed, so anything a view settles on its way out - a certificate
question a connection is still waiting on, among others - was never settled.

The teardown is now guarded like the disconnect beside it, and the silent close is per session, so
one session's failure is no longer every session's.

### The same defect, three doors further along

An adversarial sweep and a fourth review round found the siblings each of the fixes above had left
open, which is the shape this whole campaign keeps taking.

The gateway route reached the tunnel record on the paths that were looked at and not on the rest:
a chained open with a single gateway delegates to the simple open and dropped the route on the
way, and both manual tunnel openings never carried one at all. The parameter is now required where
a tunnel record is built and where the Plink fallback builds its own, so no new construction can
omit it; the two public open methods still take it as an optional argument whose default means
"no route", which is the direction that shows nothing rather than the wrong thing.

The unguarded teardown had two more of itself, in the single-pane close and in the orphan cleanup,
and the session's cancellation ran above all of them catching only `ObjectDisposedException` while
`Cancel()` wraps whatever a registered callback throws. All four are guarded now.

### Also

- A split pane's "Edit profile" button asked the editor for the pane's own runtime key, which no
  inventory row carries, so it answered "server not found" - on the button that is the pre-focused
  default for six disconnect codes. It now asks for the profile the pane is a copy of. The guard
  over it asserted only that the event was raised, never with what.
- The withdrawal posted at application shutdown subscribed to the dispatcher operation's abort,
  which is not enough on its own: the abort can happen between the post and the subscription, and
  WPF does not replay it. The status is now re-read after subscribing, behind a latch.
- The test that covered the route recording supplied an already-recorded tunnel, so it measured
  the hand-back rather than the recording. It is replaced by tests over the record's construction
  and over each copy taken between there and the caller.

## 2026-09-03: two answers that were safe and still wrong (v2026.090301, same release)

An external review blocked the certificate-question work twice more. Both blockers came from the
same habit: answering a question with the safest thing available, rather than with the fact.

### An approval could be filed under another profile without any collision

Deleting a profile does not end the connection it started. So a profile imported as
`prod_deadbeef`, started behind a slow tunnel and deleted during the establishment delay, was
absent from the inventory by the time its certificate question arrived - and the code decided
which profile an approval belonged to by asking the inventory. Absent, it decoded the identifier
to `prod` and wrote the approval into that unrelated profile's trust set, which then opened
sessions on that certificate without asking anybody.

The previous fix, which looked the exact identifier up first, could not have covered this and
neither could any refinement of it: a minted identifier and a deleted profile's identifier are
both absent from the inventory, and absence is the only thing an inventory can report. The
distinction exists at the mint and nowhere else.

The session-identifier codec now records what it mints, and reads that record back. It consults
no inventory at all. The ledger is bounded, and forgetting a mint costs a re-asked certificate,
never a misfiled one.

### Two sites, two identical questions, and a route line that had been withdrawn

The route line under "Reached through" exists so that two profiles with the same name reaching two
different sites can be told apart. When a tunnel is reused, the connection reusing it cannot
resolve the route it is actually on - reuse is decided on a hash of gateway identifiers, which an
edit leaves alone - so the line was withheld rather than risk naming the wrong machine.

That was safe and it was the wrong answer. Two profiles both named `Production`, one reaching
Paris and one reaching Berlin, both reusing a tunnel, produced two questions with nothing
whatsoever to tell them apart. The case where the line was withheld is the case it exists for.

A tunnel now records the gateway chain it was dialled through, at the moment it is dialled, and
hands that back to every connection that reuses it. The route travels as text rather than as a
settings instance to be read later, so the RDP session result no longer carries application
settings at all. A tunnel this process did not open still records nothing and still shows no line,
which is the one remaining silence and an honest one.

### Also

- A withdrawal posted to a dispatcher that is shutting down can be aborted without throwing, so
  the surrounding catch never ran and the connection was left waiting on a completion nobody
  would settle. The operation is now watched.
- Two comments that outran their code: one claiming every queued click counts as an answer, which
  holds for a refusal and not for an approval arriving after another pane has published one; and
  one describing the Enter negative control's causality backwards for the third time. Marking the
  keystroke handled broke Enter on its own - the by-hand click only made the handler look like it
  was answering.

## 2026-09-02 (second release of the day): what the guards were not measuring

The morning's release closed an RDP audit. This one closes what that release shipped by mistake,
and it is mostly a story about tests that were green and measured nothing.

### A cancelled session stayed cancelled only on three doors out of four

v2026.090201 added a latch so a late OnConnected could not promote a session the user had
stopped. It worked. It did not survive the surface retry, which presented itself as a new
user-authorized attempt and cleared the latch on its way past - so a Cancel pressed in the 120 ms
window before the surface is laid out was undone and the session connected anyway.

The attempt sequence is a decision now rather than a field: an arbiter owns which attempt a retry
belongs to, whether it may proceed, whether an arriving connect may be promoted, and the hard
disconnect of a refused arrival, which nothing had ever measured. Three of the four doors already
had guards, each removed and watched fail. The fourth was found only because a mutation census
asked the behavioural question - can a cancelled session still connect - instead of reading the
tests: the certificate check was guarded by a bare condition that a text-ordering assertion could
see but not run.

### Green, and measuring nothing

That fourth door is the whole lesson. Fold the guarded condition behind a term that is false by
construction and 5880 tests stayed green while the shipped defect came back to life. Deleting the
statement was caught; neutralising it was not, because an IndexOf sees text and not a condition.

Asking that question systematically found eight more of the same shape on the branch, in the same
files as the ones just repaired, twice in the very test a previous round had rewritten. Among them:
the guard asserting a credential is wiped when a session drops, and the guard on the single
junction the cancel fix hangs on.

Four rounds closed these one at a time and each round missed a twin, so the last round guarded the
shape instead of the instance. A scan blanks comments and literals from all 828 test sources,
finds every test holding production source - directly, through a helper, or through a local - and
fails when one anchors a presence assertion on a fragment it never carried through the statement
predicate. It found 211 sites in 48 files: three were this work's and are fixed, 208 predate it
and are frozen in a shrink-only baseline. Thirteen evasions were tried against the scan and five
caught; the eight that get through need deliberate circumvention and are named in its own remarks.

The limit is written down rather than implied: a whole-statement match settles that a statement is
WRITTEN as a step of a body, never that it RUNS, because the predicate walks past every conditional
early return above it. Anything needing "it runs" belongs in an extracted decision with a
behavioural test, which is what the four doors now are.

### The count that was read after the fact

An independent review found the observation appended to a refused SSH gateway - how many agent
keys were offered - was read from a different registry than the one that dialled, after the failure
came back. A user who loaded three keys while the refusal was in flight was told three keys were
offered by a client built with no agent method at all. The state is observed once now, immediately
before the dial. Threading a single registry through would not have fixed it: every member of a
registry re-probes the live agents when called, so instance identity was never the variable.

The same review found the rule that the server's own sentence comes first held inside one method
and nowhere else. A census of the seven callers that surface an authentication failure found two
more that broke it.

### Also

A revocation confirmation promised a question it could not deliver on a pool whose sibling
certificate is still trusted. An unreadable server inventory was reported as deleted profiles. The
C#-to-catalogue locale guard missed the short-helper idiom used at forty-two call sites in one view.

## 2026-09-02: the RDP audit

Sixty-one findings on the Remote Desktop surface, each read a second time by an adversarial
pass whose job was to refute it before a line was written. Eight did not survive that reading.
Fifty-seven are fixed here, along with fourteen more the fix pass turned up on contact; four
stay open because each needs a decision rather than a fix.

### Two defects, one shape

The control pool reuses one MsTscAx instance between sessions. Every Apply*Settings method
wrote conditionally - only when the incoming profile named a value - and ResetForReuse cleared
Heimdall's own session model but never the control's properties. So whatever a profile left
blank was inherited from the session before it. A profile with no RD Gateway was tunnelled
through the previous profile's and presented its credentials to it. A profile with no username
connected as the previous user, which submits one account's password against another. USB
redirection was only ever written true. An empty monitor selection wrote nothing at all.

The second is the mirror image in the import path. ServerProfileDto.RdpUseGlobalDefaults
defaults to true and neither the .rdp importer nor the mRemoteNG importer ever cleared it, so
every per-profile setting they mapped was read, shown in the preview, and then discarded at
connect time. The flag is now cleared when, and only when, the source carried at least one
per-profile setting: a bare file that names an address still follows the global defaults.

### A guard that could not fail

The locale guard's allow-list explicitly permitted the em dash, the guillemets, the curly
apostrophe, the one-character ellipsis, the non-breaking space and the oe ligature - the exact
characters the project rule bans. The documentation guard reads only Markdown. Nothing read the
C# and XAML sources at all.

Counted once, by decoding what a reader sees rather than scanning raw bytes, there were 1139
occurrences. Four earlier counts in this campaign gave 8, 13, 20 and 22: none of them read
XAML, none read the libraries, and a raw byte scan of en.json sees 11 of its 121 em dashes
because the other 110 are \u escapes. The new guard carries a refusal table with an ASCII
remedy per character, sweeps the locale values and every source and XAML file recursively, and
asserts separately that the sweep reaches a subdirectory.

### One fix that was nineteen

mstsc.exe was started by bare filename with UseShellExecute false and no working directory.
CreateProcess resolves an unqualified name by searching the application directory and the
current directory before the system directory. Widening the sweep found eighteen more, three of
them outside the original census: the update relauncher, which goes on to replace the installed
binaries and had explicitly documented that it no longer depended on PATH; the TwinShell command
host; and a service action launched elevated. Shell execution skips the PATH search but still
resolves an unqualified name against the current directory, which is exactly where an elevated
launch matters.

### What is still open

The certificate gate exists only on the embedded path, so a Force-External launch stages a
credential and starts mstsc.exe with no check - closing that means a new refusal contract.
A certificate trust decision persists across restarts and cannot be viewed or revoked from the
application. The long connect budget protects the autofill retry at the cost of failing fast,
which is a choice between two things a user wants. And the configurable-shortcut path in the
keyboard hook is wired to nothing, so deleting it or connecting it is a product call rather
than a fix - it has no user-visible effect today, which is why it was not guessed at.
The documentation no longer claims otherwise on any of them.

## 2026-09-01 (second release of the day): the rest of the UX audit, and nineteen decisions

The previous entry covered the two defects that destroyed work. This one covers everything else
the audit found, plus the nineteen items its triage refused to classify as defects because closing
them meant choosing rather than fixing.

### One word for the session tree's containers

The product alternated between "folder" and "group" by screen, at one point inside a single
window: an Add-menu item called "New Folder" opened a dialog titled "New group" asking for a
"Group:". The user-facing vocabulary is now folder, in both languages and in the public docs.

Three boundaries held. Locale VALUES changed, keys did not - `TreeCtxNewGroup` is an identifier
nobody reads. Seven keys carrying the word mean something else and were left alone: the Unix
permission class in chmod, the SFTP owning group, regex capture groups, the Windows workgroup in
the network tools. And the persisted shape did not move: `ServerProfileDto.Group` and
`AppSettings.EmptyGroups` are on disk in every profile.

### Nineteen decisions, taken one at a time

The triage separated defects from decisions, and refused nineteen. Each was then taken on its own
merits, with the rejected option recorded beside it. Some ended in "leave it": the validation
banner still does not name the field at fault, because naming it needs a 23-entry label map in two
languages that must keep agreeing with what each tab displays - a new drift surface guarded by
nothing, for a gain the tab badge and the red border already mostly deliver.

Others reversed a first instinct. The DNS warm-up was to be debounced; a debounce needs a delay
chosen and would have stopped warming the click-then-connect case the feature exists for.
Cancellation gives the same benefit at neither cost.

### What verification found, again

Two rounds of adversarial review found blockers on trees that were already green and formatted.
Worth naming, because they are the same shape three times over:

- Translating the protocol checklist split the visible label from the accessible name. The fix for
  a label CREATED the defect it was fixing, one channel over.
- A locale rename broke four exact-name lookups in `scripts/smoke/move-to-group-smoke.ps1`, one on
  an unguarded line. Every `dotnet test` lane stayed green, because no lane runs that script.
- Making the advanced-mode preference real revived a dead write-back: collapsing a sub-section
  merged the preference into the settings file immediately, and the write outlived pressing
  Cancel.

Guards now cross each of those junctions, and each was proved to fail on the mutant it names.

## 2026-09-01: Two data-loss paths, and the interface stops saying untrue things

Driven by a user-experience audit of the session tree, the General settings tab and the
per-session dialog, plus an accessibility sweep of every grid in the product. Each audit finding
was handed to a review whose job was to refute it rather than confirm it.

### Two ways work was being destroyed

- **Two Heimdall instances sharing one configuration directory silently discarded each other's
  edits.** Both read `servers.json` at startup and wrote it back on exit, and the later write won.
  A second launch now brings the running instance forward and exits. `ConfigManager` still
  serializes writes with a process-local lock; this removes the situation rather than the symptom,
  and cross-process CAS remains unimplemented.
- **Leaving the Settings tab with unsaved changes asked "Apply them before leaving?" and threw
  them away on Yes.** No answer applied the changes. The three-way save / discard / cancel dialog
  already existed on the view model's own navigation path; the shell's tab buttons ran a second
  copy of the rule that asked a two-answer question. Both paths now share one decision.

### The interface said things that were not true

- A settings number field whose text would not convert was discarded in silence: no dirty marker,
  no error, and Save reported success. Twenty-one fields now raise a real validation error.
- A saved password was invisible and could not be removed, because an empty box means "keep".
- Saving a multi-monitor RDP profile from a machine with fewer screens destroyed the monitor
  selection, with the list not even rendered to show what was erased.
- The unsaved-changes guard fired on every visit to the session dialog, teaching users to dismiss
  it unread.
- Enter did nothing in the session tree, although the F1 help said it connects.
- An out-of-range RDP fixed resolution reached the embedded ActiveX control unbounded; the clamp
  existed but its only caller fed the external `mstsc.exe` path.

### Accessibility

- Every DataGrid in the product announced its view-model type name to a screen reader instead of
  its data: 21 grids, of which 17 in the tools. Row types owned by the application implement
  `IAccessibleItemViewModel`; row types declared in `Heimdall.Core` - which holds no project
  reference and so cannot see that interface - are named from the row style through a converter.
  A guard now fails on any grid that leaves its rows unnamed.

### Project

- Third-party notices and a code signing policy are published, in English and French. They are
  prerequisites for code signing, and the notices name WebView2 as the single non-OSI component
  Heimdall ships rather than leaving it to be discovered.

### On the verification

An adversarial pass over the first version of the UX lot found four blockers on a tree that was
already green and formatted: a test that never reached the handler it was written for, a guard
blind to the population it named, a regression the lot itself introduced, and a defect reported
fixed that was not. All four are closed, and every oracle here has been run against the mutant it
claims to catch. That the suite was green proved none of it.

## 2026-08-31: Hacker Simulator removed

- **The Hacker Simulator is no longer part of Heimdall.** Its WPF views, scenario and playlist
  catalogs, localized strings, persisted settings, tool registry routes, icon, theme resources,
  and packaging declarations have been removed. The built-in tool inventory is now 58, and new
  builds no longer carry the simulated attack transcripts or their external JSON catalogs.
- A reported Windows Defender alert motivated the removal, but it was not reproduced and no
  causal link was established. This entry therefore records the product decision without claiming
  an antivirus verdict.

## 2026-08-26: The five first-contact blockers, closed

A first-time user reported three more confusions, and a walk through the paths a newcomer takes
turned up the rest. None of these was a bug: every surface did exactly what its code said. They
were gaps between what a label promised and what the thing did, visible only to someone who did
not already know the answer.

- **One test control, beside the address, that names its own limit.** There were two buttons under
  two labels, both inside credentials cards, and neither authenticated anything. A user read
  "Test connection" as validating his password. It now says what it checks and, on every success,
  what it did not. It covers every protocol with an address, so WinRM, Telnet, VNC and FTP gain a
  test they never had. There is deliberately no credentials button: the only way to learn a
  password is wrong is to submit it, and on SSH the stacked auth methods make one press two PAM
  failures, so a mistyped password locks the account on the second click under a common policy.
- **The Domain field says what to type.** Its watermark and tooltip both described what happens
  when you leave it empty. It now carries a real example, plus a hint that survives the first
  keystroke, and trims on save.
- **The SSH username is marked required, where it actually is.** SFTP always; SSH only in Embedded
  mode, because External hands off to PuTTY, which asks for the login name itself.
- **The failure pane offers a way forward.** It had Reconnect and Close - "do it again" and "give
  up". Edit profile and Copy error existed already, wired to the RDP overlay alone, which is the
  surface a newcomer meets last.
- **The welcome tour points instead of describing**, spotlighting the real control and navigating
  before each step rather than after, in six steps drawn from where users were measured to
  stumble. It can be replayed from Settings, so one reflex Escape no longer ends it for good.
- **Project is gone from every reachable surface.** Measured, it was a colour label: not a tree
  level, granting nothing at connect time, and creatable by no user action. Its one behavioural
  effect was invisible - "Move to folder" silently listed only folders used by the same project.
- **Text is wrapped instead of clipped.** A horizontal StackPanel measures its children at
  infinite width, so wrapping text laid out past the visible edge and was cut. Eight characters
  vanished from the middle of a failure message, silently. Four sites, including the title of
  every message dialog.

## 2026-08-25: First contact, and gateways that stop lying

The first person other than the author tried Heimdall and struggled with gateways. Everything
here came out of walking that path with them rather than reading the code.

- **The gateway list gave the wrong reason for being unavailable.** One message covered two
  disjoint causes and was wrong on both: gateways were never SSH-only, since SFTP, RDP and WinRM
  tunnel too, and ticking "Direct connection" greys the list for a reason unrelated to the
  protocol. Two causes, two messages.
- **A gateway can be created from the session's Network tab**, and is selected immediately.
- **A gateway created outside the Settings panel now reaches disk.** It previously landed in a
  buffer nothing wrote, so no session saw it and the next reload erased it silently.
- **A gateway created while the session dialog was open no longer reads as missing.** The three
  dialog paths captured a settings snapshot to populate the dialog and rebuilt the row from it
  afterwards, which was correct until the dialog itself gained the power to write settings. The
  re-read also refreshes the long-lived field, without which the badge returned on the next
  inline rename. Nothing was ever lost: the writes go through the locked read-modify-write paths.
- **The Settings panel takes in gateways created elsewhere.** It seeds its buffer at startup and
  on a full reload, and navigating to the tab is neither. Absorption adds unseen entries only,
  because reseeding wholesale would discard edits in progress.
- **SSH and SFTP settings are grouped into sub-tabs** - Connection, Session, SFTP and X11, Host
  keys, Gateways - mirroring what the Remote Desktop page already did. Gateways getting a named
  tab is the point: it was the last card of the longest page and the reporter never found it.
- **The welcome tour ends on the session list.** It used to switch the sidebar to Tools as its
  last act and persist that choice, so a new user added a first session that appeared nowhere
  they could see, on that launch and every one after.
- **"Explore Tools" on the welcome panel opens the tools.** It flipped a 260px strip and nothing
  else, so the panel looked unchanged and a second click did nothing at all.
- **A rejected SSH password is reported as a rejected password**, not as a missing PuTTY
  installation, when the plink fallback cannot be resolved.

## 2026-08-24: A third of the Remote Desktop memory footprint, given back

Landed after v2026.082301, so it ships with the next release.

- **Hardware-accelerated rendering is now a setting, and it is off by default.** The Remote
  Desktop control builds a Direct3D device and its decoding context for every control instance,
  which is why memory grew with the number of sessions and stayed high afterwards. Measured on
  two Windows Server 2022 targets at 1920x1080 in 32-bit, three concurrent sessions fell from
  1145.9 MB of private commit and 3898 kernel handles to 763.3 MB and 3058: 383 MB and 840
  handles, a third of the footprint. The processor cost of decoding in software under sustained
  motion was not measured, which is why this is a setting, per server or globally, rather than a
  constant. Reported as issue #161.
- **Boolean Remote Desktop display properties were never written.** The setter only produced
  numeric variants, so a property expecting a boolean one was refused with `E_FAIL`, and the
  refusal was invisible because the return value was never logged. Every write now says whether
  it landed, and a failure says which default remains in effect instead.

## 2026-08-24: A bulk connect that was cancelled now says so

Landed after v2026.082301, so it ships with the next release.

- **Cancelling a bulk connect no longer loses servers from the summary.** Stopping a run part
  way reported only what it had managed to do: three servers cancelled after the first read as
  "Connected 1, failed 0, skipped 0", and fifty cancelled at the third read as "Connected 3,
  failed 0, skipped 0". The servers the run never reached appeared in no count at all, which
  made the sentence wrong rather than merely brief. Every selected server is now accounted for,
  and a run that was cut short says so.
- **"Nothing to connect" now says how many servers were skipped.** Selecting several servers
  and having every one of them skipped produced a message announcing an empty selection, which
  is not what happened. The count is no longer discarded, on all three paths that could show
  that message.

## 2026-08-23: Remote Desktop certificates, a way out of a stuck save, and updates that speak

- **Heimdall can now hold the Remote Desktop certificate trust that Windows cannot.** Windows
  stores exactly one server thumbprint per host name. Behind one name there is often a pool of
  domain controllers, each with its own self-signed certificate, so every connection can land on a
  different member: the stored thumbprint disagrees, the warning returns, and accepting it
  overwrites the previous one. The loop never ends, and it does the same under native `mstsc`.
  Heimdall keeps a set of approved thumbprints per profile instead, so each machine is approved
  once and the profile then goes quiet.
- **The question only appears where nothing else was checking.** It runs when Network Level
  Authentication is off, which is the case where Windows requires nothing of the server. With NLA
  on, Windows performs its own check and Heimdall adds no prompt and no network round trip.
- **The question says how many certificates the profile already trusts**, so a second or third one
  reads as "another machine behind this name" rather than as the same alarm repeated. Answering
  "Just this once" is never written to disk. Declining stops the connection and says so.
- **Anything Heimdall could not verify connects exactly as before.** An unreachable endpoint, one
  that offers no certificate at all, or a probe that fails, all proceed untouched. A verification
  step must not become a new way to fail on a path that worked without it.

- **A Remote Desktop file editor save that never returns no longer traps you.** When an SFTP save
  wedges, the editor now offers to cut the SFTP connection, which is the only action that reaches a
  write already inside the library. The safe answer is on both Enter and Escape, and pressing the
  button a second time reports what already happened instead of asking again about a done deed.
- **The close button used to lie rather than merely refuse.** During a save it left the modified
  flag set, so you were asked "close and discard?", answered yes, and had your answer silently
  thrown away. All four ways of closing now say the same thing.
- **Editor working directories left behind by earlier sessions are swept at startup**, including
  the ones a previous version had no way to remove.

- **SFTP asks for a password when a connection is refused for want of a usable credential**, retries
  once, and now says what SSH says in the same situation.

- **An update that does not install now tells you, and tells you why.** The relaunch script used to
  report success whatever happened: the installer exit code was never read, and the one branch that
  could have reported a failure was unreachable code. The transcript is written where you can find
  it.
- **Updates could fail to install at all on some machines, silently.** The script asked Windows for
  an Authenticode verdict without guarding the call; where the PowerShell security module will not
  load, that command does not exist and the script died there, before the installer was ever
  launched. Obtaining the verdict is now allowed to fail; an invalid signature still refuses, and
  the SHA-256 check that follows is unchanged.

- **A dropped VNC session no longer shows "Connected" in the status bar** while the panel says it
  disconnected. Both surfaces now derive their wording from the same place.

- **Screen readers get the right answer from the session tree.** A multiple selection used to be
  reported half-complete, and server rows announced an internal class name instead of the server.
  Both are fixed, and both were only visible to a real accessibility client.

- **The Base64 tool no longer risks running a conversion twice** on one activation.

## 2026-08-22: the bitmap caching checkbox now says what it does

- **"Bitmap caching" is now "Keep bitmap cache on disk".** The old name described something the
  checkbox does not control. It decides whether the cache is written to disk between sessions, so a
  reconnection can reuse it instead of redrawing; it has never had any effect on the cache held in
  memory.
- **The tooltip was wrong too**, and has been rewritten. It promised reduced bandwidth and better
  responsiveness over slow links, which is what an in-memory cache would give you. It now says what
  the setting does, and states that turning it off frees no memory.
- **Anyone hunting for memory to reclaim was being misled into the worst move available**: turning
  this off costs the disk cache and gives nothing back. The name, the tooltip, the server dialog,
  the screen-reader labels and the reconnection error message all now agree.

## 2026-08-22: opening and closing Remote Desktop sessions no longer costs the machine

- **Every Remote Desktop session used to leave something behind.** Opening one and closing it
  consumed around 60 system handles that Windows never got back, whether the session connected or
  failed. A day of ordinary use, which is precisely opening and closing sessions, accumulated
  thousands of them. Nothing in Task Manager showed it, which is why it went unnoticed for so long.
- **Heimdall now reuses the Remote Desktop control instead of building a new one each time.** The
  cost belongs to creating the control, not to connecting, so reusing one removes it entirely.
  Measured over the same cycles as before: the handle count no longer grows at all.
- **The control is scrubbed between sessions.** Its stored password is overwritten, its settings
  return to their defaults, and a control that has met a fatal error is destroyed rather than
  handed on. A session never inherits anything from the one before it.
- **This is not the memory figure.** The resources involved do not show up as memory, so this
  change is unlikely to move the number reported in the Windows task manager. It is a separate
  defect, found while investigating that one.

## 2026-08-22: two new pages, and a setting that was telling you the wrong thing

- **A settings FAQ** covers the options that are not self-explanatory, including the two locks that
  are easy to confuse: the application PIN is a screen lock and encrypts nothing, while the master
  password derives a key that encrypts your stored credentials. Setting the first while meaning the
  second gives much less protection than it appears to.
- **A page on Remote Desktop memory** gives what a session actually costs, measured, and which
  settings change that number. Most of them do not.
- **Bitmap caching does not do what its name suggests**, and both pages now say so. It controls
  whether the cache is kept on disk between sessions; it does not control the cache in memory, and
  turning it off frees nothing while costing you the redraws it would have saved.

## 2026-08-22: a prefilled Base64 tool could run twice at once

- **Opening the Base64 tool with text already in it started an encode that ignored the rule the
  buttons follow.** It could begin while another run was in progress, and let a button begin
  another over it. The tool now refuses in both directions, as it already did between two clicks.
- **The file drop zone in the hash generator now agrees with itself.** The browse button, the drop
  border and the drag cursor answer one question, whether the tool will take a file, and they used
  to answer it from two different places. After the tool was closed they disagreed outright: the
  button stayed enabled over a zone that refused everything.

## 2026-08-21: a cancelled reconnection that succeeded anyway now says so

- **Cancelling stops the retries that have not started yet.** An attempt already under way inside the
  Remote Desktop control keeps going, and it can still succeed.
- **The session is kept when that happens**, which is the right outcome: the button says Cancel
  rather than Close, and its tooltip offers to stop the retry loop. It asks to stop waiting, not to
  throw work away.
- **What was missing was a word.** The screen went from "closing the session" to "connected" with no
  explanation, leaving the user holding a session they thought they had given up on. A short notice
  now says the reconnection completed before the cancellation took effect and the session was kept.
- It uses the same self-dismissing notice the view already shows for other one-off events, so it
  never blocks and never needs acknowledging.

## 2026-08-21: cancelling a reconnection looked like starting one

- **Clicking Cancel on an auto-reconnect put the view into the phase that means a connection is being
  prepared.** Three things on screen read that literally, all of them at once.
- **The phase stepper lit its first segment**, so beside a status line reading "Closing the embedded
  Remote Desktop session." the stepper showed a connection starting.
- **A second Cancel button took the place of the first.** The reconnect one disappears on the click
  and the connect one appears, and both carry the same label, so the click looked like it had done
  nothing at all.
- **The connect watchdog was armed.** Had the attempt already in flight neither finished nor failed
  before it expired, the watchdog would have raised a reconnect prompt on a session the user had just
  asked to abandon.
- **The two cancellations now say the same thing.** Cancelling an in-progress connection had always
  set no phase; cancelling a reconnection now does the same. The status line, which was briefly
  overwritten with "Preparing the embedded Remote Desktop session." before settling on the closing
  message, no longer flickers.
- What is checked from now on is not the name of the phase but that both cancellations agree, and
  that whatever they agree on does not read as a connection in progress.

## 2026-08-21: two settings refused to save and would not say why

- **Saving is refused when any validated setting is out of range, but the banner and the tab badges
  are counted from a separate list.** Two settings were on no list, so entering a bad value in them
  refused the save with no banner, no tab badge and no field error. Pressing Save simply did nothing.
- The two were the update check interval, on the General tab, and the RDP keep-alive interval.
- **Four more were counted on the Advanced badge although their fields are on the RDP tab**, so the
  badge sent the user to the wrong tab to find the field at fault. The RDP tab had no badge at all.
- **The RDP tab now has its own badge**, the four settings are counted there, and the two that were
  counted nowhere are counted where their fields are.
- A check now reads each setting's tab from the window markup instead of trusting a second list, so a
  setting counted on the wrong tab, or on none, fails rather than shipping. It is what found the four
  that had been on the wrong badge all along.
- The tests that expected the Advanced badge for those four had recorded the defect rather than the
  intent. They are corrected, and each now names the badge that must light and asserts no other does.

## 2026-08-21: connecting a whole folder skipped the Windows Hello prompt

- **Right-clicking a folder and choosing Connect all did not ask for Windows Hello**, even with the
  setting turned on. Stored credentials were resolved and used without the verification the user had
  configured.
- **The gate was in the two entry points, and this menu used neither.** It called plan preparation
  directly, which is where stored credentials are resolved, so it arrived past the gate rather than
  through it. The omission dates from the gate's introduction rather than from a later change.
- **The gate now lives inside plan preparation**, immediately above the credential resolution it
  protects, which is the one place every bulk connect passes through. A caller cannot reach the
  credentials without passing it, rather than being trusted to call it first.
- Single-server connect is unaffected and keeps its own gate. The shared grace window still means one
  prompt per batch, and none at all when the setting is off.
- Two checks now hold this in place: the gate must sit above credential resolution in plan
  preparation, and plan preparation must remain the only route to bulk credential resolution.

## 2026-08-21: one dropped session, two different products, same sentence on screen

- **The client reports a failed reconnection under either of two codes**, and the decoder resolves
  both to one message. The retry policy read a separate list that contained one of them and not the
  other.
- **So the same drop behaved two ways.** Under one code the client kept reconnecting, up to twenty
  attempts, beneath a blue notice. Under the other the session was torn down on the first bounce
  beneath a red error. The sentence shown was word for word identical, and the support log recorded
  the same symbolic name for both.
- **The veto that did the tearing down runs while the client is already reconnecting**, so for a code
  that means a reconnection failed, cancelling on the first bounce killed the very attempt that was
  in progress.
- **Codes that say the same thing now have to be treated the same way by the retry policy**, checked
  by sweeping the decoder rather than by a second hand-written list. This is the severity half of the
  check already covering which button the overlay pre-focuses.

## 2026-08-21: the settings screen refused a watchdog setting the rest of the application accepts

- **Zero disables the RDP connect watchdog.** The watchdog itself treats it that way and the
  settings schema explicitly allows it, but the settings screen declared its own range starting at
  five seconds and rejected it.
- **So a configuration with the watchdog disabled opened with an error on a field that was set
  correctly**, and blocked saving anything else on that screen until it was changed. The watchdog
  could not be turned off from the interface at all.
- **The screen now takes its bounds from the same policy the watchdog reads**, rather than writing
  the numbers out a third time, so the three answers are one answer whatever the bounds become.
- The validation message says so in both languages, and the error range now reads "zero or between".

## 2026-08-21: opening a local shell's settings and saving turned its elevation off

- **A profile stores elevation twice**: the mode, and a legacy flag that predates it. The launcher
  reconciles the two, treating the flag as elevation when the mode says nothing. The dialog shows
  only the mode, and read the stored one rather than the reconciled one.
- **So a profile written before the mode existed displayed None**, even though it elevates, and
  saving wrote that None back over it. Opening the settings of such a shell and pressing save,
  changing nothing, took its elevation away.
- **The dialog now seeds itself from the same reconciliation the launcher uses.** Saving also
  settles the profile onto the modern field, so it stops depending on the legacy flag at all.
- Turning elevation off in the dialog still turns it off. The legacy flag cannot survive that
  change and reinstate what was just removed, which is asserted rather than assumed.

## 2026-08-21: editing a server quietly deleted the parts of it the dialog does not show

- **The dialog composes a fresh profile and the caller assigns it over the stored record.** A field
  the dialog does not write is therefore not left alone: it is replaced by the default. Four were
  being lost on every edit.
- **A Citrix profile lost its launch command line**, which is what the Citrix launcher reads in
  order to start the published application at all. Editing anything else about that profile, even
  its display name, broke it.
- **A profile lost its position** in the gateway overview, so it jumped after an edit. That value
  comes from the legacy migration, and the RDP importer already knew to preserve it. The dialog was
  the one surface that did not.
- **The tunnels panel collapsed**, and **any setting written by a newer version of the application
  was discarded**, because the profile carries unknown fields forward and the dialog's projection
  did not.
- **What the dialog does not edit is now carried over from the profile it was opened on**, taken
  from a faithful clone so the copied data is detached from the record it came from. The identity is
  deliberately not carried: every caller assigns it afterwards, and inheriting it on a duplicate
  would produce two profiles claiming to be the same record.
- Composing a new profile inherits nothing, which is asserted rather than assumed.

## 2026-08-20: the reconnect overlay named a different cause than its own message

- **The overlay prints a symbolic cause beside the message, and the two were resolved separately.**
  The message came from both disconnect codes; the symbolic name came from the primary one alone. A
  gateway timeout was therefore labelled `RDP_SOCKET_CLOSED`, because a socket close is what the
  primary code reports when a gateway is what actually refused the session.
- **The extended code was not shown at all.** The session event log has carried both numbers since
  the codes were corrected, but the overlay, which is what people screenshot, carried one. When the
  message came from the extended code, the number beside it was not the number it came from.
- **Both now come from one resolution**, and the overlay prints both numbers. An extended code that
  decodes to nothing is printed too: it is the only specific thing anyone has to go on.
- Nothing changes for a disconnect with no extended code. The two forms are asserted to be
  indistinguishable there, because that case is the whole of the previous behaviour.

## 2026-08-20: a failed reconnection told you to go edit your profile

- **The reconnect overlay pre-focused "Edit profile" for disconnect code 4360.** That was decided
  when 4360 was believed to mean a resolution-change timeout, which points straight at the profile's
  display settings. It actually means the client failed to reconnect to the session, and nothing in
  the profile is at fault for that. The useful first move is to reconnect, which is what the overlay
  now offers.
- **The proof that the old belief was wrong was already sitting in the code.** 3592 carries the
  identical message and was never in the remediation list, so one disconnect offered two different
  first actions depending on which of its two codes arrived.
- **Codes that say the same thing now have to offer the same first action**, checked by sweeping the
  decoder rather than by a second hand-written list. The two lists that disagreed were each
  self-consistent, which is why the suite was green either way.
- Nothing else moved: severity, and therefore the auto-reconnect veto, is unchanged.

## 2026-08-20: a disconnect was named one thing on screen and another in the log

- **The two consumers of a disconnect composed the same two decoders in opposite orders.** The
  on-screen diagnostic took the extended reason first, the persisted session event took the primary
  one. For a disconnect where both decode, they named different causes: on reason 2308 with extended
  768 the overlay said the credentials were not accepted while the log recorded a socket close.
- **What that cost.** A support engineer correlating a user's screenshot against the event log read
  two answers for one event.
- **A locked-out account was announced as a password to re-check.** Because the extended code won on
  the overlay, a generic credential rejection overwrote the primary code that says which account
  state caused it - locked out, expired, or password expired.
- **Both now resolve through one place.** The extended code wins, because it is what the server said
  about the attempt, except against a primary code naming a specific account state: those two answers
  agree, and the specific one is worth more.
- **The account-state set is three codes and is deliberately not the authentication arm of the
  severity table.** That table answers whether a code needs credential action, which is a different
  question. In particular 2567, user not found, stays out: an extended code saying the server refused
  the principal rights contradicts a primary code saying the account does not exist, and preferring
  the primary there would turn a hedged message into a specific and false one.
- The disconnect record now carries both numeric codes, because the key is resolved from both and a
  reader given only the primary number could no longer re-derive it.
- Severity is untouched and asserted to be: it drives the auto-reconnect veto, which is a different
  decision from what the message says.

## 2026-08-20: a cancelled RDP reconnection silenced the next real drop

- **Cancelling an auto-reconnect raises a flag so the disconnect it causes arrives without an
  overlay.** But the client keeps an attempt already in flight, and that attempt can still succeed -
  so the disconnect never happens and the flag is never cleared.
- **The flag then outlives the race for the rest of the session.** The next genuine drop was read as
  a user disconnect: no reconnect overlay, and a health dot painted as if the user had asked for it.
  A session dying in silence.
- **The reconnect path now undoes both things the cancel set up.** It clears the flag, and it tells
  the connection state machine the session came back - which it could not say before, because there
  was no edge from disconnecting to connected. The view already declared itself connected on that
  path, so everything counting live sessions from the machine stopped seeing the session.
- The new edge is narrow, and the narrowness is asserted: a failed session still cannot become
  connected without being reconnected from the start.

## 2026-08-20: the embedded-session limit was bypassable without bound

- **The limit was counted over one window's tabs.** Detaching a session removes it from that
  collection while its host control stays alive, so detaching reset the count as far as the limit was
  concerned. Detach, open more, detach again, and the limit is passed without bound - each of those
  sessions still an ActiveX or WebView2 surface the machine is paying for.
- **The census now spans both places, and reads them rather than registering them.** A registry has
  to be told about every detach, reattach and close; one missed unregistration would leave a session
  counted forever and lock the user out of opening new ones, which is worse than the bug being fixed.
- **The count is distinct**, because reattaching puts a session back in the tab collection before the
  floating window closes and it is briefly in both.
- The window service is a required dependency rather than an optional one, so a caller that forgets
  it fails to compile instead of silently counting nothing.

## 2026-08-20: the sidebar status dot and its tooltip described different things

- **The dot is coloured from the session state when there is one and from health reachability
  otherwise. Its tooltip described reachability unconditionally.** A connected or failed row showed a
  dot meaning one thing and a tooltip saying another.
- **The spoken row name had already been corrected to follow the dot**, so the visible tooltip was
  the last surface disagreeing with both: assistive technology was told the truth while the tooltip a
  sighted user hovers was not.
- **The branch is now one decision instead of three copies of it.** What each surface renders still
  differs on purpose - a tooltip has room for the longer explanation, a spoken name does not - which
  is why the shared thing is the decision and not the text.

## 2026-08-20: the SFTP browser offered a download that would transfer nothing

- **Selecting only directories still showed Download.** The action opened a folder picker, took a
  destination from the user, and then moved no bytes: the transfer accepts regular files only, so
  every selected entry was skipped.
- **The offer and the outcome are now one decision.** A directory-only selection, an empty one, and a
  selection of unsupported entries no longer arm the picker.
- **A mixed selection still offers the action**, because the file in it does transfer. The
  end-of-transfer message reports what was skipped.
- No regression for FTP: an entry whose kind cannot be classified was already skipped by the
  transfer, so hiding the action for a selection of those hides an action that would have moved
  nothing.

## 2026-08-20: X11 forwarding and compression said the right thing, and nothing held it true

- **The in-process transport cannot honour either setting and says so; PuTTY and Plink carry them as
  command line flags and therefore stay silent.** Those are two halves of one promise, and nothing
  connected them.
- **Every launcher test built its command line with both settings switched off**, so the X11 flag was
  asserted for neither launcher and the compression flag only incidentally for one. Dropping a flag
  left the user with no forwarding and no notice, while the suite stayed green and the capability
  tests vouched for the silence.
- **The claim is now derived rather than restated**: a path allowed to stay silent has to be a path
  whose launcher passes the flags, each flag has to follow its own setting, and a forwarding-capable
  transport added later with no launcher fails rather than inheriting silence.
- No behaviour changed. Neither forcing Plink when a setting is requested nor implementing the
  channels in-process is available: the in-process library offers neither, which is the same kind of
  third-party limit already declared for the FTPS data channel.

## 2026-08-20: typing into a dropped SSH session threw instead of dropping the keystroke

- **The session raises an error once disposed and once its stream is gone**, and the socket raises
  its own once the connection is really down. Terminal input arrives from a message handler whose
  only guard was for a malformed payload, so typing after a drop took the exception out of the
  handler.
- **The same view already tolerated this everywhere else.** The local terminal survives a dead
  process and the resize path survives a dead session; the SSH write was the one that did not, for
  the same keystroke.
- **Tolerated is not swallowed.** The named transport failures are dropped and logged; an argument or
  reference fault is a defect and keeps travelling, which is asserted rather than assumed.
- Nothing about the payload is logged, not its content and not its length: terminal input is exactly
  where a password may be.

## 2026-08-20: an imported profile's host was never validated

- **The import validator's stated job is the fields that cross the untrusted boundary.** It checked
  ten ports, the identity mode and the connection type. The remote host was not among them, so an
  imported profile could carry anything there and it was stored unread.
- **And the domain check approved a different string from the one the caller kept.** It trims
  whitespace and strips a leading wildcard or dot before deciding, so given a wildcard host it
  approved the bare domain and the caller went on using the wildcard, which is not a host at all.
- **What is kept is now what passed.** An absent host stays absent, because a local shell has no
  remote server. An IP literal is accepted separately and kept exactly as written, so an address
  never comes back in a different notation and an IPv6 host is not refused.
- A profile whose host cannot be approved is reported by name through the existing import failure
  list rather than stored.

## 2026-08-20: copying a gateway changed how it authenticates

- **The passphrase field raises a presence flag from its setter, on every assignment including a null
  one.** Both places that copy a gateway did it field by field, so every copy raised the flag - and
  that flag is what the legacy credential mapping is derived from. A gateway using that mapping
  produced a copy that did not.
- **Three connect paths read the derivation** to decide whether the stored password is offered as the
  key passphrase, so a copy authenticated differently from the gateway it was copied from.
- **Nothing reached those paths, and only by accident.** Every published settings object is laundered
  through a serialization round trip that ignores nulls, which scrubs the fabricated flag on the way
  out. The round trip this project removed for profiles was the only thing protecting gateways from
  the very defect that work was about, and nothing asserted it.
- Both copies now use a primitive that touches no setter, and clearing a secret goes through the
  backing field, because removing a secret says nothing about whether the source declared the field.
- The convention guard is extended to gateways with each site carrying its own obligation: the
  settings copy must keep the gateway whole, the import reconciler must drop the secrets.

## 2026-08-20: closing a window full of live sessions asked nothing

- **A session's status is a token, and thirteen places were writing sentences into it.** The value
  is parsed back into a connection state to decide whether a session counts as live. Localized text
  does not parse, so those sessions counted as zero.
- **What that cost.** Closing a tab, closing a window and quitting all ask for confirmation only
  when at least one session is live. For SSH, SFTP, VNC, split panes, palette connections and
  ad-hoc reconnections, none was ever counted, so none of the three ever asked.
- **It was not a translation problem.** The value written for a connected session was the message
  template, whose English text is "Connected to: {0}". The field held that literally, placeholder
  and all, in every language. Two surfaces displayed the status without a converter, so they showed
  the placeholder too.
- **The tokens now come from one place**, which also records that two of them, connecting and
  reconnecting, are display-only: no connection state carries those names, so a pane still being
  established is deliberately not counted as live.
- **The two surfaces that showed the raw value now go through the same converter** the session
  panes already used.
- A guard fails if any code writes localized text into a session status again, with one named
  exception: a tool pane is not a session and must not be counted as one.

## 2026-08-20: the transport option stops claiming, in code, what it cannot do

- **The setting's own contract said it disabled UDP transport.** It does not, and no application
  can: the Remote Desktop client offers no way to turn UDP off, and only the `fClientDisableUDP`
  machine policy does. What the setting removes is the probe, which is the thing that times out
  behind a firewall that drops UDP.
- The label a user reads was corrected earlier and already describes the mechanism. What survived
  was the claim in the code: the option's own documentation comment, two comments at the sites that
  write the settings, and an architecture heading calling it a TCP-only mode.
- **The question of whether Heimdall owes a real TCP-only capability is answered: it does not.**
  Reading the machine policy and refusing to connect when it is unset would turn a preference into
  an outage, for a connection that works.
- A guard now fails if any source under the RDP project claims to force TCP again, because this is
  a claim that already outlived its truth once.

## 2026-08-20: three RDP disconnect codes were telling users the wrong thing

- **A server demanding Network Level Authentication was reported as a data decompression error**,
  with advice to disable bitmap caching. Code 2825 means the remote computer requires NLA and this
  connection is not using it. The overlay was already offering "Edit profile" as the primary action
  for that code, which was right; only the explanation was wrong. Decompression failures are 3080,
  which is unchanged.
- **A connection time-out was reported as an internal client error**, with advice to restart
  Heimdall. Code 1796 is a time-out. The probable origin of that label is worth recording: the
  client's own decoder answers "an internal error has occurred" for every code it does not know, so
  reading a meaning off it produces exactly this mistake. The real internal-error code is 1032,
  which Heimdall does not map, and which Microsoft's own sources disagree about.
- **A failed reconnection was reported as a display resolution problem**, with advice to disable
  dynamic resolution. Code 4360 means reconnecting to the session failed, and it shares that meaning
  with 3592, which was not mapped at all and now is.
- **Three more messages said more than the code supports.** The remote computer ending a session
  named an administrator as the cause, where an administrator action, a failure while the connection
  was being established, and a network interruption all produce it. A security-data error advised
  checking NLA support, which is a different code. An unexpected authentication certificate was
  described as one that could not be verified, and as a warning rather than the termination it is.
- **Every label was read from the client's own interface reference and from the strings the installed
  client returns**, rather than transcribed. A new guard walks the whole table and fails if any label
  it produces resolves to nothing in either language, which is what a mistyped key would do.
- Severity and overlay actions are deliberately unchanged. Making a time-out retryable, for
  instance, would change whether the client reconnects on its own, which is a decision about
  behaviour rather than about wording.

## 2026-08-20: the RDP auto-reconnect events were never delivered

- **Two event handlers were declared on the dispatch ids of unrelated events.** The control's
  auto-reconnect notifications carry ids 17 and 33; Heimdall declared its handlers as 22 and 23,
  which are the logon-error and focus-released events. The event interface is a dispatch interface,
  so this is not a compile error and not a run-time exception. The control dispatched its own
  auto-reconnect notifications to ids no member carried and got nothing back; it dispatched logon
  errors and focus changes into these two handlers, where the argument lists did not match; and the
  failure travelled back to a caller that discards it. Neither handler had ever run, and nothing
  anywhere recorded that.
- **The verdict handed back was a boolean, and inverted once it reached the control.** The control
  reads an integer state where zero means keep reconnecting and one means stop. Asking to stop wrote
  zero, which asks it to continue; asking to continue wrote one, which would have stopped it at the
  first attempt. Correcting only the dispatch ids would therefore have turned a handler that never
  ran into one that did the opposite of what it says.
- **This is what the cancel path depended on.** Every reason Heimdall refuses to reconnect - a
  refused credential exchange, a licensing failure, a gateway that went away, the user pressing
  cancel - was routed to the control through that handler. The entry below dated 2026-08-19
  describes classifying those reasons correctly; that work was right, and it had no effect while the
  handler it feeds was unreachable. It takes effect now.
- **The two ids have to be right together.** The state a reconnection sets up is only cleared by the
  second handler, so correcting the first alone would leave a session that reconnected successfully
  presented as still reconnecting.
- **The declarations are now pinned against the control's own type library**, member by member,
  with the parameter counts and the numbering of the states the verdict carries. A wrong parameter
  count fails exactly as silently as a wrong id, so both are compared. The reason this defect
  survived is that nothing in the product could observe it, and nothing in the test suite was
  reading the one artifact that describes the truth.
- **The attempt counter shown during a reconnection was reading the compiled-in cap** rather than
  the one the control was configured with, so a profile that raises or lowers it would have shown an
  attempt number past its own ceiling. That display had never been reachable before this change.
- Not yet validated against a live drop: the handler now runs code that has never run in production,
  including work marshalled back to the UI thread from inside a COM callback, and a status surface
  that has never been rendered.

## 2026-08-19: a refused credential exchange no longer looks transient to RDP

- **The veto on the control's own auto-reconnect ignored three extended disconnect reasons.** When
  MsTscAx reports why it dropped, Heimdall classifies the extended reason and vetoes the control's
  automatic reconnect for anything that is not transient. Reasons outside the recognised set fell
  through to the high-level reason alone, and the high-level reasons that accompany a reconnect
  bounce are exactly the ones Heimdall calls transient, so the veto could not fire.
- **The sharpest of the three is a refused credential exchange.** Extended reason 768 is raised by
  the client's own security layer when the credential exchange fails. It was unmapped, so the veto
  let the control keep reconnecting while the credentials were being refused. The bound is the
  control's own retry cap of 20 attempts, which is above a typical account lockout threshold rather
  than below it.
- **The other two are licensing failures.** The licensing block runs from 256 to 267, but the range
  test stopped at 265, so a machine not licensed for remote connections, and a failure to create the
  license store, were both treated as unclassified.
- **The user-facing message was wrong in the same cases**, and misleadingly so: a credential refusal
  arriving with a socket-closed high-level reason was reported as a closed socket.
- **The reason codes were read from the MsTscAx type library rather than transcribed.** The audit
  recommendation named two of them wrongly, one being a name that belongs to the wire-protocol error
  table at a different value. The names used here are the ones the type library actually declares:
  license no remote connections at 266, license store creation access denied at 267, and invalid
  credentials at 768.
- Known and accepted: the message decoder gives an extended reason precedence over the high-level
  one, so mapping 768 lets it mask a more specific high-level message such as an expired password.
  That precedence already applied to the four extended credential reasons decoded before this
  change; it is widened, not introduced.

## 2026-08-19: the last three profile copies stop going through JSON

- **Importing a legacy multi-monitor RDP profile silently turned multi-monitor off.** The importer
  makes a defensive copy of each parsed candidate. That copy was a JSON round trip, which raised the
  resolution-mode presence flag even though the imported document had never declared the field.
  Saving then skipped the legacy migration, and rewrote the profile as fit-window, single monitor.
- **Duplicating a server, and reconnecting an ad-hoc session, dropped the legacy SSH credential
  mapping.** A profile carrying a key path and a stored password but no passphrase field offers the
  password as the key passphrase. The round trip raised the passphrase presence flag on the copy, so
  the copy stopped offering it: the duplicate failed to authenticate where the original succeeded.
  Nothing repairs this for an ad-hoc reconnect, whose copy is never persisted.
- **All three now use the same primitive as the RDP and split paths.** No production code copies a
  profile through a JSON round trip any more, and a convention guard fails with file and line if one
  reappears, or if any of the five complete-copy call sites stops routing through the primitive.
- **Correction to the entry below: there are four presence flags, not three, and the round trip
  fabricates three of them.** The fourth is the RDP resolution mode. The primitive was already
  correct on it, since a memberwise copy carries it and no setter is used; only the count was wrong.
  Measured: a source declaring none of the optional fields comes back from a round trip claiming the
  WinRM port, the key passphrase and the resolution mode. Only the SSH port survives faithfully.

## 2026-08-18: one way to copy a server profile, instead of two that had drifted

- **Falling back from multi-monitor no longer loses the session logging override.** When the
  requested layout cannot be honoured, the session runs on a copy of the profile carrying coerced
  display settings. That copy was a hand-written list of assignments which had dropped the logging
  override, so falling back silently returned the profile's logging choice to the global default.
- **Two such lists existed and had drifted in opposite directions.** The RDP one also dropped the
  vault entry name and the whole WinRM group; the split one dropped the JSON extension data. Both
  now go through a single primitive on the profile type itself.
- **The primitive is a memberwise copy, not a list of assignments.** The type is sealed, so a
  memberwise copy carries every backing field and every member added later, without a list that
  drifts again. Every mutable reference is then deep-copied: the monitor array, the post-connect
  steps with their own parameter dictionaries, and the extension data.
- **It uses no property setter while copying, and that is the point.** Three properties raise a
  presence flag on assignment, including of null, so copying through them fabricated presence the
  source never had - which silently flipped a legacy profile out of using its password as the key
  passphrase. The RDP list did exactly that; it was latent because only the RDP path used it.
- **A JSON round trip was measured and rejected as the primitive**: it flips two of the three
  presence flags, keeping only the SSH port, whose serialized form is omitted when absent.
- Three other places still copy a profile by JSON round trip - importing profiles, reconnecting an
  ad-hoc session, and duplicating servers in bulk. They are unchanged here and migrate next.

## 2026-08-18: no SSH username, no password written to disk

- **The case measured in the entry below is now refused instead of tolerated.** A profile with no
  username left the password file on disk for the whole session, because the launcher waits for a
  login name and writes nothing, so nothing ever proved it had read the file.
- **Heimdall now declines that connection before anything is materialised**: before the password
  dialog, before any host-key probe or trust mutation, before the launcher is identified, and before
  the file exists. The message names what to do - set the SSH username, or connect with a key.
- **The refusal is limited to connections that would put a password on disk**: a stored password,
  with or without a key, or neither password nor key, since that path goes on to ask for one. A
  profile that authenticates with a key and no password is untouched, and nothing about key-only
  connections is claimed here.
- A username that is present but malformed keeps its own existing message; this is about a missing
  name, not a rejected one.
- Whitespace counts as absent, because the launcher would receive a bare host either way.

## 2026-08-18: what the early password-file deletion actually covers, measured

- **The entries below claimed that a session which connects and then stays silent produces no first
  byte. Measured against a live server, that is wrong.** With a username configured, the launcher
  writes `Using username "..."` to stderr as soon as it starts, even when the remote command only
  sleeps and the session says nothing further. Driving the real connection path against an OpenSSH
  9.6p1 target with a forced `sleep 600`, the password file is deleted 93 ms after the connection
  returns, while the process is still running and process exit has not fired, exactly once.
- **The real remaining case is a profile with no configured username.** The launcher then waits for
  a login name and writes nothing at all - zero bytes on either stream after three seconds, process
  still alive - so the password file survives until the process exits, as it did before.
- Closing that would mean refusing to write the secret before a username is known, or obtaining one
  first. Both change what the product does, so neither is done here.
- No test carries this: it needs a live SSH server, and the blocking lane has none. The measurement
  is recorded, not automated.

## 2026-08-18: an absolute path does not identify the launcher, so the handle names it

- **The entry below claimed too much and this corrects it.** It said that for an absolute path the
  pinned file and the launched file are the same. They are not. An open handle pins the file, not the
  directories named on the way to it, so a junction in the path can be repointed while the handle is
  held and the identical absolute string then reaches a different executable. Reproduced with a
  pinned attested plink under `...\current\plink.exe`: repointing `current` and launching the same
  string ran another image. `Path.GetFullPath` does not help.
- **The attested lease now carries the path taken from the handle itself**, with every reparse point
  already followed, and that is the path the launcher is started on. Measured: that form starts the
  image, and starts the attested one even after the junction has been repointed.
- **If the final path cannot be resolved, nothing is attested.** The connection still proceeds on the
  configured path and the password file waits for process exit, as before.
- The silent-session limit is unchanged and still open.

## 2026-08-18: the measured-launcher check now describes the image that actually runs

- **The entry below identified the right bytes at the wrong moment.** It hashed the launcher and then
  let the handler wait on an interactive password dialog before starting it. That wait is unbounded,
  and an update landing in it would have handed an unmeasured build the previous verdict.
- **The password is resolved first, dialog included.** Nothing is identified and nothing is written to
  disk while a modal can hold the thread.
- **The executable is then opened once, hashed from that same handle, and kept open** with sharing
  that denies writes and deletion until the launch has been issued. Measured on a temporary copy: the
  image still starts while that pin is held, and both replacing it and writing to it are refused. The
  pin is released as soon as the launch returns, so a later update is not blocked for the session.
- **If the pin cannot be taken - an unknown build, an unreadable path, a file already held writable
  elsewhere, any failure - the connection still proceeds** and the password file simply waits for
  process exit, as it did before any of this.
- The silent-session limit is unchanged and still open.

## 2026-08-18: the early password-file deletion now applies only to a measured launcher

- **The entry below promised more than it delivered, and this narrows it.** The first byte written
  by PuTTY 0.83 proves that build already read its `-pwfile`. Heimdall let the user point `PlinkPath`
  at any executable and applied that conclusion to all of them. A different build may print before it
  reads the file, and deleting then would break the authentication.
- **The launcher is now identified by the SHA-256 of its bytes**, checked before the password file is
  created, against the measured build shipped with the application. Anything else - an unknown build,
  an unreadable path, any failure - keeps the deletion on the process-exit path. Nothing is trusted on
  a file name, a directory, a version resource or a string printed by `-V`.
- **This is not a defence against a hostile binary.** Heimdall hands the password to whatever it was
  pointed at. The check decides whether a measured timing conclusion applies to what is running.
- **One gate frees the file.** The launch-failure and cancellation paths dispose the session, which
  can raise process exit, and then release; both arrive at the same gate, so the deletion runs once.
- The silent-session limit from the entry below is unchanged and still open.

## 2026-08-18: the SSH password file no longer outlives the handshake

- **The plink password file is deleted as soon as plink proves it read it.** It used to survive
  until the session ended, so a secret needed only for the handshake could sit on disk for hours.
  The proof is the first byte plink writes: in PuTTY 0.83 the file is read and closed while the
  command line is parsed, before any network activity, so any output at all comes after the read.
- **This is a proof, not a timer.** A delay would only show that time passed, and process start does
  not even show that the child finished parsing its arguments.
- **The exposure is reduced, not eliminated, and the finding stays open.** A session that connects
  and then stays silent emits no first byte, so its file still waits for process exit. Closing that
  gap needs a signal that survives a silent session; the one plink offers is `-v`, which would
  change what the user sees in the terminal.
- Process exit stays wired as a backstop, the deletion runs exactly once whichever signal arrives
  first, and a launch that fails or is cancelled still deletes the file immediately.

## 2026-08-18: the embedded editor stops rewriting local files it only meant to save

- **Saving a local file no longer changes its encoding.** The editor read local files with
  `File.ReadAllTextAsync` and wrote them back with `File.WriteAllTextAsync`, which always emits UTF-8
  without a byte order mark. Saving a UTF-16 file therefore rewrote every byte of it, and a UTF-8
  file lost its mark, while the text on screen was unchanged. The encoding and the exact mark
  observed when the file is opened are now kept and written back, so a save that changes nothing
  produces the same bytes.
- **This was the half of the defect that stayed open.** The same round trip through the remote
  editor was fixed on 2026-08-10; the local file browser's "edit in embedded editor" action went
  through a different code path that was never converted. Both now share one codec.
- **A file that is neither mark-carrying nor valid UTF-8 is now reported instead of transcoded.**
  Opening a legacy single-byte file used to silently reinterpret its bytes; it now fails to open,
  says so, and leaves the file untouched. Refusing to open is the safe direction for a defect about
  silent corruption, and it is a visible change for anyone who was editing such files.
- A path the editor never opened, or one whose load failed, is still written as UTF-8 without a
  mark, so nothing changes for callers that never obtained a document.

## 2026-08-18: restoring the previous session is no longer the shell's job

- **Launch-time session restore moved out of the main shell into a dedicated coordinator.** Loading the
  snapshot, asking which sessions to reopen, reopening them and then consuming the snapshot file were
  seventy lines inlined in the shell, reachable only by starting the whole application, and therefore
  covered by nothing.
- **Two rules that were never written down are now enforced and tested.** A snapshot the user answered
  for is consumed exactly once, so declining it does not leave the same sessions to be offered again at
  the next launch; a snapshot the user never got to answer for - because the dialog failed or was
  dismissed - is kept. And one server that cannot be reopened no longer cancels the sessions queued
  behind it in the snapshot.
- **The shell can no longer reach the snapshot file at all.** It receives the coordinator and hands it
  the live server inventory; reading and deleting the file are now the coordinator's alone.
- **Measured**: the shell's file goes from 1059 lines to 987. Its constructor still takes 23
  parameters, because one dependency left and one arrived; the gain here is the behaviour that moved
  out, not the count. The decomposition is still in progress.

> **Correction (2026-08-18).** "Consumed exactly once, so declining it does not leave the same
> sessions to be offered again at the next launch" promised more than the code delivers, and is left
> above rather than rewritten because the overstatement is part of the record. What is actually
> guaranteed is that a single deletion is *attempted* once the user has answered. The snapshot
> service reports a delete it could not perform - a locked or unwritable file - as an ordinary
> completion, and a cancellation or a process exit between the replay and the delete leaves the file
> behind, so the same sessions can be offered again and reopened a second time. Detecting that would
> need a durable record of the replay, which does not exist. A second defect shipped with the entry
> above: a cancellation raised by the reopen itself was caught by the handler meant for ordinary
> per-session failures, so a cancelled restore carried on through the remaining sessions, deleted
> the snapshot and could report a partial-restore warning. Cancellation now propagates, stops the
> replay, attempts no deletion and is never reported as a shortfall.

## 2026-08-18: the shell no longer carries the tunnelling services

- **The tunnels view model is built by a factory that owns its collaborators.** The tunnel manager, the
  connection state machine and the host-key verifier were parameters of the main shell for one reason
  only: to be handed straight to the tunnels view model. The shell named three services it never spoke
  to, and every test that built a shell had to supply them.
- **The factory takes its owner as an argument**, not as a dependency, because the tunnels view model
  needs the shell and the shell exposes the tunnels view model; registering it directly would close a
  cycle in the container. This is the same shape already used for the command palette.
- **The old public constructor of the tunnels view model is now internal**, so the factory is the single
  composition path and a future caller cannot assemble the collaborators itself and bypass it.
- **Measured**: the shell's constructor goes from 25 parameters to 23. This is part of an ongoing
  decomposition; the file is still large and further responsibilities remain to be moved out.

## 2026-08-17: a failed migration no longer leaves half of itself behind

- **Importing a legacy installation now commits settings and servers as one unit** (UXG-011). The two
  files were written in sequence, and the import reported the settings step as done the moment it
  finished. A failure on the servers step therefore returned "migration failed" while settings were
  already durably replaced, the running application had already been told about the new values, and the
  result still claimed the settings had been imported.
- **Nothing is published until both writes are durable.** On failure the runtime configuration and its
  change notification are untouched, because neither ever happened, and both files are put back to the
  exact bytes they had, or deleted again if they did not exist beforehand. Restoration writes the
  captured bytes rather than a re-serialisation of them: the existing atomic writer takes a string and
  so carries no byte-identity contract, which a restoration needs directly.
- **If a restoration itself fails**, the other is still attempted and the error says recovery was
  incomplete instead of claiming the previous state was put back.
- **An empty legacy inventory now empties a populated one.** It was previously treated as "nothing to
  do", which silently kept servers the migration was supposed to replace.
- **A settings change notification no longer stops at the first subscriber that throws.** Each
  subscriber receives its own copy, so one that modifies what it was given cannot corrupt the next, and
  a failing subscriber is logged and skipped rather than turning a completed write into a failure.
- **Limit, stated plainly**: this is atomicity against failures handled inside the process. There is no
  journal or recovery protocol, so a system crash between the two file replacements is not covered.

## 2026-08-17: an entry nobody can classify is no longer treated as a file

- **An indeterminate remote type is now explicit** (SFTP-016). When every type test failed, the SFTP
  listing logged the fact and then returned the regular-file kind, so an object nobody could classify
  was transferable like any ordinary file. There is now a distinct kind for it, and the regular-file
  value no longer doubles as "or we could not tell".
- **The unclassifiable kind is the zero value.** An uninitialised value, or a mapper that fell through
  without classifying, now yields the non-transferable kind instead of looking like a plain file. A cast
  from an out-of-range integer is a different case and keeps its own numeric value: it is not converted
  into anything. It is refused because the upload inventory gained a default arm that treats any value it
  does not enumerate as unsupported, and because the SFTP upload guard already refused anything outside
  its known list.
- **FTP was mapping two different situations to "file".** A listing that carries an explicit type
  character this build does not recognise is now unclassifiable, and so is an object type the library
  reports that we cannot interpret. A mode-only permission string such as `rw-r--r--` carries no type
  character at all and is unchanged: it stays a regular file, because reading its first character as a
  type would classify a plain file by whichever permission bit happened to come first.
- **The paths that refuse it, precisely.** The application orchestration excludes it from the
  transferable inventory (upload destinations, download, cross-endpoint paste, duplicate); the transfer
  tree planner refuses it; and the SFTP upload guard refuses it with its typed exception. The upload
  inventory also gained a default arm, so a value it does not enumerate is unsupported rather than
  silently absent from both buckets.
- **What is still not guarded**: `FtpBrowser`'s direct upload API performs no destination-type check at
  all. That has always been true and is equally true for links, pipes, sockets and devices; it is a
  separate defect and this entry does not close it.
- **It is visible.** The listing shows a distinct warning glyph, never the ordinary file icon, and the
  properties dialog names the type.
- **Renaming stays available**, as it does for a pipe: renaming a path moves a name and does not read
  or transfer any content.

## 2026-08-17: a cross-endpoint paste can no longer overwrite what it did not see

- **Pasting between two remote endpoints no longer replaces existing files** (P1). Destination names
  were resolved from the pane's cached listing while the transfer itself used a plain upload, which
  truncates whatever sits at the destination. Anything created since the last refresh was invisible
  to the naming step and was overwritten without a prompt.
- **Every node is now reserved exclusively.** A file is staged and published with a hard link; a
  directory is created with `mkdir` without `-p`. Both fail when the name is taken, and the server
  decides, not a client-side check. The merge tolerance that let a paste continue into an existing
  destination directory is gone: merging is how the collision simply moved one level down.
- **FTP refuses before mutating anything.** It has no commit-time primitive that fails when the
  destination exists, so it does not advertise the capability and the paste stops before any
  directory is created or any byte is sent, rather than pretending to a guarantee it cannot keep.
- **Two different FTP servers are no longer mistaken for one.** The clipboard's endpoint identity was
  derived from a type test on the browser, which stopped matching once the operations-log decorator
  wrapped it: every FTP pane got the same empty key, so a paste between two FTP hosts was routed to
  the same-endpoint path and bypassed the gate entirely. Identity now travels through a seam the
  decorators carry, and an identity that cannot be determined is never treated as a match, so an
  unknown endpoint fails closed on the cross-endpoint path instead of silently overwriting.
- **Listings no longer carry authority.** The destination is read live, but only to pick a free
  name; a listing is stale the moment it returns and no safety decision rests on it.
- **A cut keeps its source unless the move is confirmed.** A collision, a cancellation or an
  unconfirmed outcome all keep the source and the clipboard entry, and Heimdall asks for the
  destination to be reloaded so that what landed becomes visible when the session and the listing are
  still available. A reload that fails never turns an unconfirmed outcome into a success.
- **Limits, stated plainly.** Atomicity is per node, not transactional across a tree, so an
  interrupted paste can leave a partial tree rather than risk a destructive cleanup. Provenance is
  not guaranteed against a malicious actor holding write permission in the same directory. No real
  SFTP server is exercised by the test suite. See `docs/SECURITY.md`.

## 2026-08-17: a server-side copy is the only copy, on every protocol

- **The SFTP copy no longer falls back to a transfer that could overwrite** (SFTP-013). The copy is
  performed by a server-side command over a host-key-pinned exec channel, and that command is what
  makes the no-overwrite contract real: a file is staged then published with a hard link, a directory
  root is reserved with `mkdir` without `-p`, and both fail when the destination already exists.

  When that command could not be used, the copy used to fall back to downloading the file and
  republishing it through a plain rename. A server whose rename silently overwrites the destination
  made that path succeed with no exception and no warning, so the contract the interface documents was
  not honoured there. That fallback is now removed rather than annotated: the copy is refused, with a
  reason of its own, distinct from the FTP refusal because SFTP does have a safe commit and what
  failed was reaching it.

  The attempt now reports a named outcome instead of a boolean, so the caller can tell a decline
  (no pinned context, non-zero exit, internal timeout, host-key rejection) from a transport failure.

- **Cancelling a copy is reported as a cancellation, not as a refusal.** The exec runner tears the
  SSH client down to cancel, which surfaces as an `SshException` rather than a cancellation, so the
  classification now reconciles against the caller's token before deciding. Without that, pressing
  cancel would have been reported as "this server cannot copy safely".

- **The containment guard survived the removal.** Refusing to copy a directory into its own subtree
  was enforced only inside the client-side walk that this change deletes, and a successful server-side
  copy already bypassed it. It is now applied by the caller before any probe and before any command,
  so the check covers every path rather than only the slow one.

  Its oracles moved with it, including the case that a sibling merely sharing a textual prefix
  (`/srv/database` against `/srv/data`) is not inside the source and must still be allowed.

- Documentation reconciled in the same change: `docs/SECURITY.md` described the SFTP copy as a
  best-effort publish that "must not be relied upon", while the FTP refusal added the day before told
  users to switch to SFTP. Both statements are corrected, and `README.md` no longer advertises a
  roundtrip fallback.

## 2026-08-17: FTP no longer offers a copy it cannot make safe

- **Copying on the server is refused over FTP** (SFTP-013). The copy contract is that an existing
  destination is never overwritten. FTP cannot honour it: every publish FluentFTP offers reduces to
  a client-side existence check followed by a plain rename, and RFC 959 says nothing about what a
  rename onto an existing destination does, so a server that silently overwrites is conformant.

  Until now the FTP copy ran through the ordinary upload, whose commit moves an existing
  destination aside, replaces it and reports success. The planner's single pre-check was the only
  thing between a concurrent creation and data loss, so any way that check could miss (a race, a
  stale listing, a server whose existence probe false-negatives) became a silently destroyed file.
  `FtpBrowser.CopyAsync` now always refuses, with a localized reason pointing at SFTP, whose
  `SSH_FXP_RENAME` is specified to fail when the target exists.

  Refusing was chosen over mirroring the SFTP publish on top of a check-then-rename, because that
  would have named a method after a guarantee the protocol does not provide.

  Uploading over FTP is unchanged and still replaces an existing destination when asked: it never
  promised otherwise, and the user chooses replacement explicitly. FTP cut and move also still
  issue a plain rename and may overwrite; that exposure is now documented rather than left implied
  to be safe.

  Corrections to earlier entries that promised more than the code delivered. The 2026-08-03 claim
  that "a copy can no longer overwrite a destination that appeared between check and write" held
  for SFTP only. The 2026-06-29 entry announcing a "no-overwrite `CopyAsync`" with a "recursive
  roundtrip for FTP" was never true of the FTP half. The interface contract, the planner
  documentation, `README.md` and `docs/SECURITY.md` are corrected in this release.

## 2026-08-17: A selected link is no longer followed out of the upload selection

- **An upload root that is a link is refused instead of followed** (SFTP-015). The upload
  planner decided a selected path's type with `Directory.Exists` / `File.Exists`, and both
  follow reparse points. A junction or symbolic link chosen as an upload source was therefore
  walked, and the content of its *target* was uploaded even though that target lies outside the
  selection. A selected file link uploaded the target's bytes the same way.

  Reparse roots are now refused before entering the plan, on the same fail-closed rule already
  applied to reparse points found inside a selected tree: the path joins the skipped-links
  count, the refusal is logged, and nothing is created or transferred remotely. Symbolic links,
  junctions, mount points and other reparse tags are treated alike; no tag-level discrimination
  is introduced. This deliberately reverses the earlier split, under which a link selected as a
  root was accepted and only links found among the children were rejected.

  A source deleted between the existence probe and the classification is unchanged: it stays an
  ignored disappearance and is not counted as a refused link.

  The skipped-links warning described only links "inside the selected upload tree", which is not
  true of a refused root. Both locales now cover links selected as upload sources as well as
  links found inside the selection.

  Two consequences are stated rather than left to be discovered. A reparse point is not only a
  link: Windows sets the same attribute on Files-On-Demand placeholders and deduplicated files,
  so a dehydrated cloud file picked as an upload source is now refused and counted among the
  skipped links. And the local *paste* planner keeps its own root exemption, so a root link is
  still traversed there; that asymmetry is deliberate scope, left to a separate lot rather than
  changed here, and it is now the only place the old root policy survives.

## 2026-08-15: Remote transfer integrity, session closing and window layout (v2026.081501)

The largest release of the cycle: a dependency security update, the remote file
transfer paths reworked so a replacement can no longer damage a destination
silently, a single close-confirmation contract across every way a session can be
closed, and window minimums that stop dialogs from opening larger than the screen.

### Security

- **SSH.NET updated to 2026.0.0** (`0a480cee`). Closes advisory
  GHSA-q939-rpr3-3284, a high-severity issue affecting the 2025.1.0 release that
  shipped in v2026.081000. Consequence worth naming: restoring the v2026.081000
  tag now fails the dependency audit, which is the intended behaviour.
- **`System.Security.Cryptography.ProtectedData` updated to 10.0.11**
  (`b6361cd3`). The package is a direct reference of `Heimdall.Core` and a
  transitive one of eight other projects, so all nine consumer lock files were
  regenerated with it; updating Core's alone fails `restore --locked-mode` with
  `NU1004`.
- **A valid host name can no longer be refused because the machine was busy**
  (`45f89c7f`). Every validation pattern ran on a backtracking engine with a
  250 ms match deadline, and a deadline that elapses was treated as "invalid".
  On a loaded machine that rejects perfectly ordinary input: CI was observed
  refusing `gateway.example.com`. The patterns now run on the non-backtracking
  engine with no deadline at all, which bounds a match by the length of the
  input instead of by how busy the machine is. Injection-shaped values,
  over-long labels and over-long names are refused exactly as before, by not
  matching rather than by running out of time.
- **A Citrix launch token that is not vault-protected is rejected** (`9425fd15`,
  `819982a3`). Plaintext tokens are refused rather than accepted, and tokens
  already persisted are reconciled against the vault state.
- **StoreFront session events are redacted** (`ff4ce12f`).
- **Pageant requests are bounded and their fields validated** (`eeb16399`,
  `1be51780`). A malformed or oversized agent response can no longer drive an
  unbounded read.
- **External RDP artifacts are always cleaned up** (`66089c65`) and the native
  password is reset after disconnect (`0b253ee5`).

### Fixed - remote file transfers (SFTP, FTP)

- **A replacement that cannot be performed safely is refused rather than
  performed badly** (`16978424`). Where the destination could previously be
  swapped for an upload whose permissions did not match, the commit is now
  refused. Related: an upload must land with the exact mode of the file it
  replaces (`710493d0`).
- **A staged upload stays private while it holds content** (`27cc6b72`). The
  temporary file is created empty, tightened to owner-only, and that tightening
  is read back before the first byte is written; a server that ignores the
  request stops the upload instead of receiving the content anyway. The published
  file keeps the destination's own mode, or the server's default when the file is
  new.
- **A privileged replacement preserves the replaced file's extended metadata**
  (`15cf8bf4`). Ownership, mode, timestamps and extended attributes are carried
  across explicitly, and the operation fails closed if they cannot be.
- **FTP now states what it does not preserve** (`dc9b06dd`). Replacing an
  existing file over FTP or FTPS raises a single warning covering both the
  missing atomicity guarantee and the loss of the previous file's owner,
  permissions, timestamps, ACLs, extended attributes and capabilities. The
  warning is raised only after the replacement has actually happened, so a failed
  backup move or a restored commit no longer reports a loss that did not occur.
- **Sudo downloads are streamed** (`8932a282`) instead of being held in memory,
  and inline editor downloads are bounded (`5801cce4`).
- **The inline editor keeps its file's encoding and ownership** (`4d95cf5b`,
  `04c1b1f1`), and a revisioned save is awaited before the editor moves on
  (`6da4a11b`).
- **Remote paste and duplicate go through the transfer coordinator**
  (`ccfd66cb`), the server-side copy fast path can be cancelled (`e77c2381`), and
  a recursive upload plan is built asynchronously and can be cancelled
  (`5e6eea53`).
- **FTP disconnects no longer block the UI** (`9f51c8e6`).

### Fixed - closing sessions

- **Every close path asks the same question** (`3dcf3e40`, `7cfa548a`,
  `e412a5de`, `b18ca9b8`, `4b274ae9`). Closing a tab, closing others, closing to
  the right, closing a split pane and closing the window all run through one
  close-guard contract, so a session with a transfer in flight or an unsaved
  remote editor is no longer torn down without asking. Consent is tied to the
  work that was actually running when the question was asked: work started while
  the prompt was open is re-examined instead of being covered by a stale answer.
- **A grouped close asks once, not once per tab** (`9d0848a3`), the duplicate
  close action is gone (`e77f0b2c`), and exiting with connected sessions is
  confirmed (`5336a617`).
- **Declining a floating window close restores it** (`725f7737`), and duplicate
  tabs for the same session are merged (`674ee695`).

### Fixed - window and toolbar layout

- **Dialogs no longer demand more room than the screen has** (`c8dfd907`,
  `f2850c19`, `9cfe8bd0`, `94f8b014`). Window minimums are held within the
  display's working area. The clamp is reversible, so restoring a window on a
  larger display gives its full declared minimum back, and the declared value is
  captured on first use rather than at opt-in, which previously depended on the
  order of attributes in the layout.
- **The main toolbar wraps as the window narrows** (`b12193cd`).
- **The sidebar keeps its state across fullscreen** (`546006d2`, `a665c502`) and
  honours its action minimum (`80ac28b3`).
- **Restored window bounds are checked against real monitors** (`44f1e63e`).

### Fixed - session tree

- **Keyboard multi-selection** (`33c4b213`, `ee8f8d4e`, `b5dd5de3`) and its
  exposure to assistive technology (`a8810ef7`).
- **Selection survives a refresh of connected servers** (`58c82c1c`), hidden
  selections are purged on collapse (`71a03100`), and native selection is cleared
  after a Ctrl toggle (`e9fe2fc9`).
- **Deleting a filtered group discloses what it will remove** (`e1b3b169`),
  deleted folder metadata is purged (`ba4a5a95`), and expansion state is flushed
  on close (`9c115c2f`).
- **Inline rename commits on focus loss** (`212a3b98`) and a double click on a
  non-server row does nothing (`935d58d3`).

### Fixed - WinRM, SSH and terminals

- **WinRM session materialization is transactional** (`8c23fc0c`) with split
  state isolated and initialized (`d6df9db1`, `d25b1c1e`), exited terminal
  sessions cleaned up (`20ba88e7`) and bootstrap cleaned on a forced close
  (`fbb8df99`).
- **WinRM refuses configurations that cannot work**: an HTTPS gateway assignment
  (`2b3addbd`), an invalid identity mode (`682cde51`), a password bulk without a
  username (`b48b4b22`); implicit TLS ports are resolved (`356d6cea`), the target
  host is canonicalized (`bf137219`) and tunneled endpoints are preflighted
  (`0924dfae`).
- **SSH failure reporting says what actually failed** (`a3cfd921`, `6e50ebab`,
  `95c34b0b`, `59aa34fd`, `8916a2e0`, `80cd619a`, `f503b018`, `4b5b6442`). A
  keyboard-interactive denial is no longer reported as a rejected key, and a port
  substring no longer reads as "port in use".
- **Reusable tunnels are acquired atomically** (`9b2cfe80`), queued reconnect
  ticks are invalidated (`305f0e85`), reconnect attempts are chained
  (`c97ae3bd`), and Plink processes are retained until exit (`ded1246a`).
- **Explicit default ports are preserved** (`260a9263`) and hashed known-hosts
  entries match on custom ports (`7a30b586`).

### Fixed - accessibility, localization and import

- **Duplicate session tabs get distinguishable accessible names** (`3f8e3016`),
  the server accessible name follows the sidebar dot priority (`0e23e440`), and
  global status changes are announced (`882cbba3`).
- **Clipboard transfer statuses and the transfer progress line are localized**
  (`08983ba4`, `abe1dcd8`), the shell status text refreshes on locale change
  (`35dd6d5c`), and 52 orphan locale keys are removed with a prefix guard
  (`f8a571e0`).
- **Legacy profile migration preserves fields, preflights the configuration and
  reports what it skipped** (`d1c4ce08`, `350024ec`, `493e5480`); a declined
  offer is persisted (`0d22ab2e`). Imported connection types are canonicalized
  (`4e6a7862`) and NLA is preserved on RDP import (`bdbb12e4`).

### Fixed - RDP and Citrix display

- **External RDP auto sizing uses physical pixels** (`f60422b9`), so a display
  scaled above 100 % no longer receives a session sized in logical units.
- **Dropped DPI changes are replayed and SmartSizing is stated on every
  resolution choice** (`d7ec559b`).
- **A Citrix session is announced as connected only after the Win32 embedding is
  verified** (`b0448bd3`), with the visible-window baseline captured before the
  launcher starts (`1f56ea7d`).

### Added

- **Cross-cutting close-guard contract** (`src/Heimdall.App/Services/CloseGuard/`)
  with a pane close arbiter, usable by any tool or protocol view without either
  depending on the other.

### Internal

- **Two probe tests no longer measure a port they have released** (`ff8ce89d`,
  `540a817a`). Both obtained a "closed" port by binding a listener and stopping
  it, after which the port belongs to whatever asks for one next; one of them
  was observed reporting a port as reachable for that reason. The port is now
  held, bound and never listened on, for the whole probe, and both tests
  re-assert it is still held after the probe returns.

### Notes

- Test suite: to 9206 blocking tests, 0 skipped. The figure at v2026.081000 was
  not re-measured: restoring that tag now fails the dependency audit because of
  the SSH.NET advisory this release closes, and the audit gate was not bypassed
  to obtain a number.
- Informational lanes are non-blocking. On candidate PR #111, `CIUnstable`
  measured 25 of 26, with `TextDiffSmokeTests.HelpButton_TogglesHelpPanel`
  failing; `RequiresDesktop` measured 104 of 105, with the known session-tree UI
  Automation failure. These are measurements of that run, not guarantees for
  later commits.

## 2026-08-10: Gateway validation failures stop the connection (v2026.081000)

Recorded after the fact from `docs/release-notes/v2026.081000.md`. No test-suite
figure is given: it was not measured at the time and cannot be measured now,
because restoring that tag fails the dependency audit closed by v2026.081501.

### Fixed

- **A profile whose RD Gateway name fails validation no longer falls back to a
  direct connection.** Heimdall stops the connection instead of generating a
  session file with no gateway, and says so in the session status bar. Embedded
  sessions were already protected; the external path was not. Consequence: a
  profile with an invalid gateway that appeared to work will now fail, which
  exposes a connection that was not going through the expected gateway.
- **The gateway verification diagnostic names the settings that diverge**
  instead of reporting a difference without locating it. This separates cases
  that are not handled the same way: a gateway name rewritten by group policy
  and a credential source imposed by the system.

## 2026-08-09: Attested tunnels, gateways and temp-file cleanup (v2026.080901)

Recorded after the fact from `docs/release-notes/v2026.080901.md`. No test-suite
figure is given: it was not measured at the time.

### Fixed

- **An SSH tunnel is only reported as established once its local port is proven
  to belong to the Plink process just launched**, matched by exact process id.
  If the port is held by another process, if nothing is listening, or if the
  system cannot decide, the tunnel is stopped rather than presented as up.
  Consequence: the configured path must point directly at `plink.exe`; a script
  or intermediate launcher cannot be attested and is refused.
- **A declared RD Gateway is verified before use**: presence, write, read-back
  and comparison. Any one of those failing stops the connection. Without it a
  silent failure could let the session go straight to the target with no
  gateway.
- **Cleanup of secret-bearing temporary files is rescheduled while any file
  remains** (Plink password file, WinRM bootstrap script), instead of stopping
  after a single sweep. A file not yet eligible for deletion on the first pass
  is picked up on the next.
- **The last log lines revealing the state of a credential operation on the
  embedded RDP path are removed**, with a guard test against reintroduction.

## 2026-08-09: Windows credential ownership and credential-free logs (v2026.080900)

### Fixed

- **StoreFront URL validation runs before the first log line** (`5d5c6081`). The Citrix handler
  validates the StoreFront URL before any `_logInfo` call and rejects a URL carrying
  `Uri.UserInfo`; log lines are reduced to `scheme://host[:port]/path`. Because the validation
  refuses userinfo outright, no future log line of that handler can leak an identifier - an
  impossibility, not an absence. Closes RDP-002.
- **Heimdall no longer overwrites or deletes a Windows credential it cannot prove is its own**
  (`8a8d4d51`). Ownership is carried by a `Heimdall:RDP:<GUID>` marker in the entry's `Comment`.
  The write path matches the marker non-exactly, so an entry left by an earlier Heimdall launch
  stays replaceable; the delete path requires an exact match, so only the current launch can
  erase its own entry. The `GENERIC` credential type is never deleted. Accepted consequence: an
  entry left by an older version survives - surviving beats destroying an entry that is not ours.
  Closes RDP-001 and RDP-011.
- **A cached Citrix launch token is protected at import** (`e3636214`). Importing a profile that
  carries a cached launch token resolves against the vault state in three explicit branches, with
  no silent drop. Closes the admission path of RDP-003; the lifecycle reconciliation residual
  stays open.
- **Credential presence is no longer logged on the RDP paths** (`96e972ad`). Eight emissions
  asserting the presence, injection, success or cleanup of a credential are removed
  (`RdpActiveXHost` 3, `RdpHandler` 4, `EmbeddedRdpView` 1). Six failure diagnostics are kept at
  `Warn` and are covered by tests that assert they are always emitted: an operator must still be
  able to tell a Credential Manager write failure from a launch failure.
  `CredentialManagerHelper.WriteGenericCredential` is removed - it had no caller in production,
  and since `GENERIC` entries are never deleted a future caller would have created entries
  Heimdall could not remove. Closes RDP-024.

### Added

- **Static guard against StoreFront URL leaks in logs**
  (`tests/Heimdall.App.Tests/SensitiveLoggingGuardTests.cs`). A repo-scanning test fails with
  file and line when a log emission reintroduces a StoreFront URL beyond
  `scheme://host[:port]/path`. Empty allowlist; non-vacuity proven by mutation.

### Notes

- Test suite: 8618 to 8648, 0 skipped.

## 2026-08-03: Remote recursive deletion confinement (v2026.080301)

### Fixed

- **Remote recursive deletion is delegated to the server's own `rm`** (`e124001b`). Deleting a
  remote directory now runs `LC_ALL=C rm -r -- <path>` over a pinned SSH exec channel, which
  guarantees symbolic links are never followed - a guarantee the client-side traversal could not
  give. When no exec channel is available, or the shell or `rm` is missing, the recursive deletion
  is refused with a typed reason (exec unavailable, shell or rm unavailable, permission denied,
  command failed) instead of attempted without the guarantee. Files and links keep the direct
  no-follow SFTP path. The client-side recursive traversal is removed. Closes SFTP-017.
- **Refused entries no longer abort the remaining selection** (`4f3a72c5`). A refusal or failure
  on one entry is reported and the safe siblings proceed; one aggregated summary is shown after
  the operation, after the browser refresh. Sudo escalation is preserved and its failure is
  non-blocking. A cross-session cut whose source could not be deleted keeps the transfer and
  warns. Five new localized messages (EN and FR).

### Notes

- Test suite: 8581 to 8618, 0 skipped.

## 2026-08-03: Local transfer tree confinement (v2026.080300)

### Fixed

- **Local upload walks skip links below the selected root** (`487e59f4`). The upload
  classification rejects any reparse point encountered below a selected root - files and
  directories, junctions and symbolic links alike - before the entry enters the transfer plan.
  The selected root itself may still be a link, matching the local paste policy. Skipped entries
  are reported through one aggregated, non-blocking warning after the browser refresh.
  Closes SFTP-015.

  Correction to the two sentences above. The root exemption was itself the open half of
  SFTP-015, so that entry did not close the finding: a link selected as the root stayed
  traversable, and the upload still left the selection through it. The exemption is removed in
  the 2026-08-17 entry, which also ends the claimed alignment with the local paste policy. The
  paste planner keeps its own root exemption for now.
- **Local paste refuses the source tree as destination** (`db7ccd8a`). Pasting a folder into
  itself or one of its descendants is refused per root with one aggregated dialog; the remaining
  pasted roots proceed. The containment check is lexical and case-insensitive, aligned with the
  same-server remote copy rejection. Previously the pre-planned walk produced a finite nested
  snapshot.

### Notes

- Test suite: 8566 to 8581, 0 skipped.

## 2026-08-03: Symbolic links and special entries on remote servers (v2026.080200)

Backfilled entry: the v2026.080200 release commit (`c80807d1`) updated only the version; this
entry documents what it shipped - twelve commits closing the whole of SFTP-016.

> **Correction (2026-08-17).** "Closing the whole of SFTP-016" was wrong. What shipped here
> handled the special types the servers *name* - links, pipes, sockets, devices. An entry whose
> type could not be determined at all still fell back to the regular-file kind and stayed
> transferable. That remainder is closed by the entry below; this paragraph is left in place
> rather than rewritten, because the overstatement is part of the record.

### Fixed

- **Deleting a symbolic link no longer deletes its target**, and a recursive deletion no longer
  traverses links to destroy what they point to.
- **Renaming a symbolic link over SFTP is refused** - the server rename followed the link and
  renamed the target with no way to prevent it; FTP keeps the rename, where it acts on the link
  itself.
- **Editing or replacing a non-regular entry is refused** - a socket or a pipe can no longer be
  overwritten as if it were a file; transfers skip unsupported entries instead of treating them
  as files.
- **The remote browser shows the real nature of each entry**: dedicated icon, type in the tooltip
  and in the Properties window.
- **Same-server copy**: copying a directory into one of its own subdirectories is refused instead
  of looping; a copy can no longer overwrite a destination that appeared between check and write.
- **Non-atomic replacement is signalled** by a non-blocking warning when a server cannot replace a
  file atomically.

### Notes

- Test suite: to 8566, 0 skipped.
- Commits:
  - `cdb48b6f` fix(sftp): stop remote copy from overwriting a destination created after the check
  - `a8348238` feat(sftp): surface non-atomic remote replacement as a non-blocking warning
  - `23c05a76` fix(sftp): delete the symbolic link itself instead of its target
  - `d1ce928e` fix(sftp): stop recursive delete from destroying symlink targets
  - `b7d83ed9` fix(sftp): reject copy destinations inside the source tree
  - `94259429` feat(sftp): carry an explicit remote entry kind through remote listings
  - `39e5bdd0` feat(sftp): keep unsupported remote entries out of transfer paths
  - `1f861ec1` feat(sftp): refuse uploads whose existing destination is not a regular file
  - `ee67d938` fix(sftp): block editing of remote entries that are not regular files
  - `0b4be893` fix(sftp): skip uploads whose destination is not a regular file
  - `2e2e1667` fix(ui): show remote entry kinds truthfully in the SFTP browser
  - `8d664aef` fix(sftp): refuse renaming symbolic links over native SFTP

## 2026-08-01: Destructive remote replacements, and the last of tier 1 (v2026.080100)

Four fixes. Three of them close the way Heimdall replaces a file on a remote server: the fallback
paths used when a server cannot rename atomically were destructive, and could lose both the old and
the new content on an interruption. The fourth closes `C13`, and with it tier 1 of the audit
campaign. **Measured coverage after this release: 27 of the 151 findings closed, 15 of the 37 in
the source P1 cohort.**

Correction to the entry below. The v2026.073101 entry states 21 findings and 10 P1 closed. A full
recount against the source on 2026-08-01, finding by finding with a fresh read of the current code
required as proof, gives **19 and 9** at that commit. The earlier figure was carried forward rather
than measured. Every number in the present entry is measured.

### Remote file replacement (C4)

- FTP no longer deletes the target before writing. `FtpAtomicUpload` moves an existing remote file
  aside, commits with `FtpRemoteExists.Skip`, restores the backup if the commit fails, and cleans up
  best-effort. FluentFTP 54.2.0 `MoveFile` with `FtpRemoteExists.Overwrite` calls `DeleteFile`
  before `Rename`, which is what made an interruption lose both versions. Closes SFTP-005.
  (`9912e786`)
- The atomic-rename fallback is entered only on a genuine capability failure:
  `NotSupportedException`, or `SftpException` with status `OperationUnsupported`. Permission,
  transport and server errors now propagate without touching the target, and the case is logged.
  The existing target is probed for regular-file type through a listing of its parent directory
  rather than `Get` or `GetAttributes`, which canonicalise through `REALPATH` and therefore follow
  symbolic links. Closes SFTP-009. Restricts SFTP-010, whose crash window between the two renames
  remains open in both SFTP and FTP. (`1ff6b654`)
- The replaced file's permission mode is preserved. The target's full POSIX mode, mask `0x0FFF` so
  that setuid, setgid and sticky are included, is applied to the temporary file before the commit
  rename and never to the final path. If the mode cannot be applied and the temporary carries a bit
  the target did not have, the commit is refused and the original file is left intact: a lost
  permission is tolerated, a silent widening is not. Addresses SFTP-011 for the mode on the normal
  SFTP path only; ownership, POSIX ACLs, xattrs, capabilities, timestamps and the FTP path remain
  open. (`a864b683`)

### Per-path capabilities (C13)

- X11 forwarding and SSH compression are honoured by the external PuTTY and Plink transports and
  ignored by the in-process SSH.NET transport. The transport is not known before the attempt: it is
  chosen in four places, one of them after an SSH.NET authentication failure. Capability is
  therefore resolved when the transport is resolved. The X display server now starts only on
  transports that can forward, instead of on every attempt, and the direct transport reports the
  unavailable capabilities through a single non-blocking notice. Closes SSH-002 and SSH-020.
  (`415f3fed`)

### Measures

- Test suite: 8459 to 8488 passing, 0 skipped.
- Tier 1 (`C1`, `C2`, `C13`) is closed. `SFTP-001` remains open: the FTPS data channel certificate
  is never validated by FluentFTP, at any version and under any configuration. The limitation is
  declared in the FTPS session interface rather than masked.

## 2026-07-31: Tier 1 of the audit campaign - the product stops promising what it does not do (v2026.073101)

The first tier of the audit campaign opened on 2026-07-28. That campaign produced 151
findings across six protocol and UX audits, regrouped by common cause into 19
workstreams. Tier 1 is `C1` (trust), `C2` (dead settings) and `C13` (per-protocol
capabilities): the three whose defects the user meets daily, and the three that make the
interface state things the product does not do. **21 findings closed, 10 of the 37 P1
addressed, 2 removed by product decision.**

### Dead settings (C2)

- **Four settings were loaded, validated, persisted and never read.**
  `MaxEmbeddedSessions`, `TunnelEstablishmentDelayMs`, `RdpAutoReconnectMaxAttempts` and
  the embedded RDP watchdog timeout each had a full round trip through
  `AppSettings`, `SettingsViewModel`, `MigrationService` and in some cases
  `SchemaValidator`, with no consumer at the point of use. They are now applied at
  `SessionCoordinator.cs:595,707`, `TunnelService.cs:341` and
  `EmbeddedRdpView.xaml.cs:1534`. The legacy `EmbeddedRdpTimeoutMs` key survived only as
  a migration mapping onto `RdpConnectWatchdogTimeoutMs` (`9a5145f8`, RDP-008, RDP-009,
  UXG-002, UXG-003).

  Correction to the sentence above. Current .NET settings and legacy PowerShell imports are
  two distinct migration paths, and that mapping existed on one of them only: it lives inside
  the PowerShell importer, which a `settings.json` written by an earlier .NET build never
  enters. So only a configuration imported from the PowerShell version kept its value, while
  a current settings file kept a key nothing reads. `ConfigManager` now migrates the legacy
  key when it loads the current settings file, the canonical key wins whenever both are
  present, and the recognized legacy key is dropped on the next save. The shipped
  `settings.default.json` no longer declares it.
- The RDP resolution preset editor bound to `Settings.RdpResolutionPresetItems`, a
  collection that did not exist - the inner `TextBox` elements bound to items of nothing.
  Replaced by a real multi-line `RdpResolutionPresetsText` property with a reset command
  (`9a5145f8`, RDP-007).
- `ApplyRdpDefaults` omitted `RdpResolutionPresets`, `RdpDialogAdvancedDefault`,
  `RdpResizeEnableDelayMs`, `RdpArtifactCleanupDelayMs` and
  `RdpCredentialAutofillTimeoutMs` while its confirmation promised to restore all
  RDP-related defaults. Completed (`9a5145f8`, RDP-025).
- **`RequireCredentialGuard` stated a compliance guarantee and enforced nothing.** The
  symbol existed at six sites - declaration, property, load, save, migration, binding -
  and had no consumer on any connection path. An administrator could believe connections
  were blocked while they went through. Now checked before an embedded RDP session opens
  (`bf990e5a`, UXG-001).
- The transport option labelled as forcing TCP was reworded. Its documented intent is to
  prevent the UDP probe that times out behind a firewall, which it does achieve by
  disabling bandwidth detection and setting an explicit connection type
  (`RdpActiveXHost.cs:1866-1871`); the label promised more than the workaround delivers.
  Requalified from P1 to P3 on disk evidence, and fixed as a wording defect (RDP-004).

### Trust (C1)

- **Removing a trusted host key was never persisted.** The view dropped its row and the
  service raised `EntryRemoved`, but nothing subscribed: neither `TrustedHostKeys` nor
  `TrustedHostKeysV2` was ever written. The key came back on restart, so a trust decision
  could not be revoked from the interface (`8cfb3771`, SSH-019).
- **A pinned FTPS certificate short-circuited every non-overridable check.** When a
  fingerprint was already stored and matched, `FtpBrowser` refreshed `LastSeen` and
  returned true **without ever consulting `policyErrors`** - an expired, revoked or
  wrongly-purposed certificate was accepted on the strength of having once been approved.
  Pinned paths now run `EnsurePinnedCertificateRemainsValid` with the policy errors in
  hand (`8cfb3771`, SFTP-002).
- `RefreshLastSeen` mutated the store in memory without raising the event the application
  persists on, so the timestamp reverted on restart. Both the SSH and the FTPS side are
  fixed together: they were exact twins, and fixing one alone would have been incoherent
  (`8cfb3771`, SFTP-029, SSH-027 - the latter absorbed from C17, explicitly and not
  silently).
- **Concurrent trust prompts were neither serialized nor deduplicated.** Each host-key
  and each FTPS certificate request scheduled its own `ShowDialog` through the dispatcher
  with the main window as owner; WPF modality opens a nested dispatcher loop and is not
  an application queue. Launching several connections to unknown hosts could stack or
  nest dialogs with no clear indication of which tab was asking, so a user could approve
  the wrong fingerprint during a batch launch. `TrustPromptCoordinator` now holds a
  single prompt slot and coalesces by trust kind, host, port and presented fingerprint
  (`1cd861e9`, UXG-015).
- **The FTPS data-channel limitation is declared rather than hidden.** FluentFTP 54.2.0
  installs an unconditional certificate-acceptance handler on the data channel
  (`FtpDataStream.cs:216-232`, comment *"always accept certificate no matter what"*), and
  the same handler is present on current upstream. No `FtpConfig` option targets it, and
  supplying a second callback through `ConfigureAuthentication` is rejected by .NET
  because `SslStream` is already constructed with FluentFTP's. The limitation cannot be
  fixed inside Heimdall, so it is now written into `docs/SECURITY.md` and surfaced during
  an active FTPS session through `WarnFtpsDataChannelIdentityBadge`. Replacing the
  transport, swapping the library and dropping FTPS were all considered and rejected: the
  campaign exists to remove false promises, and creating one by omission would have been
  incoherent (`8cfb3771`, SFTP-001).

### Per-protocol capabilities (C13)

- **Bulk credential editing wrote into fields the target type does not own.** The
  `default:` branch of `SetEditableUsername` wrote to `dto.RdpUsername` and that of
  `SetEditablePassword` to `RdpPasswordEncrypted` - not inert, but RDP. Since a tool
  context pre-fills from `SshUsername ?? RdpUsername`, dirtying `RdpUsername` on a tool
  node changed that tool's behaviour. A neighbouring asymmetry surfaced at the same time:
  `SetEditablePort` and `SetEditablePassword` had a `VNC` case and `SetEditableUsername`
  did not, so a VNC profile sent its password to `VncPassword` and its username to
  `RdpUsername`. Split into two independent proofs - the menu only offers compatible
  types, and the write boundary refuses the rest, now as `TrySetEditableUsername` and
  `TrySetEditablePassword` returning false (`8e2d5d8a`, TREE-002).
- Telnet username and password fields were offered, persisted and encrypted while no code
  path transmits them. `TelnetSession.StartAsync(string executable, string arguments, ...)`
  ignores both parameters by contract - they were never credentials at all. The profile
  logic stops promising them and the inputs are removed with their last consumers
  (`e0e87cc8`, `1fd82774`).
- Citrix claimed ownership of the RDP credential fields, though none of its three launch
  modes - SelfServiceCache, ICA and StoreFront - reads them (`0bcf120c`).
- The authentication badge described the DTO's fields while claiming to describe the
  mechanism the connection would use, which was wrong on five protocols at once. It now
  describes what it actually knows: the credentials on file (`67060c6a`).
- `FtpBrowser.ChmodAsync` returned `Task.CompletedTask` with the comment *"FTP does not
  natively support chmod; this is a no-op"*, and the caller reported success. It now
  throws `NotSupportedException` and the caller surfaces `SftpChmodNotSupported`
  (`17d210c2`, SFTP-019).
- The shared terminal view exposed Elevate and Health to WinRM sessions, where Elevate
  has no subscriber anywhere in the repository and Health can only query an SSH client.
  Both are withdrawn on that protocol (`5f542c30`, WINRM-020).
- Detach was offered on any non-split tab without checking for a host, so detaching an
  external-application tab opened a window with a header and no content (`c5c92a81`,
  UXG-021).
- The inverse case: rename was reachable with F2 but absent from the tool context menu,
  making an existing and valid action undiscoverable precisely on TOOL nodes
  (`de334914`, TREE-020).

### Removed by decision, not by fix

- `SSH-002` (X11) and `SSH-020` (compression) have no consumer on the embedded path. They
  are recorded as product decisions rather than counted as closed defects.

### Test suite

- **A test-isolation hole was closed, and its scope is deliberately narrow.**
  `CredentialProtector` holds process-wide static vault state read by `Protect` and
  `Unprotect`. `CredentialProtectorAppCollection` serializes its own members but runs
  concurrently with other collections, so a test class outside it could observe the vault
  flag set with no data encryption key and fail with `VaultLockedException`. The fourteen
  App.Tests classes that invoke a **direct** reader now carry the collection attribute.
  Transitive readers reaching that state through `ToolGatewayConnector.Connect` or
  `ConnectionHelpers.DecryptPassword` are not covered: the call closure reaches 18 direct
  members and 43 at the second level, and chasing it would have serialized a
  disproportionate share of the suite (`1601e8df`).
- Terminal wait timeouts now report what the session actually observed instead of an
  identical assertion failure (`8efca829`).

## 2026-07-28: Localization integrity, dead commands, and design-system naming (v2026.072801)

A corrective release. Everything here removes something the interface stated but did not
deliver: a label that was never rendered, buttons whose click did nothing, and a style
name that claimed a scope it never had. No feature work.

### Localization

- **A menu key was declared twice in both locale files.** `TreeCtxRename` appeared at
  lines 715 and 729 of `en.json` and `fr.json`. `LocalizationManager.LoadAsync`
  deserializes into a `Dictionary<string, string>`, so System.Text.Json goes through the
  indexer and the **last occurrence wins** - proven empirically, not assumed. One of the
  two labels was dead and invisible. The CI parity check could not see it: it compares
  unique keys, so it honestly reported zero difference. Closed by removing the duplicate
  and by `LocaleDuplicateKeyGuardTests`, which scans with `Utf8JsonReader` instead of a
  dictionary and fails naming the file, the key and every line number (`36803eb9`,
  BL-0058).
- Double-encoded emoji in locale values are repaired, and the mojibake guard no longer
  lets that encoding through (`73dc93c7`).

### Dead commands

- **Two dead clicks, out of a strictly measured population of 400.** The audit counted
  79 commands carrying a `CanExecute` predicate (the 59 quoted in BL-0050 and BL-0054 was
  stale by 20) and 403 `Click`-wired buttons, 3 of which also carry `Command`. The
  backlog premise - a population sweep rather than point fixes - is refuted by that
  measurement: two cases, two distinct idioms, no common sweep. `BtnEnumerate` consulted
  `EnumerateCommand.CanExecute` after the click; `BtnBrowseFile` cleared `TxtInput`
  before consulting it, losing the field and producing no hash (`bcfc490e`, BL-0054).
- **The twin a button census could not see.** `OnDrop` borrows the same `BeginFileHash`,
  so drag-and-drop carried the identical defect without being a button. Found by reading
  the method, closed by the same guard clause (`bcfc490e`, then `bf6910e5` for the drop
  rejection path, BL-0060).

### Design system

- `ToolbarGhostButtonStyle` is renamed `GhostButtonStyle`: 84 occurrences across 17
  files, 84 before and 84 after, no setter, trigger or value changed. The rename was
  risky enough to warrant a guard - a missing `StaticResource` key throws at load, but a
  missing **`DynamicResource` key does not**: the property keeps its default, the control
  renders unstyled, and nothing reports it. On 74 `DynamicResource` references, one miss
  would have been silent. `ButtonStyleResourceResolutionTests` fails when a ghost or
  quiet key referenced by a view does not resolve in the merged dictionaries
  (`5a00b673`, BL-0047).

### Test suite

- Accessibility tests now drain the live-region announcement emitted at window
  initialization before measuring, instead of mixing it with announcements caused by the
  action under test. Discriminating by announcement text is impossible by construction:
  the FlaUI callback reads `element.Name` at delivery, not at emission, so a late initial
  announcement presents under the current name (`bc812733`, BL-0048).
- Password generator tests no longer share the real preset storage (`3e8fcbf4`).
- Source-enumerating guards now exclude build output, which contains copies that skew
  the counts (`d9647b1a`).

## 2026-07-27: Update banner and disabled-button legibility (v2026.072701)

A corrective release on the update banner and on how disabled buttons render. The banner
defect is the most visible of the three releases documented here: the button that
installs an update could stay disabled for a whole session.

### Update banner

- **The install button never became enabled after a successful check.**
  `_availableUpdate` is a plain field, so assigning it in `CheckOnStartupAsync` raised no
  notification, and CommunityToolkit's `RelayCommand` does not requery through WPF's
  `CommandManager` either. The banner's primary button kept the `CanExecute=false` state
  it evaluated at `DataContext` time. Closed by raising `CanExecuteChanged` right after
  the assignment. The existing view-model test polled `ICommand.CanExecute` directly,
  which never observes the event and so could not see this; the new test binds a real
  `Button` the way `MainWindow.xaml` does and asserts `Button.IsEnabled` (`47c53f79`).
- **That guard was decorative until it was moved.** Tagged `RequiresDesktop`, it only ran
  in the informational lane at `ci.yml:105`, which is `continue-on-error`: deleting the
  production `NotifyCanExecuteChanged` call would have left CI green. The trait was
  unwarranted - the test shows no window and injects no input. Blocking lane goes from 5
  to 6 UI tests and stays green (`9034e6f3`).
- Three of the banner's four buttons shared `SecondaryButtonStyle`, including "Skip this
  version", which persists `UpdateSkippedVersion` and which no UI can undo. A third
  weight, `QuietButtonStyle`, now carries "Skip this version" and "View release"
  (`25299448`).
- The row rendered as Primary, Quiet, Secondary, Quiet - the only bordered button sat
  between two quiet ones, so the layout contradicted the weights it expressed. Reordered
  by decreasing weight; since no button carries an explicit `TabIndex`, keyboard tab
  order now follows that same order, which it did not before (`67688a1f`).

### Themes

- **Disabled buttons repainted their fill instead of dimming.** The disabled triggers of
  `PrimaryButtonStyle` and `SecondaryButtonStyle` repainted fill and border to a flat
  surface colour: a disabled primary rendered as a resting secondary stripped of its
  border, and either button vanished outright against a backdrop of its own repaint
  colour - contrast measured exactly 1.00 for primary on a card, and for secondary on the
  window background. Both now dim through the shared `OpacityDisabled` token, as the
  seventeen other disabled triggers in the file already did, holding a floor of 2.41
  across every theme, backdrop and accent combination (`042ad6bd`).

### Test suite

- The SFTP teardown test asserted that the disconnect ran on a different managed thread
  than the caller. Thread identity does not witness that: `DisposeBrowserAsync` queues
  the teardown with `Task.Run`, the caller returns its thread to the pool the moment it
  awaits the disconnect-started signal, and the pool is then free to run the queued work
  on that very thread. The assertion held only while the pool never made that choice, and
  it eventually did, under full solution load. The surviving
  `Assert.False(teardown.IsCompleted)` already carries the real contract, and was checked
  for vacuity. Renamed accordingly (`d8e9e5ca`).

## 2026-07-26: Build, CI, and test-suite hardening (v2026.072601)

A maintenance release. No new features and no user-visible fixes: the work sits in the
build chain, the CI gates, and the reliability of the test suite. Two dependency bumps
and one supply-chain tightening are the only changes that reach a shipped binary.

### Dependencies

- **The native components shipped with the app are now covered by the lock files.**
  Declaring `RuntimeIdentifiers` for `win-x64` makes every restore, RID or not, produce
  the same lock, which pins `SourceGear.sqlite3`, `LibGit2Sharp.NativeBinaries` and
  `System.Management` by content hash. They previously escaped the lock entirely.
  Committing the RID sections alone would not have worked: a plain restore strips them
  again, so the tree would have churned on every build/publish alternation
  (`218349a2`, BL-0042).
- `SQLitePCLRaw.bundle_e_sqlite3` 3.0.3 to 3.0.4 (`c6a45bff`).
- `System.Security.Cryptography.ProtectedData` 10.0.9 to 10.0.10 (`2907c324`, `529e0836`).
- `actions/checkout` 6 to 7 (`7b2d3701`).

### Build

- **`Build.ps1 -DryRun` no longer writes the application project file.** The version is
  injected as an MSBuild property on the dry-run path instead of being written to disk,
  so a simulated publish leaves the tracked tree untouched and no longer advances the
  next build number (`4d3d4cbd`). Proven by a guard that re-demonstrates red
  (`e00460fa`), wired into CI (`a875fbb3`), then renamed and narrowed so its name and
  success message state exactly what it does and does not cover (`565981bc`, `7dd17c25`).
- A `-Publish` run with no conventional `v<version>.md` notes file now warns and names
  the path it looked for, instead of being silently a no-op (`c87e4b24`).

### CI gates

- Committed CRLF blobs now fail the build, anchored on the `i/` column of
  `git ls-files --eol` (`f9b191c9`).
- The release-notes typography guard is keyed on the AZERTY layout as an allow-list
  rather than a block-list, which also catches non-breaking hyphens, arrows and emoji
  (`f12f3551`). A leading byte-order mark is now reported instead of swallowed
  (`c3b0617f`), and the guard's own assertions stay legible when a case yields nothing
  (`5c1df45f`).
- Both gates run on every build (`7f33cbc7`), with the typography step propagating its
  exit code explicitly rather than relying on runner behaviour (`19c4b44f`).

### Test suite

- Bounded waits in the configuration manager tests now name which side stalled, instead
  of reporting an identical assertion failure for both (`d78b4234`). The entry-wait
  message was then narrowed to what it can establish: it cannot tell a callback blocked
  on the lock from a work item that was never scheduled (`04fdccb6`, BL-0033).
- Thread-pool starvation no longer masquerades as a functional failure. The pool floor
  is raised for the test assemblies (`914801c6`), concurrent probes are driven off the
  pool (`d70dcd14`, `a4ed52a3`), and the traceroute stop signal stays diagnosable under
  starvation (`1a46cc35`).
- Polled waits are bounded so they fail instead of hanging (`258743b5`), one test awaits
  completion instead of racing a timer (`18f35ce4`), and tight backstops were widened
  (`b5290ff2`, `ab416af9`).
- Line endings were renormalized after a Dependabot rewrite (`d22b4669`), and the
  local-only artefacts directory is ignored (`6cc6acda`).

## 2026-07-25: Security, lifecycle, and accessibility hardening (v2026.072501)

A cross-reviewed hardening pass over the remote-protocol, updater, and session
lifecycle surfaces, verified finding-by-finding against the real code, plus two
robustness fixes and a tree-accessibility completion. Build clean (0 warnings),
full suite green (8,271 tests).

### Security

- **Embedded WebView documents enforce exact-origin trust.** Messages and navigation
  from the Milkdown notes editor and the embedded VNC view are validated against an
  exact scheme/host/port/path origin instead of a substring check, so a foreign
  document can no longer post messages into or navigate the host (`dc3e3870`, CODEX-007).
- **Privileged SFTP writes no longer stage in attacker-writable `/tmp`.** Sudo edit and
  upload stream their content over the privileged channel into a root-owned temp
  directory created beside the target and commit with an atomic, symlink-refusing
  `mv -fT`; the sudo read path holds a no-follow descriptor. A same-account process can
  no longer swap the staged bytes or redirect the write through a symlink (`fc247df1`,
  CODEX-008).
- **The in-app updater re-validates at the execution boundary.** The verified installer
  is staged under a restrictive-ACL directory in `%LOCALAPPDATA%`, held under a
  deny-write handle from verification through launch, and its SHA-256 (plus Authenticode
  when the installer is signed) is re-checked immediately before the elevated
  `Start-Process`; the relauncher script is itself integrity-checked. A swap between
  verification and the elevated run is refused rather than executed (`3e3b9239`,
  CODEX-009).
- **Citrix launch arguments are decrypted only at the launch boundary and never logged.**
  The pre-authenticated SelfService launch token is decrypted just before use, validated,
  and passed to the launcher without being written to any log or exception; a locked
  vault fails closed (`6ba7392a`, CODEX-010).

### Robustness (lifecycle)

- **Connection lifecycle teardown is bounded and ordered.** Ephemeral per-session state
  entries are removed at terminal teardown (no more unbounded growth across connects),
  and connection-state notifications carry a monotonic per-session revision so a stale
  update can never overwrite a newer one (`c4f683d0`, CODEX-012).
- **Tunnel manager disposal is a real barrier.** A tunnel whose open is still in flight
  when the manager is disposed is now rejected and disposed under the registry lock
  instead of registering into a torn-down manager, closing a leaked-connection window; a
  lifetime token aborts in-flight opens (`ca5e83c0`, CODEX-013).
- **Closing an SFTP tab never blocks the UI.** Tab teardown is bounded and runs off the
  dispatcher; a stuck, non-cancellable directory listing is aborted by disposing the
  underlying client rather than waited on, and the credential context is dropped on both
  the graceful and abort paths (`c7b48342`, CODEX-014).
- **Session health checks no longer overlap.** Reachability cycles run sequentially via a
  `PeriodicTimer`, each stamped with a monotonic generation so an older probe cannot
  overwrite a newer verdict, and verdicts route to their row in O(1) (`6e65d873`,
  CODEX-015).
- **Tree expand-state persistence is thread-safe.** The debounced save snapshots the
  expanded-node set on the UI thread and writes it through an atomic settings merge,
  instead of enumerating a mutable set on a background thread (`c88085a0`, CODEX-028).

### Accessibility

- **Filter result count is a live region.** Screen readers announce the filtered session
  count when it changes, deferred until the count is actually visible and de-duplicated so
  an unchanged value is never re-announced. A keyboard-focused folder is now a reliable
  target for the Shift+F10 / Apps context menu, with a localized automation name and help
  distinct from a server (`eb87590c`, CODEX-031).

### Internal

- **Deterministic search-debounce test.** The search-filter debounce uses an injected
  `TimeProvider` (default `TimeProvider.System`, so runtime behavior is unchanged), letting
  its test advance a virtual clock instead of sleeping on the wall clock (`65227300`,
  CODEX-032).
- **Flaky CI tests fixed.** The SSH shell teardown notification and the tunnel
  registry-lock probes no longer depend on thread-pool scheduling, and the plink
  password-file janitor sweep no longer depends on host elevation. `SshShellSession`
  takes an optional `TimeProvider` (default `TimeProvider.System`, so runtime behavior
  is unchanged) so its teardown wait is driven by a virtual clock (`7c7dd677`,
  `740d0090`, `766fcbd7`, `2b42a4ba`).
- **CIUnstable inventory refreshed.** `docs/CI_FLAKY_TESTS.md` lists all 11 trait sites
  individually with their effective categories (`37072f03`).

## 2026-07-24: Session tree gateway badge fix (v2026.072400)

Targeted hotfix for v2026.072300.

### Fixed

- **Gateway badge no longer overlaps the server name.** In the session tree, a server
  with an SSH gateway had its name column starved (measured as little as ~19px at depth)
  because the row was constrained to the viewport. The horizontal scrollbar is restored
  (`Auto`), name trimming is removed so full names show, recycling virtualization stays
  active, and per-level indentation is tightened.

## 2026-07-23: Cross-review hardening sprint + treeview UX (v2026.072300)

A cross-reviewed hardening and UX campaign, verified
finding-by-finding against the real code. Closes the last release-blocking defects
and adds the requested tree-management features. Build clean (0 warnings), full suite
green (8,184 tests).

### Deployment

- **Writable state under `%LOCALAPPDATA%`.** Config, logs, and other mutable state now
  live under `%LOCALAPPDATA%\Heimdall` instead of next to the executable, so a
  per-machine MSI install starts for a standard user. Bundled `*.default.json` still
  resolve from the install directory, with an idempotent one-time migration of existing
  data (`3239246c`, CODEX-004).

### Session tree (UX)

- **Inline rename.** F2 / Ctrl+E rename of sessions and folders directly in the tree,
  virtualization-safe (`fdc3411b`).
- **Recycling virtualization.** The session tree is virtualized; long names are
  ellipsis-trimmed with a tooltip, and "Expand all" no longer freezes at thousands of
  nodes (~48 realized containers on a 1,200-server inventory) (`4263c5eb`, CODEX-016).
- **Structured filters.** Filter by protocol/type, favorite, and connected state,
  combined with debounced text search through one versioned pass that reuses stable
  nodes; the WinRM username is now included in search (`00711704`, CODEX-017/024).

### Gateways

- **Bulk gateway edit.** Credential-free bulk edit of the SSH gateway across servers with
  four explicit outcomes (preserve / force direct / inherit / specific), skipping
  ineligible protocols (`96c0d1a7`).
- **Centralized eligibility.** `SupportsSshGateway` is defined once (RDP/SSH/SFTP/WinRM)
  and enforced in the dialog, persistence, badge, and bulk path; no more false
  "via gateway" badge on a cleartext protocol such as Telnet (`48dc9989`, CODEX-006).
- **Deletion integrity.** Gateway deletion now analyzes inherited group-default and
  parent-gateway references before acting (`620797fe`, CODEX-018).

### Security hardening

- **Honest connection state.** Connection-state feedback decodes the generated session id
  and aggregates multi-session state per profile (`48dc9989`, CODEX-011/017).
- **RDP autofill fail-closed.** Credential autofill only writes to a confirmed password
  field, never a guessed one, and abandons injection otherwise (`4591956f`, RDP-02).
- **RDP credential deletion, Pageant OOB read, and plink start-failure state** hardened:
  each credential type is deleted independently, the Pageant shared-memory read is bounded
  exactly, and a failed `Process.Start` leaves the runner in a clean retryable state
  (`4591956f`, RDP-05 / SSH-01 / SSH-07).
- **Plink password-file hygiene.** Orphan tunnel password files left by an interrupted
  tunnel are now swept (unified prefix) (`24726bf4`, SSH-09 / CODEX-026).
- **Credential identity across rename.** Renaming a profile no longer changes its external
  credential lookup key; the old display name is frozen centrally in the persistence layer
  when no explicit reference exists (`9bff9888`, CODEX-019).
- **Tool-log hygiene.** External-tool arguments and exception messages are no longer logged
  verbatim, so secrets passed as tool arguments do not reach the log (`9bff9888`, CODEX-027).

### Reliability & data integrity

- **Atomic inventory mutations.** `MutateServersAsync` holds the write lock across
  load-mutate-write; concurrent operations can no longer erase each other
  (`424a560e`, CODEX-002/020/029).
- **Safe config writes + shutdown.** Fail-safe writer plus an awaited save-on-close, with a
  cross-thread WPF close-regression hotfix so closing with valid settings never blocks
  (`31c5da34`, `5e62ff2b`, CODEX-001/003).
- **Atomic folder rename.** Folder rename migrates group defaults and expansion state in a
  single recoverable mutation (`5e62ff2b`, CODEX-005).
- **Schema resilience.** Persisted settings and inventory carry a schema version and
  `[JsonExtensionData]`: unknown fields round-trip through load/save, and a document with a
  newer schema version is never overwritten (`03b36c16`, CODEX-021).
- **Monotonic settings snapshots.** Published settings carry a monotonic revision and are
  deep-cloned, so `CurrentSettings` cannot regress behind a just-committed save
  (`03b36c16`, CODEX-029).
- **Deterministic NuGet restore.** Lock files regenerated and committed, and CI restores
  with `--locked-mode` (`ac3f6e6f`, CODEX-022).

### Accessibility & i18n

- **Localized auth summary + accessible nodes.** The detail-panel authentication summary is
  localized (EN/FR) and refreshes on locale change; tree nodes expose an accessible name
  combining name, protocol, and connection state (`7e0627ee`, CODEX-023/031).

## 2026-06-29: SSH/SFTP companion, follow-directory, and reliability hardening

Merged to `master`; intended for the next release. A focused robustness + interop
campaign on the SSH/SFTP surface (the most-used, production paths), audited and
verified finding-by-finding.

### Integrated SFTP companion

- **Pane-scoped reconnect.** Reconnecting the auto-opened SFTP companion no longer
  tears down the SSH terminal or loses its scrollback: the SFTP overlay reconnect now
  routes through the pane-scoped `ReconnectPaneAsync` and honors the pane's own
  protocol, and the companion gets an isolated session/state key so closing or
  reconnecting it can never reset the sibling SSH session (`5c19050a`).
- **SFTP keepalive.** The SFTP channel now sets `KeepAliveInterval` like the SSH
  session, so idle companion sessions are no longer dropped by the server/gateway/NAT
  (`5c19050a`).
- **Runtime gate.** `SftpBrowserEnabled` is now an honored runtime switch for the
  integrated browser, surfaced in Settings; auto-open is additionally guarded against
  cancellation / closed-tab races (`5c19050a`).

### Follow the SSH working directory (opt-in)

- **OSC 7 directory following.** The companion SFTP pane can follow the SSH terminal's
  current directory via the OSC 7 escape sequence (best-effort; inert on shells that do
  not emit it). Global setting plus a per-pane live toggle; the remote path is treated
  as untrusted input (redacted logs) (`1cd24018`).

### Robustness & resilience

- **Deterministic SSH teardown.** `SshShellSession` disconnect/dispose now run through a
  single synchronized, idempotent teardown that no longer blocks the UI thread (the
  read-loop join moves to the background) and notifies disconnect exactly once
  (`1f103a14` and follow-ups).
- **Lock discipline.** `FtpBrowser.Disconnect()` now takes the operation lock (matching
  `SftpBrowser`), and `DirectoryChanged` is raised outside the client lock to avoid a
  re-entrancy deadlock; transfer and lifecycle `CancellationTokenSource` swaps are
  synchronized.
- **Resilient auto-upload.** A transient SFTP auto-upload failure now re-arms the
  debounce timer and retries, and the last-upload timestamp only advances on success.
- **Resource hygiene.** Tunnel event callbacks are exception-isolated, the plink stderr
  drain uses a per-iteration process reference, and `PrivateKeyFile` is now disposed
  with its owning client (no key-material handle leak). Teardown helpers no longer abort
  on non-`ObjectDisposedException` cleanup errors (`1f103a14`).
- **Bounded inputs.** A bounded, drop-oldest buffer caps pre-ready terminal output;
  inbound WebView2 terminal messages are length-capped before decoding; and sudo file
  edits are size-checked (16 MiB) before download.

### Fail-closed & interop

- **Host-key fail-closed even when wrapped.** A `HostKeyRejectedException` nested inside
  an outer exception is now recognized at every classification site and remains
  non-reconnectable, so a possible MITM is never silently retried (`5dbb8f9d`).
- **Interop edge cases.** Server-health output now reports an explicit unsupported state
  on non-GNU/Linux shells instead of showing 0%; sudo `ls` parsing is culture-invariant;
  SSH pre-login banners decode as UTF-8; the SSH probe tolerates RFC 4253 pre-login
  banner lines; and local upload sources are validated up front (`5dbb8f9d`).

## 2026-06-29: Master password vault, Windows Hello unlock, macros and file-browser workflows

Merged to `master` since v2026.062601; intended for the next release.

### Master password vault (encryption at rest)

- **Versioned crypto envelope.** New vault primitives: Argon2id key derivation and
  AES-256-GCM with a versioned envelope, validated against known-answer tests
  (`d128da0c`).
- **DEK/KEK orchestration.** A data-encryption key is wrapped by a master-password
  key-encryption key; `CredentialProtector` is now version-aware and backward
  compatible with legacy DPAPI blobs (`257f4112`).
- **Lifecycle and migration.** Enable, change, and disable the master password, with
  a migration engine that re-wraps existing credentials (`7618d5ce`).
- **Atomic config writes.** `ConfigManager` writes are now temp-then-rename atomic so
  a crash mid-write cannot corrupt the vault (`17c0096e`).
- **Startup unlock gate.** When a master password is set, the workspace is locked at
  launch behind an unlock gate before any credential is usable (`6921282d`).
- **Vault management UI.** Settings cards to enable / change / disable the master
  password (`738a5f58`); the Command Library Git-token reader is now vault-aware
  (`817ce185`).

### Windows Hello vault unlock

- **Unlock the vault with Windows Hello.** Optional convenience: a TPM-bound Hello
  key (sign -> HKDF -> AES-GCM, AAD-bound, composed with DPAPI) wraps the DEK so the
  vault can be unlocked by biometric/PIN instead of retyping the master password;
  fail-closed with a master-password fallback (`dc4df107`). Enroll / remove cards in
  Settings (gated on TPM presence) and a fingerprint unlock button on the gate and
  lock overlay (`d0b8947e`). Confirmed to survive a machine reboot.

### Workspace lock

- **Lock the workspace.** Manual lock plus idle auto-lock (`AutoLockIdleMinutes`) with
  a lock overlay; locked sessions survive and are masked rather than disconnected, with
  an opt-in disconnect-on-lock (`f12421a8`).

### Expect macros

- **Wait-for-pattern playback.** Macros can wait for an expected output pattern before
  sending the next step (expect-style), with a macro editor to author expect steps
  (`16df054f`, `cb052a31`).

### Per-profile session logging

- **Tri-state per-profile override.** Session logging can be forced on, forced off, or
  inherit the global setting per server profile, exposed as a combo in the server
  dialog (`45a8016c`, `cf1fd484`).

### File browser (SFTP / FTP)

- **Copy primitive.** New no-overwrite `CopyAsync` on the remote browser: server-side
  `cp` (host-key-pinned) with a roundtrip fallback for SFTP, recursive roundtrip for
  FTP, journaled as a single Copy record (`b31f79ea`).
- **Cut / Copy / Paste / Duplicate.** Per-pane clipboard, cross-directory move, and
  non-destructive collision handling in the file-browser context menu (`9e5c827b`,
  robustness fix `43975309`).
- **Recursive folder upload + drop-into-folder.** Dropped folders upload recursively,
  and a drop onto a folder row targets that folder (`ba373ed8`).
- **Cross-pane copy/paste.** Paste between panes on the same server, then across
  different servers (download-temp + upload), with cut semantics preserved
  (`35acd9ca`, `18c537db`).
- **Paste from Explorer.** A dedicated context-menu entry uploads files/folders from
  the Windows clipboard (CF_HDROP) into the current remote directory (`bd149293`).
- **Operations journal.** SFTP/FTP transfers (download, upload, mkdir, delete, rename,
  copy) are journaled at the view/view-model boundary (`3ecac1a7`, `db79ab36`).

### Fixed / internal

- **Editor.** Guard against cyclic AvalonEdit rule-sets in the Dracula syntax palette
  (`10358c12`).
- **UI.** Context menus render uniformly text-only (`b8cbb0b1`).
- **Dependencies.** Bump `System.Security.Cryptography.ProtectedData` 10.0.5 -> 10.0.9
  (`12de9dfc`).
- **Validation.** Blocking CI is green; the RequiresDesktop UIA pass remains
  non-blocking.

## 2026-06-26: v2026.062601 - MultiExec, global session logging, enriched context menus

Released as v2026.062601.

- **MultiExec / broadcast.** Send keystrokes to multiple sessions at once with scope
  modes (current tab / all tabs / selected panes), per-tab and per-pane targeting, a
  scope indicator, and a confirmation before a wide broadcast; fan-out routed through
  the smart-paste guard.
- **Global session logging.** A single global toggle: per-session text transcripts for
  SSH / Telnet / Local Shell, and a connect/disconnect event log (reason + duration)
  for RDP / VNC / Citrix; shared NDJSON event log, size rollover, restrictive ACLs.
- **Enriched context menus.** Server-tree and session-tab context menus gained copy
  address / copy SSH command / test reachability, close-others / close-to-right /
  reveal-in-tree, rename / pin, open-in-split, and connect-as.
- **Fixed.** Replay ConPTY bootstrap output to late subscribers so the Local Shell /
  WinRM initial prompt is no longer dropped; apply inherited ConnectionType /
  Environment and fix group-defaults precedence.

## 2026-06-24: KeePassXC key-file authentication

Added key-file (`.keyx`/`.key`) authentication for the external credential
provider, the main gap for enterprise KeePassXC usage (commit `3472cda7`).

- **Key-file support.** A new `{KeyFile}` command placeholder and the
  `CredentialProviderKeyFile` setting (a plaintext file path, not a secret) feed
  a key file into the command via `-k "{KeyFile}"`, used alone or with a master
  password.
- **Three KeePassXC presets.** `"KeePassXC"` (master password, now with `-q`),
  `"KeePassXC (key file)"` (master password + key file), and
  `"KeePassXC (key file only)"` (`--no-password`, key file alone).
- **Path-aware sanitizer.** For non-shell targets, the path placeholders
  `{Database}` and `{KeyFile}` now strip only the double quote and CR/LF. The
  provider runs with `UseShellExecute=false`, so no shell interprets the
  arguments and the double quote (illegal in Windows filenames) is the only
  argument-boundary metacharacter. This also fixes latent corruption of
  `{Database}` paths containing characters such as `&` or `$`.
- **Settings.** A Key file field with a Browse dialog (`*.keyx;*.key`) and an
  empty-key-file guard on the Test button; EN/FR locale keys at parity.
- **Validation.** Verified against the real `keepassxc-cli` 2.7.11.
- **Tests.** Baseline raised to 7,347 passing tests, 0 failures.

## 2026-06-21: External vault integration overhaul

Hardened and extended the external credential provider after an audit found the
shipped presets unusable out of the box, then added native and biometric options.

- **Interactive vault tools now work.** The command provider can feed an optional
  unlock secret (DPAPI-stored) to the tool via stdin, so KeePassXC and `pass`
  unlock non-interactively. Stderr is drained before the write to avoid pipe
  deadlock, and a hung tool is killed on timeout.
- **Username from the vault.** An optional separate username command resolves the
  login, run only when the profile has no username; failure falls back to the hint.
- **Per-profile vault entry name.** A `VaultEntryName` override decouples the vault
  lookup from the Heimdall display name.
- **All protocols covered.** Telnet and VNC now use the provider alongside
  SSH/SFTP, RDP/Citrix, WinRM and FTP.
- **Provider selection + DI.** `ICredentialProviderFactory` builds either the
  command provider or the new **Windows Credential Manager** provider
  (`CredReadW`, returns username + password). Provider construction is injectable
  and unit-tested end to end.
- **First-line output mode + KeePass2 preset.** A "first line only" option strips
  trailing output such as KPScript's `OK:` line; a KeePass2 (KPScript) preset was
  added, with in-app guidance recommending `keepassxc-cli` against `.kdbx` files
  for stdin-based unlocking.
- **Windows Hello gate.** An optional, fail-closed biometric/PIN verification can
  be required before stored credentials are used, on both single and bulk connect,
  with a configurable in-memory grace window.
- **Fixes.** The Settings "Test" button now uses the configured timeout.
- **Tests.** Baseline raised to 7,337 passing tests, 0 failures.

## 2026-06-20: Magellan theme and release-notes tooling (v2026.062002)

This release adds the Magellan dark theme and streamlines the release-notes
workflow.

- **Magellan theme.** A new brand-derived dark variant (deep navy background,
  indigo accent) is available in the theme picker, sourced from ThemeForge 2.1.0;
  it meets WCAG AA contrast across all functional accents.
- **Release-notes tooling.** `Build.ps1 -Publish` now prepends a hand-written
  notes file (`docs/release-notes/v<version>.md`, or an explicit
  `-ReleaseNotesFile`) above the auto-generated Downloads and Checksums section,
  removing the manual post-publish edit step.
- **Tests.** The automated baseline is now 7,289 passing tests, 0 failures.

## 2026-06-20: Command Library send-state clarity and reliability fixes (v2026.062001)

This release sharpens the Command Library experience and closes three reliability
gaps in command generation, logging, and validation.

- **Clearer send-state.** The Command Library makes the "Send to terminal"
  button state easier to read and adds a copy hint, with the Ctrl+K palette
  wired to the same bridge.
- **Examples apply on row click.** Selecting an example row now applies it
  directly, in both the Command Library and the Ctrl+K palette.
- **Palette surfaces regenerate errors.** The Ctrl+K snippet detail now shows
  `ToolCmdLibGenerateError` when regeneration fails, instead of silently
  clearing the message (parity with the library view).
- **TwinShell logging reaches the FileLogger.** TwinShell `ILogger<T>` output is
  routed through a dedicated MEL provider into the FileLogger; it was previously
  dropped in Release builds.
- **Correct example cap.** The per-action example cap now sums the three buckets
  (common / Windows / Linux), closing a completeness gap in validation.
- **Tests.** The automated baseline is now 7,288 passing tests, 0 failures.

## 2026-06-19: FTPS trust, safer FTP operations and dependency hardening (v2026.061902)

This release closes the FTPS trust gap, makes FTP/local file operations less
destructive, and removes the SQLitePCLRaw audit suppression by moving to patched
packages.

- **FTPS certificate trust.** FTPS now validates server certificates with a
  hybrid system-validation/TOFU model, persists trusted fingerprints, detects
  changed certificates, and shows localized Accept / Trust once / Reject prompts
  with certificate details when user confirmation is required.
- **FTP uploads are atomic.** FTP uploads write to a uniquely named `.part`
  target and move into place only after a successful transfer, with rollback
  cleanup if upload or final rename fails.
- **Safer local renames.** Local file browser renames now ask before overwriting
  an existing target instead of replacing it silently.
- **Localized local-shell failures.** Local shell launch errors now use EN/FR
  localized messages instead of raw fallback strings.
- **Dependency advisory fixed.** TwinShell SQLite persistence moved to EF
  Core/Extensions 10.0.9 and `SQLitePCLRaw.bundle_e_sqlite3` 3.0.3; the
  GHSA-2m69 audit suppression was removed.
- **UI polish and tests.** French button wrapping was tightened in reconnect and
  error surfaces, with coverage added for FTPS trust, FTP atomic uploads,
  local-shell localization, local rename overwrite confirmation, and config
  persistence. The automated test baseline is now 7,236 passing tests, 0
  failures.

## 2026-06-19: Safer update checks (v2026.061901)

This release hardens the in-app update check so Heimdall only offers an update it can
actually install, and tells you when a newer release exists that this build cannot install
on its own.

- **Version compared before assets.** The update check compares the release version first
  and reports "up to date" without requiring any installer asset, so an equal-or-older
  latest release no longer triggers a spurious failure.
- **Install offered only when verifiable.** A newer release is offered as a one-click
  install only when the installer for the running variant is present and a valid SHA-256 is
  published in `SHA256SUMS.txt`, preventing a "Download and install" that would fail only
  after downloading.
- **Newer-but-not-installable is now distinct.** When a newer release exists without a
  matching installer or checksum, the Settings page reports it as available-but-not-
  installable (with the version) instead of a generic check failure.
- **View the release page.** Settings now shows a "View release" action for both installable
  and not-installable updates, opening the release page through a scheme-validated launcher.
- **Internal.** New `UpdateNotInstallable` status and `ReleaseRef` carrier on the update
  result; the automated test baseline is now 7,215 passing tests, 0 warnings.

## 2026-06-18: Command Library quoting fixes (v2026.061803)

This release fixes a class of incorrect shell quoting in the bundled TwinShell command
library, so generated commands stay correct when a parameter is single-quoted in the
template, is a drive letter, or is a Microsoft Defender setting.

- **Correct quoting for embedded parameters.** Parameters sitting inside an existing
  single-quoted span of a template (for example `-Name '{vmName}'` or
  `-like '*{searchTerm}*'`) are no longer double-wrapped, so values with spaces or quotes
  produce valid commands. A new `InlineInQuotes` quoting mode drives this.
- **Drive-letter parameters.** Drive-letter inputs use a dedicated validated type and are
  no longer quoted, so `{driveLetter}:` produces `C:` instead of a broken `'C':`.
- **Microsoft Defender templates.** The three Defender commands now pass numeric and
  boolean values correctly (no stray `$`, no broken quoting).
- **Existing installations migrated.** A SchemaUpgrader step (v3) applies all of these
  fixes to databases created before this release; user-created commands are never touched.
- **Internal.** A shared `SyncServiceBase` removes JSON/YAML sync duplication, the Apache
  2.0 header was added to the remaining TwinShell sources, and the automated test baseline
  is now 7,181 passing tests, 0 warnings.

## 2026-06-17: One-click in-app updater (v2026.061702)

A user-facing release completing the in-app updater: an available update can now be
downloaded, verified and installed in one click, with Heimdall relaunching itself when
the install finishes.

- **One-click "Download & install".** Both the Settings "Updates" card and the startup
  update banner now offer a primary "Download & install" action. It downloads the new
  installer (with a progress bar and a Cancel button), verifies its SHA-256 checksum,
  closes active sessions, installs silently and relaunches Heimdall automatically.
- **Truly unattended install.** The installer no longer shows an "already installed,
  upgrade?" prompt during a silent update; that confirmation now appears only for
  interactive (double-click) installs, since the app already confirms before updating.
- **Internal.** The downloaded installer keeps its real ".exe" extension so it can be
  launched directly; SHA-256 verification is mandatory before any install; the automated
  test baseline is now 7,018 passing tests, 0 warnings.

## 2026-06-17 - In-app updater, French UI polish and Command Library authoring (v2026.061701)

A user-facing release adding a first in-app update experience, fixing French button
clipping in the RDP/SSH overlays, and making Command Library actions fully authorable
(examples, links and per-parameter help) with a guard before sending dangerous commands.

- **In-app updater (v1)** - Heimdall now checks for a newer release on startup (spaced
  out, configurable in Settings) and shows a non-blocking banner with "View release",
  "Later" and "Skip this version". A new "Updates" section in Settings adds a manual
  "Check now" button.
- **Verifiable release checksums** - every GitHub release now publishes a
  `SHA256SUMS.txt` asset, so installer integrity can be verified, and it is the
  foundation for the upcoming one-click update.
- **Command Library authoring** - examples and documentation links are no longer lost
  when editing an action and are now editable in the action dialog; parameters gain a
  description field shown as a tooltip; sending a command flagged dangerous now asks for
  confirmation, both in the dedicated view and the Ctrl+K palette; the search box is
  refocused after a reload; and the "copied" feedback only appears when the clipboard
  write actually succeeded.
- **French UI polish** - button labels are no longer clipped in the RDP and SSH error
  and reconnect overlays, and the bulk-edit dialog Cancel button is styled consistently.
- **Internal** - the automated test baseline is now 6,974 passing tests, 0 warnings, and
  the CI formatting gate was fixed to enforce a CRLF checkout for Windows text files.

## 2026-06-16 - Command Library explanations, accessibility and discoverability (v2026.061602)

A user-facing pass making Command Library snippets self-explanatory and reachable for
every skill level, in both the Ctrl+K palette and the picker, plus internal refactors.

- **Inline explanations** - drilling into a snippet in the Ctrl+K palette now shows its
  description, a risk badge, a platform badge and its notes, instead of only the title.
  The picker rows also show the description and a risk badge.
- **Examples and documentation links** - the snippet detail lists ready-made examples
  (copy or send) and the action's documentation links (click to open).
- **Live command preview in the picker** - the generated command is shown and updated
  as parameters are typed, before you confirm.
- **Accessibility** - risk and platform are announced to screen readers, parameter help
  is no longer hover-only, and keyboard focus follows the selected variant with a visible
  focus ring.
- **Discoverability** - palette search now also matches snippet notes, and the matched
  text is highlighted in the result rows.
- **Less clutter** - the palette command list shows template variants only; examples
  live in their own section and gain a send action.
- **Internal** - a pure `CommandPresentation` resolver is now shared by the palette and
  the picker, and the Git-sync result-to-dialog mapping was extracted to a pure mapper.
  No behavior change.

## 2026-06-16 - Command Library snippets in the palette and sessions tree scrolling (v2026.061601)

User-facing palette feature plus a sessions-tree readability fix and internal hygiene.

- **Command Library in the palette**: Ctrl+K now lists Command Library snippets,
  drills into a selected snippet with inline parameters (Windows/Linux templates
  and examples), and sends the resolved command to the active session terminal
  (Enter / Ctrl+Enter), with a clipboard fallback when no terminal is focused.
- **Sessions tree scrolling**: long session and tool names are now fully
  reachable. The sessions tree uses pixel scrolling with an automatic horizontal
  scrollbar and shows the full display name without ellipsis.
- **Internal hygiene**: import/export logic was moved into a dedicated
  `CommandLibraryTransferService`, and the Command Library action-service
  operations now share a single operation envelope. No behavior change.

## 2026-06-15 - ThemeForge public feed and honest CI formatting gate

Dependency and CI hygiene; no application code change.

- **ThemeForge dependency** - migrated to `ThemeForge.Theme` 2.0.0, restored
  from the public nuget.org feed. The private GitHub Packages source, its NuGet
  credentials and the `THEMEFORGE_PACKAGES_TOKEN` CI secret were removed, so the
  restore is now anonymous. The consumed API surface was unchanged.
- **CI formatting gate** - `dotnet format` previously ran before any build, so
  the WPF project Heimdall.App failed to load (its XAML markup compiler needs
  referenced assemblies on disk) and was silently skipped while the step still
  exited 0. A Debug build now runs before the format check, and the SDK is
  pinned via a new `global.json` (10.0.103, `rollForward` `latestPatch`) so CI
  runs the gate under a verified feature band.

## 2026-06-11 - Quality audit fix pass (v2026.061101)

Audit-fix release following the June 10, 2026 quality pass.

- **Network scanner** - added a reentrancy guard so repeated `Ctrl+Shift+N`
  cannot start two scans and two prompts at the same time.
- **Server list search** - added a roughly 300 ms debounce for large
  inventories while keeping clear/reset immediate.
- **Notes export** - moved file writing off the UI path so exporting notes no
  longer freezes the interface.
- **Accessibility and localization** - command-library example copy buttons now
  expose accessible names/tooltips, and the About window's Author label is
  localized.
- **Internal hygiene** - best-effort cleanup failures are logged, tunnel import
  order was normalized, the test baseline is documented at 6,810 passing tests,
  and internal audit artifacts were removed from the public tree.

## 2026-06-10 - Embedded VNC connection fix (v2026.061006)

Restored embedded VNC sessions and tightened their diagnostics.

- **VNC connection** - the internal WebSocket proxy now advertises the
  subprotocol expected by the WebView2/Chromium viewer, so embedded VNC
  connects normally both direct and through SSH gateways.
- **Reconnect UI** - the VNC display surface is cleared after disconnect so the
  reconnection panel is visible instead of hidden behind the viewer.
- **Diagnostics** - detailed VNC connection failures are now written to the
  application log.
- **Tests** - baseline moved to 6,808 passing tests with coverage for WebSocket
  subprotocol negotiation.

## 2026-06-10 - Cross-application UX pass (v2026.061002)

Grouped six UX-audit PRs covering dialogs, localization, theming and session
states.

- **Dialogs and keyboard** - dialogs now use the themed dialog service, global
  error dialogs hide stack traces, Escape maps to the non-destructive action,
  and repeated F1 no longer stacks duplicate help dialogs.
- **Localization** - corrected double-encoded strings across English/French and
  made the French UI consistently use formal address.
- **Theme and accessibility** - hardcoded colors were migrated to theme
  resources, with localized accessible names for status, favorite and paste
  preview surfaces.
- **Sessions** - WinRM has its own connection state, progress indicators cover
  all protocols, and SFTP/FTP/VNC/Citrix disconnected states expose clear close
  or reconnect actions.
- **Quality gates** - added static guards for locale encoding, dialog keyboard
  contracts and themed colors; baseline 6,802 passing tests.

## 2026-06-08 - SFTP and WinRM fundamentals hardening (v2026.060801)

Security and clarity pass for file transfer and remote shell basics.

- **SFTP safety** - elevated uploads create owner-restricted temporary files and
  always clean them up, while create/rename rejects empty, dot and path-traversal
  names.
- **Connection logs** - SSH/SFTP connection logs no longer include usernames or
  identity details.
- **Error clarity** - SFTP/FTP failures and protected-root deletion now surface
  localized, actionable messages.
- **WinRM diagnostics** - common NTLM loop and WS-Man 12152 failures show
  localized status hints without altering terminal output.
- **Internal hardening** - host-key fingerprints are compared in constant time,
  sudo indicators follow theme resources, and protocol constants/guards were
  tightened.

## 2026-06-07 - Terminal reconnection lifecycle fixes (v2026.060704)

Improved reconnection behavior and process-exit detection for terminal-backed
sessions.

- **Telnet reconnect** - network interruptions now trigger automatic
  reconnection, while voluntary disconnects still close cleanly.
- **Local Shell and WinRM** - process exit detection no longer depends on output
  flow, so fast or silent exits show the manual reconnect overlay reliably.
- **Host-key dialog** - French host-key verification buttons no longer truncate.
- **Tests** - added protocol-category reconnect coverage and ConPTY exit replay
  coverage.

## 2026-06-07 - Tunneled RDP and SSH robustness (v2026.060703)

Security and reliability fixes for tunneled RDP/SSH sessions plus gateway
display cleanup.

- **RDP credentials** - simultaneous external RDP sessions through the same SSH
  gateway now use distinct loopback aliases, isolating Windows Credential
  Manager entries per target.
- **Gateway references** - gateway IDs are compared case-insensitively in the UI
  so valid references are no longer shown as orphaned.
- **Tunnel ports** - local tunnel ports are allocated by the OS at open time,
  removing a rare race where an ephemeral port could be claimed before use.
- **Tests** - expanded coverage for tunnel port allocation, loopback aliases and
  RDP credential isolation.

## 2026-06-07 - SSH gateway import/export and repair (v2026.060702)

Completed first-class handling for SSH gateways across configuration workflows.

- **Import/export** - exports now include gateway definitions and imports
  reconcile them by identity, preserving session-to-gateway links between
  machines.
- **Inventory visibility** - routed sessions show a gateway badge, missing
  gateway references show a warning, and Settings now includes a gateway
  overview panel.
- **Repair workflow** - orphaned gateway references can be cleared or reassigned
  to an existing gateway for a whole group of sessions.
- **Security and internals** - gateway secrets remain excluded from exports, and
  the import reconciler plus grouped gateway mutations are covered by tests.

## 2026-06-06 - SSH/SFTP tunnel security and data safety (v2026.060602)

Security and reliability release for tunneled SSH/SFTP, remote editing and
WinRM/RDP cleanup.

- **Host-key verification** - tunneled SSH/SFTP connections now pin and verify
  the real target identity for SSH.NET, Plink and external PuTTY.
- **Remote file safety** - elevated edit uploads restrict temporary files,
  upload fallback preserves originals, and editor upload tracking is atomic.
- **Downloads and deletion** - remote filenames are constrained to the
  destination folder, FTP downloads are atomic, and root deletion is blocked
  including sudo paths.
- **Protocol fixes** - WinRM SSL/certificate options persist correctly, missing
  PowerShell hosts show a clear error, RDP ACL failures are non-blocking, and SSH
  agent protocol/time-out diagnostics are clearer.
- **Cleanup** - orphaned Plink password files are swept at startup, WinRM
  bootstrap secrets are zeroed, dead code was removed, and tunnel reference
  counting is atomic.

## 2026-06-06 - SSH reconnect and tools polish (v2026.060601)

Small release focused on SSH connection behavior and tools readability.

- **Plink reconnect** - failures during the initial Plink connection phase no
  longer trigger automatic reconnect loops.
- **Localization** - SSH probe messages and embedded-session labels are now
  localized in English and French.
- **Tools tab** - externally detected tools are grouped by provider for easier
  scanning.
- **Configuration** - SSH reconnect, keep-alive, tunnel and Plink timings were
  centralized in settings and schema validation.

## 2026-06-05 - External SSH and RDP trust options (v2026.060502)

Security and usability improvements for external PuTTY, RDP and reconnect
surfaces.

- **PuTTY host keys** - external PuTTY launches now honor Heimdall's host-key
  policy by passing known fingerprints through `-hostkey`.
- **RDP server authentication** - added optional per-profile/global strict server
  authentication when NLA is enabled.
- **Session tabs** - right-clicking a session tab exposes profile actions such
  as edit, copy host and copy username.
- **Reconnect accessibility** - SSH reconnect overlays move keyboard focus to
  their primary action when shown.

## 2026-06-05 - WinRM HTTPS and session shortcuts (v2026.060501)

WinRM HTTPS support plus session keyboard and lifecycle fixes.

- **WinRM certificates** - profiles can opt into ignoring certificate
  validation for trusted internal HTTPS hosts with self-signed certificates.
- **Command palette** - `Ctrl+K` opens quick access even while focus is inside
  SSH, VNC or RDP sessions.
- **RDP credentials** - NetBIOS-domain usernames such as `DOMAIN\user`
  auto-connect without prompting again.
- **Reconnect policy** - Local Shell and WinRM no longer auto-reconnect in loops
  when their process exits; network sessions keep recoverable reconnects.
- **Cleanup** - WinRM temporary bootstrap scripts are cleaned at session end and
  startup, including best-effort fallback paths.

## 2026-06-04 - SSH, SFTP and WinRM quality pass (v2026.060403)

Fundamentals release for safer transfers, clearer remote-shell status and
reconnectable diagnostics.

- **SFTP transfers** - downloads and uploads are atomic, sudo saves can recover
  from permission denial, sudo listings are cancellable, reconnect returns to
  the previous folder, and skipped folder downloads are reported honestly.
- **SSH sessions** - automatic reconnect avoids fatal credential errors, `exit`
  closes cleanly, and validation messages are localized.
- **WinRM sessions** - status no longer claims "connected" before handoff, and
  configuration failures are localized instead of exposing raw exceptions.
- **Diagnostics** - failed SFTP/RDP/WinRM connections open a structured
  reconnectable failure panel, and failed reconnect diagnostics remain visible.

## 2026-06-03 - RDP resilience and diagnostics (v2026.060301)

RDP-focused release after runtime validation of connection, fullscreen and
shutdown edge cases.

- **Connection diagnostics** - RDP authentication and extended disconnect
  reasons are classified more accurately, avoiding pointless reconnect loops for
  server-side refusals.
- **Handshake watchdog** - frozen RDP handshakes are cut off cleanly with an
  explicit reconnect/close overlay.
- **Fullscreen and focus** - F11, toolbar and context-menu fullscreen now share
  one implementation, and focus returns to the RDP surface only when appropriate.
- **Reconnect UI** - disconnect code 1800 and administrator-initiated
  disconnects are surfaced, and cancelled auto-reconnect keeps an accessible
  overlay visible.
- **Stability** - fixed two shutdown crash paths, wired `rdpKeepAliveIntervalMs`
  end to end, restored legacy split-layout loading and documented the 6,441-test
  baseline.

## 2026-06-02 - Release packaging baseline (v2026.060201)

Packaging-only release with no functional notes attached to the GitHub release.

- **Standard portable** - published the standard zip for systems with
  Edge/WebView2 already available.
- **Self-contained portable** - published the bundled WebView2 zip.
- **Installers** - published both Standard and SelfContained setup executables.

## 2026-05-30 - FTP FluentFTP migration

Replaced the FTP browser's deprecated `FtpWebRequest` backend and home-grown
LIST parser with FluentFTP `AsyncFtpClient`.

- **Runtime** - added FluentFTP 54.2.0 to `Heimdall.Sftp`; FTP/FTPS operations
  now use true async client APIs, keep the existing `IRemoteBrowser` contract,
  and serialize FTP client access through the existing operation lock.
- **Security** - explicit FTPS now enables FluentFTP data-connection
  encryption while credentialed cleartext FTP still surfaces the existing
  non-blocking warning.
- **Tests** - removed Unix/DOS LIST parser fixtures and replaced them with
  FluentFTP `FtpListItem` mapping coverage. Build green, **5,985 passing**,
  zero warnings.

## 2026-05-30 - TwinShell dead-code removal

Removed a cluster of TwinShell services that were never wired into Heimdall - 
the DI bridges (`HeimdallSettingsBridge` / `HeimdallLocalizationBridge`) and the
inline bootstrapper seed replace them. Supervisor reconnaissance grepped the
exact symbol across all of `src/` and `tests/` (not just the bootstrapper),
which surfaced two domino pairs (`Backup`→`Config`, `BatchExecution`→`Audit`).

- **Deleted (21 files, -3,320 lines)** - `BackupService` / `IBackupService`,
  `ConfigurationService` / `IConfigurationService`, the native `SettingsService`
  class, `ImportExportService` / `IImportExportService`, `BatchExecutionService`
  / `IBatchExecutionService`, `AuditLogService` / `IAuditLogService` and the full
  Audit cascade (`AuditLogEntity`, repository, EF configuration, `AuditLogs`
  DbSet), `JsonSeedService` / `ISeedService`, `BatchExecutionResult` (`867131b`).
- **Kept (proven live)** - the `ISettingsService` *interface* (GitSync /
  HealthCheck / Theme / Backdrop consume it via `HeimdallSettingsBridge`) and the
  whole `CommandBatch` cluster (one of the four PublicId tables, live through
  JSON/YAML sync + DI + tests).

Pure deletion, zero functional change. Build green, **5,979 passing**, zero
warnings. CI run `26662106337` success.

## 2026-05-30 - TwinShell versioned schema runner (F1 + F3)

Replaced the fragile schema-bootstrap path with a versioned `PRAGMA user_version`
runner, closing audit findings F1 (no migration runner - `EnsureCreatedAsync`
never alters an existing DB) and F3 (non-transactional ALTER→UPDATE→CREATE INDEX
that could leave PublicId columns empty on a mid-upgrade crash).

- **`SchemaUpgrader` / `SchemaStep` (new, `src/TwinShell.Persistence/Schema/`)** - 
  reads `PRAGMA user_version`, applies steps with `Version > current` in
  ascending order, **one transaction per step** with the version bump inside the
  same transaction and best-effort logged rollback (`c698961`).
- **Live wiring + dead-code removal** - `TwinShellSchema.Steps` carries one
  idempotent step (GitOps PublicId columns, byte-identical UUID SQL);
  `TwinShellBootstrapper.InitializeAsync` calls `SchemaUpgrader.UpgradeAsync`
  after `EnsureCreatedAsync`. Dropped `EnsureGitOpsSchemaMigrationAsync`,
  `AddPublicIdColumnIfNotExistsAsync`, the design-time factory, the dead EF
  migration and the `EntityFrameworkCore.Design` package (`3cc69f1`).

Fresh DBs (`EnsureCreated`) and legacy DBs both converge via `user_version 0 → 1`.
Convention for the future: any TwinShell schema change is a new
`SchemaStep(N, ...)`, ascending, idempotent, transactional - never an EF migration
or an out-of-transaction ALTER again. **+10 tests** (5,969 → 5,979), build green,
zero warnings. CI run `26656228551` success.

## 2026-05-29 - TwinShell sync hardening

Made the bundled TwinShell sync layer cancellable end-to-end and its export an
authoritative mirror of the DB, closing audit findings J1/J5/J3/J2 and G1/G5/G2.
The layer went from **0 to 24 tests** (`d3d7a1e`).

- **Real cancellation** - `CancellationToken` threaded through `ISyncService`
  import/export, `JsonSyncService` (rollback + rethrow on cancel so GitSync maps
  `Cancelled`), `YamlSyncService`, and every internal GitSync operation
  (clone/fetch/merge/import/export/stage/commit/push) including network abort via
  `OnTransferProgress` / `OnPushTransferProgress`. The visible **Cancel** button
  is no longer cosmetic.
- **CTS race + leak fixed** - `_currentCancellationTokenSource` created /
  assigned / disposed under a dedicated lock (G5); `GitSyncService` is now
  `IDisposable` and disposes its `SemaphoreSlim` + CTS (G2).
- **Export hygiene** - atomic per-file write via `*.tmp` → `File.Move` overwrite
  (J5), collision-safe `Name-{PublicId:N}.json` naming (J3), and orphan cleanup
  so the export folder mirrors the DB across the four managed folders (J2). A
  cancelled export deletes nothing.

**+24 tests** (5,945 → 5,969), build green, zero warnings. First real export
against an existing folder renames every file under the new naming scheme and
removes the old ones - a one-time large git diff, expected.

## 2026-05-29 - CI housekeeping

Migrated the GitHub Actions runner image to `windows-2025` (VS 2026 toolchain)
and bumped the workflow actions to their Node24 majors (`actions/*` v6/v5/v7)
(`b3ab296`). No production change. CI run `26645789164` success (5m38s).

## 2026-05-29 - Terminal transcript: stateful ANSI/VT strip (T-1 D5-bis)

Closing follow-up to the 2026-05-26 UTF-8 transcript decoder (D5). The stateful
UTF-8 decoder fixed multi-byte fragmentation, but the ANSI strip was still a
**stateless** regex applied per chunk, so a VT sequence split across two chunks
(e.g. `\x1b[31` then `m`) leaked into the transcript in cleartext.

- **`StreamingAnsiStripper` (new, `src/Heimdall.Terminal/Logging/`)** - a pure
  char-level state machine (`Normal` / `AfterEsc` / `Csi`) that buffers an
  incomplete escape sequence between `Strip()` calls. API `Strip()` / `Flush()`
  / `Reset()`, with `Flush()` discarding any pending partial. Invalid chars are
  replayed in `Normal` via a `bool consumed` return (index not advanced), which
  reproduces the regex backtrack exactly, ESC-then-ESC included (`0d12a37`).
- **Strict regex equivalence proven by oracle test** - the test reuses the old
  `AnsiEscapeRegex` pattern as the reference on a self-contained token corpus
  plus 500 pseudo-random inputs (seed `20260529`). The regex's OSC-body quirk
  (`]` captured by the Fe class before the OSC alternative) and the `ESC7` /
  `ESC8` passthrough are **preserved deliberately** - D5-bis only addresses
  fragmentation.
- **`EmbeddedSshView` integration** - `_transcriptStripper` wired into
  `WriteToTranscript`, unconditional `Flush` residue on
  `StopTranscriptInternal`, and `StartTranscript` reordered so the old
  transcript flush runs *before* the decoder/stripper `Reset()`. The dead
  `AnsiEscapeRegex` field and its `using` were removed.

Test-only risk profile: 1 production file touched (`EmbeddedSshView`) + 2 new
files. Six new tests (corpus + random equivalence, fragmentation invariance over
every cut point, cross-chunk CSI, Flush discard, Reset, invalid ESC). Build
green, **5,928 passing**, zero warnings. Latent out-of-scope: OSC body leak +
ESC7/8 passthrough in the transcript (minor, never requested).

## 2026-05-28 - CI deflake bundle + Citrix launcher resolution

Two pair-architect chantiers: re-greening CI on master after the Citrix merge,
and a Citrix Workspace App launcher-resolution + inline sign-in spike.

### CI deflake bundle (3 commits)

- **`WpfTestHost` startup timeout 10s → 60s** (`dc0acbe`) to absorb WPF + DI +
  ThemeForge + TwinShell DB-seed init latency on the GitHub Actions Windows 2025
  runner. Resolves all 79 `Heimdall.App.UiTests` failures at once.
- **`CommandCredentialProvider` test timeout bump** - first a surgical single-test
  bump (`59db3f1`, quickly superseded), then a structural refactor (`8b90d5f`)
  introducing a local `CreateProvider` factory with `TestTimeoutMs = 60000`
  routing ~30 test sites; production code untouched (`timeoutMs` default stays
  10s). Final CI run on `8b90d5f` green in 6m24s, 5,897/5,897 (filter
  `Category!=CIUnstable`). The deblock was achieved purely by timeout bumps - no
  new `CIUnstable` tags added.

### Citrix launcher resolution + inline sign-in (`19a8cf6` merge, `92f803a`, `248f20d`)

- **StoreBrowse / SelfService resolution on CWA 2507+** (`92f803a`) - handles the
  new `AuthManager` / `SelfServicePlugin` subfolders via a pure
  `BuildCitrixLauncherCandidates` helper, covered by 4 xUnit tests.
- **Inline embed of the Workspace sign-in window** (`248f20d`, Option 2b) - when
  the sign-in window is foreground, capture is done by diffing window handles
  rather than PID (so apps launched in a shared `wfica32` session are caught),
  cancellation propagated to `WatchForSessionAfterAuthAsync`, fire-and-forget
  observed via `_authWatchTask` / `_authWatchCts`, dedicated i18n key
  `CitrixAuthSignInHint` (EN + FR).

Runtime validation **not performed** - CWA is absent from the current dev box
(`Test-Path` negative on all 8 candidates). Residual risk vs master: nil (every
untested path falls back to external mode). Build green, zero warnings.

## 2026-05-27 - Release.bat encoding fix

- **`Release.bat` ASCII + CRLF + `REM`** (`a48d23a`) - an em dash ` - ` (UTF-8
  `e2 80 94`) on line 2, LF-only EOLs, and `::` comments combined to make
  `cmd.exe` misread the file under its OEM codepage, break the `::` label, and
  eventually evaluate `Heimdall` as a command. Fix: 3 comment lines
  reworded (`::` → `REM`, ` - ` → `-`), EOL converted to CRLF, pure ASCII, no BOM.
  No `.cs` touched, tests unchanged, build green.

## 2026-05-26 - Terminal/ConPTY quality audit (T-1) + release v2026.052601

Pair-architect quality audit of the terminal subsystem (audit report
`docs/audit/audit-terminal-conpty-2026-05-25.md`). Verdict: 0 P1 / 8 P2 / 19 P3.
Closed 8/8 P2 and 14/19 P3 across an 8-chunk audit, then the deferred D-backlog.
Release **v2026.052601** (`860eccf`) was cut between the audit and the D-backlog.

### 8-chunk audit (P2/P3 close, spanned 2026-05-25 → 26)

- **Session lifecycle cleanup hardened** (`e71a476`, A1 - P2-1/5/6).
- **Session event-callback safety** (`f061345`, A2 - P2-3).
- **WebView2 trust boundary + dispatcher hygiene** (`d48e3dc`, B - P2-4 / D3 / D15 / D16).
- **Stateful Telnet parser + `IsRunning`** (`0d3fba7`, C - P2-2 / D17).
- **SmartPasteGuard Windows/PowerShell coverage** (`1b0fda4`, D - P2-7 / D18).
- **`Heimdall.Terminal.Tests` project introduced** (`4346d97`, E1 - D19).
- **Dedicated session tests** (`6299a78`, E2 - P2-8).
- **P3 quick-win sweep** (`9f38c89`, F). Test count 5,847 → 5,879.

### Deferred D-backlog (5 commits)

- **Clamp resize values + dedup failure logs** (`e4bf9e1`, D4) - pure
  `ResizeFailureLogThrottle` component (`{Skip, LogCurrent,
  LogRepeatSummaryThenCurrent}`, thread-safe), dedup signature excludes
  dimensions so a terminal drag cannot bypass it; `Math.Clamp(value, 1, 999)`
  in `ResizeSession`. +8 tests → 5,887.
- **Localize embedded terminal page strings** (`d9c9241`, D13) - pure
  `TerminalHtmlLocalizer` substitutes 3 markers in `terminal.html` with
  context-aware encoding (`WebUtility.HtmlEncode` for HTML, `JsonSerializer`
  for the JS literal) and explicit EN fallback. 3 new locale keys. +9 → 5,896.
- **Stateful UTF-8 transcript decoder** (`73f7e90`, D5) - pure
  `StreamingUtf8Decoder` wrapping `Encoding.UTF8.GetDecoder()` via the
  single-pass `Decoder.Convert(...)`; only the `WriteToTranscript` site had real
  multi-byte fragmentation risk. +10 → 5,906.
- **`CancellationToken` through `ITerminalSession.StartAsync`** (`c8b0d0f`, D1) - 
  optional trailing token (BCL convention). ConPty/PipeMode bail out via
  `ThrowIfCancellationRequested()`; Telnet links the token to its internal CTS,
  making the TCP connect truly cancellable. 4 call sites + 2 test fakes aligned.
  +3 → 5,909.
- **WinRM credential plaintext reduction** (`f81825b`, D8) - `byte[]` +
  `CryptographicOperations.ZeroMemory` end-to-end instead of `SecureString`
  (deliberate deviation: MSFT discourages `SecureString` on modern .NET and
  DPAPI consumes `byte[]` anyway). New `DpapiProvider.UnprotectToBytes` /
  `ProtectBytes`, `HmacIntegrity.UnprotectToBytesWithHmac`,
  `CredentialProtector.UnprotectToBytes`. +9 → 5,918.

### Housekeeping

- **CI flake tags** - `ConPtySession` startup test (`601b0cc`) and
  `TcpPingViewModel` mixed-results test (`d929b81`) tagged
  `[Trait("Category", "CIUnstable")]` (GHA Windows runner timing).
- **HEAD secret scrub** (`629db10`) - redact internal hostnames and an employee
  id from `HEAD`.
- **Docs sync** (`39c98c0`) - test/project counts post-T-1.

Build green, zero warnings. Test count 5,847 → 5,918 over the chantier.

## 2026-05-25 - SFTP/FTP/file-server audit + EmbeddedSftpView MVVM refactor (AD-1)

Two quality audits (SFTP/FTP core, then the App-side SFTP/FTP layer) plus the
AD-1 MVVM refactor of `EmbeddedSftpView`. ~40 commits; grouped below by theme.

### SFTP/FTP core hardening

- **Binary-safe sudo download/upload via base64** for both edit and embedded
  paths (`814bbfb`, `466db09`).
- **Symlink-safe delete + partial-download cleanup** in `SftpBrowser`
  (`a19a76a`), recursive directory delete + symlink/timestamp parsing fixes in
  FTP (`b240412`).
- **Remote-edit auto-upload trailing-edge debounce** so the last save in a burst
  is never lost (`5680d2e`); edit temp-file cleanup on failure + stop on
  duplicate session (`84c4e8d`); confirm remote save before clearing the
  modified flag (`63a11c3`).
- **Temp-dir leak closed + transfers serialized** (`592cbf7`); error-reset timer
  disposed and state reset on failed reconnect (`7a5f2a3`); native transfers
  cancellable without crashing (`c9f628e`).
- **Sudo auth via stdin password feed** with clear failure surfacing
  (`6b2a7e9`, `e5374f8`); `SftpHandler` input validation (`f03e3a0`).
- **Local file browser** - recursion + path-containment hardening (`fef54af`),
  filesystem I/O moved off the UI thread (`213a222`).
- **File server / TFTP** - TFTP handling + HTTP response headers hardened
  (`431f8a7`), magic numbers replaced + start guarded (`e45d4af`), a
  TFTP-unauthenticated warning surfaced on share start (`5fdb736`).

### AD-1 - EmbeddedSftpView MVVM refactor

Drove the view from bindings/commands instead of code-behind (code-behind
1623 → 1145 lines): selection-free and selection-based actions bound to commands
(`253b58d`, `70b75b3`), visual state via triggers (`3631f73`), transfer
orchestration moved to the ViewModel (`f6ca235`), toolbar/connection buttons
binding-driven (`0adb687`), localization migrated to `{loc:Translate}`
(`f2cc67c`), MVVM split documented (`0ff5a9c`). Toolbar + disconnect-overlay UX
polish (`c2a72bc`).

### RDP

- **DPI scale tables consolidated onto `RdpDisplayHelper`** (`119b8b6`).

Tests covered (`a8e2ae5`, `da4590f`). Build green, **5,847 passing**, zero
warnings, EN/FR locale parity preserved.

## 2026-05-24 - Quality audit wave: splits, SSH/tunnel, RDP/ActiveX, i18n gate

A wide audit day across four subsystems plus a new RDP domain field.

- **Split-system audit closed** (`689ea44`, S1-S10 / S12).
- **SSH/tunnel audit** (`8911803` chunks A/B/D/E; `587abe6` H4-H7 final
  hardening) - `FailureClassifier` connection-error classification hardened
  (`4c4ef75`), `KnownHostsParser` multi-colon host tokens validated (`dbdc87f`).
- **RDP/ActiveX audit** - MsTscAx event sink guarded against subscriber
  exceptions (`617c78f`), keyboard-hook callback guarded (`15b54c1`), external
  credential autofill decoupled from the connect-scoped token (`e28d1a9`),
  negative monitor indices rejected in `ValidateMultimon` (`29bb0ad`), the
  non-functional `selectedmonitors` fallback removed (`5c6af8b`), `.rdp`
  generation hardened with explicit CRLF + field validation (`069db12`),
  `EmbeddedRdpView` event-handler/timer lifecycle hardened (`6f13285`),
  connectivity-test invalid-input outcomes localized (`2e5dc8f`), `LastError`
  set on Connect failure + credential-dialog logging trimmed (`099c196`),
  magic numbers named (`75b4820`), dead constants/test relocations (`8ae4f6c`,
  `680b3d3`, `ed03f9e`), stale comments corrected (`55ff6e8`). New RDP coverage:
  disconnect-reason decoder, `RdpSelectedMonitorValidator`, `RdpShortcutParser`,
  external credentialed decrypt-failure (`db27634`, `0acf6f4`, `f29fb68`,
  `86c13e9`).
- **Explicit RDP domain field** added to the ServerDialog with runtime wiring
  (`d0c34d6`, `b357ff1`).
- **i18n gate** - XAML `{loc:Translate}` keys now gated against the locale file
  in CI (`73ba1ae`); missing RDP auto-reconnect / keep-alive labels added
  (`0dabd79`).
- **Polish** - reconnect-overlay message inset (`198edc1`), empty band above the
  first card on Settings sub-tabs trimmed (`198f097`). The SSH-gateway `12152`
  WS-Man limitation documented as environmental (`7c13fe6`).

Build green, zero warnings, EN/FR locale parity preserved. *(Per-chantier test
baseline for this day not recovered from git - backfill if strict convention
parity is wanted.)*

## 2026-05-23 - WinRM-via-gateway + tunnel ref-count fixes + Settings UX

Releases **v2026.052301** (`26f40c8`), **v2026.052302** (`eb20d94`),
**v2026.052303** (`3030ed9`).

- **WinRM-via-gateway** - WinRM profiles can route through an SSH gateway
  (`b406c11`), with gateway selection in the profile UI (`9bf72bb`). HTTP-only;
  `WinRmUseSsl` + gateway is rejected.
- **Tunnel reference-count leak closed** on every protocol exit path: RDP
  (`29b99d2`), SFTP (`cb703c1`), SSH.NET + Plink (`2d3bdff`), external PuTTY
  (`7785e64`).
- **WinRM polish** - ServerDialog UI + connection-path diagram (`3fbe7e2`);
  credential bootstrap no longer aborts on Windows PowerShell 5.1 (`ba1d062`).
- **Stability** - close-time `NullReferenceException` with active sessions
  prevented (`79837dc`); terminal `convertEol` applied once the pipe session is
  attached (`0e0e632`).
- **Settings UX overhaul** - search reworked to locate and highlight a setting
  (`3a66e3f`), per-tab validation error badges (`62129f0`), validation feedback
  fix (`56eea3c`), RDP tab segmented (`9b2a7e8`), Advanced tab restructured with
  server import/export relocated (`da87b53`), RDP resolution-preset labels
  (`66f34f0`), missing accessibility labels (`029a4b8`).
- **Docs** - slow-server RDP cutoff capture procedure
  (`docs/repro/...`, `498c875`); optional SSH-gateway routing for WinRM in the
  README (`ccceeb0`).

Build green, zero warnings, EN/FR locale parity preserved. *(Per-chantier test
baseline for this day not recovered from git.)*

## 2026-05-22 - WinRM 9th protocol completion + NLA parity + RD Gateway UI

Release **v2026.052201** (`7fe7bd1`). WinRM lands as the 9th protocol (ConPTY +
`Enter-PSSession`, credential injected via a self-deleting `.ps1` bootstrap).

- **WinRM runtime** - profile/config/UI support (`6dcc0a1`), launch bootstrap
  (`b55117f`), connection dispatch + embedded runtime wiring (`e3114bc`),
  PowerShell launch correctness (`d0755b2`), transport preflight check
  (`f3ad97c`) with revocation false-negatives avoided (`4dd6c74`).
- **RDP** - RD Gateway exposed in the UI and applied for embedded sessions
  (`fb3aade`); embedded RDP authentication level aligned with the `.rdp`
  generator, i.e. **NLA #16 external parity** (`074c70b`); RDP auto-reconnect
  cancelled when the SSH gateway cannot reach the target (`ec96ecd`); chained
  gateway-unreachable diagnostic emitted (`9460162`).
- **ServerDialog restructure** - four-tab layout (`9afb5a2`) with per-protocol
  visibility + per-tab error badges (`8670873`), duplicate adorner text fixed
  (`c63df2b`), freely resizable with single-level tab scrolling (`a288aeb`).
- **RDP Options sub-tabs** - split into four sub-tabs (`6877e40`) with a
  segmented look, spacing/sectioning/focus refinement (`c8cbf14`, `ecd7e00`),
  roomier focus ring on checkboxes/radios (`617d7f5`), `InputBorderBrush`
  outline (`598f87b`), session-tree left inset (`1369d81`).
- **Repo hygiene** - `.gitattributes` added + EOLs normalized to LF
  (`f3b5248`); `CLAUDE.md` kept local/gitignored (`936ff81`); README/CLAUDE.md
  refreshed for WinRM (`716b34f`, `d7a1ddb`).

Build green, zero warnings, EN/FR locale parity preserved. *(Per-chantier test
baseline for this day not recovered from git.)*

## 2026-05-20 → 21 - ThemeForge theme engine migration + accent tint selector

Heimdall's bespoke theme engine was replaced by the private `ThemeForge.Theme`
NuGet package (16 canonical themes, app default `Drakul`).

- **Package consumed from GitHub Packages** (`a16f34e`); CI offline NuGet source
  + package-token plumbing for the vulnerability scan (`d55d745`, `8bfe27e`).
- **`HeimdallThemeService`** added as the app wrapper around
  `ThemeForge.Theme.ThemeService`, preserving Heimdall's compatibility surface
  (`ApplyTheme`, `CurrentTheme`, `ThemeRevision`, `ThemeChanged`) (`274d73f`).
- **`HeimdallThemeBridge` adaptation layer** (`a336208`) re-expresses Heimdall's
  app brush keys on ThemeForge color slots; the app is switched onto the
  ThemeForge engine (`b97017e`), the theme selector rebuilt on ThemeForge
  palettes (`c9ba6f3`), and the WebView2 background retargeted to the ThemeForge
  slot (`8735e6a`).
- **Accent tint selector** - the ThemeForge accent tint wired through
  `HeimdallThemeService` (`9b10b48`) and exposed as a 9-tint selector in
  Appearance settings (`87072dc`).
- **Post-migration regression sweep** (`9df0226`) - form controls given a
  contrasted resting border (`6b2d387`), dialog cards pointed at the existing
  `CardBrush` (`db77296`).
- **Adjacent fixes** - `OnLoginComplete` COM event DISPID corrected (`9b59cf7`),
  RFC 8332 RSA-SHA2 host-key algorithms recognized (`be4c904`), DNS pre-warm
  task exceptions observed (`6532806`), health probe throttle scoped per cycle +
  CTS disposal deferred (`62a084b`), SSH forwarded-port failures captured for
  diagnostics (`0d5fa38`), gateway-to-target unreachable reported in the RDP
  disconnect overlay (`04b5792`), pane-host detach skipped during shutdown
  (`5b8deab`), generic session-overlay actions routed by tab scope (`7e9a9db`).
- **Docs** - ThemeForge migration documented + agent guidance versioned
  (`cca0c4c`, `f9ab25b`).

Build green, zero warnings, EN/FR locale parity preserved. *(Per-chantier test
baseline for this day not recovered from git.)*

## 2026-05-17 - UX/polish series + Session Health Monitor + sidebar compaction

Ten commits across four chantiers. Tests baseline moved from 5,500 to **5,557 passing + 6 skipped** (+57 covering localizers, the extended `ServerStatusToColorConverter`, ViewModel change-notification, the full health monitor pipeline including port resolver / gateway short-circuit / probe state machine, and the new Settings validation). Locale parity now **5,543 keys EN/FR** (+22 keys this session).

### WCAG visual contrast pass (3 commits)

The 7 light-pastel-accent Dracula variants were painting `#FFFFFF` on light accent backgrounds for the PrimaryButton, CheckBox glyph, and RadioButton dot - roughly 2:1 contrast where WCAG AA requires 4.5:1. A follow-up sweep also found 17 sites painting semantic text in the raw `SuccessBrush`/`WarningBrush`/`ErrorBrush` instead of the WCAG-tuned `*TextBrush` variants, which under-read on the 5 light themes.

- **`TextOnAccentBrush` rebased to the theme background color** for DraculaPro, Drakula, Blade, Buffy, Bathory, Lincoln, VanHelsing, and Morbius, lifting button text contrast from ~2:1 to 5.5-7.6:1 (`fd637cd`). Akasha and Striga already followed this pattern; the fix generalized it.
- **CheckBox check glyph and RadioButton inner dot** switched from `TextPrimaryBrush` to `TextOnAccentBrush` so they remain legible on the same pastel accent fills when checked (`b048d5d`).
- **17 status text usages switched to `*TextBrush`** across `MainWindow.xaml`, `EmbeddedRdpView.xaml`, `ServerDialog.xaml`, `CommandLibraryView.xaml`, and seven other tool/dialog views (`7ab73ed`). On dark themes the `*TextBrush` keys are identical to the plain semantic brushes, so the change is invisible there and corrects only the light themes.

### Command Palette (Ctrl+K) overhaul (3 commits)

- **Phase A - Unified fuzzy ranker** (`dfd349f`): the old `TryParseToolCommand` (87 lines) early-returned on any tool-prefix match, hiding server matches that shared a prefix, and only matched tools by their `CommandPrefixes`. The new pipeline isolates explicit argument-bearing invocations (`ping 8.8.8.8`, `subnet 10.0.0.0/8`) for early return, then scores tools (localized label + aliases + category), external tools, and servers in one pass before sorting and taking the top 20. Queries like `calculator`, `formatter`, or `encoder` now surface the matching tool while server fuzzy matches still appear alongside. Split into 4 focused helpers: `TryParseExplicitToolInvocation`, `ScoreToolDescriptor`, `BuildToolPaletteItem`, `BuildExternalToolItem`.
- **Phase B - Snippets indexed in the palette** (`9ba0bc0`): the 500+ TwinShell action library was previously unreachable from Ctrl+K. The palette refreshes a per-open snapshot via a scoped `IActionService`, scores snippets by Title (full weight), Tags (full weight), Description and Category (halved), and routes selection to a clipboard copy + status message - snippets are clipboard-only, never split, connect, or interrupt the active session. The dispatch path intercepts `snippet-*` Ids before any split/connect routing so a snippet cannot accidentally open a tab or merge a pane. `ResolveSnippetCommand` falls back Windows template → Linux template → first example → action title. Locale keys `PaletteSnippetsHeader` and `PaletteSnippetCopied`.
- **Phase C - Visual section headers** (`9211bb5`): the flat ListBox now consumes a `CollectionViewSource` with a `PropertyGroupDescription` on `Group`. A new `PaletteGroupHeaderConverter` normalizes empty Group values (most ad-hoc and ungrouped servers) to a localized `Servers` / `Quick Connect` fallback so no untitled section ever renders. The textual `· {Group}` suffix on each row was removed - headers carry the categorization now. Locale keys `PaletteQuickConnectHeader` and `PaletteServersHeader`.

### Session Health Monitor (3 commits)

New background reachability monitor that probes the inventory on a Timer and surfaces per-server reachability in the sidebar. Disambiguation note: distinct from `Heimdall.Ssh.ServerHealthMonitor`, which polls CPU/RAM/disk on connected SSH sessions via shell commands - this new service operates on the inventory before/instead of connecting, via raw TCP.

- **Phase 1 - Core service + state model + tests** (`62fd036`): new `Heimdall.Core.SessionHealth` namespace ships `HealthStatus` (Unknown/Probing/Up/Down), `HealthState` (immutable record with `LastCheckUtc`/`LatencyMs`/`Reason`), `IHealthProbe` (test seam), and `TcpHealthProbe` (default implementation with bounded `CancellationTokenSource.CancelAfter` timeout and `SocketError` → reason-tag classification). `Heimdall.App.Services.SessionHealthMonitor` loads the latest inventory from `IConfigManager.LoadServersAsync` on every Timer tick, runs throttled parallel probes through a `SemaphoreSlim` (default 10 concurrent), and re-arms its Timer when `IConfigManager.SettingsChanged` fires so the user can toggle Enabled or change the interval without restart. Gateway-fronted servers (`SshGatewayId != null`) and protocols without a TCP probe port (Citrix, Local Shell) short-circuit to Unknown without consuming a probe slot. State for servers removed between cycles is evicted from the in-memory dictionary. 4 new `AppSettings`: `SessionHealthMonitorEnabled` (default true), `SessionHealthCheckIntervalSeconds` (60), `SessionHealthProbeTimeoutMs` (2000), `SessionHealthMaxConcurrent` (10). 20 unit tests cover the protocol → port resolver, every short-circuit path, Probing/Up/Down event ordering, inventory eviction, and the disabled-state branch.
- **Phase 2 - Sidebar UI integration** (`1a653ca`): a new observable `ServerItemViewModel.HealthState` is fed via `IUiDispatcher.InvokeAsync` on every `StatusChanged` event so the background timer thread never touches WPF bindings directly. `ServerStatusToColorConverter` was extended from 2/3 to 3/4 binding values, accepting an optional `HealthState` as `values[2]`; when the server is in a non-active connection state, the dot color comes from the live health verdict (`Up`→Success, `Down`→Error, `Probing`→Warning, `Unknown`→TextDisabled), and active state colors keep their existing meaning. Old call sites that still pass 2 or 3 values fall back to the legacy connection-type palette - the converter change is fully back-compatible. A new static `HealthReasonLocalizer` centralizes tooltip formatting and reason-tag translation (e.g. `"Reachable (42 ms) · 14:32:55"`). 12 new locale keys (4 statuses + 7 reasons + "never"), 17 new tests.
- **Phase 3 - Settings UI** (`fa375a6`): the 4 settings are mirrored on `SettingsViewModel` as `[ObservableProperty]` fields with `[Range]` validation matching the runtime clamps (interval 15-3600 s, timeout 250-30000 ms, concurrent 1-50). A new Health Monitor group lands in `Settings → Advanced` right after Timeouts (1 CheckBox + 3 int fields in a 2×2 grid, copied from the Timeouts donor pattern). The Settings search bar gains keywords `health`, `monitor`, `probe`, `reachability`, `santé`, `sondage`. Save flow piggybacks on the existing `Save Settings` button; `SettingsChanged` was already wired in Phase 1, so toggling Enabled or changing the interval re-arms the monitor without restart. 5 new locale keys, 3 new tests covering the load/save mirror and out-of-range validation rejecting Save.

### Sidebar toolbar compaction (1 commit)

The Sessions sidebar wasted a full row (~44 px) on a 4-button toolbar (Add, Import, Expand All, Collapse All) under the search box (`83d1630`). The layout collapses to a single row: search takes the remaining width (`MinWidth=120` to stay usable on narrow sidebars), **Add** stays inline as the primary 1-click action, and the three less-used actions move behind a kebab `⋮` (Segoe MDL2 `E712 MoreVertical`) overflow button - Import becomes a submenu, Expand All and Collapse All become direct MenuItems. The filter result count `Mw_FilterResultCount` moves to a hint `TextBlock` that collapses to 0 height when no filter is active (the existing visibility toggle in `MainWindow.xaml.cs` line 838 still drives it). `OnImportButtonClick` renamed to `OnSidebarOverflowClick` (same body, generic name). One new locale key (`TooltipSidebarOverflow`).

Build green, **5,557 passing + 6 skipped**, locale parity **5,543 keys EN/FR** (+22 this session).

## 2026-05-16 - Bulk password update

- **Bulk edit password** - multi-select servers (Ctrl+Click / Shift+Click) → right-click → Edit → Password applies the same DPAPI+HMAC encrypted password to all selected sessions, regardless of protocol. The dialog uses a double PasswordBox (password + confirmation) to prevent typos. The new password is encrypted once via `CredentialProtector.Protect()` and written to the protocol-specific encrypted field (`RdpPasswordEncrypted`, `SshPasswordEncrypted`, `FtpPasswordEncrypted`, `TelnetPasswordEncrypted`, or `VncPassword`) based on each session's `ConnectionType`. Follows the existing `ExecutePersistedBulkMutationAsync` transaction pattern. Affected files/classes: `ServerListViewModel.Bulk.cs`, `ServerBulkEditPasswordViewModel`, `ServerBulkEditPasswordDialog`, `ContextMenuFactory`, `IDialogService`, `WpfDialogService`, locales (8 new keys EN/FR).

Build green, **5,500 passing + 6 skipped**, locale parity **5,505 keys EN/FR**.

## 2026-05-12 - RDP improvement series: per-profile settings, multimon validation, Auto parity, autofill observability

Four focused RDP follow-ups closed latent runtime drift, made invalid monitor topology recover without blocking the user, aligned external `.rdp` Auto mode with embedded behavior, and improved credential-autofill diagnostics without changing fail-closed matching.

- **Per-profile resize enable delay honored at runtime** - embedded RDP now resolves `RdpResizeEnableDelayMs` as profile value when non-null -> global `AppSettings.RdpResizeEnableDelayMs` -> hardcoded 10,000 ms fallback, through the pure static `EmbeddedSessionManager.ResolveRdpResizeEnableDelayMs` helper. Profile `0` is a legitimate user choice that disables the post-connect resize lockout, negative profile values clamp to `0` at runtime while schema/dialog validation rejects them, and a negative global setting falls back to the hardcoded default with a Warning log. The per-profile schema maximum was aligned with the global setting (`30,000` -> `60,000` ms). Affected files/classes: `EmbeddedSessionManager`, `ServerProfileDto`, `SchemaValidator`, `ServerDialogViewModel`, settings UI tests. Commit `038992f`.
- **Multimon topology validation and non-blocking fallback** - connect-time validation now runs through the pure `RdpDisplayResolver.ValidateMultimon` path and `RdpMultimonValidation` records before ActiveX settings are applied. A single-monitor host with Multimon requested, or any `selectedmonitors` index greater than or equal to the host `MonitorCount`, falls back to single-monitor mode; an empty selected-monitor list still means "use all monitors." The fallback surfaces as a localized status message through the existing reconnect status channel (`EmbeddedRdpView.StatusTextBlock`), not a modal, with new keys `RdpMultimonFallbackSingleMonitor` and `RdpMultimonFallbackInvalidSelection`. Affected files/classes: `RdpDisplayResolver`, `RdpMultimonValidation`, `EmbeddedSessionManager`, `EmbeddedRdpView`, locales, RDP display tests. Commit `2e9b938`.
- **External `.rdp` Auto mode aligned with embedded Auto** - embedded Auto remains the reference contract, and external Auto now writes `smart sizing:i:1`, forces `use multimon:i:0` regardless of the profile flag, writes `screen mode id:i:1`, and emits deterministic primary working-area dimensions snapped to a multiple of 4 via `RdpDisplayHelper`. `RdpFileOptions` gained explicit `ScreenMode` and `EmitDisabledMultiMonitor` fields so `RdpProfileResolver` decides Auto semantics while `RdpFileGenerator` stays a dumb writer. Affected files/classes: `RdpProfileResolver`, `RdpDisplayResolver`, `RdpDisplayHelper`, `RdpFileGenerator`, `RdpHandler`, profile resolver/file generator tests. Commit `ae0dd70`.
- **Credential autofill observability without credential leakage** - `CredentialAutofill` now emits one structured Debug entry per autofill attempt with broker window title, handle, PID, process name, rejection reason or accepted marker, plus an Info outcome line and Warning-level logging for enumeration exceptions. Strict host-title fail-closed matching is unchanged. The same pass scrubbed identity fields from RDP connect diagnostics in `RdpActiveXHost.SetCredentials` and `EmbeddedRdpView` so logs no longer include `user=`, `domain=`, or `hasPassword=`. Affected files/classes: `CredentialAutofill`, `RdpActiveXHost`, `EmbeddedRdpView`, credential-autofill tests. Commit `1d7c78c`.

Build green, **5,505 passing + 6 skipped**, locale parity **5,491 keys EN/FR**.

## 2026-05-11 - RDP scrollbar root cause fix and sidebar UX pass

Tonight's pass closed the RDP scrollbar investigation with a resolver-level fix and made the production-sized session sidebar easier to scan.

- **RDP scrollbar fix** - `RdpDisplayResolver.cs` now resolves `RdpResolutionMode.FitWindow` with `smartSizing: true` (`reason: explicit-fit-window-scaled`). The old FitWindow path used `smartSizing: false`, so MsTscAx rendered the remote desktop at native pixel size; on real Windows RDP servers, when that desktop exceeded the AxHost client rect, Windows painted non-client scrollbars. The attempted Win32 workaround (`RdpActiveXHost` stripping `WS_HSCROLL | WS_VSCROLL` via `EnumChildWindows` plus a 12-second `DispatcherTimer`) lost to MsTscAx's own layout loop, which re-applies the bits every layout pass. The resolver flip trades a small amount of bitmap scaling at non-integer ratios for scrollbar-free FitWindow semantics; Fixed mode remains available for pixel-perfect native rendering, explicit Smart Sizing remains available as a named scaled mode, and the strip plumbing remains as defense in depth for the remaining non-smart modes.
- **Sidebar UX pass** - `MainWindow.xaml` now gives the Sessions sidebar a two-row toolbar (full-width search first, icon-only actions second), including an icon-only Import button. `SidebarDisplayNameFormatter` preserves the head of long names and ellipsizes only trailing parenthesized suffixes (`MaxLength = 40`, Unicode `\u2026`), `WindowUIState.DefaultSidebarWidth` moved from 260 to 320 px, the `(No group)` drop zone is visually toned down, and `TreeViewIndentGuideBrush` was added across all seven Dracula variants for hierarchy guides. Folder and leaf row density now differ more clearly, with about 25 tests covering `SidebarDisplayNameFormatterTests`, `RdpDisplayResolverTests`, and the post-connect strip timer.

## 2026-05-09 - SSH/RDP audit follow-up

Fresh audit pass over the SSH and RDP stacks after the 2026-05-05 closure.
Three findings shipped (1 P1, 2 P2); no P0. Build green, +3 tests.

- **`.rdp` file ACL applied atomically (P1).** `RdpFileGenerator.WriteToFileAsync`
  used to write the file with the parent directory's inherited ACL and apply
  the restrictive ACL afterwards - a brief TOCTOU window where another local
  process could read host/user/gateway data. The path now routes through the
  new `SecureFileWriter.WriteAndProtectAsync` helper (async sibling of
  `WriteAndProtect`) so the restrictive ACL is set at file-creation time. The
  previously private `ApplyRestrictedAcl` helper is gone. A regression test
  pins the new behaviour: `WriteToFileAsync_AppliesRestrictedAclAtCreation`
  asserts that immediately after creation, inheritance is disabled and only
  the current user, Administrators, and SYSTEM are present.
- **Host-key fingerprint comparison unified on `ConstantTimeEquals` (P2).**
  `HostKeyTrustService.Verify` / `Trust` / `Import` previously used
  `string.Equals(..., Ordinal)` while `HostKeyStore.ConstantTimeEquals`
  (FixedTimeEquals-backed) sat right next to it. Fingerprints are not secret
  so this is defense-in-depth, not a load-bearing mitigation, but the
  inconsistency invited copy-paste drift. The four sites now share the same
  helper; `SECURITY.md` reflects the broader scope.
- **Plaintext-credential limitation reaffirmed (P2).** Audit confirmed the
  `SECURITY.md` "Credential lifetime in managed memory" section already
  covers the three remaining surfaces (RDP `put_ClearTextPassword`, SSH
  password auth, `CredentialAutofill` `WM_SETTEXT`). No code change - the
  limitation is inherent to .NET's immutable `System.String` and the COM/UIA
  marshalling on credential entry points. Mitigation remains workstation
  lock; `SecureString` does not provide stronger guarantees on modern
  Windows.

## 2026-05-05 - SSH/SFTP/FTP security audit closure

Pair-architect security cycle closing the consolidated SSH/SFTP audit plan
(`archive/2026/ssh-sftp-audit/audit-ssh-sftp-action-plan.md`). 15 items shipped across P0/P1/P2, with
FTP coverage and cleartext-warning work closing the final deferred item.

Security hardening:

- **Gateway-aware tunnel reuse** - reusable tunnels now match on remote target,
  forwarding mode, and a collision-safe gateway chain key built from stable
  gateway IDs and a versioned SHA-256 hash. Overlapping private networks behind
  different bastions no longer share the same local tunnel.
- **Plink host-key fail-closed** - Plink fallback paths use
  `PlinkHostKeyDecider` plus injectable `IPlinkHostKeyProbe`; if Heimdall
  cannot resolve a stored or safely probed fingerprint, the connection fails
  with `SshFailureCode.HostKeyUnavailable` instead of falling back to the
  PuTTY/Plink cache.
- **Compile-time host-key dependencies** - production SSH/SFTP/tunnel/sudo
  entry points now require non-null `HostKeyStore` and `IHostKeyVerifier`
  dependencies. `RejectingHostKeyVerifier` is the safe fail-closed verifier;
  `AutoAcceptHostKeyVerifier` remains isolated to tests that explicitly need
  first-use acceptance.
- **Typed sudo permission handling** - sudo escalation in the SFTP view now
  triggers only on typed permission-denied exceptions, removing the old
  substring heuristic that treated generic `Failure` messages as permission
  denials.
- **Sudo edit verifier caching** - sudo edit sessions cache the pinned
  verifier created when the file is opened. A host-key rotation during
  auto-upload emits `HostKeyRotatedDuringUpload`, closes the edit session, and
  does not silently re-prompt.
- **Mid-session security events** - `SftpBrowser` and `SshShellSession` expose
  typed `SshSessionSecurityEvent` values via `SshSessionFailureDispatcher`;
  SSH auto-reconnect is suppressed on host-key mismatch signals.
- **Sudo upload cleanup** - privileged uploads split the write and cleanup
  commands so `/tmp/.heimdall_*` files are removed from a `finally` path even
  when `sudo tee` fails.
- **External editor launch** - the default editor resolves to the absolute
  Windows Notepad path and launches with `UseShellExecute=false`, avoiding
  file association surprises for privileged temp files.
- **Known hosts importer** - the app-side importer now mirrors the core
  streaming `TextReader` path, refuses files above 50 MB, and reports typed
  `FileTooLarge` / `FileReadError` diagnostics.
- **Remote edit upload lifecycle** - file-watcher uploads are tracked,
  cancellation-aware, and drained on `CloseEdit` / `Dispose` so exceptions are
  observed instead of falling into `UnobservedTaskException`.
- **Legacy host-key verify API** - `HostKeyStore.Verify(byte[])` is marked
  `[Obsolete]` with tests preserving the legacy first-use contract.
- **Shell teardown hygiene** - `SshShellSession` no longer disposes its read
  loop cancellation source while the loop may still be running.

FTP follow-up:

- `FtpBrowser` gained parser/path tests for Unix and DOS listing formats,
  malformed lines, oversized filenames, path normalization, and date rollover.
- `FtpHandler` validates host and port before connect and reuses localized
  validation messages.
- Credentialed FTP sessions without TLS produce a non-blocking
  `ConnectionResult.Warning` routed to the status surface.
- Superseded on 2026-05-30 by the FluentFTP migration entry above, which
  removed the custom LIST parser and the `FtpWebRequest` backend.

Audit documents:

- `archive/2026/ssh-sftp-audit/audit-ssh-sftp-claude.md`
- `archive/2026/ssh-sftp-audit/audit-ssh-sftp-codex.md`
- `archive/2026/ssh-sftp-audit/audit-ssh-sftp-action-plan.md`
- `archive/2026/ssh-sftp-prompts/01-*.md` through `archive/2026/ssh-sftp-prompts/12-*.md`

Documentation reorganization:

- Added `docs/DEVELOPMENT.md` as the versioned development reference for
  build/test commands, versioning, code standards, i18n conventions, namespace
  rules, and CI expectations.
- Inverted the security documentation layout: root `SECURITY.md` is now the
  short GitHub-detected reporting policy, while `docs/SECURITY.md` is the
  canonical threat model, controls, limitations, and security test reference.
- Added `docs/TOOLS.md` as the developer reference for the built-in tool
  catalog, `ToolRegistry`, `IToolView`, SSH gateway routing, external tool
  providers, SecNumCloud audit engine, and Command Library / TwinShell
  integration.

Test baseline after this pass: **5,453 passing + 6 skipped** (was 5,030),
zero warnings, i18n parity preserved (en=fr=5,489 leaf keys).

## 2026-05-04 - RDP UX deferred polish sprint

Pair-architect follow-up sprint closing the 14 deferred findings + 2
follow-ups (`RDP-LIVE-24`, `RDP-LIVE-25`) carried over from the
2026-05-04 audit cycle (`docs/audit/audit-ux-rdp-2026-05-04.md`).

User-visible changes:

- **Resolution menu mode header** (RDP-LIVE-16) - both the toolbar
  Resolution menu and the right-click Resolution submenu now show a
  non-clickable `Active mode: <mode>` header in their first slot,
  followed by `(WIDTH×HEIGHT)` when a fixed resolution is active.
  Reflects the live effective mode (manual session override beats
  profile mode).
- **Resolution button glyph per mode** (RDP-LIVE-21) - five distinct
  Segoe MDL2 glyphs (Auto / FitWindow / SmartSizing / Fixed / Multimon)
  on the toolbar Resolution button. Tooltip is enriched with the mode
  label and dimensions when available.
- **Auto-collapse disabled redirection indicators** (RDP-LIVE-19) - the
  embedded RDP toolbar status zone now hides redirection icons that are
  off, surfacing them through a discreet `+N` expand chip. Opt-in
  setting `RdpRedirectionIndicatorsAlwaysExpanded` in `settings.json`
  preserves the legacy "show all" behaviour for users who prefer it.
- **Edit profile always offered on the reconnect overlay** (RDP-LIVE-22)
 - every disconnect code now exposes the `Edit profile` button, not
  just security/NLA codes. Profile-remediation codes (2055/2308/2311/
  2825/3080/3848/4360) keep `Edit profile` as the *primary* action;
  other codes leave Reconnect primary but still surface Edit profile
  for quick resolution/gateway tweaks without closing the overlay.
- **SendKeys System section** (RDP-LIVE-20) - `Win+L` (lock workstation),
  `Win+D` (show desktop) and `Win+E` (file explorer) added to the
  SendKeys menu in a dedicated System sub-section.
- **Multi-monitor tooltip rewritten** (RDP-LIVE-25) - the
  `Settings → RDP → Display → Multi-monitor` checkbox tooltip now
  describes the per-profile picker introduced by `RDP-PROF-13` instead
  of the obsolete "uses all local monitors" wording.
- **ServerDialog Options mini-toc** (RDP-PROF-07) - RDP profile editor
  Options tab gains four ghost chips (Display / Audio / Devices /
  Performance) at the top that scroll the form to the matching anchor
  on click.
- **Multi-monitor as a separate toggle** (RDP-PROF-08) - Display section
  now exposes an `Enable multi-monitor mode` checkbox bound two-way to
  `RdpResolutionMode == Multimon`, on top of the existing mode
  ComboBox. Disabled when the host has only one screen attached.
- **Common resolution presets** (RDP-PROF-12) - new `Common
  resolutions` ComboBox in Fixed mode pre-fills `RdpFixedWidth` and
  `RdpFixedHeight` from a curated list (1280×720, 1366×768, 1920×1080,
  2560×1440, 3840×2160) without forcing the user to type the values.
- **Sectioned NLA / DynamicResolution / AudioCapture** (RDP-PROF-11) - 
  the three flat checkboxes at the bottom of the Options tab gain
  `Security:` / `Display:` / `Audio:` section labels for visual
  hierarchy.
- **Smart reset of the Advanced expander** (RDP-PROF-09) - when
  `RdpDialogAdvancedDefault` is on but no advanced field is customized
  (UseGlobalDefaults, AntiIdle, BitmapCaching, Compression,
  AutoReconnect, AdminMode, FullScreen all at their defaults), the
  Advanced expander auto-collapses on a profile re-open. Users keep the
  Advanced view only when they actually need it.
- **Clickable protocol chip in Step 2** (RDP-PROF-10) - replaces the
  static badge + separate `Back` button with a single chip carrying the
  protocol icon (`Geo.Protocol.*`) and label. Click returns to the Step
  1 protocol selector in add mode; the chip is disabled in edit mode.
- **Resolution presets editable from Settings** (RDP-SET-01a) - new
  `Server dialog` card at the bottom of `Settings → RDP` exposes the
  previously hidden `RdpResolutionPresets` array as a multi-line
  TextBox (one preset per line, format `WIDTHxHEIGHT`) with a
  `Reset to defaults` link, and the `RdpDialogAdvancedDefault` flag
  as an explicit checkbox.
- **Per-host palette protocol bias** (RDP-DISC-04) - when typing a bare
  IP/hostname in the Ctrl+K palette, the SSH and RDP ad-hoc suggestions
  reorder to match the protocol last used for that host.
- **Recent connections in the empty palette** (RDP-DISC-05) - opening
  Ctrl+K with no query bubbles the servers whose host appears in the
  recent-connections log to the top of the suggestion list, ordered
  most-recent-first.
- **Letterbox bands now match the SurfaceBrush** (RDP-LIVE-24) - the
  `WindowsFormsHost` is now pinned to the exact RDP region size in
  letterbox mode, so the Win32 HWND no longer bleeds the system gray
  background through the bands. The bands now render in
  `SurfaceBrush` (Dracula `#1B1C25`) like the rest of the surface.

New abstractions worth knowing:

- `RdpResolutionModeIndicator` (`Heimdall.App/Views/EmbeddedRdp/`) - 
  pure, stateless static helpers behind the toolbar Resolution button:
  `Resolve(profileMode, manualW, manualH, profileW, profileH)` returns
  a `RdpEffectiveResolutionState` record; `GetGlyph(mode)` and
  `GetModeLocalizationKey(mode)` produce the icon and label per mode;
  `FormatHeader` / `FormatTooltip` build the display strings. Same
  helper drives the toolbar menu *and* the right-click Resolution
  submenu (via `EmbeddedRdpView.GetEffectiveResolutionState()` exposed
  to `SessionTabContextMenuFactory`).
- `RdpRedirectionVisibilityPolicy` (`Heimdall.App/Views/EmbeddedRdp/`)
 - pure helpers for the `+N` expand badge and per-icon visibility:
  `IsIndicatorVisible(isActive, alwaysExpanded, sessionOverride)`,
  `ShouldShowExpandBadge(disabledCount, alwaysExpanded,
  sessionOverride)`, `CountDisabled(states)`.
- `IRecentConnectionTracker` / `RecentConnectionTracker`
  (`Heimdall.App/Services/`) - in-memory log of successful host /
  protocol pairs (max 50 entries, deduped by `(host, protocol)`). Fed
  from `ServerListViewModel.OnConnectionStateChanged` whenever a
  session reaches `Connected` or `LaunchedExternalClient`. Consumed by
  `CommandPaletteViewModel` for `RDP-DISC-04` and `RDP-DISC-05`.
- `RdpDisconnectActionPolicy.IsProfileRemediationCode` (private) and
  the new `ResolveAdvancedDefault(persistedDefault, isEditMode,
  AdvancedRdpSnapshot)` policy used for `RDP-PROF-09`.
- `AppSettings.RdpRedirectionIndicatorsAlwaysExpanded` (`bool`,
  default `false`) - opt-in to keep all redirection indicators
  visible regardless of state. Not exposed in the Settings UI in
  this iteration; users who want it edit `settings.json` directly.

Test baseline: **5,311 passing + 6 skipped** (was 5,281), zero
warnings, i18n parity preserved (en=fr=5,485 leaf keys, +27).

## 2026-05-04 - RDP UX audit cycle implementation

Pair-architect cycle implementing the RDP UX audit
(`docs/audit/audit-ux-rdp-2026-05-04.md`). 8 prompts + 2 mini-correctifs,
12 of 26 findings closed (2 critical / 7 important / 3 minor). Complete
implementation log in the audit report.

User-visible changes:

- **External RDP applies the profile** (RDP-DISC-06) - the generated `.rdp`
  now respects per-server `RdpResolutionMode`, `RdpFixedWidth/Height`,
  multi-monitor and smart sizing settings instead of falling back to the
  global defaults. `RdpProfileResolver.ResolveResolution` mirrors the
  existing color-depth resolution pattern.
- **Honest "external client launched" status** (RDP-LIVE-23) - the
  `LaunchedExternalClient` state is now painted in `WarningBrush` (orange)
  instead of `SuccessBrush` (green). A dedicated status text and tooltip
  make clear that Heimdall cannot directly observe the remote session
  state until the external client exits.
- **One-shot Embedded/External override** (RDP-DISC-03) - right-click any
  RDP profile to open *Connect with...* and pick `Connect (embedded)` or
  `Connect (external mstsc)` for a single launch without editing the
  profile. Forced sessions show a discreet `(forced embedded/external)`
  suffix in the tab title.
- **Per-monitor selection in Multimon mode** (RDP-PROF-13) - when the
  resolution mode is set to `Multi-monitor`, a `Selected monitors`
  sub-section lists detected screens with their resolution and a
  `(primary)` / `(vertical)` suffix where relevant. Empty selection keeps
  the existing behaviour ("use all monitors") for backward compatibility.
- **Settings → RDP reorganized** (RDP-SET-02) - the previously flat list
  of 18 controls is now grouped into 6 cards: Defaults / Display / Audio
  / Performance / Devices / Advanced timeouts. The 3 RDP timeouts
  (`RdpResizeEnableDelayMs`, `RdpArtifactCleanupDelayMs`,
  `RdpCredentialAutofillTimeoutMs`) move from the Advanced tab into the
  RDP tab. Added a `Reset RDP defaults` link with confirmation, plus
  tooltips on every checkbox using the localized `Rdp*Hint` keys.
- **`Apply to all` confirmation** (RDP-SET-05) - the destructive bulk
  mutation that overwrites RDP mode on every existing profile now
  triggers a confirmation dialog stating the affected profile count.
- **Embedded RDP toolbar grouping** (RDP-LIVE-18) - two thin vertical
  separators split the toolbar into 3 logical groups
  (Session control / Session interaction / Display configuration). Same
  separator style applied to SFTP for consistency.
- **Letterbox region delimited** (RDP-LIVE-17, structural) - a 1px Border
  now materializes the active RDP region in fixed-resolution sessions, so
  the letterbox bands no longer read as a display bug. A first-letterbox
  hint badge fades in/out to explain the mode. Visual polish on the band
  colour (currently system gray instead of `SurfaceBrush`) tracked as
  follow-up `RDP-LIVE-24`.
- **Unified `.rdp` import** (RDP-DISC-07) - the `Settings → Import`
  button and the drag-and-drop drop handler now share a single
  `IProfileImportService`, so both entry points get the rich
  preview/conflict resolution flow. Historic formats
  (MobaXterm/RDCMan/mRemoteNG) keep their dedicated parsers.

New abstractions worth knowing:

- `RdpProfileResolver.ResolveResolution(server, settings)` - returns
  `(Width, Height, MultiMonitor, SmartSizing, SelectedMonitorIndices)`,
  centralising the per-server resolution decision for both Embedded and
  External paths.
- `RdpModeOverride` enum (`UseProfile` / `ForceEmbedded` /
  `ForceExternal`), threaded through `IConnectionService` /
  `IProtocolHandler` / `RdpHandler` as an optional parameter that never
  mutates `server.RdpMode`.
- `IMonitorEnumerator` test seam wrapping `Screen.AllScreens` so the
  ServerDialog ViewModel can be unit-tested without an interactive
  display.
- `IRdpExternalClientLauncher` for testable mstsc spawning.
- `IProfileImportService` (cross-format) above `IRdpImportService`
  (`.rdp`-specific), shared by drag/drop and Settings import.

Test baseline: **5,281 passing + 6 skipped**, zero warnings, i18n parity
preserved (en=fr=5,458 leaf keys).

Two follow-ups remain open: `RDP-LIVE-24` (letterbox band SurfaceBrush +
hint-badge first-display verification) and `RDP-LIVE-25` (Multi-monitor
default tooltip wording in Settings → RDP, made stale by the new
per-profile picker). 14 lower-priority findings deferred to a future
polish sprint, listed in the audit report.

## 2026-05-02 - Post-Phase 3 documentation refresh

Phase 3.8 doc-only pass refreshing tracked living documentation after the
Phase 3 cluster.

- Updates `docs/ARCHITECTURE.md` for the Phase 3.1 tunnel panel state model,
  the Phase 3.6 `INetworkKnowledgeBaseStore` seam and initialization
  serialization pattern, and the Phase 3.7 Settings layout / TFTP relocation.
- Updates `README.md` so Quick File Server describes HTTP-by-default sharing
  with opt-in TFTP from Settings > Advanced > File sharing.
- Updates `docs/TROUBLESHOOTING.md` so TFTP port troubleshooting starts with
  the opt-in Settings prerequisite.

No code changes. Test baseline unchanged: **5,103 passing + 6 skipped**.

## 2026-05-02 - Settings and header hygiene

Phase 3.7 pass cleaning up the main header's top-right controls and moving
file-sharing/tool preferences into more coherent Settings locations.

- Converts the quick file server and quick connect controls into compact
  icon-only header buttons while preserving tooltip and accessibility labels.
- Removes the permanent TFTP disclaimer cluster from the header and relocates
  TFTP enablement to Advanced > File sharing with the warning shown inline.
- Moves the external editor path out of General > Appearance into the Advanced
  tools area under a dedicated External editor card.
- Keeps `SettingsViewModel` independent of `FileShareService`; `MainWindow`
  bridges the new `FileShareEnableTftp` setting to the existing immediate
  persist-and-restart runtime behavior.
- Adds an initialization guard so loading persisted settings at startup does
  not trigger a spurious file-share restart through the property-change bridge.

UI structure is smoke-validated manually; automated coverage is limited to the
new Settings property load/save path.

Test baseline after this pass: **5,103 passing + 6 skipped**, zero warnings.

## 2026-05-02 - Network cartography KB flake hardening

Phase 3.6 pass fixing the transient
`NetworkCartographyViewModelTests.ClearKb_ResetsStats` failure. Recon traced the
flake to the ViewModel's fire-and-forget initial KB stats load racing with
`ClearKbAsync`, plus the test fixture touching the shared static
`config/network-kb.json` path.

- Adds an `INetworkKnowledgeBaseStore` persistence seam with the production
  `FileNetworkKnowledgeBaseStore` adapter and an in-memory test store.
- Constructor-injects the store into `NetworkCartographyViewModel` while keeping
  the synchronous `Initialize` contract unchanged.
- Captures the initial load task, exposes `WaitForInitialLoadAsync`, and
  serializes `ClearKbAsync` behind any pending initial load so stale stats cannot
  overwrite a cleared KB.
- Refactors network cartography ViewModel tests off the shared file path and adds
  a deterministic `TaskCompletionSource`-gated regression test for the original
  race.

Test baseline after this pass: **5,100 passing + 6 skipped**, zero warnings.

## 2026-05-02 - Timezone type-to-select city bias

Phase 3.5 pass improving DateTime Converter timezone type-to-select after
Phase 3.4 smoke exposed that typing a city prefix such as `par` did not jump
to the Paris timezone because `TimeZoneInfo.DisplayName` starts with the
`(UTC...)` offset.

- Adds a `SearchableName` value to timezone picker items while keeping the
  visual `DisplayName` unchanged in the ComboBox.
- Biases WPF `TextSearch` toward the last listed city in standard display
  names, e.g. `Paris - (UTC+01:00) Bruxelles, Copenhague, Madrid, Paris`.
- Documents the intentional limitation: WPF type-to-select remains
  prefix-based, so this quick fix makes one city per timezone searchable
  rather than implementing full substring search across every listed city.

Test baseline after this pass: **5,098 passing + 6 skipped**, zero warnings.

## 2026-05-02 - Tool ComboBox text-search hardening

Phase 3.4 pass hardening tool-view ComboBoxes after two runtime
`NullReferenceException` observations in WPF `BindingExpression.Activate` paths:
one during Hacker Simulator timer-driven scenario re-selection, and one during
`SessionPaneControl` unload while clearing a hosted split-pane tool view.

- Adds explicit `TextSearch.TextPath` values to the seven tool-view ComboBoxes
  that used `DisplayMemberPath` without an explicit text-search path:
  Hacker Simulator scenario/category/realism/playlist, DateTime timezone, HMAC
  algorithm, and Privilege Launcher level.
- Preserves type-to-select behavior while avoiding WPF's implicit display-path
  inference during timer and teardown binding lifecycles.
- Does not add an automated repro test: no failing stack was captured in the
  available logs, the suspected WPF binding lifecycle race is not deterministic
  enough for a stable xUnit harness, and the change is defensive XAML cleanup
  over an identified anti-pattern.

Test baseline after this pass: **5,092 passing + 6 skipped**, zero warnings.

## 2026-05-02 - RDP shortcut settings cleanup

Phase 3.3 pass retiring the unused `AppSettings` surface for remapping embedded
RDP release-focus and fullscreen-toggle shortcuts.

- Removes `RdpReleaseFocusShortcut` and `RdpFullscreenToggleShortcut` from
  `AppSettings` and from `settings.default.json`; legacy settings files with
  these keys are accepted through the default unknown-field behavior.
- Keeps runtime behavior fixed on the existing built-in shortcuts:
  `Ctrl+Alt+Home` for release focus and `F11` for fullscreen toggle/help text.
- Removes the stale fullscreen-router TODO that pointed at the retired settings
  fields.

Test baseline after this pass: **5,092 passing + 6 skipped**, zero warnings.

## 2026-05-02 - RDP legacy resolution DTO cleanup

Phase 3.2 pass retiring runtime usage of the legacy per-server
`RdpDefaultResolutionWidth` / `RdpDefaultResolutionHeight` fields.

- Replaces the DTO fields with obsolete setter-only JSON migration shims that
  forward legacy values into `RdpFixedWidth` / `RdpFixedHeight` without
  reserializing the old property names.
- Preserves hybrid JSON semantics where `rdpFixedResolutionWidth` /
  `rdpFixedResolutionHeight` win over legacy defaults regardless of property
  order.
- Removes the remaining runtime write path from "Save as default for this
  server" and the embedded RDP legacy read fallback.

Test baseline after this pass: **5,090 passing + 6 skipped**, zero warnings.

## 2026-05-02 - Tunnels panel collapse-by-default

Phase 3.1 pass changing the Tunnels panel from a single global expanded flag
into a per-active-tab resolved state, with a per-server-profile override, an
ad-hoc tab-local fallback, a discrete tab-header badge, and a Settings toggle
controlling the application default. Five-commit incremental ship across DTO,
Settings UI, panel state resolution, badge state aggregation, and badge visual.

- Adds nullable `ServerProfileDto.TunnelsPanelExpanded` and bool
  `AppSettings.CollapseTunnelsPanelByDefault` (default `true`); legacy JSON
  without the new fields naturally deserialises to `null` / default. No
  migration class required.
- Adds the Appearance Settings checkbox bound to
  `CollapseTunnelsPanelByDefault`, with localized label, tooltip, and
  `AutomationProperties.Name`. EN/FR locale parity preserved.
- Refactors `TunnelsViewModel.IsPanelOpen` from a global flag into a resolved
  state with strict precedence: per-tab manual override → per-profile
  `TunnelsPanelExpanded` (loaded fresh from disk via
  `ConfigManager.LoadServersAsync`) → application default
  `!CollapseTunnelsPanelByDefault`. Re-resolves on active-session change,
  `ConfigManager.SettingsChanged`, and tab `RootContent` changes.
  `Interlocked`-versioned async resolution prevents stale writes when a toggle
  and a tab switch race.
- Removes the previous `OnTunnelOpened` force-`IsPanelOpen = true` path; the
  new tab-header badge dot replaces this affordance.
- Persists manual toggles to disk for saved profiles via
  `ConfigManager.SaveServersAsync`; ad-hoc sessions
  (`SessionTabViewModel.IsAdHoc`) keep the override tab-local only.
  Profile-deleted-mid-session falls back to tab-local with a `FileLogger.Warn`.
- Introduces an `internal ITunnelsHost` adapter (3-member surface) so
  `TunnelsViewModel` can be tested without constructing the full
  `MainViewModel`.
- Adds `SessionTabViewModel.TunnelBadgeState`
  (`Hidden` / `Healthy` / `Unhealthy`) and the stateless
  `TunnelBadgeStateResolver`, which walks every leaf via
  `SplitTreeHelper.EnumerateLeaves` and aggregates per-pane tunnel health via
  `ConnectionStateMachine.GetStateData(serverId)?.TunnelLocalPort` +
  `TunnelManager.GetTunnel(port)?.IsAlive`. The snapshot-based limitation
  (no event for silent `IsAlive` transitions) is documented and accepted.
- Orchestrates per-tab badge updates in `TunnelsViewModel` via subscriptions
  to `TunnelManager.TunnelOpened` / `TunnelClosed` and to the existing
  `ConnectionViewModel.ActiveSessions.CollectionChanged`; tracks subscribed
  tabs in a `_trackedTabs` HashSet for idempotent subscribe/unsubscribe, and
  unsubscribes every per-tab handler in `Dispose`. No new public event added.
- Renders the badge as a corner-overlay `Ellipse` next to the protocol icon
  in the session tab header. Layout is stable (overlay on the existing 14×14
  icon, zero impact on title or sibling elements). Visibility is computed by
  `TunnelBadgeVisibilityConverter` (`IMultiValueConverter` bound to both
  `TunnelBadgeState` and `Tunnels.IsPanelOpen`); fill via
  `TunnelBadgeStateToBrushConverter` (`SuccessBrush` / `WarningBrush`);
  tooltip via XAML `DataTrigger` on `TunnelBadgeState`. Five new i18n keys
  total across the Settings checkbox and the badge.

Test baseline after this pass: **5,087 passing + 6 skipped**, zero warnings
under `TreatWarningsAsErrors`. EN/FR locale parity at 5,402 leaf keys.

## 2026-05-01 - RDP resolution, DPI, fullscreen, and lifecycle hardening

Two-phase RDP pass covering DPI correctness, per-server resolution profiles,
ActiveX lifecycle cleanup, and fullscreen usability.

### Phase 1 - RDP DPI plumbing

- Injects `DesktopScaleFactor` and `DeviceScaleFactor` before `Connect()` via
  direct QI on `IMsRdpExtendedSettings` (`ocx as IMsRdpExtendedSettings`) with
  an explicit `Marshal.QueryInterface` fallback. The dynamic
  `ax.ExtendedSettings` IDispatch path and `IServiceProvider.QueryService`
  path were both proven unreliable on real `MsTscAx.MsTscAx.10` installs.
- Tracks monitor DPI changes via `Window.DpiChanged` and reuses the guarded
  `UpdateSessionDisplaySettings` path for live display updates.
- Snaps RDP widths to a multiple of 4 before display updates.
- Adds the session-tab context-menu Resolution submenu with standard presets,
  Match Window, Custom, and Save as default for this server.
- Removes the previous global forced `SmartSizing = true`; current default
  behavior is preserved through explicit initialization instead.

### Phase 2 - Resolution profiles, fullscreen UX, lifecycle hardening

- Adds per-server `RdpResolutionMode` schema (`FitWindow`, `Fixed`,
  `SmartSizing`, `Multimon`) with migration from legacy
  `RdpFixedResolutionWidth` / `RdpFixedResolutionHeight` and
  `RdpMultiMonitor` fields. Legacy JSON property names remain readable.
- Adds the ServerDialog "Resolution profile" section with mode-specific field
  visibility, validation ranges, snap-to-4 acceptance for fixed widths, and
  EN/FR localization parity.
- Adds centered letterbox sizing for `Fixed + SmartSizing=off`, positioning the
  `WindowsFormsHost` with explicit `Margin` / `Width` / `Height` inside a
  themed host surface instead of relying on WPF transforms.
- Migrates `UseMultimon` from the fragile `AdvancedSettings9` path to the
  documented `IMsRdpClientNonScriptable5` QI path.
- Harmonizes RDP disconnect teardown across tab close, toolbar disconnect,
  context-menu disconnect, and reconnect/failed-session cleanup through
  `RdpDisconnectTeardownSequence`.
- Improves fullscreen UX with a themed auto-hiding exit chip, top-edge reveal,
  universal F11 toggle, Esc exit, Ctrl+Shift+F11 toggle, and layered keyboard
  routing (`PreviewKeyDown`, `ThreadPreprocessMessage`, low-level
  `WH_KEYBOARD_LL` hook, foreground-process filter).

Test baseline after this pass: **5,030 passing + 6 skipped**, zero warnings.

## 2026-04-25 - SSH audit follow-up (Pageant DACL, known_hosts DoS caps, lifecycle)

Four-commit hardening pass on the SSH/SFTP/Tunnel surface following a
multi-pass audit. Previous-pass findings vetted, two false positives dropped,
one self-introduced regression caught and fixed in the same pass.

- **Pageant IPC** - `PageantClient.SendMessage` now creates the shared file
  mapping with a self-only DACL (`D:P(A;;FA;;;<currentUserSid>)`) and a
  cryptographically random suffix in the mapping name (64 bits of entropy via
  `RandomNumberGenerator.GetHexString(16)`). The new
  `SecurityAttributesScope` allocates `SECURITY_ATTRIBUTES` and the security
  descriptor under a try/catch that releases both pointers on any failure
  between alloc and ownership transfer.
- **known_hosts parsing** - `KnownHostsParser` enforces a per-line cap of
  64 KB and exposes a streaming `TextReader` overload; `KnownHostsImporter`
  refuses files larger than 50 MB, streams via `StreamReader`, and degrades
  to an empty report (with `FileLogger.Warn`) on I/O / decoding failures
  instead of bubbling exceptions to the UI.
- **Constant-time fingerprint compare** - `HostKeyStore.Verify` now uses
  `CryptographicOperations.FixedTimeEquals` after a length-equality guard
  (safe because OpenSSH host-key fingerprints are fixed-length).
- **Plink stderr redaction and lifecycle** - `PlinkTunnelRunner.SanitizeForLog`
  redacts password / passphrase / token / bearer assignments and `-pw` /
  `-pwfile` flags via compiled regexes; `Stop()` cancels and joins the stderr
  drain task (with a 500 ms timeout) before killing the process, so the
  background reader cannot outlive the pipe.
- **SSH agent and shell** - `SshShellSession` links the read-loop CTS to the
  caller's cancellation token (and now throws ahead of the link if the
  caller-supplied token is already cancelled). `OpenSshPipeAgent.SendRequest`
  is rebuilt on `PipeOptions.Asynchronous` + `ReadExactlyAsync` with a
  linked timeout token, replacing the best-effort `ReadTimeout` that
  `NamedPipeClientStream` silently ignores in some modes.
- **Tunnel allocation** - `TunnelManager.AllocatePort` distinguishes
  `AddressAlreadyInUse` from other socket failures and logs the fallback
  to ephemeral.
- **SFTP** - `SftpBrowser.DeleteDirectoryRecursive` is now an iterative
  post-order traversal capped at 256 levels, eliminating the stack-overflow
  risk on hostile remote filesystems. `RemoteFileEditor.AutoUploadAsync`
  re-throws `HostKeyRejectedException` instead of folding it into a generic
  upload failure, surfacing host-key changes to the UI as a security event.
  `RemoteFileEditor.LaunchEditor` now uses `ProcessStartInfo.ArgumentList`
  for the local path.
- **ServerHealthMonitor** - Start/Stop/Stop sequencing is serialized via an
  internal `Lock` and the cts/poll-task pair is snapshotted under the lock
  before any blocking await, so an immediately-following `StartAsync` sees a
  clean state.
- **OpenSshConfigImporter** - `MakeUniqueName` caps its suffix loop at 1000
  and falls back to a guid-tagged name beyond that.
- **AuthPreflightChecker** - emits an aggregated warning when every
  configured agent failed to enumerate identities, distinguishing
  "no agent has keys" from "every agent crashed".
- **FtpBrowser** - warns at connect time when TLS is disabled (credentials
  in clear text) and rejects LIST entries whose filename exceeds 4 KB.
- **i18n / configuration** - new `PlinkTunnelRunnerOptions` record (timings as
  named values rather than positional ints) and `SshLocalizationKeys` const
  class consumed by `SshHandler` + `TunnelService`, so a typo in an i18n key
  fails to compile rather than silently surfacing the literal key in the UI.

Test count after this pass: **421 SSH + 2 625 Core (~Ssh subset 212) +
1 348 App + 96 UI = 4 490 passing + 6 skipped**, zero warnings under
`TreatWarningsAsErrors`.

Deferred (tracked, not implemented in this pass): mktemp-based portable
remote temp dir for `RemoteFileEditor` (requires per-host probe cache),
typed `FailureClassifier` properties (depends on SSH.NET surface),
`SshHandler.cs` 834-LOC refactor (separate task).

## 2026-04-25 - SSH runtime validation fixes

- Hardened embedded SSH terminal shutdown: late disconnect/output callbacks now stop posting to WebView2 once the terminal surface or dispatcher is disposed, preventing `TerminalWebView` object-disposed popups during app exit.
- App shutdown now closes active sessions through the silent cleanup path instead of invoking the user-facing "close all sessions" confirmation while WPF is already shutting down.
- Documented the `Heimdall-TestEnv` gateway setup split: imported server profiles reference gateway ids, but gateway definitions must exist in the runtime build's `config\settings.json` (`AppSettings.SshGateways`). Added smoke-test and troubleshooting notes for running `Inject-Gateway.ps1` against the exact Debug/Release build being launched.
- Baseline after this pass: **4,454 passing + 6 skipped** tests.

## 2026-04-24 - SSH hardening roadmap (lots 1-9)

Full roadmap addressing the SSH review recommendations. Nine lots plus one follow-through patch, each landed as independently-green commits on `master`.

- **Lot 1 - Host-key deadlock removed, trust path fail-closed.** Interactive host-key decisions now happen before the real `Connect()` via a dedicated pre-authentication probe (`SshConnectionFactory.ProbeHostKeyAsync` with `NoneAuthenticationMethod`). Real connections use a strict, synchronous `PinnedFingerprintVerifier` that accepts only the pre-resolved fingerprint. SSH.NET's `HostKeyReceived` callback is guaranteed to be pure-synchronous - no async, no UI dispatch, no sync-over-async from inside it. Production runtime paths no longer fall back to `AutoAcceptHostKeyVerifier.Instance` when `HostKeyStore` is provided without an `IHostKeyVerifier`: they fail closed with a clear exception. `ToolGatewayConnector` refuses to route tool traffic through a gateway that has no pinned fingerprint yet; the user must complete a normal interactive SSH session first.
- **Lot 2 - Key passphrase separated from login password.** New `SshKeyPassphrase` field on `SshConnectionParams`, persisted encrypted via `SshKeyPassphraseEncrypted` alongside `SshPasswordEncrypted` in `servers.json`. The Server dialog now exposes two distinct `PasswordBox` fields; the passphrase field is visible only when a key path is configured. Password can now serve as a true fallback auth method when a key is also present, not as a silently-repurposed passphrase. Legacy profiles (key path set + password set, no `sshKeyPassphraseEncrypted` field) are kept read-only on disk; legacy mapping is applied at runtime (password tried both as passphrase and as password fallback, strictly more permissive than before), and an info log is emitted. Auto-migration happens only when the user saves from the UI. Plink fallback fails fast with a descriptive error when a passphrase is set, since plink cannot prompt for it.
- **Lot 3 - Public SSH.NET resize API.** Removed the private-field reflection previously used in `SshShellSession.Resize()` and switched to SSH.NET 2025.1.0's public `ShellStream.ChangeWindowSize(uint columns, uint rows, uint width, uint height)`. A strict signature regression test guards future SSH.NET upgrades.
- **Lot 4 - Windows OpenSSH Agent support.** New `ISshAgent` / `ISshAgentKey` abstraction with two implementations: `PageantAgent` (existing Pageant IPC refactored behind the interface) and `OpenSshPipeAgent` (new, named pipe `\\.\pipe\openssh-ssh-agent` per draft-ietf-sshm-ssh-agent). `SshAgentRegistry` enumerates agents in a user-configurable priority order via new `AppSettings.SshAgentPreference` (default: Windows OpenSSH first, Pageant second). RSA keys are advertised with their SHA2 variants (`rsa-sha2-256` flag 0x02, `rsa-sha2-512` flag 0x04, plus legacy `ssh-rsa`) so modern servers with `ssh-rsa` disabled still accept cached keys. Agent IPC handles are never kept alive across requests (no handle leaks on Windows).
- **Lot 5 - `HostKeyTrustService` and known_hosts synchronization.** New centralized orchestration layer above `HostKeyStore`, with enriched `HostKeyEntry` metadata (`FirstSeen`, `LastSeen`, `Algorithm`, `Source`, `PublicKeyBase64`). `LastSeen` is updated on every successful verification, outside the SSH.NET callback. Added explicit import/export against OpenSSH `~/.ssh/known_hosts`, including parse support for hashed entries (HMAC-SHA1 per OpenSSH `HashKnownHosts`). Persistence schema bumped to `trustedHostKeysV2`; legacy `trustedHostKeys` is read without modification or deletion so downgrades remain safe. New `AppSettings.SyncKnownHostsAtStartup` (opt-in, off by default) runs the importer non-blocking at startup. CA-signed host keys (`@cert-authority`) and revoked lines (`@revoked`) are parsed and skipped with diagnostics; full CA support is a future lot.
- **Lot 5B - UI import metadata propagation.** The pre-existing `ImportKnownHostsDialogViewModel` path now routes through `HostKeyTrustService.Import()` so imported entries carry `Source=ImportedKnownHosts` and a `PublicKeyBase64` blob, enabling round-trip export from the UI.
- **Lot 6 - ProxyJump import.** `OpenSshConfigParser` now maps OpenSSH `ProxyJump` directives (single-hop and multi-hop chains) to `SshGatewayDto` gateways linked via `ParentGatewayId`, consumable by the existing `GatewayChainResolver` unchanged. `ProxyJump none` is accepted as "no proxy". Unsupported forms are explicitly rejected with localized diagnostics: `ProxyCommand` (any form), mixed `ProxyJump+ProxyCommand`, `%h`/`%p`/`%r` token substitution, quoted/malformed syntax, and cycles. Reuse rules: inside the same import batch `(host, port, user, keyPath)` identity; against existing Heimdall gateways, `(host, port, user)` - in both cases, no mutation of the existing gateway, just reference sharing. Cycle detection rejects the entire chain, never a partial import.
- **Lot 7 - TunnelManager refactor.** Extracted shared helpers (`ResolvePinnedVerifierAsync`, `ConnectSshClientWithCancellationAsync`, `WireFinalForwardedPorts`, `BuildTunnelInfo`, `RegisterTunnelSession`, `ClassifyAndBuildFailureResult`) into a partial class `TunnelManager.Build.cs` with a `TunnelBuildContext` holder. `OpenTunnelAsync` and `OpenChainedTunnelAsync` became thin orchestrators sharing 100 % of post-connect logic. `TunnelManager.cs` trimmed from ~825 to 462 lines (-44 %). Nine characterization tests added in a dedicated prior commit; the `tests/` diff between the characterization commit and the refactor commit is empty, proving no behavior change.
- **Lot 8 - Trusted host keys UI.** New sub-panel under `Settings > SSH & SFTP` exposing the `HostKeyTrustService` data. Dense grid with columns Host:Port, Algorithm, Source (localized label - no raw enum leaks to XAML), First seen, Last seen, truncated fingerprint, row actions. Sortable columns, substring filter on Host:Port. Row actions: copy full fingerprint, details modal (full fingerprint and public key base64), remove with a confirmation dialog that discourages habitual removal. Global actions: import from `~/.ssh/known_hosts`, export to it, refresh. Conflict resolution on import goes through a dedicated modal with per-row "Keep existing" default and explicit opt-in "Replace with imported"; the grid itself has no replace action by design, so a host-key mismatch always stays a notable decision.
- **Lot 9 - Local bind retry.** `ForwardedPortLocal.Start()` and `ForwardedPortDynamic.Start()` calls now retry up to 3 times with 50 ms spacing on `SocketException(AddressAlreadyInUse)` only, closing the TOCTOU window between `AllocatePort` and the actual bind. `RemotePortForward.Start()` is not retried (server-side bind, different race surface). Chained-tunnel intermediate local ports also covered. The retry helper accepts an injectable sleep delegate so unit tests stay deterministic.

Invariants preserved across all nine lots and verified at every merge:

- Zero `AutoAcceptHostKeyVerifier.Instance` occurrences in production code paths at any point.
- No sync-over-async introduced in any host-key or auth code path (grep guard: `.Result`, `.Wait(`, `GetAwaiter().GetResult`).
- SSH.NET `HostKeyReceived` handler is pure-synchronous from lot 1 onwards.
- Host-key persistence schema migrations are strictly additive on disk (lot 5 keeps `trustedHostKeys` intact alongside `trustedHostKeysV2`, mirroring the non-destructive `servers.json` migration pattern of lot 2).

Baseline after the roadmap: **4,448 passing + 6 skipped** (`4,454` discovered), **59 built-in tools**, **5,185 locale keys** per locale (EN and FR at strict parity enforced by CI). Zero build warnings, zero skipped changes in the 6-skip count across all 10 commits.

## 2026-04-24 - SSH/RDP security audit remediation
- Hardened SSH host-key trust across SSH.NET and Plink: Plink now consumes pinned fingerprints from `HostKeyStore`, first-use and mismatch decisions route through `IHostKeyVerifier`, and the themed `HostKeyPromptDialog` handles deliberate acceptance or rejection.
- Added explicit host-key mismatch diagnostics, localized user messages, and persistence semantics where `HostKeyEvent` fires only from `Trust()`.
- Refactored `TunnelManager` cleanup through single cleanup helpers for partial simple and chained tunnel setup failures.
- Switched `ServerHealthMonitor` command execution to SSH.NET APM async execution with concurrent CPU/RAM/disk probes and cancellation coverage.
- Tightened RDP credential broker autofill so broker windows require a host-title match before password injection.
- Added root `SECURITY.md` with the current threat model, known limitations, and security test entry points.
- Current baseline after this audit line: **4,318 passing + 6 skipped** (`4,324` discovered), **59 built-in tools**, and **~5,118 locale keys** per locale.

## 2026-04-23 - release 2026.042302 - audit remediation patch release
- Version bump from `2026.042301` to `2026.042302` (`InformationalVersion`).
- Packages the full 2026-04-22 audit-remediation line already merged on `master`: session/WebView handler leak cleanup, File Share bearer-token hardening with TFTP opt-in, startup async de-blocking, terminal asset caching, subprocess argument hardening, MVVM cleanup, UI polish, accessibility fixes, and repository housekeeping.
- Follow-up release patch after the first publish:
  - aligns the formatting gate with the repository's expected CRLF / `using` order
  - relaxes one `TcpPingViewModelTests` timeout under code coverage so GitHub Actions stays stable without changing runtime behavior
- Current baseline for this release line: **4,233 passing + 6 skipped** in CI, **59 built-in tools**, and **5,105 locale keys** per locale.

## 2026-04-22 - sessions diagnostics, NotesTool cleanup, and docs sync
- Introduced a shared `SessionDiagnostic` / `SessionFailureStage` contract and surfaced pane-scoped SSH failure diagnostics end-to-end, including a `Details` disclosure in `SessionPaneControl`.
- Wired RDP diagnostics on both pre-tab failure branches (`RdpHandler`) and mid-session host events (`RdpActiveXHost.Disconnected` / `FatalError`) while retiring the legacy local detail text block in `EmbeddedRdpView`.
- Kept failed-session panes interactive by suppressing the tab-loading overlay when diagnostics already exist, and compacted the failure-overlay Reconnect / Close buttons for narrow panes.
- Modernized `NotesTool` with `{loc:Translate}` migration, ViewModel-owned Confluence/HTML export payload generation, declarative tag-chip binding via `ItemsControl`, and a denser Obsidian-like explorer presentation.
- Refreshed README / architecture / smoke documentation to match the current gate (**4195 passing + 6 skipped**, `4201` discovered) and locale catalog size (**5,102 keys per locale**).

## 2026-04-21 - release 2026.042102 - ARP Monitor refactor + locale/parser fixes
- Version bump from 2026.042101 to 2026.042102 (`InformationalVersion`).
- Fixes the JWT Parser locale-switch crash by marshaling `OnLocaleChanged` back to the WPF dispatcher when locale changes originate from a non-UI thread.
- Aligns the UI test harness locale-switch path with the production `LocalizationSource` bridge, restoring clone-clean UI smoke stability (`93/93` on repeated runs).
- Fixes the French `netsh wlan` parser ambiguity between `Type de réseau` and `Type de radio`, so `RadioType` is now populated correctly on FR output.
- Refactors ARP Monitor in three phases without behavior drift:
  - extracts `ArpTableParser` into `Heimdall.Core.Network` with dedicated Windows/Linux/macOS parser tests,
  - introduces `IArpTableReader` + `ArpMonitorViewModel` + extracted `ArpEntry`,
  - migrates ARP alerting, vendor lookup, and TSV copy payload generation into the ViewModel while leaving only non-bindable UI effects in the view.
- Closes the `#52` audit follow-up by centralizing the duplicated `IsCollapsed(AutomationElement?)` helper into `UiTestBase`.
- Housekeeping: tests now stand at **4156 passing + 6 skipped** (`4162` discovered), with clean local build/test gates before release.

## 2026-04-21 - release 2026.042101 - Remote access audit package
- Version bump from 2026.042003 to 2026.042101 (`InformationalVersion`).
- Consolidates batches 55.1, 58, and 59 (see entries below dated 2026-04-19).
- Adds the remote-access audit package:
  - `archive/2026/audits/audit-connection-sequences-2026-04-19.md`
  - `archive/2026/audits/audit-gap-rdp-2026-04-19.md`
  - `archive/2026/audits/audit-gap-ssh-terminal-sftp-2026-04-19.md`
  - `archive/2026/audits/audit-roadmap-remote-access-2026-04-19.md`
- No new runtime feature in this release.

## 2026-04-19 - batch 55.1 - Remove legacy workspace path

- Deleted `WorkspaceService` + `WorkspaceDto`/`WorkspaceSessionDto`.
- Deleted the orphan `SessionCoordinator.RestoreWorkspaceAsync` method.
- Retired the `EnableSessionPersistence` UI toggle; session snapshot save/restore
  (b55) is now unconditional. The property stays on `AppSettings` for backward
  deserialization compatibility but has no runtime effect.
- Removed four locale keys (`WorkspaceRestoring`, `LogWorkspaceRestored`,
  `SettingsWorkspaceRestore`, `A11ySettingsWorkspaceRestore`) from `en.json`/`fr.json`.
- Removed the legacy `EnableSessionPersistence = $false` line from the
  sidebar-favorites smoke script.

## 2026-04-19 - batch 58 - Post-connect Command Library linkage

- Extended `PostConnectStep` with optional `CommandLibraryId` and
  `CommandLibraryParams` so SSH embedded sessions can resolve Command Library
  actions at run time while preserving the dormant literal `Input` for unlink.
- Added `CommandLibraryStepResolver` and the `Broken` post-connect status so
  missing actions, Windows-only templates, and invalid parameters surface as
  configuration errors instead of silent fallbacks or runtime failures.
- Added a modal `CommandLibraryPickerDialog` to `ServerDialog` so operators can
  link or unlink post-connect steps without editing the Command Library itself.
- Kept the scope SSH-embedded only; Plink, Telnet, and Local Shell post-connect
  flows remain unchanged in this batch.

## 2026-04-19 - batch 59 - Post-connect parameter auto-prefill

- Added one-shot auto-prefill for linked Command Library parameters in the
  picker, using server-profile host/port/user aliases captured at open time.
- Added a `Change...` path for already linked steps so operators can re-open the
  picker with their existing values preserved.
- Kept prefill snapshot-only, with no live binding back to the server fields.
- Structurally blacklisted secrets (`password`, `token`, `secret`, etc.) from
  any auto-prefill path.

## 2026-04-20: session tree moves, sidebar favorites and the MainWindow split (v2026.042001)

### UX - session-tree move-to-group parity + sidebar favorites

- **Session tree move-to-group unified**: context-menu and drag-drop now converge on a single `ServerListViewModel` core move path, preserving in-memory expansion state by avoiding the previous `LoadServers` rebuild after drag-drop
- **Drag/drop destination policy aligned**: drag-over and drop validate against the same project-scoped target set as the context menu, and the session tree now exposes an explicit no-group drop zone for drag-to-root parity
- **Sidebar Favorites section added**: the sidebar Tools tree now shows an always-present localized Favorites category at index 0, populated from `AppSettings.FavoriteToolIds` and sorted alphabetically by localized display name
- **Cross-surface favorite sync**: `MainViewModel.ToggleFavoriteToolAsync` now raises `FavoritesChanged`, and `SidebarViewModel` applies targeted add/remove mutation so the sidebar stays in sync with both the sidebar ContextMenu and the full-page Tools tab pin button
- **Right-click no longer launches sidebar tools**: a `_suppressSidebarLaunch` guard blocks the `SelectedItemChanged` launch path during right-click targeting, and the redundant sidebar double-click launcher was removed to avoid duplicate tabs on context/network tools
- **Durable UIA smoke added**: `scripts/smoke/move-to-group-smoke.ps1` and `scripts/smoke/sidebar-favorites-smoke.ps1` were added to the repo harness, with WPF ContextMenu-specific gaps explicitly marked as skipped and delegated to human smoke

### Refactor - MainWindow + MainViewModel decomposition (Phases 1-4)

**`MainWindow.xaml.cs`: 3,490 → 2,123 LOC (-39%)**

- **Phase 1** - Extract 3 isolated low-risk domains:
  - `OnboardingFlowViewModel` (first-launch 3-step overlay, resolved by `MainWindow` via DI)
  - `FileShareService` (ephemeral HTTP/TFTP folder sharing, event-based API, `IAsyncDisposable`)
  - `WindowUIState` POCO + `MainWindow.WindowUI.cs` partial (fullscreen, sidebar toggle, tree scroll persistence, folder expand/collapse memory, window-bounds save/restore)

- **Phase 2** - Extract keyboard + sidebar + tools tab:
  - `KeyboardShortcutService` (18 shortcuts, fluent registration, `canExecute` gating) replaces the monolithic `OnPreviewKeyDown` switch
  - `SidebarViewModel` with XAML bindings (Sessions/Tools toggle, tool filter, lazy population, Ctrl+Shift+T toggle)
  - `ToolsTabViewModel` (full-page Tools browser VM state - favorites, recents, filter; section rendering still in `ToolsTabPopulationService` via Panel injection)
  - **Fix**: remove dead `OnWindowDeactivated` Command Palette auto-close handler that had been closing the palette on every open (pre-existing bug)

- **Phase 3** - Extract session/tree/tab interactions:
  - `TreeInteractionState` POCO + `MainWindow.TreeInteractions.cs` partial (session TreeView drag-drop, filter box, inline rename)
  - `TabInteractionState` POCO + `MainWindow.TabInteractions.cs` partial (tab drag-to-reorder, drag-to-detach, drop target resolution, hover tracking)
  - `SessionTabContextMenuFactory` + `ISessionTabContextCallbacks` (335-LOC menu builder, 19 conditional items)
  - `SessionSplitService` (detach/split/merge/unsplit orchestration, `SplitPaletteRequested` event)
  - Initial `ServerListViewModel.MoveServerToGroupAsync` extraction for the tree drag-drop write path (later unified with the context-menu path in the move-to-group parity pass)

**`MainViewModel.cs`: 1,917 → 628 LOC (-67%)**

- **Phase 4** - `MainViewModel` decomposition into 4 sub-VMs (constructor-composed, not DI-registered; `IDisposable` for event-subscription cleanup):
  - `CommandPaletteViewModel` (14 methods: fuzzy search ranking, tool-command parsing, ad-hoc `user@host:port` parsing with protocol inference, connect/split flows, `SplitLayoutMemory` pairing)
  - `TunnelsViewModel` (tunnel panel + tab, `ResolveRoute(sessionId)` for session header display)
  - `ScheduledTasksViewModel` (`TaskSchedulerService` ownership, idempotent `_started` flag)
  - `SessionCoordinator` (8 external wire-ups - 5 `Split.*` providers/setters + 3 `EmbeddedSessionManager` callbacks; broadcast cluster; `OnSessionReady` / `OnReconnectRequestedAsync` / `AutoOpenSftpAsync`)

### Refactor - Declarative i18n migration (Phase 5, in progress)

- **Phase 5A** - Navigation + toolbar imperative labels → `{loc:Translate}` (58 sites). `ApplyNavigationLocalization` / `ApplyToolbarLocalization` now empty stubs pending Phase 5D cleanup
- **Phase 5B** - Accessibility pass → `AutomationProperties.Name="{loc:Translate}"` (39 sites). `ApplyAccessibilityLocalization` deleted entirely
- Phase 5C (Tunnel/Scheduled/Settings/About apply helpers) and Phase 5D (format-args + computed properties + composite strings) pending

### Refactor - Command Library ViewModel extraction

- `CommandLibraryViewModel` extracted from `CommandLibraryView` code-behind with XAML bindings migration (fuzzy filter, platform/category/risk filters, parameter editor, favorites, history, Git Sync). View code-behind now limited to WebView2 and dispatcher-bound glue

### Fixed

- Ctrl+K Command Palette no longer closes immediately on open (dead `OnWindowDeactivated` handler removed; pre-existing bug)
- Filter box `TextChanged` handler no longer duplicates on locale switch (`Mw_FilterBox.TextChanged` subscription moved from `ApplyLocalization` to the `MainWindow` constructor)
- `App.OnExit` service provider disposal now routes through `IAsyncDisposable.DisposeAsync` to properly dispose async-only services (`FileShareService`)
- `MainViewModel` no longer leaks `CollectionChanged` + `PropertyChanged` handlers on session-tab teardown

### Housekeeping

- Tests: **1,775 passing** (unchanged) + 6 skipped (WPF `Application` context gating)
- Build: clean, 0 warnings, 0 errors
- i18n: 4,855 keys (EN/FR parity maintained, no changes this round)

---

### Post-v2026.041301 audit follow-up (2026-04-13) - code-behind split, observability, assets diet

#### Code organization - MainWindow code-behind split (Chantier 1)
- **`MainWindow.xaml.cs` shrunk from 4,895 → 3,490 lines** (-1,405 lines, -29%) via three structural extractions. Zero behavior change - pure file splits verified by build + full test suite
- **`Services/ContextMenuFactory.cs`** (647 lines, new) - builds the four session `TreeView` context menus (server, folder, tool, empty area) and the "Detected Tools" submenu from `ExternalToolProviderService`. Constructor-injected via DI; reached from MainWindow through a small `IContextMenuCallbacks` interface so the menu builder never touches window-scoped state directly
- **`Services/ToolsTabPopulationService.cs`** (605 lines, new) - owns the full-page Tools tab rebuild (Favorites / Recents / categories / 280px cards with search filter), the sidebar Tools `TreeView` data + filter logic, and the pure helpers `GetCategoryBrushKey` / `GetInheritedToolTargetHost` / `CreateInheritedToolContext` / `ResolveToolTabTitle`. Tool card click/pin callbacks are plain `Action<T>` delegates (no interface ceremony for two callbacks). Uses `Application.Current.FindResource` for theme tokens so the service stays decoupled from any specific `FrameworkElement`. `PopulateToolsTab` itself stayed in `MainWindow.xaml.cs` as a thin wrapper because it writes to named header elements (`Mw_ToolsTabTitle`, `Mw_ToolsTabCount`) that are tightly coupled to the XAML tree
- **`MainWindow.Localization.cs`** (519 lines, new partial class) - holds the 8 `Apply*Localization` methods (`ApplyLocalization` orchestrator + Navigation / Toolbar / Tunnel / Scheduled / Settings / About / Accessibility) and the three helpers that are only ever called from `ApplySettingsLocalization` (`PopulateCredProvPresets`, `PopulateExtToolPlaceholderList`, `UpdateExtToolPreview`). `UpdateExternalToolProviderStatus` and `UpdateTokenStatus` stayed in the main code-behind because they have additional callers (external-tool rescan, Git sync token save/clear handlers)
- All three extractions were carried out as pure structural moves with no logic change, no rename, and no signature change. `ContextMenuFactory` and `ToolsTabPopulationService` are registered as singletons in `App.xaml.cs` DI

#### Observability - empty catch blocks (CQ-01)
- **`FileLogger.Debug(string)` + `FileLogger.Debug(string, Exception)`** added to `Heimdall.Core.Logging.FileLogger` - mirrors the existing `Error` overloads, emits at level `DEBUG` through the same queue-and-flush pipeline
- **`TunnelManager.cs`** - 21 empty `catch {}` blocks now log at Debug level: 18 `dispose?.Dispose()` pairs in the tunnel-establishment error handlers (`Dynamic port dispose suppressed` / `Remote port forward dispose suppressed`), plus 3 lambda `Disconnect()` calls wired to `CancellationToken.Register` (`Client disconnect on cancel suppressed` / `Root client` / `Hop client`). Inner catches use a local `cleanupEx` variable to avoid shadowing the outer exception dispatch
- **`SshShellSession.cs`** - single `_client.Disconnect()` cancellation lambda now logs `SSH disconnect cleanup suppressed` at Debug level
- Rationale: these sites are defensible (cleanup paths shouldn't throw) but silent failures hid any surprising exception at runtime. Logging at Debug is cheap, observable through the dev-console trace, and doesn't change behaviour

#### Performance - NotesStorageService dispatcher starvation (PERF-03)
- **`NotesStorageService.SaveNote()`** - the synchronous save path called from `IToolView.CanClose()` / `IDisposable.Dispose()` now waits on its `SemaphoreSlim` with a 2-second timeout instead of blocking indefinitely. On timeout it logs `SaveNote timed out waiting for write lock` via `FileLogger.Warn` and returns without writing - far better than stalling the WPF dispatcher if an async `SaveNoteAsync` is in flight

#### Testing - SplitService unit tests (TEST-01)
- **`tests/Heimdall.App.Tests/SplitServiceTests.cs`** (+14 tests) covering `SplitService`'s synchronous, self-contained methods - the service had zero direct coverage despite being the central owner of pane lifecycle
- **Category A - CancellationTokenSource lifecycle (5 tests)**: `RegisterSession` token creation, `CancelSession` cancels a previously captured token, unknown-session `GetSessionToken` returns `CancellationToken.None`, unknown-session `CancelSession` no-op safety, idempotent re-register (second `TryAdd` keeps original)
- **Category B - `CloseAllPanes` tool-pane blocking (4 tests)**: empty tree, single closable tool pane (disposed + host control cleared), single blocking tool pane (host control preserved, no dispose), mixed tree with one blocker (pre-check means neither pane is disposed)
- **Category D - `ToggleSplitOrientation` (3 tests)**: Horizontal↔Vertical both directions plus unsplit no-op
- **Category E - `SplitSessionWithTool` guards (2 tests)**: unknown tool id short-circuit + max-panes (8) cap with `SetStatusText` callback capture
- **All 7 `SplitService` dependencies are `sealed`** - Moq cannot mock them. The fixture uses real instances for `ConfigManager` (temp dir), `LocalizationManager` (unlocalized, keys return verbatim), and `ToolRegistry` (built-in registry), and passes `null!` for `ConnectionStateMachine` / `TunnelManager` / `EmbeddedSessionManager` / `ConnectionService` because every tested code path was verified to never dereference them. A code comment in the fixture documents this rationale. **Moq was NOT added to the project** despite the initial plan suggesting it
- **`SwapSplitPanesAsync` intentionally untested** - it early-returns when `System.Windows.Application.Current?.Dispatcher` is null, which is always the case in xUnit. Standing up a WPF `Application` + STA dispatcher pump is the same blocker that keeps `ThemeServiceTests` at `[Skip]` and is out of scope here

#### Assets diet (Chantier 3 - PERF-04 + PERF-05)
- **Orphaned PNGs removed (-9.6 MB)**: `Assets/Icons/app/icon-flat.png` (4.19 MB), `icon-rays.png` (3.18 MB), `logo.png` (1.85 MB). Reference audit (`git grep` across source + XAML + csproj + installer scripts) turned up only historical `docs/CHANGELOG.md` mentions and unrelated `/logo.png` references inside `drawio/js/*.min.js` (which point at `Assets/drawio/images/logo.png`, a different file). The real app icon `src/Heimdall.App/app.ico`, wired via `<ApplicationIcon>` in the csproj, is untouched
- **Draw.io locales pruned (-2.95 MB)**: `Assets/drawio/resources/` went from 59 files / 3.1 MB down to 4 files / 149 KB. Kept `dia.txt` (base / English fallback - draw.io's loader uses this name for English), `dia_fr.txt`, `dia_i18n.txt` (auto-generated key manifest), and `README.md`. Removed 55 other `dia_*.txt` locale files - Heimdall is English/French only and draw.io falls back to `dia.txt` for any missing locale
- **`Assets/drawio/VENDORED.md`** updated with three new sections documenting what was pruned, what is a candidate for further pruning *with a runtime test plan* (viewer bundles ~5.6 MB, `shapes-14-6-5.min.js` vs `shapes.min.js` duplication ~1.4 MB, clipart `img/` categories up to ~8 MB), and what is intentionally kept
- **Total on-disk savings: ~12.55 MB** from source control. The `Assets\**\*` glob in `Heimdall.App.csproj` means removed files simply drop out of the deploy - no csproj edit required

#### Housekeeping
- Tests: **1,775 passing** (was 1,761) + 6 skipped (WPF Application context gating - intentional)
- Build: clean, 0 warnings, 0 errors
- i18n: 4,855 keys (EN/FR parity maintained, no changes this round)
- `MainWindow.xaml.cs`: 4,895 → 3,490 lines across Chantier 1 (Step 1 extracted `ContextMenuFactory`, Step 2 extracted `ToolsTabPopulationService`, Step 3 extracted `MainWindow.Localization.cs`)

---

## [v2026.041301] - 2026-04-13

### Sessions rename + full project audit pass

#### UX - Servers → Sessions rename
- **Wholesale rename** of all user-facing "Servers" labels to "Sessions" across navigation tabs, sidebar tabs, dialog titles, status bar, tooltips, error messages, accessibility names, onboarding steps, and tree/empty-state hints - better reflects that Heimdall manages local shells (PowerShell, CMD, WSL) alongside remote SSH/RDP/VNC/SFTP/FTP/Citrix sessions
- **XAML element renames**: `TabServers → TabSessions`, `SidebarTabServers → SidebarTabSessions`, `SidebarServersContent → SidebarSessionsContent`, `ServerTreeView → SessionTreeView`, `ServerTreeColumn → SessionTreeColumn`, `ServerDetailPanel → SessionDetailPanel`, `Mw_AddMenuServer → Mw_AddMenuSession`, `Mw_EmptyBtnAddServer → Mw_EmptyBtnAddSession`, `Mw_EmptySelectServer → Mw_EmptySelectSession`
- **MainViewModel**: `IsServersTabSelected → IsSessionsTabSelected`, `_selectedTab` / `_previousTab` defaults `"Servers" → "Sessions"`, all tab-routing string literals updated
- **Event handlers**: `OnServersTabChecked → OnSessionsTabChecked`, `OnSidebarTabServersChecked → OnSidebarTabSessionsChecked`
- **Preserved as-is** (intentional): `ServerListViewModel`, `ServerItemViewModel`, `ServerDialog`, `ServerProfileDto`, `ServerId` / `OriginalServerId` model properties, `EphemeralFileServer`, `X11ServerManager`, `servers.default.json` filename, and every `server` reference in tool help text that means an actual remote machine (HTTP / DNS / SMB / FTP / VNC / TLS / SSH server, host key verification, etc.)

#### UX - Sidebar tab persistence (PERF-99 / DOC-03)
- **Bidirectional persistence**: new `PersistSidebarTabChoice(bool isTools)` writes the choice via `ConfigManager.MergeSettingAsync(s => s.ShowToolsPanel = isTools)` whenever either RadioButton is checked. Previously only the onboarding flow set `ShowToolsPanel = true`; manually switching back to Sessions never wrote `false`, so every subsequent launch defaulted to Tools
- **`_sidebarTabRestored` startup guard**: prevents `InitializeComponent()`'s default `IsChecked="True"` from clobbering the persisted preference before the `Loaded` handler can restore it. The `OnSidebarTabSessionsChecked` / `OnSidebarTabToolsChecked` handlers no-op until the flag is set in the Loaded handler, immediately after the restore block
- **Onboarding cleanup**: removed the dead in-memory `vm.CurrentSettings.ShowToolsPanel = true` assignment that never actually persisted (the subsequent `MergeSettingAsync(s => s.OnboardingCompleted = true)` reloads from disk and only mutates that one field). Now the RadioButton check naturally routes through the new persist helper

#### Performance
- **PERF-05 (critical) - Async/await replaces blocking `.GetAwaiter().GetResult()`** in 4 sites:
  - `RestoreWindowBounds`: signature changed to `(AppSettings settings)`, settings now passed from the Loaded handler (already loaded by `LoadCommand.ExecuteAsync`)
  - `OnClosing`: converted to `protected override async void` with a deferred-close pattern (`_closeConfirmed` guard). Cancels the close, awaits `ShowSaveDiscardCancelAsync`, then re-invokes `Close()` - previously deadlocked on the dispatcher when the dialog tried to post back
  - `EphemeralFileServer.StartHttpServer` / `StartTftpServer` → renamed to `StartHttpServerAsync` / `StartTftpServerAsync` with `await StopHttpServerAsync()` / `await StopTftpServerAsync()` for the double-start path. Caller (`OnShareFolderClick`) converted to `async void`
- **PERF-01 - Event cleanup in `MainWindow.OnClosed`**: stored 4 long-lived event handler delegates in fields (`_connectionPropertyChangedHandler`, `_serverListPropertyChangedHandler`, `_externalToolsChangedHandler`, `_localeChangedHandler`) so they can be unsubscribed via `-=` on close. Without this, the captured-`this` lambdas kept the window rooted past `Close()`
- **PERF-07 - Draw.io excluded from Debug builds**: `Heimdall.App.csproj` `<Content Include="Assets\drawio\**">` now wrapped in `Condition="'$(Configuration)' != 'Debug'"`. Saves ~48 MB / 2258 files copied to `bin/Debug/` on every iterative dev build. `DiagramEditorView.InitializeWebViewAsync` shows a localized "Release-only" fallback panel (new key `DiagramEditorDebugOnly`) when the directory is missing instead of crashing
- **PERF-09 - Lossless PNG re-compression**: `icon-flat.png` 4.41 → 4.19 MB (-224 KB), `icon-rays.png` 4.55 → 3.18 MB (-1.37 MB) via Pillow `optimize=True compress_level=9` with byte-perfect pixel verification. `logo.png` and `splash-screen.png` left untouched (already encoded by a stronger optimizer; Pillow output was *larger*). ~1.6 MB saved on disk

#### Code Quality
- **CQ-08 - `sealed` modifier** added to **225 non-inherited declarations** (170 classes + 55 records) across 9 projects: TwinShell.Core (60), TwinShell.Infrastructure (48), Heimdall.Core (45), TwinShell.Persistence (33), Heimdall.App (20), Heimdall.Ssh (9), Heimdall.Sftp (5), Heimdall.Rdp (3), Heimdall.Terminal (2). Audit script applied skip rules for inherited types (built a cross-codebase derived-name index), WPF view bases (`Window`/`UserControl`/`Page`/`Control`/`MarkupExtension`), classes containing the `virtual` keyword in their body, and an explicit blocklist for COM event sinks (`MsTscAxEventSink`). Zero build errors, zero rollbacks
- **CQ-06 - Empty `catch {}` blocks fixed in `BackupService.cs`** (3 sites): temp directory cleanup, backup metadata read, backup metadata write - all replaced with `catch (Exception ex) { _logger.LogWarning(ex, ...) }` using the existing injected `ILogger<BackupService>`. Other bare catches across the codebase already had inline rationale comments (`/* best effort */`, `/* already exited */`, etc.) and were left untouched

#### Accessibility
- **A11Y-04** - `LogViewerView` `BtnTail` `ToggleButton` now sets a descriptive `AutomationProperties.Name` (new key `A11yLogViewerTailToggle` - EN: "Toggle live tail mode" / FR: "Activer/désactiver le mode tail temps réel") via the existing code-behind localization pattern. The previous "Tail" label was non-descriptive for screen reader users. Every other tool-view `ToggleButton` was audited - this was the only gap

#### UI
- **Settings toolbar button truncation** - replaced fixed `Width="130"` / `Width="160"` with `MinWidth` on 4 buttons (`Mw_SettingsResetBtn`, `Mw_SettingsExportBtn`, `Mw_SettingsImportBtn`, `Mw_SettingsCitrixBtn`). French translations now auto-size instead of clipping mid-word. `SecondaryButtonStyle` already defines `Padding="16,8"`, so no inline padding override needed

#### i18n
- **fr.json mojibake repair (1170 substitutions across 631 lines)**: fixed double-UTF-8 encoding affecting all French accented characters (ô è é à ç î ê ù â É À) via a two-pass codec round-trip - pass 1 (latin-1) for accented lowercase forms, pass 2 (CP1252) for the uppercase `É` / `À` whose smart-punctuation second char (`‰` U+2030, `€` U+20AC) sits outside the latin-1 0x80-0xBF continuation range. `WindowTitle` now correctly displays "Centre de Contrôle d'Accès Distant"
- **Stale Heimdall-profile values cleaned** (13 keys × 2 locales): `ErrorEmergencyResolveServers`, `ErrorEmergencySaveServers`, `ErrorRestoreServersFailed`, `SettingsApplyModeToAll`, `ConfirmDeleteGatewayDetailMessage`, `ToolSshConfigGenerateAllHint`, `AccessSearchFilter`, `SearchResultCount`, `AccessDetailConnect`, `AccessEmptyImport`, `A11ySearchAndFilter`, `OnboardingStep1Title`, `OnboardingStep1Desc` - all updated from "server(s)" to "session(s)" where the term refers to a saved profile, not an actual remote machine
- **Sessions rename** (locale value updates for the wholesale UX rename): `TabSessions`, `SidebarTabSessions`, `A11ySidebarTabSessions`, `A11ySessionsTab`, `StatusBarSessions`, `EmptyStateBtnAddSession`, `EmptyStateSelectSession`, `AddMenuSession`, plus 119 value-only updates across status messages, dialog titles, confirmations, tooltips, tree/empty-state hints, error messages, scheduled task labels, and accessibility names. Dropped the duplicate `NavTabServers` (`NavTabSessions` already existed)
- **+2 keys** (EN/FR): `DiagramEditorDebugOnly`, `A11yLogViewerTailToggle`. Final state: 4855 keys per locale, parity verified, JSON valid

#### DevOps
- **DEVOPS-02** - `dotnet list package --vulnerable --include-transitive` step added to `.github/workflows/ci.yml` after the test step. Emits a `::warning::` instead of failing the build (vulnerability databases occasionally have false positives or no upgrade path; informational only). Implemented in `pwsh` to match the runner's default shell

#### Documentation
- **DOC-03** - `CLAUDE.md` updated for the Sessions rename: 3 stale "Servers" references in the sidebar/tools description and Session-Grid airspace section. The 6 remaining "server" hits are all preserved C# class/file/property identifiers (`EphemeralFileServer`, `X11ServerManager`, `ServerListViewModel`, `servers.default.json`, `ServerId`, `### ServerDialog` section header)

#### Testing
- **+37 new tests** in `tests/Heimdall.App.Tests/` covering services with previously zero coverage:
  - `ThemeServiceTests` (10 - 4 active + 6 `[Skip]` for WPF Application context): `AvailableThemes` enumeration, constructor defaults, `ThemeRevision` initial value, no-throw under no-Application. Migration / idempotence / event / canonical-casing scaffolds wait for a future WPF fixture
  - `MigrationServiceTests` (13): `DetectLegacyInstallation` positive/negative/null path, `ImportFromLegacyAsync` round-trip with valid settings + server inventory, empty arrays, malformed JSON, missing-file failure mode
  - `EphemeralFileServerTests` (14): HTTP/TFTP lifecycle, argument validation, idempotent stop-when-not-running, **PERF-05 double-start regression guard**, `Dispose`/`DisposeAsync` cleanup, `GetLocalIpAddress` static helper. Each test uses a distinct port in the IANA dynamic range (49510-49514) and silently skips when port acquisition fails for restricted CI environments
- All new tests follow the existing project pattern: xUnit only, `IDisposable` cleanup with temp directories, no mocking library

#### Housekeeping
- Tests: **1,761 passing** (was 1,724) + 6 skipped (intentional WPF scaffolds)
- i18n: 4,855 keys (EN/FR parity maintained, +2 net)
- Build: clean, 0 warnings, 0 errors

---

## [v2026.041202] - 2026-04-12

### Theme system overhaul - centralized ThemeService, 7 Dracula variants only

#### ThemeService (single owner of the theme swap)
- **`Services/ThemeService.cs`**: singleton DI service with `ApplyTheme(string?)` as the only code path that replaces the theme `ResourceDictionary` in `Application.Resources.MergedDictionaries`
- **Idempotent swap**: no-op when the requested theme is already active; searches the existing dictionary via `Source.OriginalString.Contains("Theme.xaml")`
- **Legacy migration**: settings containing `"Dark"` or `"Light"` are silently migrated to `DraculaPro` and persisted via `ConfigManager.MergeSettingAsync`
- **`ThemeRevision`**: monotonic counter bumped *before* the `ThemeChanged` event fires, used by XAML `MultiBinding` triggers
- **DWM integration**: every open `Window` gets its dark-mode title bar flag refreshed via `WindowThemeHelper.ApplyCurrentTheme` after each successful swap
- **Duplication removed**: `App.xaml.cs` and `MainViewModel.cs` no longer contain their own theme switch statements (the previous duplication was the root cause of commit `0d3d9c0`, where `ApplyThemeFromSettings` only knew Dark/Light)

#### Themes removed
- **Deleted**: `src/Heimdall.App/Themes/DarkTheme.xaml`, `src/Heimdall.App/Themes/LightTheme.xaml`
- **Kept**: 7 Dracula variants - `DraculaProTheme` (default), `AlucardTheme`, `BladeTheme`, `BuffyTheme`, `LincolnTheme`, `MorbiusTheme`, `VanHelsingTheme`
- `App.xaml` default merged dictionary → `Themes/DraculaProTheme.xaml`
- `config/settings.default.json`, `AppSettings.DefaultTheme`, `SettingsViewModel._defaultTheme`, `SchemaValidator.ValidThemes` all updated to `DraculaPro` / the 7-variant set
- Settings theme `ComboBox` in `MainWindow.xaml` cleaned up (removed `Mw_ThemeDark` and `Mw_ThemeLight` items + their localization hooks)

#### Theme reactivity - converters, code-behind, editor
- **Brush-resolving converters** (`ConnectionTypeToColorConverter`, `ConnectionTypeToBrushConverter`, `ConnectionStateToBrushConverter`, `ServerStatusToColorConverter`) implement both `IValueConverter` *and* `IMultiValueConverter` with a shared `ResolveBrush` helper. XAML sites route them through `MultiBinding [value, DataContext.ThemeRevision]` so WPF re-runs the converter on each swap. `ElementName=MainWindowRoot` required (not `RelativeSource AncestorType=Window`) so the binding resolves from inside Command Palette `Popup` content
- **Generic resource-key converters**: `ResourceKeyToBrushConverter` (dual `IValue`/`IMulti`, used by the sidebar Tools `TreeView`) and `ResourceKeyToGeometryConverter` (simple `IValue`, resolves `Geo.Tool.*` keys)
- **Code-built UI in `MainWindow.xaml.cs`** (`PopulateToolsTab`, `RefreshToolsTabSections`, `CreateToolsTabCard`, `UpdateToolLaunchContextLabels`): `element.SetResourceReference(<DP>, "BrushKey")` instead of caching `Brush` instances from `FindResource`. Hover-state toggles call `SetResourceReference` with a conditional key rather than flipping pre-cached brushes
- **`EmbeddedEditorView`**: reads AvalonEdit chrome colors (`Background`, `Foreground`, `LineNumbersForeground`, `SelectionBrush`, `CurrentLineBackground/Border`) via `ResolveColor("BrushKey", fallback)` - no more Dark/Light branches. Subscribes to `ThemeService.ThemeChanged` in `Loaded`, unsubscribes in `Unloaded`. Syntax token palette stays fixed Dracula (shared across all variants)
- **Hardcoded hex cleanup in `MainWindow.xaml`**: `ContentDropZone` background → `{DynamicResource DragDropOverlayBackground}`, broadcast-mode `DataTrigger` → `{DynamicResource BroadcastActiveBrush}`

### Sidebar UX redesign - tabbed Servers / Tools panel

- **Tabbed sidebar**: two `RadioButton`s (`SidebarTabServers` / `SidebarTabTools`, `GroupName=SidebarTabs`) replace the collapsible `ToolsQuickPanel` (`MaxHeight=350`, bottom-docked). Both tabs now share the full sidebar height; `Visibility` of `SidebarServersContent` / `SidebarToolsContent` is bound to each RadioButton's `IsChecked`
- **`SidebarTabStyle`** (`CommonControls.xaml`): flat `RadioButton` template with accent underline on `IsChecked`, `HighlightBrush` on hover, `FocusIndicatorBrush` on keyboard focus - all colors via `DynamicResource`
- **Servers tab**: unchanged - toolbar (search, add, expand/collapse) + `ServerTreeView`
- **Tools tab**: filter `TextBox` + context label + full-height `TreeView` with collapsible categories. Data model:
  - `SidebarToolCategoryViewModel` (ObservableObject): `CategoryName`, `BrushKey`, `Tools`, `VisibleCount`, `IsExpanded`, `IsVisible`
  - `SidebarToolItemViewModel`: `Id`, `Name`, `BrushKey`, `IconGeometryKey`, pre-lowercased `Searchable` blob (`name + aliases`)
- **Lazy populate**: `BuildSidebarToolsData()` reads `ToolRegistry.All`, groups by `Category`, sorts alphabetically per group - invoked on first `SidebarTabTools.Checked` and rebuilt when `ToolRegistry.ExternalToolsChanged` fires
- **Filter**: `Searchable.Contains(filterLower)` per item, auto-expand matching categories, empty-state label when no results
- **Launch flow**: `LaunchSidebarTool(item)` reuses the same primitives as the full-page Tools tab (`CreateInheritedToolContext` / `ResolveToolTabTitle` / `vm.OpenToolTabAsync` / `vm.TrackRecentTool`)
- **Ctrl+Shift+T**: toggles the active sidebar tab. Gotcha: setting `RadioButton.IsChecked = false` on a grouped button does NOT auto-check the sibling; `ToggleSidebarTab()` explicitly assigns `IsChecked = true` on the target
- **Persistence**: reuses the existing `ShowToolsPanel` bool setting (`true` = Tools tab active at startup)

### Locales
- +4 keys (EN/FR): `SidebarTabServers`, `SidebarTabTools`, `A11ySidebarTabServers`, `A11ySidebarTabTools`

### Removed
- `Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`
- `ToolsQuickPanel`, `BtnToggleToolsPanel`, `ToolsToggleChevron`, `Mw_ToolsToggleLabel`, `Mw_ToolsPanelHeaderLabel`, `Mw_ToolsPanelNoResults`, `Mw_ToolsPanelContextText`, `Mw_ToolsScanIndicator`, `ToolsCategoryStack`, `ToolsPanelScroll`, `ToolsPanelScrollHint`
- `MainWindow.ToggleToolsPanel()`, `PopulateToolsPanel()`, `CreateToolCard()`, `PersistToolsPanelState()`, `OnToolsFilterChanged`, `OnToolsPanelScrollChanged`, `_toolsPanelPopulated`
- `App.xaml.cs::ApplyThemeFromSettings()` and `MainViewModel::OnThemeChanged()` - both switch statements moved into the centralized `ThemeService`

### CI fix - SDK 10.0.201 overload resolution
- `dotnet format` on SDK 10.0.201 mis-inferred `var queryLower = query.ToLowerInvariant()` as `int` in 3 specific sites with lambda / nested `var` contexts, routing `string.Contains(string, StringComparison)` to the `char` overload (CS1503). Replaced `var` with explicit `string` types in `MainWindow.OnSettingsSearchTextChanged` and `OnSidebarToolsFilterChanged` - 67 other call sites in the codebase were unaffected
- `dotnet format` pass applied in a separate commit to fix ENDOFLINE / CHARSET / IMPORTS drift that had accumulated across recent PRs

### Housekeeping
- Tests: 1,730 passing
- i18n: parity maintained EN/FR (+4 keys)
- CI build: .NET 10.0.x runner

---

## 2026-04-02: Delete typed in a terminal no longer deletes a session (v2026.040204)

### Terminal keyboard fix - Delete key no longer triggers server deletion

- **Root cause**: WebView2 SDK routes keys via `AcceleratorKeyPressed` → synthetic WPF `KeyDown`, but `Keyboard.FocusedElement` stays stale on the TreeView. The previous fallback (`FindAncestor<TreeView>` exclusion) was self-defeating in the most common scenario (user clicks TreeView then terminal).
- **Fix**: Check `e.OriginalSource is WebView2` in the `OnKeyDown` handler - the SDK always sets `OriginalSource` to the WebView2 control for terminal-originated keys. Removed the unreliable `ActiveSession.ConnectionType` + `TreeView` exclusion fallback.

## 2026-04-01: Command Library layout, feedback and search speed (v2026.040102)

### Command Library UX audit - layout, responsiveness, feedback, performance

#### Layout
- **Generator panel sticky buttons**: Copy/Send/Edit/Delete action buttons moved outside the ScrollViewer into a fixed Grid row - always visible regardless of parameter count, notes, or examples in the scrollable area
- **Generator ↔ History mutual exclusion**: selecting an action auto-closes the History panel; toggling History auto-closes the Generator - prevents both panels from crushing the action list on 1080p split panes
- **Responsive filter bar**: replaced DockPanel with Grid+WrapPanel - search TextBox always gets full width (own row), filter ComboBoxes wrap gracefully on narrow panes instead of crushing the search input
- **HistoryList themed hover/select**: added ControlTemplate with SurfaceBrush (hover) and CardBrush (select) matching the ActionList visual treatment

#### Feedback
- **Loading indicator**: ToolLoadingBarStyle ProgressBar shown during initial data load with `finally` block for guaranteed cleanup on error
- **Example click clears stale validation**: clicking a pre-built example now clears any previous parameter validation error

#### Performance
- **O(1) search filtering**: replaced `_searchResults.Any(r => r.Id == ...)` (O(n) per item) with a `HashSet<string>` lookup in `FilterPredicate`

#### Dialog
- **DefaultValue watermark**: both Windows and Linux parameter DefaultValue TextBoxes now use `WatermarkTextBoxStyle` - placeholder text ("Default value") visible when empty and unfocused

---

## [v2026.033108] - 2026-03-31

### Fix tunnel scan - host discovery, per-probe timeout, zombie prevention

#### Network Cartography (critical fix)
- **Root cause**: scanning via SSH tunnel found only 1 host (the gateway itself) instead of the full subnet. Two bugs: (1) no host discovery phase (ping sweep, ARP) - only hosts with open ports on the scanned list were returned, (2) sequential `/dev/tcp` probes with no per-probe timeout - a single filtered port blocked the entire scan per IP for 20-127 seconds (kernel TCP retransmit timeout), causing `CommandTimeout` to kill the command before most ports were tested
- **Phase 1 - Host discovery**: batch ping sweep via SSH (all IPs as parallel background jobs in a single `CreateCommand`), ARP table read (`/proc/net/arp`) for ICMP-blocked hosts, automatic fallback to full-subnet scan when ping is restricted on the gateway
- **Phase 2 - Batch reverse DNS**: single SSH command for all alive hosts (was one command per IP)
- **Phase 3 - Parallel port probes**: all ports for a host run as background bash jobs simultaneously (`(echo >/dev/tcp/IP/$p && echo $p) &`), bounded by `sleep 5; kill $(jobs -p); wait` fence - no single filtered port can block the scan
- **Explicit `bash -c`**: ensures `/dev/tcp` support regardless of the gateway's login shell (`dash`/`sh` lack it)
- All alive hosts now included in results (even those with no open ports), matching direct scan behavior

#### Port Scanner, Banner Grabber, Firewall Tester, Default Credential Scanner
- **Same `/dev/tcp` fix**: all four tools' tunnel probe functions wrapped with `timeout 2 bash -c` to prevent filtered ports from leaving zombie bash processes on the gateway
- `CommandTimeout` raised from 2-3s to 5s as a safety net (per-probe timeout is now the primary mechanism)

#### i18n
- +3 keys (EN/FR): `ToolNetMapTunnelPingSweep`, `ToolNetMapTunnelDiscovered`, `ToolNetMapTunnelScanningHost`

#### Housekeeping
- Tests: 1,714 passing (unchanged)
- i18n: 4,688 keys (EN/FR parity maintained)

---

## [v2026.033006] - 2026-03-30

### UX audit remediation - Dispose memory leaks, i18n format strings

#### Memory Leak Fixes
- **18 tool views**: added event handler unsubscription (`-=`) in `Dispose()` for all subscriptions (`+=`) made in constructors - prevents views from being retained in memory after tab closure
- Affected views: ArpMonitor, Base64, CertInspector, CrontabBuilder, DateTimeConverter, HackerSimulator, HttpStatusCodes, IpConverter, NetworkCalculator, NetworkCartography, Notes, Ping, PortScanner, ServiceStatus, SubnetCalculator, TextCaseConverter, TextDiff, MilkdownEditor
- Timer cleanup: `Tick -= handler` added before `Stop()` on all `DispatcherTimer` fields (Arp, Ping, ServiceStatus, HackerSimulator, TextDiff, DateTimeConverter)
- WebView2 cleanup: `NavigationStarting` and `WebMessageReceived` unsubscribed with null guard in MilkdownEditorControl

#### i18n
- **DefaultCredentialView**: replaced string concatenation (`service + " " + L(key)`) with proper `string.Format(L(key), service)` for RTL-safe formatting
- Updated locale keys `ToolDefCredDetailAccepted` and `ToolDefCredDetailRejected` to use `{0}` placeholder (EN + FR)

#### Housekeeping
- Tests: 1,714 passing (unchanged)
- i18n: 4,685 keys (EN/FR parity maintained)

---

## [v2026.033005] - 2026-03-30

### Security audit remediation - context-aware sanitization, external tools, a11y

#### Security
- **Context-aware placeholder sanitization**: `InputValidator.IsShellTarget()` detects shell interpreters (cmd.exe, PowerShell, bash, sh, zsh, wsl, cscript, wscript, mshta) and script extensions (.bat, .cmd, .ps1, .vbs, .js, .wsf, .hta). Shell targets get strict metacharacter stripping; regular .exe targets get relaxed stripping that preserves `()`, `'`, `%` in legitimate values (double quotes always stripped for MSVC CRT safety)
- Applied to both `ExternalToolDefinition.ResolveArguments()` (user-defined tools) and `CommandCredentialProvider.ExpandTemplate()` (credential provider CLI)
- **VNC WebSocket Origin validation**: replaced `StartsWith` with exact `Uri` host matching to prevent CSWSH subdomain bypass
- **Command palette tool shadowing**: external tools now always searched alongside native tool prefix matches (previously hidden when a native tool prefix matched first)
- **External tools config validation**: save blocked on empty name/path or duplicate names with inline error via `ValidationSummary`; `ExternalToolItemViewModel` uses `[Required]` + `[NotifyDataErrorInfo]`
- **Credential provider soft failures surfaced**: `ShowWarning()` dialog when `GetCredentialAsync()` returns null (empty output or non-zero exit) instead of silent fallthrough
- **ServerDialog async**: removed `.GetAwaiter().GetResult()` blocking calls, replaced with async `Loaded` handler
- **RunHidden alignment**: `CreateNoWindow = true` added to context menu launch path (was only on palette path)

#### UX
- **External tools editor**: Browse button for working directory; structured placeholder help panel; live command preview with resolved placeholders from selected server; Test button to launch from Settings; binary existence validation on save
- **Credential provider setup**: preset dropdown (KeePassXC, Bitwarden CLI, 1Password CLI, pass); database path browse button; Test button with inline feedback (success/no result/timeout/error); placeholder hint below command field
- **Onboarding interactive**: each step now navigates to the relevant UI area (Step 1 → Servers tab, Step 2 → Settings, Step 3 → enables Tools panel); keyboard a11y (Escape, Tab cycle, focus, synced AutomationProperties.Name)
- **Configurable external tool timeout**: `ExternalToolTimeoutMs` in Settings > Advanced (default 60s, range 5s-600s), replaces hardcoded 60s in ExternalToolWrapperView
- **Tool scan indicator**: "Scanning..." label on Tools panel header during background third-party tool detection

#### Previous (v2026.033005-pre)
- **External tool placeholder resolution**: `{Port}` now resolves to the protocol-specific port (SSH→22, FTP→21, VNC→5900, Telnet→23) instead of the generic RDP port; `{KeyFile}` placeholder now populated from server SSH key path
- **Process timeout cleanup**: external tool wrapper kills the process tree on timeout/cancel in both standard and elevated (UAC) code paths
- **Credential provider stderr deadlock**: stderr is now drained concurrently to prevent 4KB pipe buffer deadlock on Windows
- **Settings dirty flag**: inline edits to external tool properties now correctly mark Settings as dirty
- **ServerDialog i18n**: 44 new keys (EN/FR) covering port labels, help text, session kinds, mode summaries, tunnel descriptions, and gateway captions for all 8 protocols
- **Ctrl+K palette**: external tool placeholders resolved against selected server when available

#### Housekeeping
- `InternalsVisibleTo` added to `Heimdall.Core.csproj` for `Heimdall.Core.Tests` (ExpandTemplate testing)
- `VENDORED.md` manifests added for Assets/Tools (plink 0.83, gsudo 2.5.1), Assets/vnc (noVNC 1.5.0, pako 1.0.3), Assets/drawio (26.0.9) - upstream versions, licenses, and review dates
- i18n: +189 keys (4,685 total, EN/FR parity)
- Tests: 1,714 passing (+81 new: IsShellTarget, context-aware sanitization, ExpandTemplate relaxed/strict paths)

---

## [v2026.033004] - 2026-03-30

### Network Cartography - multi-probe discovery, new columns, SNMP OID classifier

#### Discovery Pipeline
- ARP table seeded before ping sweep: hosts known to the OS bypass ICMP
- Multi-probe fallback for undiscovered IPs: reverse DNS + NetBIOS Name Service + TCP connect on 5 key ports (22, 80, 443, 445, 3389)
- Filter empty hosts: `HostScanResult.HasMeaningfulData` removes IPs with no ports, hostname, role, or metadata from both display and CSV export

#### DataGrid & Export
- New **MAC Address** column (after IP)
- New **Latency** column (after OS, shows ping round-trip in ms)
- CSV export filters out empty hosts (no more 238 phantom rows on a /24)

#### SNMP Enterprise OID Classifier
- Cisco: routers (1.3.6.1.4.1.9.1), Catalyst switches (9.5), switches (9.6) - confidence 80-85%
- Juniper, MikroTik, Fortinet, Palo Alto, VMware, Microsoft OID branches
- Boosts role classification confidence on OID match

#### Housekeeping
- i18n: +2 keys (4,452 total, EN/FR parity)
- Tests: 1,610 passing

---

## [v2026.033003] - 2026-03-30

### UX audit fixes, CIDR auto-detection, and scan timeout resilience

#### Accessibility & Keyboard
- AutomationProperties.Name on MainWindow navigation tabs (Servers, Tunnels, Scheduled, Settings, About) via `{loc:Translate}`
- TabIndex keyboard navigation added to 5 tool views: HackerSimulator, CronJobManager, PasswordAudit, SshKeyAudit, DiagramEditor
- GridSplitter accessibility label in SplitContainerControl
- WCAG contrast fix: replace Opacity="0.6" on settings unit suffixes with TextDisabledBrush

#### Visual
- Fix tool card hover: remove default WPF button chrome (bare ContentPresenter template), use HighlightBrush for hover background
- Fix SecNumCloudAuditView CornerRadius cast error (`CornerRadius` resource was cast as `Double`)

#### Network Tools
- Ping Monitor: add gateway routing via SSH (`CmbRouteVia` selector, tunneled ping via SSH exec)
- SecNumCloud Audit: auto-detect local CIDR on init, detect remote CIDR on gateway selection
- Extract shared `SubnetDetector` helper from NetworkCartography (reusable across tools)

#### Critical Bug Fix - Scan Timeout Resilience
- Fix scans silently aborting when per-operation timeouts fire: `CancellationTokenSource(timeout)` + linked token `OperationCanceledException` was indistinguishable from user cancellation
- 13 catch sites fixed across 7 files: CartographyEngine (ProbePortAsync, InspectTlsWithHttpAsync), SecNumCloudAuditEngine (6 check methods), NetworkScanner, HttpFingerprinter, FaviconHasher, BannerGrabberView, CertInspectorView
- Fix pattern: `catch (OperationCanceledException) when (!ct.IsCancellationRequested)` absorbs per-operation timeouts without aborting the entire scan

#### Housekeeping
- i18n: +11 keys (4,450 total, EN/FR parity)
- Tests: 1,610 passing (283 SSH + 131 App + 1,196 Core)

---

## [v2026.032903] - 2026-03-29

### Comprehensive UX audit - accessibility, async guards, empty states, keyboard across 49 tools

#### Accessibility
- Explicit `TabIndex` on 45 tool views (top-to-bottom, left-to-right visual order)
- 15 new empty state panels with localized icon + hint text
- 24 empty states migrated to shared `ToolEmptyStateIconStyle`/`ToolEmptyStateTextStyle`
- Watermarks added: PasswordAudit, SshKeyAudit, ServiceStatus
- DiagramEditor: tooltips on 13 toolbar buttons

#### Async & Keyboard
- SshKeyGenerator/CertificateGenerator: key generation moved to `Task.Run` (unblocks UI thread)
- TextDiffView: double-click guard + input disable during comparison
- Enter key wired: ArpMonitor, TextCaseConverter (`Ctrl+Enter`), CrontabBuilder, DateTimeConverter
- Focus on load: CrontabBuilder, ServiceStatus, DiagramEditor, HackerSimulator
- DiagramEditor: toolbar disabled until WebView2 initialization completes

#### Code Quality
- `DefaultPorts`: extended with 22 named constants, replacing magic numbers across presets
- `ToolAsyncStateController`: fix primary constructor redundant field re-declaration
- `ToolPickerDialog`: input validation via `InputValidator.Validate()`, trigger ordering fix
- `NetworkToolPresets`: DNS server labels localized, `DnsServerPreset` nested in class
- Remove dead `showUnpin` parameter from `CreateToolsTabCard`
- Fix regex false positives in `ToolXamlInputHardcodingTests`
- Fix fragile attribute-order assumption in `DenseToolTabOrderTests`

#### Housekeeping
- Remove 6 obsolete docs (UX_GITHUB_ISSUES.md, network-discovery research, 4 audit screenshots)
- i18n: +24 keys (4,453 total, EN/FR parity)
- Tests: 1,610 passing (283 SSH + 131 App + 1,196 Core)

---

## 2026-03-29: security, i18n and accessibility audit of the tools (v2026.032903)

### Comprehensive audit - security, i18n, accessibility, and robustness across 49 files

#### Security
- Centralize shell escaping in `InputValidator`: `EscapeShellArg()`, `EscapeForDoubleQuotedString()`, `ValidateDomain()`, `SanitizeCsvCell()`
- Add input validation + shell escaping on all `CreateCommand()` calls across 16 tool views (CWE-78 prevention)
- CSV formula injection prevention via `SanitizeCsvCell()` in 10 exporters + generic `ToolContextMenuHelper`
- CRLF sanitization on raw HTTP Host header construction
- IIS CVE predicates: proper version checks replacing always-true predicates

#### Fixed
- SslStream disposal in 7 files (try/finally + DisposeAsync + leaveInnerStreamOpen)
- SemaphoreSlim disposal in 6 files
- RSA/ECDSA crypto key disposal in 3 files (using var)
- X509Certificate disposal after clone, CTS disposal in finally
- Process kill-on-cancellation for DNS processes
- OperationCanceledException propagation at 40+ catch sites
- Blocking async converted to proper await (TlsAuditView certificate retrieval)
- Dead code removal (TlsAuditView cipher enumeration)
- Race condition on CTS lifecycle (Interlocked.Exchange)
- Password cleared on Dispose (PasswordAuditView)
- DKIM success message showing DMARC wording
- Punycode/IDN hostname validation (allow -- mid-label)

#### Internationalization
- Extract ~170 i18n keys from SecNumCloudAuditEngine, HtmlReportGenerator, and tool views
- SecNumCloudAuditEngine: `Func<string, string> localize` constructor parameter
- HtmlReportGenerator: `localize` parameter on `Generate()`
- Locale count: ~4,290 keys (EN/FR parity)

#### Accessibility
- AutomationProperties.Name on all interactive controls across 17+ XAML files
- Hardcoded English accessibility labels replaced with runtime-localized SetName() pattern

#### Data Model
- AuditScope.Targets: `List<string>` -> `IReadOnlyList<string>`

### UX audit - a11y, design tokens, i18n, and interaction across 49 tools

Three-pass cross-audit covering all 49 built-in tools (64 files, +809/-417 lines).

#### Accessibility
- 565 AutomationProperties.Name annotations in XAML (49/49 tool files covered)
- 592 AutomationProperties.SetName() calls in code-behind (49/49 files)
- 11 unnamed buttons given x:Name for a11y (ChmodCalculator presets, PasswordGenerator quick-lengths)

#### Design Tokens
- New `ToolContentMaxWidth` (700) token - 20 files migrated from hardcoded MaxWidth values
- New `PaddingButtonToolbar` (8,4) token - 17 buttons migrated (DiagramEditor, NotesToolView)
- ~90 buttons migrated to padding tokens (PaddingButtonCopy, PaddingButtonPreset, PaddingButtonPrimary, PaddingButtonToolbar, PaddingButtonHelp)
- Hardcoded `CornerRadius="3"` replaced with CornerRadiusXs token (SnmpWalker, CveLookup)
- Hardcoded `Foreground="White"` replaced with TextOnAccentBrush (SshKeyAudit, CveLookup)
- Hardcoded `FontSize="12"` / `FontSize="16"` replaced with FontSizeCaption / IconSizeMedium tokens

#### Interaction
- 8 tools now handle Enter key on input fields (UUID, SshKeyGen, CertGen, FirewallTester, NetworkCalc, SshConfigGen)
- 2 ProgressBars added (CronJobManager, ServiceStatus) for async loading feedback
- UUID BtnGenerate promoted from SecondaryButtonStyle to PrimaryButtonStyle

#### Internationalization
- FirewallTester placeholder moved from hardcoded XAML Tag to locale keys
- 6 new locale keys added (en.json + fr.json): ToolFwTestHostsPlaceholder, ToolCronJobA11yLoading, ToolServicesA11yLoading

---

## [v2026.032701] - 2026-03-27

### Comprehensive tool audit - robustness, accessibility, and UX (15 tools, 26 files)

#### Password Generator overhaul
- **3 generation modes**: Random, Syllable (CV/CVC), and Passphrase with per-mode presets
- **Optional clipboard auto-clear** (30s): checkbox in Advanced section, visual hint after copy
- **Custom presets filtered by mode**: only presets matching the current mode are shown
- **Title vs WordCase differentiated**: Title capitalizes first group only, WordCase capitalizes every group
- **Strength hidden when empty**: no more "Critical (0 bits)" on blank output
- **Quick-length highlight** now updates correctly after preset application
- **TextBox guards**: MaxLength on separator (4) and custom specials (64) inputs
- **Preset cache**: avoids disk I/O on every mode change
- **try/finally** on ApplyCustomPreset to prevent flag freeze on exception

#### Cross-tool robustness (12 files)
- **Clipboard.SetText protection**: 21 unprotected calls across 12 tools wrapped in `try/catch(ExternalException)` to handle locked clipboard gracefully (Base64, CertGenerator, Chmod, Crontab, Json, JWT, SshConfig, TextDiff, HostsFile, Notes, PasswordGenerator)
- **try/finally on boolean flags**: HackerSimulator (`_isRunning`, `_typingInProgress`, `_cursorVisible`), PingTool (`_isRunning`), PortScanner (`_isScanning`) - prevents UI freeze if setup code throws
- **CanClose()** added to ServiceStatus and CronJobManager to prevent close during async operations

#### Accessibility
- **LiveSetting="Polite"** added to 9 dynamic output elements across 7 tools (PasswordGenerator, ServiceStatus, CronJobManager, SshConfigGenerator, UUID, NetworkCalculator, LogViewer, NetworkCartography)
- **Focusable="True"** on PasswordGenerator output TextBox for keyboard navigation

#### i18n
- 2 new locale keys: `ToolPwdGenClipboardAutoClear`, `ToolPwdGenClipboardClearHint` (EN + FR)
- Total: 3,654 keys per locale

---

## [v2026.032606] - 2026-03-26

### Security Audit tool overhaul

#### Extensible scenario system
- **25 scenarios** across 6 categories (Visual, Attack, Deployment, Hardening, Incident, Identity) and 3 realism levels (Demo, Ops, Enterprise)
- **External JSON scenario packs**: template engine with `{{pick:...}}`, `{{number:min-max}}`, `{{hex:N}}`, `{{ip}}`, `{{mac}}` variables - add custom scenarios without recompiling
- **Playlist system**: ordered scenario sequences with 5 built-in playlists (Client Demo, SOC, DevOps, Compliance, Red Team)
- **Favorites**: star/unstar scenarios, filter by favorites
- **Toolbar redesign**: scenario picker, category/realism filters, text search, speed slider, playlist selector

#### New infrastructure scenarios (JSON-driven)
- Ansible Rolling Deployment, Multi-Hop Server Chain, Role Rollout / Hardening
- Vault Secret Rotation, HAProxy Blue/Green Promotion, Linux Patch Window
- AWX Job Template Rollout, Helm / Kubernetes Upgrade, PKI / Certificate Renewal

#### Playback features
- **Seed-based deterministic replay**: same seed reproduces identical scenario output
- **Transcript export**: text and Markdown format with per-scenario sections
- **Vintage CRT mode**: scanline overlay with flicker animation

#### Settings persistence
- Favorites, last scenario, playlist, random mode, vintage monitor state saved to `settings.json`
- 5 new `HackerSimulator*` properties in `AppSettings`

#### Code quality (post-review cleanup)
- 35 UI chrome strings extracted from inline `Tx()` to locale files (CI key-parity enforced)
- 9 redundant C# scenario builders removed (JSON-only, no dead code)
- Blocking `GetAwaiter().GetResult()` replaced with proper async
- 4 bare `catch {}` blocks narrowed to `catch (Exception)`
- 10 magic numbers extracted to named constants
- Duplicated `JsonSerializerOptions` consolidated to `static readonly` field

---

## [v2026.032605] - 2026-03-26

### Diagram Editor audit and embed protocol fixes

#### Diagram Editor (P1)
- **Empty diagram loading**: Canvas now initializes automatically on open (previously blocked on "Loading" until user clicked New)
- **Native autosave**: Replaced custom polling autosave (manual graph serialization via mxCodec) with draw.io's native `autosave`/`save` embed events - preserves full .drawio context
- **External link relay**: Help menu and external links now open in the default browser via `openLink` embed event
- **Menu bar hidden**: draw.io's built-in menu bar (File/Edit/View/Arrange/Extras/Help) disabled - `mxPopupMenu` dropdowns cannot open inside a WebView2 iframe due to pointer event routing limitations; Heimdall's own toolbar provides New/Open/Save/Export PNG

#### Architecture constraint documented
- draw.io embed mode requires `(window.opener || window.parent) != window` - iframe is mandatory (direct WebView2 load bypasses `initializeEmbedMode`)

#### CLAUDE.md
- Condensed from 495 to 170 lines (~65% reduction) - removed content derivable from code, kept all bug-prevention gotchas

---

## [v2026.032601] - 2026-03-26

### Comprehensive UX audit and Codex audit implementation

#### WCAG Contrast Fixes (P0)
- **Dark ErrorColor**: #FF5555 → #FF6B6B (5.13:1 on primary background)
- **Dark BorderColor**: #6272A4 → #7B8EC4 (4.41:1)
- **Dark TextDisabledColor**: #9298B0 → #A8AECA (4.17:1 on surface)
- **Light BorderColor**: #94A3B8 → #708090 (3.72:1)
- **Dark SurfaceColor**: #44475A → #4A4D64 (improved card/background separation)

#### Accessibility (P0-P1)
- **14 empty AutomationProperties.Name** replaced with declarative `{loc:Translate}` in MainWindow
- **Keyboard context menu**: Shift+F10 / Apps key opens context menu on TreeView
- **LiveSetting="Polite"**: SSH/RDP/VNC status text announced by screen readers
- **Icon button a11y**: Overlay reconnect/close buttons labeled in all embedded views
- **59 decorative MDL2 icons**: Hidden from screen readers via `AutomationProperties.Name=""`
- **Tab focus ring**: Navigation tabs show FocusIndicatorBrush on keyboard focus

#### ServerDialog Redesign (Codex Critique)
- **Auth fields in basic mode**: Username, password, SSH key now visible without Advanced toggle
- **Protocol-specific sections**: RDP/SSH/SFTP/VNC/FTP/Telnet/Local/Citrix each show relevant auth fields
- **Advanced mode reduced**: Only Connection diagram, Tunneling, Options, Info, Gateway Auth remain behind toggle

#### Scheduled Task Dialog (Codex Elevated)
- **New ScheduledTaskDialog**: Replaces two sequential InputDialogs with structured form
- **Server ComboBox**: Searchable dropdown from server inventory
- **Schedule type**: Daily (time picker) or Interval (minutes) with live validation
- **Next run preview**: "Next execution: tomorrow at 09:30" shown in real-time
- **Edit support**: Edit button + double-click on DataGrid row
- **Dirty state guard**: Warns on close with unsaved changes

#### Command Palette Safety (Codex P1)
- **Click = select only**: Single click highlights without executing
- **Enter / double-click = execute**: Prevents accidental connection launches
- **Ctrl+Enter = split**: Unchanged

#### Server Detail Panel Enrichment (Codex P2)
- **6 new metadata rows**: Project (with color dot), Username, Gateway, Auth summary, Tags, Favorite star
- **Auth summary**: Per-protocol (e.g., "SSH Key + Password", "Agent", "Prompt")
- **Gateway name resolution**: Resolved from inventory map

#### Settings Improvements (Codex Elevated)
- **Layout widened**: MaxWidth 600px → 900px for better desktop utilization
- **Sticky action bar**: Save/Reset/Import/Export pinned at top with border separator
- **Explicit Browse buttons**: "..." replaced with folder icon + "Browse" label on all 5 buttons
- **Search filter**: TextBox filters sub-tabs by keyword (bilingual EN/FR matching)

#### Filter Enrichment (Codex Medium)
- **8-field search**: Sidebar filter + Command Palette now search DisplayName, RemoteServer, Group, Username, ConnectionType, Environment, Tags, ProjectName

#### Validation Consistency (Codex Medium)
- **GatewayDialog**: Per-field inline errors (NameError, HostError, PortError, UserError)
- **ProjectDialog**: Per-field inline errors (NameError, DescriptionError)
- **Live re-validation**: Both dialogs re-validate on keystroke after first save attempt
- **Focus on dialog open**: First field auto-focused in GatewayDialog and ProjectDialog

#### Dirty State Guards (P1)
- **ServerDialog**: IsDirty tracking with _isInitializing guard, confirm on Cancel
- **GatewayDialog**: Same pattern with per-property tracking
- **ProjectDialog**: Same pattern

#### Typography & Visual Hierarchy (Codex Medium)
- **Scale widened**: Caption 11→12, Body 12→13, Subtitle 14→15, Title 18→20
- **SpacingLg**: 16→20 for more section breathing room
- **Section title margin**: Added top/bottom spacing in DialogCommonStyles
- **OpacityDisabled**: 0.55 → 0.60 for better dark theme distinction

#### Keyboard & Navigation
- **InputGestureText**: Ctrl+E, Ctrl+Del, Ctrl+N shown on context menu items
- **Tooltip shortcut hints**: Ctrl+Del, Ctrl+K added to toolbar buttons
- **Scroll position restore**: TreeView scroll offset saved/restored on tab switch
- **Discoverability hints**: Visible "Ctrl+N · Ctrl+K · F1" in empty state, detail panel, status bar

#### Additional Improvements
- **Last-used gateway**: Pre-selects in Add Server dialog (persisted in AppSettings)
- **SFTP cancel**: Icon button with mid-transfer cancellation via progress callback
- **LocalFileBrowserView**: Dynamic Name column sizing
- **MessageDialog**: Button order normalized (Cancel → Primary), resizable
- **InputDialog**: SizeToContent instead of fixed height
- **Button MinWidth**: Standardized to 80px across all dialogs

#### i18n
- 3,566 keys (EN/FR parity) - +87 keys
- `StringToBrushConverter` for project color dots in detail panel

#### Tests
- **1,586 tests** (1,196 Core + 283 SSH + 107 App), all passing

---

## [v2026.032508] - 2026-03-25

### Full UX audit implementation (P0-P2)

#### WCAG Contrast Fixes (P0)
- **FileIconColorConverter theme adaptation**: Replaced 6 hardcoded Dracula RGB brushes with theme-aware resources (FileScriptBrush, FileConfigBrush, etc.) - Light theme file icons now legible (was 1.5:1, now 4.5:1+)
- **Dark theme ErrorColor**: #FF6E6E → #FF5555 (4.2:1 → 4.6:1, meets WCAG AA)
- **Dark theme TelnetBadgeBrush**: #A0A0B0 → #B0B4C8 (4.5:1 → 5.2:1)
- **Light theme BorderColor**: #CBD5E1 → #94A3B8 (1.5:1 → 3.2:1, meets WCAG 2.1 § 1.4.11 non-text)

#### Data Loss Prevention (P1)
- **Unsaved settings warning on tab switch**: Save/Discard/Cancel dialog when leaving Settings tab with pending changes
- **Unsaved settings warning on app exit**: Same dialog in Window.Closing handler
- **3-button MessageDialog**: New `ShowThreeWay()` method + `BtnTertiary` for Save/Discard/Cancel pattern
- **Window size/position persistence**: Saves Width, Height, Left, Top, WindowState to AppSettings on close; restores on load with virtual screen bounds validation

#### Accessibility (P1)
- **Reduced-motion support**: Respects Windows "Show animations" setting (`SystemParameters.MenuAnimation`) - animation durations overridden to 0ms when disabled (WCAG 2.1 § 2.3.3)

#### Keyboard Shortcuts (P2)
- **Ctrl+W**: Close current session tab (with confirmation if connected)
- **Ctrl+Tab / Ctrl+Shift+Tab**: Cycle between session tabs (next/previous)
- **F1 help updated**: New shortcuts documented in EN/FR
- **Tooltip shortcut hints**: Toggle sidebar tooltip now includes "(Ctrl+B)"

#### UX Guards (P2)
- **Double-click connect guard**: `_connectingServerIds` HashSet prevents duplicate concurrent connections to the same server from rapid clicks

#### i18n
- 3,501 keys (EN/FR parity confirmed) - +2 keys (BtnDiscard)

#### Tests
- **1,586 tests** (1,196 Core + 283 SSH + 107 App), all passing

---

## [v2026.032506] - 2026-03-25

### UX audit phase 2: validation, palette redesign, protocol-driven add server

#### Server Dialog - Protocol-Driven Flow
- **Protocol selector**: New Step 1 with 8 large card buttons (vector icons + protocol colors) replaces the connection type dropdown in add mode
- **Contextual fields**: Form fields adapt to selected protocol - Local Shell shows only name, SSH shows host+port, etc.
- **Edit mode**: Read-only protocol badge, form pre-populated, protocol selector bypassed
- **Back button**: Returns to protocol selector in add mode without losing form data

#### Server Dialog - Inline Validation
- **Per-field errors**: Inline error messages below DisplayName, Server, Port, LocalPort, AudioMode, ColorDepth
- **Live re-validation**: Errors clear in real-time as user corrects fields (ValidateProperty per keystroke)
- **Tab error badges**: Red count badges on Tunneling and Options tabs when they contain errors
- **Auto-focus**: First invalid field receives focus on save, with automatic tab/advanced mode expansion
- **Protocol-aware validation**: Only relevant fields validated per protocol; HasErrors stays consistent via ClearErrors per-protocol cleanup
- **VNC port validation**: Added [Range] validation with i18n support
- **Reusable style**: FieldValidationErrorStyle in DialogCommonStyles.xaml

#### Command Palette (Ctrl+K) - Redesign
- **Two-line layout**: Line 1: protocol icon + name + badge; Line 2: host:port + username + project + group
- **Responsive width**: 550-700px (MinWidth/MaxWidth) instead of fixed 550px, MaxHeight 450px
- **Active session indicator**: Protocol-colored left rail on connected sessions
- **Protocol badge**: Short labels (RDP, SSH, TEL, CTX, SH, TOOL) with per-protocol colors
- **Correct endpoint per protocol**: SSH/SFTP use SshPort, FTP uses FtpPort, VNC uses VncPort, Telnet uses TelnetPort
- **FTP/Telnet usernames**: Palette now shows credentials for all protocols, not just SSH/RDP

#### Settings
- **Unsaved changes indicator**: Orange dot on Settings tab when IsDirty, with localized tooltip
- **Theme revert on discard**: Live theme preview reverts to saved theme when user discards changes
- **Locale key fix**: Unsaved settings prompt now uses correct i18n keys

#### Bug Fixes
- **ServerDialog crash**: Fixed LayoutTransform storyboard using `FrameworkElement` instead of `UIElement` (runtime BAML error)
- **Scrollbar inversion**: Added `IsDirectionReversed="True"` to vertical Track in custom ScrollBar template
- **Telnet port loss on edit**: Telnet connections now load TelnetPort (not RemotePort) and skip default port reset in edit mode
- **Focus persistence**: FocusFirstInvalidField no longer permanently changes user's advanced-mode preference
- **Application.Current null check**: PaletteActiveIndicatorConverter safe during shutdown

#### Detail Panel
- **Edit/Delete buttons**: Added to server detail panel alongside Connect for better discoverability
- **Accessibility**: AutomationProperties.Name on all new interactive controls

#### Empty State
- **"No selection" enriched**: Segoe MDL2 icon + hint text + Ctrl+K quick connect tip when servers exist but none is selected

#### i18n
- 51+ new keys with full EN/FR parity (validation, protocol cards, hints, palette)
- 3,478+ keys per locale

---

## [v2026.032507] - 2026-03-25

### Complete UX audit implementation (19/20 items from triple-audit: Claude, Codex, Gemini)

#### Accessibility & Tooltips
- **Tooltip campaign**: Added localized tooltips to all icon-only buttons across MainWindow, EmbeddedRdp/Ssh/Sftp/Vnc/Citrix views, LocalFileBrowser, NotesToolView, PasswordGenerator, SessionPaneControl, SplitContainerControl (~47 buttons)
- **AutomationProperties localized**: Moved 45 hardcoded English `AutomationProperties.Name` from XAML to code-behind `ApplyLocalization()` using i18n keys (`A11y*` pattern)
- **Minimum font size**: Raised `FontSizeSmallCaption` from 9px to 11px for better readability on dense exploitation screens

#### Zero Hardcoding compliance
- **ComboBoxItems extracted to i18n**: Terminal color schemes (5), PowerShell execution policies (5), shell executables (5), SSH key algorithms (3), certificate algorithms (2), file encodings (4), HMAC formats (2), ping intervals (5) - all use `Tag` for stored value, `Content` set via `ApplyLocalization()`
- **Hardcoded ToolTip="Copy" removed** from PasswordGenerator history button (now localized via `Loaded` event handler)

#### Theme & Contrast
- **Scrollbar thumb contrast fixed**: Dark theme #7B8298 → #A8B0CC (2.8:1 → 4.2:1), Light theme #C0C0C0 → #999999 (1.8:1 → 4.8:1) - meets WCAG 2.1 non-text contrast minimum
- **Badge/protocol brush consolidation**: 5 new badge brushes (VNC, FTP, Citrix, Telnet, Local) + RDP/SSH/SFTP badge colors aligned with protocol accent brushes for visual consistency
- **Toolbar ghost button pressed state**: Changed from TextSecondaryBrush (poor contrast) to HighlightBrush

#### Discoverability & Navigation
- **Tools panel visible by default**: 33 built-in tools now shown on first launch instead of hidden behind collapsed toggle
- **Ctrl+Shift+T documented in F1 help** (EN/FR)
- **Wording "server-first" updated**: StatusReady, EmptyStateSelectServer, SearchPlaceholder now reference tools and Ctrl+K - not just servers
- **Command Palette mode indicator**: Shows "Split Mode" / "Merge Mode" label when palette opens in split/merge context
- **Command Palette auto-close**: Closes on sidebar tab change and window deactivation (preserves StaysOpen=True for ActiveX airspace compatibility)

#### Design System
- **EmptyStateStyle**: New reusable style in CommonControls.xaml for empty/onboarding states
- **DialogCommonStyles.xaml**: Extracted 8 shared styles (label, section title, hint text, section card, form inputs) from ServerDialog/GatewayDialog/ProjectDialog into shared resource dictionary
- **FadeIn animation**: Applied to ToolsQuickPanel for smooth expand transition
- **Notes dirty indicator**: Header shows "Unsaved changes" warning via `ToolNotesUnsaved` key when editor has pending changes

#### Network Cartography
- **Scan progress indicator**: Real-time "Scanning: X/Y hosts..." TextBlock in scan toolbar, updated from `HostDiscoveryProgress` event

#### Progressive Disclosure (ServerDialog)
- **Simple/Advanced mode**: Essential fields (Name, Host, Port, Type, Project, Gateway) always visible; 5 advanced tabs hidden behind animated toggle with ScaleY + Opacity transition (300ms ease-out open, 250ms ease-in close)
- **Mode persistence**: Advanced mode preference saved to AppSettings via `ConfigManager.MergeSettingAsync()`

#### Declarative i18n (loc:Translate markup extension)
- **TranslateExtension**: WPF `MarkupExtension` enabling `{loc:Translate Key}` syntax in XAML - auto-updates on runtime language switch via `INotifyPropertyChanged` on indexer
- **LocalizationSource**: Singleton bridge between WPF binding system and `LocalizationManager` DI service
- **PinDialog migrated**: Full POC - all 7 manual localization calls replaced with declarative XAML bindings, code-behind reduced to focus logic only

#### Icon System Unification
- **BitmapImage system removed**: Deleted `ConnectionTypeToIconConverter`, `ConnectionStateToIconConverter`, `IconResources.xaml`, and 37 PNG files
- **Two-tier icon architecture**: Vector geometries (`Geo.*` in IconGeometries.xaml) for domain icons + Segoe MDL2 Assets for standard UI chrome
- **TreeView rewrite**: Replaced ~180 lines of MDL2 DataTriggers with 2 converter bindings (`TypeToGeoConverter` + `TypeToColorConverter`)
- **ToolRegistry updated**: All 33 tools reference `Geo.Tool.*` geometry keys with `FrozenDictionary` lookups
- **Documented conventions**: Comprehensive header in IconGeometries.xaml describing naming pattern and extension procedure

#### i18n
- 3,457 keys (EN/FR parity confirmed) - +111 keys (tooltips, A11y, ComboBox content, empty states, palette modes, scan progress, disclosure, etc.)

#### Tests
- **1,586 tests** (1,196 Core + 283 SSH + 107 App), all passing

---

## [v2026.032506] - 2026-03-25

### Notes audit fixes, template i18n, Tools panel UX

#### Notes tool - bug fixes from multi-model audit (Codex + Gemini)
- **P1 - Milkdown fallback**: `TryInitializeMilkdownAsync` now checks `MilkdownEditorControl.IsHostInitialized` after `InitializeAsync()` - machines without WebView2 runtime correctly fall back to AvalonEdit instead of showing a non-functional Milkdown host
- **P1 - camelCase settings mismatch**: `CreateStorageService()` and `LoadSidebarWidth()` now read camelCase property names (`notesDirectory`, `notesSidebarWidth`) matching `ConfigManager`'s `JsonNamingPolicy.CamelCase` serialization - configurable `NotesDirectory` path was silently ignored after any settings round-trip
- **P2 - Sidebar width persistence race**: replaced ad-hoc `settings.json` direct write with `ConfigManager.MergeSettingAsync()` - prevents concurrent TOFU host key writes or other settings updates from being silently overwritten
- **P2 - Wiki-link accent regression**: `Slugify()` now strips diacritics via Unicode normalization (`FormD` decomposition + `NonSpacingMark` removal) - `Procédure` slugifies to `procedure`, and `FindNotePathAsync()` uses accent-insensitive title fallback so `[[Procedure]]` resolves `# Procédure`
- **Sync save in CanClose/Dispose**: new `NotesStorageService.SaveNote()` synchronous method avoids `.GetAwaiter().GetResult()` sync-over-async pattern
- **`_pendingReadOnly` nullable**: `MilkdownEditorControl` uses `bool?` to correctly handle `SetReadOnly(false)` before editor ready

#### Notes tool - Zero Hardcoding compliance
- **Template factory i18n**: all 26 hardcoded template strings extracted to locale files (`ToolNotesTpl*` keys) - `NotesTemplateFactory.Create()` accepts optional `LocalizationManager` parameter, propagated from view → storage → factory
- **French translations**: templates fully localized (Objectifs, Chronologie, Résumé, Étapes, Retour arrière, etc.)

#### Tools panel UX refonte
- **Removed redundant header**: deleted the "Tools ▾" panel header and its close button - the toggle button at the bottom is the sole open/close control
- **Chevron state indicator**: toggle button shows `▲` when panel is closed, `▼` when open
- **Category headers with colored accent**: each category section now displays a 3px colored bar (Network=blue, Security=amber, Encoding=purple, System=teal) with uppercase label in matching color
- **Alphabetical sort**: tools within each category sorted alphabetically by localized name

#### Infrastructure
- `ConfigManager.MergeSettingAsync(Action<AppSettings>)`: atomic load-mutate-save under write lock for targeted property updates
- `App.Services` public accessor for DI service resolution from tool views
- `NotesTemplateFactory.RemoveDiacritics()`: reusable Unicode diacritics stripping

#### i18n
- 3,346 keys (EN/FR parity confirmed) - +48 keys (26 template sections + 22 existing updates)

#### Tests
- **1,586 tests** (1,196 Core + 283 SSH + 107 App), all passing - +10 new (3 sync save, 3 diacritics, 2 accent-insensitive wiki-link, 2 template i18n)

---

## [v2026.032505] - 2026-03-25

### Notes tool enhancements and swap panes fix

#### Notes: sidebar toggle, context menu, Dracula theme
- **Sidebar toggle**: collapsible TreeView panel via hamburger button in header bar - saves/restores width across toggles
- **Editor right-click context menu**: 17 Markdown formatting actions (Bold, Italic, Strikethrough, Inline Code, Code Block, Link, Image, Note Link, Headings 1-3, Bullet/Numbered/Task List, Blockquote, Table, Horizontal Rule) - works in both Milkdown (JS) and AvalonEdit (WPF) editors with localized labels (EN/FR)
- **Dracula theme**: full Dracula palette for Milkdown dark mode (#282a36 bg, #f8f8f2 fg, #bd93f9 purple accents, #8be9fd cyan links, #ff79c6 pink inline code) via native Crepe `--crepe-*` CSS tokens (removed legacy `@milkdown/theme-nord` import). AvalonEdit syntax highlighting colors updated to match

#### Fix: swap panes freeze
- **Async two-phase handoff**: `SwapSplitPanesAsync` detaches host controls, awaits visual tree stabilization (`AwaitVisualTreeAsync` at Loaded + ContextIdle priority), swaps model references, awaits again, then restores controls - prevents UIElement single-parent race between old and new `SessionPaneControl` instances
- **`SessionPaneControl` lifecycle guards**: `SyncContent()` and `UpdateOverlays()` gated by `IsLoaded`; `HostPresenter.Content` cleared in both `OnUnloaded` and `OnDataContextChanged`; PropertyChanged subscription only while loaded - prevents disconnected controls from stealing WebView2/ActiveX children

---

## [v2026.032404] - 2026-03-24

### Notes tool - Obsidian-style Markdown editor with Milkdown

#### New tool: Notes (#34 NOTES)
- **Milkdown WYSIWYG editor** via WebView2 (ProseMirror-based, MIT licensed) with AvalonEdit + syntax highlighting fallback
- **TreeView file explorer** mirroring filesystem hierarchy with folder icons, drag-and-drop between folders, and folder creation
- **4 templates**: Blank, Daily, Incident, Procedure - with contextual server metadata pre-fill
- **`[[wiki-link]]` support**: click navigation, back/forward history, auto-completion popup on `[[` keystroke
- **Tag filtering**: `> tags: infra, prod` metadata line, dynamic filter buttons
- **Export**: Confluence Storage Format XML (copy/export), HTML standalone
- **Drag-and-drop import** of external `.md` files
- **Context menu**: New/Daily/Incident/Procedure, New Folder, Rename, Duplicate, Delete, Open in Explorer
- **Autosave** with 850ms debounce, path traversal protection, atomic writes
- **Configurable storage path** via `NotesDirectory` in settings.json

#### Integration
- Server right-click → "Notes" submenu with all templates (pre-filled ToolContext)
- Command Palette: `Ctrl+K → notes`
- Dedicated `Geo.Tool.Notes` icon

#### Infrastructure
- New `Heimdall.App.Tests` project: **97 tests** (SimpleMarkdownConverter, ConfluenceStorageConverter, NotesTemplateFactory, NotesStorageService)
- Session tab context menu exclusion for tool TreeViews (prevents Split/Merge menu from intercepting tool-owned context menus)
- `WebView2Loader.dll` copied to bin root for `dotnet run` compatibility
- `PlaceholderRegex` fix: removed `^$` anchors that prevented inline placeholder restoration

#### i18n
- 3,298 keys (EN/FR parity confirmed)

#### Tests
- **1,576 tests** (1,196 Core + 283 SSH + 97 App), all passing

## [v2026.032403] - 2026-03-24

### Split/Merge audit - 7 fixes (bugs, robustness, cleanup dedup)

#### Bug fixes
- **CancellationTokenSource leak**: `CancelSession` now disposes the CTS after a 5-second delay (deferred dispose) - previously cancelled but never disposed, leaking one CTS per tab close
- **GridSplitter cursor**: cursor now updates dynamically (`SizeNS` for Horizontal, `SizeWE` for Vertical) in `ApplyLayout()` - previously hardcoded `SizeWE` regardless of orientation
- **Reconnect self-referential LayoutMemory**: `ReconnectPaneAsync` no longer calls `LayoutMemory.Record` (was recording the same server as both primary and secondary, polluting palette suggestions)
- **MergeExistingSession HostControl check**: now checks all source tree leaves via `EnumerateLeaves().Any(p => p.HostControl is not null)` instead of the primary shim - split tabs with a disconnected primary were incorrectly blocked from merging

#### Robustness
- **CancellationToken propagation**: `ConnectByProtocolAsync` now passes `ct` to all `ConnectionService.Connect*Async` protocol handlers - closing a tab during a slow tunnel or SSH handshake now actually cancels the connection attempt
- **Merge blocked feedback**: `MergeExistingSession` now shows a status bar message (`SplitMergeBlockedByTool`) when a busy tool pane prevents the merge - previously returned silently with no user feedback

#### Cleanup deduplication
- **`CloseAllPanes` extracted to SplitService**: centralized tab teardown (CanClose gate, cancellation, disconnect history, tunnel release, state reset, disposal) - `ConnectionViewModel.CloseSessionInternal` now delegates entirely to `SplitService.CloseAllPanes`, eliminating 30 lines of duplicated cleanup logic
- **ConnectionViewModel slimmed**: removed 3 unused DI dependencies (`ConnectionStateMachine`, `TunnelManager`, `ConfigManager`) and their imports after cleanup extraction

#### i18n
- Added `SplitMergeBlockedByTool` key (EN/FR)

#### Tests
- **1,479 tests** (1,196 Core + 283 SSH), all passing

## [v2026.032402] - 2026-03-24

### SplitService extraction + race condition fixes

#### Architecture
- **SplitService extracted**: All split/merge orchestration (`SplitSessionWithServerAsync`, `SplitSessionWithTool`, `MergeExistingSession`, `ClosePane`, `ReconnectPaneAsync`, `SwapSplitPanes`, `ToggleSplitOrientation`) moved from `MainViewModel` to dedicated `SplitService` singleton (~500 lines extracted, ~350 lines removed from MainViewModel)
- **Unified protocol dispatch**: `ConnectByProtocolAsync` helper deduplicates the 8-protocol switch statement that was duplicated between split and reconnect flows
- **Callback wiring pattern**: `SplitService` uses the same callback property injection as `EmbeddedSessionManager` for access to `ActiveSessions`, `ActiveSession`, `HasActiveSessions`, and `StatusText`
- **DI registration**: `SplitService` registered as singleton in `App.xaml.cs`, injected into both `MainViewModel` and `ConnectionViewModel`

#### Race condition fixes
- **Per-session CancellationToken**: `RegisterSession`/`CancelSession` lifecycle on `SplitService` creates per-session `CancellationTokenSource`. Async split/reconnect methods check cancellation between config load and connection, and in post-await guards. `CloseSessionInternal` calls `CancelSession` before pane cleanup to abort in-flight operations
- **Deferred state machine cleanup in ReconnectPaneAsync**: Old tunnel reference and state machine entry are now released AFTER the new connection succeeds or definitively fails (via `ReleaseOldConnectionState` helper). Previously, old state was reset before reconnection, causing state loss on reconnect failure
- **Fixed disposal order**: `ClosePane` and `CloseSessionInternal` now detach HostControl from visual tree (set null) BEFORE removing from tree and disposing. Prevents RDP/ActiveX airspace issues during disposal
- **OriginalServerId set at pane creation**: `SplitSessionWithServerAsync` now sets `OriginalServerId` on the new pane immediately (was empty until post-connection finalization). Enables proper disconnect history and tunnel cleanup if pane is closed during async connection
- **MergeExistingSession CanClose check**: Now verifies `IToolView.CanClose()` on all source tree tool panes before merging. A busy tool (e.g., scan in progress) blocks the merge
- **SafeDispose enhanced**: Now logs unexpected exceptions (non-`ObjectDisposedException`) via `FileLogger.Warn` instead of silently swallowing them

#### UX improvements
- **Minimum pane size**: `SplitContainerControl` content presenters now enforce `MinWidth="120" MinHeight="80"` to prevent splitter from collapsing panes to unusable size
- **Double-click splitter reset**: Double-clicking the `GridSplitter` resets split ratio to 50/50 (`SplitContainerModel.DefaultRatio`)
- **NaN/Infinity guard**: `OnSplitterDragCompleted` now guards against `NaN`/`Infinity` ratios from collapsed panes (falls back to `DefaultRatio`)
- **Hover border on panes**: `SessionPaneControl` now shows a subtle 1px border on `IsMouseOver` (in addition to the existing 2px accent border on `IsKeyboardFocusWithin`) for better active pane feedback in split views
- **Splitter cursor**: `Cursor="SizeWE"` set on `GridSplitter` for visual feedback

#### Code quality
- **NotifyTreeDependentProperties**: Shared method replaces duplicated 12-line `OnPropertyChanged` blocks in both `OnRootContentChanged` and `NotifyShimPropertiesChanged` (DRY)
- **_emptyPane per-instance**: Changed from `static readonly` to instance field - prevents cross-session state leakage if fallback pane properties are modified
- **CTS lifecycle**: `CancelSession` no longer immediately disposes the CTS (just cancels). In-flight operations holding token references remain valid for guard checks
- **Diagnostic logging**: Added `FileLogger` calls at all guard points: pane not found, max panes reached, session cancelled, orphaned pane cleanup, double-close detection, tool CanClose blocked, reconnect skip (already in progress)

#### Schema versioning
- **SplitLayoutMemory**: `config/split-layouts.json` now uses versioned format `{ "version": 1, "entries": [...] }`. Load is backward-compatible with legacy bare-array format (auto-migrates on next save)

#### Tests
- **1,479 tests** (1,196 Core + 283 SSH), all passing - zero regressions from refactoring

## [v2026.032403] - 2026-03-24

### Symmetric split/merge between sessions and tools

#### New features
- **Mixed session + tool splits**: sessions and built-in tools can now be freely split and merged in any combination (e.g., SSH terminal left + Network Cartography right)
- **`SplitSessionWithTool`**: new method docks a built-in tool directly into a split pane without requiring a network connection - tool creation is synchronous, no loading overlay needed
- **Command Palette split mode**: tool tabs now appear as merge candidates alongside sessions; selecting a tool from search results in split mode docks it as a pane
- **Context menu merge**: "Merge with..." submenu now lists both sessions and tool tabs

#### Cleanup hardening
- **Per-pane cleanup in `CloseSessionInternal`**: refactored from early-exit tool check to per-pane handling in the recursive leaf loop - mixed splits (session + tool in same tab) now clean up correctly: tool panes respect `CanClose()` and skip state machine/tunnel teardown, while connection panes get full disconnect/tunnel/state-machine cleanup
- **`ClosePane` tool awareness**: closing a tool pane in a split tree now checks `IToolView.CanClose()` (e.g., blocks close during active scan) and skips state machine/tunnel operations
- **Busy tool blocks tab close**: if any tool pane in a split tree has `CanClose() == false`, the entire tab close is blocked (consistent with standalone tool tab behavior)

#### Routing
- `ExecutePaletteSelection`: added `tool-*` branch before generic server split path
- `ConnectFromPaletteAsync`: added `tool-*` branch in split mode routing
- `ConnectSplitFromPaletteAsync`: tools now split into active session pane instead of opening a new tab

## [v2026.032402] - 2026-03-24

### Split/Merge system hardening

#### Bug fixes
- **`ReplacePane` short-circuit**: extracted `ReplacePaneRecursive` with `bool` return - stops traversing after first match instead of processing both children
- **`RemovePane` null subtree**: when recursive removal empties a subtree, promotes the sibling instead of assigning `null` to `First`/`Second` (prevented potential `NullReferenceException`)
- **`ReplaceContainer` short-circuit**: converted from `void` to `bool` return for early exit after match
- **`MergeExistingSession` lookup**: added `OriginalServerId` fallback - context menu and palette merge no longer silently fail if `ServerId` is empty during connection
- **`OnSplitterDragCompleted` orientation guard**: explicit `SplitOrientation.Vertical` check prevents fallthrough to column calculation when horizontal grid is misconfigured

#### Memory leak fixes
- **`SessionPaneControl`**: added `Unloaded` handler - detaches `PropertyChanged`, `Button.Click`, `DataContextChanged`, `Loaded` subscriptions
- **`SplitContainerControl`**: added `Unloaded` handler - detaches `PropertyChanged`, `DragCompleted`, `DataContextChanged`, `Loaded` subscriptions

#### Thread-safety & I/O hardening
- **`SplitLayoutMemory`**: all public methods (`Record`, `FindPartner`, `FindAllPartners`) synchronized via `lock`; constructor `Load()` also under lock
- **Atomic save**: unique temp file per write (`Guid`-suffixed) with `finally` cleanup on failure - prevents corruption on concurrent writes or crash

#### Zero-hardcoding cleanup
- `SessionPaneControl.xaml`: replaced `Background="#B0000000"` → `{DynamicResource OverlayBackground}`, `FontSize="28"` → `{StaticResource FontSizeHeadline}`, `Foreground="#AAAAAA"/"White"` → theme brushes, removed English `FallbackValue`
- `SessionPaneControl.xaml.cs`: `"Disconnected"`/`"Error"` magic strings → `nameof(ConnectionState.Disconnected)`/`.Error`
- `SessionPaneModel.cs`: default `_status` changed from `"Connecting"` to `""` (set by caller via i18n)
- `SplitContainerModel.cs`: named constants `MinRatio` (0.1), `MaxRatio` (0.9), `DefaultRatio` (0.5), `SplitterThickness` (4)
- `SplitContainerControl.xaml.cs`: all magic numbers replaced with model constants; removed redundant `SetRowSpan/SetColumnSpan(1)` calls
- `SplitLayoutMemory.cs`: extracted `FileName` constant

#### Model improvements
- **`SplitRatio` auto-clamping**: `OnSplitRatioChanged` partial method clamps to `[MinRatio, MaxRatio]` - view no longer double-clamps
- **Merge ratio restoration**: `MergeExistingSession` consults `SplitLayoutMemory` for prior ratio when merging a previously-paired server pair
- **`SyncContent` optimization**: `ReferenceEquals` check prevents unnecessary `ContentPresenter.Content` reassignment

#### Menu restructure
- **"Split..." submenu**: replaced two top-level items with nested submenu (Split... → Horizontal | Vertical), matching "Merge with..." pattern
- **Palette split mode**: shows ALL servers from inventory (previously limited to 10 recent)
- New i18n keys: `SplitMenu`, `OrientationHorizontal`, `OrientationVertical` (EN + FR)

#### Accessibility
- `GridSplitter`: added `AutomationProperties.Name="Split pane resizer"`
- Disconnect icon: added `AutomationProperties.Name="Disconnected"`
- Overlay buttons: added `AutomationProperties.Name` for Reconnect/Close

#### Tests
- 5 new unit tests: deep `ReplacePane` (3+ levels), non-existent pane, short-circuit verification, deep `RemovePane` subtree promotion, `SplitRatio` clamping
- Total: **1,469 tests** (1,186 Core + 283 SSH), all passing

## [v2026.032401] - 2026-03-24

### Recursive N-Pane Split System

#### Architecture overhaul
- **Recursive split tree**: replaced flat `Secondary*` properties with binary tree model (`ISplitContent` → `SessionPaneModel` | `SplitContainerModel`)
- Up to **8 panes per tab** in any layout: 2x2, L-shape, 3 side-by-side, deeply nested splits
- All operations addressed by `PaneId` (GUID) - split, merge, swap, close, reconnect, detach
- WPF rendering via implicit `DataTemplate` resolution: `SessionPaneControl` (leaf) + `SplitContainerControl` (recursive container with `GridSplitter`)
- `SplitTreeHelper` static utilities: `EnumerateLeaves`, `FindPane`, `FindParent`, `FindSibling`, `RemovePane`, `ReplacePane`, `CountLeaves`, `FirstLeaf`
- 37 new unit tests for tree operations

#### New split features
- **Swap panes**: right-click → "Swap Panes" exchanges primary and secondary content
- **Toggle orientation**: Ctrl+Shift+O switches split between horizontal and vertical
- **Detach any pane**: extract any individual pane from a split tree into a floating window
- **Drag-to-split**: drag a tab onto the content area of another tab to merge (works on already-split targets for 3+ panes, orientation auto-detected from drop position)
- **Per-pane loading overlay**: spinner shown during connection with server title and status
- **Per-pane disconnect overlay**: Reconnect and Close buttons when a pane disconnects
- **Splitter ratio memory**: each pane's splitter position preserved across tab switches
- **Split layout persistence**: `SplitLayoutMemory` records server pairs in `config/split-layouts.json`, boosts previously paired servers in Command Palette

#### Context menu improvements
- "Merge with..." uses nested submenu per session (Session Name → Horizontal | Vertical)
- Split actions (Swap, Toggle Orientation, Close Secondary, Detach Secondary) shown when split is active
- "Detach Secondary" disabled while pane is still connecting

#### Safety and cleanup
- Post-await guard: `!Connection.ActiveSessions.Contains(session)` prevents orphaned connections when tab is closed during async split
- `CleanupOrphanedSecondary()` exposed for code-behind to clean up state machine/tunnel entries
- Close confirmation checks all panes in the tree (not just primary)
- State machine reset and tunnel reference release in `ClosePane` for each individual pane
- MergeExistingSession preserves state machine entries (connections are alive, just reparented)
- Anti-double-reconnect guard via `HostControl is null` check
- Layout coalescing: `_layoutDirty` flag prevents redundant grid rebuilds

#### Backward compatibility
- `SessionTabViewModel` exposes shim properties (`ServerId`, `Title`, `Status`, `HostControl`, `IsSplit`, `SplitOrientation`, `SplitRatio`, `Secondary*`) delegating to tree leaves
- `NotifyShimPropertiesChanged()` for in-place tree mutations (swap)
- Legacy `CloseSecondaryPane` and `ReconnectSecondaryAsync` relay commands preserved

#### Files added
- `Heimdall.Core/Models/ISplitContent.cs`, `SessionPaneModel.cs`, `SplitContainerModel.cs`, `SplitTreeHelper.cs`
- `Heimdall.App/Views/SessionPaneControl.xaml/.cs`, `SplitContainerControl.xaml/.cs`
- `Heimdall.Core/Configuration/SplitLayoutMemory.cs`
- `Heimdall.Core.Tests/SplitTreeHelperTests.cs`

#### Files removed
- `Heimdall.App/Views/SplitPaneHost.xaml/.cs` (replaced by `SessionPaneControl` + `SplitContainerControl`)

## [v2026.032312] - 2026-03-23

### Network Cartography - Deep Fingerprinting Engine

#### OS fingerprinting overhaul
- **Port-based OS inference**: RDP/WinRM → Windows, SSH-only → Linux, Kerberos+LDAP → Windows Server
- **SNMP sysDescr OS detection**: 19 patterns (VMware ESXi, Cisco IOS, Ubuntu, Debian, Red Hat, Windows, FreeBSD, etc.)
- **NTLM OS build mapping**: Extracts exact Windows version from SMB2 NTLM challenge (e.g., "Windows Server 2022 Build 20348")
- **MergeAll()**: Combines 5 sources (TTL, banner, ports, SNMP, NTLM) with multi-source confidence boosting

#### New probe modules
- **NtlmProbe**: SMB2 Negotiate + NTLMSSP Type 1/2 exchange - extracts hostname, domain, DNS forest, OS build, SMB dialect, signing policy, server GUID, uptime without credentials
- **SshFingerprinter**: HASSH fingerprint (MD5 of KEX_INIT algorithm lists) - identifies SSH implementation precisely
- **FaviconHasher**: Shodan-compatible MurmurHash3 favicon fingerprinting with 30+ known device hashes (FortiGate, VMware ESXi, Synology, Grafana, Jenkins, Freebox, TP-Link, Hikvision...)
- **HttpFingerprinter**: Cookie detection (12 frameworks), error page regex (7 patterns), product URL probing (13 vendor-specific paths: Hikvision, Synology, QNAP, MikroTik, FortiGate, ESXi...)
- **IanaPenDatabase**: SNMP sysObjectID → vendor decode via 50+ IANA Private Enterprise Numbers

#### Role classification improvements
- 4 new role definitions: LDAP Directory, Syslog Server (TLS/6514), HTTP Proxy (3128), Windows Server
- 6 conflict resolution rules: LDAP suppresses SSH, Windows Server suppresses generic RDP, AD suppresses partial roles
- Removed 3 dead UDP-only role definitions (Syslog/514, DHCP/67, UPnP/1900) unreachable via TCP scan
- Manufacturer-based role inference: Arlo → IP Camera, Verisure → Alarm System, Hikvision/Dahua → IP Camera
- Randomized MAC detection → "Smartphone/Tablet" role for devices with privacy MAC
- Certificate enrichment: issuer O=/OU= parsing, self-signed + 10yr validity → appliance default cert detection
- Chromecast confidence raised (70 base) to outrank generic "Web Server (HTTPS-Alt)"

#### SNMP enhancements
- 3 additional OIDs: sysObjectID (vendor/model), sysUpTime (uptime), sysServices (OSI layer bitmask)
- ASN.1 OID and TimeTicks decoders for response parsing
- NetBIOS parser bounds hardening: qdCount cap, strict offset validation

#### UPnP / SSDP deep discovery
- Fetch rootDesc.xml from SSDP LOCATION URL
- Parse friendlyName, manufacturer, modelName, modelNumber, serialNumber, presentationURL
- SsdpInfo extended with 3 new optional fields

#### OUI database expansion
- Added: Hikvision (BCBAC2, 4CF5DC, 54C4A5, C4A36E), Free/Freebox (DC00B0), Arlo Technologies (B8060D, 9C7B6B), Securitas Direct/Verisure (0023C1), Samsung (58B568)
- Locally administered MAC detection → "Private (Randomized MAC)" for smartphone/tablet identification

#### Knowledge base & scan engine
- KB persistence fixed: removed SecureFileWriter double-write that could corrupt the file
- AreUdpProbesFresh: null observations use LastSeen as proxy instead of being treated as "fresh"
- ARP table refresh post-scan (ping+TCP populates ARP cache during scan)
- Manufacturer re-resolution post-scan when MAC exists but OUI was previously unresolved
- KB backfill: null OS/hostname fields populated from prior scan observations
- IP probe order randomization (Fisher-Yates shuffle) to reduce IDS triggering

#### UX improvements
- Progress bar shows IsIndeterminate animation immediately on scan start
- ProgressPanel stays visible after scan when status message is displayed (0-hosts warning no longer vanishes)
- "No hosts responded" message with Skip Ping / gateway suggestion
- Gateway tunnel scan: batched port probes (single SSH command per host instead of per-port, ~24x faster)
- Cross-thread fix: UI checkbox state captured before ConfigureAwait(false)

#### VlanDetector
- Dynamic subnet grouping from scan profile CIDR instead of hardcoded /24
- Proper uint mask computation for edge cases (prefix ≥ 32)

#### CSV export
- 6 new columns: SNMP_ObjectID, NTLM_DNS, NTLM_Domain, NTLM_Build, SSH_HASSH, Favicon_Hash (27 total)
- SSDP column enriched with FriendlyName/Manufacturer/Model/Server

#### Tooltip enrichment
- SMB: dialect version, signing policy, server GUID, calculated uptime
- NTLM: DNS computer/domain/forest, OS build
- SSH: HASSH fingerprint
- Favicon: hash value + known device name lookup
- HTTP: detected framework + product identification
- UPnP: friendlyName, manufacturer, model, model number, serial number

## [v2026.032309] - 2026-03-23

### Split & Merge Sessions + Airspace Fix + RDP Improvements

#### Session merge (new feature)
- Right-click tab → **"Merge with..."** submenu lists all active sessions with horizontal/vertical orientation
- Merges the selected session into the current tab's split pane without reconnecting - the live connection is reparented instantly
- Unsplit restores the merged session as an independent tab
- Split palette also shows active sessions at the top for merge via keyboard (Enter)

#### Airspace fix (Command Palette over RDP/VNC)
- Command Palette converted from WPF Grid overlay to `Popup` (own HWND) - renders above WindowsFormsHost/ActiveX surfaces
- Win32 focus forced via `SetForegroundWindow`/`SetActiveWindow`/`SetFocus` P/Invoke on Popup open
- Keyboard navigation via `PreviewKeyDown` on Border parent (intercepted before TextBox consumes arrows)
- Click item resolved from `ListBoxItem.DataContext` via `PreviewMouseLeftButtonDown`

## [v2026.032304] - 2026-03-23

### Split Session Fix + RDP Improvements

#### Airspace fix (Command Palette over RDP/VNC)
- **Fix**: Command Palette (Ctrl+K) was invisible over RDP sessions due to WPF airspace issue - `WindowsFormsHost` HWND always rendered above WPF overlay content
- Replaced the `Grid` overlay with a WPF `Popup` that creates its own HWND, rendering above all Win32 surfaces
- Drop shadow and proper `PlacementTarget` for consistent positioning
- Deferred focus via `Dispatcher.BeginInvoke` (Popup content enters visual tree asynchronously)
- Dismiss on outside click via `PreviewMouseDown` on the main Window

#### Split session
- **Fix**: split session was silently failing because default RDP/SSH mode was "External" - embedded mode is now the default
- Force embedded mode for split pane connections (external mstsc.exe cannot be docked)
- Add missing VNC, FTP, Citrix protocol cases in split session switch

#### RDP ActiveX enhancements
- Auto-reconnect events (`LoginComplete`, `AutoReconnecting`, `AutoReconnected`) with bounded retry count and cancel support
- Disconnect reason decoder with localized messages (24 reason codes)
- UPN credential format support (`user@domain.com`)
- USB device redirection, bandwidth auto-detect, network connection type
- Performance flags and DisableUdp options in `.rdp` file generation
- Fix `AudioCaptureRedirectionMode` COM property type (int, not bool)
- Fix COM dispose - let AxHost handle RCW cleanup (prevents "COM object separated" errors)

#### Settings
- Default connection mode changed from "External" to "Embedded" for both RDP and SSH
- "Apply to all servers" button for bulk SSH/RDP mode switching

## [v2026.032303] - 2026-03-23

### Network Cartography - Knowledge Base + Security Hardening

#### Knowledge Base (persistent host data across scans)
- New `KnowledgeBaseManager` with per-field `Observation<T>` timestamps and source tracking
- Merge-on-scan: every scan enriches the persistent KB (`config/network-kb.json`)
- TTL-based cache acceleration: ping (4h), ports (24h), banners (7d), UDP probes (7d), certs (30d)
- `CacheHitProgress` event for real-time UI feedback during cache-accelerated scans
- KB stats in footer (host count + time-ago), Clear KB button with confirmation dialog
- Checkbox to enable/disable cache usage per scan; KB always enriched regardless
- `PurgeStaleHosts()` for automatic cleanup of old entries
- `ToScanResult()` round-trip conversion for cached data
- 28 unit tests covering merge, confidence, serialization round-trip, purge, TTL

#### Security hardening (audit-driven)
- Shell injection prevention: `IPAddress.TryParse()` + port range validation before SSH `/dev/tcp` and `host` commands (CWE-78)
- Process timeout: `WaitForExit(5000)` + `Kill()` on ARP table process (Windows + macOS)
- TLS callback documented as intentional (scanner inspecting certs, not trusting connections)
- Atomic writes: temp-file-then-rename for scan snapshots and KB persistence
- ACL enforcement: `SecureFileWriter.WriteAndProtect()` on scan history and KB files (Windows)
- Path traversal prevention: `Path.GetFileName()` + `..` rejection + `scan_` prefix whitelist in `LoadSnapshot()`
- Scan snapshot retention policy: max 20 files, oldest auto-deleted

#### Performance optimizations
- Compiled regex cache: `ServerHeaderRegex`, `TitleTagRegex`, 7 HTTP header regexes (static readonly + `RegexOptions.Compiled`)
- `RoleClassifier.CnRegex`: compiled static regex for X.500 CN extraction
- Concurrent collections: `ConcurrentBag<HostScanResult>`, `ConcurrentDictionary` for ping results (eliminates lock contention)
- Ping sweep respects `MaxConcurrency` (`Math.Min(64, profile.MaxConcurrency)`)
- `GetProbeStrategy()` called once per port (was called twice)
- Layout flush reduced from 3 to 2 in `EmbeddedRdpView.BeginConnect()`

#### RDP connection performance
- COM pre-warm: background STA thread creates/disposes throwaway `RdpActiveXHost` at app startup (~400ms saved on first connection)
- DNS pre-resolution: `Dns.GetHostEntryAsync()` fire-and-forget on server selection in tree view
- TCP keep-alive: `KeepAliveIntervalMs = 60_000` named constant via `AdvancedSettings9.KeepAliveInterval`
- Performance flags: per-server bitmask (wallpaper, themes, animations, drag, cursor shadow, composition) via `AdvancedSettings9.PerformanceFlags`
- Disable UDP: per-server TCP-only option via `TransportSettings3` (avoids UDP probe timeout behind firewalls)
- ServerDialog UI: new "Experience" expander with 7 checkboxes + bitmask recomposition on save

#### UI and i18n
- Scan error feedback: `ToolNetMapErrorScanFailed` key with error message in status bar
- 21 new i18n keys (KB UI, cache hit, RDP experience, scan errors) in EN + FR
- 7 `AutomationProperties.SetName()` on RDP experience checkboxes (accessibility)
- 13 `AutomationProperties.SetName()` on Network Cartography controls

#### Tests
- 93 new tests: KnowledgeBaseManager (28), VlanDetector (16), ScanHistoryManager (16), DrawIoExporter (10), RdpRedirectionOptions (20), CartographyEngine round-trip (3)
- Total: 1,417 xUnit tests (was 1,324)

---

## [v2026.032302] - 2026-03-23

### Local Shell Elevation - ElevationMode + AdminByRequest Compatibility

#### Elevation Mode (replaces checkbox)
- New `ElevationMode` enum: `None`, `Auto`, `Gsudo`, `Runas`
- `Auto` mode: tries gsudo with `--direct` flag first (bypasses ServiceHelper), falls back to external elevated window on failure
- `Gsudo` mode: gsudo only (embedded terminal, fails if gsudo is blocked)
- `Runas` mode: ShellExecute `runas` verb in external window (compatible with AdminByRequest, CyberArk, BeyondTrust)
- Server Dialog: checkbox replaced with "Elevation" dropdown ComboBox
- Backward compatible: existing `LocalShellElevated=true` maps to `Auto` via `EffectiveElevationMode`

#### gsudo + Endpoint Privilege Manager Fix
- Added `--direct` flag to all gsudo invocations (bypasses `ServiceHelper.StartService` crash caused by AdminByRequest invalidating process handles)
- Graceful fallback chain in `Auto` mode: gsudo `--direct` → external elevated window → clear error message
- UAC cancellation (Win32 error 1223) handled with user-friendly message
- External elevated sessions show info panel in tab ("Elevated shell launched in external window")

## [v2026.032301] - 2026-03-23

### Tools UX Harmonization & Network Cartography Remote Subnet Detection

#### Design System
- Add `PaddingButtonHelp`, `PaddingButtonCopy`, `PaddingButtonPrimary`, `PaddingButtonPreset`, `PaddingInput` tokens in CommonControls.xaml
- 181 hardcoded padding values replaced with design tokens across all 33 tool views
- All tools now use consistent tokenized spacing (global change via a single file)

#### Tool Views (33 tools) - Structural Harmonization
- Unified header Border: `Padding="12,8"`, no extra margin, across all 33 tools
- Unified title TextBlock `x:Name="HeaderTitle"` (was split between `HeaderTitle` and `TitleText`)
- Added `VerticalAlignment="Center"` on all title TextBlocks
- Apache 2.0 licence headers added to 17 XAML files that were missing them
- Copy button padding standardized to `PaddingButtonCopy` token

#### Watermark Localization (i18n)
- 24 watermark placeholder strings extracted from XAML `Tag` attributes into i18n locale files
- 17 code-behind files updated to set `Tag` via `L()` helper in `ApplyLocalization()`
- Full EN/FR translations for all watermark placeholders

#### Empty State Panels
- Added `ToolEmptyStateStyle` panels with Segoe MDL2 icons to 8 tool views: Whois, Cert Inspector, Subnet Calculator, SSH Config Generator, Service Status, Cron Job Manager, Log Viewer, Regex Tester
- Panels shown before first action, hidden when results appear

#### Accessibility (a11y)
- `AutomationProperties.LiveSetting="Polite"` added to 15 tool result areas (was 5)
- Screen readers now notified of dynamic result updates across all major tools

#### Tools Panel (Sidebar)
- Category-based fallback icons (Segoe MDL2 glyphs) when tool vector/bitmap icon is missing
- Scroll-more indicator (chevron) at bottom of panel when content overflows

#### Tab Busy Indicator
- New `IsBusy` property on `SessionTabViewModel` with pulsing accent dot in tab header
- `SetBusyAction` callback in `ToolContext` for tools to signal long-running operations
- Wired on Ping, Port Scanner, Network Cartography (pulse visible during active scans)

#### Network Cartography - Remote Subnet Auto-Detection
- Selecting an SSH gateway in "Route via" now auto-detects remote subnets
- SSH connection to gateway, runs `ip -4 addr show` (Linux), `ifconfig` (Unix/macOS), `ipconfig` (Windows)
- Parses non-loopback IPv4 CIDRs, normalizes to network addresses, pre-fills TxtSubnet
- Multiple detected subnets accessible via tooltip on the subnet field
- Localized status messages (EN/FR) during detection

## [v2026.032210] - 2026-03-22

### Comprehensive UX Audit - WCAG AA, Design Tokens, Accessibility

#### Design System (40 tokens, WCAG AA compliant)
- Add `ContentAreaMargin`, `SessionHeaderPadding`, `ToolHeaderPadding`, `ToolFooterPadding` spacing tokens
- Add `FontFamilyMonospace` token for path boxes and code editors
- Add `FocusIndicatorBrush` (cyan on dark, blue on light) for keyboard focus on all button styles
- PrimaryButton foreground changed to `TextOnAccentBrush` (white on accent surfaces)
- 19 themed control styles with complete hover/pressed/focused/disabled states
- DataGrid column header, cell, and row styles now applied globally (fixes unthemed DataGrid in tools)

#### WCAG AA Contrast Fixes
- Dark theme: AccentColor adjusted for 4.53:1 contrast with white text (was 2.41:1)
- Dark theme: TextSecondary and TextDisabled colors lightened for better readability on card surfaces
- Light theme: AccentColor darkened for stronger contrast
- Light theme: TextDisabled darkened to 4.51:1 (was 2.88:1)
- Light theme: ProtocolSsh and ProtocolSftp brushes darkened to meet AA on white backgrounds

#### Tool Views (33 tools)
- Help button ("?") added to all 21 tools that were missing it (33/33 complete)
- Help keys follow UPPERCASE convention (e.g., `ToolHelpBASE64`)
- Hardcoded `Margin="16,0,16,16"` replaced with `ContentAreaMargin` token in 6 tools
- CrontabBuilder `Foreground="Red"` replaced with `ErrorTextBrush`
- DiagramEditor header padding unified to `12,8` (was `8,6`)

#### Views and Dialogs
- Unique protocol glyphs in TreeView: Local (`E770`), Telnet (`E968`), FTP (`E896`)
- `Background="Black"` replaced with theme-aware `BackgroundBrush` in RDP and Citrix views
- Session header strips use `SessionHeaderPadding` token (RDP, SSH, VNC, Citrix, SFTP)
- `FontFamilyMonospace` token applied to SFTP, LocalFileBrowser, and Editor path boxes
- Focus vs Selected states distinguished in ListView items (`FocusIndicatorBrush`)
- Status bar height increased from 28px to 36px
- Dialog buttons: `Width` changed to `MinWidth` across all dialogs (Gateway, Project, Pin, Server, Message)
- PinDialog buttons right-aligned (was centered)
- Hardcoded placeholder text removed (code-behind i18n binding)

#### App Icon
- Rebuilt from clean ARGB source (`icon-flat.png`) with proper transparency
- No more white haze/shadow on dark taskbar backgrounds

#### Documentation
- ARCHITECTURE.md: rewritten design system section with 40 tokens, WCAG AA, help system
- README.md: updated test count, tool count, design system description, i18n key count

## [v2026.032204] - 2026-03-22

### Network Cartography - Enhanced Device Detection
- OS fingerprinting via ICMP TTL analysis (Windows/Linux/Network Equipment) and banner pattern matching (33 patterns)
- NetBIOS NBSTAT probe (UDP 137): computer name, domain/workgroup, MAC address extraction
- SNMPv2c GET probe (UDP 161): sysDescr, sysName, sysLocation with raw ASN.1/BER encoding
- mDNS/Bonjour service discovery (multicast UDP 5353): 26 service types (AirPlay, HomeKit, Chromecast, printers, etc.)
- HTTP header deep analysis: Server, X-Powered-By, WWW-Authenticate, X-Frame-Options, HSTS extraction
- HTTPS header extraction: TLS handshake + HTTP GET over SSL for HTTPS-only endpoints (443/8443/9443)
- Expanded OUI database from 101 to 300+ manufacturer prefixes (IoT, enterprise, ISP routers, industrial/SCADA, mobile, media)
- Enhanced role classification (`ClassifyEnriched`): multi-source evidence from ports + banners + OS + NetBIOS + SNMP + mDNS + HTTP headers
- 20 new banner fingerprints (Shelly, Tasmota, Jenkins, GitLab, Portainer, etc.) and 4 new role definitions (UPS, CI/CD, GitLab, Container Registry)
- Ping latency capture (was hardcoded to 0)
- New DataGrid columns: OS, Details (compact NB/SNMP/mDNS summary)
- Row tooltip with full enrichment data on hover (localized labels)
- CSV export expanded to 20 columns with localized headers
- Draw.io export enriched with OS, NetBIOS name, SNMP sysName in node labels
- History diff detects OS, NetBIOS, and manufacturer changes (typed `HostChange` model)
- Enrichment progress display in status bar during NetBIOS/SNMP phase
- Cross-platform ARP table: Windows (`arp -a`), Linux (`/proc/net/arp`), macOS (`arp -a` with regex)
- Debug logging on UDP probe failures (NetBIOS, SNMP, mDNS)
- 92 new xUnit tests covering OsFingerprinter, UdpProbeEngine (including realistic NBSTAT payloads), RoleClassifierEnriched, OuiDatabase, CartographyEngine (TLS port classification, CIDR parsing, typed diff model)

## [v2026.032203] - 2026-03-22

### UX Audit (6 passes)
- Gateway diagram: Viewbox auto-scaling prevents truncation
- ServerDialog: tabs stay visible but disabled (not hidden), with tooltip explanation
- 33 tool icons: 4 category colors + per-tool glyphs replace uniform wrench
- Ctrl+K palette: protocol icons, status dots, endpoint hints
- VNC session parity: Split, Reconnect, overlay - fully wired in EmbeddedSessionManager
- Settings bar: WrapPanel, Save button separated from secondary actions
- SFTP: bookmark overflow menu, optimized column widths
- Broadcast button: icon + localized label replaces cryptic "B"
- Session loading overlay: semi-transparent with progress bar + status
- Empty states: DNS, PortScanner, NetworkCartography show guidance before first query
- Error text wrapping on all 10 tool error TextBlocks
- Merged duplicate search fields into single sidebar filter
- Project dialog: multi-line description, inline color name label
- MessageDialog DWM dark mode, removed 6 empty ToolTip flashes
- FloatingSessionWindow: connection status displayed

### Design System
- Typography tokens: FontSizeCaption/Body/Subtitle/Title/Headline
- Spacing tokens: SpacingXs/Sm/Md/Lg/Xl
- 506 hardcoded FontSize values migrated across 45 files
- Micro-animations: FadeInPanelStyle (150ms) on 4 overlays
- DataGrid: global Ctrl+C copy via ClipboardCopyMode
- TextBox IsReadOnly: triple visual signal (background + border + opacity)

### Accessibility
- 385+ AutomationProperties.SetName via code-behind
- Keyboard focus indicators on TreeView/ListBox items
- Disabled tab tooltips, BtnGoPath/PaletteInput labels
- Toolbar tooltips with keyboard shortcuts

### Developer
- IToolView.CanClose() default interface method
- ToolContextMenuHelper: CopyAll + ExportCSV for DataGrid tools
- Build.ps1: regex fix for suffixed folders, GitHub release collision check
- CI: nuget.org source for offline-first NuGet.Config

## [v2026.032012] - 2026-03-20

### Features
- 21 built-in sysops tools as session tabs (Ping, DNS, Cert Inspector, Port Scanner, Subnet Calculator, IP Converter, Password Generator, SSH Key Generator, Hash, HMAC, Base64, URL Encoder, JWT Parser, Chmod Calculator, Crontab Builder, JSON Formatter, Regex Tester, Text Diff, DateTime Converter, UUID Generator, HTTP Status Codes)
- Tools accessible via Ctrl+K palette, "+" menu, right-click context menu, and TreeView double-click
- Enhanced Password Generator: 3 modes (Random/Syllable/Passphrase), 7 case options, 6 presets, CLI-safe mode, custom specials, exclude ambiguous, NATO phonetic, AZERTY/QWERTY layout, 5-level strength with mode-aware issues
- Wordlists expanded to 525 EN / 513 FR words with validation

### Security
- Unbiased random generation (modulo bias eliminated)
- CLI-safe fallback bypass fixed
- XXE protection on all XML importers
- Citrix command injection validation
- Password file TOCTOU eliminated

### UX
- Tool tabs integrate with TreeView (icons, double-click, edit, context menu)
- Detail panel shows "Open" for tools, hides connection info
- Copy feedback "✓" on all tool copy buttons
- Input validation with error messages on network tools
- Large payload protection (JSON/Base64 5MB, Regex 500 cap)
- AutomationProperties localized on all controls

### Architecture
- ToolContext record, CreateToolControl factory, TOOL:* ConnectionType prefix
- Tool type list shared constant, no duplication
- Preset suspension flag prevents multi-regeneration

## [v2026.032002] - 2026-03-20

### Security
- Remove password file TOCTOU fallback (fail hard if SecureFileWriter fails)
- Add Unix file mode 0600 on Plink password files
- Add XXE protection (DtdProcessing.Prohibit) on all XML importers
- Validate CitrixLaunchCommandLine against shell metacharacters
- Wrap async void event handlers with try-catch

### Performance
- Reduce Task.Wait() timeouts from 2-3s to 500ms (4-5x faster session close)
- Parallelize health monitor SSH commands via Task.WhenAll (3x faster)
- Increase health poll interval from 5s to 15s (66% less SSH traffic)
- Cache FolderViewModel.ServerCount with auto-invalidation

### Architecture
- Split ApplyLocalization() into 7 sub-methods
- Extract ImportConfigAsync() into 6 format-specific helpers
- Eliminate CloseAllSessions() code duplication
- Extract CredentialTarget record for credential resolution
- Replace all Debug.WriteLine with FileLogger (77 occurrences)
- Consolidate duplicate DefaultPorts constants
- Extract WebView2 message protocol constants
- Convert async void OpenFile() to async Task

### Tests
- Add 508 tests across 20 new test files (505 to 1013 total)
- Cover: CredentialProtector, DpapiProvider, SecureFileWriter, AclEnforcer
- Cover: RdcManImporter, MRemoteNgImporter, RdpFileImporter, SchemaValidator
- Cover: TunnelManager, RdpFileGenerator, AspectRatioManager
- Cover: LocalizationManager, FileLogger, ConnectionHistory, CommandCredentialProvider

## [v2026.032001] - 2026-03-20

### UX
- 117 fixes across 5 audit passes
- Add 47 i18n keys (2086 EN/FR in perfect parity)
- Add AutomationProperties.Name on all interactive controls (20+)
- Add keyboard focus indicators on PrimaryButtonStyle and SecondaryButtonStyle
- Add TextTrimming on all dynamic TextBlocks
- Add HorizontalScrollBarVisibility="Disabled" on form dialogs
- Localize MessageDialog, SSH status strings, filter placeholders
- Replace all Debug.WriteLine with FileLogger in App layer (31 occurrences)
- Add IsBusy on ImportConfigAsync
- Add CanExecute guards on SettingsViewModel commands
- WebView2 DefaultBackgroundColor now theme-aware

## [v2026.031917] - 2026-03-19

### Initial Release
- 8 protocol support: RDP, SSH, SFTP, VNC, Telnet, FTP, Citrix, Local Shell
- Embedded sessions via ActiveX (RDP), WebView2+xterm.js (SSH/Telnet), noVNC (VNC)
- DPAPI+HMAC credential encryption with external vault integration
- Pageant SSH agent via native Win32 IPC
- Multi-gateway SSH tunnel chaining with ref-counting
- SFTP browser with sudo elevation fallback
- Quick Connect (Ctrl+K), Network Scanner, Macro Recorder
- Dark/Light themes, bilingual EN/FR interface
- Import from MobaXterm, mRemoteNG, RDCMan, .rdp files
- Tab detach to floating windows, split pane sessions
- 505 xUnit tests
