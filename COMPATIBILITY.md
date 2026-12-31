# Compatibility

Target Windows, Barotrauma 1.15.41.0. The official C# loader is required. Do not combine with another Classic package. Optional adapters are not certification for any current third-party release.

| Feature | Single-player | Network client | Dedicated server |
|---|---|---|---|
| Packages and settings | Available | Same version required | Windows registration tested on 1.8.1 |
| Engineering, industry, ventilation | Available on equipped boats | Replication unverified | 1.8.1 registration only |
| Ocean, roll and physical cables | Available | No synchronized simulation | No synchronized simulation |
| Stamina, injuries and stability | Available | Do not rely on extra effects | No synced crew model |
| Extended Psychosis | Local perception | Disabled in network sessions | No visual effects |

A live connection, reconnect, Linux and macOS have not been verified. See [known issues](KNOWN_ISSUES.md).

## Campaign map

1.9.0 owns new single-player geometry only. Existing campaigns load their saved map. Multiplayer uses the server's standard generator. Prefer one map generator. Classic defers to recognized topology replacements and incompatible biome rules. Custom locations and missions still use the game's registries. A successful map generation does not establish compatibility with every event package.
