using System;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class DynamicWaterRenderer3D
{
    private void UpdateDynamicCoverageMask(
        double focusXMeters,
        double focusZMeters,
        double originXMeters,
        double originZMeters,
        bool blockSetChanged)
    {
        if (_maskImage == null || _maskTexture == null) return;
        int centerBx = (int)Math.Floor(focusXMeters / BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / BlockSpanMeters);
        int baseBx = centerBx - (MaskGridSize / 2);
        int baseBz = centerBz - (MaskGridSize / 2);

        if (baseBx != _maskBaseBx || baseBz != _maskBaseBz)
        {
            _maskBaseBx = baseBx;
            _maskBaseBz = baseBz;
            _maskDirty = true;
        }
        else if (blockSetChanged)
        {
            _maskDirty = true;
        }

        if (_maskDirty)
        {
            Array.Clear(_maskBytes, 0, _maskBytes.Length);
            foreach (var kv in _blocks)
            {
                if (!kv.Value.HasWater) continue;
                int mx = kv.Key.Bx - _maskBaseBx;
                int mz = kv.Key.Bz - _maskBaseBz;
                if ((uint)mx < MaskGridSize && (uint)mz < MaskGridSize)
                    _maskBytes[mz * MaskGridSize + mx] = 255;
            }
            _maskImage.SetData(MaskGridSize, MaskGridSize, false, Image.Format.R8, _maskBytes);
            _maskTexture.Update(_maskImage);
            _maskDirty = false;
        }

        float maskOriginLocalX = (float)(_maskBaseBx * BlockSpanMeters - originXMeters);
        float maskOriginLocalZ = (float)(_maskBaseBz * BlockSpanMeters - originZMeters);
        SetHydrologyMaskUniforms(
            _assets?.HydrologyWaterMaterial,
            new Vector2(maskOriginLocalX, maskOriginLocalZ),
            MaskGridSize * BlockSpanMeters);
    }

    private void SetHydrologyMaskUniforms(ShaderMaterial? mat, Vector2 maskOrigin, float maskSpanMeters)
    {
        if (mat == null || _maskTexture == null) return;
        mat.SetShaderParameter("u_dyn_mask_tex", _maskTexture);
        mat.SetShaderParameter("u_dyn_mask_origin_xz", maskOrigin);
        mat.SetShaderParameter("u_dyn_mask_span_m", maskSpanMeters);
    }

    private void PackSurfaceBlock(DynamicWaterField dynamicWater, int baseBx, int baseBz, int bxOff, int bzOff)
    {
        const float inv16 = 1.0f / 16.0f;
        SurfaceScratch scratch = _surfaceColumns[bxOff];
        int bz = baseBz + bzOff;
        int dstBlockZ = bzOff * SurfaceTexelsPerBlock;
        int bx = baseBx + bxOff;
        if (!dynamicWater.FillBlockSurfaceStateArrays(
                bx, bz, scratch.Snow, scratch.Wetness, scratch.Deposit))
        {
            return;
        }

        // Feather smoothly to zero before reaching any unallocated 16 m neighbor block boundary.
        int unallocMask = 0;
        int bit = 0;
        for (int ndz = -1; ndz <= 1; ndz++)
        for (int ndx = -1; ndx <= 1; ndx++)
        {
            if (ndx == 0 && ndz == 0) continue;
            if (!_seenBlocks.Contains((bx + ndx, bz + ndz)))
                unallocMask |= 1 << bit;
            bit++;
        }

        int dstBlockX = bxOff * SurfaceTexelsPerBlock;
        for (int tz = 0; tz < SurfaceTexelsPerBlock; tz++)
        {
            int cz0 = tz * 4;
            int dstRow = ((dstBlockZ + tz) * SurfaceTexSize + dstBlockX) * 3;
            for (int tx = 0; tx < SurfaceTexelsPerBlock; tx++)
            {
                float feather = 1.0f;
                if (unallocMask != 0)
                {
                    float minDistSq = 1e6f;
                    int nb = 0;
                    for (int ndz = -1; ndz <= 1; ndz++)
                    {
                        float ez = ndz < 0 ? (tz + 0.5f) : (ndz > 0 ? (15.5f - tz) : 0f);
                        for (int ndx = -1; ndx <= 1; ndx++)
                        {
                            if (ndx == 0 && ndz == 0) continue;
                            if ((unallocMask & (1 << nb)) != 0)
                            {
                                float ex = ndx < 0 ? (tx + 0.5f) : (ndx > 0 ? (15.5f - tx) : 0f);
                                float dSq = ex * ex + ez * ez;
                                if (dSq < minDistSq) minDistSq = dSq;
                            }
                            nb++;
                        }
                    }
                    feather = GodotMath.SmoothStep01(0.5f, 4.0f, MathF.Sqrt(minDistSq));
                }

                int cx0 = tx * 4;
                float sumSnowMeters = 0f, sumWetnessFrac = 0f, sumDepositMeters = 0f;
                for (int dz = 0; dz < 4; dz++)
                {
                    int srcRow = (cz0 + dz) * BlockCells + cx0;
                    for (int dx = 0; dx < 4; dx++)
                    {
                        int si = srcRow + dx;
                        sumSnowMeters += (float)scratch.Snow[si].Meters().ToDisplayDouble();
                        sumWetnessFrac += (float)scratch.Wetness[si].ToDisplayDouble();
                        sumDepositMeters += (float)scratch.Deposit[si].Meters().ToDisplayDouble();
                    }
                }

                int p = dstRow + tx * 3;
                _surfaceFloat[p + 0] = Math.Clamp(sumSnowMeters * inv16 / 1.2f, 0f, 1f) * feather;
                _surfaceFloat[p + 1] = Math.Clamp(sumWetnessFrac * inv16, 0f, 1f) * feather;
                _surfaceFloat[p + 2] = Math.Clamp(sumDepositMeters * inv16 / 0.35f, 0f, 1f) * feather;
            }
        }
    }

    private void UpdateDynamicSurfaceStateTexture(
        DynamicWaterField dynamicWater,
        double focusXMeters,
        double focusZMeters,
        double originXMeters,
        double originZMeters)
    {
        if (_terrainMat == null || _surfaceTexture == null || _surfaceImage == null)
            return;

        ulong nowUsec = Time.GetTicksUsec();
        float elapsedSeconds = _lastSurfaceCheckTicksUsec == 0UL
            ? 0f
            : (float)((nowUsec - _lastSurfaceCheckTicksUsec) * 1e-6);
        _lastSurfaceCheckTicksUsec = nowUsec;
        _surfaceTexCooldownSeconds = Math.Max(0f, _surfaceTexCooldownSeconds - Math.Min(elapsedSeconds, 0.25f));

        int centerBx = (int)Math.Floor(focusXMeters / BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / BlockSpanMeters);
        int baseBx = centerBx - (SurfaceBlocksSide / 2);
        int baseBz = centerBz - (SurfaceBlocksSide / 2);

        int revision = dynamicWater.SurfaceStateRevision;
        bool inProgress = _nextSurfaceRow > 0;
        if (inProgress)
        {
            if (_buildingBaseBx != baseBx || _buildingBaseBz != baseBz)
            {
                _nextSurfaceRow = 0;
                inProgress = false;
            }
            else if (_buildingRevision != revision)
            {
                // Let the active 8-row sweep finish and upload cleanly before starting a follow-up sweep.
                _surfaceRefreshPending = true;
            }
        }

        bool changed = _surfaceBlocksDirty || _surfaceRefreshPending || revision != _syncedSurfaceRevision
            || baseBx != _surfaceBaseBx || baseBz != _surfaceBaseBz;

        if ((inProgress || (changed && _surfaceTexCooldownSeconds <= 0f)) && _nextSurfaceRow < SurfaceBlocksSide)
        {
            if (_nextSurfaceRow == 0)
            {
                _buildingBaseBx = baseBx;
                _buildingBaseBz = baseBz;
                _buildingRevision = revision;
                _surfaceRefreshPending = false;
                Array.Clear(_surfaceFloat, 0, _surfaceFloat.Length);
            }
            int row = _nextSurfaceRow++;
            int sweepBaseBx = _buildingBaseBx;
            int sweepBaseBz = _buildingBaseBz;
            Parallel.For(0, SurfaceBlocksSide, column => PackSurfaceBlock(dynamicWater, sweepBaseBx, sweepBaseBz, column, row));
            if (dynamicWater.SurfaceStateRevision != _buildingRevision)
                _surfaceRefreshPending = true;
        }

        if (_nextSurfaceRow == SurfaceBlocksSide)
        {
            _nextSurfaceRow = 0;
            // Separable [0.25, 0.50, 0.25] blur eliminates remaining 1 m texel stepping along creek edges.
            for (int y = 0; y < SurfaceTexSize; y++)
            {
                int rowOff = y * SurfaceTexSize * 3;
                for (int x = 0; x < SurfaceTexSize; x++)
                {
                    int xL = x > 0 ? x - 1 : 0;
                    int xR = x < SurfaceTexSize - 1 ? x + 1 : SurfaceTexSize - 1;
                    int pC = rowOff + x * 3;
                    int pL = rowOff + xL * 3;
                    int pR = rowOff + xR * 3;
                    for (int c = 0; c < 3; c++)
                        _surfaceBlur[pC + c] = 0.25f * _surfaceFloat[pL + c] + 0.50f * _surfaceFloat[pC + c] + 0.25f * _surfaceFloat[pR + c];
                }
            }

            int stride = SurfaceTexSize * 3;
            for (int y = 0; y < SurfaceTexSize; y++)
            {
                int yU = y > 0 ? y - 1 : 0;
                int yD = y < SurfaceTexSize - 1 ? y + 1 : SurfaceTexSize - 1;
                int rowC = y * stride;
                int rowU = yU * stride;
                int rowD = yD * stride;
                for (int x = 0; x < SurfaceTexSize; x++)
                {
                    int off = x * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        float v = 0.25f * _surfaceBlur[rowU + off + c] + 0.50f * _surfaceBlur[rowC + off + c] + 0.25f * _surfaceBlur[rowD + off + c];
                        _surfaceBytes[rowC + off + c] = GodotMath.UnitFloatToByte(v);
                    }
                }
            }

            _surfaceImage.SetData(SurfaceTexSize, SurfaceTexSize, false, Image.Format.Rgb8, _surfaceBytes);
            _surfaceTexture.Update(_surfaceImage);
            _surfaceBaseBx = _buildingBaseBx;
            _surfaceBaseBz = _buildingBaseBz;
            _syncedSurfaceRevision = _buildingRevision;
            _surfaceBlocksDirty = _surfaceRefreshPending;
            _surfaceRefreshPending = false;
            _surfaceTexCooldownSeconds = SurfaceUploadIntervalSeconds;
        }

        if (_surfaceBaseBx != int.MinValue)
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
    }

    private void PushDynamicSurfaceUniforms(double originXMeters, double originZMeters)
    {
        if (_terrainMat == null || _surfaceTexture == null)
            return;
        float surfaceOriginLocalX = (float)(_surfaceBaseBx * BlockSpanMeters - originXMeters);
        float surfaceOriginLocalZ = (float)(_surfaceBaseBz * BlockSpanMeters - originZMeters);
        _terrainMat.SetShaderParameter("u_dyn_surface_tex", _surfaceTexture);
        _terrainMat.SetShaderParameter("u_dyn_surface_origin_xz", new Vector2(surfaceOriginLocalX, surfaceOriginLocalZ));
        _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfaceBlocksSide * BlockSpanMeters);
    }
}
