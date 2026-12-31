# Dependencies and licences

| Component | Version | Licence | Use |
|---|---|---|---|
| .NET runtime and Windows Desktop runtime | 10.0.15 | MIT (some Windows files under Microsoft's .NET library licence) | Private copy in `runtime\` |
| DuckDB (`duckdb.dll`) | 2.0.1 | MIT | Analysis engine |
| System.Data.SqlClient | 4.9 | MIT | Connection to the local SQL Server engine |
| `sni.dll` | 4.6 | Microsoft .NET library licence (redistributable) | Native part of SqlClient |
| NSIS | 3.x | zlib/libpng | Builds the installer; not needed at run time |

Licence texts are in `licenses\`. Binaries were taken from conda-forge (.NET, PowerShell package for SqlClient) and npm (`@duckdb/node-bindings-win32-x64`).

## Microsoft SQL Server LocalDB

LocalDB is free but not open source, and is **not included** in this package. Microsoft offers Express for redistribution by software vendors, subject to its licence terms. Read the terms supplied with the version you use before sending an installer that contains `SqlLocalDB.msi` to anyone else.

System.Data.SqlClient is Microsoft's older client and receives limited updates. It is used only for connections on the same computer. Moving to Microsoft.Data.SqlClient means changing the `using` lines and the reference.
