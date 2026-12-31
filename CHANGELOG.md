# 2.0.0 — Stable release

- Keep the full Legacy set, save format and gameplay settings. No new gameplay systems or balance changes.
- Report failures restoring the menu, recalculating fonts, resolving tips or styling a round summary once per operation during activation.
- Add a solution, documented clean builds, a source review guide and a maintenance policy.
- Restart Barotrauma after changing C# packages. Hot unload may leave managed code and memory in the process.

# 1.11.0 — Legacy, Performance & Stability

- Use the native font selector and typed glyph lookup. Keep texture readiness checks and alternate fonts.
- Look for the dedicated status monitor when updating the helm layout. Reuse that result when drawing the same HUD.
- Update sonar persistence without boxing each fade timer. Keep the existing ping and current calculations.
- Reuse projected map endpoints. Keep the world generator, marker positions and route shape.
- Share the reactor and terminal label fitting routine. Report failures in crew order changes and sonar persistence.
- Keep the existing save format. Multiplayer remains experimental.

# 1.10.0 — Gameplay Finalization

- Keep station controls clear of the crew and shipyard headings. Preserve the active merchant during refresh.
- Fit localized docking warnings to the native message strip.
- Blend the spatial smoke and steam grid in the main view and CCTV without changing gas inventory or filtration.
- Consume a queued ocean seed once, on successful initialization. Normal rounds resume independent generation.

# 1.9.3 — Critical Stability & Save Compatibility

- Keep individual revolver chambers in Classic and save matching rounds in the single-player format used by Vanilla. This covers both carried weapons and submarine storage.
- Load ordinary stacked revolver ammunition into separate chambers without sending extra rounds to a new bag.
- Check the character and physics bodies before restoring animations. Release old calibration records at the end of a round.
- Back up older campaigns before changing mods. Resave a copy in 1.9.3 first. Unload mixed or damaged rounds and keep all required item packs enabled. Restart the game if it reports that plugin code is still loaded.

# 1.9.2 — Sonar & Character Feedback

- Read the direction and strength of ocean currents as the active sonar pulse travels. Directional scans cover their own sector. Residual traces fade on passive sonar.
- See exertion beside injuries in the standard health display. The indicator appears below half of your available stamina and clears at 55%. It adds no damage or treatment.
- Choose Native Affliction, Legacy Bar or Hidden. The previous always-visible bar preference is respected. Toggle current traces separately.
- Single player only. Existing campaigns keep their maps. Use matching files when updating and restart the game.

# 1.9.1 — Campaign Map Restoration & Fixes

- Follow connected stations, route highlights and beacon indicators along the same paths.
- Bring back the stationary ice sheet, Legacy station symbols and subdued distant markers. The chart keeps unknown places anonymous.
- Give the route details their own space. Restore the station background on campaign tabs and remove the repeated station type in the header.
- Existing maps keep their geography. Modern progression, mission and gate rules remain in charge.

# 1.9.0 — Campaign & World Restoration

- Choose Vanilla, Classic, Large or Custom when starting a single-player campaign. Classic creates taller regions with branching local routes and alternative approaches to faction gates.
- Customize world dimensions, location density, outpost preference and route density. The map seed is separate from changing ocean currents.
- Keep existing maps on load. Classic uses the game's biome gates, station rules, missions and story sequence. Back up your save before changing versions.
- Added a wider view of the ice chart and faint hints of unexplored routes. Single-player only for new geography. Multiplayer retains standard generation.

# 1.8.2.1

- Fixed a main-menu crash after disabling Classic. Restored vanilla menu controls remain visible. Shared style and cursor sprites now retain one original binding each. Live GUI elements are refreshed before Classic releases its atlases.
- Detach the Classic settings overlay and check ownership when restoring UI fields, sonar sprites, gradients and sound prefabs.
- Ignore late audio substitutions during shutdown. Log package version, assembly version, game version and load path.
- Retained full Legacy content, package identity and existing save formats. No new gameplay features.

# 1.8.2

- Restored the full local Legacy package alongside the integrated simulation. Preserved the separate resource-free source distribution.
- Added local manifest validation, texture processing, fleet migration, profile generation and incremental builds.
- Kept the gameplay implementation and save identifiers from 1.8.1. No automatic inventory migration.
