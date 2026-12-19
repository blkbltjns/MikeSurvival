# Stream validation

## Geological watershed and storage

Use the same watershed extent and exterior control for comparisons. In the [continuous Stage B solve](stage-b-rivers.md), tile order is a storage choice. Repeat a controlled watershed with the physical order of GPU pages reversed and compare routed discharge, bed, remaining cover, representative grain diameter, and exported load at equal elapsed time: changing storage order must leave all logical values identical. Reconstruct terrain from published 54 m pages and check every shared edge against its source. Storage layout cases also verify partial rectangular tiles, interior voids, noncontiguous page contacts, and whole-drainage outlets ([stage-b-storage.md](stage-b-storage.md)).

Check a symmetric fork and an offset tributary crossing multiple pages, verifying that integrated runoff over contributing land reaches the outlet. On a backwatered gravel reach, equal hydraulic heads permit overflow without generating shear or erosion. Lowering the exterior water and bed control supplies a positive grade; verify actual incision, bed limits, and volume-weighted logarithmic grain diameter of exports against changes in both material stores.

Controlled Vulkan cases verify archived parent means and surface departures on small reaches (adverse exits perform no work, downhill exits respect terminal beds, integrated layer losses match committed sediment source), equal-head pools, splitting, mixed-size transport, bedrock exposure, raised sills, bends, unequal faces, positive receiver control, exposed rock contacts after weathering, and fine-trough continuity diagnostics.

- **Stage B GPU verification benchmarks:** Measure the `4.942620 km²` (`1,235,655` cells) catchment upstream of L3 `(-6, 30)` on seed `20260412` (wall-time target `<= 10 s`, allocation target `<= 450 MiB` [D]) and separately the `90.326016 km²` drainage above `(-13, -29)` with identical bed, seam, and hydraulic checks.

## Live flow, stability, and sediment

- **Saturated seepage & flow direction:** A saturated lens releases water onto downslope exposed rock or thin soil; check water budget across tile boundaries against a dry control and verify downstream flow. A flat-bed test varies only initial water surface, checking that signed discharge accounts for countercurrents and stops at dry islands. A closed mobile-bed reach conserves all transferred solids, and its still-water control retains its initial bed.
- **Wave stability & disconnected-reach invariance:** A closed flat flume spanning `W0` (`0.5 m`) and `W1` (`1 m`) cells tests staggered linear wave energy stability at small amplitude:
  $$E = \sum_i w_i \eta_i^2 + \sum_{\text{faces}} \left[\frac{d\,q^2}{g H} + \Delta t\,q\,(\eta_{\text{left}} - \eta_{\text{right}})\right]$$
  confirming both depth and momentum stay bounded under weak damping. A dry-crest test modifies a distant pond while keeping forcing, datum, groundwater intervals, and wave bound unchanged, confirming bit-identical water and sediment measurements in the disconnected reach.
- **Page-boundary translation & cache round-trip:** Translate a wet sloping reach between contiguous and page-ordered storage across horizontal and vertical `54 m` seams and adaptive `W0..W5` level transitions, verifying identical water depth, momentum, soil water, sediment, and bed elevation after one minute. Run a pulse across reversed pages, save a complete minute ([watershed-cache.md](watershed-cache.md)), and verify the next minute matches continuous execution while wrong-epoch or truncated checkpoints leave live state untouched.
- **Observer independence across edits:** After applied changes, compare gauges and budgets across first arrival, prior residency, departure, and return at identical locations and times. Check geological rock loss against the receiver at each cut, separating weathering losses from fluvial incision.
- **Advancing-front bedload timestep sensitivity:** Measure gross bedload transport and final scour on a draining slope and an advancing wetting front across halved hydraulic timesteps (`baseDt`, `baseDt / 2`, `baseDt / 4`), recording the sign and magnitude of timestep sensitivity on thin-film shear and first-contact sediment transfer.

## East Fork River field comparison

[USGS Open-File Report 80-1189](https://pubs.usgs.gov/of/1980/1189/report.pdf#page=40) (tables 9, 11, and 12) supplies bed material, reach slope, and all 32 section 0000 snowmelt measurements from 1979. Initialize each row as a separate uniform 2 m wide strip with measured depth and velocity, impermeable lateral walls, uniform bed slope `0.0007` [D], reach median grain size `1.28 mm` (repeated at upstream `0.84 mm`), and a `1 m` saturated mobile layer [D]. Evaluate the normal hydraulic and bedload operators for `60 s`, comparing final center velocity and net dry solids per unit width against observations, and check for end effects by doubling strip length and auditing upstream/downstream solid budgets.

## Receiving dry ground

Route water over an impermeable groove into an empty footprint. Verify that only the low row becomes wet, the other bank remains dry, and the sixteen `W0` child volumes sum to reported storage before and after checkpoint reload. On permeable soil, verify incoming water can soak in entirely and release receiving storage, comparing a thin surface film against a capillary-only control. A partially frozen column retains its liquid mesh; complete freezing returns it to the pool, and thaw recovers stored water equivalent.
