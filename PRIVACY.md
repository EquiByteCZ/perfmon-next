# PerfMon Next Privacy Policy

PerfMon Next is a Windows desktop application published by EquiByte s.r.o. This policy applies to version 0.3.9 and later. The section about templates was added for version 0.4.0.

## Summary

PerfMon Next runs locally on your PC. It does not include telemetry, analytics, or crash reporting, and it does not send monitoring data, workspaces, or credentials to EquiByte s.r.o. or to any other service. It connects over the network only to the computers and clusters that you choose to monitor, and to GitHub to download monitoring templates when you open the template list. Data is stored on your PC only, in the locations described below.

## Local data and storage

PerfMon Next reads Windows performance counters to display charts and tables. Depending on the counters you select, this data can include machine names, IP addresses, process names, virtual machine names, and other instance names.

Collected and imported performance values are held in memory, up to the history limit set for the workspace. They are written to disk only when you export them or import a binary log, as described below.

When you open or save a workspace, PerfMon Next stores the path of that workspace in `%AppData%\PerfMonNext\settings.json`. Nothing else is stored in that file.

## Remote servers and clusters

The application reads counters from your local computer and from the servers you add. It uses the currently signed-in Windows account unless you provide different credentials for a remote server or cluster. It can test connections to those machines. For failover clusters, it discovers nodes through Windows Management Instrumentation (WMI), with a fallback to the local PowerShell `Get-ClusterNode` command, which runs as the signed-in user. Remote performance counters are read using Windows performance monitoring and related Windows services, such as SMB and Remote Registry. When you use different credentials for a remote server, the application opens a connection to that server's `IPC$` share with those credentials.

These connections go only to the machines you add or query. The only other network connection is the template download described below.

Use the application only with computers and clusters that you are authorized to monitor.

## Templates

When you open **Templates**, PerfMon Next downloads the template list and template files from GitHub (`raw.githubusercontent.com`, repository `EquiByteCZ/perfmon-next`, `main` branch). These are plain HTTP GET requests for public JSON files. The application sends no monitoring data, machine names, workspace contents, credentials, or identifiers of its own; like any web request, the request shows your IP address and a generic user agent (`PerfMonNext`) to GitHub, and GitHub handles it under its own privacy statement. Nothing is downloaded until you open the template list.

Downloaded templates are saved in `%LocalAppData%\PerfMonNext\templates` so they can be used when GitHub cannot be reached. They contain only counter names and chart definitions. Template files are treated as data only and are checked before use.

## Credentials

When you add a server or cluster with **Different credentials**, the user name and password are kept in memory for the current session.

A password is written to disk only if you tick **Remember on this PC** when adding that server or the nodes of that cluster. Remembered passwords are encrypted with the Windows Data Protection API (DPAPI), scoped to your Windows user account on this PC, and saved in `%AppData%\PerfMonNext\credentials.json`. That file also contains the machine identifiers and the corresponding user names, which are stored unencrypted. Passwords for machines where **Remember on this PC** was not ticked stay in memory only and are never written to disk.

Only remembered credentials are ever written. This applies to every save: adding a server, adding cluster nodes, and removing a machine. Removing a machine deletes that machine's credentials from memory and rewrites `credentials.json` with the remaining remembered credentials only. Workspace files never contain passwords.

The application has no option to edit a machine's credentials or to change **Remember on this PC** after the machine has been added. To stop remembering a machine's password, remove the machine and add it again without **Remember on this PC**, or delete the credentials file as described below.

### Files written by version 0.3.8 and earlier

In versions up to 0.3.8, removing any machine, or adding a machine with **Remember on this PC** ticked, saved every alternate password then held in memory to `credentials.json`, including passwords of machines for which **Remember on this PC** was not ticked. Those passwords were encrypted with DPAPI, but they were stored without your choice.

Version 0.3.9 does not write such passwords again. However, the files written by earlier versions do not record whether **Remember on this PC** was ticked for each entry, so version 0.3.9 cannot tell an unintentionally stored password from one you chose to remember. It keeps the entries already in an older file and rewrites the file in the new format. If you used different credentials without **Remember on this PC** in an earlier version, close PerfMon Next and delete `%AppData%\PerfMonNext\credentials.json` to be sure that no such password remains. You will then need to enter remembered passwords again.

To delete all stored credentials, close PerfMon Next and delete `%AppData%\PerfMonNext\credentials.json`.

## Workspace files, exports, and imports

Workspace files are saved in the location you choose. They contain machines and cluster labels, alternate user names if used, counter selections, and display settings. PerfMon Next does not write passwords to workspace files and ignores any password found when loading one.

CSV exports contain timestamps, machine names, counter categories, counter names, instance names, and measured values.

You can import workspace files, CSV files, and Performance Monitor binary logs (.blg). Importing a .blg file runs the Windows tool `relog.exe`, which creates a CSV copy with the same name in the same folder. This conversion can overwrite an existing CSV file with that name, and the resulting CSV file remains on disk.

Workspace and CSV files are not encrypted. If you save them to a shared, synchronized, or cloud folder, or send them to someone else, review their contents first. PerfMon Next cannot delete copies that you or others have shared.

## Retention and deletion

Saved files remain until you delete or overwrite them; the application does not delete them automatically. To remove all local application data:

1. Close PerfMon Next.
2. Delete the `%AppData%\PerfMonNext` folder and the `%LocalAppData%\PerfMonNext` folder (downloaded templates).
3. Delete any workspace files, CSV exports, imported originals, and CSV files created from .blg logs that you no longer need.
4. If you are removing the application, uninstall it with winget or delete its portable application files.

Copies in backups or synchronized folders must be removed separately. Locations such as a roaming Windows user profile may also be managed or synchronized by your organization.

## Telemetry and updates

PerfMon Next does not include usage telemetry or automatic crash reporting. The application does not automatically check for or install updates. New versions are downloaded manually or through Windows Package Manager. Links in the About window open in your browser only when you select them.

## Third parties

PerfMon Next does not send monitoring data, workspaces, or credentials to EquiByte s.r.o. or to any analytics service. Third-party services are involved only in distribution and support:

- GitHub hosts the source code, releases, this policy, and issue reports. If you open a public issue, your report and any attached files are public.
- Microsoft provides Windows, Windows Package Manager for optional installation, and the service used to sign releases. Winget updates and upgrade checks are controlled by you or your organization.
- If you contact us by email, we use your email address and message to respond. Microsoft hosts our email.
- If you store files in a cloud or shared folder, that folder's provider handles those files according to its own terms.

Please remove confidential machine names, user names, and monitoring data before posting files publicly.

## Contact and changes

For privacy questions or requests about information you have sent us, contact EquiByte s.r.o. at Jaromir@equibyte.cz. We will publish any changes to this policy in this file.
