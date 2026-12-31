# Classic Campaign Map

For a new single-player campaign, open Settings and choose World size. Vanilla uses the standard generator. Classic uses 8000 by 2400 map units, Large 9600 by 3000. Custom offers widths of 7200 to 10400 and heights of 1600 to 3400. Changes affect future worlds. Existing saves load the map stored by the game. Keep backups before changing content packages.

The location and route controls are targets constrained by spacing and connectivity. Outpost density at 120% gives a 20% additional chance to request a valid outpost before vanilla quotas and story assignments. It does not force friendly services in the last region. Prepare supplies before crossing the last faction gate. Jovian radiation still advances when enabled.

## Code guide

1. Source/SharedProject/Campaign/WorldGraph.cs constructs a local seeded graph. Place separated sites around border anchors, connect each region by a minimum spanning tree and add short, non-crossing alternatives. Supply scripted end connections before the approach edge. The native engine uses adjacency order for its end sequence.
2. LegacyCampaignGenerationPatches.cs scopes two call substitutions to Map.Generate. The game retains the population registry, quotas, mission rules, faction locks and levels. WorldValidation.cs checks progressively accessible parts and the scripted chain before accepting the map. A declined plan yields native generation.
3. WorldSettings.cs supplies the local preferences. Source/ClientProject/Campaign/WorldSetup.cs hosts the new campaign controls and camera bounds. Existing Legacy art is imported at build time.
4. The optional classicworld attribute stores the schema version, size profile, width, height, location density, outpost preference and route density. Ordinary save data remains authoritative. Multiplayer uses the original game generator.

See [building and planner tests](BUILDING.md). Graph tests cannot prove narrative completion or compatibility with every mod.

## Chart display in 1.9.1

The client only reads the current Map. The same renderer handles pre-existing campaigns. The generation profile and the Legacy Campaign Map display setting are independent.

* CampaignMapPatches.cs verifies the targeted draw calls for the supported client. Its changes stay inside Map.Draw and Map.DrawConnection. A failed match preserves the native symbols and route lines. A map specialist takes precedence.
* LegacyCampaignMapManager.cs draws a stationary image before radiation. It projects real route endpoints around the view center and keeps the central portion aligned with the game's tooltip and marker positions. An active selection changes stroke appearance. The selected location panel narrows the interactive chart. Map.Update and Map.Draw use the same rectangle.
* CampaignUI still owns the station services, mission selection and departure actions. LegacyOutpostMenuManager.cs places a single noninteractive background behind those tabs. The chart owns textures opened from the imported collection. Game and faction sprites stay with their respective owners.
* No map tile, fog flag, saved connection, quest, mission, beacon state or unlock requirement is rewritten for display. One extra end location belongs to the scripted finale and is intentionally outside ordinary navigation.

To replay the geometry checks, give the test runner a UTF-8 file with one seed per line. Use `dotnet run -c Release --project tests/CampaignMap -- seeds.txt`. Without that file the default fixed sample still runs. This exercises the geometry planner without loading game assets.
