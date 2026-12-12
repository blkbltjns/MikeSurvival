using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// High-level topographic watershed map overlay rendered directly from Stage A
/// (<see cref="VoronoiRockiesTerrain"/>), <see cref="UnifiedWatershedPartition"/>, and
/// Stage B (<see cref="StageBCoverageManager"/>). Shows live startup world-loading progress
/// and can be toggled at any time during gameplay with the <c>M</c> key.
/// </summary>
public partial class WatershedGenOverlay : CanvasLayer
{
    private const int MinGridCellsAxis = 7;
    private const int MaxGridCellsAxis = 15;
    private const int SubCellsPerMacro = WorldGrid.L3PerL5Axis;            // 9 (L5 = 486 m / 9x L3 = 54 m)
    private const int MaxSubCellsAxis = MaxGridCellsAxis * SubCellsPerMacro; // 135
    private const int MapImageSize = 576;
    private const double SqMetersPerSqMile = 2_589_988.110336;
    private const double CfsPerM3PerSec = 35.3146667;

    private const byte CellStateStageA = 1;
    private const byte CellStateStageBSolved = 2;

    private readonly byte[] _subStates = new byte[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly bool[] _subIsActiveWatershed = new bool[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly ulong[] _subBasinKeys = new ulong[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _elevMeters = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _carvedDeltaMeters = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _dischargeM3PerSec = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _lakeDepthMeters = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _subShade = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly bool[] _gridLineMask = new bool[MapImageSize];
    private readonly byte[] _rgb = new byte[MapImageSize * MapImageSize * 3];

    private Image _mapImage = null!;
    private ImageTexture _mapTexture = null!;

    private ColorRect _backdrop = null!;
    private PanelContainer _panel = null!;
    private Label _headerLabel = null!;
    private TextureRect _mapRect = null!;
    private ColorRect _scaleBg = null!;
    private ColorRect _scaleBarLine = null!;
    private ColorRect _scaleTickLeft = null!;
    private ColorRect _scaleTickRight = null!;
    private Label _scaleLabel = null!;
    private Control _progressTrack = null!;
    private ColorRect _progressFill = null!;
    private Label _legendLabel = null!;
    private Label _footerLabel = null!;

    private TerrainField _terrain = null!;
    private double _anchorWorldXMeters;
    private double _anchorWorldZMeters;
    private double _lastMapRenderX = double.NaN;
    private double _lastMapRenderZ = double.NaN;
    private int _lastSolvedBasinCount = -1;
    private int _lastSolvedL3Count = -1;
    private double _cachedWatershedSqMi;
    private float _lastPeakQ;
    private float _mapDisplaySizePx = 560f;
    private float _progressBarWidthPx = 560f;
    private bool _built;

    public bool IsIntroActive { get; private set; }
    public bool IsLoadingWorld { get; private set; }
    public bool IsGameplayMapOpen { get; private set; }
    public bool IsBlockingGameplay => IsIntroActive;

    public void Initialize(Vector2 viewSize)
    {
        if (_built)
            return;
        _built = true;

        Layer = 20;
        Visible = false;

        _mapImage = Image.CreateEmpty(MapImageSize, MapImageSize, false, Image.Format.Rgb8);
        _mapTexture = ImageTexture.CreateFromImage(_mapImage);

        _backdrop = new ColorRect
        {
            Position = Vector2.Zero,
            Size = viewSize,
            Color = new Color(0.03f, 0.04f, 0.06f, 0.94f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        AddChild(_backdrop);

        var center = new CenterContainer
        {
            Position = Vector2.Zero,
            Size = viewSize,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(center);

        float mapDisplaySize = Math.Min(
            Math.Clamp(viewSize.Y - 150f, 440f, 720f),
            Math.Max(360f, viewSize.X - 80f));
        _mapDisplaySizePx = mapDisplaySize;
        _progressBarWidthPx = mapDisplaySize;

        _panel = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        var panelStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.08f, 0.11f, 0.96f),
            BorderColor = new Color(0.45f, 0.56f, 0.68f, 0.55f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 22f,
            ContentMarginRight = 22f,
            ContentMarginTop = 16f,
            ContentMarginBottom = 16f,
        };
        _panel.AddThemeStyleboxOverride("panel", panelStyle);
        center.AddChild(_panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        _panel.AddChild(vbox);

        _headerLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 24f),
        };
        _headerLabel.AddThemeFontSizeOverride("font_size", 15);
        _headerLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        vbox.AddChild(_headerLabel);

        var mapFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(mapDisplaySize, mapDisplaySize),
        };
        var mapFrameStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 1.0f),
            BorderColor = new Color(0.35f, 0.44f, 0.54f, 0.65f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
        };
        mapFrame.AddThemeStyleboxOverride("panel", mapFrameStyle);
        vbox.AddChild(mapFrame);

        _mapRect = new TextureRect
        {
            Texture = _mapTexture,
            CustomMinimumSize = new Vector2(mapDisplaySize, mapDisplaySize),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = CanvasItem.TextureFilterEnum.Linear,
        };
        mapFrame.AddChild(_mapRect);

        var overlayHolder = new Control
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        mapFrame.AddChild(overlayHolder);

        var compassBg = new ColorRect
        {
            Position = new Vector2(mapDisplaySize * 0.5f - 14f, 6f),
            Size = new Vector2(28f, 20f),
            Color = new Color(0.04f, 0.06f, 0.09f, 0.80f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(compassBg);

        var compassLabel = new Label
        {
            Text = "N",
            Position = new Vector2(mapDisplaySize * 0.5f - 14f, 6f),
            Size = new Vector2(28f, 20f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        compassLabel.AddThemeFontSizeOverride("font_size", 12);
        compassLabel.AddThemeColorOverride("font_color", new Color(0.95f, 0.78f, 0.34f));
        overlayHolder.AddChild(compassLabel);

        _scaleBg = new ColorRect
        {
            Position = new Vector2(10f, mapDisplaySize - 34f),
            Size = new Vector2(120f, 24f),
            Color = new Color(0.04f, 0.06f, 0.09f, 0.84f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleBg);

        _scaleLabel = new Label
        {
            Text = "1 mi",
            Position = new Vector2(10f, mapDisplaySize - 34f),
            Size = new Vector2(120f, 16f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _scaleLabel.AddThemeFontSizeOverride("font_size", 11);
        _scaleLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        overlayHolder.AddChild(_scaleLabel);

        Color scaleBarColor = new Color(0.92f, 0.95f, 0.98f, 0.95f);
        _scaleBarLine = new ColorRect
        {
            Position = new Vector2(18f, mapDisplaySize - 16f),
            Size = new Vector2(104f, 2f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleBarLine);

        _scaleTickLeft = new ColorRect
        {
            Position = new Vector2(18f, mapDisplaySize - 20f),
            Size = new Vector2(2f, 6f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleTickLeft);

        _scaleTickRight = new ColorRect
        {
            Position = new Vector2(120f, mapDisplaySize - 20f),
            Size = new Vector2(2f, 6f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleTickRight);

        _progressTrack = new Control
        {
            CustomMinimumSize = new Vector2(mapDisplaySize, 8f),
        };
        var trackBg = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(mapDisplaySize, 8f),
            Color = new Color(1f, 1f, 1f, 0.12f),
        };
        _progressTrack.AddChild(trackBg);
        _progressFill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0f, 8f),
            Color = new Color(0.32f, 0.74f, 0.96f),
        };
        _progressTrack.AddChild(_progressFill);
        vbox.AddChild(_progressTrack);

        _legendLabel = new Label
        {
            Text = "Relief: Valley -> Ridge -> Peak   |   Blue: Rivers (Q)   |   Teal: Cirque Tarns   |   Slate: Stage A   |   + Position",
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 18f),
        };
        _legendLabel.AddThemeFontSizeOverride("font_size", 11);
        _legendLabel.AddThemeColorOverride("font_color", new Color(0.68f, 0.74f, 0.82f));
        vbox.AddChild(_legendLabel);

        _footerLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 24f),
        };
        _footerLabel.AddThemeFontSizeOverride("font_size", 14);
        _footerLabel.AddThemeColorOverride("font_color", new Color(0.86f, 0.90f, 0.95f));
        vbox.AddChild(_footerLabel);
    }

    public void StartWorldLoading(
        TerrainField terrain,
        Meter spawnXMeters,
        Meter spawnZMeters,
        string statusText,
        float progress01)
    {
        _terrain = terrain;
        _anchorWorldXMeters = spawnXMeters.Meters().ToDisplayDouble();
        _anchorWorldZMeters = spawnZMeters.Meters().ToDisplayDouble();

        IsIntroActive = true;
        IsLoadingWorld = true;
        IsGameplayMapOpen = false;
        Visible = true;
        _backdrop.Color = new Color(0.03f, 0.04f, 0.06f, 0.94f);
        _progressTrack.Visible = true;

        SetLoadingProgress(progress01, statusText);
    }

    public void SetLoadingProgress(float progress01, string statusText)
    {
        if (!IsIntroActive)
            return;

        float clamped = Math.Clamp(progress01, 0f, 1f);
        _progressFill.Size = new Vector2(_progressBarWidthPx * clamped, 8f);
        _progressFill.Color = new Color(0.32f, 0.78f, 0.98f);
        _footerLabel.Text = statusText;
        _footerLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1.0f));

        if (_terrain != null)
        {
            StageBCoverageManager stageB = _terrain.LocalFluvialErosion.StageBCoverage;
            double solvedSqMi = stageB.CachedL3ContainerCount * (WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile);
            double peakCfs = _lastPeakQ * CfsPerM3PerSec;
            _headerLabel.Text = string.Create(CultureInfo.InvariantCulture,
                $"ENTERING VALLEY  |  Loading {(int)Math.Round(clamped * 100f)}%  |  Stage B: {solvedSqMi:0.0} sq mi ({stageB.CachedSubBasinCount} basins)  |  Peak Q: {peakCfs:0.0} cfs");
        }
    }

    public void RefreshCurrentMapSnapshot()
    {
        if (_terrain == null)
            return;
        RenderMapTexture(_terrain, _anchorWorldXMeters, _anchorWorldZMeters, riverIntensityFrac: 1.0f, out _);
    }

    public void DismissIntro()
    {
        if (!IsIntroActive)
            return;

        IsIntroActive = false;
        IsLoadingWorld = false;
        Visible = false;
    }

    public bool ToggleGameplayMap(TerrainField terrain, Meter playerXMeters, Meter playerZMeters)
    {
        if (IsIntroActive)
            return false;

        _terrain = terrain;
        IsGameplayMapOpen = !IsGameplayMapOpen;
        Visible = IsGameplayMapOpen;

        if (IsGameplayMapOpen)
        {
            _backdrop.Color = new Color(0.02f, 0.03f, 0.05f, 0.78f);
            _progressTrack.Visible = false;
            _lastMapRenderX = double.NaN;
            _lastSolvedBasinCount = -1;
            _lastSolvedL3Count = -1;
            UpdateGameplayMap(terrain, playerXMeters, playerZMeters);
        }

        return IsGameplayMapOpen;
    }

    public void CloseGameplayMap()
    {
        if (!IsGameplayMapOpen)
            return;
        IsGameplayMapOpen = false;
        _lastMapRenderX = double.NaN;
        _lastSolvedBasinCount = -1;
        _lastSolvedL3Count = -1;
        if (!IsIntroActive)
            Visible = false;
    }

    public void UpdateGameplayMap(TerrainField terrain, Meter playerXMeters, Meter playerZMeters)
    {
        if (!IsGameplayMapOpen || IsIntroActive || terrain == null)
            return;

        _terrain = terrain;
        double px = playerXMeters.Meters().ToDisplayDouble();
        double pz = playerZMeters.Meters().ToDisplayDouble();
        _anchorWorldXMeters = px;
        _anchorWorldZMeters = pz;

        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        int solvedBasins = stageB.CachedSubBasinCount;
        int solvedL3 = stageB.CachedL3ContainerCount;

        double dx = px - _lastMapRenderX;
        double dz = pz - _lastMapRenderZ;
        bool movedEnough = double.IsNaN(_lastMapRenderX) || (dx * dx + dz * dz >= 10.0 * 10.0);
        bool countsChanged = solvedBasins != _lastSolvedBasinCount || solvedL3 != _lastSolvedL3Count;

        double watershedSqMi;
        if (movedEnough || countsChanged)
        {
            _lastMapRenderX = px;
            _lastMapRenderZ = pz;
            _lastSolvedBasinCount = solvedBasins;
            _lastSolvedL3Count = solvedL3;
            RenderMapTexture(terrain, px, pz, riverIntensityFrac: 1.0f, out watershedSqMi);
            _cachedWatershedSqMi = watershedSqMi;
        }
        else
        {
            watershedSqMi = _cachedWatershedSqMi;
        }

        double solvedSqMi = solvedL3 * (WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile);
        double peakCfs = _lastPeakQ * CfsPerM3PerSec;
        double pxFt = px * 3.2808399;
        double pzFt = pz * 3.2808399;

        _headerLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"WATERSHED MAP  |  Solved: {solvedSqMi:0.0} sq mi ({solvedBasins} basins)  |  Watershed: {watershedSqMi:0.0} sq mi  |  Peak Q: {peakCfs:0.0} cfs");
        _footerLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"Position: ({pxFt:0}, {pzFt:0}) ft  |  Press [M] or [Esc] to close");
        _footerLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.82f, 0.90f));
    }

    private static void ComputeAutoFrameWindow(
        UnifiedWatershedPartitionResult partition,
        UnifiedSubBasinDescriptor activeSubBasin,
        HashSet<UnifiedSubBasinId> upstreamFeederIds,
        double pinWorldXMeters,
        double pinWorldZMeters,
        out int minL5X,
        out int minL5Z,
        out int gridCellsAxis)
    {
        int pinL5X = WorldGrid.WorldToCoord(WorldGridLevel.L5, Meter.Create(pinWorldXMeters));
        int pinL5Z = WorldGrid.WorldToCoord(WorldGridLevel.L5, Meter.Create(pinWorldZMeters));

        int dMinX = pinL5X;
        int dMaxX = pinL5X;
        int dMinZ = pinL5Z;
        int dMaxZ = pinL5Z;

        void ExpandFromBasin(UnifiedSubBasinDescriptor desc)
        {
            int bMinX = (int)WorldGrid.ParentCoord(desc.MinL3Ix, 2);
            int bMaxX = (int)WorldGrid.ParentCoord(desc.MaxL3Ix, 2);
            int bMinZ = (int)WorldGrid.ParentCoord(desc.MinL3Iz, 2);
            int bMaxZ = (int)WorldGrid.ParentCoord(desc.MaxL3Iz, 2);
            if (bMinX < dMinX) dMinX = bMinX;
            if (bMaxX > dMaxX) dMaxX = bMaxX;
            if (bMinZ < dMinZ) dMinZ = bMinZ;
            if (bMaxZ > dMaxZ) dMaxZ = bMaxZ;
        }

        ExpandFromBasin(activeSubBasin);
        foreach (UnifiedSubBasinId id in upstreamFeederIds)
        {
            if (partition.TryGetSubBasin(id, out UnifiedSubBasinDescriptor feeder) && feeder is not null)
                ExpandFromBasin(feeder);
        }

        int spanX = (dMaxX - dMinX + 1) + 2;
        int spanZ = (dMaxZ - dMinZ + 1) + 2;
        gridCellsAxis = Math.Clamp(Math.Max(spanX, spanZ), MinGridCellsAxis, MaxGridCellsAxis);

        double centerX = 0.5 * (dMinX + dMaxX);
        double centerZ = 0.5 * (dMinZ + dMaxZ);
        minL5X = (int)Math.Round(centerX - (gridCellsAxis - 1) * 0.5);
        minL5Z = (int)Math.Round(centerZ - (gridCellsAxis - 1) * 0.5);

        // Keep the player/spawn pin comfortably inside the framed window even on wide watersheds.
        minL5X = Math.Clamp(minL5X, pinL5X - (gridCellsAxis - 2), pinL5X - 1);
        minL5Z = Math.Clamp(minL5Z, pinL5Z - (gridCellsAxis - 2), pinL5Z - 1);
    }

    private void UpdateScaleBar(int gridCellsAxis)
    {
        if (_scaleBg == null)
            return;

        double windowSpanM = gridCellsAxis * WorldGrid.L5Meters.Meters().ToDisplayDouble();
        double barMiles = windowSpanM <= 3200.0 ? 0.5 : (windowSpanM <= 6800.0 ? 1.0 : 2.0);
        float barPx = (float)((barMiles * 1609.344 / windowSpanM) * _mapDisplaySizePx);
        float boxWidthPx = Math.Max(60f, barPx + 16f);
        float boxX = 10f;
        float boxY = _mapDisplaySizePx - 34f;

        _scaleBg.Position = new Vector2(boxX, boxY);
        _scaleBg.Size = new Vector2(boxWidthPx, 24f);

        _scaleLabel.Text = barMiles < 0.99 ? "0.5 mi" : string.Create(CultureInfo.InvariantCulture, $"{barMiles:0} mi");
        _scaleLabel.Position = new Vector2(boxX, boxY);
        _scaleLabel.Size = new Vector2(boxWidthPx, 15f);

        float lineX = boxX + (boxWidthPx - barPx) * 0.5f;
        float lineY = boxY + 18f;
        _scaleBarLine.Position = new Vector2(lineX, lineY);
        _scaleBarLine.Size = new Vector2(barPx, 2f);
        _scaleTickLeft.Position = new Vector2(lineX, lineY - 4f);
        _scaleTickRight.Position = new Vector2(lineX + barPx - 2f, lineY - 4f);
    }

    private void RenderMapTexture(
        TerrainField terrain,
        double pinWorldXMeters,
        double pinWorldZMeters,
        float riverIntensityFrac,
        out double watershedSqMi)
    {
        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        Meter pinX = Meter.Create(pinWorldXMeters);
        Meter pinZ = Meter.Create(pinWorldZMeters);
        UnifiedWatershedPartitionResult partition = stageB.GetL8SubBasins(
            pinX, pinZ,
            out _,
            out UnifiedSubBasinDescriptor activeSubBasin,
            out HashSet<UnifiedSubBasinId> upstreamFeederIds,
            includeUpstreamFeedersInL8: true);
        watershedSqMi = partition.FullWatershedAreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile;

        ComputeAutoFrameWindow(
            partition, activeSubBasin, upstreamFeederIds,
            pinWorldXMeters, pinWorldZMeters,
            out int minL5X, out int minL5Z, out int gridCellsAxis);
        UpdateScaleBar(gridCellsAxis);

        int subCellsAxis = gridCellsAxis * SubCellsPerMacro;
        long minL3X = WorldGrid.FirstDescendantCoord((long)minL5X, 2);
        long minL3Z = WorldGrid.FirstDescendantCoord((long)minL5Z, 2);
        float subCellSizeM = (float)WorldGrid.L3Meters.Meters().ToDisplayDouble();
        VoronoiRockiesTerrain voronoi = terrain.VoronoiTerrain;

        float peakQ = 0f;
        for (int sz = 0; sz < subCellsAxis; sz++)
        {
            long l3z = minL3Z + sz;
            Meter wz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3z);
            int rowBase = sz * subCellsAxis;
            for (int sx = 0; sx < subCellsAxis; sx++)
            {
                long l3x = minL3X + sx;
                Meter wx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, l3x);
                int idx = rowBase + sx;

                VoronoiRockiesSample vs = voronoi.SampleAt(wx, wz);
                float elevM = (float)vs.LocalElevationMeters.Meters().ToDisplayDouble();
                float carvedDeltaM = 0f;
                float qM3s = (float)vs.MeanAnnualDischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                float tarnDepthM = (float)vs.CirqueTarnDepthMeters.Meters().ToDisplayDouble();

                bool solved = stageB.TrySampleSolvedAt(wx, wz, includeGeology: false, flowScaleFrac: Fraction.One, out LocalFluvialSample fluvial);
                if (solved)
                {
                    elevM = (float)fluvial.SurfaceElevMeters.Meters().ToDisplayDouble();
                    carvedDeltaM = -(float)fluvial.BedCarveMeters.Meters().ToDisplayDouble();
                    float fluvialQ = (float)fluvial.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                    if (fluvialQ > qM3s)
                        qM3s = fluvialQ;
                }

                bool isActiveWs = false;
                ulong basinKey = 0UL;
                if (partition.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor desc) && desc is not null)
                {
                    basinKey = unchecked((ulong)desc.Id.GetHashCode());
                    isActiveWs = desc.Id.Equals(activeSubBasin.Id) || upstreamFeederIds.Contains(desc.Id);
                    if (!solved && stageB.IsSubBasinSolved(desc.Id))
                        solved = true;
                }

                _subStates[idx] = solved ? CellStateStageBSolved : CellStateStageA;
                _subIsActiveWatershed[idx] = isActiveWs;
                _subBasinKeys[idx] = basinKey;
                _elevMeters[idx] = elevM;
                _carvedDeltaMeters[idx] = carvedDeltaM;
                _dischargeM3PerSec[idx] = qM3s;
                _lakeDepthMeters[idx] = tarnDepthM;
                if (qM3s > peakQ)
                    peakQ = qM3s;
            }
        }
        _lastPeakQ = peakQ;

        // Precompute smooth NW directional hillshade on the L3 (54 m) grid.
        for (int sz = 0; sz < subCellsAxis; sz++)
        {
            int rowBase = sz * subCellsAxis;
            int szM = Math.Max(0, sz - 1);
            int szP = Math.Min(subCellsAxis - 1, sz + 1);
            for (int sx = 0; sx < subCellsAxis; sx++)
            {
                int sxM = Math.Max(0, sx - 1);
                int sxP = Math.Min(subCellsAxis - 1, sx + 1);
                float eL = _elevMeters[rowBase + sxM];
                float eR = _elevMeters[rowBase + sxP];
                float eU = _elevMeters[szM * subCellsAxis + sx];
                float eD = _elevMeters[szP * subCellsAxis + sx];
                float gx = (eR - eL) / (2f * subCellSizeM);
                float gz = (eD - eU) / (2f * subCellSizeM);
                _subShade[rowBase + sx] = Math.Clamp(1.0f - (gx * 0.65f + gz * 0.65f) * 1.15f, 0.58f, 1.32f);
            }
        }

        // Crisp L5 (486 m) grid lines at exact macro-cell boundaries.
        Array.Clear(_gridLineMask, 0, _gridLineMask.Length);
        for (int k = 1; k < gridCellsAxis; k++)
        {
            int linePx = Math.Clamp((int)Math.Round(k * (double)MapImageSize / gridCellsAxis), 0, MapImageSize - 1);
            _gridLineMask[linePx] = true;
        }

        double l5SpanM = WorldGrid.L5Meters.Meters().ToDisplayDouble();
        double windowSpanM = gridCellsAxis * l5SpanM;
        float metersPerPx = (float)Math.Max(windowSpanM / MapImageSize, 1.0);
        float valleyDatumM = (float)terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();

        float invMapSize = 1.0f / MapImageSize;
        for (int py = 0; py < MapImageSize; py++)
        {
            float fz = ((py + 0.5f) * invMapSize) * subCellsAxis - 0.5f;
            int sz0 = Math.Clamp((int)MathF.Floor(fz), 0, subCellsAxis - 1);
            int sz1 = Math.Min(subCellsAxis - 1, sz0 + 1);
            float tz = Math.Clamp(fz - sz0, 0f, 1f);
            int szCenter = Math.Clamp((int)MathF.Round(fz), 0, subCellsAxis - 1);
            bool gridY = _gridLineMask[py];
            int dstRow = py * MapImageSize * 3;

            for (int px = 0; px < MapImageSize; px++)
            {
                float fx = ((px + 0.5f) * invMapSize) * subCellsAxis - 0.5f;
                int sx0 = Math.Clamp((int)MathF.Floor(fx), 0, subCellsAxis - 1);
                int sx1 = Math.Min(subCellsAxis - 1, sx0 + 1);
                float tx = Math.Clamp(fx - sx0, 0f, 1f);
                int sxCenter = Math.Clamp((int)MathF.Round(fx), 0, subCellsAxis - 1);

                int i00 = sz0 * subCellsAxis + sx0;
                int i10 = sz0 * subCellsAxis + sx1;
                int i01 = sz1 * subCellsAxis + sx0;
                int i11 = sz1 * subCellsAxis + sx1;
                int ic = szCenter * subCellsAxis + sxCenter;

                float w00 = (1f - tx) * (1f - tz);
                float w10 = tx * (1f - tz);
                float w01 = (1f - tx) * tz;
                float w11 = tx * tz;

                float e = _elevMeters[i00] * w00 + _elevMeters[i10] * w10 + _elevMeters[i01] * w01 + _elevMeters[i11] * w11;
                float shade = _subShade[i00] * w00 + _subShade[i10] * w10 + _subShade[i01] * w01 + _subShade[i11] * w11;
                float carvedDelta = _carvedDeltaMeters[i00] * w00 + _carvedDeltaMeters[i10] * w10 + _carvedDeltaMeters[i01] * w01 + _carvedDeltaMeters[i11] * w11;
                float lakeDepth = _lakeDepthMeters[i00] * w00 + _lakeDepthMeters[i10] * w10 + _lakeDepthMeters[i01] * w01 + _lakeDepthMeters[i11] * w11;
                float q = _dischargeM3PerSec[i00] * w00 + _dischargeM3PerSec[i10] * w10 + _dischargeM3PerSec[i01] * w01 + _dischargeM3PerSec[i11] * w11;

                float aslM = ToEffectiveAslMeters(e, valleyDatumM);
                byte state = _subStates[ic];
                int p = dstRow + px * 3;
                byte r, g, b;

                if (state == CellStateStageA)
                {
                    float t = NormalizeElevAsl(aslM);
                    float contour = MathF.Abs((aslM % 60f) - 30f) < 3.5f ? 0.88f : 1.0f;
                    float topoShade = 0.85f + 0.15f * shade;
                    float rf = (34f + t * 44f) * contour * topoShade;
                    float gf = (46f + t * 54f) * contour * topoShade;
                    float bf = (64f + t * 68f) * contour * topoShade;

                    if (lakeDepth > 0.05f)
                    {
                        rf = Mathf.Lerp(rf, 30f, 0.55f);
                        gf = Mathf.Lerp(gf, 132f, 0.55f);
                        bf = Mathf.Lerp(bf, 158f, 0.55f);
                    }
                    else if (q > 0.05f)
                    {
                        float qAlpha = Math.Clamp(MathF.Log10(1f + q * 4f) / 2.2f, 0.15f, 0.65f) * riverIntensityFrac;
                        rf = Mathf.Lerp(rf, 58f, qAlpha);
                        gf = Mathf.Lerp(gf, 132f, qAlpha);
                        bf = Mathf.Lerp(bf, 198f, qAlpha);
                    }

                    r = GodotMath.ClampByte(rf / 255f);
                    g = GodotMath.ClampByte(gf / 255f);
                    b = GodotMath.ClampByte(bf / 255f);
                }
                else
                {
                    // 5-Zone USGS Colorado Rockies hypsometric palette over true [2,420..4,400 m] ASL.
                    float rf, gf, bf;
                    if (aslM < 2800f)
                    {
                        float k = Math.Clamp((aslM - 2420f) / 380f, 0f, 1f);
                        rf = Mathf.Lerp(136f, 84f, k);
                        gf = Mathf.Lerp(132f, 112f, k);
                        bf = Mathf.Lerp(94f, 68f, k);
                    }
                    else if (aslM < 3350f)
                    {
                        float k = (aslM - 2800f) / 550f;
                        rf = Mathf.Lerp(84f, 44f, k);
                        gf = Mathf.Lerp(112f, 76f, k);
                        bf = Mathf.Lerp(68f, 52f, k);
                    }
                    else if (aslM < 3650f)
                    {
                        float k = (aslM - 3350f) / 300f;
                        rf = Mathf.Lerp(44f, 134f, k);
                        gf = Mathf.Lerp(76f, 128f, k);
                        bf = Mathf.Lerp(52f, 98f, k);
                    }
                    else if (aslM < 4050f)
                    {
                        float k = (aslM - 3650f) / 400f;
                        rf = Mathf.Lerp(134f, 158f, k);
                        gf = Mathf.Lerp(128f, 162f, k);
                        bf = Mathf.Lerp(98f, 168f, k);
                    }
                    else
                    {
                        float k = Math.Clamp((aslM - 4050f) / 350f, 0f, 1f);
                        rf = Mathf.Lerp(158f, 236f, k);
                        gf = Mathf.Lerp(162f, 240f, k);
                        bf = Mathf.Lerp(168f, 246f, k);
                    }

                    rf *= shade;
                    gf *= shade;
                    bf *= shade;

                    // Carved valley darkening from Stage B fluvial incision
                    float incision = Math.Max(0f, -carvedDelta);
                    if (incision > 0.1f)
                    {
                        float incFrac = Math.Clamp(incision / 38.0f, 0f, 1f);
                        rf *= 1.0f - incFrac * 0.42f;
                        gf *= 1.0f - incFrac * 0.36f;
                        bf *= 1.0f - incFrac * 0.22f;
                    }

                    // Teal alpine cirque tarns
                    if (lakeDepth > 0.05f)
                    {
                        float lakeK = Math.Clamp(lakeDepth / 18.0f, 0.25f, 1.0f);
                        float lakeBlend = Math.Clamp((lakeDepth - 0.05f) / 0.20f, 0.35f, 1.0f);
                        rf = Mathf.Lerp(rf, Mathf.Lerp(36f, 18f, lakeK), lakeBlend);
                        gf = Mathf.Lerp(gf, Mathf.Lerp(164f, 120f, lakeK), lakeBlend);
                        bf = Mathf.Lerp(bf, Mathf.Lerp(184f, 156f, lakeK), lakeBlend);
                    }

                    // Physical Hey & Thorne (1986) bankfull river width W(Q) = 2.73 * sqrt(Q) scaled to map pixel footprint
                    if (q > 0.025f)
                    {
                        float physWidthM = 2.73f * MathF.Sqrt(q);
                        float pxCoverage = Math.Clamp(physWidthM / metersPerPx, 0.0f, 1.0f);
                        float qCenter = _dischargeM3PerSec[ic];
                        float sharpCore = qCenter > 0.025f
                            ? GodotMath.SmoothStep01(0.32f, 0.88f, q / MathF.Max(qCenter, 0.025f))
                            : 0.0f;
                        float riverAlpha = Math.Clamp((0.28f + 0.72f * MathF.Pow(pxCoverage, 0.55f)) * sharpCore * riverIntensityFrac, 0f, 0.96f);
                        float qTone = Math.Clamp(MathF.Log10(1f + q * 8f) / MathF.Log10(1f + 40f), 0f, 1f);
                        float tr = Mathf.Lerp(46f, 124f, qTone);
                        float tg = Mathf.Lerp(142f, 212f, qTone);
                        float tb = Mathf.Lerp(222f, 255f, qTone);
                        rf = Mathf.Lerp(rf, tr, riverAlpha);
                        gf = Mathf.Lerp(gf, tg, riverAlpha);
                        bf = Mathf.Lerp(bf, tb, riverAlpha);
                    }

                    // Subtle warm ridgeline outline along active watershed divide boundary
                    if (_subIsActiveWatershed[ic])
                    {
                        bool onDivide = (sxCenter > 0 && !_subIsActiveWatershed[ic - 1])
                            || (sxCenter + 1 < subCellsAxis && !_subIsActiveWatershed[ic + 1])
                            || (szCenter > 0 && !_subIsActiveWatershed[ic - subCellsAxis])
                            || (szCenter + 1 < subCellsAxis && !_subIsActiveWatershed[ic + subCellsAxis]);
                        if (onDivide)
                        {
                            rf = Mathf.Lerp(rf, 232f, 0.35f);
                            gf = Mathf.Lerp(gf, 198f, 0.35f);
                            bf = Mathf.Lerp(bf, 118f, 0.35f);
                        }
                    }

                    r = GodotMath.ClampByte(rf / 255f);
                    g = GodotMath.ClampByte(gf / 255f);
                    b = GodotMath.ClampByte(bf / 255f);
                }

                bool grid = gridY || _gridLineMask[px];
                if (grid)
                {
                    _rgb[p + 0] = GodotMath.ClampByte((r * 0.74f + 30f) / 255f);
                    _rgb[p + 1] = GodotMath.ClampByte((g * 0.74f + 38f) / 255f);
                    _rgb[p + 2] = GodotMath.ClampByte((b * 0.74f + 48f) / 255f);
                }
                else
                {
                    _rgb[p + 0] = r;
                    _rgb[p + 1] = g;
                    _rgb[p + 2] = b;
                }
            }
        }

        // Draw crisp amber/red crosshair pin at player/spawn position
        double originWorldX = WorldGrid.CoordMinMeters(WorldGridLevel.L5, minL5X).Meters().ToDisplayDouble();
        double originWorldZ = WorldGrid.CoordMinMeters(WorldGridLevel.L5, minL5Z).Meters().ToDisplayDouble();
        int pinPx = Math.Clamp((int)Math.Round(((pinWorldXMeters - originWorldX) / windowSpanM) * MapImageSize), 7, MapImageSize - 8);
        int pinPy = Math.Clamp((int)Math.Round(((pinWorldZMeters - originWorldZ) / windowSpanM) * MapImageSize), 7, MapImageSize - 8);

        DrawCrosshairPin(pinPx, pinPy);

        _mapImage.SetData(MapImageSize, MapImageSize, false, Image.Format.Rgb8, _rgb);
        _mapTexture.Update(_mapImage);
    }

    private void DrawCrosshairPin(int cx, int cy)
    {
        void SetPx(int x, int y, byte r, byte g, byte b)
        {
            if ((uint)x >= MapImageSize || (uint)y >= MapImageSize)
                return;
            int p = (y * MapImageSize + x) * 3;
            _rgb[p + 0] = r;
            _rgb[p + 1] = g;
            _rgb[p + 2] = b;
        }

        for (int o = -7; o <= 7; o++)
        {
            SetPx(cx + o, cy - 1, 14, 14, 18);
            SetPx(cx + o, cy + 1, 14, 14, 18);
            SetPx(cx - 1, cy + o, 14, 14, 18);
            SetPx(cx + 1, cy + o, 14, 14, 18);
        }
        for (int o = -6; o <= 6; o++)
        {
            SetPx(cx + o, cy, 255, 178, 44);
            SetPx(cx, cy + o, 255, 178, 44);
        }
        SetPx(cx, cy, 255, 72, 48);
        SetPx(cx + 1, cy, 255, 72, 48);
        SetPx(cx, cy + 1, 255, 72, 48);
        SetPx(cx + 1, cy + 1, 255, 72, 48);
    }

    private static float ToEffectiveAslMeters(float elevM, float valleyDatumM)
        => valleyDatumM + elevM;

    private static float NormalizeElevAsl(float aslM)
        => Math.Clamp((aslM - 2420f) / 1980f, 0f, 1f);
}
