# Third-Party Notices & Credits

CrabForge is licensed under LGPL-3.0-only. Below are credits and notices for third-party
reference tables, upstream open-source codec work, and feature inspirations.

## gta6-explorer (MIT License)

- Repository: <https://github.com/HolyRoses/gta6-explorer>
- License: MIT
- Usage:
  - The BCPack BC3 / BC4 / BC5 codec constant tables in `src/RageForge.Core/Ttpf/Bc345.json`
    and the BC3/BC4/BC5 block reconstruction reference in `src/RageForge.Core/Ttpf/BcPackBc345.cs`
    are derived from `gta6-explorer`'s MIT-licensed `bc345_tables.json` and `blocks.py` / `spec.py`.
  - Feature inspiration for the PSIN metadata XML/JSON/Schema inspector (`src/RageForge.Core/Metadata/`)
    and native Radio Rule Graph inspection (`src/RageForge.Core/Audio/RadioRuleGraph.cs`),
    both implemented independently in C# for CrabForge.

## SixNG (Feature Inspiration)

- Repository: <https://github.com/holdmysocks/SixNG>
- Usage:
  - Feature inspiration for Ped clothing tint-palette & fabric baking in `Models -> Peds`
    (`src/RageForge.Core/Peds/PedFabricBaker.cs`), implemented cleanly from scratch in C#
    without copying any GPL-3.0 source code.

## bcpack-rs & microsoft/silicon-rans

- `bcpack-rs`: <https://github.com/Ahmet-Dedeler/bcpack-rs> (MIT OR Apache-2.0) —
  reference for BCPack BC1 / BC7 decoding (`BcPack.cs`, `BcPackBc7.cs`, `Bc7.json`).
- `microsoft/silicon-rans`: <https://github.com/microsoft/silicon-rans> (MIT) —
  rANS entropy model tables (`BcPackModels.cs`).
