// Source metres. Inside the buttress all surfaces scale together.
// Join the crown edge continuously, preserving outer needle positions.
const float CONIFER_COLLAR_RADIUS_M = 0.90;
const float CONIFER_CROWN_RADIUS_M = 3.561;

float fit_tree_radius(float packed_ratio, float collar, float crown, inout vec3 p, inout vec3 n, inout vec3 t, inout vec3 b) {
    // Uninstanced previews have no packed scale and use the native dimensions.
    if (packed_ratio <= 0.0 || packed_ratio >= 1.0) { return 1.0; }
    float q = packed_ratio / max(1.0 - packed_ratio, 1e-4);
    float r = length(p.xz);
    if (r >= crown) { return q; }
    vec2 axis = p.xz / max(r, 1e-5);
    float dr = max(q, 1e-4);
    float ds = max(q, 1e-4);
    if (r > collar) {
        dr = max((crown - collar * q) / max(crown - collar, 1e-4), 1e-4);
        ds = max((collar * q + dr * (r - collar)) / max(r, 1e-5), 1e-4);
    }
    p.xz *= ds;
    // The differential is diagonal along the radial, azimuthal and up axes.
    n.xz = n.xz / ds + axis * dot(axis, n.xz) * (1.0 / dr - 1.0 / ds);
    t.xz = t.xz * ds + axis * dot(axis, t.xz) * (dr - ds);
    b.xz = b.xz * ds + axis * dot(axis, b.xz) * (dr - ds);
    n = normalize(n);
    t /= max(length(t), 1e-5);
    b /= max(length(b), 1e-5);
    return q;
}
