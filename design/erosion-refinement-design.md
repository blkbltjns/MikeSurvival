# Resolution of geological erosion

The [geological river equations](stage-b-rivers.md) specify hydraulic forcing, entrainment and the decision to resolve a 2 m cell into 4 × 4 or 8 × 8 patches. Hydraulic depth variation relative to the current grain diameter determines refinement [D]. An allocated patch persists through the remaining history to retain its material inventory. The live water grid and rendering mesh have separate resolutions.

Bedrock and mobile material occupy the same footprint. The parent records their area means. The fine bedrock stores departures from its mean. Each column has its own cover. [Weathering and gravity](stage-b-materials.md) and river erosion use the changing column state. Transported sediment carries its volume and log-size moment. The parent grain size represents the mixed mobile stock [D].

Where adjacent patches differ in resolution, match the physical widths on the shared edge. A [continuous watershed](stage-b-network.md) uses the same neighbor rule across every GPU storage boundary. Comparisons of the two parent means can conceal real relief on the edge or show a difference between cells that agree where they touch.

The published bed is sampled at its stored resolution. Terrain sampling must preserve the parent mean and retain positive cover. Live water and erosion use that bed as their starting surface. No visual smoothing modifies geological transport.
