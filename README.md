# Item Drawers - Valheim Plus Bridge

Lets Valheim Plus stations take materials and fuel from Item Drawers (mkz) and put their output in them.
Built against Valheim Plus 10.4.0.0 and Item Drawers 0.5.8.

- **Existing drawers work as they are.** Nothing is added to the save; removing the plugin restores the old behaviour.
- Output only goes to drawers already labelled with that item (an emptied drawer keeps its label). Unlabelled drawers are never used.
- Labelled drawers are filled before chests.
- Crafting and building from drawers through Valheim Plus stays off.

## Requirements
BepInEx 5, [Jotunn](https://thunderstore.io/c/valheim/p/ValheimModding/Jotunn/), [Valheim Plus (Grantapher)](https://github.com/Grantapher/ValheimPlus) and
[Item Drawers (mkz)](https://www.nexusmods.com/valheim/mods/854).

## Install
Download the zip from [Releases](https://github.com/Graphitek/ItemDrawersVPlusBridge/releases). In Vortex, use
Install From File, then enable and deploy it. Without a mod manager, extract the zip into `BepInEx/plugins/`.

## Settings
`BepInEx/config/graph.itemdrawersvplusbridge.cfg`, created on first start. Each station has `PullFromDrawers` and/or
`DepositToDrawers`. Range, wards, `autoFuel` and `autoDeposit` are still set in Valheim Plus, and a station switched off
there stays off. Drawer coal always counts towards the kiln's `stopAutoFuelThreshold`.

## Multiplayer
The host's (or dedicated server's) settings apply to everyone, through [Jotunn](https://github.com/Valheim-Modding/Jotunn).

- They arrive when you join. Your own settings file is kept and used again after you leave.
- Only the host and players on the server's admin list can change settings while connected, and a change reaches everyone at once.
- The server and every player need this mod with the same major and minor version, or the connection is refused.
- A dedicated server also needs Jotunn, Valheim Plus and Item Drawers. After editing its settings file, restart it.
- Range, `autoFuel` and `autoDeposit` are sent by Valheim Plus itself. Keep `serverSyncsConfig` and `enforceMod` on there.

## Build and test
    dotnet build src -c Release
    dotnet build tests -c Release
    python tests/run_on_game_mono.py

The build uses the game and mod DLLs from your own install; none are included here.
Set `ValheimDir` (`-p:ValheimDir=...`) if the game is not in `D:\Steam\steamapps\common\Valheim`,
and pass the same folder to `run_on_game_mono.py`.

## License
[MIT](LICENSE)
