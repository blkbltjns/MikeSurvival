using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Unified bilinear and refined-bed sampler over paged Stage B L3 containers,
/// supporting both solving and strictly non-solving queries.
/// </summary>
internal sealed class StageBTerrainSampler
{
    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;

    private readonly StageBCoverageManager _owner;
    private readonly StageBPageCache _cache;
    private readonly Meter _valleyDatumAslMeters;

    internal StageBTerrainSampler(
        StageBCoverageManager owner,
        StageBPageCache cache,
        Meter valleyDatumAslMeters)
    {
        _owner = owner;
        _cache = cache;
        _valleyDatumAslMeters = valleyDatumAslMeters;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolveBilinearStencilCore(
        Meter xMeters,
        Meter zMeters,
        bool allowSolve,
        out StageBL3Container c00, out int i00,
        out StageBL3Container c10, out int i10,
        out StageBL3Container c01, out int i01,
        out StageBL3Container c11, out int i11,
        out Fraction tx, out Fraction tz,
        out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11)
    {
        Fraction fx = xMeters / WorldGrid.L0Meters;
        Fraction fz = zMeters / WorldGrid.L0Meters;
        long gx0 = fx.FloorToLong();
        long gz0 = fz.FloorToLong();
        tx = ((xMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gx0)) / WorldGrid.L0Meters).Limit01();
        tz = ((zMeters - WorldGrid.CoordCenterMeters(WorldGridLevel.L0, gz0)) / WorldGrid.L0Meters).Limit01();

        Fraction invTx = F1 - tx;
        Fraction invTz = F1 - tz;
        w00 = invTx * invTz;
        w10 = tx * invTz;
        w01 = invTx * tz;
        w11 = tx * tz;

        long l3x0 = WorldGrid.ParentCoord(gx0, 3);
        int lx0 = WorldGrid.LocalChildIndex(gx0, 3);
        long l3z0 = WorldGrid.ParentCoord(gz0, 3);
        int lz0 = WorldGrid.LocalChildIndex(gz0, 3);

        // Fast path (~92.7% of cells): all 4 bilinear corners live inside the SAME L3 container (1 lookup).
        if (lx0 < StageBL3Container.SideL0 - 1 && lz0 < StageBL3Container.SideL0 - 1)
        {
            StageBL3Container cont;
            if (allowSolve)
            {
                cont = _owner.GetOrSolveL3Container(l3x0, l3z0);
            }
            else if (!_cache.TryReadPage((l3x0, l3z0), out cont))
            {
                c00 = c10 = c01 = c11 = null!;
                i00 = i10 = i01 = i11 = 0;
                return false;
            }

            c00 = cont;
            c10 = cont;
            c01 = cont;
            c11 = cont;
            i00 = lz0 * StageBL3Container.SideL0 + lx0;
            i10 = i00 + 1;
            i01 = i00 + StageBL3Container.SideL0;
            i11 = i01 + 1;
            return true;
        }

        // Border path (~7.3% of cells): stencil crosses an L3 (54 m) border along X, Z, or both.
        long ownL3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long ownL3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        StageBL3Container ownCont;
        if (allowSolve)
        {
            ownCont = _owner.GetOrSolveL3Container(ownL3x, ownL3z);
        }
        else if (!_cache.TryReadPage((ownL3x, ownL3z), out ownCont))
        {
            c00 = c10 = c01 = c11 = null!;
            i00 = i10 = i01 = i11 = 0;
            return false;
        }

        long l3x1 = lx0 < StageBL3Container.SideL0 - 1 ? l3x0 : l3x0 + 1L;
        int lx1 = lx0 < StageBL3Container.SideL0 - 1 ? lx0 + 1 : 0;
        long l3z1 = lz0 < StageBL3Container.SideL0 - 1 ? l3z0 : l3z0 + 1L;
        int lz1 = lz0 < StageBL3Container.SideL0 - 1 ? lz0 + 1 : 0;

        bool complete = true;
        if (w00 > F0) complete &= TryResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, allowSolve, out c00, out i00);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z0, lx0, lz0, out c00, out i00);

        if (w10 > F0) complete &= TryResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, allowSolve, out c10, out i10);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z0, lx1, lz0, out c10, out i10);

        if (w01 > F0) complete &= TryResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, allowSolve, out c01, out i01);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x0, l3z1, lx0, lz1, out c01, out i01);

        if (w11 > F0) complete &= TryResolveBorderCorner(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, allowSolve, out c11, out i11);
        else ClampCornerToOwn(ownCont, ownL3x, ownL3z, l3x1, l3z1, lx1, lz1, out c11, out i11);

        return complete;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClampCornerToOwn(
        StageBL3Container ownCont,
        long ownL3x,
        long ownL3z,
        long cornerL3x,
        long cornerL3z,
        int cornerLx,
        int cornerLz,
        out StageBL3Container cont,
        out int localIdx)
    {
        int clampedLx = cornerL3x < ownL3x ? 0 : (cornerL3x > ownL3x ? StageBL3Container.SideL0 - 1 : cornerLx);
        int clampedLz = cornerL3z < ownL3z ? 0 : (cornerL3z > ownL3z ? StageBL3Container.SideL0 - 1 : cornerLz);
        cont = ownCont;
        localIdx = clampedLz * StageBL3Container.SideL0 + clampedLx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolveBorderCorner(
        StageBL3Container ownCont,
        long ownL3x,
        long ownL3z,
        long cornerL3x,
        long cornerL3z,
        int cornerLx,
        int cornerLz,
        bool allowSolve,
        out StageBL3Container cont,
        out int localIdx)
    {
        if (cornerL3x == ownL3x && cornerL3z == ownL3z)
        {
            cont = ownCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return true;
        }

        if (allowSolve)
        {
            cont = _owner.GetOrSolveL3Container(cornerL3x, cornerL3z);
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return true;
        }

        if (_cache.TryReadPage((cornerL3x, cornerL3z), out StageBL3Container nbCont))
        {
            cont = nbCont;
            localIdx = cornerLz * StageBL3Container.SideL0 + cornerLx;
            return true;
        }

        cont = ownCont;
        localIdx = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Meter SampleElevationLocalMeters(Meter xMeters, Meter zMeters)
    {
        TryResolveBilinearStencilCore(
            xMeters, zMeters, allowSolve: true,
            out StageBL3Container c00, out int i00,
            out StageBL3Container c10, out int i10,
            out StageBL3Container c01, out int i01,
            out StageBL3Container c11, out int i11,
            out Fraction tx, out Fraction tz,
            out _, out _, out _, out _);

        RefinedBedStencil stencil = RefinedBed.CreateStencil(
            c00, i00, c10, i10, c01, i01, c11, i11, tx, tz);
        return stencil.SampleSurface(
            c00.SurfaceElevLocalMeters[i00],
            c10.SurfaceElevLocalMeters[i10],
            c01.SurfaceElevLocalMeters[i01],
            c11.SurfaceElevLocalMeters[i11],
            -_valleyDatumAslMeters);
    }

    internal LocalFluvialSample SampleAt(Meter xMeters, Meter zMeters, bool includeGeology)
    {
        TryResolveBilinearStencilCore(
            xMeters, zMeters, allowSolve: true,
            out StageBL3Container c00, out int i00,
            out StageBL3Container c10, out int i10,
            out StageBL3Container c01, out int i01,
            out StageBL3Container c11, out int i11,
            out Fraction tx, out Fraction tz,
            out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11);

        return EvaluateSampleFromStencil(
            c00, i00, c10, i10, c01, i01, c11, i11,
            tx, tz, w00, w10, w01, w11,
            includeGeology);
    }

    internal bool TrySampleSolvedAt(
        Meter xMeters,
        Meter zMeters,
        bool includeGeology,
        out LocalFluvialSample sample)
    {
        if (!TryResolveBilinearStencilCore(
                xMeters, zMeters, allowSolve: false,
                out StageBL3Container c00, out int i00,
                out StageBL3Container c10, out int i10,
                out StageBL3Container c01, out int i01,
                out StageBL3Container c11, out int i11,
                out Fraction tx, out Fraction tz,
                out Fraction w00, out Fraction w10, out Fraction w01, out Fraction w11))
        {
            sample = default;
            return false;
        }

        sample = EvaluateSampleFromStencil(
            c00, i00, c10, i10, c01, i01, c11, i11,
            tx, tz, w00, w10, w01, w11,
            includeGeology);
        return true;
    }

    internal void SampleGeologyState(
        Meter xMeters,
        Meter zMeters,
        out Meter regolithDepthMeters,
        out Meter bedrockElevLocalMeters,
        out Meter baseGrainD50Meters,
        out Fraction bedrockErodibilityFactor,
        out Fraction fractureWeaknessFrac)
    {
        LocalFluvialSample sample = SampleAt(xMeters, zMeters, includeGeology: true);
        regolithDepthMeters = sample.RegolithDepthMeters;
        bedrockElevLocalMeters = sample.BedrockElevMeters;
        baseGrainD50Meters = sample.BaseGrainD50Meters;
        bedrockErodibilityFactor = sample.BedrockErodibilityFactor;
        fractureWeaknessFrac = sample.FractureWeaknessFrac;
    }

    private LocalFluvialSample EvaluateSampleFromStencil(
        StageBL3Container c00, int i00,
        StageBL3Container c10, int i10,
        StageBL3Container c01, int i01,
        StageBL3Container c11, int i11,
        Fraction tx, Fraction tz,
        Fraction w00, Fraction w10, Fraction w01, Fraction w11,
        bool includeGeology)
    {
        RefinedBedStencil stencil = RefinedBed.CreateStencil(
            c00, i00, c10, i10, c01, i01, c11, i11, tx, tz);
        Meter minLocalSeaLevel = -_valleyDatumAslMeters;
        Meter zSurf = stencil.SampleSurface(
            c00.SurfaceElevLocalMeters[i00],
            c10.SurfaceElevLocalMeters[i10],
            c01.SurfaceElevLocalMeters[i01],
            c11.SurfaceElevLocalMeters[i11],
            minLocalSeaLevel);

        Meter reg = Meter.Zero;
        Meter bed = Meter.Max(minLocalSeaLevel, zSurf);
        Meter d50 = StageBPhysicsConstants.MinD50Meters;
        Fraction erod = F1;
        Fraction fracW = F0;
        if (includeGeology)
        {
            reg = stencil.SampleRegolith(
                c00.RegolithDepthMeters[i00],
                c10.RegolithDepthMeters[i10],
                c01.RegolithDepthMeters[i01],
                c11.RegolithDepthMeters[i11]);
            bed = Meter.Max(minLocalSeaLevel, zSurf - reg);
            Meter blendedD50 = c00.GrainD50Meters[i00] * w00
                             + c10.GrainD50Meters[i10] * w10
                             + c01.GrainD50Meters[i01] * w01
                             + c11.GrainD50Meters[i11] * w11;
            d50 = Meter.Max(StageBPhysicsConstants.MinD50Meters, blendedD50);
            erod = Fraction.Max(F0,
                c00.BedrockErodibilityFactor[i00] * w00
              + c10.BedrockErodibilityFactor[i10] * w10
              + c01.BedrockErodibilityFactor[i01] * w01
              + c11.BedrockErodibilityFactor[i11] * w11);
            fracW = (c00.FractureWeaknessFrac[i00] * w00
                   + c10.FractureWeaknessFrac[i10] * w10
                   + c01.FractureWeaknessFrac[i01] * w01
                   + c11.FractureWeaknessFrac[i11] * w11).Limit01();
        }

        Meter carve = stencil.SampleBedCarve(
            c00.BedCarveMeters[i00],
            c10.BedCarveMeters[i10],
            c01.BedCarveMeters[i01],
            c11.BedCarveMeters[i11]);
        return new LocalFluvialSample(zSurf, reg, bed, carve, d50, erod, fracW);
    }
}
