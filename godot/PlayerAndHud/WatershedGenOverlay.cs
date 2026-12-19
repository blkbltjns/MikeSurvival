using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Topographic watershed map overlay rendered read-only from detailed solved terrain
/// (<see cref="StageBCoverageManager"/>) and lock-free rough terrain (<see cref="VoronoiRockiesTerrain"/>).
/// Shows live startup world-loading progress and can be toggled during gameplay with <c>M</c>.
/// </summary>
public partial class WatershedGenOverlay : CanvasLayer
{
    private const int MinGridCellsAxis = 7;
    private const int MaxGridCellsAxis = 15;
    private const int SubCellsPerMacro = WorldGrid.L3PerL5Axis;            // 9 (486 m / 54 m)
    private const int MaxSubCellsAxis = MaxGridCellsAxis * SubCellsPerMacro; // 135
    private const int MapImageSize = 576;
    private const double SqMetersPerSqMile = 2_589_988.110336;

    private const byte CellStateRough = 1;
    private const byte CellStateDetailed = 2;

    private static readonly Color LoadingFooterColor = new(0.92f, 0.96f, 1.0f);
    private static readonly Color MapFooterColor = new(0.76f, 0.82f, 0.90f);

    private readonly byte[] _subStates = new byte[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly bool[] _subIsActiveWatershed = new bool[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _elevMeters = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _incisionMeters = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly float[] _subShade = new float[MaxSubCellsAxis * MaxSubCellsAxis];
    private readonly bool[] _gridLineMask = new bool[MapImageSize];
    private readonly byte[] _rgb = new byte[MapImageSize * MapImageSize * 3];
    private readonly HashSet<(long, long)> _activeWatershedCells = new();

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
    private double _lastMapRenderXMeters = double.NaN;
    private double _lastMapRenderZMeters = double.NaN;
    private int _lastSolvedL3Count = -1;
    private double _cachedWatershedSqMi;
    private string _lastHeaderText = "";
    private string _lastFooterText = "";
    private float _mapDisplaySizePx = 560.0f;
    private float _progressBarWidthPx = 560.0f;
    private bool _built;

    public bool IsIntroActive { get; private set; }
    public bool IsGameplayMapOpen { get; private set; }

    public override void _ExitTree()
    {
        if (_mapRect != null && IsInstanceValid(_mapRect))
            _mapRect.Texture = null;
        if (_mapTexture != null && IsInstanceValid(_mapTexture))
            _mapTexture.Dispose();
        if (_mapImage != null && IsInstanceValid(_mapImage))
            _mapImage.Dispose();
        _mapTexture = null!;
        _mapImage = null!;
    }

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
            Math.Clamp(viewSize.Y - 150.0f, 440.0f, 720.0f),
            Math.Max(360.0f, viewSize.X - 80.0f));
        _mapDisplaySizePx = mapDisplaySize;
        _progressBarWidthPx = mapDisplaySize;

        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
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
            ContentMarginLeft = 22.0f,
            ContentMarginRight = 22.0f,
            ContentMarginTop = 16.0f,
            ContentMarginBottom = 16.0f,
        });
        center.AddChild(_panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        _panel.AddChild(vbox);

        _headerLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 24.0f),
        };
        _headerLabel.AddThemeFontSizeOverride("font_size", 15);
        _headerLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        vbox.AddChild(_headerLabel);

        var mapFrame = new PanelContainer { CustomMinimumSize = new Vector2(mapDisplaySize, mapDisplaySize) };
        mapFrame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.07f, 1.0f),
            BorderColor = new Color(0.35f, 0.44f, 0.54f, 0.65f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
        });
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

        var overlayHolder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        mapFrame.AddChild(overlayHolder);

        overlayHolder.AddChild(new ColorRect
        {
            Position = new Vector2(mapDisplaySize * 0.5f - 14.0f, 6.0f),
            Size = new Vector2(28.0f, 20.0f),
            Color = new Color(0.04f, 0.06f, 0.09f, 0.80f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });

        var compassLabel = new Label
        {
            Text = "N",
            Position = new Vector2(mapDisplaySize * 0.5f - 14.0f, 6.0f),
            Size = new Vector2(28.0f, 20.0f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        compassLabel.AddThemeFontSizeOverride("font_size", 12);
        compassLabel.AddThemeColorOverride("font_color", new Color(0.95f, 0.78f, 0.34f));
        overlayHolder.AddChild(compassLabel);

        _scaleBg = new ColorRect
        {
            Position = new Vector2(10.0f, mapDisplaySize - 34.0f),
            Size = new Vector2(120.0f, 24.0f),
            Color = new Color(0.04f, 0.06f, 0.09f, 0.84f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleBg);

        _scaleLabel = new Label
        {
            Text = "1 mi",
            Position = new Vector2(10.0f, mapDisplaySize - 34.0f),
            Size = new Vector2(120.0f, 16.0f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _scaleLabel.AddThemeFontSizeOverride("font_size", 11);
        _scaleLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.95f, 0.98f));
        overlayHolder.AddChild(_scaleLabel);

        Color scaleBarColor = new(0.92f, 0.95f, 0.98f, 0.95f);
        _scaleBarLine = new ColorRect
        {
            Position = new Vector2(18.0f, mapDisplaySize - 16.0f),
            Size = new Vector2(104.0f, 2.0f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleBarLine);

        _scaleTickLeft = new ColorRect
        {
            Position = new Vector2(18.0f, mapDisplaySize - 20.0f),
            Size = new Vector2(2.0f, 6.0f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleTickLeft);

        _scaleTickRight = new ColorRect
        {
            Position = new Vector2(120.0f, mapDisplaySize - 20.0f),
            Size = new Vector2(2.0f, 6.0f),
            Color = scaleBarColor,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        overlayHolder.AddChild(_scaleTickRight);

        _progressTrack = new Control { CustomMinimumSize = new Vector2(mapDisplaySize, 8.0f) };
        _progressTrack.AddChild(new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(mapDisplaySize, 8.0f),
            Color = new Color(1.0f, 1.0f, 1.0f, 0.12f),
        });
        _progressFill = new ColorRect
        {
            Position = Vector2.Zero,
            Size = new Vector2(0.0f, 8.0f),
            Color = new Color(0.32f, 0.78f, 0.98f),
        };
        _progressTrack.AddChild(_progressFill);
        vbox.AddChild(_progressTrack);

        _legendLabel = new Label
        {
            Text = "Relief: Valley -> Ridge -> Peak   |   Slate: Rough terrain   |   + Position",
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 18.0f),
        };
        _legendLabel.AddThemeFontSizeOverride("font_size", 11);
        _legendLabel.AddThemeColorOverride("font_color", new Color(0.68f, 0.74f, 0.82f));
        vbox.AddChild(_legendLabel);

        _footerLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(mapDisplaySize, 24.0f),
        };
        _footerLabel.AddThemeFontSizeOverride("font_size", 14);
        _footerLabel.AddThemeColorOverride("font_color", LoadingFooterColor);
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
        IsGameplayMapOpen = false;
        Visible = true;
        _backdrop.Color = new Color(0.03f, 0.04f, 0.06f, 0.94f);
        _progressTrack.Visible = true;
        _footerLabel.AddThemeColorOverride("font_color", LoadingFooterColor);

        SetLoadingProgress(progress01, statusText);
    }

    public void SetLoadingProgress(float progress01, string statusText)
    {
        if (!IsIntroActive)
            return;

        float clamped = Math.Clamp(progress01, 0.0f, 1.0f);
        _progressFill.Size = new Vector2(_progressBarWidthPx * clamped, 8.0f);
        SetFooterText(statusText);

        if (_terrain != null)
        {
            StageBCoverageManager stageB = _terrain.StageBCoverage;
            double solvedSqMi = stageB.CachedL3ContainerCount * (WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile);
            SetHeaderText(string.Create(CultureInfo.InvariantCulture,
                $"ENTERING VALLEY  |  Loading {(int)Math.Round(clamped * 100.0f)}%  |  Detailed terrain: {solvedSqMi:0.0} sq mi"));
        }
    }

    public void RefreshCurrentMapSnapshot()
    {
        if (_terrain == null)
            return;
        RenderMapTexture(_terrain, _anchorWorldXMeters, _anchorWorldZMeters, out _);
    }

    public void DismissIntro()
    {
        if (!IsIntroActive)
            return;

        IsIntroActive = false;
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
            _footerLabel.AddThemeColorOverride("font_color", MapFooterColor);
            _lastMapRenderXMeters = double.NaN;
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
        _lastMapRenderXMeters = double.NaN;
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

        StageBCoverageManager stageB = terrain.StageBCoverage;
        int solvedL3 = stageB.CachedL3ContainerCount;

        double dx = px - _lastMapRenderXMeters;
        double dz = pz - _lastMapRenderZMeters;
        bool movedEnough = double.IsNaN(_lastMapRenderXMeters) || (dx * dx + dz * dz >= 10.0 * 10.0);
        bool countsChanged = solvedL3 != _lastSolvedL3Count;

        double watershedSqMi;
        if (movedEnough || countsChanged)
        {
            _lastMapRenderXMeters = px;
            _lastMapRenderZMeters = pz;
            _lastSolvedL3Count = solvedL3;
            RenderMapTexture(terrain, px, pz, out watershedSqMi);
            _cachedWatershedSqMi = watershedSqMi;
        }
        else
        {
            watershedSqMi = _cachedWatershedSqMi;
        }

        double solvedSqMi = solvedL3 * (WorldGrid.L3AreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile);
        double pxFt = DisplayUnits.MetersToFeet(px);
        double pzFt = DisplayUnits.MetersToFeet(pz);

        SetHeaderText(string.Create(CultureInfo.InvariantCulture,
            $"WATERSHED MAP  |  Detailed terrain: {solvedSqMi:0.0} sq mi  |  Watershed: {watershedSqMi:0.0} sq mi"));
        SetFooterText(string.Create(CultureInfo.InvariantCulture,
            $"Position: ({pxFt:0}, {pzFt:0}) ft  |  Press [M] or [Esc] to close"));
    }

    private void SetHeaderText(string text)
    {
        if (string.Equals(_lastHeaderText, text, StringComparison.Ordinal))
            return;
        _lastHeaderText = text;
        _headerLabel.Text = text;
    }

    private void SetFooterText(string text)
    {
        if (string.Equals(_lastFooterText, text, StringComparison.Ordinal))
            return;
        _lastFooterText = text;
        _footerLabel.Text = text;
    }

    private static void ComputeAutoFrameWindow(
        UnifiedSubBasinDescriptor activeSubBasin,
        double pinWorldXMeters,
        double pinWorldZMeters,
        out int minL5X,
        out int minL5Z,
        out int gridCellsAxis)
    {
        int pinL5X = WorldGrid.WorldToCoord(WorldGridLevel.L5, Meter.Create(pinWorldXMeters));
        int pinL5Z = WorldGrid.WorldToCoord(WorldGridLevel.L5, Meter.Create(pinWorldZMeters));

        int dMinX = Math.Min(pinL5X, (int)WorldGrid.ParentCoord(activeSubBasin.MinL3Ix, 2));
        int dMaxX = Math.Max(pinL5X, (int)WorldGrid.ParentCoord(activeSubBasin.MaxL3Ix, 2));
        int dMinZ = Math.Min(pinL5Z, (int)WorldGrid.ParentCoord(activeSubBasin.MinL3Iz, 2));
        int dMaxZ = Math.Max(pinL5Z, (int)WorldGrid.ParentCoord(activeSubBasin.MaxL3Iz, 2));

        int spanX = (dMaxX - dMinX + 1) + 2;
        int spanZ = (dMaxZ - dMinZ + 1) + 2;
        gridCellsAxis = Math.Clamp(Math.Max(spanX, spanZ), MinGridCellsAxis, MaxGridCellsAxis);

        double centerX = 0.5 * (dMinX + dMaxX);
        double centerZ = 0.5 * (dMinZ + dMaxZ);
        minL5X = (int)Math.Round(centerX - (gridCellsAxis - 1) * 0.5);
        minL5Z = (int)Math.Round(centerZ - (gridCellsAxis - 1) * 0.5);

        minL5X = Math.Clamp(minL5X, pinL5X - (gridCellsAxis - 2), pinL5X - 1);
        minL5Z = Math.Clamp(minL5Z, pinL5Z - (gridCellsAxis - 2), pinL5Z - 1);
    }

    private void UpdateScaleBar(int gridCellsAxis)
    {
        if (_scaleBg == null)
            return;

        double windowSpanMeters = gridCellsAxis * WorldGrid.L5Meters.Meters().ToDisplayDouble();
        double barMiles = windowSpanMeters <= 6800.0 ? 1.0 : 2.0;
        float barPx = (float)((barMiles * 1609.344 / windowSpanMeters) * _mapDisplaySizePx);
        float boxWidthPx = Math.Max(60.0f, barPx + 16.0f);
        const float boxX = 10.0f;
        float boxY = _mapDisplaySizePx - 34.0f;

        _scaleBg.Position = new Vector2(boxX, boxY);
        _scaleBg.Size = new Vector2(boxWidthPx, 24.0f);

        _scaleLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{barMiles:0} mi");
        _scaleLabel.Position = new Vector2(boxX, boxY);
        _scaleLabel.Size = new Vector2(boxWidthPx, 15.0f);

        float lineX = boxX + (boxWidthPx - barPx) * 0.5f;
        float lineY = boxY + 18.0f;
        _scaleBarLine.Position = new Vector2(lineX, lineY);
        _scaleBarLine.Size = new Vector2(barPx, 2.0f);
        _scaleTickLeft.Position = new Vector2(lineX, lineY - 4.0f);
        _scaleTickRight.Position = new Vector2(lineX + barPx - 2.0f, lineY - 4.0f);
    }

    private void RenderMapTexture(
        TerrainField terrain,
        double pinWorldXMeters,
        double pinWorldZMeters,
        out double watershedSqMi)
    {
        StageBCoverageManager stageB = terrain.StageBCoverage;
        Meter pinX = Meter.Create(pinWorldXMeters);
        Meter pinZ = Meter.Create(pinWorldZMeters);
        long ix = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, pinX);
        long iz = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, pinZ);
        UnifiedSubBasinDescriptor domain = stageB.GetCanonicalSurvey(ix, iz).WatershedAt(ix, iz);
        _activeWatershedCells.Clear();
        for (int i = 0; i < domain.InteriorL3Cells.Length; i++)
            _activeWatershedCells.Add(domain.InteriorL3Cells[i]);

        watershedSqMi = domain.DrainageAreaM2.SquareMeters().ToDisplayDouble() / SqMetersPerSqMile;
        ComputeAutoFrameWindow(domain,
            pinWorldXMeters, pinWorldZMeters,
            out int minL5X, out int minL5Z, out int gridCellsAxis);
        UpdateScaleBar(gridCellsAxis);

        int subCellsAxis = gridCellsAxis * SubCellsPerMacro;
        long minL3X = WorldGrid.FirstDescendantCoord((long)minL5X, 2);
        long minL3Z = WorldGrid.FirstDescendantCoord((long)minL5Z, 2);
        float subCellSizeMeters = (float)WorldGrid.L3Meters.Meters().ToDisplayDouble();
        VoronoiRockiesTerrain voronoi = terrain.VoronoiTerrain;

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

                // Strictly read-only: check solved detailed terrain first, then lock-free non-solving horizon elevation.
                float elevMeters;
                float incisionMeters = 0.0f;
                bool solved = stageB.TrySampleSolvedAt(wx, wz, includeGeology: false, out LocalFluvialSample fluvial);
                if (solved)
                {
                    elevMeters = (float)fluvial.SurfaceElevMeters.Meters().ToDisplayDouble();
                    incisionMeters = MathF.Max(0.0f, (float)fluvial.BedCarveMeters.Meters().ToDisplayDouble());
                }
                else
                {
                    elevMeters = (float)voronoi.SampleHorizonElevationLocalMeters(wx, wz).Meters().ToDisplayDouble();
                }

                _subStates[idx] = solved ? CellStateDetailed : CellStateRough;
                _subIsActiveWatershed[idx] = _activeWatershedCells.Contains((l3x, l3z));
                _elevMeters[idx] = elevMeters;
                _incisionMeters[idx] = incisionMeters;
            }
        }

        // Precompute smooth NW directional hillshade on the 54 m sub-cell grid.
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
                float gx = (eR - eL) / (2.0f * subCellSizeMeters);
                float gz = (eD - eU) / (2.0f * subCellSizeMeters);
                _subShade[rowBase + sx] = Math.Clamp(1.0f - (gx * 0.65f + gz * 0.65f) * 1.15f, 0.58f, 1.32f);
            }
        }

        Array.Clear(_gridLineMask, 0, _gridLineMask.Length);
        for (int k = 1; k < gridCellsAxis; k++)
        {
            int linePx = Math.Clamp((int)Math.Round(k * (double)MapImageSize / gridCellsAxis), 0, MapImageSize - 1);
            _gridLineMask[linePx] = true;
        }

        double l5SpanMeters = WorldGrid.L5Meters.Meters().ToDisplayDouble();
        double windowSpanMeters = gridCellsAxis * l5SpanMeters;
        float valleyDatumMeters = (float)terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble();

        float invMapSize = 1.0f / MapImageSize;
        for (int py = 0; py < MapImageSize; py++)
        {
            float fz = ((py + 0.5f) * invMapSize) * subCellsAxis - 0.5f;
            int sz0 = Math.Clamp((int)MathF.Floor(fz), 0, subCellsAxis - 1);
            int sz1 = Math.Min(subCellsAxis - 1, sz0 + 1);
            float tz = Math.Clamp(fz - sz0, 0.0f, 1.0f);
            int szCenter = Math.Clamp((int)MathF.Round(fz), 0, subCellsAxis - 1);
            bool gridY = _gridLineMask[py];
            int dstRow = py * MapImageSize * 3;

            for (int px = 0; px < MapImageSize; px++)
            {
                float fx = ((px + 0.5f) * invMapSize) * subCellsAxis - 0.5f;
                int sx0 = Math.Clamp((int)MathF.Floor(fx), 0, subCellsAxis - 1);
                int sx1 = Math.Min(subCellsAxis - 1, sx0 + 1);
                float tx = Math.Clamp(fx - sx0, 0.0f, 1.0f);
                int sxCenter = Math.Clamp((int)MathF.Round(fx), 0, subCellsAxis - 1);

                int i00 = sz0 * subCellsAxis + sx0;
                int i10 = sz0 * subCellsAxis + sx1;
                int i01 = sz1 * subCellsAxis + sx0;
                int i11 = sz1 * subCellsAxis + sx1;
                int ic = szCenter * subCellsAxis + sxCenter;

                float w00 = (1.0f - tx) * (1.0f - tz);
                float w10 = tx * (1.0f - tz);
                float w01 = (1.0f - tx) * tz;
                float w11 = tx * tz;

                float e = _elevMeters[i00] * w00 + _elevMeters[i10] * w10 + _elevMeters[i01] * w01 + _elevMeters[i11] * w11;
                float shade = _subShade[i00] * w00 + _subShade[i10] * w10 + _subShade[i01] * w01 + _subShade[i11] * w11;
                float incision = _incisionMeters[i00] * w00 + _incisionMeters[i10] * w10 + _incisionMeters[i01] * w01 + _incisionMeters[i11] * w11;

                float aslMeters = valleyDatumMeters + e;
                byte state = _subStates[ic];
                int p = dstRow + px * 3;
                float rf, gf, bf;

                if (state == CellStateRough)
                {
                    float t = NormalizeElevAsl(aslMeters);
                    float contour = MathF.Abs((aslMeters % 60.0f) - 30.0f) < 3.5f ? 0.88f : 1.0f;
                    float topoShade = 0.85f + 0.15f * shade;
                    rf = (34.0f + t * 44.0f) * contour * topoShade;
                    gf = (46.0f + t * 54.0f) * contour * topoShade;
                    bf = (64.0f + t * 68.0f) * contour * topoShade;
                }
                else
                {
                    // 5-zone USGS Colorado Rockies hypsometric palette over [2,420..4,400 m] ASL.
                    if (aslMeters < 2800.0f)
                    {
                        float k = Math.Clamp((aslMeters - 2420.0f) / 380.0f, 0.0f, 1.0f);
                        rf = Mathf.Lerp(136.0f, 84.0f, k);
                        gf = Mathf.Lerp(132.0f, 112.0f, k);
                        bf = Mathf.Lerp(94.0f, 68.0f, k);
                    }
                    else if (aslMeters < 3350.0f)
                    {
                        float k = (aslMeters - 2800.0f) / 550.0f;
                        rf = Mathf.Lerp(84.0f, 44.0f, k);
                        gf = Mathf.Lerp(112.0f, 76.0f, k);
                        bf = Mathf.Lerp(68.0f, 52.0f, k);
                    }
                    else if (aslMeters < 3650.0f)
                    {
                        float k = (aslMeters - 3350.0f) / 300.0f;
                        rf = Mathf.Lerp(44.0f, 134.0f, k);
                        gf = Mathf.Lerp(76.0f, 128.0f, k);
                        bf = Mathf.Lerp(52.0f, 98.0f, k);
                    }
                    else if (aslMeters < 4050.0f)
                    {
                        float k = (aslMeters - 3650.0f) / 400.0f;
                        rf = Mathf.Lerp(134.0f, 158.0f, k);
                        gf = Mathf.Lerp(128.0f, 162.0f, k);
                        bf = Mathf.Lerp(98.0f, 168.0f, k);
                    }
                    else
                    {
                        float k = Math.Clamp((aslMeters - 4050.0f) / 350.0f, 0.0f, 1.0f);
                        rf = Mathf.Lerp(158.0f, 236.0f, k);
                        gf = Mathf.Lerp(162.0f, 240.0f, k);
                        bf = Mathf.Lerp(168.0f, 246.0f, k);
                    }

                    rf *= shade;
                    gf *= shade;
                    bf *= shade;

                    if (incision > 0.1f)
                    {
                        float incFrac = Math.Clamp(incision / 38.0f, 0.0f, 1.0f);
                        rf *= 1.0f - incFrac * 0.42f;
                        gf *= 1.0f - incFrac * 0.36f;
                        bf *= 1.0f - incFrac * 0.22f;
                    }
                }

                // Draw warm ridgeline outline along the active watershed divide across both rough and detailed terrain.
                if (_subIsActiveWatershed[ic])
                {
                    bool onDivide = (sxCenter > 0 && !_subIsActiveWatershed[ic - 1])
                        || (sxCenter + 1 < subCellsAxis && !_subIsActiveWatershed[ic + 1])
                        || (szCenter > 0 && !_subIsActiveWatershed[ic - subCellsAxis])
                        || (szCenter + 1 < subCellsAxis && !_subIsActiveWatershed[ic + subCellsAxis]);
                    if (onDivide)
                    {
                        rf = Mathf.Lerp(rf, 232.0f, 0.35f);
                        gf = Mathf.Lerp(gf, 198.0f, 0.35f);
                        bf = Mathf.Lerp(bf, 118.0f, 0.35f);
                    }
                }

                if (gridY || _gridLineMask[px])
                {
                    rf = rf * 0.74f + 30.0f;
                    gf = gf * 0.74f + 38.0f;
                    bf = bf * 0.74f + 48.0f;
                }

                _rgb[p + 0] = ClampChannelByte(rf);
                _rgb[p + 1] = ClampChannelByte(gf);
                _rgb[p + 2] = ClampChannelByte(bf);
            }
        }

        double originWorldX = WorldGrid.CoordMinMeters(WorldGridLevel.L5, minL5X).Meters().ToDisplayDouble();
        double originWorldZ = WorldGrid.CoordMinMeters(WorldGridLevel.L5, minL5Z).Meters().ToDisplayDouble();
        int pinPx = Math.Clamp((int)Math.Round(((pinWorldXMeters - originWorldX) / windowSpanMeters) * MapImageSize), 7, MapImageSize - 8);
        int pinPy = Math.Clamp((int)Math.Round(((pinWorldZMeters - originWorldZ) / windowSpanMeters) * MapImageSize), 7, MapImageSize - 8);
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

    private static byte ClampChannelByte(float value)
        => float.IsNaN(value) || value <= 0.0f
            ? (byte)0
            : value >= 255.0f ? (byte)255 : (byte)(int)(value + 0.5f);

    private static float NormalizeElevAsl(float aslMeters)
        => Math.Clamp((aslMeters - 2420.0f) / 1980.0f, 0.0f, 1.0f);
}
