# Stage B soil creep

Each 2 m parent stores bedrock elevation b and mobile thickness h. Surface elevation is z = b + h. Creep transfers mobile material through shared cardinal faces within one drainage unit, with no cross-divide flux. Each transfer carries the donor's grain mixture into the recipient at the common dry bulk density. The two conserved stores are mobile volume and its logarithmic grain-size moment. [Soil production and mechanical release](stage-b-materials.md) generate material. Fluvial transport and gravitational slumping redistribute it.

## Subcritical law

Use the slope-normal component on each grid face [D] in the [Roering, Kirchner & Dietrich (1999) law](https://geomorphology.sese.asu.edu/Papers/Roering_etal_NonlinearTransportHillslopes_1999.pdf). For a pair of equal area cells, let d be the positive surface height difference, L be the cell spacing and D the face mean of the two local diffusivities in m²/yr. Write c = 1.25 L. The critical grade 1.25 and diffusivity 0.0032 m²/yr transfer the Oregon Coast Range fit [D]. A uniform coefficient represents the mixed mobile material without assigning permanent mobility from its initial aspect. For d < c, the downhill flux per unit width is D (d/L) / (1 − (d/c)²). This component-wise discretization is an approximation for oblique gradients.

An equal transfer of mobile thickness from the upper cell into the lower cell reduces d at twice the one-sided rate. With fixed bedrock and local diffusivities during the face operation, integration gives

    d' = −2D d / (L² (1 − (d/c)²))
    u = log(d_start / d_end)
    u − (d_start/c)² (1 − exp(−2u))/2 = 2D Δt/L².

The left side is monotone on u ≥ 0. Newton iteration from the analytic upper bound, the right side plus (d_start/c)²/2, approaches the positive root from above. The transfer is half the surface-drop decrease, limited solely by available mobile cover. A bare donor cannot erode by creep.

The constitutive relation is singular at critical slope. For d ≥ c, take the fast-relaxation limit [D] by transporting (d − c)/2 first, subject to the same inventory. Integrate the remaining motion from the critical slope for positive elapsed time. If inventory runs out the exposed bedrock can remain steeper. This avoids evaluating the law on its nonphysical negative branch. The separate 33° talus exchange after sediment deposition also acts on resolved columns.

## Integration over the basin

Divide the fluvial intervals uniformly among ten 1,000-year weathering periods. Start each weathering period with the exposure survey and subsequent production. The clast ledger reads new mechanical supply only on that same interval. An equal-interval experiment must use a positive integral number of hydraulic updates per weathering period. For a frequency sweep at fixed creep duration choose total interval counts that also divide 600 evenly.

### Gravity after fluvial transport

A gravity event lasts much less than the geological update [D]. Let A and B be the actual areas of the contacting columns, L the mean of their widths, d the difference between the two rock-plus-cover elevations and R = 1/A + 1/B. Use column offsets from each parent bed directly. A moving layer slides down a granular contact with Coulomb friction tan(33°) [D]. A volume V loses gravitational potential energy ρg(V |d| − R V²/2) as the two levels change. Friction dissipates ρgV L tan(33°). With no other dissipative term before stopping [D], equating these gives the first positive resting volume

    V = 2 (|d| − L tan(33°)) / R.

If there is no positive root the contact is stable. Exhaustion of the donor ends the slide earlier, with any remaining kinetic energy dissipated on impact [D]. A bare cliff can remain steep. Inertia can temporarily invert a face, with subsequent motion only if the opposite friction threshold is exceeded. Every positive transfer decreases potential by at least the work of friction, so a sequence cannot return to an identical state. This local work law models granular redistribution. Individual landslide trajectories remain unresolved. The contact order, assumed friction and well-mixed grain population are uncertainties [D].

The parent area is the unit of volume in the GPU exchange. The response in these units is n² + m² for n and m subdivisions per side. Process every strip of the finer edge, updating actual heights and parent means together. Gravity within a parent preserves the mixed grain population. When processes outside gravity change a parent inventory, scale down existing cover on removal and distribute new cover uniformly on addition.

Visit four independent world-aligned face sets, rotating the starting set and alternating the strip direction. Repeat internal and external contacts until none has a representable movable volume above the arithmetic uncertainty. Both sides of each exchange use the same volume rounded down to a shared binary increment at the combined inventory. The contact tolerance is eight binary32 epsilons times the two stores plus the equivalent volume of one stable rise, accounting for rounding in the height difference, response, demand and two updates [D]. It does not set a physical slope or soil-depth limit. An empty GPU work list signals convergence. Every changed parent schedules itself, its two other incident face owners and its own refined contacts. A batch of sweeps amortizes synchronization and does not bound the number of sweeps. The hydraulic route and two temporary planes are reused after sediment routing and rebuilt for the next flow step.

### Creep stepping

Four disjoint face sets use even and odd world-grid coordinates along each axis. A symmetric [Strang composition](https://doi.org/10.1137/0705041) uses three half-duration passes, a full-duration fourth pass and the first three in reverse for half duration. Each face evolves for one full substep in total. Cycle the starting face set to distribute splitting error [D]. Each exchange conserves mobile mass and reduces the surface difference without reversing it. The coupled process still needs convergence checks, especially when cover is exhausted. Substeps resolve the 10,000 yr exposure in equal intervals [D] while retaining the prescribed erosion and weathering schedules. Use at least 600 creep substeps per 10,000 years [D]. The ceiling of 600 divided by the number of fluvial steps gives the number per fluvial interval, with 20 substeps for 30 intervals. A substep lasts at most 16⅔ years. This is an accuracy choice for splitting, independent of pair stability.
