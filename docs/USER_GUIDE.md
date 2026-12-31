# User guide

## Install

1. Run `eDiscoveryArchiveExplorer-Setup-2.1.1.exe`. It installs for the current user and needs no administrator rights or internet access.
2. Restoring backups needs Microsoft SQL Server LocalDB. If Home shows "Database engine needed", get `SqlLocalDB.msi` from Microsoft's SQL Server 2025 Express download (Cumulative Update 3 or later), copy it to the PC, and choose Settings > Install LocalDB from file. This step asks for administrator permission. If the MSI sits beside the setup program, it is picked up automatically.
3. Choose Settings > Run full self-test. It makes a four-part SQL Server backup of invented data, restores it, and checks the results.

The setup program is not code-signed, so Windows SmartScreen may warn about an unknown publisher.

## Open an archive

On Home, choose the ARM archive folder or any of its `.bak` files, or drop them on the window. Parts are grouped, and missing parts are named. **Read backup header** checks the backup without restoring it. **Restore and import** does the rest and can be cancelled.

An archive may hold two databases. The workspace (EDDS) backup has the documents, coding and productions. The Processing (Invariant) backup records what was processed; see the next section.

Imported archives reopen from the list at the top right.

## Choose where databases are restored

On Home, set **Restore location** before importing. It can be on a different drive from the archive. The card for each backup shows the free space there, and warns if it is too small. Each database gets its own folder, which is removed when you delete the archive from Import History. Use an NTFS drive that stays connected.

## Very large databases

LocalDB stops at 10 GB (2022) or 50 GB (2025) of data. Beyond that, install a full SQL Server on the same computer and choose it under **Settings > Database engine > Restore with**. Check Microsoft's licence terms: Developer edition is for development and testing, and Evaluation edition runs for 180 days.

SHA-256 hashing starts switched off for backups over 500 GB. You can switch it on for each import.

## Export native files by control number

In Document Explorer, search for the documents you want and choose **Export natives**. For a processing database, use the same button in Database Explorer. Choose the archive folder and a destination outside it.

Names and locations come from one of:

- **Relativity file records:** the workspace's own `File` table. Needs the restored workspace (EDDS) database.
- **A table in this database:** choose the control number and file path columns.
- **A CSV or TXT list:** for example a load file with control numbers and file paths.

**Check files** shows what was found before anything is copied. A file is copied only when its recorded path matches exactly one file in the archive. Repeated control numbers get `_2`, `_3`. The report lists every document, including those not exported and why, with SHA-256 values. If an export stops, run it again to continue.

## Archives without a database

If the archive folder has no `EDDS` backup, Home offers **Read archive files**. This reads the audit log and lists the archive's files. It needs no SQL Server. You get:

- **Custodians:** names from custodian records and processing data sources in the audit log.
- **DataSources:** each processing source with its custodian and original folder path.
- **DocumentsSeen:** documents that had any recorded activity, with ArtifactID and name.
- **AuditEvents**, **ArchiveFiles** and **ArchiveInformation**.

The audit log only covers activity in its date range. People and documents with no recorded activity are missing, so this is not a complete list.

## Export files by custodian from a processing database

Open a restored Invariant database and go to **Custodians**. The first time, the app reads the custodian and file records once and keeps them, which can take several minutes. After that the page opens quickly.

Choose what to search by:

- **All Custodians** finds every document a person held, including copies that were removed as duplicates of someone else's. Each document is listed once, as the copy that was kept.
- **Custodian** finds only the files whose own custodian is that person, duplicates included.

A processing database does not store the workspace's All Custodians field. The app rebuilds it from the deduplication records: a file and its duplicates form one group, and everyone holding a copy is listed. Attachments follow their message. Values edited later in the workspace are not known to this database. The page shows how many deduplication records were used.

1. Select a custodian, or several with Ctrl. Their files are listed on the right.
2. Narrow the list by text, file type or the tick boxes if you want fewer files.
3. Choose **Export files**, pick a destination outside the archive, and choose how files are named.

Each custodian gets a folder. A report lists every file with its original name and location, its parent, its SHA-256 value, and whether that matches the value recorded during processing. If an export stops, run it again with the same choices to continue.

Containers such as ZIP files are left out unless you tick **Include containers**, because their contents are listed separately. Files without a control number are named `FILE-` and their File ID. A file shared by several selected custodians is exported to each of their folders.

### Email fields

Choose **Add email fields** on the Custodians page once. The app reads From, To, CC, BCC, Subject and Sent Date/Time from the values recorded during processing. It does not open any native file. The fields then appear at the end of the file list, in **Export list**, and in the **Contains** search.

- Sent times are shown exactly as recorded. The time zone column says UTC when the database marks them so. Relativity may show the same email in another time zone.
- Attachments and loose files have no email values of their own. Use Parent Control Number to find the email.
- If From, To, CC or BCC is empty, the matching address-only field is used.
- Records that cannot be read are counted on the page and are left blank.

### Search by email address and export full families

After the email fields are added, an **Email address** box appears above the file list.

1. To search everyone, choose **Clear selection**. To search some people only, select them.
2. Type all or part of an address or name. Separate several with semicolons. Untick From, To, CC or BCC to leave a field out.
3. Keep **Include full families** ticked to list each matching email with everything attached to it. If the match is an email attached to another email, the whole family is listed.
4. Choose **Export files** to copy the natives.

With **Search by** set to All Custodians, each document is listed once. A removed duplicate is listed only when it matches and the kept copy does not. With Custodian, every copy is listed.

The Search Result column says Match or Family. Include full families also applies to the **Contains** box. The type filter chooses matches, not family members. **Numbered only** and **Include containers** apply to the whole family, so a ZIP attached to an email is listed only when Include containers is ticked. Its contents are listed either way.

### Check the numbers

**Check the numbers** on the Custodians page tests the app against the original data and saves a report.

- **Totals and files per custodian** are counted again by SQL Server in the restored database, without using the app's index.
- **A random sample** is read again from the original tables. All Custodians is worked out again by a separate method.
- **Native files**, if the archive is connected, are opened for the sample. Their SHA-256 values are compared with the database, and for .eml files the From, To, CC, Subject and Date lines are compared with the app.

The report includes every query, so that anyone can repeat the counts in another program. It shows whether the app reports the restored database faithfully. It cannot show whether the database is complete or whether a value was changed later in the Relativity workspace.

### One list for the whole database

Set **Search by** to Custodian, select every name with Ctrl+A, tick **Numbered only** and **Include containers**, then choose **Export list**. This gives one row for each control number.

## Processing (Invariant) databases

Choose **Restore and open** on the `INV` backup. If the database has the usual processing tables, **Custodians** lists people and their files as described above. Otherwise, or under **Other places custodians appear**, it searches the database for custodians without assuming a layout, and labels what it finds:

- **Strong:** a table or column named for custodians.
- **Clue:** text that mentions custodians, including text inside compressed columns. Compressed columns are sampled, not read in full.
- **Possible:** folder names, owners and entities. These are leads, not proof.

Tables over 2 million rows are listed but not read until you select them and choose **Read values**, because that scans the whole table. If only ID numbers are stored, the names are probably in the workspace (EDDS) database.

Very large databases need a full SQL Server instance on the same PC. Consider switching off SHA-256 hashing in Settings for multi-terabyte backups, because it reads every file twice.

## Find documents

- Add conditions and press Enter or **Search**. Use groups to combine AND and OR.
- **Values** lists what a field contains, with document counts.
- **Paste a list** finds many Control Numbers, ArtifactIDs or Bates numbers at once.
- Click a heading to sort. Drag headings to reorder or resize. **Columns** adds fields.
- Ctrl+C copies selected rows, Ctrl+Shift+C copies one cell.
- The detail panel lists every custodian and every production record separately.

If a field holds several values, a condition matches when any of them matches. Conditions on production set and Bates number in the same "All of these" group must be true of the same production.

`(none)` marks a production record with no Bates number. `[12345]` is an ID whose name is missing from the archive.

## Validate

**Checks** runs every count and shows the rows behind each one. **Compare a list** reads a CSV or TXT file and reports each value as Matched, Missing or Ambiguous (more than one document). For Bates numbers, it can also match a number that falls inside a document's Begin to End range.

## Export

CSV, TSV, Excel, Parquet and JSON. Excel output continues on a new sheet after 1,048,576 rows. Identifiers stay as text, so leading zeros survive in the file. If you open a CSV in Excel, Excel itself may drop them; use the Excel format instead. In CSV, an empty cell is a null and `""` is empty text.

## Explore the database

**Database Explorer** shows tables, columns, keys and sample rows. **SQL Query** runs read-only queries: T-SQL on the restored database, DuckDB SQL on the analysis database. F5 runs the query, or just the selected text.

## If a field is not found

Open Import History, choose the archive, then **Field mapping**. Pick the table and columns, and choose **Apply and import again**. **Structure report** saves table, column and field names, with no document data, for help with mapping.

## Files on your computer

The Microsoft Store version keeps its working data in its own package folder. **Uninstalling it deletes that data, including databases restored to the standard folder.** It does not share archives with the version installed with the setup file.

For the setup version, working data is in `%LOCALAPPDATA%\eDiscoveryArchiveExplorer` (or `ArmExplorer` or `RelativityArmExplorer` if you used an earlier name of this app). Settings shows its size, lets you move it, and deletes logs and temporary files. Import History deletes individual archives. Original backups are never changed.
