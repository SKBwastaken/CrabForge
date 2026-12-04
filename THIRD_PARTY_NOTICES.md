# Third-Party Notices & Credits

CrabForge is licensed under LGPL-3.0-only. Below are credits and notices for third-party
reference tables, upstream open-source codec work, and clean-room feature inspirations.

## BCPack BC3 / BC4 / BC5 Reference Tables (MIT License)

- Author: HolyRoses (MIT License)
- Usage:
  - The BCPack BC3 / BC4 / BC5 codec constant tables in `src/RageForge.Core/Ttpf/Bc345.json`
    and the BC3/BC4/BC5 block reconstruction reference in `src/RageForge.Core/Ttpf/BcPackBc345.cs`
    are derived from MIT-licensed BC3/BC4/BC5 codec table and block reconstruction reference work.
  - Clean-room C# feature inspiration for PSIN metadata inspection (`src/RageForge.Core/Metadata/`)
    and native Radio Rule Graph inspection (`src/RageForge.Core/Audio/RadioRuleGraph.cs`).

## Ped Fabric Baking & Tinting (Feature Inspiration)

- Author: holdmysocks
- Usage:
  - Clean-room C# feature inspiration for Ped clothing tint-palette & fabric baking
    (`src/RageForge.Core/Peds/PedFabricBaker.cs`), implemented independently from scratch.

## bcpack-rs & microsoft/silicon-rans

- `bcpack-rs`: <https://github.com/Ahmet-Dedeler/bcpack-rs> (MIT OR Apache-2.0) —
  reference for BCPack BC1 / BC7 decoding (`BcPack.cs`, `BcPackBc7.cs`, `Bc7.json`).
- `microsoft/silicon-rans`: <https://github.com/microsoft/silicon-rans> (MIT) —
  rANS entropy model tables (`BcPackModels.cs`).
