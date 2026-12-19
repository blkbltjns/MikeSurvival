# Stage B soil creep

A 2 m parent stores mean bedrock elevation $z_{\text{bed}}$ and mobile thickness $h_{\text{soil}}$. Each resolved 4×4 or 8×8 patch also stores a bedrock offset and cover thickness per column. Use each column as a control volume for creep; an unrefined parent is one column. Surface elevation is $z = z_{\text{bed}} + h_{\text{soil}}$. Creep transfers mobile material through shared cardinal faces within one drainage unit, with no cross-divide flux. Each transfer carries the donor's grain mixture into the recipient at the common dry bulk density. The two conserved stores are mobile volume and its logarithmic grain-size moment. [Soil production and mechanical release](stage-b-materials.md) generate material. Fluvial transport and gravitational slumping redistribute it.

## Subcritical law

Use the slope-normal component on each grid face [D] in the [Roering, Kirchner & Dietrich (1999) law](https://geomorphology.sese.asu.edu/Papers/Roering_etal_NonlinearTransportHillslopes_1999.pdf). For a pair of equal-area cells, let $d$ be the positive surface height difference, $L$ be the cell spacing, and $D_{\text{diff}}$ be the face mean of the two local diffusivities in m²/yr. Write $c = 1.25\,L$. The critical grade $S_c = 1.25$ and diffusivity `0.0032 m²/yr` transfer the Oregon Coast Range fit [D]. A uniform coefficient represents the mixed mobile material without assigning permanent mobility from its initial aspect. For $d < c$, the downhill flux per unit width is $D_{\text{diff}}\,(d/L) / (1 - (d/c)^2)$. This component-wise discretization is an approximation for oblique gradients.

An equal transfer of mobile thickness from the upper cell into the lower cell reduces $d$ at twice the one-sided rate. With fixed bedrock and local diffusivities during the face operation, integration gives

    d' = −2 D_diff d / (L² (1 − (d/c)²))
    u = log(d_start / d_end)
    u − (d_start/c)² (1 − exp(−2u))/2 = 2 D_diff Δt / L².

The left side is monotone on $u \ge 0$. Newton iteration from the analytic upper bound, the right side plus $(d_{\text{start}}/c)^2 / 2$, approaches the positive root from above. The transfer is half the surface-drop decrease, limited solely by available mobile cover. A bare donor cannot erode by creep.

The constitutive relation is singular at critical slope. For $d \ge c$, take the fast-relaxation limit [D] by transporting $(d - c)/2$ first, subject to the same inventory. Integrate the remaining motion from the critical slope for positive elapsed time. If inventory runs out the exposed bedrock can remain steeper. This avoids evaluating the law on its nonphysical negative branch. The separate 33° talus exchange after sediment deposition also acts on resolved columns.

## Integration over the basin

Divide the fluvial intervals uniformly among ten 1,000-year weathering periods. Start each weathering period with the exposure survey and subsequent production. The clast ledger reads new mechanical supply only on that same interval. An equal-interval experiment must use a positive integral number of hydraulic updates per weathering period. For a frequency sweep at fixed creep duration choose total interval counts that also divide 2,400 evenly.

### Gravity after fluvial transport

A gravity event lasts much less than the geological update [D]. Let $A$ and $B$ be the actual areas of the contacting columns, $L$ the mean of their widths, $d$ the difference between the two rock-plus-cover elevations, and $R_{\text{inv}} = 1/A + 1/B$. Use column offsets from each parent bed directly. A moving layer slides down a granular contact with Coulomb friction $\tan(33^\circ)$ [D]. A volume $V$ loses gravitational potential energy $\rho g (V |d| - R_{\text{inv}} V^2 / 2)$ as the two levels change. Friction dissipates $\rho g V L \tan(33^\circ)$. With no other dissipative term before stopping [D], equating these gives the first positive resting volume

    V = 2 (|d| − L tan(33°)) / R_inv.

If there is no positive root the contact is stable. Exhaustion of the donor ends the slide earlier, with any remaining kinetic energy dissipated on impact [D]. A bare cliff can remain steep. Inertia can temporarily invert a face, with subsequent motion only if the opposite friction threshold is exceeded. Every positive transfer decreases potential by at least the work of friction, so a sequence cannot return to an identical state. This local work law models granular redistribution. Individual landslide trajectories remain unresolved. The contact order, assumed friction, and well-mixed grain population are uncertainties [D].

The parent area is the unit of volume in the GPU exchange. The response in these units is $n^2 + m^2$ for $n$ and $m$ subdivisions per side. Process every strip of the finer edge, updating actual heights and parent means together. Gravity within a parent preserves the mixed grain population. Reconcile any difference between the column mean and parent cover after creep and before gravity. Scale down existing cover on removal and distribute new cover uniformly on addition.

Visit four independent world-aligned face sets, rotating the starting set and alternating the strip direction. Repeat internal and external contacts until none has a representable movable volume above the arithmetic uncertainty. Both sides of each exchange use the same volume rounded down to a shared binary increment at the combined inventory. The contact tolerance is eight float32 rounding steps times the two stores plus the equivalent volume of one stable rise, accounting for rounding in the height difference, response, demand, and two updates [D]. It does not set a physical slope or soil-depth limit. An empty GPU work list signals convergence. Every changed parent schedules itself, its two other incident face owners, and its own refined contacts. A batch of sweeps amortizes synchronization and does not bound the number of sweeps. The hydraulic route and two temporary planes are reused after sediment routing and rebuilt for the next flow step.

### Creep on resolved contacts

Use the same face law on the represented mobile mantle, including the submeter alluvium [D]. The hillslope calibration does not independently constrain wet-channel diffusivity at this scale. Hold rock fixed throughout creep. A 2 m parent has width $W$. Let $n$ and $m$ be the two numbers of columns per side with $n \le m$. Each coarse edge column contacts $m/n$ fine columns. Split its footprint into $m/n$ equal strips for the face solve [D]. A strip and its fine neighbor have areas $W^2/(nm)$ and $W^2/m^2$, shared width $W/m$, and normal center spacing $L = W(1/n + 1/m)/2$. Use volume divided by $W^2$ as transfer $q$ in meters, positive toward the finer side.

For each aligned contact the two thickness changes are $-nm\,q$ and $+m^2\,q$. Integrate the face law above with critical drop $1.25\,L$ and right side $2 D_{\text{diff}}\,nm\,\Delta t / W^2$. If the signed initial normal drop is $g$ and the remaining magnitude is $e$, the requested signed transfer is

    c = sign(g) (|g| − e) / R_step
    R_step = m (n + m).

Available stock restricts $c$ to $[-h_{\text{fine}}/m^2,\, h_{\text{coarse}}/(nm)]$. Each coarse strip owns a disjoint fraction of the coarse stock. Average its updated strips back to a single coarse thickness. Equal widths give the ordinary two-column evolution. A strip projection discards subcolumn variation and introduces a time discretization error on mixed contacts [D].

For unequal widths the centers differ in both coordinate directions. Apply a [nonorthogonal diffusion correction](https://arxiv.org/abs/1806.09180). For the fine strips under each coarse column let $d_i = z_{\text{coarse}} - z_{\text{fine},i}$ and $f_i$ be the strip index centered on zero. Remove the least-squares tangential gradient [D] before applying the normal law:

    s = Σ fᵢ dᵢ / Σ fᵢ²
    gᵢ = dᵢ − s fᵢ

This gives the exact normal drop on an affine surface. A higher fine center can receive downhill transport from the coarse strip at the same transverse position. A group limiter [D] also enforces nonincreasing potential for the stored means. In units of $\rho g W^2$ the potential change is

    ΔE = −Σ dᵢ qᵢ + (n²(Σ qᵢ)² + m² Σ qᵢ²)/2
       ≤ −Σ dᵢ qᵢ + R_step Σ qᵢ²/2.

The bound uses $(\sum q_i)^2 \le (m/n) \sum q_i^2$. Require $B_{\text{lim}}(q) = \sum q_i(R_{\text{step}}\,q_i - d_i) \le 0$. Accept the requested vector $c$ when it satisfies this bound. Otherwise form $b$ by setting opposing components $c_i d_i \le 0$ to zero and reducing each remaining magnitude to at most $|d_i|/R_{\text{step}}$. Use

    α = −B_lim(b) / (B_lim(c) − B_lim(b))
    q = (1 − α) b + α c.

Convexity of $B_{\text{lim}}$ and of each inventory interval proves both bounds. The limiter acts on the whole contact group and can restrict individual strip transfers on irregular or supply-limited beds. It provides a group energy inequality, with no maximum principle for individual, transversely displaced centers.

Grain size represents the entire parent mixture [D]. Exchange across a parent boundary uses both pre-sweep donor sizes and independent outgoing inventories. Mix incoming volumes with the retained material in log diameter only after all strips on the face have transferred. Use the substrate size for an exhausted parent. Internal transfers conserve parent cover and leave its mixture unchanged.

### Creep stepping

Four disjoint face sets use even and odd world-grid coordinates along each axis. A refined parent adds four disjoint internal sets by local column parity and axis. Visit the internal sets followed by the external sets. A symmetric [Strang composition](https://doi.org/10.1137/0705041) visits all but the last set for half the substep, the last set for a full substep, and the earlier sets in reverse for half a substep. Each face evolves for one full substep. Cycle each block's starting set to distribute splitting error [D]. Exhaustion, projection, and singular grades limit the accuracy of this composition.

Use at least 2,400 creep substeps over 10,000 years [D]. The ceiling of 2,400 divided by the number of fluvial intervals gives 80 substeps per interval at 30 intervals. A substep spans at most 4⅙ years. For a pair of 0.25 m columns the small-grade relaxation time $L^2/(2 D_{\text{diff}})$ is 9.77 years. Finer time integration limits splitting error without changing the hydraulic or production schedule. Incision, weathering, and sediment delivery retain their separate interval sensitivities.

The GPU maps each 16-column block to a packed parent and local block number before the first internal sweep. Store up to four words per packed parent in temporary planes 5 through 8. Read the exposure survey before reuse, preserve the pending clast plane, and rebuild the hydraulic work planes before use. Internal passes process eight blocks per workgroup. External passes process the active basin tiles. The [watershed checkpoint](watershed-cache.md) version includes the geological model that supplies its starting bed.
