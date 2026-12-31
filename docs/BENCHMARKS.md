# Benchmark results

Measured on synthetic data with the released code. Machine: Linux virtual machine, 2 CPU cores (Intel Xeon 2.3 GHz), 8 GB RAM, DuckDB limited to 4,096 MB. Reproduce with `eDiscoveryArchiveExplorerCli bench --docs <n> --dir <folder>`, run three times: generate, import, query.

**Not measured:** restoring a `.bak` and reading from SQL Server. Import times below read from a DuckDB file, so a real import will take longer. Synthetic data also compresses better than real metadata, so expect larger files.

## Import

| | 100,000 | 1 million | 10 million |
|---|---|---|---|
| Time | 939 ms | 5.26 s | 64.07 s |
| Relationship rows | 309,604 | 3,096,046 | 30,960,480 |
| Production records | 38,501 | 385,001 | 3,850,001 |
| Analysis file | 6.3 MB | 48.8 MB | 474.0 MB |
| Peak memory | 298 MB | 1,050 MB | 4,642 MB |

## Search and validation

| Operation | 100,000 | 1 million | 10 million | Rows at 10 million |
|---|---|---|---|---|
| Open the full list | 5 ms | 7 ms | 6 ms | 10,000,000 |
| Control Number is exactly | 11 ms | 18 ms | 25 ms | 1 |
| ArtifactID is exactly | 6 ms | 7 ms | 5 ms | 1 |
| Control Number contains "777" | 10 ms | 29 ms | 235 ms | 45,991 |
| Custodian is exactly | 4 ms | 16 ms | 35 ms | 197,938 |
| All Custodian is exactly (multi-valued) | 6 ms | 20 ms | 144 ms | 395,877 |
| Production set and Bates prefix on the same record | 9 ms | 48 ms | 383 ms | 1,250,000 |
| Four fields with AND and OR | 9 ms | 28 ms | 186 ms | 184,952 |
| List of 100,000 Control Numbers | 80 ms | 85 ms | 314 ms | 100,000 |
| Sort everything by Control Number | 22 ms | 63 ms | 850 ms | 10,000,000 |
| Sort everything by All Custodian | 65 ms | 365 ms | 7.18 s | 10,000,000 |
| Compare a list of 100,000 values | 324 ms | 284 ms | 678 ms | |
| All validation checks | 117 ms | 548 ms | 8.30 s | |

Slowest of 10 random 200-row pages, across all results above: 13 ms at 100,000, 22 ms at 1,000,000, 21 ms at 10,000,000.

Cancelling a sort of 10 million rows took effect in 18 ms.

## Export of every document (six fields)

| Format | 100,000 | 1 million | 10 million | Size at 10 million |
|---|---|---|---|---|
| CSV | 60 ms | 259 ms | 3.86 s | 690.0 MB |
| TSV | 48 ms | 256 ms | 2.67 s | 653.2 MB |
| XLSX | 335 ms | 1.38 s | 11.87 s | 481.9 MB on 10 sheets |
| Parquet | 68 ms | 305 ms | 3.52 s | 16.4 MB |
| JSON | 114 ms | 507 ms | 5.19 s | 1.8 GB |

Peak memory for the whole query and export run: 302 MB at 100,000, 773 MB at 1,000,000, 3,124 MB at 10,000,000.
