using System.Collections.Generic;
using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// The route: the world's geometry, on its own. Positions, edges, the grade
/// facing the way you are going, the surface underfoot, and the height the
/// grades put the ground at.
/// </summary>
public class RouteTests
{
    /// <summary>A small route with one of each interesting shape: flat, a
    /// rise, a descent, flat again.</summary>
    private static Route TestRoute() => new(new List<Stretch>
    {
        new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
        new(Meter.Create(60.0), GradePct.Pct(8.0), "gravel"),
        new(Meter.Create(80.0), GradePct.Pct(-6.0), "road"),
        new(Meter.Create(200.0), GradePct.Pct(0.0), "road"),
    });

    [Fact]
    public void PositionsLocateInsideTheirStretch()
    {
        Route route = TestRoute();
        Assert.Equal(440.0, route.TotalMeters.Value, 9);
        Assert.Equal(0, route.Locate(Meter.Create(50.0)).StretchIndex);
        Assert.Equal(50.0, route.Locate(Meter.Create(50.0)).OffsetMeters.Value, 9);
        Assert.Equal(1, route.Locate(Meter.Create(100.0)).StretchIndex);
        Assert.Equal(0.0, route.Locate(Meter.Create(100.0)).OffsetMeters.Value, 9);
        Assert.Equal(2, route.Locate(Meter.Create(200.0)).StretchIndex);
        Assert.Equal(40.0, route.Locate(Meter.Create(200.0)).OffsetMeters.Value, 9);
    }

    [Fact]
    public void PositionsPastEitherEndReadTheEnd()
    {
        Route route = TestRoute();
        Assert.Equal(0, route.Locate(Meter.Create(-25.0)).StretchIndex);
        Assert.Equal(0.0, route.Locate(Meter.Create(-25.0)).OffsetMeters.Value, 9);
        Assert.Equal(3, route.Locate(Meter.Create(9999.0)).StretchIndex);
        Assert.Equal(200.0, route.Locate(Meter.Create(9999.0)).OffsetMeters.Value, 9);
    }

    [Fact]
    public void TheEdgeAheadDependsOnTheDirectionOfTravel()
    {
        Route route = TestRoute();
        // 40 m into the descent: 40 m ahead to its far end going on, 40 m
        // back to its near end going back.
        Assert.Equal(40.0, route.DistanceToStretchEdge(Meter.Create(200.0), 1).Value, 9);
        Assert.Equal(40.0, route.DistanceToStretchEdge(Meter.Create(200.0), -1).Value, 9);
        // A standing direction has no edge ahead.
        Assert.Equal(0.0, route.DistanceToStretchEdge(Meter.Create(200.0), 0).Value, 9);
        // Standing inside the first stretch: 50 on, 50 back.
        Assert.Equal(50.0, route.DistanceToStretchEdge(Meter.Create(50.0), 1).Value, 9);
        Assert.Equal(50.0, route.DistanceToStretchEdge(Meter.Create(50.0), -1).Value, 9);
    }

    [Fact]
    public void TheGradeIsSignedForTheDirectionOfTravel()
    {
        Route route = TestRoute();
        // 130 m is on the 8% rise: climbing going on, descending going back.
        Assert.Equal(8.0, route.GradeFacing(Meter.Create(130.0), 1).Value, 9);
        Assert.Equal(-8.0, route.GradeFacing(Meter.Create(130.0), -1).Value, 9);
        // The descent reads the other way round.
        Assert.Equal(-6.0, route.GradeFacing(Meter.Create(200.0), 1).Value, 9);
        Assert.Equal(6.0, route.GradeFacing(Meter.Create(200.0), -1).Value, 9);
    }

    [Fact]
    public void TheSurfaceUnderfootIsTheStretchS()
    {
        Route route = TestRoute();
        Assert.Equal("road", route.SurfaceAt(Meter.Create(50.0)));
        Assert.Equal("gravel", route.SurfaceAt(Meter.Create(130.0)));
        Assert.Equal("road", route.SurfaceAt(Meter.Create(300.0)));
    }

    [Fact]
    public void TheElevationAccumulatesTheGrades()
    {
        Route route = TestRoute();
        Assert.Equal(0.0, route.ElevationAt(Meter.Create(100.0)).Value, 9);
        // 60 m at 8% is 4.8 m up.
        Assert.Equal(4.8, route.ElevationAt(Meter.Create(160.0)).Value, 9);
        // 80 m at −6% is 4.8 m down, back to the flat's own height.
        Assert.Equal(0.0, route.ElevationAt(Meter.Create(240.0)).Value, 9);
        Assert.Equal(0.0, route.ElevationAt(Meter.Create(440.0)).Value, 9);
    }

    [Fact]
    public void ARouteNeedsStretchesWithPositiveLength()
    {
        Assert.Throws<System.ArgumentException>(() => new Route(new List<Stretch>()));
        Assert.Throws<System.ArgumentException>(() => new Route(new List<Stretch>
        {
            new(Meter.Create(0.0), GradePct.Pct(0.0), "road"),
        }));
    }
}
