# FtpHiddenDelete live check

Proves, against a real FTP server without MLSD, that deleting a folder holding hidden
entries (dot files and dot folders) works through the real `FtpBrowser`.

This project is not part of `Heimdall.slnx` and is not run by CI. Run it by hand.

## Run

1. Start an FTP server that has no MLSD, with a user that can write to its root.
2. Set the password in the environment (never on the command line):

   ```powershell
   $env:HEIMDALL_LIVE_FTP_PASSWORD = "<password>"
   ```

3. From this folder:

   ```powershell
   dotnet run -- <host> <port> <user>
   ```

The check refuses to run (and says so) if the server answers MLSD. It creates a unique
`/hd-live-<guid>/` folder, deletes it with the real browser, and removes what is left at the end.
Output is one `PASS` or `FAIL` line per step and a final `RESULT` line; the exit code is 0 on success.

## Coverage

Tested live on proftpd with MLSD disabled. IIS is not covered yet, and neither is vsftpd.
