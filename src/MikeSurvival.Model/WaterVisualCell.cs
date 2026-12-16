using System;
using System.Buffers;

namespace MikeSurvival.Model;

/// <summary>One equal-area half-metre column in an immutable display publication.</summary>
public readonly struct WaterControlSample
{
    public bool Available { get; }
    public bool HasRefinedBed { get; }
    public Meter BedAslMeters { get; }
    public Meter MeanDepthMeters { get; }
    public SpeedMps VelXMps { get; }
    public SpeedMps VelZMps { get; }

    public WaterControlSample(Meter bedAslMeters, Meter meanDepthMeters, SpeedMps velXMps, SpeedMps velZMps,
        bool hasRefinedBed = false)
    {
        Available = true;
        HasRefinedBed = hasRefinedBed;
        BedAslMeters = bedAslMeters;
        MeanDepthMeters = meanDepthMeters;
        VelXMps = velXMps;
        VelZMps = velZMps;
    }
}

/// <summary>Read a row-major square of half-metre controls from the given outer corner.</summary>
public delegate void WaterControlReader(Meter westMeters, Meter northMeters, int side, Span<WaterControlSample> output);

/// <summary>
/// Capture one publication for a read-only focus update. A subsequent solid edit
/// invalidates requests overlapping that basin. All their samples become unavailable.
/// </summary>
public interface IWaterControlSource
{
    WaterControlReader CaptureWaterControls();
}

/// <summary>
/// Display planes over one half-metre square. Rises span the full width. The center
/// stage is local to the valley datum. Interpolate signed depth before wet/dry clipping.
/// </summary>
public readonly struct WaterVisualCell
{
    public bool HasRefinedBed { get; }
    public Meter CenterStageMeters { get; }
    public Meter StageRiseXMeters { get; }
    public Meter StageRiseZMeters { get; }
    public Meter CenterSignedDepthMeters { get; }
    public Meter DepthRiseXMeters { get; }
    public Meter DepthRiseZMeters { get; }
    public Meter MeanDepthMeters { get; }
    public SpeedMps VelXMps { get; }
    public SpeedMps VelZMps { get; }

    private WaterVisualCell(in WaterControlSample sample, Meter datumAslMeters, in Equilibrium eq, Meter sx, Meter sz)
    {
        HasRefinedBed = sample.HasRefinedBed;
        MeanDepthMeters = sample.MeanDepthMeters;
        VelXMps = sample.VelXMps;
        VelZMps = sample.VelZMps;
        StageRiseXMeters = sx;
        StageRiseZMeters = sz;
        DepthRiseXMeters = sx - eq.BedRiseXMeters;
        DepthRiseZMeters = sz - eq.BedRiseZMeters;
        CenterSignedDepthMeters = InvertStorage(MeanDepthMeters, DepthRiseXMeters, DepthRiseZMeters);
        CenterStageMeters = sample.BedAslMeters - datumAslMeters + CenterSignedDepthMeters;
    }

    private readonly struct Equilibrium
    {
        public Meter BedRiseXMeters { get; }
        public Meter BedRiseZMeters { get; }
        public Meter StageAslMeters { get; }

        public Equilibrium(in WaterControlSample sample, Meter bx, Meter bz)
        {
            BedRiseXMeters = bx;
            BedRiseZMeters = bz;
            StageAslMeters = sample.BedAslMeters + InvertStorage(sample.MeanDepthMeters, bx, bz);
        }
    }

    private static Meter Minmod(Meter left, Meter center, Meter right)
    {
        Meter a = center - left, b = right - center;
        if ((a.Meters() > Fraction.Zero) != (b.Meters() > Fraction.Zero)) return Meter.Zero;
        return a.Meters().Abs() < b.Meters().Abs() ? a : b;
    }

    private static Meter BedRise(in WaterControlSample l, in WaterControlSample c, in WaterControlSample r)
        => l.Available && r.Available ? Minmod(l.BedAslMeters, c.BedAslMeters, r.BedAslMeters) : Meter.Zero;

    private static Meter StageRise(in WaterControlSample l, in WaterControlSample r,
        in Equilibrium a, in Equilibrium b, in Equilibrium c)
        => l.MeanDepthMeters.Meters() > Fraction.Zero && r.MeanDepthMeters.Meters() > Fraction.Zero
            ? Minmod(a.StageAslMeters, b.StageAslMeters, c.StageAslMeters) : Meter.Zero;

    // Invert the integral of positive signed depth over a square. Divide heights by
    // the larger directional rise, so the integration domain has rises 1 and r.
    internal static Meter InvertStorage(Meter meanDepthMeters, Meter riseXMeters, Meter riseZMeters)
    {
        Meter major = riseXMeters.Abs(), minor = riseZMeters.Abs();
        if (major.Meters() < minor.Meters()) (major, minor) = (minor, major);
        if (meanDepthMeters.Meters() * Fraction.Of(2) >= (major + minor).Meters()) return meanDepthMeters;
        Fraction r = minor / major, h = meanDepthMeters / major;
        Fraction half = Fraction.Of(0.5), six = Fraction.Of(6);
        Fraction edge = half * (Fraction.One + r);
        Fraction triangle = r*r / six;
        if (h <= triangle)
            return major * ((six*r*h).Pow(Fraction.One / Fraction.Of(3)) - edge);
        if (h <= half * (Fraction.One-r) + triangle)
            return major * ((h+h - triangle*half).Sqrt() - half);

        // One dry corner. The residual derivative is in [1/2,1] on [0,r].
        // Newton from r reaches binary64 precision within six iterations.
        Fraction q = r;
        for (int k=0; k<6; ++k)
        {
            Fraction curvature = q*q/(six*r);
            Fraction correction = (q*(Fraction.One-curvature) - (edge-h)) /
                                  (Fraction.One - Fraction.Of(3)*curvature);
            if (correction == Fraction.Zero) break;
            q -= correction;
        }
        return major * (edge-q);
    }

    internal static WaterVisualCell[] Project(WaterControlReader read, Meter westMeters, Meter northMeters,
        Meter datumAslMeters, out int wet)
    {
        const int n = DynamicWaterField.VisualCellsSide;
        var output = new WaterVisualCell[n*n];
        Meter halo = DynamicWaterField.CellSizeMeters * Fraction.Of(2);
        ProjectRegion(read,westMeters-halo,northMeters-halo,datumAslMeters,n,output);
        wet = 0;
        for (int z=1; z<n-1; ++z)
        for (int x=1; x<n-1; ++x)
            if (output[z*n+x].MeanDepthMeters.Meters() > Fraction.Zero) ++wet;
        return output;
    }

    /// <summary>
    /// Project a square from the same publication as the water mesh. The first
    /// center is 0.25 m east and south of the outer corner. All side² entries
    /// are overwritten, including dry or unavailable controls.
    /// </summary>
    public static void ProjectRegion(WaterControlReader read, Meter westMeters, Meter northMeters,
        Meter datumAslMeters, int side, Span<WaterVisualCell> output)
    {
        if (side <= 0 || output.Length != checked(side*side))
            throw new ArgumentException("Expected a square of display cells.", nameof(output));
        int n = side, m = n+2, p = m+2;
        var controls = ArrayPool<WaterControlSample>.Shared.Rent(checked(p*p));
        var states = ArrayPool<Equilibrium>.Shared.Rent(m*m);
        try
        {
            // One ring for each of the two successive slope estimates.
            Meter margin = DynamicWaterField.CellSizeMeters * Fraction.Of(p - n);
            read(westMeters-margin, northMeters-margin, p, controls.AsSpan(0,p*p));
            for (int z=0; z<m; ++z)
            for (int x=0; x<m; ++x)
            {
                int i = (z+1)*p+x+1;
                ref readonly var c = ref controls[i];
                states[z*m+x] = c.MeanDepthMeters.Meters() > Fraction.Zero
                    ? new Equilibrium(c, BedRise(controls[i-1],c,controls[i+1]), BedRise(controls[i-p],c,controls[i+p]))
                    : default;
            }

            for (int z=0; z<n; ++z)
            for (int x=0; x<n; ++x)
            {
                int i = (z+2)*p+x+2, j = (z+1)*m+x+1;
                ref readonly var c = ref controls[i];
                if (!c.Available)
                {
                    output[z*n+x] = default;
                    continue;
                }
                Meter sx = Meter.Zero, sz = Meter.Zero;
                if (c.MeanDepthMeters.Meters() > Fraction.Zero)
                {
                    sx = StageRise(controls[i-1],controls[i+1],states[j-1],states[j],states[j+1]);
                    sz = StageRise(controls[i-p],controls[i+p],states[j-m],states[j],states[j+m]);
                }
                output[z*n+x] = new WaterVisualCell(c, datumAslMeters, states[j], sx, sz);
            }
        }
        finally
        {
            ArrayPool<WaterControlSample>.Shared.Return(controls);
            ArrayPool<Equilibrium>.Shared.Return(states);
        }
    }
}
