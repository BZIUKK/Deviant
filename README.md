# Deviant
<p align="center">
  <img
    src="https://github.com/user-attachments/assets/b6f4a03f-a6ba-4240-aafd-710982a67787"
    alt="Deviant header"
    width="1280"
  />
</p>

<p align="center">
    [WIP] Browse, preview, and export game assets from Quantic Dream's <i>Detroit: Become Human</i>
</p>

## Requirements

1. Windows (64-bit).
2. A legal copy of *Detroit: Become Human*

## Getting started
Since **Deviant** is in such an early and unstable state, normal releases will not be put out until the program is somewhat reliable. 
For now, you will have to build the program yourself, or download a build from [GitHub Actions](https://github.com/Detroit-Become-Human-Readable/Deviant/actions/workflows/ci.yml).

1. Download the Windows package from an [Actions run](https://github.com/Detroit-Become-Human-Readable/Deviant/actions/workflows/ci.yml) and extract the ZIP.
2. Run `Deviant.exe`.
3. Select your installation on Home, or open an archive index from Advanced.

The download includes the runtime and audio utilities. Keep the extracted files together, including the `tools` folder.

## Features

1. Browse archives and search or filter resources.
2. Play audio and export original files, WAV, or OGG.
3. Search strings, compare languages, and export JSON or CSV.
4. Preview textures and DDS images, inspect channels and mip levels, and export PNG or original files.
5. View supported scenes and models in 3D.
6. Follow resource references in a list or graph.
7. Inspect shaders, animation records, and raw data.
8. Save bookmarks, collections, aliases, and filters.

## Using the app

Choose a section on Home or in Explorer. You can browse available results while indexing continues. Select an item to preview it or export it directly.

### Export queue

Open **Exports** to see jobs saved in your library. Add items from these views.

- In **Scenes**, open **Export**, choose selection, loaded scene or all regions next to **Add to queue**, then click it. The job saves the scope, placement, merge and visibility choices. All regions uses source visibility unless you include hidden items.
- In **Characters** or **Models**, choose a variant and detail level, then click **Queue FBX**. Use direct export for an imported pose.
- In **Textures**, choose **Queue original** for the stored binary resource. Use the image preview for converted images.
- In **Audio**, select clips or all matches, choose an output folder and format, then choose **Add to queue** in the review window.

**Run waiting** runs the current batch in order. You can hide the panel and keep browsing. **Pause** stops the active job and leaves later jobs waiting. After restarting, open the same archive revision and choose **Resume selected**. FBX writing restarts using available verified material data.

For queued audio, Deviant saves a receipt for each clip before publishing the file. On resume, it checks the source and output against the receipt, exports missing clips and marks verified files as recovered in the report. If a file changed, move it aside or choose a new destination.

Queued exports keep existing files. If a destination is occupied, select the failed job, choose **Change destination** and click **Run waiting**. Removing a job keeps its files.

For the full archive list, open Advanced:

1. Choose **Open index** or **Open folder**. A folder must contain exactly one index.
2. Filter by package, type, ID, or text.
3. Select resources, then choose **Export selected** or **Export all matching**.
4. Review the file count and size, then choose an output folder.

Existing files are kept unless you choose to replace them. Cancelling an export keeps completed files. The export report lists completed, failed, cancelled, and skipped files.

In Audio, press Space to play or pause and Left/Right to seek. Save alias edits when you're done.

Cache settings let you change the cache location, limit preview storage, and clear or rebuild cached data. Saved aliases stay in your library.

## Command Line

Pass an `.idx` file or a folder containing exactly one `.idx` file with `--input`.

```text
deviant list --input <index-or-directory> [filters] [--offset 0] [--limit 100] [--json]
deviant inspect --input <index-or-directory> [filters] [--ordinal <n[,n...]>] [--json]
deviant verify --input <index-or-directory> [--full-content] [--json]
deviant extract --input <index-or-directory> --output <directory> (--all | filters) [--ordinal <n[,n...]>] [--overwrite] [--json]

deviant strings list --input <index-or-directory> [--search <text>] [--language <code>] [--kind <Text|Pointer|Opaque>] [--status <Complete|Unresolved|Malformed|Unsupported>] [--source <ordinal>] [--exact-key <key>] [--sort <Default|Name|Language|Codec|Availability>] [--descending] [--offset 0] [--limit 100] [--json]
deviant strings show --input <index-or-directory> --identity <identity-key> [--json]
deviant strings export --input <index-or-directory> --output <file> [--format <json|csv>] [filters | --identity <key>[,<key>...]] [--json]
deviant strings sources --input <index-or-directory> [--json]

deviant movies list --input <index-or-directory> [--search <text>] [--id <native-id>] [--offset 0] [--limit 100] [--json]
deviant movies show --input <index-or-directory> (--ordinal <n> | --id <native-id>) [--json]
deviant movies extract --input <index-or-directory> --output <directory> (--all | [--search <text>] [--id <native-id>] [--ordinal <n[,n...]>]) [--overwrite] [--json]
```

Run `deviant --help`, `deviant strings --help`, `deviant strings <subcommand> --help`, `deviant movies --help`, or `deviant movies <subcommand> --help` for command-specific usage. The `strings` commands wait for localization indexing to finish and write progress only to stderr.

`--type`, `--id`, `--package`
Filter by a decimal or `0x` hexadecimal value.

`--search <text>`
Search catalog metadata and volume names.

`--ordinal <n[,n...]>`
Select records by their zero-based ordinal. You can repeat this option or separate values with commas.

`--all`
Extract every resource. Otherwise, provide at least one filter or ordinal.

`--overwrite`
Replace existing output files.

`--full-content`
Hash the index, referenced volumes, and present sidecars during verification.

Localization `strings` options:

- `--language <code>` filters by localization language as stored by the session.
- `--kind <Text|Pointer|Opaque>`, `--status <Complete|Unresolved|Malformed|Unsupported>`, `--exact-key <key>`, and `--sort <Default|Name|Language|Codec|Availability>` filter and order localized records. `--descending` reverses the sort. `--status Complete` maps to available records and `Unresolved` maps to missing records.
- `--source <ordinal>` selects a localization resource (type `1016`) listed by `deviant strings sources`.
- `--identity <identity-key>` uses `<IndexContentId>:<Ordinal>:<MemberPath>`, the identity shown by `strings list`. `strings show` requires one identity. `strings export` accepts repeatable or comma-separated identities and rejects duplicates and mixing identities with query filters.
- `strings export --output <file>` writes a JSON or CSV data file (`--format`, default `json`) and a manifest at `<file>.manifest.json`. With no filters or identities, all localized records are exported. `--offset` and `--limit` are pagination options for `strings list` only.
- `strings sources` lists languages and localization sources (ordinal, identity key, label, volume, package, count) with index and summary details.

Movies `movies` commands:

- Only validated `KB2j`/`VIDEORES` movies stored in the archive are listed and extracted. The commands do not search unrelated resources for Bink signatures.
- `movies list` outputs stored name/label, native ID, resolution, frame rate, duration, audio track count, and stored/payload sizes. `--search` matches stored name/label, native ID (decimal), and record ordinal (decimal), case-insensitively. `--id` filters by exact native movie ID (decimal or `0x` hexadecimal). `--offset` and `--limit` apply after filtering, and zero matches succeeds.
- `movies show` requires exactly one of `--ordinal <n>` or `--id <native-id>` and prints full record and movie metadata. If multiple movies share a native ID, the command fails and lists their ordinals so you can choose one with `--ordinal`.
- `movies extract --output <directory>` writes selected movies as raw Bink 2 streams named `m<ordinal>_id_<native-id>.bk2`. Use `--all` or at least one of `--search`, `--id`, or `--ordinal`; `--all` cannot be combined with selection filters, and `--ordinal` narrows the selection matched by other filters. Every requested ordinal must be a validated movie. `--offset` and `--limit` are not supported for extraction.
- Existing files are skipped with status `Skipped` unless `--overwrite` is supplied; skipped files are not failures. Per-movie failures are reported and extraction continues with the remaining movies (exit code `2`). Cancellation cleans up temporary files and returns `130`.
- Extraction writes the raw Bink stream only. It does not transcode to MP4 and does not invoke RAD Video Tools; use an external player or converter to play or convert `.bk2` files.

`--cache <directory>`
Choose a cache location. The default is `%LOCALAPPDATA%/Deviant/cache`. Keep cache and export folders outside the archive source folder.

`--json`
Print machine-readable output.

`--cancel-after <milliseconds>`
Cancel after the given time. Ctrl+C also cancels an operation.

Exit codes are `0` for success, `1` for usage or source errors, `2` for partial or invalid results (including localization export entries that failed, movie extraction entries that failed, or a manifest that could not be written after data was retained), and `130` for a cancelled operation (including a cancelled export with a completed manifest).

## Building from source

Requires the .NET 10 SDK and Windows. The flowchart renderer also requires Node 24.24.0 and pnpm 11.25.0 to build from source; the shipped app uses the installed WebView2 Runtime (the native event list remains available without it).

```powershell
dotnet build Deviant.slnx -c Release
```

The build creates:

- `artifacts/Deviant/Deviant.exe`
- `artifacts/Deviant-win-x64.zip`
- `artifacts/Deviant-source.zip`

The first source build downloads and builds the audio utilities. Later builds reuse them. To compile without packaging, add `-p:GenerateDesktopArtifacts=false`.

To compile without packaging:

```powershell
dotnet build Deviant.slnx -c Release -p:GenerateDesktopArtifacts=false
```

To publish the CLI:

```powershell
./scripts/Publish-Cli.ps1
```

## AI Disclaimer

**Deviant** was developed with assistance from AI tools.

## Important note

This tool is not affiliated with Quantic Dream. We don't provide any of *Detroit: Become Human*'s assets, you must own a purchased copy of the game to use this tool properly.

<hr>

<p align="center">
  <img
    src="https://github.com/user-attachments/assets/992b242b-2b5c-405b-8af5-3354b98c0455"
    alt="Processing animation"
    width="256"
  />
</p>

<p align="center">
  <i><b>Designed by</b> Cyber<b>Life</b>, disassembled by <b>Deviants.</b></i>
</p>
