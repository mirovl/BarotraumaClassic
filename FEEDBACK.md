# Sonar and exertion

## Reading the instrument

Switch the submarine terminal to active sonar. Look for short strokes with a thick leading end. Water moves toward that end. A long stroke means a strong current. Amber marks samples faster than 2 m/s. The traces show water velocity in world space, even if the boat itself is moving. They do not measure drift directly. Use a meter for a numerical reading.

Only the area swept by a pulse is sampled. A directional ping reveals a narrow sector. A new zoom, changed bearing or reopening the view can leave part of the display empty until another ping. On passive sonar the last samples fade out in 0.32 seconds. Turn off **Ocean Current Sonar Visualization** under Mod Settings to hide them. The existing Dynamic Ocean simulation must be active.

## Reading the health display

In single player, a bent figure appears in the normal status row when stamina falls below half of the crew member's available maximum. Open the medical window and select the torso to read the description. Slow down or rest until the indicator disappears at 55%. Accumulated fatigue and injury can limit available stamina. The indicator does not represent a new injury.

**Stamina Display Mode** offers Native Affliction, Legacy Bar and Hidden. New installations use Native Affliction. An explicit previous preference to always show stamina selects Legacy Bar until you choose another mode. Hidden leaves simulation active. The old always-visible switch controls the legacy gauge.

## Source review

- `Source/ClientProject/HUD/CurrentEchoes.cs` uses the caller's transducer position in DrawSonar, the processed pulse front and the current display transform. The renderer samples DynamicOcean.Flow only as needed. Each visible instrument has a weakly keyed buffer of up to 128 samples.
- `Source/ClientProject/Rendering/Exertion.cs` advances the existing budget. ExertionFeedback tracks hysteresis and owns one UI affliction per affected CharacterHealth. Its Harmony hooks use the native status and medical list builders. The gameplay affliction collection is never modified. The indicator is excluded from save data.
- `Content/Ocean/Exertion.xml` defines the icon and descriptions. The icon is rasterized by `tools/exertion.py` during package assembly. The native content loader owns its sprite.
- Neither display enables the underlying systems in multiplayer. Keep matching packages across peers.
