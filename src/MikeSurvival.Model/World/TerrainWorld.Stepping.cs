using System;

namespace MikeSurvival.Model;

public sealed partial class TerrainWorld
{
    private void ExecuteStep(WorldSeconds step, bool observed = false)
    {
        if (UseDynamicWeather && !observed)
        {
            // Advance once. Worker timing cannot change the inputs to physiology.
            ObserveCurrentWeather(Second.Seconds(step.Seconds()), State.PositionXMeters, State.PositionZMeters, wait: true);
        }

        WorldSeconds pendingAfter = State.PendingSeconds - step;
        HourOfDay hourOfDay = HourOfDayAt(pendingAfter);
        WorldHours hours = step.ToHours();

        string surface = SampleStepSurfaceSafe(State.PositionXMeters, State.PositionZMeters, _lastSurface);
        GradePct gradePct = IsMoving
            ? SampleStepGradeSafe(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ, _lastStepGrade)
            : GradePct.Pct(0.0);
        _lastStepGrade = gradePct;

        PerformResult result = WorldActivityExecutor.PerformOrStand(
            _body, IsSleeping, IsMoving, _askedPaceMps, _handCarryKg, _packKg,
            gradePct, Context(surface, hourOfDay), hours, out _refusalReason);

        Snapshot snap = result.Tick!;
        _creditedSpeedMps = snap.SpeedMps;

        if (IsMoving && snap.SpeedMps > SpeedMps.Zero)
        {
            Meter pathDist = snap.SpeedMps * step;
            Fraction slopeFrac = gradePct.Fraction();
            Meter horizDist = Meter.Meters(
                pathDist.Meters() / (Fraction.One + slopeFrac * slopeFrac).Sqrt());

            Meter oldX = State.PositionXMeters;
            Meter oldZ = State.PositionZMeters;
            Meter nextX = oldX + horizDist * _moveDirX;
            Meter nextZ = oldZ + horizDist * _moveDirZ;

            Meter oldY = SampleStepElevationSafe(oldX, oldZ);
            Meter newY = SampleStepElevationSafe(nextX, nextZ);
            Fraction dxM = (nextX - oldX).Meters();
            Fraction dyM = (newY - oldY).Meters();
            Fraction dzM = (nextZ - oldZ).Meters();
            Meter moved3D = Meter.Meters((dxM * dxM + dyM * dyM + dzM * dzM).Sqrt());

            State.PositionXMeters = nextX;
            State.PositionZMeters = nextZ;
            State.OdometerMeters += moved3D;

            if (UseDynamicWeather)
                RecordSnowFootstepsAlongSegment(oldX, oldZ, nextX, nextZ, horizDist, State.ElapsedSeconds + step);
        }

        if (UseDynamicWeather)
        {
            if (SnowTracks.ActiveTrackCount == 0)
            {
                _snowTrackStepAccumSec = Second.Zero;
            }
            else
            {
                _snowTrackStepAccumSec += Second.Seconds(step.Seconds());
                if (_snowTrackStepAccumSec >= Second.Create(2.0))
                {
                    // Run under PublishedRead so historical tracks on evicted terrain pages skip
                    // gracefully without triggering synchronous Stage B GPU solves on the main thread.
                    using (new StageBCoverageManager.PublishedRead(Terrain.StageBCoverage))
                        SnowTracks.Step(_snowTrackStepAccumSec, Terrain, Weather, Cells, tempOffsetC: null);
                    _snowTrackStepAccumSec = Second.Zero;
                }
            }
        }

        State.ElapsedSeconds += step;
        State.PendingSeconds = pendingAfter > WorldSeconds.Zero ? pendingAfter : WorldSeconds.Zero;
        LastTick = snap;

        bool carryingThisStep = !IsSleeping
            && string.IsNullOrEmpty(_refusalReason)
            && _handCarryKg > LoadKg.Zero;
        RefreshRates(snap.SpeedMps, snap.EffortWatts, carryingThisStep);
        NoteThresholds(State.ElapsedSeconds);

        string newSurface = SampleStepSurfaceSafe(State.PositionXMeters, State.PositionZMeters, _lastSurface);
        if (!string.Equals(newSurface, _lastSurface, StringComparison.Ordinal))
        {
            _lastSurface = newSurface;
            GradePct facingPct = IsMoving
                ? SampleStepGradeSafe(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ, _lastStepGrade)
                : GradePct.Pct(0.0);
            Record(FormattableString.Invariant(
                $"the ground becomes {newSurface} at {facingPct.Percent():+0.#;-0.#;0}%"));
        }
    }

    private Meter SampleStepElevationSafe(Meter xMeters, Meter zMeters)
    {
        if (!UseAsyncWeatherWindWorker)
            return Terrain.ElevationAt(xMeters, zMeters);
        using (new StageBCoverageManager.PublishedRead(Terrain.StageBCoverage))
        {
            try { return Terrain.ElevationAt(xMeters, zMeters); }
            catch (StageBCoverageManager.PageRequiredException) { return Terrain.RawElevationAt(xMeters, zMeters); }
        }
    }

    private string SampleStepSurfaceSafe(Meter xMeters, Meter zMeters, string fallbackSurface)
    {
        if (!UseAsyncWeatherWindWorker)
            return Terrain.SurfaceAt(xMeters, zMeters);
        using (new StageBCoverageManager.PublishedRead(Terrain.StageBCoverage))
        {
            try { return Terrain.SurfaceAt(xMeters, zMeters); }
            catch (StageBCoverageManager.PageRequiredException) { return fallbackSurface; }
        }
    }

    private GradePct SampleStepGradeSafe(Meter xMeters, Meter zMeters, Fraction dirX, Fraction dirZ, GradePct fallbackGrade)
    {
        if (!UseAsyncWeatherWindWorker)
            return Terrain.GradeAlong(xMeters, zMeters, dirX, dirZ);
        using (new StageBCoverageManager.PublishedRead(Terrain.StageBCoverage))
        {
            try { return Terrain.GradeAlong(xMeters, zMeters, dirX, dirZ); }
            catch (StageBCoverageManager.PageRequiredException) { return fallbackGrade; }
        }
    }

    private SimContext Context(string surfaceName, HourOfDay hourOfDay)
    {
        (TerrainMultiplier? terrainOverride, SpeedMps? maxSpeedOverride) = ActiveSnowLocomotionOverrides();
        return new()
        {
            FoodFraction = FoodFraction,
            AmbientHydration = AmbientHydration,
            Environment = Environment,
            SurfaceName = surfaceName,
            Sleeping = IsSleeping,
            HourOfDay = hourOfDay,
            OverrideTerrainMultiplier = terrainOverride,
            OverrideTerrainIncludesLoadSinkage = terrainOverride.HasValue,
            OverrideMaxSpeedMps = maxSpeedOverride,
        };
    }

    private (TerrainMultiplier? TerrainMult, SpeedMps? MaxSpeedMps) ActiveSnowLocomotionOverrides()
    {
        if (!UseDynamicWeather || CurrentSnowSupport.SnowDepthMeters < Meter.Create(0.02))
            return (null, null);

        // Probe half a stride ahead along travel heading so breaking virgin snow never self-relieves
        // from the trailing footprint just stamped behind the survivor [D].
        Meter probeOffset = IsMoving ? Meter.Create(0.35) : Meter.Zero; // [D]
        Meter probeX = State.PositionXMeters + probeOffset * _moveDirX;
        Meter probeZ = State.PositionZMeters + probeOffset * _moveDirZ;
        Fraction packedTrailFrac = SnowTracks.SamplePackedTrailReliefFrac(probeX, probeZ);
        Meter effSinkageMeters = Meter.Max(
            Meter.Zero,
            CurrentSnowSupport.BootSinkageMeters * (Fraction.One - Fraction.Of(0.65) * packedTrailFrac));

        TerrainMultiplier terrainMult = packedTrailFrac > Fraction.Of(1e-6)
            ? SnowpackPhysics.ComputeSnowTerrainMultiplier(effSinkageMeters)
            : CurrentSnowSupport.SnowTerrainMultiplier;
        DensityKgPerM3 bulkDensity = CurrentSnowSupport.BulkDensityKgPerM3 > DensityKgPerM3.Zero
            ? CurrentSnowSupport.BulkDensityKgPerM3
            : DensityKgPerM3.KgPerM3(Fraction.Of(250.0));
        SpeedMps maxSpeedMps = SnowpackPhysics.ComputeSnowKinematicMaxSpeedMps(effSinkageMeters, bulkDensity);
        return (terrainMult, maxSpeedMps);
    }

    private void RecordSnowFootstepsAlongSegment(
        Meter oldX,
        Meter oldZ,
        Meter nextX,
        Meter nextZ,
        Meter horizDist,
        WorldSeconds worldTimeAtEnd)
    {
        Meter snowDepth = CurrentSnowSupport.SnowDepthMeters;
        Meter sinkage = CurrentSnowSupport.BootSinkageMeters;
        if (snowDepth < Meter.Create(0.02) || sinkage < Meter.Create(0.005))
        {
            _strideAccumMeters = Meter.Zero;
            return;
        }

        if (horizDist <= Meter.Create(1e-6))
            return;

        // Stride length shortens in deep snow sinkage (Richmond et al. 2015, 2019) [D].
        Meter baseStrideLength = (Meter.Create(0.74) - sinkage * Fraction.Of(0.40))
            .LimitTo(Meter.Create(0.44), Meter.Create(0.78));
        // Postholing breaks regular marching cadence above 0.12 m sinkage [D].
        Fraction instability = ModelMath.SmoothStep(Meter.Create(0.12), Meter.Create(0.45), sinkage);
        AngleRad yawRadians = AngleRad.Atan2(-_moveDirX, -_moveDirZ);
        Fraction rightX = -_moveDirZ;
        Fraction rightZ = _moveDirX;
        Meter dxMove = nextX - oldX;
        Meter dzMove = nextZ - oldZ;
        DensityKgPerM3 bulkDensity = CurrentSnowSupport.BulkDensityKgPerM3 > DensityKgPerM3.Zero
            ? CurrentSnowSupport.BulkDensityKgPerM3
            : RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(snowDepth, Weather.DayOfYear, Environment.AmbientTempC);
        Meter? capturedBaseSnowDepth = _lastAuthoritativeBaseSnowMeters > Meter.Zero
            ? _lastAuthoritativeBaseSnowMeters
            : null;

        _strideAccumMeters += horizDist;
        Meter halfStance = Meter.Create(0.11); // [D]
        while (true)
        {
            Fraction strideJitterFrac = instability > Fraction.Zero
                ? Fraction.Of(0.18) * instability * StepHashSigned(_snowStepCounter, Terrain.Seed, 0, 0x1A2B3C4Du)
                : Fraction.Zero;
            Meter strideLength = baseStrideLength * (Fraction.One + strideJitterFrac);
            if (_strideAccumMeters < strideLength)
                break;

            _strideAccumMeters -= strideLength;
            Fraction backFrac = (_strideAccumMeters / horizDist).Limit01();
            Meter cx = nextX - dxMove * backFrac;
            Meter cz = nextZ - dzMove * backFrac;

            int cellX = (int)(cx.Meters() * Fraction.Of(10.0)).RoundToLong();
            int cellZ = (int)(cz.Meters() * Fraction.Of(10.0)).RoundToLong();
            Meter lateralWobble = instability > Fraction.Zero
                ? Meter.Create(0.065) * (instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x2F4E6D8Bu))
                : Meter.Zero;
            Meter lateralOffset = (_nextFootIsRight ? halfStance : -halfStance) + lateralWobble; // [D] half stance width + posthole balance wobble
            Meter fx = cx + lateralOffset * rightX;
            Meter fz = cz + lateralOffset * rightZ;

            AngleRad yawSplay = instability > Fraction.Zero
                ? AngleRad.Radians(Fraction.Of(0.26) * instability * StepHashSigned(_snowStepCounter, cellX, cellZ, 0x3A5C7E91u))
                : AngleRad.Zero;
            AngleRad stepYaw = yawRadians + yawSplay;

            SnowSupportSample stepSupport = CurrentSnowSupport;
            if (instability > Fraction.Zero)
            {
                Fraction depthHash = StepHashSigned(_snowStepCounter, cellX, cellZ, 0x4B6D8FA3u);
                Fraction depthJitter = Fraction.One + Fraction.Of(0.18) * instability * depthHash;
                Meter modulatedSinkage = (sinkage * depthJitter).LimitTo(Meter.Create(0.005), snowDepth);
                stepSupport = CurrentSnowSupport with { BootSinkageMeters = modulatedSinkage };
            }

            SnowTracks.StampFootstep(
                fx,
                fz,
                stepYaw,
                _nextFootIsRight,
                stepSupport,
                bulkDensity,
                worldTimeAtEnd,
                capturedBaseSnowDepth);
            _nextFootIsRight = !_nextFootIsRight;
            _snowStepCounter++;
        }
    }

    private static Fraction StepHashSigned(long stepIndex, int coordA, int coordB, uint channelSalt)
    {
        unchecked
        {
            ulong h = (ulong)stepIndex * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(uint)coordA * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(uint)coordB * 0x94D049BB133111EBUL;
            h ^= (ulong)channelSalt * 0xD6E8FEB86659FD93UL;
            h = ModelMath.SplitMix64(h);
            return ModelMath.SplitMix64ToUnitFrac(h) * Fraction.Of(2.0) - Fraction.One;
        }
    }

    private WorldSeconds TimeToNextEvent()
    {
        BodyState body = _body.State;
        var key = new TimeToEventKey(
            _activityKind,
            _restGroup,
            _restTargetPct,
            _sleepEndsAt,
            State.ElapsedSeconds,
            SettledHourOfDay,
            _ratePaceMps,
            _rateEffortWatts,
            _rateCarrying,
            _handCarryKg,
            Environment.ElevationAslMeters,
            body.GlycogenStorePct,
            body.Nutrition.LiverGlycogenMassG,
            body.Nutrition.LeanMassKg,
            body.MuscleDamagePct,
            body.Thermal.CoreTempC,
            body.Thermal.LastShiveringWatts,
            body.Hydration.TotalBodyWaterL,
            body.Hydration.TotalSodiumMmol,
            body.Hydration.ReferenceLeanMassKg,
            body.Hydration.ReferenceFatMassKg,
            body.LastElevationAslMeters,
            body.Legs.ReservePct,
            body.Legs.StrengthPct,
            body.Arms.ReservePct,
            body.Arms.StrengthPct,
            body.Back.ReservePct,
            body.Back.StrengthPct);
        if (_hasCachedTimeToEvent && key == _cachedTimeToEventKey)
            return _cachedTimeToEvent;

        if (_activityKind == TerrainActivityKind.Resting)
        {
            ReserveTankPct achievableTarget = ReserveTankPct.Min(_restTargetPct, body.CeilingPct(_restGroup));
            if (body.ReservePctOf(_restGroup) >= achievableTarget)
            {
                _hasCachedTimeToEvent = true;
                _cachedTimeToEventKey = key;
                _cachedTimeToEvent = WorldSeconds.Zero;
                return WorldSeconds.Zero;
            }
        }

        WorldSeconds smallest = WorldSeconds.PositiveInfinity;
        if (_sleepEndsAt is { } endsAt)
            smallest = WorldSeconds.Min(smallest, endsAt - State.ElapsedSeconds);

        WorldSeconds toBody = _body.NextThresholdInSeconds(
            _rateEffortWatts,
            _rateCarrying,
            SettledHourOfDay,
            _handCarryKg,
            Environment.ElevationAslMeters,
            body.Thermal.LastShiveringWatts);
        WorldSeconds result = WorldSeconds.Min(smallest, toBody);
        _hasCachedTimeToEvent = true;
        _cachedTimeToEventKey = key;
        _cachedTimeToEvent = result;
        return result;
    }

    private bool CheckActivityFinished()
    {
        bool finished = _activityKind switch
        {
            TerrainActivityKind.Sleeping => _sleepEndsAt is { } at && State.ElapsedSeconds >= at,
            TerrainActivityKind.Resting => _body.State.ReservePctOf(_restGroup)
                >= ReserveTankPct.Min(_restTargetPct, _body.State.CeilingPct(_restGroup)),
            _ => false,
        };
        if (!finished) return false;

        Record($"{DescribeActivity()} is over");
        bool wasSleeping = IsSleeping;
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _sleepEndsAt = null;
        RescalePendingOnSleepChange(wasSleeping, nowSleeping: false);
        RefreshProjectedRates();
        return true;
    }

    private void NoteThresholds(WorldSeconds atSeconds)
    {
        if (_vitalTracker.CheckAndRecord(_body.State, IsSleeping, atSeconds, _eventLog) is not null)
            WakeToIdle();
    }

    private void WakeToIdle()
    {
        _activityKind = TerrainActivityKind.Idling;
        _askedPaceMps = SpeedMps.Zero;
        _moveDirX = Fraction.Zero;
        _moveDirZ = Fraction.Zero;
        _sleepEndsAt = null;
        RescalePendingOnSleepChange(wasSleeping: true, nowSleeping: false);
        RefreshProjectedRates();
    }

    private void RescalePendingOnSleepChange(bool wasSleeping, bool nowSleeping)
    {
        State.PendingSeconds = WorldStepClock.RescalePendingOnSleepChange(
            Clock, State.PendingSeconds, wasSleeping, nowSleeping, out HourOfDay syncedHour);
        State.HourOfDay = syncedHour;
    }

    private void RefreshProjectedRates()
    {
        if (UseDynamicWeather)
        {
            LoadKg totalLoadKg = _packKg + _handCarryKg;
            bool needSync = false;
            lock (_weatherSyncLock)
            {
                ref SnowSupportEvalCache snow = ref _mainEvalCache.Snow;
                bool spatialCurrent = snow.HasSpatial
                    && _mainEvalCache.InputRevision == _weatherInputRevision
                    && snow.PosXMeters == State.PositionXMeters
                    && snow.PosZMeters == State.PositionZMeters
                    && snow.Override == Weather.Override
                    && snow.ResetRevision == Weather.ResetRevision
                    && snow.SnowpackRevision == Weather.SnowpackRevision;

                if (!snow.HasEval
                    || totalLoadKg != snow.LoadKg
                    || _body.State.BodyMassKg != snow.BodyMassKg
                    || Environment.AmbientTempC != snow.AirTempC
                    || !spatialCurrent)
                {
                    if (spatialCurrent)
                    {
                        Fraction springMeltFrac = ComputeSpringMeltFrac(Environment.AmbientTempC, Environment.SolarRadiationWPerM2);
                        CurrentSnowSupport = EvaluateSnowSupportFromSpatialCache(
                            ref snow,
                            Weather.DayOfYear,
                            Environment.AmbientTempC,
                            springMeltFrac,
                            _body.State.BodyMassKg,
                            _packKg,
                            _handCarryKg,
                            totalLoadKg);
                        _lastAuthoritativeBaseSnowMeters = snow.BaseSnowMeters;
                    }
                    else
                    {
                        needSync = true;
                    }
                }
            }
            if (needSync)
                SyncDynamicEnvironment();
        }

        string surf = SampleStepSurfaceSafe(State.PositionXMeters, State.PositionZMeters, _lastSurface);
        GradePct gradePct = IsMoving
            ? SampleStepGradeSafe(State.PositionXMeters, State.PositionZMeters, _moveDirX, _moveDirZ, _lastStepGrade)
            : GradePct.Pct(0.0);
        _lastStepGrade = gradePct;
        (TerrainMultiplier? terrainOverride, SpeedMps? maxSpeedOverride) = ActiveSnowLocomotionOverrides();
        WorldActivityExecutor.EstimateOpenRates(
            _body, IsSleeping, IsMoving, _askedPaceMps, _handCarryKg, _packKg,
            gradePct, surf, SettledHourOfDay, Environment, terrainOverride, maxSpeedOverride,
            overrideTerrainIncludesLoadSinkage: terrainOverride.HasValue,
            out _refusalReason, out _creditedSpeedMps, out PowerW effortWatts, out bool carrying);
        RefreshRates(_creditedSpeedMps, effortWatts, carrying);
    }

    private void RefreshRates(SpeedMps paceMps, PowerW effortWatts, bool carrying)
    {
        _ratePaceMps = paceMps;
        _rateEffortWatts = effortWatts;
        _rateCarrying = carrying;
    }

    /// <summary>Appends an observation or external world event to the bounded world log.</summary>
    public void NoteEvent(string what)
    {
        if (!string.IsNullOrWhiteSpace(what))
            Record(what);
    }

    private void Record(string what)
        => _eventLog.Record(State.ElapsedSeconds, what);
}
