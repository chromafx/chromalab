# ChromaLab

[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

Desktop **image editor** powered by [ChromaFx](https://github.com/chromafx/chromafx) — open documents, edit layers, transform & filter, save / export. Built to be usable day-to-day while dogfooding the library.

Built with **Avalonia**. Local builds use **ProjectReferences** into a sibling `chromafx/` tree (tracks library edits without NuGet). Release builds on GitHub Actions use **NuGet** packages (pinned to a released ChromaFx line).

## Download

Self-contained zips for **win-x64**, **osx-arm64**, and **linux-x64** are on the [Releases](https://github.com/chromafx/chromalab/releases) page (current: **v0.6.1**).

- **Windows** — unzip and run `ChromaLab.exe` (embedded app icon).
- **macOS** — unzip and open `ChromaLab.app` (Dock/Finder icon from `Assets/icon.icns`).
- **Linux** — unzip and run `./ChromaLab`. Optional: `./install-desktop-entry.sh` installs a launcher + icon under `~/.local/share`.

## Requirements

- .NET 10 SDK (or newer with roll-forward) — for building from source
- Local dogfood: sibling [chromafx](https://github.com/chromafx/chromafx) at `../chromafx`; run `chromafx/native/build.sh` for WebP/AVIF/JXL RID assets (release zips use NuGet Native)

## Run from source

```bash
cd chromalab
dotnet run --project src/ChromaLab
```

Force NuGet packages instead of sibling ProjectReferences:

```bash
dotnet run --project src/ChromaLab -p:UseLocalChromaFx=false
```

## Releases (maintainers)

Tag `v*.*.*` to publish zips via [GitHub Actions](.github/workflows/release.yml). `workflow_dispatch` builds the same zips as artifacts without creating a release.

Bump the library pin with `-p:ChromaFxPackageVersion=0.8.x` (default `0.8.1`) when you want release builds on a newer ChromaFx line.

## What’s wired

Layers + ORA, searchable filter catalog (incl. Retro CRT/Scanlines), tools/canvas (pan, crop, pencil, transforms), animation preview, macros/bulk, and export (managed + Native when RIDs are present). Lucide toolbar glyphs — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Agent conventions and detailed editor rules: [AGENTS.md](AGENTS.md).

## Tests

```bash
dotnet test tests/ChromaLab.Tests -c Release
```

CI runs the same against NuGet ChromaFx (`UseLocalChromaFx=false`) on PRs and `master`.

## Status

**v0.6.1** · ChromaFx **0.8.1**.

## License

Apache 2.0 — see [LICENSE](LICENSE). In-app toolbar glyphs are a Lucide SVG subset (ISC; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

Copyright 2026 Ho Tzin Mein.
