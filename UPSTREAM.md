# ArchiSteamFarm dependency

- Repository: https://github.com/JustArchiNET/ArchiSteamFarm
- Pinned tag: `6.3.9.6`
- Source commit recorded in original project: `e8733970dd9a240ab357ab85d2d7155b6ec0427e`
- Release: https://github.com/JustArchiNET/ArchiSteamFarm/releases/tag/6.3.9.6
- Asset: `ASF-generic.zip`
- Observed SHA-256 in original project: `5FD371E56A94F162222837E2880F7C62B53734DBF6EE58504DF0E9A7331D62C4`
- Upstream license: Apache-2.0; see upstream repository and the license distributed in the release archive.

The checksum pins the artifact recorded by the original project. It is not an independent signature verification. An SHA mismatch requires investigation, not disabling the check.

ASF runs as a separate unmodified process; the custom C# plugin compiles against the pinned release's assemblies. Upstream code and binaries are not committed to this repository. Upgrading ASF requires rebuilding and testing the plugin and configuration contract. `IBotTradeOfferResults` records ASF acceptance, not inventory settlement.
