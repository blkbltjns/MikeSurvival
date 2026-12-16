// Source metres. Inside the buttress all surfaces scale together.
// Join the crown edge continuously, preserving the outer needle positions.
uniform bool u_conifer_fit = false;

float fit_tree_radius(float packed_ratio, float collar, float crown, inout vec3 p, inout vec3 n, inout vec3 t, inout vec3 b) {
    // Uninstanced previews have no packed scale and use the native dimensions.
    if (packed_ratio <= 0.0 || packed_ratio >= 1.0) { return 1.0; }
    float q = packed_ratio / (1.0 - packed_ratio);
    float r = length(p.xz);
    if (r >= crown) { return q; }
    vec2 axis = p.xz / max(r, 0.00001);
    float dr = q;
    float ds = q;
    if (r > collar) {
        dr = (crown - collar * q) / (crown - collar);
        ds = (collar * q + dr * (r - collar)) / r;
    }
    p.xz *= ds;
    // The differential is diagonal along the radial, azimuthal and up axes.
    n.xz = n.xz / ds + axis * dot(axis, n.xz) * (1.0 / dr - 1.0 / ds);
    t.xz = t.xz * ds + axis * dot(axis, t.xz) * (dr - ds);
    b.xz = b.xz * ds + axis * dot(axis, b.xz) * (dr - ds);
    n = normalize(n);
    t /= max(length(t), 0.00001);
    b /= max(length(b), 0.00001);
    return q;
}
