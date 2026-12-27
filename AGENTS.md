# Sophon integration

This revision replaces the old game archive path with Hi3Helper.Sophon from the
upstream Git submodule, retaining WPF/.NET Framework 4.8. Use a recent Visual
Studio/MSBuild with C# 13 SDK support and the .NET Framework 4.8 targeting pack.
NuGet restore is required. Remember to initialize submodules before building
(`git submodule update --init --recursive`).

- HoYoPlay branch metadata drives main and optional pre-download builds.
- Installation and repair enumerate every target manifest, validate size/MD5 and fetch
  missing or invalid files using Sophon chunk downloads.
- Updates try SophonPatch per manifest from the installed version, apply supported
  delta/copy patches, verify the result, and fall back to complete Sophon assets if needed.
- Preload downloads applicable verified patches or complete changed assets into a
  version-specific .sophon-cache directory; it never replaces live game files.
- When the target version becomes current, update reuses the same patch/staging cache.
  Pause/resume reuses verified cache files and resumes partially downloaded assets from
  their verified chunks. Paused download state is kept per server, so restarting the
  launcher or switching servers and back preserves progress.
- Cleanup removes only manifest-listed obsolete files with matching old size/hash,
  after successful target file installation. User-modified files are not deleted.
- The repair menu uses the same Sophon manifest verification and download routine.
- Sophon endpoints are resolved per selected server from
  `game_info.mirror.mihoyo.resource_info`. Entries may be the legacy HYP
  `getGamePackages` URL string, or an object with `branch`/`packages`,
  `build`, `patch`, or `sophon_api` URLs. A shared `sophon_api` base URL (object
  keyed by server or string) may also be placed in `resource_info` or
  `mirror.mihoyo`. The legacy string format falls back to derived endpoints.

Limitations: full-file fallback is used if a compatible delta is unavailable. Full-file fallback
may use more disk/network space. Voice/optional manifests are not selectively filtered.
The former Git submodules Utility/Hi3Helper.Http and Utility/PartialZip are no
longer required. Obsolete compilation entries, legacy download progress code, and
legacy partial ZIP repair were removed. The old repair dialog routes into Sophon
instead. Launcher self-update retains the existing DownloadPauseable helper and
cache features retain their own code. The CI checkout fetches submodules recursively.
Debug builds skip launcher self-update and self-repair for local testing.
Build with a .NET SDK that supports C# 13: `dotnet build BetterHI3Launcher.csproj -c Release`. Distribute only BetterHI3Launcher.exe. Costura embeds the managed dependencies and the native Windows x64 Zstandard library.
