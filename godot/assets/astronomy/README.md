# Night sky sources

## Stars

`hipparcos.tsv` is a magnitude-limited extract of [Olaf Frohn’s d3-celestial star catalog](https://github.com/ofrohn/d3-celestial/blob/7e720a3de062059d4c5400a379146a601d9010e0/data/stars.8.json), from Anderson & Francis (2012), [XHIP, an extended Hipparcos compilation](https://vizier.cds.unistra.fr/viz-bin/VizieR?-source=V/137D). Copyright © 2015 Olaf Frohn. Include the [BSD 3-Clause license](LICENSE-d3-celestial.txt) with distributions.

The extract retains source order and selects all 8,874 features with `properties.mag <= 6.5`. Each tab-separated row contains the Hipparcos ID, the two J2000 coordinates (right ascension signed about 0°, declination), visual magnitude and B−V color index. Four missing B−V values are marked with a dash. The source GeoJSON SHA-256 is `e3ec6cde89bae0dde064d91c1edb9ec53c3c40d5c12fdf5d30f9a4de5dbc2143`.

| Check star | HIP | RA (°) | Dec (°) | V | B−V |
| --- | --- | --- | --- | --- | --- |
| Polaris | 11767 | 37.9545 | 89.2641 | 1.97 | 0.636 |
| Sirius | 32349 | 101.2872 | −16.7161 | −1.44 | 0.009 |
| Vega | 91262 | −80.7653 | 38.7837 | 0.03 | −0.001 |

## Sky textures

Both 1024 × 512 JPEGs are unmodified maps from Ernie Wright at NASA’s Scientific Visualization Studio, under the [studio’s public domain terms](https://svs.gsfc.nasa.gov/help/).

- [CGI Moon Kit, 2019](https://svs.gsfc.nasa.gov/4720/) supplies [lroc_color_poles_1k.jpg](https://svs.gsfc.nasa.gov/vis/a000000/a004700/a004720/lroc_color_poles_1k.jpg). Credit NASA’s Scientific Visualization Studio, LRO Camera team at Arizona State University and LOLA. The near side is centered at longitude 0°. The color map is a display texture, with phase and brightness supplied by the astronomical model.
- [Deep Star Maps 2020](https://svs.gsfc.nasa.gov/4851/) supplies [milkyway_2020_4k_print.jpg](https://svs.gsfc.nasa.gov/vis/a000000/a004800/a004851/milkyway_2020_4k_print.jpg). Credit NASA/Goddard Space Flight Center Scientific Visualization Studio and ESA/Gaia/DPAC for Gaia DR2. This celestial background omits the bright Hipparcos and Tycho foreground. The north celestial pole is at the top. Right ascension increases leftward from 0 hours at the center, placing the Galactic center near (0.760, 0.661) in texture coordinates.
