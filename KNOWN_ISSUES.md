# Known issues

**2.0.0.** Restart the client after any C# mod change. The loader may keep old assemblies resident, even when the interface looks normal. Keep only one copy active. Network play is experimental. Use a separate campaign and keep your last known good save.

## Revolvers and older campaigns

- Back up your campaign first. Directly opening a 1.9.2 save in Vanilla can leave ammunition outside the revolver. Vanilla cannot run the conversion.
- Load a separate copy with Classic 1.9.3 and the original dependencies. Check the crew, both weapons, their containers and ammunition count. Use a normal campaign save, exit and restart before testing a different configuration. Keep the original until the result is verified.
- Matching full-condition rounds of one type and quality are written as one stack. Classic expands that stack into individual chambers. Empty gaps in a partially loaded cylinder can move. Unload mixed, damaged or custom ammunition into safe storage before switching. Never remove a required content package from a valued campaign.
- This change does not recover loose rounds or remove existing bags. Inspect older saves that have already crossed between layouts. Use an earlier backup if necessary.

## Gameplay Finalization

- The outpost strip now leaves room for the service headings. At 1600 × 900 the Russian transfer checkbox and purchase-and-switch label in the native shipyard still sit very close together. Check the transfer selection before buying.
- Smoke and steam are sampled within a hull. A closed bulkhead can separate clean and smoky rooms. One scrubber cannot clean a sealed neighbouring compartment.
- A queued ocean seed applies when the next field is built. It does not replace the field in a running round. Use `legacy_ocean status` to inspect it.
- Large rotations and towing remain experimental. A successful controlled operation does not guarantee safe handling in every hull or collision. Keep crew clear of tensioned lines and save before changing the enabled package list.

## Other limitations

- Current traces and exertion feedback require the corresponding single-player simulations. A server DLL does not provide authoritative ocean vectors or stamina to clients.
- Sonar shows samples from the most recent pulse. After opening mid-sweep, changing zoom or turning a directional ping, allow a full pulse to cross the view. Quiet water below 0.05 m/s has no marker.
- The status icon reports short-term reserves relative to the available maximum. For the previous numerical readout, including accumulated fatigue, choose Legacy Bar. On first load, an old Always Show option selects the bar until you explicitly pick a mode.

- Barotrauma can report that plugin code is still in memory when you re-enable a C# package. Restart the client before enabling it again, updating or continuing a valued campaign. A successful UI reset does not guarantee assembly unloading.

- Matching saved geometry and wire endpoints do not establish preservation of every installed mod component. Use a new campaign and keep backups.
- High load can reduce frame rate. Smoke can show compartment boundaries. A flooded vessel can retain trim after corrective action.
- Network gameplay and third-party combinations remain experimental.

## Campaign maps

Keep the same content packages enabled for a campaign. Save a separate copy before changing versions. Removing Classic can change inventory layouts and lose mod-specific items or settings. The graph checks do not certify every narrative trigger, faction interaction or final encounter. The location density and outpost settings are targets subject to game quotas, spacing and biome rules.

At very low zoom the chart prioritizes icons and valid route geometry. A name can be omitted if there is no clear space near its site. Zoom in or use the location panel for full details. The fog conceals type and faction information. Distant anonymous symbols do not grant route selection. Third-party map renderers can take precedence. Keep an unmodified backup and restart the game after changing C# packages.
