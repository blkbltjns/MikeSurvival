"""Estimate Front Range tree species and cross-size species association.

Usage: python tree_species_calibration.py FIA_ZIP_DIRECTORY [--subalpine] [--holdout]
Read USFS FIA DataMart CO_{PLOT,SUBPLOT,SEEDLING,COND,TREE}.zip.
Packages: NumPy, SciPy, pandas. No coordinate data, county coefficients,
or physical guild responses are saved. All validation folds are geographic.
"""

import argparse
from hashlib import sha256
from pathlib import Path

import numpy as np
import pandas as pd
from scipy.optimize import minimize
from scipy.special import erfcx, expit, log_softmax, ndtr, ndtri, softmax

COUNTIES = [13, 19, 35, 41, 47, 59, 69, 93, 119]
PINES = [108, 113, 122]
SUBALPINE = [19, 93]
SHA = {
    "COND": "36942dc5d4dd335bc851b95d7f9e8fe41627e5491b01e7d9dd188836dfa85624",
    "PLOT": "d27a531c4f0ca5baee56270860804cfd106399c881d848a319e3e21ccf8fd386",
    "SEEDLING": "967459cb83b28b54f6cc26bec54ac7c4219a5299d5ede98a48a9609e9ceb96d9",
    "SUBPLOT": "6b8f2f61906afa816230ccfe4b3a41245d371aa7388fedc9bc61725ee292a2fc",
    "TREE": "f42ff5b7a8a7d9dcf66b0b82c406730988694f1955b88e1e510ee6f1d9588e6c",
}

FEET_TO_METERS = 0.3048
# Standard USFS FIA 6.8 ft radius microplot: 43560 / (pi * 6.8^2) = 74.965282 TPA/tree.
FIA_MICROPLOT_TPA_PER_TREE = 74.965282
# Standard USFS FIA 4-subplot star: center (1) to satellites (2, 3, 4) = 120 ft;
# satellite-to-satellite spacing along the equilateral triangle = 120 * sqrt(3) ft.
FIA_SUBPLOT_SPACING_M = 120.0 * FEET_TO_METERS

GL_NODES, GL_WEIGHTS = np.polynomial.legendre.leggauss(32)
HIGH_CORR_THRESHOLD = 0.7


def read(root, name, cols):
    path = root / f"CO_{name}.zip"
    if sha256(path.read_bytes()).hexdigest() != SHA[name]:
        print("Review source vintage, SHA differs for", name)
    types = {col: "string" for col in cols.split() if col.endswith("CN")}
    return pd.read_csv(path, dtype=types, usecols=cols.split(), low_memory=False)


def plots(root, codes):
    p = read(root, "PLOT", "CN PREV_PLT_CN INVYR UNITCD COUNTYCD PLOT ELEV DESIGNCD PLOT_STATUS_CD QA_STATUS MICROPLOT_LOC")
    p = p[(p.PLOT_STATUS_CD == 1) & (p.DESIGNCD == 1) & p.QA_STATUS.isin([1, 7])]
    c = read(root, "COND", "PLT_CN CONDID COND_STATUS_CD STDORGCD TRTCD1")
    c = c[(c.COND_STATUS_CD == 1) & (c.STDORGCD == 0) & (c.TRTCD1 == 0)]
    b = read(root, "SUBPLOT", "PLT_CN SUBP SLOPE ASPECT SUBP_STATUS_CD MICRCOND")
    s = read(root, "SEEDLING", "PLT_CN SUBP CONDID SPCD TREECOUNT TREECOUNT_CALC TPA_UNADJ")
    s = s[(s.TREECOUNT > 0) & s.SPCD.isin(codes)]
    a = read(root, "TREE", "CN PREV_TRE_CN PLT_CN SUBP CONDID DIA STATUSCD SPCD")
    a = a[(a.STATUSCD == 1) & (a.DIA >= 1) & a.SPCD.isin(codes)]
    current = p[p.INVYR.between(2014, 2023) & p.COUNTYCD.isin(COUNTIES) & (p.ELEV > 0)]
    if current.duplicated(["UNITCD", "COUNTYCD", "PLOT"]).any():
        raise ValueError("Duplicate plot identifier in filtered FIA PLOT table")
    if current.PREV_PLT_CN.isin(current.CN).any():
        raise ValueError("Previous plot CN overlaps current FIA PLOT window")
    current = current.rename(columns={"CN": "PLT_CN"})

    def terrain(t):
        v = t.merge(b, on=["PLT_CN", "SUBP"], validate="m:1")
        v = v[v.SLOPE.between(0, 200) & v.ASPECT.between(0, 360)].copy()
        v["y"] = np.searchsorted(codes, v.SPCD)
        return v.reset_index(drop=True)

    def younger(q):
        u = q.merge(current, on="PLT_CN", validate="m:1").merge(c, on=["PLT_CN", "CONDID"], validate="m:1")
        v = terrain(u)
        if not (v.MICROPLOT_LOC == "OFFSET").all():
            raise ValueError("Expected OFFSET microplot location on all FIA subplots")
        v["plot_weight"] = v.TREECOUNT / v.groupby("PLT_CN").TREECOUNT.transform("sum")
        return v

    seed = younger(s)
    if not np.allclose(seed.TREECOUNT, seed.TREECOUNT_CALC):
        raise ValueError("FIA SEEDLING TREECOUNT differs from TREECOUNT_CALC")
    if not np.allclose(seed.TPA_UNADJ / seed.TREECOUNT, FIA_MICROPLOT_TPA_PER_TREE):
        raise ValueError("Unexpected FIA microplot trees-per-acre expansion factor")
    sap = younger(a[a.DIA < 5].assign(TREECOUNT=1))

    # Restrict cross-generation pairs to untreated natural measured sites at both visits.
    earlier = b[b.SUBP_STATUS_CD == 1].rename(columns={"MICRCOND": "CONDID"})
    earlier = earlier.merge(c, on=["PLT_CN", "CONDID"], validate="m:1")
    earlier = earlier.merge(p.rename(columns={"CN": "PLT_CN"}), on="PLT_CN", validate="m:1")
    prev = earlier[["PLT_CN", "SUBP", "COUNTYCD", "INVYR"]].rename(columns={"PLT_CN": "PREV_PLT_CN", "INVYR": "PREVYR"})
    recruits = pd.concat([seed.assign(size="seedling"), sap.assign(size="sapling")], ignore_index=True)
    recruits = recruits.merge(prev, on=["PREV_PLT_CN", "SUBP", "COUNTYCD"], validate="m:1")
    if not (recruits.INVYR - recruits.PREVYR == 10).all():
        raise ValueError("Expected 10-year remeasurement interval between FIA visits")
    adults = a[a.DIA >= 5].merge(c, on=["PLT_CN", "CONDID"], validate="m:1")
    if recruits.PREV_TRE_CN.dropna().isin(adults.CN).any():
        raise ValueError("Recruit PREV_TRE_CN overlaps prior adult tree CN")
    # Use present-day terrain as a common covariate for both size classes.
    key = recruits[["PLT_CN", "COUNTYCD", "PREV_PLT_CN", "ELEV"]].drop_duplicates()
    prior = adults.groupby(["PLT_CN", "SUBP", "SPCD"]).size().reset_index(name="TREECOUNT")
    prior = prior.rename(columns={"PLT_CN": "PREV_PLT_CN"}).merge(key, on="PREV_PLT_CN")
    return seed, sap, recruits, terrain(prior)


def design(v):
    elev_z = (v.ELEV.to_numpy() * FEET_TO_METERS - 2700.0) / 300.0
    return np.column_stack((np.ones(len(v)), elev_z, np.sin(np.arctan(v.SLOPE / 100.0))))


def habitat(v, cols, use_topography: bool = True):
    if not use_topography:
        # Intercept-only model (avoids extrapolating topography where unsupported out-of-county).
        model = np.zeros((3, cols))
        counts = np.bincount(v.y, weights=v.plot_weight, minlength=cols)
        if np.any(counts <= 0.0):
            raise ValueError("Zero plot weight for at least one species class")
        model[0, :-1] = np.log(counts[:-1] / counts[-1])
        return model
    x, k = design(v), cols - 1
    w, y = v.plot_weight.to_numpy()[:, None], np.eye(cols)[v.y]

    def loss(b):
        pred = log_softmax(x @ np.column_stack((b.reshape(3, k), np.zeros(3))), axis=1)
        grad = x.T @ (w * (np.exp(pred) - y))
        return -np.sum(w * y * pred), grad[:, :k].ravel()

    res = minimize(loss, np.zeros(3 * k), jac=True, method="BFGS")
    if np.max(np.abs(res.jac)) > 1e-4:
        raise ValueError(res.message)
    return np.column_stack((res.x.reshape(3, k), np.zeros(3)))


def pairs(v, prior):
    left = v.reset_index(names="row")[["row", "PLT_CN", "COUNTYCD", "SUBP", "y", "TREECOUNT", "size"]]
    right = prior.reset_index(names="row")[["row", "PLT_CN", "SUBP", "y", "TREECOUNT"]]
    q = left.merge(right, on="PLT_CN", suffixes=("1", "2"))
    q["n"] = q.TREECOUNT1 * q.TREECOUNT2
    edge = np.where(q.SUBP1 == q.SUBP2, 0, np.where((q.SUBP1 == 1) | (q.SUBP2 == 1), 1, 2))
    q["edge"] = edge
    q["distance_m"] = FIA_SUBPLOT_SPACING_M * np.array([0.0, 1.0, np.sqrt(3.0)])[edge]
    return q


def weights(q):
    return (q.n / q.groupby("PLT_CN").n.transform("sum")).to_numpy()


def normal_thresholds(v, model, indices):
    eta = design(v) @ model
    p = softmax(eta, axis=1)[indices]
    if p.shape[1] == 2:
        return p[:, 0], ndtri(p[:, 0]), None, None
    warm = p[:, 2]
    eta_sel = eta[indices]
    other = expit(eta_sel[:, 0] - eta_sel[:, 1])
    return warm, ndtri(warm), other, ndtri(other)


def covariance(x, y, rho):
    """Bivariate normal CDF minus independent CDF product, accurate up to rho -> 1."""
    x_arr, y_arr, rho_arr = np.asarray(x, dtype=np.float64), np.asarray(y, dtype=np.float64), np.asarray(rho, dtype=np.float64)
    out = np.empty_like(rho_arr, dtype=np.float64)

    low = rho_arr <= HIGH_CORR_THRESHOLD
    if np.any(low):
        half_angle_rad = np.arcsin(rho_arr[low]) / 2.0
        u = np.sin(half_angle_rad[:, None] * (1.0 + GL_NODES))
        xl, yl = x_arr[low, None], y_arr[low, None]
        z = -(xl * xl - 2.0 * u * xl * yl + yl * yl) / (2.0 * (1.0 - u * u))
        out[low] = half_angle_rad * np.einsum("ik,k->i", np.exp(z), GL_WEIGHTS) / (2.0 * np.pi)

    high = ~low
    if np.any(high):
        # Genz (2004) complementary integral over [arcsin(rho), pi/2] subtracted from min(p1, p2) - p1 * p2.
        xh, yh, rh = x_arr[high], y_arr[high], rho_arr[high]
        a = np.sqrt(np.maximum(0.0, (1.0 - rh) * (1.0 + rh)))
        comp = np.zeros_like(a)
        pos = a > 0.0
        if np.any(pos):
            xp, yp, ap = xh[pos], yh[pos], a[pos]
            d, xy = np.abs(xp - yp), xp * yp
            with np.errstate(divide="ignore", over="ignore", invalid="ignore"):
                ratio = d / ap
                exp_lead = np.exp(-0.5 * ratio * ratio - 0.5 * xy)
                lead_term = exp_lead * (ap - d * np.sqrt(0.5 * np.pi) * erfcx(ratio / np.sqrt(2.0))) / (2.0 * np.pi)
                t = 0.5 * (1.0 + GL_NODES)
                s = ap[:, None] * (t * t)
                r = np.sqrt(1.0 - s * s)
                d2_over_2s2 = 0.5 * (d[:, None] / s) ** 2
                rem = ap * np.einsum("ik,k->i", (np.exp(-d2_over_2s2 - xy[:, None] / (1.0 + r)) / r - np.exp(-d2_over_2s2 - 0.5 * xy[:, None])) * t, GL_WEIGHTS) / (2.0 * np.pi)
            comp[pos] = lead_term + rem
        out[high] = ndtr(np.minimum(xh, yh)) - ndtr(xh) * ndtr(yh) - comp
    return out


def _bounded_joint_cells(p1, p2, cov):
    """Clamp joint probability strictly inside Frechet bounds so all four cells remain positive."""
    lo, hi = np.maximum(0.0, p1 + p2 - 1.0), np.minimum(p1, p2)
    margin = np.minimum(1e-15, 0.25 * (hi - lo))
    pp = np.clip(p1 * p2 + cov, lo + margin, hi - margin)
    return pp, (1.0 - p1) * (1.0 - p2) + (pp - p1 * p2)


def pair_model(q, v, a, model):
    x, b, s, d = normal_thresholds(v, model, q.row1)
    y, c, t, e = normal_thresholds(a, model, q.row2)
    i, j, distance_m = q.y1.to_numpy(), q.y2.to_numpy(), q.distance_m.to_numpy()

    def probabilities(site_fraction, scale_m):
        # Phase-averaged axial correlation for the variance-preserving sine/cosine interpolant.
        delta = distance_m / scale_m
        kernel = np.where(delta >= 2.0, 0.0, (1.0 - delta / 2.0) * np.cos(np.pi * delta / 2.0) + np.sin(np.pi * delta / 2.0) / np.pi)
        rho = site_fraction * kernel
        pp, nn = _bounded_joint_cells(x, y, covariance(b, c, rho))
        if model.shape[1] == 2:
            observed = np.where(i == 0, np.where(j == 0, pp, x - pp), np.where(j == 0, y - pp, nn))
            return pp + nn, observed
        ll, mm = _bounded_joint_cells(s, t, covariance(d, e, rho))
        observed = np.where(
            i == 2, np.where(j == 2, pp, (x - pp) * np.where(j == 0, t, 1.0 - t)),
            np.where(j == 2, (y - pp) * np.where(i == 0, s, 1.0 - s),
                     nn * np.where(i == 0, np.where(j == 0, ll, s - ll), np.where(j == 0, t - ll, mm))),
        )
        return pp + nn * (ll + mm), observed

    return probabilities


def spatial(q, v, a, model):
    w, pred = weights(q), pair_model(q, v, a, model)

    def loss(b):
        density = pred(b[0], np.exp(b[1]))[1]
        return -w @ np.log(density) / w.sum() if np.all(density > 0) else np.inf

    res = minimize(loss, [0.93, np.log(175.0)], method="L-BFGS-B", bounds=[(0.0, 1.0 - 1e-8), (np.log(10.0), np.log(10000.0))])
    if not res.success:
        raise ValueError(res.message)
    return res.x[0], np.exp(res.x[1])


def validate(seed, sap, v, a, q, skip, cols):
    work = q if skip is None else q[q.edge == skip]
    pred = np.zeros((len(q), 4))
    margins = [np.zeros((len(d), cols)) for d in (seed, sap)]
    pooled = [p.copy() for p in margins]
    params = []
    use_topography = cols > 2
    compare_topography = (not use_topography) and (skip is None)
    terrain_fit = np.zeros_like(margins[0]) if compare_topography else None

    for county in COUNTIES:
        train = seed[seed.COUNTYCD != county]
        model = habitat(train, cols, use_topography=use_topography)
        if compare_topography:
            terrain = habitat(train, cols, use_topography=True)
            held = seed.COUNTYCD == county
            if held.any():
                terrain_fit[held] = softmax(design(seed[held]) @ terrain, axis=1)
        for d, out, baseline in zip((seed, sap), margins, pooled):
            m = d.COUNTYCD == county
            if m.any():
                baseline[m] = np.bincount(train.y, weights=train.plot_weight, minlength=cols) / train.plot_weight.sum()
                out[m] = softmax(design(d[m]) @ model, axis=1)
        sel = q.COUNTYCD == county
        if not sel.any():
            continue
        fit = q.COUNTYCD != county
        if skip is not None:
            fit &= q.edge != skip
        param = spatial(q[fit], v, a, model)
        params.append(param)
        law = pair_model(q[sel], v, a, model)
        pred[sel] = np.column_stack((*law(*param), *law(0.0, 1.0)))

    if skip is None:
        for d, out, baseline in zip((seed, sap), margins, pooled):
            negative_log_loss = -np.log(out[np.arange(len(d)), d.y])
            bias = -np.log(baseline[np.arange(len(d)), d.y])
            print("Marginal log loss vs pooled", np.average(negative_log_loss, weights=d.plot_weight), np.average(bias, weights=d.plot_weight))
            print("Predicted vs observed", np.average(out, weights=d.plot_weight, axis=0), np.average(np.eye(cols)[d.y], weights=d.plot_weight, axis=0))
    if compare_topography:
        loss = -np.log(terrain_fit[np.arange(len(seed)), seed.y])
        print("Subalpine seedling log loss with topography", np.average(loss, weights=seed.plot_weight))
    if params:
        print("Leave-one-county-out min, median, max", np.quantile(params, [0.0, 0.5, 1.0], axis=0))
    print("Validation columns: edge, size_class, plots | observed_match, spatial_match, independent_match, spatial_log_loss, independent_log_loss, spatial_brier, independent_brier")
    for name, subset in [("all", work), *work.groupby("size")]:
        same, joint, ind, separate = pred[subset.index].T
        match = (subset.y1 == subset.y2).to_numpy()
        numbers = np.column_stack((match, same, ind, -np.log(joint), -np.log(separate), (same - match) ** 2, (ind - match) ** 2))
        print(skip, name, subset.PLT_CN.nunique(), np.average(numbers, weights=weights(subset), axis=0))


def main():
    cli = argparse.ArgumentParser()
    cli.add_argument("data", type=Path)
    cli.add_argument("--holdout", action="store_true")
    cli.add_argument("--subalpine", action="store_true")
    args = cli.parse_args()
    codes = SUBALPINE if args.subalpine else PINES
    seed, sap, v, a = plots(args.data, codes)
    q = pairs(v, a)
    model = habitat(seed, len(codes), use_topography=(len(codes) > 2))
    print("Elevations (m)", seed.ELEV.min() * FEET_TO_METERS, seed.ELEV.max() * FEET_TO_METERS,
          "slope (%)", seed.SLOPE.min(), seed.SLOPE.max(), "tallies", len(seed), seed.groupby("SPCD").TREECOUNT.sum())
    print("Plot-weighted seedling shares", codes, np.bincount(seed.y, weights=seed.plot_weight, minlength=len(codes)) / seed.plot_weight.sum())
    print("Seedling plots, seedlings, pairs, paired plots", seed.PLT_CN.nunique(), seed.TREECOUNT.sum(), q.n.sum(), q.PLT_CN.nunique())
    print(model)
    print("Site variance fraction and basis spacing (m)", spatial(q, v, a, model))
    if args.holdout:
        for skip in (None, 1, 2):
            validate(seed, sap, v, a, q, skip, len(codes))


if __name__ == "__main__":
    main()
