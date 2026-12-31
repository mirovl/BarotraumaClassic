# Barotrauma Classic

**2.0.0 · Stable release line** for the single-player campaign in Barotrauma 1.15.41.0 on Windows. Classic is an unofficial, non-commercial mod for players who want the atmosphere of early Barotrauma with today's campaign, missions, faction gates and equipment.

Start with a spare campaign. Watch the traces on active sonar before taking a diver outside. Inside, keep a crew member on damage control. Uneven flooding can tilt the boat, and a working vent takes time to clear smoke after the last flame goes out.

## Project history

Classic started with the presentation of Legacy. The full local build restores menu artwork, sound substitutions, character and equipment art and five historical submarines. The project grew to cover onboard engineering, industry, atmosphere, crew and diving systems. The 1.8 series brought the systems together and separated game content from the source distribution. The 1.9 series restored the chart, improved navigation feedback and addressed save compatibility. Versions 1.10 and 1.11 refined gameplay and reduced transient work on the terminal. The 2.0 release freezes gameplay, adds bounded interface diagnostics and packages the same code for both distribution paths.

## Maintenance

Once the owner releases 2.0, maintenance covers critical defects, significant regressions, compatibility with game updates and confirmed user problems. Small changes remain at the owner's discretion. There is no scheduled feature release.

## Screenshots

<!-- Owner slots for cleared captures: main menu, campaign chart and active sonar. Include alternative text and credit the game artists. -->
Screenshots are reserved for separately cleared captures of the menu, chart and navigation terminal. This source tree contains no game artwork.

## Features

- Explore a taller network of interconnected regions. Classic and Large use preset dimensions. Custom exposes width, height, location density, outpost preference and route density. Vanilla keeps the game generator. Modern faction gates control access to later biomes. The campaign seed controls geography independently of Dynamic Ocean.

- Dynamic Ocean varies flow between voyages. A current meter helps you plan a dive. Uneven flooding and external forces can change hull trim.
- Extended Diving adds lifelines, hoses, power and air cables, winches, towing gear and lift bags.
- Crew stability, stamina, fatigue and limb injuries affect movement. Extended Psychosis adds subjective cues. Other crew members can cross-check a warning.
- Engineering includes wired cameras, controllers and onboard computers. Industry adds mineral extraction and salvage. Atmospherics models gas flow and filtration on equipped vessels.

See the [world settings and code guide](CAMPAIGN_MAP.md).

## Supported game and installation

Target **Barotrauma 1.15.41.0 on Windows**. The official C# mod loader and game-provided Harmony are required. No LuaCs installation or mandatory DLC. The source tree does not contain game binaries, historical art, music or the historical fleet.

Back up your campaign. Extract the matching Workshop package to LocalMods with one BarotraumaLegacyRestoration folder containing filelist.xml. Enable Barotrauma Classic in Mods, apply, review the native assembly prompt and restart. Use a separate campaign first. Never enable two copies. See [installation and rollback](INSTALL.md).

## Build

For an already prepared full release, close the game and server and run `python build.py --install --dry-run` followed by `python build.py --install`. See [deployment and rollback](BUILDING.md#install-a-prepared-windows-release).

Use Python 3.11+, a .NET SDK with net8.0 desktop targeting packs, FFmpeg and your licensed game. Run `python build.py --game "<game>" --legacy "<legacy>"` in a fresh checkout. See [build and tests](BUILDING.md).

## Compatibility and limitations

Single-player is the target. Multiplayer is experimental. Do not rely on synchronized current fields, hull roll, ropes or additional crew effects. Registration of a server plugin does not establish client compatibility. Read [compatibility](COMPATIBILITY.md) and [known issues](KNOWN_ISSUES.md) before starting a campaign.

See [architecture](ARCHITECTURE.md) and the [reading guide](CODE_REVIEW_GUIDE.md).

## For mod developers

Keep stable prefab identifiers, save keys and the internal BarotraumaLegacyRestoration namespace. The client and server projects share code under Source/SharedProject. Optional integrations must check the actual package and prefab owner. Document any changes to load order, replication and save compatibility. See [contributing](CONTRIBUTING.md).

## Credits and third-party materials

Barotrauma belongs to Undertow Games and the respective rights holders. This unofficial community modification is maintained by the Barotrauma Classic project. No developer endorsement is implied. See [third-party notices](THIRD_PARTY_NOTICES.md).

## Development & AI Disclosure

Barotrauma Classic was developed with extensive assistance from AI coding agents, including OpenAI Codex.

AI-assisted development was used for code implementation, debugging, technical research, testing, documentation, tooling and the preparation of project materials.

The project's creative direction, gameplay concepts, feature decisions and development priorities are determined by the project author.

The author takes responsibility for the published project and welcomes independent code reviews, bug reports and community contributions.

AI-assisted code may contain mistakes or design decisions that require further review. Contributions that improve correctness, maintainability, compatibility and performance are especially welcome.

## Licensing

The project owner has not selected a distribution license for the project's original contributions. No additional permission to redistribute third-party content is granted. Game materials remain subject to their own terms.

## Game Assets

This repository contains the source code, build tools and resource import manifests for Barotrauma Classic.

Original Barotrauma and Barotrauma Legacy assets are not included in this repository.

Building the complete mod requires locally available resources from compatible versions of Barotrauma and Barotrauma Legacy.

The build system imports the required resources from user-provided directories.

All original game assets remain the property of their respective copyright holders.
