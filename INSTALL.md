# Local installation

The full package already contains its imported materials. Players need the supported Windows game and its native C# loader. No SDK, Legacy executable, mandatory DLC or LuaCs is required.

1. Back up your campaign. Close the game and server. If using the build tool, follow [incremental deployment](BUILDING.md#install-a-prepared-windows-release) and continue at step 3.
2. Put one BarotraumaLegacyRestoration folder directly under LocalMods. Check that filelist.xml is directly inside it.
3. Enable Barotrauma Classic in Mods, apply, review the native assembly prompt and restart. Test on a new Normal campaign.
4. For further updates use the same installer and retain its rollback receipt. For a manual switch only, move the old folder outside LocalMods first. Keep any local edits separate. To remove, disable the mod, close the game and move its folder outside LocalMods. Use a matching save for rollback. The installer never edits campaigns or native assembly approvals.

Keep campaigns with historical prefabs on the full package. For older saves, review [the revolver migration instructions](KNOWN_ISSUES.md) on a copy before changing mods. Do not resave a valued campaign without its dependencies.
