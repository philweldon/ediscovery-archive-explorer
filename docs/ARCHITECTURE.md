# Architecture and verification status

## How it works

1. **Find.** `.bak` files are grouped by name and by ARM's `database-manifest.json` and `ArchiveInformation.xml`. The `.bak` format itself is never parsed by this application.
2. **Restore.** A local Microsoft SQL Server engine (LocalDB by default) reads the headers (`RESTORE LABELONLY`, `HEADERONLY`, `FILELISTONLY`), confirms all parts belong to one media set, and restores to a separate working folder.
3. **Discover.** Field names are resolved to tables and columns using the workspace's own metadata.
4. **Import.** Mapped fields and relationships are streamed into a DuckDB file.
5. **Analyse.** Searching, validation, comparison and export run on DuckDB. The restored database stays available for the Database Explorer and T-SQL queries.

## Why these technologies

| Option | Finding |
|---|---|
| SQL Server LocalDB | Chosen for restore. Runs Microsoft's own engine without a service, on demand, as the current user. |
| SQL Server Express or another local instance | Supported as an alternative through Settings. Needed for databases above LocalDB's limit, or using FILESTREAM. |
| DuckDB | Chosen for analysis. Columnar, spills to disk, no server. It cannot read `.bak` files. |
| SQLite | Rejected: row storage is much slower for counts and scans over millions of rows. |
| Open-source `.bak` readers, custom parser | Rejected: compressed and striped backups need complete fidelity, which only the real engine guarantees. |

## SQL Server limits that matter

- LocalDB and Express **2025** allow 50 GB of data files per database; **2022 and earlier** allow 10 GB. Log files do not count. The application checks this before restoring.
- A backup can only be restored to the same or a newer SQL Server version. Archives written by SQL Server 2022 need LocalDB 2022 or 2025.
- The first release of LocalDB 2025 shipped with missing files, reported fixed in Cumulative Update 3. Use the MSI from CU3 or later.
- LocalDB cannot restore FILESTREAM or memory-optimised data. Encrypted backups need the original certificate. Both are reported clearly.
- ARM writes 4 to 64 parts per workspace database. All parts are required.

## Resolving Relativity fields

Relativity does not publish its full database schema. Names below come from public material and general knowledge of the product. The code confirms that each table and column exists before using it.

| Needed | Where it is looked for |
|---|---|
| Field definitions | `Field`, with column names from `ArtifactViewField` |
| Choices | `ZCodeArtifact_<CodeTypeID>`, or the older single `CodeArtifact` table, with `Code` for names |
| Multiple-object fields | `ObjectsFieldRelation`, or a table named `f<id>f<id>` |
| Object names | `Artifact.TextIdentifier`, or the object table's own name column |
| Production records | The object type that has a Begin Bates field and a link to Document |

For relation tables, sampled IDs are checked against the Document table to establish which side holds documents. Each result is **Verified**, **Inferred** or **Unresolved**, and the evidence is shown. Unresolved fields are reported, not guessed, and can be mapped by hand under Import History > Field mapping.

## Data model (DuckDB)

| Table | Contents |
|---|---|
| `docs` | One row per document, ordered by ArtifactID. Multi-valued fields appear as joined text for display. |
| `l<n>` | One row per document-value pair for each multi-valued field. Filters and counts use these. |
| `prod` | One row per document per production, so each Bates number stays with its production set. |
| `fields`, `meta` | Which column holds which field, how it was found, and import notes |

Searching: conditions on multi-valued fields match when any value matches. Within one "All" group, production conditions must be met by the same production record. Text comparison ignores letter case.

A search stores only the matching row positions in a temporary file, so any page of any result is read directly. There is no separate B-tree index: DuckDB's column statistics and the ArtifactID ordering serve that purpose at the measured speeds.

## Privacy and evidence controls

- No code opens a network connection. DuckDB extension download and loading are switched off. SQL Server addresses are restricted to instances on this computer.
- Source files are opened for reading only. With hashing on, SHA-256 is computed before and after import and compared.
- T-SQL runs as a user without a login, with only `db_datareader` and `VIEW DEFINITION`, under `EXECUTE AS ... WITH NO REVERT`, against a database set to `READ_ONLY`. Triggers in the restored copy are disabled and `TRUSTWORTHY` is off. SQL Server still lets such a user read parts of its system databases as guest, so queries that name another database are refused before they are sent. This is a safeguard against mistakes, not a security boundary: anyone using the app can reach the same engine with other tools.
- SQL on the analysis database runs in a separate DuckDB instance with the archive attached read-only, file access off and configuration locked.
- The diagnostic log is local and can include database error text. It can be viewed and deleted in Settings.

## Verification status

| Area | Status |
|---|---|
| Schema discovery, import, search, validation, comparison, export, SQL isolation | Automated tests pass on synthetic data (332 checks) |
| 10 million documents | Measured, see BENCHMARKS.md |
| Windows interface | Tested under Wine before each release, and used on Windows |
| Finding and grouping real ARM files | Automated tests use invented files in the ARM folder layout |
| Restoring a `.bak` | Works with LocalDB 2022 and 2025. Not part of the automated tests; use the self-test in Settings |
| Reading archives without a database | Tested on invented records |
| Native export | Tested on invented files. Check a small export first, and type 0 meaning "native" comes from general knowledge of the product. |
| **Restoring with a full SQL Server, or to another drive** | **Not yet run** |
| Custodian, email and family features on processing databases | Automated tests use invented data only |
| Field mapping on workspaces | Automated tests use invented data only; review the mapping before relying on it |

To close these, use Settings > Run full self-test, then import a real archive.
