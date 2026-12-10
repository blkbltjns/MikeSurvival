using System;
using System.IO;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Deterministic 1024x512 RGBA8 equirectangular J2000 bright star catalog texture generator and cache
/// for 40 deg N Colorado celestial navigation (Polaris, Ursa Major / Big Dipper, Ursa Minor, Cassiopeia,
/// Orion, Summer Triangle, Winter Hexagon, zodiac/northern constellations, plus ~1,450 Hipparcos-distribution
/// fainter stars down to visual magnitude 6.2).
/// Texture encoding: R/G/B = Ballesteros (2012) B-V blackbody RGB color, A = encoded magnitude (6.5 - m_V) / 8.0.
/// </summary>
public static class BrightStarCatalog
{
    public const int Width = 1024;
    public const int Height = 512;

    private const uint CacheMagic = 0x52535452u; // "RSTR"
    private const int CacheFormatVersion = 1;
    private const string CacheFileName = "star_catalog_v1.bin";

    private static ImageTexture s_catalogTex;

    private readonly struct StarEntry
    {
        public readonly float RaDeg;
        public readonly float DecDeg;
        public readonly float MagV;
        public readonly float BvIndex;

        public StarEntry(float raDeg, float decDeg, float magV, float bvIndex)
        {
            RaDeg = raDeg;
            DecDeg = decDeg;
            MagV = magV;
            BvIndex = bvIndex;
        }
    }

    // Accurate J2000.0 Yale Bright Star / Hipparcos coordinates (< 0.1 deg) for major Northern Hemisphere
    // and equatorial navigational stars across all four seasons at 40 deg N latitude.
    private static readonly StarEntry[] s_namedStars =
    {
        // --- Ursa Minor (Polaris & Little Dipper) ---
        new StarEntry(37.954f, 89.264f, 1.98f, 0.60f),   // Polaris (Alpha UMi)
        new StarEntry(222.676f, 74.155f, 2.08f, 1.47f),  // Kochab (Beta UMi)
        new StarEntry(230.182f, 71.834f, 3.05f, 0.05f),  // Pherkad (Gamma UMi)
        new StarEntry(263.054f, 86.586f, 4.35f, 0.02f),  // Yildun (Delta UMi)
        new StarEntry(251.493f, 82.037f, 4.23f, 0.90f),  // Epsilon UMi
        new StarEntry(236.015f, 77.794f, 4.32f, 0.04f),  // Alifa al Farkadain (Zeta UMi)
        new StarEntry(244.376f, 75.755f, 4.95f, 0.37f),  // Anwar al Farkadain (Eta UMi)

        // --- Ursa Major (Big Dipper & Bear) ---
        new StarEntry(165.932f, 61.751f, 1.79f, 1.07f),  // Dubhe (Alpha UMa)
        new StarEntry(165.460f, 56.382f, 2.37f, -0.02f), // Merak (Beta UMa)
        new StarEntry(178.458f, 53.695f, 2.44f, 0.00f),  // Phecda (Gamma UMa)
        new StarEntry(183.857f, 57.033f, 3.31f, 0.08f),  // Megrez (Delta UMa)
        new StarEntry(193.507f, 55.960f, 1.77f, -0.02f), // Alioth (Epsilon UMa)
        new StarEntry(200.981f, 54.925f, 2.23f, 0.02f),  // Mizar (Zeta UMa)
        new StarEntry(206.885f, 49.313f, 1.86f, -0.19f), // Alkaid (Eta UMa)
        new StarEntry(127.566f, 60.718f, 3.36f, 0.84f),  // Muscida (Omicron UMa)
        new StarEntry(134.802f, 48.042f, 3.14f, 0.19f),  // Talitha (Iota UMa)
        new StarEntry(142.882f, 51.677f, 3.18f, 0.46f),  // Theta UMa
        new StarEntry(154.274f, 42.914f, 3.45f, 0.03f),  // Tania Borealis (Lambda UMa)
        new StarEntry(155.582f, 41.499f, 3.05f, 1.59f),  // Tania Australis (Mu UMa)
        new StarEntry(169.620f, 33.094f, 3.48f, 1.40f),  // Alula Borealis (Nu UMa)
        new StarEntry(169.545f, 31.529f, 3.79f, 0.59f),  // Alula Australis (Xi UMa)
        new StarEntry(167.416f, 44.498f, 3.01f, 1.14f),  // Psi UMa

        // --- Cassiopeia (W) ---
        new StarEntry(2.295f, 59.150f, 2.27f, 0.34f),    // Caph (Beta Cas)
        new StarEntry(10.127f, 56.537f, 2.23f, 1.17f),   // Schedar (Alpha Cas)
        new StarEntry(14.177f, 60.717f, 2.15f, -0.15f),  // Gamma Cas (Navi)
        new StarEntry(21.454f, 60.235f, 2.68f, 0.13f),   // Ruchbah (Delta Cas)
        new StarEntry(28.599f, 63.670f, 3.38f, -0.15f),  // Segin (Epsilon Cas)
        new StarEntry(12.276f, 57.815f, 3.44f, 0.58f),   // Achird (Eta Cas)

        // --- Orion ---
        new StarEntry(88.793f, 7.407f, 0.42f, 1.85f),    // Betelgeuse (Alpha Ori)
        new StarEntry(78.634f, -8.202f, 0.13f, -0.03f),  // Rigel (Beta Ori)
        new StarEntry(81.283f, 6.350f, 1.64f, -0.22f),   // Bellatrix (Gamma Ori)
        new StarEntry(83.002f, -0.299f, 2.23f, -0.22f),  // Mintaka (Delta Ori - Belt)
        new StarEntry(84.053f, -1.202f, 1.69f, -0.19f),  // Alnilam (Epsilon Ori - Belt)
        new StarEntry(85.190f, -1.943f, 1.77f, -0.21f),  // Alnitak (Zeta Ori - Belt)
        new StarEntry(86.939f, -9.670f, 2.09f, -0.17f),  // Saiph (Kappa Ori)
        new StarEntry(83.784f, 9.934f, 3.39f, -0.18f),   // Meissa (Lambda Ori)
        new StarEntry(83.858f, -5.910f, 2.77f, -0.24f),  // Hatysa (Iota Ori)
        new StarEntry(81.119f, -2.397f, 3.35f, -0.17f),  // Eta Ori
        new StarEntry(72.460f, 6.961f, 3.19f, 0.45f),    // Tabit (Pi3 Ori)

        // --- Canis Major & Canis Minor ---
        new StarEntry(101.287f, -16.716f, -1.46f, 0.00f), // Sirius (Alpha CMa)
        new StarEntry(104.656f, -28.972f, 1.50f, -0.21f), // Adhara (Epsilon CMa)
        new StarEntry(107.098f, -26.393f, 1.84f, 0.67f),  // Wezen (Delta CMa)
        new StarEntry(95.675f, -17.956f, 1.98f, -0.23f),  // Mirzam (Beta CMa)
        new StarEntry(111.024f, -29.303f, 2.45f, -0.08f), // Aludra (Eta CMa)
        new StarEntry(95.078f, -30.063f, 3.02f, -0.19f),  // Furud (Zeta CMa)
        new StarEntry(114.825f, 5.225f, 0.34f, 0.42f),    // Procyon (Alpha CMi)
        new StarEntry(111.788f, 8.289f, 2.89f, -0.09f),   // Gomeisa (Beta CMi)

        // --- Auriga ---
        new StarEntry(79.172f, 45.998f, 0.08f, 0.80f),   // Capella (Alpha Aur)
        new StarEntry(89.882f, 44.947f, 1.90f, 0.03f),   // Menkalinan (Beta Aur)
        new StarEntry(89.930f, 37.213f, 2.62f, -0.08f),  // Mahasim (Theta Aur)
        new StarEntry(74.248f, 33.166f, 2.69f, 1.53f),   // Hassaleh (Iota Aur)
        new StarEntry(75.492f, 43.823f, 2.99f, 0.54f),   // Almaaz (Epsilon Aur)
        new StarEntry(76.629f, 41.234f, 3.17f, -0.18f),  // Haedus (Eta Aur)

        // --- Taurus & Pleiades ---
        new StarEntry(68.980f, 16.509f, 0.86f, 1.54f),   // Aldebaran (Alpha Tau)
        new StarEntry(81.573f, 28.607f, 1.65f, -0.13f),  // Elnath (Beta Tau)
        new StarEntry(84.411f, 21.143f, 3.00f, -0.19f),  // Tianguan (Zeta Tau)
        new StarEntry(67.154f, 19.180f, 3.53f, 1.01f),   // Ain (Epsilon Tau)
        new StarEntry(64.948f, 15.628f, 3.65f, 0.99f),   // Hyadum I (Gamma Tau)
        new StarEntry(56.871f, 24.105f, 2.87f, -0.09f),  // Alcyone (Eta Tau - Pleiades)
        new StarEntry(57.291f, 24.053f, 3.63f, -0.09f),  // Atlas (Pleiades)
        new StarEntry(56.219f, 24.113f, 3.70f, -0.11f),  // Electra (Pleiades)
        new StarEntry(56.457f, 24.368f, 3.87f, -0.07f),  // Maia (Pleiades)
        new StarEntry(56.582f, 23.948f, 4.18f, -0.06f),  // Merope (Pleiades)
        new StarEntry(56.302f, 24.467f, 4.30f, -0.11f),  // Taygeta (Pleiades)

        // --- Gemini ---
        new StarEntry(116.329f, 28.026f, 1.14f, 1.00f),  // Pollux (Beta Gem)
        new StarEntry(113.649f, 31.888f, 1.58f, 0.03f),  // Castor (Alpha Gem)
        new StarEntry(99.428f, 16.399f, 1.93f, 0.00f),   // Alhena (Gamma Gem)
        new StarEntry(95.740f, 22.514f, 2.88f, 1.64f),   // Tejat (Mu Gem)
        new StarEntry(100.983f, 25.131f, 2.98f, 1.40f),  // Mebsuta (Epsilon Gem)
        new StarEntry(110.031f, 21.982f, 3.53f, 0.34f),  // Wasat (Delta Gem)
        new StarEntry(93.719f, 22.507f, 3.28f, 1.60f),   // Propus (Eta Gem)

        // --- Summer Triangle (Lyra, Cygnus, Aquila) ---
        new StarEntry(279.235f, 38.784f, 0.03f, 0.00f),  // Vega (Alpha Lyr)
        new StarEntry(282.520f, 33.363f, 3.52f, 0.00f),  // Sheliak (Beta Lyr)
        new StarEntry(284.736f, 32.690f, 3.24f, -0.05f), // Sulafat (Gamma Lyr)
        new StarEntry(310.358f, 45.280f, 1.25f, 0.09f),  // Deneb (Alpha Cyg)
        new StarEntry(305.557f, 40.257f, 2.20f, 0.67f),  // Sadr (Gamma Cyg)
        new StarEntry(311.553f, 33.970f, 2.46f, 1.03f),  // Aljanah / Gienah Cygni (Epsilon Cyg)
        new StarEntry(296.244f, 45.131f, 2.87f, -0.03f), // Fawaris (Delta Cyg)
        new StarEntry(292.680f, 27.960f, 3.08f, 1.13f),  // Albireo (Beta Cyg)
        new StarEntry(318.234f, 30.227f, 3.20f, 0.99f),  // Zeta Cyg
        new StarEntry(297.696f, 8.868f, 0.76f, 0.22f),   // Altair (Alpha Aql)
        new StarEntry(296.565f, 10.613f, 2.72f, 1.52f),  // Tarazed (Gamma Aql)
        new StarEntry(298.828f, 6.407f, 3.71f, 0.86f),   // Alshain (Beta Aql)
        new StarEntry(286.353f, 13.863f, 2.99f, 0.01f),  // Okab (Zeta Aql)
        new StarEntry(291.375f, 3.115f, 3.36f, 0.32f),   // Delta Aql
        new StarEntry(286.562f, -4.883f, 3.43f, -0.09f), // Lambda Aql

        // --- Bootes & Corona Borealis ---
        new StarEntry(213.915f, 19.182f, -0.05f, 1.23f), // Arcturus (Alpha Boo)
        new StarEntry(221.247f, 27.074f, 2.35f, 0.97f),  // Izar (Epsilon Boo)
        new StarEntry(208.671f, 18.398f, 2.68f, 0.58f),  // Muphrid (Eta Boo)
        new StarEntry(218.019f, 38.308f, 3.03f, 0.19f),  // Seginus (Gamma Boo)
        new StarEntry(225.486f, 40.391f, 3.49f, 0.97f),  // Nekkar (Beta Boo)
        new StarEntry(228.876f, 33.315f, 3.47f, 0.95f),  // Delta Boo
        new StarEntry(233.672f, 26.715f, 2.22f, -0.02f), // Alphecca (Alpha CrB)

        // --- Leo ---
        new StarEntry(152.093f, 11.967f, 1.35f, -0.11f), // Regulus (Alpha Leo)
        new StarEntry(177.265f, 14.572f, 2.14f, 0.09f),  // Denebola (Beta Leo)
        new StarEntry(154.993f, 19.841f, 2.01f, 1.15f),  // Algieba (Gamma Leo)
        new StarEntry(168.527f, 20.524f, 2.56f, 0.12f),  // Zosma (Delta Leo)
        new StarEntry(168.560f, 15.430f, 3.33f, -0.01f), // Chertan (Theta Leo)
        new StarEntry(146.463f, 23.774f, 2.98f, 0.80f),  // Rasalas / Algenubi (Epsilon Leo)
        new StarEntry(154.173f, 23.417f, 3.44f, 0.31f),  // Adhafera (Zeta Leo)
        new StarEntry(151.833f, 16.763f, 3.52f, -0.03f), // Eta Leo

        // --- Virgo ---
        new StarEntry(201.298f, -11.161f, 0.97f, -0.23f), // Spica (Alpha Vir)
        new StarEntry(190.415f, -1.449f, 2.74f, 0.36f),   // Porrima (Gamma Vir)
        new StarEntry(195.544f, 10.959f, 2.83f, 0.94f),   // Vindemiatrix (Epsilon Vir)
        new StarEntry(203.673f, -0.596f, 3.38f, 0.10f),   // Heze (Zeta Vir)
        new StarEntry(193.901f, 3.397f, 3.38f, 1.58f),    // Minelauva (Delta Vir)
        new StarEntry(177.674f, 1.765f, 3.61f, 0.55f),    // Zavijava (Beta Vir)

        // --- Scorpius, Ophiuchus & Sagittarius ---
        new StarEntry(247.352f, -26.432f, 0.96f, 1.83f),  // Antares (Alpha Sco)
        new StarEntry(263.402f, -37.104f, 1.63f, -0.22f), // Shaula (Lambda Sco)
        new StarEntry(264.330f, -42.998f, 1.87f, 0.40f),  // Sargas (Theta Sco)
        new StarEntry(240.083f, -22.622f, 2.32f, -0.12f), // Dschubba (Delta Sco)
        new StarEntry(241.359f, -19.805f, 2.62f, -0.07f), // Acrab (Beta Sco)
        new StarEntry(252.541f, -34.293f, 2.29f, 1.15f),  // Larawag (Epsilon Sco)
        new StarEntry(262.691f, -37.296f, 2.69f, -0.22f), // Lesath (Upsilon Sco)
        new StarEntry(263.734f, 12.560f, 2.08f, 0.15f),   // Rasalhague (Alpha Oph)
        new StarEntry(257.595f, -15.725f, 2.43f, 0.06f),  // Sabik (Eta Oph)
        new StarEntry(265.868f, 4.567f, 2.77f, 1.16f),    // Cebalrai (Beta Oph)
        new StarEntry(243.586f, -3.694f, 2.74f, 1.58f),   // Yed Prior (Delta Oph)
        new StarEntry(276.043f, -34.385f, 1.85f, -0.03f), // Kaus Australis (Epsilon Sgr)
        new StarEntry(283.816f, -26.297f, 2.02f, -0.22f), // Nunki (Sigma Sgr)
        new StarEntry(285.653f, -29.880f, 2.60f, 0.08f),  // Ascella (Zeta Sgr)
        new StarEntry(275.249f, -29.828f, 2.70f, 1.38f),  // Kaus Media (Delta Sgr)
        new StarEntry(276.993f, -25.422f, 2.81f, 1.04f),  // Kaus Borealis (Lambda Sgr)

        // --- Perseus ---
        new StarEntry(51.081f, 49.861f, 1.79f, 0.48f),   // Mirfak (Alpha Per)
        new StarEntry(47.042f, 40.956f, 2.12f, -0.05f),  // Algol (Beta Per)
        new StarEntry(58.533f, 31.884f, 2.85f, 0.12f),   // Zeta Per
        new StarEntry(59.463f, 40.010f, 2.89f, -0.18f),  // Epsilon Per
        new StarEntry(46.199f, 53.506f, 2.93f, 0.70f),   // Gamma Per
        new StarEntry(55.731f, 47.788f, 3.01f, -0.13f),  // Delta Per
        new StarEntry(45.570f, 38.840f, 3.39f, 1.65f),   // Gorgonea Tertia (Rho Per)
        new StarEntry(56.080f, 32.288f, 3.83f, 0.05f),   // Atik (Omicron Per)

        // --- Pegasus & Andromeda (Great Square + Andromeda chain) ---
        new StarEntry(2.097f, 29.091f, 2.06f, -0.11f),   // Alpheratz (Alpha And)
        new StarEntry(17.433f, 35.621f, 2.05f, 1.58f),   // Mirach (Beta And)
        new StarEntry(30.975f, 42.330f, 2.10f, 1.37f),   // Almach (Gamma And)
        new StarEntry(9.832f, 30.861f, 3.27f, 1.28f),    // Delta And
        new StarEntry(346.190f, 15.205f, 2.49f, -0.04f), // Markab (Alpha Peg)
        new StarEntry(345.944f, 28.083f, 2.42f, 1.67f),  // Scheat (Beta Peg)
        new StarEntry(3.309f, 15.184f, 2.83f, -0.23f),   // Algenib (Gamma Peg)
        new StarEntry(326.046f, 9.875f, 2.38f, 1.52f),   // Enif (Epsilon Peg)
        new StarEntry(340.366f, 10.831f, 3.41f, -0.08f), // Homam (Zeta Peg)
        new StarEntry(340.751f, 30.221f, 2.94f, 0.86f),  // Matar (Eta Peg)

        // --- Draco & Cepheus ---
        new StarEntry(269.152f, 51.489f, 2.23f, 1.52f),  // Eltanin (Gamma Dra)
        new StarEntry(262.608f, 52.301f, 2.79f, 0.98f),  // Rastaban (Beta Dra)
        new StarEntry(245.998f, 61.514f, 2.74f, 0.91f),  // Athebyne (Eta Dra)
        new StarEntry(257.197f, 65.715f, 3.17f, -0.12f), // Aldhibah (Zeta Dra)
        new StarEntry(288.139f, 67.662f, 3.07f, 1.00f),  // Altais (Delta Dra)
        new StarEntry(231.232f, 58.966f, 3.29f, 1.16f),  // Edasich (Iota Dra)
        new StarEntry(211.097f, 64.376f, 3.65f, -0.05f), // Thuban (Alpha Dra)
        new StarEntry(319.645f, 62.586f, 2.45f, 0.22f),  // Alderamin (Alpha Cep)
        new StarEntry(322.165f, 70.561f, 3.23f, -0.22f), // Alfirk (Beta Cep)
        new StarEntry(354.837f, 77.632f, 3.21f, 1.03f),  // Errai (Gamma Cep)
        new StarEntry(332.714f, 58.201f, 3.35f, 1.57f),  // Zeta Cep

        // --- Hercules, Aries, Triangulum & Notable Bright Navigators ---
        new StarEntry(247.555f, 21.490f, 2.77f, 0.94f),  // Kornephoros (Beta Her)
        new StarEntry(250.322f, 31.603f, 2.81f, 0.65f),  // Zeta Her
        new StarEntry(258.662f, 14.390f, 3.06f, 1.44f),  // Rasalgethi (Alpha Her)
        new StarEntry(258.758f, 36.809f, 3.16f, 1.44f),  // Pi Her
        new StarEntry(31.793f, 23.462f, 2.00f, 1.15f),   // Hamal (Alpha Ari)
        new StarEntry(28.660f, 20.808f, 2.64f, 0.13f),   // Sheratan (Beta Ari)
        new StarEntry(28.270f, 29.579f, 3.41f, 0.49f),   // Mothallah (Alpha Tri)
        new StarEntry(32.386f, 34.987f, 3.00f, 0.14f),   // Beta Tri
        new StarEntry(344.413f, -29.622f, 1.16f, 0.09f), // Fomalhaut (Alpha PsA)
        new StarEntry(10.897f, -17.987f, 2.04f, 1.02f),  // Diphda / Deneb Kaitos (Beta Cet)
        new StarEntry(45.570f, 4.090f, 2.53f, 1.64f),    // Menkar (Alpha Cet)
        new StarEntry(141.897f, -8.659f, 1.98f, 1.44f),  // Alphard (Alpha Hya)
        new StarEntry(236.067f, 6.426f, 2.63f, 1.17f),   // Unukalhai (Alpha Ser)
        new StarEntry(194.007f, 38.318f, 2.89f, -0.12f), // Cor Caroli (Alpha CVn)
        new StarEntry(322.890f, -5.571f, 2.91f, 0.83f),  // Sadalsuud (Beta Aqr)
        new StarEntry(331.446f, -0.320f, 2.95f, 0.98f),  // Sadalmelik (Alpha Aqr)
        new StarEntry(305.253f, -14.781f, 3.08f, 0.79f), // Dabih (Beta Cap)
        new StarEntry(326.760f, -16.127f, 2.85f, 0.29f), // Deneb Algedi (Delta Cap)
        new StarEntry(222.720f, -16.042f, 2.75f, 0.15f), // Zubenelgenubi (Alpha Lib)
        new StarEntry(229.252f, -9.383f, 2.61f, -0.11f), // Zubeneschamali (Beta Lib)
    };

    /// <summary>
    /// Returns the shared 1024x512 RGBA8 J2000 bright star catalog texture, loading from disk cache
    /// (or baked Play assets directory) when present and generating atomically otherwise.
    /// </summary>
    public static ImageTexture GetOrCreateTexture(string bakedAssetsDir = null)
    {
        if (s_catalogTex != null)
            return s_catalogTex;

        byte[] rgba = null;
        if (!string.IsNullOrEmpty(bakedAssetsDir))
        {
            string bakedPath = Path.Combine(bakedAssetsDir, CacheFileName);
            TryReadCache(bakedPath, out rgba);
        }

        string userCachePath = ProjectSettings.GlobalizePath("user://cache/" + CacheFileName);
        if (rgba == null && !TryReadCache(userCachePath, out rgba))
        {
            rgba = GenerateCatalogRgbaBytes();
            TryWriteCacheAtomic(userCachePath, rgba);
        }

        Image img = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, rgba);
        s_catalogTex = ImageTexture.CreateFromImage(img);
        return s_catalogTex;
    }

    /// <summary>Bakes the deterministic J2000 star catalog binary cache into <paramref name="outDir"/>.</summary>
    public static string BakeStarCatalogCache(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, CacheFileName);
        byte[] rgba = GenerateCatalogRgbaBytes();
        TryWriteCacheAtomic(outPath, rgba);
        return outPath;
    }

    private static byte[] GenerateCatalogRgbaBytes()
    {
        byte[] rgba = new byte[Width * Height * 4];

        // 1. Deterministic Hipparcos-distribution background field (~1,450 stars, m_V = 3.4..6.2),
        // concentrated ~3x along the true J2000 galactic plane (NGP RA=192.86 deg, Dec=+27.13 deg).
        const double NgpX = -0.8676661;
        const double NgpY = 0.4559838;
        const double NgpZ = -0.1980764;

        ulong rng = 0x9E3779B97F4A7C15UL;
        int placedBg = 0;
        int guard = 0;
        while (placedBg < 1450 && guard < 12000)
        {
            guard++;
            double u1 = NextUnit(ref rng);
            double u2 = NextUnit(ref rng);
            double u3 = NextUnit(ref rng);
            double u4 = NextUnit(ref rng);
            double u5 = NextUnit(ref rng);

            double raRad = u1 * Math.Tau;
            double sinDec = 2.0 * u2 - 1.0;
            double cosDec = Math.Sqrt(Math.Max(0.0, 1.0 - sinDec * sinDec));
            double cx = cosDec * Math.Cos(raRad);
            double cy = sinDec;
            double cz = cosDec * Math.Sin(raRad);

            // Realistic galactic-plane star density enhancement.
            double galSinB = Math.Abs(cx * NgpX + cy * NgpY + cz * NgpZ);
            double keepProb = 0.30 + 0.70 * Math.Exp(-(galSinB * galSinB) / (0.28 * 0.28));
            if (u3 > keepProb)
                continue;

            // Hipparcos power-law magnitude distribution N(<m) ~ 10^(0.48*m) across [3.4, 6.2].
            double magV = 3.4 + 2.8 * Math.Pow(u4, 0.38);
            // Realistic spectral B-V distribution (peak around A/F/G/K stars, rare blue O/B & red M).
            double bv = -0.18 + 1.85 * Math.Pow(u5, 1.15);

            float raDeg = (float)(raRad * (180.0 / Math.PI));
            float decDeg = (float)(Math.Asin(Math.Clamp(sinDec, -1.0, 1.0)) * (180.0 / Math.PI));
            StampStar(rgba, raDeg, decDeg, (float)magV, (float)bv);
            placedBg++;
        }

        // 2. Stamp exact J2000 named navigational bright stars last so brighter stars always win their texel.
        for (int i = 0; i < s_namedStars.Length; i++)
        {
            StarEntry st = s_namedStars[i];
            StampStar(rgba, st.RaDeg, st.DecDeg, st.MagV, st.BvIndex);
        }

        return rgba;
    }

    private static void StampStar(byte[] rgba, float raDeg, float decDeg, float magV, float bvIndex)
    {
        double wrappedRa = ((raDeg % 360.0) + 360.0) % 360.0;
        double clampedDec = Math.Clamp(decDeg, -89.95, 89.95);

        int ix = (int)Math.Floor((wrappedRa / 360.0) * Width) % Width;
        int iy = Math.Clamp((int)Math.Floor(((90.0 - clampedDec) / 180.0) * Height), 0, Height - 1);

        float encodedMag = Math.Clamp((6.5f - magV) / 8.0f, 1.0f / 255.0f, 1.0f);
        byte aByte = (byte)Math.Clamp((int)Math.Round(encodedMag * 255.0f), 1, 255);
        BvToLinearRgb(bvIndex, out byte rByte, out byte gByte, out byte bByte);

        // Compensate equirectangular meridian convergence near the poles (|Dec| > 70 deg, e.g. Polaris at +89.26 deg)
        // so polar stars keep an isotropic ~0.13 deg (~1.5 screen px) circular footprint.
        double cosDec = Math.Cos(clampedDec * (Math.PI / 180.0));
        double texelWidthDeg = (360.0 / Width) * cosDec;
        int halfSpanX = Math.Abs(clampedDec) > 70.0
            ? Math.Clamp((int)Math.Floor(0.065 / Math.Max(texelWidthDeg, 0.002)), 0, 14)
            : 0;

        for (int dx = -halfSpanX; dx <= halfSpanX; dx++)
        {
            int tx = ((ix + dx) % Width + Width) % Width;
            int idx = (iy * Width + tx) * 4;
            if (aByte >= rgba[idx + 3])
            {
                rgba[idx + 0] = rByte;
                rgba[idx + 1] = gByte;
                rgba[idx + 2] = bByte;
                rgba[idx + 3] = aByte;
            }
        }
    }

    // Ballesteros (2012) B-V color index to effective blackbody temperature (K) and normalized linear sRGB tint.
    private static void BvToLinearRgb(float bv, out byte rByte, out byte gByte, out byte bByte)
    {
        float clampedBv = Math.Clamp(bv, -0.35f, 2.0f);
        float tK = 4600.0f * (1.0f / (0.92f * clampedBv + 1.7f) + 1.0f / (0.92f * clampedBv + 0.62f));
        float temp = Math.Clamp(tK, 2400.0f, 32000.0f) / 100.0f;

        float r;
        float g;
        float b;

        if (temp <= 66.0f)
        {
            r = 1.0f;
            g = Math.Clamp((float)(0.39008158 * Math.Log(temp) - 0.63184144), 0.0f, 1.0f);
            b = temp <= 19.0f
                ? 0.0f
                : Math.Clamp((float)(0.54320679 * Math.Log(temp - 10.0) - 1.19625409), 0.0f, 1.0f);
        }
        else
        {
            r = Math.Clamp((float)(1.29293619 * Math.Pow(temp - 60.0, -0.13320476)), 0.0f, 1.0f);
            g = Math.Clamp((float)(1.12989086 * Math.Pow(temp - 60.0, -0.07551485)), 0.0f, 1.0f);
            b = 1.0f;
        }

        // Gentle saturation preservation so O/B stars read blue-white and K/M stars read warm gold-amber.
        float maxC = MathF.Max(r, MathF.Max(g, b));
        if (maxC > 1e-4f)
        {
            r /= maxC;
            g /= maxC;
            b /= maxC;
        }

        rByte = (byte)Math.Clamp((int)Math.Round(r * 255.0f), 0, 255);
        gByte = (byte)Math.Clamp((int)Math.Round(g * 255.0f), 0, 255);
        bByte = (byte)Math.Clamp((int)Math.Round(b * 255.0f), 0, 255);
    }

    private static double NextUnit(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }

    private static bool TryReadCache(string path, out byte[] rgba)
    {
        rgba = null;
        try
        {
            if (!File.Exists(path))
                return false;

            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            uint magic = br.ReadUInt32();
            int version = br.ReadInt32();
            int w = br.ReadInt32();
            int h = br.ReadInt32();
            if (magic != CacheMagic || version != CacheFormatVersion || w != Width || h != Height)
                return false;

            int expectedLen = Width * Height * 4;
            byte[] data = br.ReadBytes(expectedLen);
            if (data.Length != expectedLen)
                return false;

            rgba = data;
            return true;
        }
        catch
        {
            rgba = null;
            return false;
        }
    }

    private static void TryWriteCacheAtomic(string path, byte[] rgba)
    {
        try
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = path + ".tmp." + System.Environment.ProcessId;
            using (var fs = new FileStream(tmp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(CacheMagic);
                bw.Write(CacheFormatVersion);
                bw.Write(Width);
                bw.Write(Height);
                bw.Write(rgba);
            }

            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        catch
        {
            // Non-fatal: runtime already holds the generated in-memory star catalog texture.
        }
    }
}
