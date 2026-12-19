# 3D Asset & PBR Texture Credits

All 3D photogrammetry models and PBR textures in `godot/assets/` are sourced from **Poly Haven** (https://polyhaven.com/) under the **CC0 1.0 Universal (Public Domain)** license.

## Conifer surface textures

- `textures/bark/pine_bark_*.jpg` — [Pine Bark](https://polyhaven.com/a/pine_bark) by Dimitrios Savva, [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). Provides 2 m, 2K colour (`pine_bark_diff_1k.jpg`), OpenGL normal (`pine_bark_nor_gl_1k.jpg`), packed ambient occlusion/roughness/metalness (`pine_bark_arm_1k.jpg`), and displacement (`pine_bark_disp.jpg`) maps.

## Optional personal material

- [Pine Tree Fallen Trunk Scan 02](https://sketchfab.com/3d-models/pine-tree-fallen-trunk-scan-02-f5ad948275cd4d13ba3ce2040b72ed47) by [Per’s Scan Collection](https://sketchfab.com/perz_scans), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), with the personal Epic/Fab Dead Tree Branch scan (`wguaaat`). Cylindrical reprojection and tangent-frame conversion supply the two regions of the colour, normal and roughness atlas for weathered fallen pine. Keep the combined maps in `user://personal-materials/fallen-pine/` outside the repository, play bake and exports.
- [Photogrammetry scan of a pine tree](https://sketchfab.com/3d-models/photogrammetry-scan-of-a-pine-tree-ffe3b67e2a2c4a5cb90ed09457c1d0c5) by [Setonbyke](https://sketchfab.com/Setonbyke). The scan lists the [Sketchfab Standard license](https://sketchfab.com/licenses). Optional personal maps in `user://personal-materials/lodgepole/` project the five colour pages and the scanned surface onto a fitted stem. The pine species is unverified. Keep the source and the adapted maps outside the repository, asset bake and exports.
- [CL08 Picea Engelmannii Glauca (Engelmann Spruce)](https://sketchfab.com/3d-models/cl08-picea-engelmannii-glauca-engelmann-spruce-ae9b322aa70b45fba33e5fa57b0e55ed) by Xfrog, [CC BY-NC-ND 4.0](https://creativecommons.org/licenses/by-nc-nd/4.0/). For private, noncommercial use, the game can read the original Bark01 colour and normal PNGs as `Bark01-base.png` and `Bark01-normal.png` from `user://personal-materials/engelmann/`. The game maps them onto its own living Engelmann spruce stems. The project and its asset bake exclude these files. Keep adapted material private.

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
- `fir_sapling` — Young low-branching fir sapling (`ph_fir_sapling`). Ten primary branches join the stem through curved collars with a second set of bark texture coordinates. The model retains the original foliage and textures.

## Blender-Sculpted Colorado Models
- `colorado_aspen/aspen_0.glb`, `aspen_1.glb` — Colorado quaking aspen trees (`Populus tremuloides`), Blender-sculpted with Poly Haven CC0 bark/leaf textures. The project meshes join living branches and exposed stubs to the trunk, close the terminal forks and carry the trunk and branch bark coordinates across each collar.
- `granite_outcrops/outcrop_0.glb`, `outcrop_1.glb` — Jagged fractured Colorado granite outcrops, Blender-sculpted with Poly Haven CC0 rock textures
- `pine_tree_1/pine_tree_1_snag.glb` — Weathered silver-grey broken-limb conifer snag, adapted from `pine_tree_1` by evolveduk (CC BY 4.0). Modifications include a basal stem origin, sculpted branch collars, angular forked limbs, irregular broken ends, recalculated limb normals and wood grain UVs.
- `pine_tree_1/pine_tree_1_snag_standing.glb` — Shared standing and fallen snag adapted from the same source. Modifications include welded limb and twig junctions, angled collars, continuous grain charts, recalculated normals and splintered breaks. Uses the same Poly Haven dead tree trunk scan.

## HDRI Skies (1K)
- `clear_sky.hdr` — `drakensberg_solitary_mountain_puresky`
- `overcast_sky.hdr` — `farmland_overcast`

## 3D Tree Models (glTF/GLB, CC-BY-4.0)
- `pine_tree_1` — "Pine Tree" by `evolveduk` (Sketchfab, CC-BY-4.0, mirrored via `GamesNotDeveloped/godot-forest-demo`; `pine_tree_1_rooted.glb`, `pine_tree_1_snag.glb` and `pine_tree_1_snag_standing.glb`)
- `birch_tree_1/scene.gltf` — [Tree Bake Upload](https://sketchfab.com/3d-models/tree-bake-upload-4e78d13152cf4214a256230765f6d6d3) by [restlessmonkey](https://sketchfab.com/restlessmonkey), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), mirrored via `GamesNotDeveloped/godot-forest-demo`. The separate broadleaf asset has its [original credit and licence](models/birch_tree_1/license.txt). Project modifications join eight primary branches to the trunk, reshape the collars to the branch taper and recalculate the local normals and bark coordinates. The source materials and foliage are retained.

## Tree Impostors (Orthographic PNG)
- `colorado_conifer/conifer_{0,1,2}.glb` — Project-authored Colorado conifers with continuous trunk and branch geometry, retaining the original bark and twig textures. `tools/colorado_conifer_sources.npz` stores the original stem sections and third crown's limbs. `tools/build_conifers.py` and `tools/build_conifer_junctions.py` generate the pine and fir crowns, join the limbs on all three forms and render their projections. See `design/shell-design.md` for the regional forestry references.
- `impostors/conifer_projection.png`, `impostors/conifer_geometry.png` — 1K diffuse/coverage and normal/material atlases, rendered from project `colorado_conifer/conifer_{0,1,2}.glb`, Poly Haven CC0 `ph_fir_sapling/fir_sapling.glb` and the CC0 Pine Bark scan credited above. Eight views per tree, supersampled 3× per axis.
- `impostors/conifer_shadow.png` — Directional coverage atlas from the same meshes, rendered by `tools/build_conifers.py` at eight azimuths and four elevations.
- `impostors/conifer_impostor.png` — Orthographic render of CC0 `fir_tree_01` (Poly Haven)
- `impostors/aspen_projection.png`, `impostors/aspen_geometry.png` — Orthographic leaf and wood layers, diffuse colour, normals and coverage for the two `colorado_aspen` meshes and their textures credited above. `tools/build_aspens.py` renders eight views of each tree at 3× sampling per axis.
- `impostors/decid_impostor.png` — Orthographic render of CC-BY-4.0 `birch_tree_1` (`restlessmonkey`, Sketchfab, mirrored via `GamesNotDeveloped/godot-forest-demo`)

## PBR Ground Surface Textures (2K `Diffuse`/`Color` + `NormalGL` + `Displacement`)
- `grass` — [`leafy_grass`](https://polyhaven.com/a/leafy_grass) (Poly Haven CC0, 2K)
- `dirt` — [`forest_ground_04`](https://polyhaven.com/a/forest_ground_04) (Poly Haven CC0, 2K)
- `rock` — [`rock_face_03`](https://polyhaven.com/a/rock_face_03) (Poly Haven CC0, 2K)
- `snow` — [`Snow005`](https://ambientcg.com/a/Snow005) (ambientCG CC0, 2K)
- `gravel` — [`Rocks006`](https://ambientcg.com/a/Rocks006) (ambientCG CC0, 2K)
- `road` — [`rocky_trail`](https://polyhaven.com/a/rocky_trail) (Poly Haven CC0, 2K)
- `sand` — [`ganges_river_pebbles`](https://polyhaven.com/a/ganges_river_pebbles) (Poly Haven CC0, 2K)
- `mud` — [`mud_forest`](https://polyhaven.com/a/mud_forest) (Poly Haven CC0, 2K)
- `moss` — [`Moss001`](https://ambientcg.com/a/Moss001) (ambientCG CC0, 2K)
- `lichen_rock` — [`lichen_rock`](https://polyhaven.com/a/lichen_rock) (Poly Haven CC0, 2K)
- `duff` — [`forrest_ground_03`](https://polyhaven.com/a/forrest_ground_03) (Poly Haven CC0, 2K)
