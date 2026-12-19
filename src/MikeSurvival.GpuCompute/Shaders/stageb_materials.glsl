// Historical rock conversion and slope transport. See stage-b-materials.md
// and stage-b-creep.md. All heights are meters, and column offsets are
// relative to the parent rock. The parent grain store is well mixed.

// Fraction of a sinusoidal year in the ice-segregation window.
float frostOpportunity(float meanC)
{
    vec2 range = clamp((vec2(-8.0, -3.0) - meanC) / 10.7, -1.0, 1.0);
    return (asin(range.y) - asin(range.x)) / 3.14159265359;
}

// Read a single pre-weathering terrain. Choose the steepest daylighted
// face using actual distances. Store geometry only until pass 0.
void surveyFace(uint c, int x, int z)
{
    float bed = F[FI(F_ZBED, c)], grade = 0.0, height = 0.0;
    vec2 direction = vec2(0.0);
    for (int d = 0; d < 8; ++d)
    {
        ivec2 offset = ivec2(DX8[d], DZ8[d]);
        ivec2 other = ivec2(x, z) + offset;
        if (uint(other.x) >= sp.W || uint(other.y) >= sp.H) continue;
        uint j = uint(other.y) * sp.W + uint(other.x);
        if ((U[UI(U_FLAGS, j)] & FLAG_ACTIVE_HALO) == 0u) continue;
        float distance = dist8(d);
        float drop = bed - F[FI(F_ZSURF, j)];
        if (drop <= grade * distance) continue;
        grade = drop / distance;
        height = drop - distance * (sp.cellReposeRiseMeters * sp.invDx);
        direction = vec2(offset) * (sp.dx / distance);
    }
    float spacing = 0.0;
    if (height > 0.0)
    {
        vec2 gaps = exp2(unpackHalf2x16(floatBitsToUint(F[FI(F_JOINTS, c)])));
        mat2 basis = mat2(sp.strikeCos, -sp.strikeSin, sp.strikeSin, sp.strikeCos);
        spacing = 1.0 / dot(abs(basis * direction), 1.0 / gaps);
    }
    X[XI(F_PING_A, c)] = max(height, 0.0);
    X[XI(F_PING_B, c)] = spacing;
    X[XI(F_DEPTH, c)] = grade;
}

// Integral of dH/dt = B P exp(-H/H*). Avoid losing a thin increment when
// 1+x rounds to 1. The same integral supplies exposure time for the joints.
float conversionDepth(float h, float potential, float bulk)
{
    float a = bulk * sp.invHStarWeath;
    float x = potential * a * exp(-h * sp.invHStarWeath);
    float y = 1.0 + x;
    return (y == 1.0 ? x : log(y) * (x / (y - 1.0))) / a;
}

float detachPanel(uint c, float exposed)
{
    float spacing = X[XI(F_PING_B, c)];
    if (!(spacing > 0.0)) return 0.0;
    float elevation = sp.baseAslMeters + F[FI(F_ZBED, c)];
    float meanC = -3.7 - 0.0065 * (elevation - 3750.0);
    float advance = sp.wallRetreatMeters * frostOpportunity(meanC) / frostOpportunity(-3.7);
    float distance = F[FI(F_RETREAT_PROGRESS, c)] + exposed * advance;
    float completed = floor(distance / spacing) * spacing;
    F[FI(F_RETREAT_PROGRESS, c)] = max(0.0, distance - completed);
    return completed * X[XI(F_DEPTH, c)];
}

void produceMaterial(uint c, uint flags)
{
    X[XI(F_SEDE, c)] = 0.0;
    float potential = sp.bareProduction * sqrt(F[FI(F_ERODF, c)]);
    float depleted = sp.depletionBase + sp.depletionFault * F[FI(F_ROCK_WEAKNESS, c)];
    float bulk = sp.rockSoilDensityRatio * (1.0 - depleted);
    if (potential <= 0.0 || bulk <= 0.0) return;
    float bed = F[FI(F_ZBED, c)], h = F[FI(F_HREG, c)];
    float freeHeight = X[XI(F_PING_A, c)];
    bool refined = hasColumns(flags);
    uint n = refined ? sideCount(flags) : 1u;
    uint first = refined ? firstColumn(flags) : 0u;
    float weight = 1.0 / float(n * n);
    float converted = 0.0;
    for (uint k = 0u; k < n * n; ++k)
    {
        vec2 layer = refined ? columns[first + k].xy : vec2(0.0, h);
        float room = max(0.0, (bed - sp.minBedRel) + layer.x);
        float production = min(room, conversionDepth(layer.y, potential, bulk));
        converted += weight * production;
        if (refined) columns[first + k].z = production;
    }
    float detachment = detachPanel(c, converted / potential);
    float broken = 0.0;
    for (uint k = 0u; k < n * n; ++k)
    {
        vec4 layer = refined ? columns[first + k] : vec4(0.0, h, converted, 0.0);
        float remaining = min(bed - sp.minBedRel, freeHeight) + layer.x - layer.z;
        float panel = min(detachment, max(remaining, 0.0));
        broken += weight * panel;
        if (refined)
        {
            layer.x -= layer.z + panel;
            layer.y += bulk * layer.z + sp.rockSoilDensityRatio * panel;
            layer.w += layer.z + panel;
            layer.z = 0.0;
            columns[first + k] = layer;
        }
    }
    float lowering = converted + broken;
    if (refined)
        for (uint k = 0u; k < n * n; ++k) columns[first + k].x += lowering;
    float growth = converted * bulk + broken * sp.rockSoilDensityRatio;
    if (growth > 0.0)
        F[FI(F_D50, c)] = mixGrain(h, F[FI(F_D50, c)], growth, sp.substrate);
    F[FI(F_ZBED, c)] = bed - lowering;
    F[FI(F_HREG, c)] = h + growth;
    F[FI(F_ZSURF, c)] = (bed - lowering) + (h + growth);
    recordProduction(c, converted, broken);
}

// Exchange a signed volume per parent area. The donor retains its
// composition until exhausted. Both endpoints belong to this invocation.
void transferMixture(uint a, uint b, inout float ha, inout float hb, float transfer)
{
    if (transfer == 0.0) return;
    uint donor = transfer > 0.0 ? a : b;
    uint receiver = transfer > 0.0 ? b : a;
    float size = F[FI(F_D50, donor)], other = F[FI(F_D50, receiver)];
    if (size != other)
        F[FI(F_D50, receiver)] = mixGrain(transfer > 0.0 ? hb : ha, other, abs(transfer), size);
    ha -= transfer;
    hb += transfer;
    if ((transfer > 0.0 ? ha : hb) == 0.0)
        F[FI(F_D50, donor)] = sp.substrate;
}

void publishPair(uint a, uint b, float ha, float hb)
{
    F[FI(F_HREG, a)] = ha;
    F[FI(F_HREG, b)] = hb;
    F[FI(F_ZSURF, a)] = F[FI(F_ZBED, a)] + ha;
    F[FI(F_ZSURF, b)] = F[FI(F_ZBED, b)] + hb;
}

// Intentional test seam exercised directly by StageBCreepTests via PASS_CREEP_LEGACY (pass 1).
void creepFace(uint a, uint b)
{
    float ha = F[FI(F_HREG, a)], hb = F[FI(F_HREG, b)];
    float drop = (F[FI(F_ZBED, a)] - F[FI(F_ZBED, b)]) + (ha - hb);
    float supply = drop > 0.0 ? ha : hb;
    if (drop == 0.0 || supply <= 0.0) return;
    float duration = 2.0 * sp.creepTimeRatio;
    if (pc.checkChange == 0u) duration *= 0.5;
    if (duration <= 0.0) return;
    float volume = 0.5 * (abs(drop) - relaxedDrop(abs(drop), duration, sp.dx));
    transferMixture(a, b, ha, hb, sign(drop) * min(supply, volume));
    publishPair(a, b, ha, hb);
}

// Balance potential energy and frictional work up to donor exhaustion.
// Response converts volume per parent area to relative elevation change.
float slumpVolume(float difference, float stableRise, float response, float a, float b, float inventory)
{
    float demand = 2.0 * max(abs(difference) - stableRise, 0.0) / response;
    float movable = min(demand, difference > 0.0 ? a : b);
    const float epsilon = 1.1920928955078125e-7; // 2^-23
    float tolerance = 8.0 * epsilon * (inventory + stableRise / response);
    if (movable <= tolerance) return 0.0;
    // A common binary increment representable by both stores keeps the
    // transaction conservative even after many transfers.
    float quantum = uintBitsToFloat(floatBitsToUint(inventory) & 0x7f800000u) * epsilon;
    movable = floor(movable / quantum) * quantum;
    return difference > 0.0 ? movable : -movable;
}

bool slumpWithin(uint a, uint b, float stableRise)
{
    vec2 one = columns[a].xy, two = columns[b].xy;
    float drop = (one.x - two.x) + (one.y - two.y);
    float share = slumpVolume(drop, stableRise, 2.0, one.y, two.y, one.y + two.y);
    if (share == 0.0) return false;
    columns[a].y = one.y - share;
    columns[b].y = two.y + share;
    return true;
}

bool relaxColumns(uint n, uint start, uint sweeps)
{
    bool moved = false;
    float rise = sp.cellReposeRiseMeters / float(n);
    for (uint sweep = 0u; sweep < sweeps; ++sweep)
    {
        bool changed = false;
        for (uint phase = 0u; phase < 4u; ++phase)
        {
            uint color = (phase + sweep) & 3u;
            uint stride = color < 2u ? 1u : n;
            for (uint row = 0u; row < n; ++row)
            for (uint offset = color & 1u; offset + 1u < n; offset += 2u)
            {
                uint i = start + row * (n / stride) + offset * stride;
                if (slumpWithin(i, i + stride, rise)) changed = true;
            }
        }
        if (!changed) break;
        moved = true;
    }
    return moved;
}

uint edgeColumn(uint flags, uint n, uint strip, uint strips, bool alongX, bool farSide)
{
    if (n == 1u) return 0u;
    uint row = strip * n / strips;
    uint edge = farSide ? n - 1u : 0u;
    return firstColumn(flags) + (alongX ? row * n + edge : edge * n + row);
}

// Use the actual column elevations relative to each bed. Both parent
// means change after each strip even for a mixed-resolution contact.
bool slumpAcross(uint a, uint b, uint fa, uint fb, bool alongX)
{
    uint na = resolution(fa);
    uint nb = resolution(fb);
    uint strips = max(na, nb);
    float ia = float(na * na), ib = float(nb * nb);
    float spacing = 0.5 * (1.0 / float(na) + 1.0 / float(nb));
    float response = ia + ib;
    float bedDrop = F[FI(F_ZBED, a)] - F[FI(F_ZBED, b)];
    float left = F[FI(F_HREG, a)], right = F[FI(F_HREG, b)];
    float ha = left, hb = right;
    bool changed = false;
    for (uint k = 0u; k < strips; ++k)
    {
        uint strip = (pc.checkChange & 1u) == 0u ? k : strips - 1u - k;
        uint u = edgeColumn(fa, na, strip, strips, alongX, true);
        uint v = edgeColumn(fb, nb, strip, strips, alongX, false);
        vec2 l = na == 1u ? vec2(0.0, ha) : columns[u].xy;
        vec2 r = nb == 1u ? vec2(0.0, hb) : columns[v].xy;
        float dz = bedDrop + (l.x - r.x) + (l.y - r.y);
        float share = slumpVolume(dz, sp.cellReposeRiseMeters * spacing, response, min(ha, l.y / ia), min(hb, r.y / ib), ha + hb);
        if (share == 0.0) continue;
        if (na > 1u) columns[u].y = l.y - share * ia;
        if (nb > 1u) columns[v].y = r.y + share * ib;
        transferMixture(a, b, ha, hb, share);
        changed = true;
    }
    if (!changed) return false;
    publishPair(a, b, ha, hb);
    uint kind = strips == 1u
        ? STAT_COARSE_PAIR_TRANSFERS
        : min(na, nb) == 1u
            ? STAT_COARSE_INTERFACE_TRANSFERS
            : na == nb
                ? STAT_EQUAL_RESOLUTION_TRANSFERS
                : STAT_MIXED_RESOLUTION_TRANSFERS;
    atomicAdd(S[kind], 1u);
    atomicMax(S[STAT_MAX_VOLUME_ERROR_M3], floatBitsToUint(abs((ha - left) + (hb - right)) * sp.cellArea));
    if (!(ha >= 0.0 && hb >= 0.0)) atomicOr(S[STAT_NEGATIVE_STORE_FLAGS], 1u);
    return true;
}

void reconcileColumns(uint c, uint flags, bool recordError)
{
    if (!hasColumns(flags)) return;
    uint n = sideCount(flags), start = firstColumn(flags);
    float sum = 0.0;
    for (uint k = 0u; k < n * n; ++k)
    {
        float h = columns[start + k].y;
        if (!(h >= 0.0)) atomicOr(S[STAT_NEGATIVE_STORE_FLAGS], 2u);
        sum += h;
    }
    float mean = sum / float(n * n), target = F[FI(F_HREG, c)];
    if (recordError)
        atomicMax(S[STAT_MAX_PARENT_ERROR_METERS], floatBitsToUint(abs(mean - target)));
    if (mean == target) return;
    for (uint k = 0u; k < n * n; ++k)
    {
        float old = columns[start + k].y;
        columns[start + k].y = mean > target ? old * (target / mean) : old + (target - mean);
    }
}

void materialPass(uint pass, uint c, int x, int z, bool inside)
{
    if (!inside) return;
    uint flags = U[UI(U_FLAGS, c)];
    if ((flags & FLAG_IN_BASIN) == 0u) return;
    if (pass == PASS_SURVEY_FREE_FACE) { surveyFace(c, x, z); return; }
    if (pass == PASS_PRODUCE_MATERIAL) { produceMaterial(c, flags); return; }
    if (pass == PASS_RECONCILE_COLUMNS) { reconcileColumns(c, flags, pc.checkChange != 0u); return; }
    // Intentional test seam: PASS_CREEP_LEGACY (pass 1) exercised by StageBCreepTests.
    bool alongX = pc.ping < 2u;
    uint position = uint(alongX ? x : z);
    if ((position & 1u) != (pc.ping & 1u) || position + 1u >= (alongX ? sp.W : sp.H)) return;
    uint neighbor = c + (alongX ? 1u : sp.W);
    uint other = U[UI(U_FLAGS, neighbor)];
    if ((other & FLAG_IN_BASIN) == 0u) return;
    creepFace(c, neighbor);
}

// During frictional equilibration the hydraulic route and two temporary
// fields hold a unique, double-buffered work list. A changed parent can
// affect its own east/south faces and the west/north anchors.
void wakeAnchor(uint c)
{
    if ((U[UI(U_FLAGS, c)] & FLAG_IN_BASIN) == 0u) return;
    uint epoch = pc.checkChange;
    if (atomicExchange(U[UI(U_ROUTE, c)], epoch) == epoch) return;
    uint write = epoch & 1u;
    uint index = atomicAdd(S[write], 1u);
    X[write * sp.total + index] = uintBitsToFloat(c);
}

void wakeNeighbors(uint c)
{
    wakeAnchor(c);
    if (c % sp.W != 0u) wakeAnchor(c - 1u);
    if (c >= sp.W) wakeAnchor(c - sp.W);
}

void prepareRelax()
{
    if ((gl_WorkGroupID.x | gl_WorkGroupID.y | gl_WorkGroupID.z | gl_LocalInvocationIndex) != 0u) return;
    uint write = pc.checkChange & 1u;
    uint count = S[write ^ 1u];
    S[write] = 0u;
    uint cmd = commandWordOffset();
    if (cmd + 3u <= uint(S.length()))
    {
        S[cmd] = count == 0u ? 0u : min(65535u, ((count - 1u) >> 8u) + 1u);
        S[cmd + 1u] = 1u;
        S[cmd + 2u] = 1u;
    }
}

void relaxActive()
{
    uint read = (pc.checkChange - 1u) & 1u;
    uint count = S[read];
    for (uint k = gl_WorkGroupID.x * 256u + gl_LocalInvocationIndex;
        k < count; k += gl_NumWorkGroups.x * 256u)
    {
        uint c = floatBitsToUint(X[read * sp.total + k]);
        uint flags = U[UI(U_FLAGS, c)];
        if (pc.ping == 4u)
        {
            if (!hasColumns(flags)) continue;
            uint n = sideCount(flags), start = firstColumn(flags);
            if (relaxColumns(n, start, n))
            {
                reconcileColumns(c, flags, true);
                wakeNeighbors(c);
            }
            continue;
        }
        bool alongX = pc.ping < 2u;
        uint axis = alongX ? c % sp.W : c / sp.W;
        if ((axis & 1u) != (pc.ping & 1u) || axis + 1u >= (alongX ? sp.W : sp.H)) continue;
        uint other = c + (alongX ? 1u : sp.W);
        uint otherFlags = U[UI(U_FLAGS, other)];
        if ((otherFlags & FLAG_IN_BASIN) != 0u && slumpAcross(c, other, flags, otherFlags, alongX))
        {
            // Pairs in this checkerboard color are disjoint, so reconciling both endpoints is race-free.
            reconcileColumns(c, flags, true);
            reconcileColumns(other, otherFlags, true);
            wakeNeighbors(c);
            wakeNeighbors(other);
        }
    }
}
