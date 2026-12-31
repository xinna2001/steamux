# Third-Party Open-Source Notices

SteaMux (`com.xinna.steamux`) is licensed under the MIT License and contains **zero copyrighted commercial game executables, game `.pck`/`.dll` data archives, or proprietary audio/animation libraries**. Users authenticate with their own Steam account and download licensed game depots directly from Valve's official SteamPipe / Steam Cloud servers.

For offline library identification only, the launcher UI bundles 10 lightweight public store capsule/header preview JPEGs under `assets/store-art/` (~1.09 MB total). Game titles and store promotional artwork remain the property of their respective studios (*Slay the Spire 2* — Mega Crit; *Stardew Valley* — ConcernedApe; *Brotato* — Blobfish; *Card Survival: Fantasy Forest* — WinterSpring Games; *Don't Starve Together* — Klei Entertainment) and are not affiliated with or endorsing SteaMux.

SteaMux builds upon architectural patterns, protocol specifications, and open-source concepts from the following MIT-licensed projects:

1. **sts2-ios-launcher-public** (`https://github.com/MikeMikerson/sts2-ios-launcher-public`)
   - License: MIT License
   - Scope: Steam network host allowlist model, Godot 4.5.1 + Mono iOS runtime integration patterns, Slay the Spire 2 save/workshop layout, and AltStore/SideStore source generation concepts.

2. **sts2-ios** (`https://github.com/jhaizhou-ops/sts2-ios`)
   - License: MIT License
   - Scope: `Mono.Cecil` static touch/layout bytecode weaving concepts and iOS content-split deployment architecture.

3. **Sts2MobileLauncher** (`https://github.com/ModinMobileSTS/Sts2MobileLauncher`)
   - License: MIT License
   - Scope: Steam CM / IAuthenticationService protocol flow, Workshop published file dependency resolution, Nexus Mods API v1 / `nxm://` link parsing, and mod readiness/alias UX concepts.

4. **Garden-Launcher-iOS** (`https://github.com/hanprm9-dot/Garden-Launcher-iOS`)
   - License: MIT License
   - Scope: Stock iOS 0%-JIT Mono 8.0.33 interpreter detour (`HarmonyEngine`) and non-destructive SMAPI 4.5.2 boot concepts for Stardew Valley.

5. **SilksongAndroid** (`https://github.com/jakobkhansen/SilksongAndroid`) & **HybridCLR** (`https://github.com/focus-creative-games/hybridclr`)
   - License: MIT License
   - Scope: Unity `SerializedFile` `m_TargetPlatform` / Metal (`MetalVS=23`, `MetalFS=24`) & Vulkan (`SPIRV=25`) asset header surgery concepts and 0%-JIT IL2CPP C# register interpreter integration for Unity 2019.4 LTS.

6. **Cinderbox-Companion** (`https://github.com/ObfuscatedVoid/Cinderbox-Companion`)
   - License: MIT License
   - Scope: Android Stardew Valley Steam Cloud synchronization and SMAPI workspace isolation patterns.

7. **ARMux Design System** (`https://github.com/xinna2001/armux`)
   - License: MIT License
   - Scope: Spatial Obsidian UI design system, monotonic version/build-number contract, Ed25519 manifest verification, and GitHub + CNB dual-origin release pipeline.
