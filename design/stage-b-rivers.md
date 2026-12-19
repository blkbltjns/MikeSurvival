# Geological rivers

The whole connected watershed evolves in one solve across its [L7 surveyed footprint](watershed-footprint.md). Each interval constructs one directed drainage network on 2 m parent cells. Tile and memory-page boundaries have no physical effect. Water and sediment enter only from the evolving land; the only external connection is the downstream outlet control. Water, mobile sediment, and rock retain SI dimensions. Geological discharge is a formative forcing. A finite inventory of mobile mantle and a finite bed elevation feed routed sediment, and every new interval starts from the resulting surface. The observer and live water state do not enter these calculations.

## Continuous watershed extent and exterior control

The simulation uses the [L7 survey](watershed-footprint.md) to select one finite historical problem per last in-core outlet [D], including all surveyed contributors (including paths outside the core that enter or re-enter it) and excluding downstream land and unrelated exterior drainage. Every core square has one publication owner ([stage-b-storage.md](stage-b-storage.md)). The surveyed paths select land for the solve; flow recomputes from evolving topography on every hydraulic interval.

Resolve the ground on a 2 m lattice. For an individual surveyed catchment compare the 27 pairs of adjacent Stage A ground samples along the final outward face and select the lowest paired sill (the minimum of the larger elevation in each pair). The exterior member at 2 m supplies a receiving ground elevation for the historical and live solvers [D]. This is an imposed terrain condition without downstream backwater history, adding neither tributary area nor sediment.

A direct historical solve can also cover connected pages with several surveyed exterior controls: admit at most one specified cardinal control per parent (finite receiving elevation, positive distance), remove any candidate whose adjacent parent belongs to the same solve (leaving an ordinary internal face across which water, sediment, blocks, and soil move), and require at least one remaining exit [D]. Such a combined observation never publishes over independently owned world pages.

Geological reference discharge is integrated runoff from owned cells. Record each exterior's final measured discharge, accumulated incision, and interval series of sediment volume and grain size. Check the sum of competing discharges against total forcing to a relative tolerance of `0.001%` [D] for floating-point accumulation. Mix aggregate sediment by volume and log diameter, and store per-parent throughflow in terrain pages.

## Stage B fluvial parameters (`StageBPhysicsConstants`)

| Symbol / Constant | Value | Classification & Notes |
|---|---|---|
| `ErosionSteps` / `WeatheringSteps` | `30` fluvial intervals / `10` weathering periods over `10,000 yr` (`3` fluvial intervals per `1,000 yr` period) | [D] Uniform epoch schedule |
| $r_{\text{form}}$ (`FormativeRunoffRateMps`) | `96.4 nm/s` | [D] Regional bankfull runoff per projected area (Segura & Pitlick 2010 Table 1); converts discharge to Stream Power with Alluvium Conservation and Entrainment (SPACE) drainage area |
| $K_s$ (`SoilErodibilityKPerYear`) | `0.00078 /yr` | [D] SPACE mobile-alluvium erodibility |
| $K_r$ (`BedrockErodibilityKPerYear`) | `0.00000038 /yr` | [D] SPACE host-bedrock erodibility |
| $H_*$ (`AlluvialShieldScaleHStarMeters`) | `0.20 m` | [D] SPACE bedrock shielding length scale |
| $G$ (`SedimentDepositionRatioGFrac`) | `0.21` | [D] SPACE dimensionless sediment deposition ratio |
| $n$ (`ManningN`) | `0.045 s/m^(1/3)` | Published gravel-bed Manning roughness |
| $\theta_c$ (`CriticalShieldsTauStarFrac`) | `0.045` | Published critical Shields mobility threshold (with submerged relative density `1.65`, `MinD50Meters = 1 mm`) |

## Routing and hydraulics

Solve for the lowest spill reachable from each cell by minimizing the largest elevation along any path to an exterior control. Seed each open parent at the higher of its surface and the surveyed receiver elevation, allowing a lower spill path through another exit to replace this estimate. A diagonal must cross the lower of its two neighboring cardinal sills where present. Use a second dimensionless distance to the draining edge to order equal-level cells lexicographically [D], resetting where head increases and extending by one on the same level ([depression filling](https://arxiv.org/abs/1511.04463) with [flat routing](https://arxiv.org/abs/1511.04433)). A flat rank contributes no meters to hydraulic grade; a pool routes its overflow without inventing bed stress.

When several exits compete, include the external face in the same conveyance sum as admissible internal edges (rejecting uphill external faces). A level control can drain a level pool after descending alternatives are exhausted. Fractured blocks follow the strongest competent edge and leave only when that edge is external.

Allocate discharge among physically descending edges by a [multiple-flow-direction](https://www.sciencedirect.com/science/article/pii/009830049190048I) rule: Manning conveyance along each edge is proportional to its effective opening (inverse lattice distance [D]) times the square root of hydraulic grade (`slope^0.5`). If no edge descends, share among shorter equal-level paths using opening alone [D]. Freeze these fractions throughout the interval. A final routing sweep on the evolved bed gives the published geological discharge and strongest receivers.

Use the steepest admissible physical head gradient as the local energy grade $S$ [D]; the outlet uses its actual hydraulic boundary and distance. For normal depth across projected width $W$ use $h_{\text{water}} = (n Q / (W \sqrt{S}))^{3/5}$. Resolve unit discharge across transverse strips in proportion to positive depth raised to `5/3`, interpolating neighboring normal depths on each half section (zero transverse derivative outside the domain [D]) and accounting for resolved column bed departures. Renormalize conveyance to $Q$ and invert each strip discharge for its hydraulic depth. No water or sediment is stored by the normal-flow estimate.

The local Shields number is $\theta = h_{\text{water}} S / (1.65\,d_{50})$. Only positive excess shear fraction $\max(0, 1 - \theta_c / \theta)$ contributes to erosive work [D]. Allocate nested 4×4 or 8×8 column subdivisions when unresolved hydraulic depth variation exceeds current representative grain diameter $d_{50}$ [D]. Preserving each patch until the solve ends maintains its material history independent of interval duration.

## Simultaneous entrainment and incision

Integrate the [SPACE cover laws](https://gmd.copernicus.org/articles/10/4577/2017/) (Shobe, Tucker & Barnhart 2017) over a frozen forcing interval. Erosive work $u$ in meters is $K_s \sqrt{Q / r_{\text{form}}} \Delta t$ times mobility, normalized conveyance, and terminal surface grade. For shielding length $H_*$, initial mobile soil $h_{\text{soil},0}$, and final cover $h_{\text{soil}}$, the exact exposure integral satisfies

    exp(h_soil / H_*) − 1 = (exp(h_soil,0 / H_*) − 1) exp(−u / H_*)
    s = h_soil,0 − h_soil
    r = (K_r / K_s) (u − s)

Available rock above the downstream surface and physical rock floor bounds $r$. Solve for the nonnegative terminal drop by equating initial drop to terminal drop plus $s + r$ (bracketed iteration matches the closed bare-rock limit). An adverse initial drop performs no work. Upstream cells wait for all downhill controls via strict graph order and explicit GPU readiness behind dispatch barriers.

Trace the hydraulic axis from each column center through the bed. A cardinal ray uses the width-weighted abutting surface; a diagonal ray uses [grid traversal](https://www.eecs.yorku.ca/~amana/research/grid.pdf) to select the column immediately downstream of the crossing (`(k + 1)/n` positive or `k/n` negative along a face of $n$ subdivisions, using the downstream side on subdivision boundaries). A blocked lateral exit performs no work. Measure distance along the hydraulic axis using one half width per side [D]; at the watershed outlet use the surveyed outward face, downstream elevation, and physical distance [D] (continuing the strongest incoming direction when only an external elevation is available [D], subtracting longitudinal center offset for fine columns).

## Resolution of geological erosion

Bedrock and mobile material occupy the same footprint. The 2 m parent records their area means; fine bedrock columns store signed departures (`BedDeparture`) from their parent mean, and each column holds its own cover. [Weathering, gravity](stage-b-materials.md), [creep](stage-b-creep.md), and river erosion all act on the evolving column state, while parent $d_{50}$ represents the mixed mobile stock [D]. Where adjacent patches differ in resolution, match physical widths on the shared edge using the identical neighbor rule across every GPU storage boundary. At publication, each `4×4` or `8×8` `RefinedBedPatch` computes zero-mean, non-overshooting, exact-affine-preserving missing-macro-slope completion (`MissingSlopeXMeters`, `MissingSlopeZMeters`): centered-minmod parent surface slope along each cardinal axis (`Minmod(s_C - s_W, s_E - s_C)` and `Minmod(s_C - s_N, s_S - s_C)`, clamped at sub-basin edges) is compared against the patch's least-squares linear surface slope across sub-cell centers (`(n^2 - 1) / 12` denominator), storing only the missing same-sign component (`0` on exact-affine planes and steep carved banks). Both `RefinedBed` terrain stencil sampling (`SampleClamped`) and watershed `ChannelHypsometry` packing (`CompletedColumn`) add that identical zero-mean linear offset strictly to bedrock (`soilDelta = 0`), conserving parent surface elevation, carve depth, and regolith cover while leaving raw Stage B column departures untouched; live water and erosion start from that exact sloped bed.

## Solid and grain accounting

Measure exported source volume from stored net removal of mobile soil plus rock converted by density ratio $\rho_{\text{ratio}} = 1.35$. Accumulate incoming sediment and local source on the water graph, capturing fraction $g/(1 + g)$ where $g = G\,A_{\text{cell}} / (Q / r_{\text{form}})$ [D] (interior sinks keep their supply). Apply the same outgoing proportions to residual sediment and its additive log-diameter moment $V \ln(d_{50} / 1\text{ m})$, giving a [geometric mean grain diameter](https://www.hec.usace.army.mil/confluence/rasdocs/d2sd/ras2dsedtr/6.5/model-description/water-and-sediment-properties/sediment-properties) treated as representative median $d_{50}$ [D] without selective size sorting [D]. Exposed substrate supplies its own diameter (`24 mm`), and live bedload inherits the resulting geological $d_{50}$.

## Storage and precision

Use two persistent integer planes for the active mask (with resolved column address) and routing mask (with flow axis), plus 22 floating-point planes (first eight holding bed, cover, surface sum, accumulated panel retreat `FieldRetreatProgressMeters`, joint spacings, wear factor, `FieldRockWeakness`, and evolving grain size). A separate readback of the prepared ground establishes the reference for net stripping; temporary planes reuse only at dispatch barriers. Water and sediment store the rounding remainder of splitting and summation in a second float so one cell of runoff or deposition affects a large trunk stream even below leading-float precision. Controlled Vulkan validation tests and seed benchmarks live in [stream-validation-design.md](stream-validation-design.md).
