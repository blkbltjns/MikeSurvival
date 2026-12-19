using System;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Fast pure-CPU contract checks for <see cref="WorldGrid"/> hierarchy closure.
/// </summary>
public sealed class StageBContractTests
{
    [Fact]
    public void WorldGrid_Centered3x3Hierarchy_ClosesAcrossAllLevels()
    {
        long pow3 = 1;
        for (int k = 0; k < WorldGrid.LevelCount; k++)
        {
            var level = (WorldGridLevel)k;
            double expectedSide = 2.0 * pow3;
            double expectedHalf = pow3;
            double expectedArea = expectedSide * expectedSide;

            Assert.Equal(expectedSide, WorldGrid.SideMeters(level).Meters().ToDisplayDouble(), precision: 9);
            Assert.Equal(expectedHalf, WorldGrid.HalfSideMeters(level).Meters().ToDisplayDouble(), precision: 9);
            Assert.Equal(expectedArea, WorldGrid.AreaM2Of(level).SquareMeters().ToDisplayDouble(), precision: 6);

            // Centered half-open [min, max) closure across negative, zero, and positive coordinates
            for (int c = -5; c <= 5; c++)
            {
                Meter minM = WorldGrid.CoordMinMeters(level, c);
                Meter centerM = WorldGrid.CoordCenterMeters(level, c);
                Meter maxM = WorldGrid.CoordMaxMeters(level, c);

                Assert.Equal(c * expectedSide - expectedHalf, minM.Meters().ToDisplayDouble(), precision: 9);
                Assert.Equal(c * expectedSide, centerM.Meters().ToDisplayDouble(), precision: 9);
                Assert.Equal(c * expectedSide + expectedHalf, maxM.Meters().ToDisplayDouble(), precision: 9);

                Assert.Equal(c, WorldGrid.WorldToCoord(level, minM));
                Assert.Equal(c, WorldGrid.WorldToCoord(level, centerM));
                Assert.Equal(c, WorldGrid.WorldToCoord(level, maxM - Meter.Create(1e-4)));
                Assert.Equal(c + 1, WorldGrid.WorldToCoord(level, maxM));
                Assert.Equal(c - 1, WorldGrid.WorldToCoord(level, minM - Meter.Create(1e-4)));

                Assert.Equal((long)c, WorldGrid.WorldToCoordLong(level, minM));
                Assert.Equal((long)c, WorldGrid.WorldToCoordLong(level, centerM));
                Assert.Equal((long)c + 1L, WorldGrid.WorldToCoordLong(level, maxM));
            }

            // Exact 3x3 parent-child union closure for every parent in [-4..+4]
            if (k >= 1)
            {
                var childLevel = (WorldGridLevel)(k - 1);
                for (int p = -4; p <= 4; p++)
                {
                    int firstChild = WorldGrid.FirstChildCoord(p);
                    Assert.Equal(3 * p - 1, firstChild);
                    Assert.Equal(WorldGrid.CoordMinMeters(level, p), WorldGrid.CoordMinMeters(childLevel, firstChild));
                    Assert.Equal(WorldGrid.CoordMaxMeters(level, p), WorldGrid.CoordMaxMeters(childLevel, firstChild + 2));

                    for (int off = 0; off < 3; off++)
                    {
                        int ch = firstChild + off;
                        Assert.Equal(p, WorldGrid.ParentCoord(ch));
                        Assert.Equal((long)p, WorldGrid.ParentCoord((long)ch));
                        Assert.Equal(off, WorldGrid.LocalChildIndex(ch, 1));
                    }
                }
            }

            pow3 *= 3;
        }

        // Multi-level ancestor/descendant closure across negative & positive coordinates (e.g., L3->L5, L3->L6, L3->L7, L3->L8, L0->L3)
        int[] jumps = { 1, 2, 3, 4, 5 };
        foreach (int levelsUp in jumps)
        {
            int span = (int)Math.Pow(3, levelsUp);
            for (int p = -3; p <= 3; p++)
            {
                int first = WorldGrid.FirstDescendantCoord(p, levelsUp);
                Assert.Equal((long)first, WorldGrid.FirstDescendantCoord((long)p, levelsUp));
                Assert.Equal(p, WorldGrid.ParentCoord(first, levelsUp));
                Assert.Equal(p, WorldGrid.ParentCoord(first + span - 1, levelsUp));
                Assert.Equal(p - 1, WorldGrid.ParentCoord(first - 1, levelsUp));
                Assert.Equal(p + 1, WorldGrid.ParentCoord(first + span, levelsUp));
                Assert.Equal(0, WorldGrid.LocalChildIndex(first, levelsUp));
                Assert.Equal(span - 1, WorldGrid.LocalChildIndex(first + span - 1, levelsUp));
            }
        }
    }
}
