using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBNativeCreepTests
{
    private const int Width = 2 * TileSize, Cells = Width * Width;
    private const int A = (TileSize - 1) * (Width + 1);

    private static void Parent(StageBShaderTile t, int p, float rock, float cover, float size)
    {
        t.U[p] = FlagInBasin;
        t.F[p] = rock;
        t.F[F_HREG*Cells+p] = cover;
        t.F[F_D50*Cells+p] = size;
    }

    private static (double Volume, double Moment, double Energy) Ledger(StageBShaderTile t)
    {
        double volume = 0, moment = 0, energy = 0;
        for (int p = 0; p < Cells; ++p)
        {
            uint flags = t.U[p];
            if ((flags & FlagInBasin) == 0) continue;
            int n = (flags >> 6) == 0 ? 1 : (flags & 32) == 0 ? 4 : 8;
            int offset = ((int)(flags >> 6) - 1) * 64;
            double h = t.F[F_HREG*Cells+p], grain = t.F[F_D50*Cells+p], sum = 0;
            Assert.True(h >= 0 && grain > 0);
            for (int k = 0; k < n*n; ++k)
            {
                double soil = n == 1 ? h : t.Columns[offset + 4*k + 1];
                double rock = t.F[p] + (n == 1 ? 0.0 : t.Columns[offset + 4*k]);
                Assert.True(soil >= 0);
                energy += 2 * (rock + soil) * (rock + soil) / (n*n);
                sum += soil;
            }
            double mean = sum / (n*n);
            Assert.InRange(Math.Abs(mean - h), 0, 4e-6);
            volume += 4 * mean;
            moment += 4 * mean * Math.Log(grain);
        }
        return (volume, moment, energy);
    }

    private static void Exchange(StageBShaderTile t, params (uint,uint,uint)[] passes)
    {
        var initial = Ledger(t);
        var old = (float[])t.Columns.Clone();
        var flags = (uint[])t.U.Clone();
        var f = (float[])t.F.Clone();
        t.Run(passes);
        var final = Ledger(t);
        Assert.Equal(flags, t.U);
        Assert.InRange(Math.Abs(final.Volume - initial.Volume), 0, Math.Max(1e-7, 2e-6 * initial.Volume));
        Assert.InRange(Math.Abs(final.Moment - initial.Moment), 0, Math.Max(1e-7, 4e-6 * Math.Abs(initial.Moment)));
        Assert.True(final.Energy <= initial.Energy + 1e-9);
        for (int p = 0; p < Cells; ++p)
        {
            Assert.Equal(f[p], t.F[p]);
            Assert.Equal(f[F_SEDE*Cells+p], t.F[F_SEDE*Cells+p]);
        }
        for (int i = 0; i < old.Length; ++i)
            if (i%4 != 1) Assert.Equal(old[i], t.Columns[i]);
    }

    [Fact]
    public void ObliqueFace_ExhaustsOnlyTheNormalDonorAcrossReversedPages()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        foreach (int n in new[] { 4, 8 })
        foreach (bool alongX in new[] { true, false })
        foreach (bool reverse in new[] { true, false })
        foreach (float supply in new[] { 0f, .00001f })
        {
            Array.Clear(tile.U);
            Array.Clear(tile.Columns);
            tile.ReversePages = reverse;
            int b = A + (alongX ? 1 : Width);
            // 3% normal, 40% transverse grade. Half the fine centers lie
            // above the coarse mean. The normal flux still points to b.
            Parent(tile, A, .03f - supply, supply, .010f);
            Parent(tile, b, -.031f, .001f, .030f);
            tile.U[b] |= 64u | (n == 8 ? 32u : 0u);
            for (int k = 0; k < n*n; ++k)
            {
                int i = alongX ? k%n : k/n, j = alongX ? k/n : k%n;
                tile.Columns[4*k] = -.03f*((2*i+1f)/n-1) + .4f*((2*j+1f)/n-1);
                tile.Columns[4*k+1] = .001f;
            }
            Exchange(tile, ((uint)(n*n/16), alongX ? 1u : 3u, 1));
            Assert.InRange(tile.F[F_HREG*Cells+A], 0, 1e-10f);
            double mixed = .030 * Math.Pow(1.0/3, supply/(.001+supply));
            Assert.InRange(Math.Abs(tile.F[F_D50*Cells+b] - mixed), 0, 1e-7);
            for (int k = 0; k < n*n; ++k)
            {
                bool contact = (alongX ? k%n : k/n) == 0;
                double change = tile.Columns[4*k+1] - .001f;
                Assert.InRange(Math.Abs(change - (contact ? supply*n : 0)), 0, 1e-9);
            }
        }
    }

    [Fact]
    public void MixedContact_DissipatesPotentialWhenOneStripIsBare()
    {
        using var t = new StageBShaderTile(Width, Width, creep: true);
        // The aligned drop is -1 cm on every strip. The bare fourth
        // strip prevents uniform flow, activating the group energy bound.
        t.Parameters.HillDiff = (float)(.0032 * (10000.0/2400) / 4);
        foreach (bool flip in new[] { false, true })
        {
            Parent(t, A, -.1f, .1f, .010f);
            Parent(t, A+1, -.005f, .015f, .030f);
            t.U[A+1] |= 64u;
            for (int k = 0; k < 16; ++k)
            {
                int j = flip ? 3-k/4 : k/4;
                float cover = j == 3 ? 0 : .02f;
                t.Columns[4*k] = .1f*j - .14f - cover + .005f;
                t.Columns[4*k+1] = cover;
            }
            Exchange(t, (1,1,1));
            Assert.InRange(t.F[F_HREG*Cells+A] - .1f, .00002185f, .00002188f);
            for (int j = 0; j < 4; ++j)
            {
                float h = t.Columns[16*(flip ? 3-j : j)+1];
                if (j == 3) Assert.Equal(0f, h);
                else
                {
                    double loss = j < 2 ? .000069663 : .000210522;
                    Assert.InRange(Math.Abs(.02 - h - loss), 0, 1e-8);
                }
            }
        }
    }

    [Fact]
    public void OpposingTransfers_MixBothOriginalDonorGrainsIndependentlyOfStripOrder()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        foreach (int n in new[] { 4, 8 })
        {
            double? firstA = null, firstB = null;
            foreach (bool flip in new[] { false, true })
            {
                Array.Clear(tile.Columns);
                Parent(tile, A, -.01f, .01f, .010f);
                Parent(tile, A+1, 0, .002f, .030f);
                tile.U[A+1] |= 64u | (n == 8 ? 32u : 0u);
                int high = flip ? n*(n-1) : 0;
                int low = n*(n-1) - high;
                tile.Columns[4*high] = .55f - .002f*n*n;
                tile.Columns[4*high+1] = .002f*n*n;
                tile.Columns[4*low] = -.55f;
                Exchange(tile, ((uint)(n*n/16),1,1));
                double received = 0;
                for (int k = 0; k < n*n; k += n)
                    if (k != high) received += tile.Columns[4*k+1] / (n*n);
                double donated = .002f - tile.Columns[4*high+1] / (n*n);
                Assert.True(received > 0 && donated > 0);
                double a = tile.F[F_D50*Cells+A], b = tile.F[F_D50*Cells+A+1];
                double expectedA = .010 * Math.Pow(3, donated/(.010-received+donated));
                double expectedB = .030 * Math.Pow(1.0/3, received/(.002-donated+received));
                Assert.InRange(Math.Abs(a - expectedA), 0, 1e-7);
                Assert.InRange(Math.Abs(b - expectedB), 0, 1e-7);
                firstA ??= a;
                firstB ??= b;
                Assert.InRange(Math.Abs(a - firstA.Value), 0, 1e-7);
                Assert.InRange(Math.Abs(b - firstB.Value), 0, 1e-7);
            }
        }
    }

    [Fact]
    public void InteriorPair_HasThePhysicalRelaxationTimeAtBothResolutions()
    {
        using var t = new StageBShaderTile(Width, Width, creep: true);
        foreach (int n in new[] { 4, 8 })
        {
            Array.Clear(t.Columns);
            Parent(t, A, 0, .1f/(n*n), .024f);
            t.U[A] |= 64u | (n == 8 ? 32u : 0u);
            t.Columns[1] = .1f;
            uint chunks = (uint)(n*n/16);
            Exchange(t, (chunks,8,0), (chunks,5,1));
            double d = t.Columns[1] - t.Columns[5], width = 2.0/n;
            double elapsed = width*width/(2*.0032)
                * (Math.Log(.1/d) - (.01-d*d)/(2*Math.Pow(1.25*width,2)));
            Assert.InRange(Math.Abs(elapsed - Num(StageBPhysicsConstants.HillSubstepYears)), 0, .0001);
        }
    }

    [Fact]
    public void PackedPatches_ConserveCoverAndGrainAcrossAnEntireCreepInterval()
    {
        using var t = new StageBShaderTile(Width, Width, creep: true);
        uint chunks = 0;
        for (int p = Cells-1; p >= 0; --p)
        {
            int n = p%3 == 0 ? 4 : 8;
            Parent(t, p, 0, 0, .010f+.001f*(p%9));
            t.F[F_SEDE*Cells+p] = .025f + p;
            t.U[p] |= ((chunks+1u)<<6) | (n == 8 ? 32u : 0u);
            double sum = 0;
            for (int k = 0; k < n*n; ++k)
            {
                int off = (int)chunks*64+4*k;
                t.Columns[off] = .01f * MathF.Sin(k+p);
                t.Columns[off+1] = .05f + .03f * MathF.Sin(3*k+7*p);
                sum += t.Columns[off+1];
            }
            t.F[F_HREG*Cells+p] = (float)(sum/(n*n));
            chunks += (uint)(n*n/16);
        }
        var schedule = new List<(uint,uint,uint)>();
        ScheduleCreep(0, -1, 4, true, (face,full) => schedule.Add((chunks,face,full)));
        double energy = Ledger(t).Energy;
        Exchange(t, schedule.ToArray());
        Assert.True(Ledger(t).Energy < energy);
    }
}
