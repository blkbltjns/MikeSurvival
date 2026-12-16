# 3D Asset & PBR Texture Credits

All 3D photogrammetry models and PBR textures in `godot/assets/` are sourced from **Poly Haven** (https://polyhaven.com/) under the **CC0 1.0 Universal (Public Domain)** license.

## Conifer surface textures

- `textures/bark/pine_bark_*.jpg` — [Pine Bark](https://polyhaven.com/a/pine_bark) by Dimitrios Savva, [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). The 1K colour, OpenGL normal and packed ambient occlusion, roughness and metalness maps cover a 2 m square.

## 3D Photogrammetry Models (1K glTF)
- `boulder_01` — Granite boulder (`verdant_trail`)
- `rock_moss_set_01` — Moss-covered woodland boulders (`pine_forest`)
- `rock_moss_set_02` — Moss-covered forest boulder set (`rock_moss_set_02`)
- `rock_face_01` — Fractured cliff / rock overhang face (`verdant_trail`)
- `rock_face_02` — Fractured cliff rock outcrop (`rock_face_02`)
- `rock_07` — Angular alpine scree cobble (`rock_07`)
- `rock_09` — Fractured angular rock slab (`rock_09`)
- `stone_01` — Angular field stone / talus cobble (`stone_01`)
- `exposed_roots/root_runner_0..3.glb` — Gnarled exposed tree root runners, Blender-sculpted using CC0 `fir_tree_01` / `pine_tree_01` bark textures
- `pine_roots` — Exposed conifer root system (`pine_roots`)
- `single_root` — Gnarled exposed woodland root (`single_root`)
- `moss_01` — Woodland moss cushion variants (`moss_01`)
- `bark_debris_01` — Fallen bark debris variants (`bark_debris_01`)
- `dead_tree_trunk` — Fallen deadfall timber trunk (`pine_forest`)
- `dead_tree_trunk_02` — Fallen weathered trunk variant (`verdant_trail`)
- `tree_stump_01` — Mossy pine stump (`tree_stump_01`)
- `tree_stump_02` — Weathered woodland tree stump (`tree_stump_02`)
- `shrub_02` — Woodland scrub shrub (`verdant_trail`)
- `shrub_03` — Woodland bush variants (`shrub_03`)
- `shrub_04` — Lush woodland bush (`shrub_04`)
- `shrub_sorrel_01` — Woodland sorrel/clover understory variants (`shrub_sorrel_01`)
- `wild_rooibos_bush` — Gnarled mountain scrub bush variants (`wild_rooibos_bush`)
- `nettle_plant` — Wild forest undergrowth nettle variants (`nettle_plant`)
- `weed_plant_02` — Northern woodland dock/sorrel undergrowth variants (`weed_plant_02`)
- `dry_branches_medium_01` — Dry deadwood branch pile (`pine_forest`)
- `grass_medium_01` — Medium ground grass tuft variants (`grass_medium_01`)
- `grass_medium_02` — Tall/mid meadow grass tuft variants (`grass_medium_02`)
- `fir_tree_01` — Northern fir tree, decimated game-ready `.glb` (`ph_fir_tree_01`)
- `pine_tree_01` — Scots/northern pine tree, decimated game-ready `.glb` (`ph_pine_tree_01`)
- `tree_small_02` — Deciduous woodland tree, decimated game-ready `.glb` (`ph_tree_small_02`)
- `fir_sapling` — Young low-branching fir sapling, decimated game-ready `.glb` (`ph_fir_sapling`)

## Blender-Sculpted Colorado Models
- `colorado_aspen/aspen_0.glb`, `aspen_1.glb` — Colorado quaking aspen trees (`Populus tremuloides`), Blender-sculpted with Poly Haven CC0 bark/leaf textures
- `granite_outcrops/outcrop_0.glb`, `outcrop_1.glb` — Jagged fractured Colorado granite outcrops, Blender-sculpted with Poly Haven CC0 rock textures
- `pine_tree_1/pine_tree_1_snag.glb` — Weathered silver-grey broken-limb conifer snag, adapted from `pine_tree_1` by evolveduk (CC BY 4.0). Modifications include a basal stem origin, sculpted branch collars, angular forked limbs, irregular broken ends, recalculated limb normals and wood grain UVs.
- `pine_tree_1/pine_tree_1_snag_standing.glb` — Standing geometry adapted from the same snag by welding the primary limbs into the stem, bending grain UVs around their collars and modelling splintered breaks. Uses the same Poly Haven dead tree trunk scan.

## HDRI Skies (1K)
- `clear_sky.hdr` — `drakensberg_solitary_mountain_puresky`
- `overcast_sky.hdr` — `farmland_overcast`

## 3D Tree Models (glTF/GLB, CC-BY-4.0)
- `pine_tree_1` — "Pine Tree" by `evolveduk` (Sketchfab, CC-BY-4.0, mirrored via `GamesNotDeveloped/godot-forest-demo`; `pine_tree_1_rooted.glb`, `pine_tree_1_snag.glb` and `pine_tree_1_snag_standing.glb`)
- `birch_tree_1` — "Tree Bake Upload" by `restlessmonkey` (Sketchfab, CC-BY-4.0, mirrored via `GamesNotDeveloped/godot-forest-demo`; `birch_tree_1_rooted.glb`)

## Tree Impostors (Orthographic PNG)
- `colorado_conifer/conifer_{0,1}.glb` — Project-authored branch and needle geometry with the Colorado conifer's original bole and embedded bark and twig textures. `tools/build_conifers.py` builds these growth forms and their projections. See `design/shell-design.md` for the regional forestry references.
- `impostors/conifer_projection.png`, `impostors/conifer_geometry.png` — 1K diffuse/coverage and normal/material atlases, rendered from project `colorado_conifer/conifer_{0,1,2}.glb`, Poly Haven CC0 `ph_fir_sapling/fir_sapling.glb` and the CC0 Pine Bark scan credited above. Eight views per tree, supersampled 3× per axis.
- `impostors/conifer_shadow.png` — Directional coverage atlas from the same meshes, rendered by `tools/build_conifers.py` at eight azimuths and four elevations.
- `impostors/conifer_impostor.png` — Orthographic render of CC0 `fir_tree_01` (Poly Haven)
- `impostors/decid_impostor.png` — Orthographic render of CC-BY-4.0 `birch_tree_1` (`restlessmonkey`, Sketchfab, mirrored via `GamesNotDeveloped/godot-forest-demo`)

## PBR Ground Surface Textures (1K–2K `Diffuse` + `nor_gl`)
- `grass` — `forrest_ground_01`
- `dirt` — `forest_ground_06` (Poly Haven CC0, 2K)
- `rock` — `dark_rock_02`
- `snow` — `snow_02`
- `gravel` — `rocks_ground_01`
- `road` — `gravel_road`
- `sand` — `coast_sand_01`
- `mud` — `brown_mud_leaves_01`
- `moss` — `aerial_grass_rock` (Poly Haven CC0, 2K)
- `lichen_rock` — `lichen_rock`
- `duff` — `forrest_ground_03` (Poly Haven CC0, 2K)
