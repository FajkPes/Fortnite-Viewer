# GameFeature Plugins Directory (`v44.10` · `1,331` plugins · `2,454,443` files)

> **Version note:** This census is from **`v44.10`** (`++Fortnite+Release-44.10`, `UE 6.0.0`, `CL 61568780`). Older backup **`v43.10`** carries the **`Delilah`**-era plugin set. Note also that some plugins live directly under `FortniteGame/Plugins/<Name>/` (e.g. `Season44_BRLobby`, `FortWater`, `FortUILibrary`) instead of `GameFeatures/`.

## How Mount Paths Work
Every GameFeature plugin under:
```
FortniteGame/Plugins/GameFeatures/<PluginName>/Content/<SubPath>/<Asset>.uasset
```
is referenced inside UE5 packages as:
```
/<PluginName>/<SubPath>/<Asset>.<Asset>
```
Example: `FortniteGame/Plugins/GameFeatures/Vega/Content/Terrain/Textures/T_Vega_Wheat_A_D.uasset` ↔ `/Vega/Terrain/Textures/T_Vega_Wheat_A_D.T_Vega_Wheat_A_D`.

> **Gotcha:** All GameFeature archives share `vfs.Name = "plugin.utoc"`. Always sort/hash by **`vfs.Path`**, never `vfs.Name`!

## All 14 Categories (Live `pak_catalog.txt` Totals)
| Category | Plugins | Total Files | `.uasset` | `.umap` | Representative Plugins |
|---|---:|---:|---:|---:|---|
| Other / Gameplay Features | `869` | `1,007,934` | `706,147` | `8,010` | `SaveTheWorld(480k)`, `FNE(163k)`, `CR_Legacy(61k)`, `FM(34k)`, `STW(32k)`, `WildEstate(22k)`, `OfferCatalog(15k)`, `Valet(1.3k)` |
| Cosmetics & Characters | `29` | `759,871` | `470,403` | `0` | `BRCosmetics(660k)`, `VehicleCosmetics(47k)`, `CosmeticCompanions(41k)`, `CosmeticShoes(8.1k)`, `BeanstalkLevel_Composition(790)`, `DefaultCosmeticsAthena(781)` |
| LEGO / Juno | `1` | `364,950` | `228,935` | `32,519` | `Juno` (parent folder containing LEGO sub-plugins like `FigureCosmetics`, `JunoCaves_Rift`) |
| BR Maps / Terrain / Biomes | `42` | `141,505` | `64,790` | `4,812` | `Hera(64k)`, `Hermes(53k)`, `SquareClubMapContent(8.7k)`, `OmegaEntrustMapContent(4.3k)`, `BRMapCh6(1.6k)`, `Vega_Map(1.5k)`, `Vega(1.5k)`, `Hera_Map(1k)` |
| Creative / UEFN | `34` | `75,366` | `64,091` | `20` | `Creative(66k)`, `FortniteUniverse(6.4k)`, `CreativeCoreDevices(1k)`, `MetaHumanUEFN(876)` |
| Gameplay / Weapons / Vehicles | `96` | `36,842` | `24,574` | `144` | `VehicleAudio(4k)`, `TurtlePecanWeaponGameplay(2.8k)`, `WeaponsUnvaulted(1.9k)`, `SharedWeaponAnims(1.9k)`, `MusterCoreWeapons(1.6k)`, `WeaponMods(854)` |
| Lobby / UI / Quests | `171` | `21,816` | `20,059` | `30` | `QuestDisplayData(9.2k)`, `FortniteCoreUI(2.2k)`, `WinterfestFrontend(1.1k)`, `CreativePermanentQuests(794)` |
| BR Core & Shared Env | `5` | `15,104` | `8,061` | `0` | `BREnv_Sets(8.8k)`, `BREnv_Props(5.9k)` |
| Reload / Figment | `7` | `10,520` | `6,721` | `1,075` | `Figment(10.4k)` |
| Rocket Racing / DelMar | `22` | `10,427` | `6,868` | `23` | `DelMar(6.5k)`, `DragonCartWeaponGameplay(1k)`, `Caretaker(718)` |
| OG / Legacy BR | `19` | `4,954` | `3,846` | `0` | `BlastBerry(1.1k)`, `BlastBerryQuests(848)`, `BlastBerryMapContent(836)` |
| Ballistic / Feral | `10` | `3,195` | `2,104` | `0` | `FeralCorgiGameplay(2.6k)` |
| Events / Cinematics | `20` | `1,290` | `821` | `5` | `SpecialEvent(808)` |
| Festival / Sparks | `6` | `669` | `281` | `37` | Sparks/Festival stage & jam plugins |

## Refreshing This Data After a Fortnite Update
```powershell
.\scripts\update-pak-catalog.ps1
```
Full uncropped top-100 plugin dump & JSON stats are written to `TestOutput/pak_catalog/pak_catalog.{txt,json}`.
