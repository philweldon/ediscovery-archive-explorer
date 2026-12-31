# eDiscovery Archive Explorer

**For Relativity ARM files.** Free, open-source Windows app for looking inside ARM archives without a Relativity environment. It runs entirely on your computer.

- Restore ARM `.bak` backups into a local SQL Server and browse the documents, fields and productions
- List custodians in a processing (Invariant) database, search by custodian or email address, and include full families
- Export native files with a hash-checked report, or export lists as CSV, Excel, Parquet or JSON
- Check the app's numbers against the original database

It does not change the original archive, and has no telemetry and no login.

## Install

1. Download the setup file from **Releases**. It needs 64-bit Windows 10 or 11.
2. To restore backups, also install Microsoft SQL Server LocalDB (free, from Microsoft). It is not included. The [user guide](docs/USER_GUIDE.md) has the steps.

The setup file is not code-signed, so Windows may show a warning. Compare its SHA-256 value with the one in the release notes.

## Before you rely on it

The archive format is not publicly documented, so some results are worked out rather than read directly. For example, **All Custodians** is rebuilt from deduplication records. Use **Check the numbers** and compare a sample with a trusted source. The software comes without any warranty.

Please never attach real archives, databases, screenshots or reports with client data to a GitHub issue.

## Build

On Windows with the .NET 10 SDK, and NSIS 3 for the installer:

```powershell
.\build.ps1               # build and test, output in dist\app
.\build.ps1 -Installer    # also create the setup file
```

Nothing is downloaded during the build: the libraries are in `lib\`. More in [ARCHITECTURE.md](docs/ARCHITECTURE.md) and [BENCHMARKS.md](docs/BENCHMARKS.md).

## License and names

The source code is under the [MIT License](LICENSE). Bundled components have their own terms, listed in [LICENSES.md](docs/LICENSES.md). A few Microsoft files are free to redistribute but are not open source.

This is an independent project. It is not affiliated with or endorsed by Relativity ODA LLC, Microsoft Corporation or Arm Limited. "ARM" here means Archive, Restore and Move. Trademarks belong to their owners.

[Privacy policy](PRIVACY.md)
