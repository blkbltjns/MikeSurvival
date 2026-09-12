# Walking demand and eccentric damage by gradient

Literature review. Every claim is tagged **[measured]** (a number printed in the cited source),
**[estimated]** (arithmetic performed here on measured inputs, or interpolated between measured
points), or **[extrapolated]** (projected beyond the range or kind of evidence available).

Conversion used throughout: grade % = 100·tan(θ). 5% = 2.9°, 15% = 8.5°, 25% = 14.0°.
Franz & Kram report grades in degrees; Lay et al. report in percent. Both are stated per claim.

---

## 1. Muscle activation by gradient

### 1.1 The primary source

**Franz JR, Kram R (2012). The effects of grade and speed on leg muscle activations during
walking. *Gait & Posture* 35(1):143–147.**
Protocol: 10 young adults (5M/5F, 69.2 ± 13.1 kg), motorised treadmill, 7 grades (0, ±3, ±6, ±9°)
× 3 speeds (0.75, 1.25, 1.75 m/s), 1-minute trials. Surface EMG, right leg, stance phase.
Normalisation: full-wave rectified and normalised to the **mean amplitude over a complete stride
of level walking at 1.25 m/s**. Muscle means taken heel-strike→midstance for GMAX, BF, RF, VM and
midstance→toe-off for MG, SOL.

Activations at **+9° (15.8% grade)**, as multiples of the level-walking value **[measured]**:

| Muscle | Uphill +9° | Downhill −9° |
|---|---|---|
| Biceps femoris (BF) | 635% (6.35×) | not different from level |
| Gluteus maximus (GMAX) | 345% (3.45×) | not different from level |
| Vastus medialis (VM) | 366% (3.66×) | 246% (2.46×) |
| Rectus femoris (RF) | 165% (1.65×) | 310% (3.10×) |
| Medial gastrocnemius (MG) | 175% (1.75×) | significantly **reduced** at all downhill grades |
| Soleus (SOL) | 136% (1.36×) | significantly reduced at grades steeper than 3° |

Speed interaction **[measured]**: "these changes in muscle activations with grade became greater
with faster walking speed" — all muscles except GMAX showed a significant grade×speed interaction.
So the ratios above, which are the average across 0.75–1.75 m/s, are *larger* at 1.5 m/s than at
1.0 m/s. The paper does not print per-speed ratios in the abstract; Table S1 has them.

Significance boundaries **[measured]**: uphill increases significant at all grades for MG,
steeper than 3° for GMAX/BF/VM/SOL, steeper than 6° for RF. Downhill significant at steeper
than 3° for RF, steeper than 6° for VM.

### 1.2 What that implies at the requested grades

The paper's grades are 0, 5.2%, 10.5%, 15.8%. The model asks for 5%, 15%, 25%.

- **15% uphill** ≈ the paper's 15.8° — no interpolation needed. Use the table above directly.
- **5% uphill** ≈ the paper's 5.2° point. The paper reports the direction and significance of the
  change but does not print per-grade ratios in the accessible text. **[estimated]** from the
  paper's own scaling statements and the 10.5% point: demand increases roughly in proportion to
  grade at these shallow grades, so 5% grade sits at about **1.2–1.4× level** for the knee and
  ankle extensors and about **1.5–2.0×** for the hip extensors (BF and GMAX rise fastest and are
  already significant at 5.2°).
- **25% uphill (14.0°)**: NOT COVERED by Franz & Kram (max +9°/15.8%). Two adjacent sources exist:
  - **Lay AN, Hass CJ, Nichols RT, Gregor RJ (2007). *J Biomech* 40(6):1276–1285** walked 9
    volunteers on an instrumented ramp at **−39%, −15%, 0%, +15%, +39%** and recorded 8 lower-limb
    muscles including GMAX, RF, VM, BF, semimembranosus, SOL, MG, TA. The +39% condition is
    substantially steeper than 25% and is the nearest measured data above it. I could not retrieve
    Lay's numeric mean-activity values (paywalled; abstract reports direction and significance
    only). **[extrapolated]** to 25%: hip extensors continue to dominate the increase, and the
    ordering BF > GMAX > VM > RF > MG ≈ SOL holds.
  - **Franz & Kram (2013). *Gait & Posture* 37(3):378–384** (same protocol and normalisation as
    above, adding 10 old adults): young adults' **GMAX activity reached 33% MVC at +9°**, and 33%
    MVC during *level* walking in old adults (the paper reports the level figure for the old group;
    for young adults it reports only the +9° value). This is the closest thing in the literature to
    an absolute percent-of-max figure at a hiking grade, and it is discussed in §4.

### 1.3 Antagonist coactivation by grade

**Franz JR, Kram R (2013). *J Biomech* 46(3):535–540** adds the antagonist picture:
thigh antagonist coactivation increased with steeper **uphill** (+38% for CI_RF,BF and +75% for
CI_VM,BF at +9°) and **decreased** with steeper downhill (−31% for CI_VM,BF at −9°); lower-leg
coactivation increased with steeper **downhill** (+55% CI_MG,TA, +106% CI_SOL,TA at −9°)
**[measured]**. Co-contraction raises the force cost for the same net joint moment, so uphill
demand is understated by agonist EMG alone and downhill demand is understated more.

### 1.4 Joint moments by grade — measured at 15% and 39%, both directions

This is the most useful evidence in the review for the model's actual question, because it is
**mechanical rather than electrical** and it reaches grades the EMG studies do not.

Source: **Lay AN. *Neuromuscular Coordination during Slope Walking*. PhD dissertation, Georgia
Institute of Technology** — the dissertation underlying Lay AN, Hass CJ, Gregor RJ (2006),
*J Biomech* 39(9):1621–1628, which is paywalled and prints no numbers in its abstract. Numeric
tables extracted from the dissertation PDF **[measured]**.

Protocol: 9 healthy subjects, **overground on an instrumented ramp**, five grades
(−39%, −15%, 0%, +15%, +39% = −21°, −8.5°, 0°, +8.5°, +21°). **Self-selected speed chosen at 0% and
held constant across all grades**; the speed in m/s is not reported, but trials were discarded if
stance duration deviated more than ±5% from the subject's level average, which controls speed.
Stance duration 0.74–0.75 s across grades with no significant grade effect. Normalised stride
length 1.26 (−39%) / 1.42 (−15%) / 1.49 (0%) / 1.61 (+15%) / 1.53 (+39%) m/m.

Peak sagittal joint moments, N·m/kg, mean (SD):

| Variable | −39% | −15% | 0% | +15% | +39% |
|---|---|---|---|---|---|
| Peak ankle plantarflexor (AM2) | 0.92 (0.10) | 1.29 (0.11) | 1.64 (0.14) | 1.94 (0.22) | 1.95 (0.18) |
| Peak knee extensor, early stance (KM2) | 1.18 (0.27) | 0.88 (0.26) | 0.44 (0.20) | 0.64 (0.38) | 0.81 (0.41) |
| Hip extensor, early stance (HM1) | 0.75 (0.35) | 0.36 (0.32) | 0.54 (0.22) | 1.10 (0.38) | 1.93 (0.34) |
| Support moment, early stance (SM1) | 1.36 (0.31) | 1.11 (0.33) | 0.91 (0.23) | 1.79 (0.25) | 3.00 (0.44) |

**The four findings that matter for the demand table:**

1. **The peak knee extensor moment is highest DOWNHILL and lowest at level.** 0.44 N·m/kg at level,
   0.88 at −15%, 1.18 at −39% — a **2.7× increase** into the descent. Level walking has the lowest
   knee extensor demand of the three conditions. This is mechanical confirmation, from independent
   data, of the EMG result in §1.1: **treating downhill as "easy" for the legs is wrong
   specifically for the quadriceps.**
2. **The peak ankle plantarflexor moment collapses downhill.** 1.64 at level → 1.29 at −15% → 0.92
   at −39%, i.e. **44% below level** at the steepest descent. Again independently confirming the
   EMG finding that plantarflexors unload when descending.
3. **Going uphill barely changes the peak ankle moment.** 1.64 → 1.94 → 1.95 N·m/kg from level to
   +39%. The plantarflexors are already near their working peak at level; uphill adds little.
   Uphill is a **hip extensor** story: 0.54 → 1.10 → 1.93 N·m/kg, a **3.6× increase**.
4. **The support moment roughly triples uphill** (0.91 → 1.79 → 3.00 N·m/kg) and rises 50% downhill
   (0.91 → 1.36). The whole-leg mechanical load rises in *both* directions; only its distribution
   differs.

Percentage of stance spent absorbing power, from the same dissertation **[measured]**: knee 45.85%
at level → 68.29% at −15% → 87.32% at −39%; ankle 74.63 → 79.51 → 82.44; hip 40.49 → 80.49 →
73.66. The knee becomes overwhelmingly an energy-absorbing joint on a descent — the mechanical
signature of exactly the eccentric loading the damage term is trying to represent.

**Caveats**: 9 subjects, overground, speed not reported in absolute units, and grade is confounded
with normalised stride length (which varies non-monotonically). The dissertation is grey literature;
the peer-reviewed companion (Lay et al. 2006) does not print these tables, so if these *values* are
cited, the dissertation is the source.

### 1.5 The muscle-group problem the model has to face

The model describes legs as one group. The evidence says the gradient response is strongly
**non-uniform across the group** and, critically, that the **sign differs between uphill and
downhill**:

- Uphill: all three extensor groups (hip, knee, ankle) increase in activation **[measured]**, but in
  moment terms it is almost entirely the hip (3.6× at +39%) with the ankle essentially flat.
- Downhill: **only the knee extensors increase**; the ankle plantarflexors *decrease*
  significantly at all downhill grades **[measured]** in both EMG (Franz & Kram 2012, 2013; holds
  across the full 0.75–1.75 m/s speed range) and joint moment (Lay dissertation: −44% at −39%).

So a single per-leg demand number for downhill is an average of a large increase (knee) and a large
decrease (ankle). That is a real cost of the model's granularity, not a gap in the literature — but
it means the uphill and downhill numbers will each be wrong for some muscle group whichever way
they are set.

---

## 2. The eccentric side

This is the best-evidenced part of the question. The dominant modern protocol is Maeo and
colleagues' treadmill descent.

### 2.1 Maeo's downhill-walking series — the core quantitative anchors

**Maeo S, Yamamoto M, Kanehisa H, Nosaka K (2017). Prevention of downhill walking-induced muscle
damage by non-damaging downhill walking. *PLoS ONE* 12(3):e0173909.**
Protocol: untrained young men, 12 per group, **40 min treadmill descent at −28%, 5.0 km/h, with a
10%-body-mass backpack**. Measurements at 24, 48, 72 h. Control group results **[measured]**:

| Outcome | 40-min DW control group |
|---|---|
| Peak maximal knee extension strength reduction | −19.2 ± 6.9% |
| Peak plasma creatine kinase | 635.5 ± 306.0 U/L |
| Peak muscle soreness (0–100 mm VAS) | 81.4 ± 14.8 mm |

Preconditioning effect **[measured]**: a single 5-min descent at the same grade and load, one week
earlier, attenuated every outcome by 47–64% (−9.9 ± 9.6% strength, 339.3 ± 148.4 U/L CK, 27.8 ±
16.8 mm soreness). 5 min of *level* walking conferred no protection (−18.7 ± 11.0%, 639.6 ± 405.4
U/L, 72.0 ± 29.2 mm).

**Maeo S, Ochi Y, Yamamoto M, Kanehisa H, Nosaka K (2015). Effect of a prior bout of
preconditioning exercise on muscle damage from downhill walking. *Appl Physiol Nutr Metab*
40(3):274–279.**
Same condition (−28%, 5 km/h, 10% BM). 40-min descent: **MVC knee extension still −14 ± 10% at
48 h** **[measured]**. A 20-min preconditioning descent 1 or 4 weeks earlier reduced all changes by
54–61%; the 20-min bout's own effects were 67–69% smaller than the 40-min bout's. **The protective
effect lasted more than 4 weeks** **[measured]**.

**Maeo S, Yamamoto M, Kanehisa H (2016). *J Sports Sci* 34(21):2018–2026.**
4 weeks of weekly descent at −28%, 5 km/h, 10% BM. A ramp-up protocol (10→30→50→70 min) produced
**no** indication of damage at any point (CK always <185 U/L); a constant 40-min protocol produced
peak CK 485 U/L after the first session and no damage thereafter **[measured]**. Both groups gained
eccentric knee extension strength (+19% and +21%).

### 2.2 Gradient, speed and load dependence — read from the protocol differences

**Ahmadi S, Sinclair PJ, Davis GM (2008). *Clin Physiol Funct Imaging* 28(1):55–63.**
9 healthy males, **40 min at −25%, 6.4 km/h, 5% body-mass backpack**. MVC decreased, soreness and
myoglobin increased significantly (p<0.05) **[measured]**. Resting tissue oxygen saturation rose
immediately post and recovered within 24 h; desaturation/re-saturation kinetics during 30/50/80%
MVC isometric contractions became significantly faster than pre-exercise **[measured]**.

**Sargeant AJ, Dolan P (1987). Human muscle function following prolonged eccentric exercise.
*Eur J Appl Physiol* 56(6):704–711.**
4 subjects, **descent at −25%, 6.44 km/h, to volitional collapse** (duration 29–40 min) **[measured]**.
Oxygen uptake rose progressively from ~45% VO2max at 10 min to ~65% VO2max at the end. Maximal
voluntary isometric contraction and short-term concentric power were reduced immediately and the
reduction **persisted for 96 h**. Low-frequency fatigue confirmed (20 Hz:50 Hz tension ratio
depressed). All four subjects showed raised plasma CK. The same subjects then walked **uphill for
one hour at a significantly greater metabolic cost**, which produced no comparable loss of
function **[measured]**.

**Newham DJ, Jones DA, Edwards RHT (1986). Plasma creatine kinase changes after eccentric and
concentric contractions. *Muscle Nerve* 9(1):59–63.**
5 normal subjects performed the **same total work** walking up versus down a treadmill at 13°
(23% grade) **[measured]**:

| | Uphill (concentric) | Downhill (eccentric) |
|---|---|---|
| Peak plasma CK | 60–200 IU/L | 700–1500 IU/L |
| Time to peak | 24 h | 4–7 days |

This is the cleanest same-work, same-speed, same-grade comparison in the literature and it is the
single strongest statement of the asymmetry: **same work, 5–15× the enzyme efflux, and a peak
4–6 days later.**

**Nakayama A, Aoi W, et al. (2019). *J Physiol Sci* 69(1):31–38.**
10 healthy young adults, **30 min at −5% (and +5%), 6.0 km/h**, treadmill **[measured]**.
Next-day soreness was significantly higher downhill than uphill in thigh (1.0 ± 0.4 vs 0.4 ± 0.2),
lower leg (1.4 ± 0.5 vs 0.1 ± 0.1) and gluteus (3.3 ± 0.8 vs 0.3 ± 0.1); total 5.8 ± 1.4 vs
0.9 ± 0.3 (p<0.01). **Plasma CK was NOT significantly different between trials** (162.5 ± 23.4 vs
124.6 ± 12.8 IU/L, p=0.27), though the downhill mean was highest. Exercise intensity was *lower*
downhill (%HRmax 26.5 ± 7.4 vs 48.4 ± 13.5).

**This is the key finding for the 5% grade question**: at −5%, 30 minutes produces measurable
soreness but **no statistically significant CK rise**. Mild damage, not damage that shows in
enzymes.

**Camillo CA, Burtin C, et al. (2015). *Chron Respir Dis* 12(2):155–164.**
10 COPD patients (67 ± 7 y). Descent, descent carrying 10% body weight in a **vest**, and level
walking, randomised **[measured]**. Quadriceps potentiated twitch force fell −30 ± 14 N in DW and
−22 ± 16 N in loaded DW vs −3 ± 21 N for level walking. CK rose at 24 h after both descent
conditions only. **Both descent conditions showed lower ventilation and lower VO2 than level
walking** (p<0.05). Adding a chest-borne 10% load **did not enhance** the fatigue or metabolic
effects.

**Cho SY, Roh HT (2016). *J Phys Ther Sci* 28(5):1574–1576.**
8 obese women, **30 min at −15%**, 50% heart-rate reserve **[measured]**. CK, LDH, cartilage
oligomeric matrix protein and lactate all significantly increased immediately after; without poles,
CK, LDH and COMP were still significantly elevated at 2 h post. Trekking poles reduced the
response.

### 2.3 The classic stepping studies — the extreme end

**Newham DJ, Jones DA, Edwards RHT (1983). Large delayed plasma creatine kinase changes after
stepping exercise. *Muscle Nerve* 6(5):380–385.**
16 normal subjects, 20-min and prolonged step tests, followed up to 9 days **[measured]**.
Tenderness appeared **only** in the muscles that had stepped *down*. All subjects showed an early
CK rise (<400 IU/L); **8 of 16 showed a much greater response, up to 34,500 IU/L, peaking 4–5 days
after stepping**. This is the origin of the large delayed CK response attributed to eccentric
contraction.

**Newham DJ, Mills KR, Quigley BM, Edwards RH (1983). *Clin Sci (Lond)* 64(1):55–62.**
Step test with one leg concentrically and the contralateral eccentrically working **[measured]**.
Maximal voluntary force and the force:frequency relationship were altered bilaterally but more in
the eccentrically-contracting muscle; **recovery occurred over 24 h**. EMG activation increased
during exercise only in the eccentrically-contracting muscle, recovering on the same time course.
**Pain was first noted ~8 h after exercise and was maximal at ~48 h — at which point force
generation and electrical activation had already returned to pre-exercise values.**

**That dissociation matters for the model**: the *force* deficit and the *soreness* run on
different clocks. A single "muscle damage" term cannot be right for both, and if the term is meant
to depress strength, the 24 h force recovery here argues for a much faster tau than the soreness
time course would suggest.

**Newham DJ, McPhail G, Mills KR, Edwards RH (1983). *J Neurol Sci* 61(1):109–122.**
4 subjects, 20-min step test, bilateral biopsies **[measured]**. No abnormality in the
concentrically-working muscle. The eccentrically-working muscle showed damage immediately after
exercise, and **more marked damage involving a greater percentage of fibres at 24–48 h** — damage
progresses after the exercise stops.

**Jones DA, Newham DJ, Round JM, Tolfree SE (1986). Experimental human muscle damage: morphological
changes in relation to other indices of damage. *J Physiol* 375:435–448.**
Read in full from the page images at PMC1182768 (image-only scan, no OCR layer) **[measured]**.
Two protocols. Seven subjects performed maximal eccentric elbow flexor contractions against a winch
at 1/min for 20 min, then 2/min until force fell below 50% of starting force. **Two subjects
performed bilateral eccentric calf contractions by walking backwards down an inclined treadmill —
1.5 h and 2 h**; the second made "a deliberate effort to place as much strain as possible on the
calf by landing heavily on the extended leg." At the end of exercise both had marked calf tremor
and **neither could raise the heel off the ground when standing on one leg**. Results in §2.6 point
4 below. Note the paper contains **no isometric strength measurements** — verified by reading every
page, not inferred. Its weakness proxy is qualitative.

**The backwards-treadmill-walking protocol is the closest published analogue to sustained hiking
descent and it produced the largest damage in this entire review: ~80,000 i.u./l CK at day 6, with
myoglobinuria.** It also produced a documented non-responder under the same protocol.

**Jones DA, Newham DJ, Clarkson PM (1987). *Pain* 30(2):233–242.**
Elbow flexors: increased muscle stiffness and flexion deformity developed immediately, greatest
1–4 days later; tenderness and pain maximal at the same time; **the biceps was electrically silent
when painful** — the pain is not from ongoing contractile activity **[measured]**.

### 2.3b Concentric work does not do this — the direct contrast studies

**Davies CT, White MJ (1982). Muscle weakness following dynamic exercise in humans. *J Appl Physiol
Respir Environ Exerc Physiol* 53(1):236–241.**
5 healthy males, triceps surae, electrical stimulation plus MVC **[measured]**. After **1–2 h of
level running or uphill walking**, twitch and tetanic tensions fell (−8.9% twitch, −17.5% at 10 Hz,
−18.1% at 20 Hz) and MVC fell with the 100 Hz reduction — but **these effects recovered within
approximately 2 h**. In contrast, **box-stepping produced a greater and long-lasting fall in
low-frequency tetanic tension (at least 22 h) with a consistent fall in the 20/50 Hz ratio**.
The authors state plainly that long-lasting muscle weakness was "only observed after box-stepping
exercise" and **not** after prolonged walking or running.

**Davies CT, White MJ (1983). *Gerontology* 29(1):26–31.**
8 men aged 67–71, **30 min continuous uphill walking at 66–74% of predicted maximal aerobic power**
**[measured]**. MVC (1225 ± 185 N), twitch tension, tetanic responses at 10 and 20 Hz and the
fatigue index were **all unchanged after exercise** (only time-to-peak tension shortened,
p<0.001). Conclusion: relatively high-intensity, relatively long-duration uphill walking in healthy
elderly men does not impair force-generating capacity of the lower leg or increase fatigability.

**These two are the cleanest evidence for the asymmetry the model needs.** Prolonged *uphill*
walking at 66–74% of aerobic power leaves force generation intact; short *downhill* stepping leaves
it impaired for days. The difference is contraction type, not intensity — Sargeant & Dolan reached
the same conclusion with the same subjects walking uphill at a *higher* metabolic cost and showing
no comparable loss.

**Young K, Davies CT (1984). *Eur J Appl Physiol* 53(1):81–85.**
5 healthy males, prolonged **uphill** walking at ~75% VO2max, triceps surae **[measured]**. Muscle
weakness occurred in both high- and low-glycogen conditions but was significantly greater in the
low-glycogen condition (Po10 p<0.01, Po20 p<0.05, MVC p<0.05). Changing glycogen alone did not alter
force capacity at rest.

**This is the one measured substrate interaction with hiking-grade work that I found.** It supports
the model's existing decision to gate recovery on fuel: the same uphill work costs measurably more
strength when the muscle is glycogen-depleted.

**Rodio A, Fattorini L (2014). *Eur J Sport Sci* 14(8):806–812.**
32 young women, 6 weeks, 3 sessions/week, 30 min each **[measured]**. Four groups: level walking
(0%, 1.0 m/s), uphill (+20%, 0.75 m/s), **downhill (−20%, 1.36 m/s)** and mixed. Quadriceps MVC and
endurance time at 60% MVC measured before and after. **Only the downhill group improved MVC**
(both legs); Borg and VAS described light activity free of pain.

Two things follow. A 30-minute descent at −20% at hiking speed is a *low* enough stimulus to be
pain-free and tolerable as repeated training — which is why Maeo's preconditioning protocol works.
And downhill work is a genuine strength stimulus, not purely a cost, which the model's damage-only
treatment does not represent.

### 2.4 Individual variation

**Sherwood RA, Lambert A, Newham DJ, Wassif WS, Peters TJ (1996). *Ann Clin Biochem* 33(Pt 4):324–329.**
30 subjects of different ethnic origin, eccentric exercise **[measured]**. Basal CK differed by
group (Afro-Caribbean 201 ± 134 IU/L, Caucasian 81 ± 57 IU/L). **The intra-individual range of peak
post-exercise CK was 95–30,200 IU/L.** A subgroup of 15 repeated the bout 2 weeks later; **all**
showed a marked attenuation of enzyme efflux.

**Newham DJ, Jones DA (2016). Variable responses to eccentric exercise. *Eur J Appl Physiol*
116(10):2053–2054** is a published letter on exactly this problem.

### 2.5 Does damage scale with gradient, vertical drop, speed or load?

Nobody has run the controlled gradient series that would answer this. The honest summary from the
protocols above:

- **Gradient**: every protocol that produced large damage used a grade of −25% to −28%. The one
  protocol at −15% (Cho 2016) produced significant immediate CK/LDH rises in obese women at 50%
  HRR. The one at −5% (Nakayama) produced soreness but no significant CK rise. **[estimated]**
  There is a strong apparent gradient dependence across protocols, but grade is confounded with
  speed, load, duration and population in every comparison.

  **The nearest thing to a graded comparison, and it is confounded.** Malm C, Sjödin B, Sjöberg B,
  Lenkei R, Renström P, Lundberg IE, Ekblom B (2004). *J Physiol* 556(Pt 3):983–1000.
  45 min treadmill, four groups: downhill 4° (n=5), downhill 8° (n=9), uphill 4° (n=5), control
  (n=9). **Speed was NOT matched** — the 4° downhill group ran at 8.5 km/h and the 8° group at
  12.8 km/h, with %VO2max 48 vs 57 **[measured]**:

  | Group | Isometric knee-extension torque, pre → 24 h → 7 d |
  |---|---|
  | Downhill 4° | 194 → 196 → 198 Nm — **unchanged** |
  | Downhill 8° | 210 → 175 (−16.7%) → 185 Nm — **significantly reduced** |
  | Uphill 4° | 237 → 234 → 259 Nm — unchanged |

  Only the steeper downhill group lost strength. DOMS was 2 (0–4) at 4°, 3 (1–9) at 8°, and 0
  uphill. This is the only two-grade downhill comparison with strength outcomes that exists, and
  grade, speed and intensity all move together in it, so it cannot attribute the difference to
  grade. **[measured]** for the values, **[estimated]** for any gradient attribution.

  **Garnier et al. (2018). *Eur J Appl Physiol* 118(10):2039–2053.** 15 subjects, 45 min at 75% HR
  reserve at −15%, +1% and +15%. Isometric knee-extensor peak torque and voluntary activation fell
  ~15 ± 12% and ~4 ± 4% **in all three conditions** — slope did not change the acute torque loss,
  though peripheral fatigue markers (M-wave decrease in rectus femoris, Dt10/Dt100 −24 ± 19%) were
  greater downhill **[measured]**. This is acute fatigue, not 24–72 h EIMD, but it is a caution
  against assuming the acute response scales with grade.

- **Vertical descent**: no study I found expresses damage per metre of descent, and no study tests
  per-metre against per-step or horizontal distance as competing predictors. Total mechanical work
  over a step at −9° is 283% greater than level (Franz, Lyddon & Kram 2012, *J Biomech*
  45(2):257–262: −0.99 ± 0.07 vs −0.26 ± 0.03 J/kg/step, individual-limbs method) **[measured]**,
  and that work is proportional to grade × speed × (body + pack mass).

  **Per step is not supported, and one study argues against it.** Eston RG, Lemmey AB, McHugh P,
  Byrne C, Walsh SE (2000). *Scand J Med Sci Sports* 10(4):199–204 manipulated stride length (−8%,
  0, +8% of preferred) during downhill running and found **no effect on tenderness, CK or isometric
  peak force** **[measured]**. Changing step count at fixed distance and speed did not change
  damage. Since grade × descent distance is what varies when step count does not, this points at
  descent distance rather than step count.

  **Horizontal distance alone clearly does not drive it** **[measured]**: a flat road marathon
  produces CK 149.2 ± 66.0 → 315.7 ± 94.0 U/L (Kim et al. 2015, *J Clin Hypertens* 17(11):868–873,
  n = 40), while a mountain marathon of the **same 42.195 km** with 1,990 m of descent produces
  137.2 ± 36.0 → 1,528.8 ± 1,099.7 U/L at 24 h (Viribay et al. 2020, *Nutrients* 12(5):1367, n = 20
  elite). Roughly an order of magnitude at matched distance.

  **[extrapolated]** The unit most consistent with the data is **damage per metre of descent,
  scaled by body + carried mass** — but note that at fixed grade and speed, descent distance and
  duration are perfectly confounded, and no experiment separates them. See the two ladder tables
  below.

- **Speed**: not isolated in any descent protocol found. Speed varies confoundedly across protocols
  (Malm's 8.5 vs 12.8 km/h at 4° vs 8°). **No study held grade and duration fixed and varied
  downhill speed while measuring CK or strength loss** — this is unmeasured, not merely thin.

- **Load**: Maeo used 10% body mass throughout and it is the standard for the damaging protocols.
  Camillo found that a chest-borne 10% load during descent did **not** enhance quadriceps
  low-frequency fatigue in COPD patients **[measured]** — the one direct load test is negative.
  **No study compares packed loads at fixed grade, speed and duration with CK, strength or soreness
  as outcomes**; load appears in this literature only as a fixed protocol constant. The mechanism
  for a load effect is clean (eccentric work absorbed ≈ m·g·Δh, so ballast raises m) but the
  coefficient relating absorbed work to damage has not been measured. The nearest adjacent evidence
  is indirect: Soylu et al. (2025), *BMC Sports Sci Med Rehabil* 17:278 found overweight
  participants had significantly greater CK change ratios than normal-weight after a drop-jump
  protocol, with body weight positively correlated with CK at all timepoints **[measured]**.

- **Repeated bout**: large and durable, and this is the best-quantified relationship in the whole
  literature. 47–64% attenuation from 5 min of prior descent (Maeo 2017), 54–61% from 20 min (Maeo
  2015), protection still present at >4 weeks (Maeo 2015) **[measured]**. Extending the window:

  | Source | Repeated-bout finding |
  |---|---|
  | Byrnes et al. 1985, *J Appl Physiol* 59(3):710–715 | CK response reduced ~5-fold at 3 and 6 weeks; **no significant difference between bouts at 9 weeks** |
  | Clarkson, Nosaka, Braun 1992, *Med Sci Sports Exerc* 24(5):512–520 (n = 109) | At 10 weeks only CK and muscle shortening still reduced; **at 6 months only the CK response is reduced** |
  | Meneghel et al. 2014, *J Strength Cond Res* 28(10):2961–2966 | Second bout 2 weeks later: 1RM decline −10.2 ± 1.0% → −5.7 ± 1.5%; peak DOMS 3.8 → 1.7; peak CK 637 → 305 U/L (~50% attenuation) |
  | Chen et al. 2019, *Scand J Med Sci Sports* 29(5):725–735 | Second bout 2 weeks later: **CK and myoglobin did not increase significantly at all** |
  | Martínez-Navarro et al. 2026, *Sports (Basel)* 14(1):12 | 36 experienced trail runners, 5 km at −15%: those doing weekly downhill work had lower post-bout CK (182 ± 73 vs 290 ± 192 U/L, d = 0.64) and retained squat strength (+4 ± 10% vs −9.1 ± 16.8%, d = 0.87). **Strength-training history made no difference** |
  | Boyd et al. 2023, *Sports Med* 53(8):1537–1557 (meta-analysis, 23 studies) | Pre-conditioning lowered CK at 24/48/72/96 h (SMD −1.64 to −3.52) and DOMS (SMD −1.89 to −3.30); **more effective when performed 2–4 days before the damaging bout** than immediately before or 1–3 weeks before |

  Stated plainly: protection is large at 1–2 weeks, substantial at 3–6 weeks, partial at 10 weeks,
  and CK-only at 6 months. **A model that resets to zero protection after a few days off is not
  supported; ~50% protection for 1–6 weeks decaying over ~2–3 months is.** **[measured]**

### 2.5b Two dose ladders, and what they suggest about the damage currency

Both ladders hold grade, speed and load fixed within a laboratory, so vertical descent is
proportional to duration. Neither was designed as a dose–response.

**Ladder 1 — Maeo, −28%, 5 km/h, 10% body mass, treadmill:**

| Duration | Vertical descent | Peak CK | Peak MVC loss | Source |
|---|---|---|---|---|
| 5 min | ~110 m | 140.5 U/L — **no significant change** | 201.1 → 193.9 Nm — **none** | Maeo 2017 |
| 20 min | ~450 m | 67–69% smaller than the 40-min bout | present, minor | Maeo 2015 |
| 40 min | ~900 m | 635.5 ± 306.0 U/L | −19.2 ± 6.9% | Maeo 2017 |

**Ladder 2 — Schenk 2021, mountain ultramarathon, race distances:**

| Race | Vertical descent | Post-race CK |
|---|---|---|
| 69 km | 4,260 m | 1,562 ± 1,250 U/L |
| 121 km | 7,554 m | 4,933 ± 3,760 U/L |

Ladder 2 is +3,371 U/L for +3,294 m of extra descent, i.e. **~1,020 U/L per 1,000 m of descent**
**[estimated]** — arithmetic across two races that also differ in distance and duration, not a
fitted coefficient. It is, however, consistent with Ladder 1's shape, where ~900 m of descent at a
steeper grade produced 636 U/L. **No paper states or fits a CK-per-metre-of-descent multiplier.**

**The threshold implied by Ladder 1 matters for the model.** ~110 m of descent produced no
measurable change in CK, MVC or soreness. The model's existing −6% grade gate is therefore
directionally supported: there is a floor below which a descent is free. But note the floor is
expressed there in *grade*, and the Maeo ladder suggests it is really a function of *accumulated
descent at a given grade*, since the same grade produced nothing at 110 m and substantial damage at
900 m. **[extrapolated]**

### 2.5c Field studies — CK after real descents

All CK in U/L. This is the only place where large descent volumes have been measured in humans.

| Study | Event | Distance | Descent | CK before → after |
|---|---|---|---|---|
| Viribay 2020 | Mountain marathon | 42.195 km | 1,990 m | 137 ± 36 → **1,529 ± 1,100** at 24 h |
| Schenk 2021 | Südtirol Ultra Sky-Race | 69 km | 4,260 m | post-race **1,562 ± 1,250** |
| Pradas 2021 | Ultra-trail | 108 km | 5,800 m | 164 ± 69 → 3,252 ± 1,012 (amateur); 194 ± 42 → 4,262 ± 1,470 (trained) |
| Schenk 2021 | Südtirol Ultra Sky-Race | 121 km | 7,554 m | post-race **4,933 ± 3,760** |
| Magrini 2017 | Leadville 100 | 161 km | 4,800 m | 126 ± 64 → **14,569 ± 14,729** |
| Nieman 2005 | Western States | 160 km | 6,700 m | 159 ± 21 → **17,833 ± 2,883** |
| Belli 2018 | Mountain ultramarathon | 217 km | 12,200 m | 132 ± 18 → 18,667 ± 10,664 at 177 km → 19,157 ± 12,369 post |
| Kim 2015 | **Flat road marathon** | 42.195 km | ~0 | 149 ± 66 → **316 ± 94** |

**Two cautions that matter.**
1. **CK does not scale monotonically with descent at the extreme.** Saugy et al. (2013), Tor des
   Géants, 330 km with **24,000 m** of descent, produced only 3,719 ± 3,045 U/L — *less* than
   100–217 km races with a quarter of the descent. The authors attribute this to conservative
   anticipatory pacing and conclude the extreme race caused less neuromuscular fatigue, muscle
   damage and inflammation than shorter mountain ultras **[measured]**. There is a self-regulation
   confound at long distances that no per-metre model captures, and the model's fixed walking speed
   means it will not reproduce this.
2. **Sampling time dominates the number.** Viribay's mountain marathon roughly tripled between the
   finish line and 24 h; Belli's peaked at 177 km and then plateaued. Post-race samples
   systematically understate.

**Strength after real descents** **[measured]**: Saugy 2013 — knee-extensor MVC 390 → 290 N,
deteriorating to −24 ± 13% (KE) and −26 ± 19% (PF) at the finish of a 330 km race.
Martínez-Navarro 2020, *PLoS One* 15(9):e0238846 — 107.4 km race with 4,356 m descent: squat jump
24.2 ± 4.1 → 18.4 ± 4.2 cm (d = 1.4); a 65 km race showed no significant change.

**A useful negative control** **[measured]**: Jarstad E, Mamen A (2026), *Appl Physiol Nutr Metab*
51:1–14 — 1,130 km, 46-day Antarctic ski trek, ~9 h/day at ~62% HRmax, n = 1: **CK decreased 21%**.
Long low-intensity work with no descent is not damaging.

### 2.6 How long does it take to heal?

Measured recovery time courses **[measured]**:

- Newham 1983 (*Clin Sci*): step-test force deficit recovered over 24 h.
- Sargeant & Dolan 1987: reduced MVC and dynamic power **persisted 96 h** after 29–40 min at −25%.
- Newham 1983 (*Muscle Nerve*): CK peaks 4–5 days.
- Newham 1986: CK peaks 4–7 days.
- Maeo 2015: knee extension MVC still −14 ± 10% at 48 h.
- Maeo 2017: peak reduction −19.2%; MVC **still below baseline at 72 h**.
- Givoni B, Goldman RF (1971). Predicting metabolic energy cost. *J Appl Physiol* 30(3):429-433.- Hill MW, Hosseini EA, McLellan A, Price MJ, Lord SR, Kay AD (2020). *Front Physiol* 11:544559.
  19 community-dwelling older adults (~72 y), **30 min treadmill descent at only −10%** at
  self-selected speed (~4.0 km/h), no load. **Isometric knee-extensor MVC fell and remained
  significantly below baseline at every timepoint through 48 h, −27% to −38% (d = 1.50–2.15)**;
  concentric power at 180°/s reduced at 24 and 48 h; postural sway, Timed-Up-and-Go and sit-to-stand
  all impaired at 24 and 48 h but **not** at 1–30 min. The level-walking control group showed
  immediate impairments of similar size (MVC −23%) that **all returned to baseline within 15–30 min**.
  The authors' framing is the important part: it is the *time profile*, not the peak, that
  distinguishes eccentric from concentric work — same-day recovery versus multi-day decline.
- Coratella G, Varesco G, Rozand V, Cuinet B, Sansoni V, Lombardi G, Vernillo G, Mourot L (2024).
  *Eur J Appl Physiol* 124(6):1875–1883. 10 male recreational runners, **30 min treadmill descent
  at −20%, 10 km/h** — the closest protocol to hiking-grade descent with a full 4-day time course.
  Knee-extensor MVIC 608 ± 156 N → **500 ± 109 N at 24 h (84 ± 13%)** → 594 N at 48 h → **534 ± 118 N
  at 72 h (90 ± 13%)** → no significant difference from baseline at 96 h. Late-phase rate of force
  development fell to 63 ± 28% at 24 h and 74 ± 31% at 72 h; early phase unimpaired. Soreness by
  algometry peaked at 48 h. Authors' conclusion: "all muscle damage markers recovered in 4 days."
  **Caution: this study measured CK by CKM ELISA in pg/mL, not enzyme activity in IU/L. The values
  are not convertible and must not be tabulated alongside IU/L figures.**

#### The 32-hour tau, assessed against all of that

A 32-hour tau means a peak deviation decays to 37% of peak at 32 h and ~95% resolved by 4 days.

- **For soreness in a downhill-walking context: defensible.** Soreness peaks at 24–48 h and is
  resolved by 96 h in Coratella and in Qu et al. 2020, *J Athl Train* 55(4):329–335.
- **For strength: not defensible.** Measured strength recovery runs 4 days minimum for mild descent
  (Coratella, and even there the claim is "no longer statistically distinguishable at n = 10", not
  "within 5%"), through 7 days (Maeo 2017; Paulsen et al. 2010, *Med Sci Sports Exerc* 42(1):75–85:
  quadriceps force capacity −47 ± 5%, "not fully restored after 1 wk"), to 28+ days in single-joint
  models. Howell JN, Chleboun G, Conatser T (1993), *J Physiol* 464:183–196 state the half-time of
  recovery as **"as long as 5–6 weeks"** in elbow flexors. A τ of 32 h returns strength to within
  5% in ~5.3 days from the moment damage is applied.
- **For CK: defensible as an empirical lumped constant, wrong as physiology.** Human CK
  disappearance measured by reinfusing autologous enzyme-rich plasma gives a half-life of ~5.0 h
  (τ ≈ 7.3 h; Tommasini et al. 1983, *Am Heart J* 105(3):402–407) **[measured]**. A τ of 32 h is
  about 4.4× slower, which is what you expect if you fit the *observed* post-exercise curve: the
  decay limb is dominated by ongoing release from damaged muscle, not by clearance.
- **For swelling: no.** Howell 1993 measured a biphasic response, +3% immediately, then up to +9%,
  **elevated as long as 9 days**.

**Two structural objections that matter more than the number.**

1. **The measured strength curves are not monotonic, and a single decaying exponential cannot
   represent them.** Coratella's MVIC went 608 N pre → 500 N at 24 h → **594 N at 48 h** → 534 N at
   72 h → 608 N at 96 h: it recovered at 48 h and fell again at 72 h. Muanjai et al. (2019),
  *J Musculoskelet Neuronal Interact* 19(2):207–214 found MVC at day 2 significantly **lower** than
  immediately post-exercise in the slow-recovering subgroup — the deficit *grew* for ~4 days before
   resolving. If the model applies damage as an instantaneous step and decays it on one tau, it will
   **systematically understate the day-2-to-day-4 deficit** — exactly the window the survivor is in
   after a long descent. **[measured]** for the curves, **[estimated]** for the model consequence.
2. **One tau cannot serve all endpoints.** Strength is slowest, soreness peaks at 42–72 h, CK peaks
   at 24 h to 7 days depending on model, swelling runs 4–9 days. If the model has one
   `EimdTauHours`, 32 h is a compromise that makes strength recovery feel too fast and soreness
   about right. If it can carry separate constants per consequence, **32 h belongs to soreness and
   strength should be several days.** **[estimated]**
3. **No primary study reports a tau at all.** Every study reports timepoints. The only exponential
   fits in this literature are Muanjai's half-times — 23 h for *secondary damage development* (a
   rise, in a subgroup) and 28 h for MVC recovery in the **repeated-bout, protected** condition
   only. Neither is a decay constant for an unprotected first descent. Every monoexponential tau
   elsewhere in this field is PCr resynthesis kinetics, in seconds to minutes.
4. **Pain, enzyme release and tissue repair are three separate clocks, and this is the strongest
   structural objection to a single damage term.** Jones DA, Newham DJ, Round JM, Tolfree SE (1986).
   *J Physiol* 375:435–448 — read in full from the page images at PMC1182768, which is an
   image-only scan with no OCR layer. Protocol: **backwards walking down an inclined treadmill** in
   2 subjects (1.5 h and 2 h; the second making "a deliberate effort to place as much strain as
   possible on the calf by landing heavily on the extended leg"), plus 7 subjects doing maximal
   eccentric elbow flexor contractions. Measured **[measured]**:

   | Quantity | Time course |
   |---|---|
   | Calf pain | maximal **day 2**; gone by day 4 (one subject) and day 8 (the other) |
   | Plasma CK, calf (the high responder) | rose until **day 6**, reaching **~80,000 i.u./l**; ~45,000 on day 7, ~10,000 on day 8, approaching normal only at **~12 days** |
   | Technetium-99m pyrophosphate uptake | ~2 muscle/bone ratio day 3 → peak ~6 on **day 6** → baseline by day 12 |
   | Histology | biopsies days 3–5 largely normal; maximum mononuclear infiltration at **day 12**; regeneration evident by **day 20** |

   The two calves also establish how extreme the responder split is in primary data. Subject D.N.
   reached ~80,000 i.u./l with **myoglobinuria** on days 2–3 — the highest primary CK value in this
   entire review, above Newham 1983's 34,500 and above every field-race value except the largest
   ultramarathon means. Subject D.J., 33% *shorter* exposure under the same protocol, developed
   calf tremor and could not raise the heel on one leg, and **produced no CK rise whatsoever**.
   That is a categorical, not graded, difference from a modest exposure difference. It supports
   modelling individual susceptibility as its own parameter, not a single dose–response curve —
   and it corroborates Sherwood 1996's 95–30,200 IU/L spread across 30 subjects.
   Type II fibres (mostly type IIC) were preferentially damaged **[measured]**.

   **Consequence for the rule**: if the model ties soreness and strength cost to one variable, this
   paper is direct evidence against it. Soreness was gone by day 4–8 while CK was still 10,000–30,000
   i.u./l and infiltration was still climbing toward its day-12 peak.

**On the commonly repeated "CK peaks at 24–48 h": the primary data do not support a fixed peak
time** **[measured]**. Downhill running peaks at 24 h (Coratella), forearm flexors at 2 days
(Clarkson 1992) and 4 days (Muanjai 2019), the same authors' biceps at days 3–6 (Jones 1986), leg
curls at 72 h (Carmona 2018), classic stepping at 4–5 days (Newham 1983), downhill walking at
4–7 days (Newham 1986). The honest statement is "peak somewhere between 24 h and 7 days depending
on model and subject," with the classic stepping/walking literature specifically at the late end.
CK magnitude tracks peak height rather than following a fixed schedule.

---

## 3. The asymmetry

This is a clean, well-measured split, and it goes in *opposite directions* for the two quantities
the model tracks.

### 3.1 Metabolic cost — downhill is cheaper

**Minetti AE, Moia C, Roi GS, Susta D, Ferretti G (2002). Energy cost of walking and running at
extreme uphill and downhill slopes. *J Appl Physiol* 93(3):1039–1046.**
10 runners, treadmill, slope −0.45 to +0.45 (i.e. −45% to +45%), walking and running **[measured]**.

| Condition | Cost of walking (J·kg⁻¹·m⁻¹) |
|---|---|
| Minimum, at 1.0 ± 0.3 m/s, level | 1.64 ± 0.50 |
| At −0.10 (−10%) | 0.81 ± 0.37 |
| At −0.45 (−45%) | 3.46 ± 0.95 |
| At +0.45 (+45%) | 17.33 ± 1.11 |

Other measured findings: the minimum walking cost is on the level at ~1.0 m/s; the optimum gradient
for mountain paths approximated 0.20–0.30 for both gaits; mechanical efficiencies of walking above
+0.15 and below −0.15 attained those of concentric and eccentric contraction respectively.

**[estimated]** ratios to level at hiking speeds. The two columns are two independent sources, and
they disagree systematically — which is itself the finding:

| Grade | Minetti 2002 curve (via published polynomial, normalised to the measured 1.64 at level) | Johnson, Benjamin & Silverman 2002 measured equation, 1.1 m/s | Gross ml O₂/kg/min at 1.25 m/s |
|---|---|---|---|
| +25% | ~3.8 | 2.15 | ~33 |
| +15% | ~2.5 | 1.76 | ~24 |
| +5% | ~1.44 | 1.24 | ~16 |
| level | 1.00 | 1.00 | ~11 |
| −5% | ~0.66 | 0.81 | ~7 |
| −15% | ~0.37 | 0.68 | ~5 |
| −25% | ~0.62 | 1.09 | ~7 |

Minetti's curve is the steepest uphill; Johnson's cubic is the flattest. The level ratio of 1.0 is
common to all. **[estimated]** treat ±5% as reliable, ±15% as good, ±25% as order-of-magnitude.
Five independent sources agree on the *shape* and disagree on the *magnitude*: Minetti 2002
(minimum at −0.10), Johnson 2002 (minimum at −12.9%), Wanta, Nagle & Webb 1993 (minimum net VO₂ at
−9% at 1.5 m/s and −12% at 1.75 m/s), Santee et al. 2001 (minimum at −8%), Jessup et al. 2023
(minimum near −10%) **[measured]** for each minimum.

The downhill shape is **U-shaped and non-monotonic** — cost falls to a minimum between −8% and −13%
at roughly **half** the level cost, then rises again as the descent steepens, because braking work
grows. The asymmetry is therefore **not** a monotonic "uphill costs more": by −25% the metabolic
cost is back near level or above it, while the mechanical and damaging cost is at its highest.

**Directly measured validation of that U-shape** **[measured]**: Antonellis P, Frederick CM,
Gonabadi AM, Malcolm P (2020). *R Soc Open Sci* 7(2):191527. 10 males, 75.7 ± 13.4 kg, 1.0 m/s,
grades −6°, 0, +6° (≈ ∓10.5%). Net metabolic rate against grade is **significantly quadratic,
U-shaped, and not centred at 0°**. Numeric values are in figures only.
Also **[measured]**: Zai CZ, Grabowski AM (2020). *J Biomech* 103:109667. 10 subjects, 1.25 m/s,
0/±3/±6°, with reduced/added weight and added mass. At +3° and +6°, **body-weight support required
58% and 64% of net metabolic power versus 15% on the level**, while mass redirection required 19%
and 23% versus 35% on the level. There was **no significant difference downhill versus level** for
either fraction. The interpretation matters for the model: **the extra cost of going uphill is
dominated by the cost of supporting and generating force, not by the mechanical work of raising the
body.** That is the mechanism that would justify charging strength uphill rather than energy alone.

**Efficiency asymmetry — now verified from primary sources.**
Minetti AE, Ardigò LP, Saibene F (1993). *J Physiol* 472:725–735. 4 subjects, treadmill, multiple
speeds and gradients **[measured]**: negative-work efficiency 0.912 → 0.726 and positive-work
efficiency 0.182 → 0.146 as speed increased, and the **negative:positive efficiency ratio was
constant at 4.995 ± 0.125**. The same group's running paper (1994, *J Exp Biol* 195:211–225) gives
eff− 0.80, eff+ 0.18, ratio 4.4. So **one unit of negative work costs about one fifth of the same
unit of positive work** — the 5:1 figure is solid.
Minetti AE (1995). *J Appl Physiol* 79(5):1698–1703 gives the field form: ascensional cost 0.4 ml
O₂/kg per vertical metre climbed, **2.0 ml O₂/kg per vertical metre descended** — descending costs
5× more *per vertical metre*, which is consistent because you descend more metres for the same
energy than you would climbing them the other way.

**A correction I have to make about a source I nearly relied on.** The commonly repeated figures
"~25% concentric efficiency, ~120% eccentric efficiency" attributed to **Margaria R (1968),
*Int Z Angew Physiol* 25(4):339–351** could **not** be verified: that PubMed/Europe PMC record has
**no abstract field at all**, the full text is paywalled, and the 1938 Italian primary dataset
(*Atti Accad Naz Lincei* 7:299–368) is not indexed anywhere reachable. Treat the 120% as a derived
equivalence (0.25 × 5 = 1.25 from the verified 5:1 ratio), not a measured number. The 5:1 ratio
itself **is** verified, from Minetti 1993 and 1994.
Similarly, **no Franz & Kram paper on the metabolic cost of grade walking exists.** Their ten
co-authored papers are biomechanics and EMG only; the closest is Kram, Arellano & Franz (2011),
*Exerc Sport Sci Rev* 39(2):57–58, a commentary. The "uphill costs more because of muscle
efficiency rather than external work" argument comes from the Kram lab but from Hoogkamer, Taboga &
Kram (2014), *PeerJ* 2:e482, on **running**: efficiency of producing mechanical power to lift the
CoM was constant at ~29% independent of incline and speed, and their stated conclusion is that
"the metabolic cost of uphill running is not simply equal to the sum of the cost of level running
and the cost of performing work to lift the body mass against gravity." Do not attribute a
metabolic grade-walking result to Franz & Kram.

### 3.2 Force and activation — downhill is more expensive

Against the lower metabolic cost, the mechanical and neural cost of descending is higher:

- Negative mechanical work per step at −9° is **283% greater** than level; positive work is 84%
  lower (Franz, Lyddon & Kram 2012) **[measured]**. The leading leg alone performs 255% greater
  negative work (−0.09 ± 0.03 → −0.32 ± 0.06 J/kg/step).
- Knee extensor activation rises 2.5–3.1× at −9° (Franz & Kram 2012) **[measured]**.
- The leading leg's negative work is performed by **actively lengthening** muscle, which at matched
  activation produces several-fold higher force than shortening **[measured]** — this is the
  mechanism the downhill EMG ratios are a proxy for.
- Quadriceps low-frequency fatigue appears after descent and not after level walking at the same
  duration (Camillo 2015) **[measured]**.
- Sargeant & Dolan 1987: descent to collapse in 29–40 min while VO2 was only 45–65% VO2max, and the
  same subjects walked uphill for an hour at higher metabolic cost without comparable loss
  **[measured]**.

**The split stated plainly**: downhill walking costs the metabolism *less* and the muscle *more*.
Uphill walking costs the metabolism *more* and damages *less*. A model that charges strength and
reserve from the same scalar will get one of these two backwards at every downhill grade.

### 3.3 The two curves diverge within the same muscle group

The important consequence of §1.4: on a descent the metabolic cost falls while the **knee extensor
load rises**, and both are true at the same grade and speed.

At −15% (Lay dissertation, overground, speed fixed at the subject's level self-selected value):

| Quantity | Direction vs level |
|---|---|
| Metabolic cost of walking | **falls** to ~0.9× level (Minetti et al. 2002) |
| Peak knee extensor moment | **rises** to 2.0× level (0.44 → 0.88 N·m/kg) |
| Peak ankle plantarflexor moment | **falls** to 0.79× level (1.64 → 1.29 N·m/kg) |
| Fraction of stance spent absorbing power at the knee | rises from 45.9% to 68.3% |
| CK after a comparable descent | far above level — the only clear damage signal |

**[estimated]** Collapsing those two moment changes into one leg number is not straightforward,
because the plantarflexors carry ~70% of their maximal capacity during level walking while the knee
extensors carry only ~20% (van der Krogt et al. 2012, §4.1). A 44% rise in knee extensor moment
therefore costs a *larger fraction of that muscle's capacity* than the equivalent fall in
plantarflexor moment gives back, because the plantarflexors started much closer to their ceiling.
Taking level walking as ~45% of maximal leg demand on a capacity-weighted basis, the knee extensor
increase at −15% is worth roughly +5 points and the plantarflexor fall roughly −2 points, giving an
aggregate near **1.05–1.15× level**, rising further at steeper descents where the knee moment
reaches 2.7× level. This is arithmetic on measured moments combined with measured strength
capacities. It is not a measurement, the weighting is mine, and it is the weakest link in the
downhill numbers below — it is also the reason I have revised the downhill demand rows upward from
my first pass, where I had them at or below level.

---

## 4. Published percent-of-max figures for hiking grades

This is the thinnest section, and it is the one the model most needs.

**The single best figure that exists.** Franz & Kram (2013), *Gait & Posture* 37(3):378–384,
protocol 1.25 m/s treadmill, grades 0/+3/+6/+9° (0/5.2/10.5/15.8%), EMG normalised to **maximum
voluntary isometric contraction** (MVC against manual resistance, GMAX prone with leg extended):

> GMAX activity during level walking was 33% MVC. GMAX activity reached **33% MVC in young adults
> at +9°**, and **73% MVC in old adults at +9°**. **[measured]**

That is a genuine absolute percent-of-max number at a hiking grade — for one muscle, in young
adults, at 15.8% grade, unloaded. It establishes the scale: **the hip extensors are the muscle
group that saturates on an uphill hike.** It does not give quadriceps, hamstrings, or plantarflexor
percentages.

**The mass of gradient literature is normalised to level walking, not to max.** Franz & Kram 2012,
Lay et al. 2007, Wall-Scheffler et al. 2010 (*Am J Phys Anthropol* 143(4):601–611, 34 subjects,
1.2/1.5/1.8 m/s, inclines 0/10/15/20%, seven thigh and hip muscle groups, normalised explicitly to
the slowest level condition) all report ratios relative to a level-walking reference. That is
verifiable from the sources themselves: the y-axis of Franz & Kram 2012's Figure 2 is labelled in
**multiples of level walking on a 2–8 scale**, not in %MVC. Those ratios are directly usable as
*multipliers on a level-walking demand*, and not usable as absolute percent-of-max unless the
level-walking absolute value is known.

**I found no study reporting quadriceps, hamstring or plantarflexor EMG as an absolute percent of
MVC during uphill or downhill walking at hiking grades.** This is a systematic property of the
literature, not a gap in the search: the sloped-walking field normalises to level walking as a
matter of convention. I would not construct the number by multiplying Franz & Kram's 15.8° ratios
by a level-walking percent-of-MVC — see "What the evidence does not answer" for why that
multiplication is invalid.

### 4.1 An alternative percent-of-max quantity that is better grounded

There is a second way to express "percent of max" that is not EMG-based and is much better
evidenced: **joint moment during walking as a percentage of the maximal moment the joint can
produce.** van der Krogt MM, Delp SL, Schwartz MH (2012). How robust is human gait to muscle
weakness? *Gait & Posture* 36(1):113–119. 6 healthy adolescents, free walking speed 1.08 ± 0.16
m/s, OpenSim muscle-driven simulation, inverse-dynamics moments compared against experimental
strength measurements in similar groups **[measured]** — note the numbers are in the Discussion,
not the abstract:

| Joint / muscle group | Walking moment as % of maximal strength |
|---|---|
| Ankle plantarflexors | **~70%** |
| Hip flexors | **~71%** |
| Hip abductors | **~40%** |
| Hip extensors | **~23%** |
| Knee extensors | **~20%** |

The same study found gait tolerated a 40% generalised strength decrease before failing, and was
most sensitive to plantarflexors, hip abductors and hip flexors — most robust to hip and knee
extensors.

**This is a materially different picture from the EMG numbers and it may be the better unit for
this model.** By this measure level walking is *near-maximal for the plantarflexors and easy for
the knee extensors* — the opposite emphasis from an EMG reading, where the quadriceps at 5% looks
like the easiest contributor. The reason is that EMG %MVC measures activation, and moment %
of capacity measures load relative to strength; they are not the same quantity and they do not
rank muscles the same way.

Caveats: this is 6 adolescents at 1.08 m/s, and the authors describe the ratios as cross-study
comparisons with one value explicitly approximate. Supporting but weaker: Spinoso et al. (2019),
*J Aging Phys Act* 27(2):242–251 found functional demand (walking torque as % of maximal strength)
of 65% in young women and 90% in older women; Holmes & Boyer (2022), *Gait & Posture* 96:265–270
found knee extensor functional demand 36.0 ± 15.7% at preferred speed and 49.8 ± 16.1% at faster
speed, though in a knee-OA population.

**I am not recommending a change of unit.** I am reporting that the model's "percent of max" has
two incompatible published referents, that the EMG one is the one it currently uses, and that the
moment-over-capacity one is better supported for level walking and comes with a cost estimate
already attached.

---

## 5. Load interaction

**Sturdy JT, Rizeq HN, Whittier TT, Daquino CJ, Silder A, Corman AC, Sessoms PH, Silverman AK
(2025). Joint moments and muscle excitations increase with body-mass normalized backpacks across
walking slopes. *Gait & Posture* 120:234–241.**
14 healthy active-duty military service members, treadmill, uphill/level/downhill × baseline load
and heavy backpack load; surface EMG, full-body motion capture, ground reaction forces **[measured]**.

Findings:
- Backpack loads produced greater joint moments and muscle excitations on **all** slopes.
- **The effect of added backpack mass was greatest during uphill for hip extension and ankle
  plantarflexion moments.**
- Backpack loads produced **greater knee extension moment throughout stance when walking
  downhill**; level and uphill walking had a knee *flexion* moment in terminal stance that the
  backpack did not affect.

**Does the pack shift work from knee extensors to hip extensors or plantar flexors?** The direct
answer from Sturdy et al. is **no, not in that direction**: the pack amplifies the moment that is
already dominant for that slope — hip extension and ankle plantarflexion uphill, knee extension
downhill. It does not redistribute. **[measured]**

**Magnitude**: the abstract does not print the percentage increases per slope; those are in the
paper's tables. **[estimated]** from the general load-carriage literature and the Maeo protocols'
use of 10% body mass: a 10–20% body-mass pack scales joint moments roughly in proportion to total
mass, i.e. +10–20% at the joint that carries the slope's dominant demand, with the uphill hip and
ankle moments and the downhill knee moment at the top of that range.

**Load and downhill damage.** Camillo et al. 2015 tested a 10% body-weight chest vest during descent
and found **no enhancement** of quadriceps low-frequency fatigue or metabolic cost **[measured]**.
Maeo's damaging protocols all used a 10% body-mass backpack, so load is present in the damage
literature as a constant rather than as a variable. **[extrapolated]** There is no measured
dose–response for pack mass against descent damage. The Camillo negative result is the only direct
evidence and it points the other way from intuition.

**None of the load studies modified the gradient *response*** — i.e. nobody has measured whether a
pack changes the *slope* of activation against grade, only the intercept. All three of Franz &
Kram's studies are unloaded.

### 5.1 The prediction equations, and a warning about their grade terms

If the model uses a published equation rather than a fitted table, these are the three candidates and
each has a specific problem at hiking grades.

**Pandolf, Givoni & Goldman 1977** — Pandolf KB, Givoni B, Goldman RF. *J Appl Physiol Respir
Environ Exerc Physiol* 43(4):577–581, PMID 908672. The equation, verbatim from the paper's abstract
**[measured]**:

> M = 1.5W + 2.0(W + L)(L/W)² + η(W + L)(1.5V² + 0.35VG)
> M = metabolic rate, **watts**; W = subject weight, kg; L = load carried, kg; V = walking speed,
> m/s; G = grade, **%**; η = terrain factor (η = 1.0 for treadmill).

The grade term is **0.35·V·G**, acting on body+load mass, inside the terrain-factor bracket. **Its
empirical basis at hiking grades is weak in a way worth knowing**: the 1977 development protocol was
6 men walking at 1.0, 0.8, 0.6, 0.4 and 0.2 m/s with 32–50 kg backpacks, and 10 men standing — the
paper exists to *extend* the earlier formula downward in speed, and **there was no negative slope
data used in its development**. The grade term is therefore extrapolated into the model's range
rather than fitted there. The follow-up test is Pimental NA, Pandolf KB (1979), *Ergonomics*
22(8):963–973 — 8 fit men, grades −10 to +25%, loads 20 and 40 kg, speeds 0, 0.5 and 0.9 m/s — and
its own conclusion was that the equation **"should be revised to predict for negative grades."**
The commonly quoted "0–25% grade, 0–70 kg" validity range is a NATO RTO-TR-HFM-080 claim, not the
1977 paper's. Two further limits: the development body masses were narrowly clustered (78.2 ± 1.6
kg standing, 78.4 ± 3.8 kg moving), and for efforts over about 2 h the equation **under-estimates by
roughly 10–16%** (Patton et al. 1991, per NATO RTO-TR-HFM-080; Epstein et al. 1988 measured an
~8.8% VO₂ rise across 2 h). That last point is directly relevant if the model runs long marches at
real time.

**Santee et al. 2001** — Santee WR, Allison WF, Blanchard LA, Small MG. *Aviat Space Environ Med*
72(6):562–566, PMID 11396562. 16 subjects, treadmill, **fixed 1.34 m/s**, single grade per session,
grades −12 to +12%, loads 0/9.1/18.1 kg. **Nadir at −8%** **[measured]**. The model's **structure**
is verified: level cost + cost of vertical displacement of total mass, uphill multiplied by an
efficiency factor, downhill multiplied by an **exponential of slope angle** — the exponential being
necessary precisely because the downhill curve is U-shaped and cannot be extrapolated from the
uphill line **[measured]**. The **coefficients are not reported here**: the two available USARIEM
restatements of the equation disagree with each other, and evaluating either form produces downhill
costs that rise monotonically above level at every negative grade, contradicting Santee's own stated
−8% nadir. **Do not use the Santee equation from secondary restatements.** The paper states plainly
that it is built for 1.34 m/s and is not validated at other speeds.

**The ACSM walking equation** — VO₂ = 0.1·S + 1.8·S·G + 3.5, ml/kg/min, S in m/min, G as a decimal
fraction. Its 1.8·S·G term is **linear and unsigned, so it returns negative gross VO₂ below about
−5% grade — it is physically invalid downhill and must not be used there.** Its validity range is
now peer-reviewed rather than folklore: "most accurate at ambulatory speeds of 0.83–1.67 m/s",
quoted in Moore CC, Aguiar EJ, Ducharme SW, Tudor-Locke C (2021), *Med Sci Sports Exerc*
53(1):165–173 **[measured]**. Measured accuracy from the same paper (235 adults aged 21–84,
treadmill, 0% grade, k-fold cross-validated; bias is measured minus predicted, so negative bias
means the equation over-predicts):

| Speed band | Bias (ml/kg/min) | RMSE (ml/kg/min) |
|---|---|---|
| 0.89–1.56 m/s (normal, 872 bouts) | −2.11 ± 0.18 | 2.79 |
| 0.22–2.24 m/s (all, 1747 bouts) | −2.66 ± 0.20 | 3.70 |
| 0.89 m/s | — | 1.70 |
| 1.12 m/s | — | 1.86 |
| 1.34 m/s | — | 2.69 |
| 1.56 m/s | — | 4.44 |

**The ACSM equation is an over-predictor whose error roughly triples across the model's 1.0–1.5 m/s
band.** It should not be leaned on at the top of that range.

**Independent benchmark for all of them** **[measured]**: Looney DP et al. (2018), *Mil Med*
183(9–10):e357–e362, PMID 29860513 — 9 active-duty subjects, 10 km mixed-terrain **overground**
course with 30% and 45% body-mass loads, portable breath-by-breath calorimetry, six equations
compared. **Santee performed best** (bias −13 ± 87 W, RMSE 99 W), and their conclusion was that
current equations **under-estimate** complex-terrain load carriage, with the Santee correction
applied to Pandolf being "the most suitable approach". A separate field validation of Pandolf:
Weyand PG, Ludlow LW, Nollkamper JJ, Buller MJ (2021), *J Appl Physiol* 131(4):1272–1285 — 6,415 m
real course, gradients −3% to +5%, unloaded and torso-loaded; **Pandolf over-predicted by 17%**
unloaded and 13% loaded, against ACSM's 13% and a minimum-mechanics equation's 4%.

**Terrain factors are not from Pandolf.** The η table — 1.0 blacktop/treadmill, 1.1 dirt road, 1.2
light brush, 1.5 heavy brush, 1.8 swampy bog, 2.1 loose sand, 2.5/3.3/4.1 for 15/25/35 cm soft snow
— comes from Soule RG, Goldman RF (1972), *J Appl Physiol* 32(5):706–708, which Pandolf adopted. η is
defined on **flat** terrain, so applying it on a slope double-counts the penalty that the 0.35·V·G
grade term already carries. η is also inversely dependent on velocity and load, so a single constant
is an approximation — Richmond, Potter & Santee (2015) back-calculated Soule & Goldman's raw data
and found sand η ranged 1.84–2.45 and heavy brush 1.40–1.94. Richmond et al. is a free, openly
available USARIEM review that prints Pandolf, Givoni & Goldman, Santee's uphill and downhill forms,
the Pandolf downhill correction factor and the back-calculated terrain table side by side, and is the
practical entry point if the model adopts a published equation:
https://jhp-ojs-tamucc.tdl.org/jhp/article/view/67

**Predecessor and successor, for completeness.** Givoni B, Goldman RF (1971), *J Appl Physiol*
30(3):429–433 gives M = η(W+L)[2.3 + 0.32(V−2.5)^1.65 + G(0.2 + 0.07(V−2.5))] in **kcal/h**, V in
km/h, G in % — a **linear**, speed-dependent grade term with no V² term, and η acting on the whole
expression rather than only the walking term. Pandolf 1977 replaced it to work below 0.7 m/s. On the
modern side, Looney DP et al. (2019), *Med Sci Sports Exerc* 51(9):1954–1960 pools 95 participants
from 11 studies across **−40% to +45% grade** and up to 1.96 m/s into a single grade term covering
both signs, with SEE 0.42 W/kg — the widest validated range available, and therefore the best
candidate if a published equation is wanted. Its level form is Ṁ = 1.44 + 1.94S + 0.24S⁴ W/kg
(S in m/s) **[measured]**. The grade term itself is not reproduced here: the 2019 paper is paywalled
and the restatement inside the open-access 2022 companion is corrupted in the HTML rendering.

---

## 6. Is the flat-ground 5% figure right?

**The recorded basis, in full.** Ericson MO, Nisell R, Ekholm J (1986). Quantified electromyography
of lower-limb muscles during level walking. *Scand J Rehabil Med* 18(4):159–163. Retrieved in full
from a scan with no text layer and read page by page **[measured]**.

Protocol, from the paper rather than the abstract: **10 healthy well-trained men**, age 20–32
(mean 25.3 y), height 1.84 m, mass 76.2 kg. **Overground** walking on a level 10 m walkway in their
own shoes, **self-selected speed** — measured mean stride velocity **1.43 m/s** (SD 0.13), cadence
110.3 steps/min, stride length 1.56 m. Gait cycle heel-strike to heel-strike of the same limb,
stance 0–60%, sampled every 5% of the cycle. Normalised to a 5 s maximum isometric voluntary
contraction tested **in the same joint positions used for the walking trials**.

Per-muscle mean peak activity, as a percentage of maximal isometric EMG:

| Muscle | Mean peak % max isometric EMG | SD | Timing in cycle |
|---|---|---|---|
| Gluteus maximus | 15% | 13 | 5% (just after heel strike) |
| Gluteus medius | 13% | 7 | 10% |
| Rectus femoris | **5%** (both peaks) | 3 / 4 | 10%; second peak at start of swing |
| Vastus medialis | 14% | 6 | 5% |
| Vastus lateralis | 10% | 7 | 10% |
| Biceps femoris | 10% | 8 | 5–10% |
| Medial hamstring | 11% | 8 | 5–10% |
| Gastrocnemius medialis | **42%** | 18 | 40–45% (push-off) |
| Gastrocnemius lateralis | 19% | 16 | 40–45% (push-off) |
| Soleus | **40%** | 11 | 40–45% (push-off) |
| Tibialis anterior | 27% | 16 | heel strike (5%); second peak at 70% |

The paper also states quadriceps activity as "low, 5–14% of max EMG" across the cycle, and triceps
surae at "19 and 42% of max EMG" during push-off.

**Verdict: 5% is defensible only as a floor, and it is the wrong number for a whole-leg demand.**

Five separate problems:

1. **5% is the quadriceps figure specifically** — in fact the rectus femoris figure, and rectus
   femoris is the *lowest* of all eleven muscles measured. The abstract's "between 5 and 15%" is a
   range **across seven different muscles**, not a range for one muscle and not a whole-leg figure.
   Taking its floor as *the* leg demand selects the single smallest number in the paper.

2. **The plantarflexors are 3–8× higher and were left out.** Soleus 40%, gastrocnemius medialis
   42%, gastrocnemius lateralis 19%, all at push-off. These are not small muscles contributing a
   rounding error; they are the largest values in Ericson's table. A whole-leg demand cannot be 5%
   when the strongest measured component is 42%.

3. **The highest activity in level walking is at push-off, not heel-strike.** The model's recorded
   basis attributes the figure to heel strike. That is right for the hip and knee muscles but wrong
   for the ankle, which is where the large values live. Gluteus medius, rectus femoris and vastus
   lateralis also peak at 10% of the cycle, not at heel strike.

4. **"Mean peak per muscle" is not a single demand level.** Ericson measured individual muscles
   over the cycle; he never computed a whole-leg aggregate. Using a per-muscle peak as a sustained
   leg demand conflates two different quantities. A stance-average would be lower than these peaks;
   an instantaneous whole-leg sum would be different again.

5. **EMG percent-of-MVC is not force percent-of-max.** Surface EMG amplitude at a given submaximal
   force is not a linear readout of that force fraction, and walking is not isometric. Franz & Kram
   2012 state the limitation directly for their own data: "the mechanical behavior of muscle-tendon
   complexes cannot be directly inferred from EMG data alone" and, citing Lichtwark & Wilson (2006,
   *J Exp Biol* 209:4379–4388, PMID 17050853), note that **medial gastrocnemius fascicles generate
   force nearly isometrically when walking at moderate uphill and downhill grades (5.7°)** —
   measured by ultrasound, not inferred. So rising EMG at a grade need not mean rising fascicle
   force, and falling EMG need not mean falling force.

Three further published cautions on the EMG-to-force step, all citable:
- Yang JF, Winter DA (1984). *Arch Phys Med Rehabil* 65(9):517–521 normalised gait EMG four ways
  and found normalisation to peak or mean ensemble average **reduced** intersubject variability by
  12–73%, while normalisation **to 50% MVC or to EMG-per-unit-moment increased it**. Percent-of-MVC
  normalisation made between-subject comparability worse. This is why the Waterloo gait literature
  does not use %MVC at all.
- Burden A (2010). *J Electromyogr Kinesiol* 20(6):1023–1035 endorses isometric MVC as a
  normalisation reference but states that "neither method is guaranteed to be able to reveal how
  active a muscle is in relation to its maximal activation capacity."
- Farina D, Merletti R, Enoka RM (2004). *J Appl Physiol* 96(4):1486–1495 is the standard review on
  why surface EMG amplitude is not a direct measure of neural drive or force.

**Speed caveat**: Ericson's mean speed was 1.43 m/s, slightly *above* the model's 1.0–1.5 m/s band.
Since EMG amplitudes rise with walking speed, this makes Ericson's numbers marginally high as an
estimate for the middle of that band, not low.

**An **[estimated]** whole-leg figure**: pooling all eleven mean peak values gives a peak activation
across the leg of roughly **10–17% of max isometric EMG**, dominated by the plantarflexors. If the
model's "demand" is meant to be peak stance activation across the leg, the flat-ground value should
be **~10–15%, not 5%**. If it is meant to be a sustained average, **~8–12%** is more defensible.

**Consequence for the 12% threshold.** The model charges nothing at or below 12% of maximal demand.
If level walking truly sits at 10–15% rather than 5%, then flat walking already sits *at or above*
the threshold, and the whole charge curve is shifted. This is the most consequential finding in
this review and it should be resolved before the gradient numbers are fitted, because the gradient
multipliers will be fitted against a level-walking baseline.

I could not verify the 12% asymptote against either cited source. Rohmert (1960) is the origin of
the intensity–endurance-time curve family, and **Frey Law LA, Avin KG (2010). Endurance time is
joint-specific: a modelling and meta-analysis investigation. *Ergonomics* 53(1):109–129** performed
a systematic review of 194 publications and 369 data points and fitted joint-specific power models
**[measured]**; the paper's stated finding is that **endurance time varies systematically between
joints, that the ankle is most fatigue-resistant and the shoulder most fatigable, and that "a single
generalised ET model does not adequately represent fatigue across joints."** That is a caution
against a single 12% across leg, arm and trunk. I did not retrieve the fitted exponent or the
endurance-limit intercept from either paper, so **the 12% figure is the model's own synthesis and I
cannot confirm it from the sources it names.**

---

## What the evidence does not answer

1. **Absolute percent-of-MVC for the quadriceps, hamstrings or plantarflexors at any hiking grade.**
   The only absolute percent-of-max figure I located at a hiking grade is GMAX (33% MVC in young
   adults at +9°; 73% in old adults) from Franz & Kram 2013. Everything else is a ratio to level
   walking. **This is unmeasured.**

2. **A within-study gradient dose–response for eccentric damage.** No study descends the same
   subjects, at the same speed and load, at three or more grades and measures strength, CK and
   soreness. The apparent gradient dependence is inferred across protocols that differ in speed,
   load, duration and population. **Unmeasured.**

3. **Whether damage scales with vertical descent, horizontal distance, or total negative work.**
   No study reports a damage rate per metre of descent. Negative mechanical work per step is
   measured (Franz, Lyddon & Kram 2012) and scales with grade × speed, which makes "per metre of
   descent" the less likely of the three — but that is an inference from a mechanical proxy, not a
   damage measurement.

4. **The pack × gradient interaction for damage.** Maeo uses a 10% pack as a constant. Camillo's
   single load test found no enhancement from a 10% chest vest. Nobody has varied pack mass against
   descent damage. **Unmeasured.**

5. **Whether EMG ratios can be converted to force ratios.** Franz & Kram 2012 say explicitly they
   cannot be, and Lichtwark & Wilson 2006 (ultrasound) show gastrocnemius fascicles acting nearly
   isometrically at ±5.7°. Multiplying a level-walking percent-of-MVC by a Franz & Kram gradient
   ratio therefore produces a number that is not a force demand. If the model does this, it is
   doing something the source literature warns against.

6. **Downhill demand for the leg as a single group.** The measured response is a knee-extensor
   *increase* against a plantarflexor *decrease*. Any single downhill leg number is an average of
   opposite-signed changes, and I found no source that reports it.

7. **Time to full recovery after a severe descent, expressed as a time constant.** The measured
   endpoints are 48 h (−14%), 72 h, and 96 h (still impaired), with CK peaking at 4–7 days. No
   exponential fit is published, so a tau must be fitted, not cited.

8. **Any measured strength or reserve cost attributable specifically to walking on a 15% or 25%
   grade.** Every damage protocol that produced large effects used −25% or −28%. Nothing is
   published at +15%, +25%, or −15% for strength loss.
9. **Whether the recovery curve is even monotonic.** It is not, in the data that exist: Coratella's
   MVIC is *higher* at 48 h than at 24 h, and a slow-recovering subgroup in Muanjai 2019 was
   weaker at day 2 than immediately post-exercise. No study fits a model to a non-monotonic
   recovery, so there is no published functional form to copy.
10. **A per-metre-of-descent damage coefficient.** No paper states or fits one. The ~1,020 U/L per
    1,000 m I derived is arithmetic across two races that differ in distance and duration as well
    as descent, not a measured coefficient.
11. **Whether damage scales with vertical descent, duration, or absorbed work as competing
    predictors.** No human study tests these against each other. At fixed grade and speed,
    descent and duration are perfectly confounded and no experiment separates them.

---

## Implications for the rule

Two things must be stated before any numbers: the model's "percent of max" is **not** the same
quantity as the literature's "percent of MVC" (point 5 above), and the model's level-walking
baseline of 5% appears too low by roughly a factor of 2–3 for a whole-leg demand (point 3 in §6).

Candidate **force demand**, legs, walking, unloaded. Expressed two ways because the level-walking
baseline is the thing in dispute. Values are the metabolic-cost ratio from Minetti et al. 2002
(cross-checked against the Franz & Kram EMG ratios, which are steeper for the hip extensors and
flatter for the plantarflexors).

| Condition | Ratio to level | Demand, if level = 5% | Demand, if level = 12% | Confidence |
|---|---|---|---|---|
| Level | 1.00 | 5% | 12% | Level 5% is **not defensible** for whole-leg; see below |
| **+5%** | ~1.4 | **~7%** | **~17%** | **[estimated]** — two sources agree closely at this grade (Minetti 1.44, Johnson 1.24) |
| **+15%** | ~2.0 | **~10%** | **~24%** | **[measured]** for the EMG ratio (Franz & Kram +9° = 15.8%); **[estimated]** for the metabolic ratio (sources span 1.76–2.54) and for collapsing it to one leg scalar |
| **+25%** | ~2.8 | **~14%** | **~33%** | **[estimated]** for the metabolic ratio (sources span 2.15–3.80 — the widest disagreement of any grade). The joint-moment data at +39% (§1.4) independently support the shape: hip extensor moment 3.6× level, support moment 3.3× |
| **−5%** | ~0.75 | **~4%** | **~9%** | **[estimated]** — metabolic cost falls (sources span 0.66–0.81) while knee extensor moment rises; the two partly offset |
| **−15%** | ~0.5 | **~3%** | **~6%** | **[estimated]** — metabolic cost at its minimum region; but see the capacity-weighting caveat below, which argues the *leg* demand does not fall this far |
| **−25%** | ~0.8 | **~4%** | **~10%** | **[estimated]** — metabolic cost is back near level; sources span 0.62–1.09, the second-widest disagreement |

**Read that table with this warning.** The ratios are *metabolic*, and the leg-force demand is not
the metabolic cost. On a descent the two come apart in opposite directions (§3.3). The metabolic
ratios therefore set a **floor** on the downhill demand values, not the values themselves: the
capacity-weighted estimate in §3.3 puts −15% at 1.05–1.15× level and −25% at 1.2–1.35× level,
against metabolic ratios of 0.5 and 0.8. **I do not know which of those two is the better proxy for
what the model's strength-charge curve is calibrated against, and that is a question about the
model, not about the literature.** If the demand term is meant to represent metabolic load, use the
metabolic ratios. If it is meant to represent muscle load, use the capacity-weighted numbers, which
are higher downhill and lower uphill than the metabolic ones.

**What I would not defend.** The three downhill values in either currency. The measured response is
opposite-signed across muscle groups, no source nets it, the metabolic ratio is non-monotonic, the
capacity weighting in §3.3 is my arithmetic, and the metabolic sources disagree with each other by
up to 75% at −25%. Record whichever set is chosen as a placeholder, not a finding.

**One part of the downhill picture is not in doubt**, because two independent methods agree on it:
the **knee extensors** load up on a descent. EMG says 2.5–3.1× level at −9° (Franz & Kram 2012);
joint moments say 2.0× at −15% and 2.7× at −39% (Lay dissertation). If the model ever splits the leg
group, the quadriceps is the part that must be charged on a downhill — and it is also the part the
eccentric damage term describes, which is an argument for the damage term being separate from the
demand term.

**What is well measured.** The +15% uphill ratio (Franz & Kram 2012, 15.8%, 1.25 m/s, unloaded
treadmill) and the muscle-by-muscle breakdown at that grade. The joint moments at ±15% and ±39%
(Lay dissertation, overground, speed held at the subject's level self-selected value). And that the
hip extensors, not the quadriceps, are the group that approaches its maximum on an uphill hike (33%
MVC in young adults at +9°, 73% in active old adults — Franz & Kram 2013).

**On the flat-ground 5%.** Not defensible as a whole-leg demand, and the full Ericson table in §6
now shows exactly which number was taken: 5% is the **rectus femoris** value, the lowest of the
eleven muscles measured, from a 5–15% range spanning seven different muscles. The same paper
measures soleus at 40% and gastrocnemius medialis at 42%. **Candidate replacement: 10–12% for a
sustained whole-leg demand, or 15% if the model's "demand" means peak stance activation.**
Confidence: **[estimated]**, from Ericson's own reported values — the direction of the correction is
not in doubt, only its size. Note the knock-on: at 10–12% the level-walking demand sits *at* the
model's 12% charge threshold, which would need re-examining.

**Eccentric damage per hour of descent.** The model needs points per hour. The measured protocols
give total damage for a total descent; converting requires the duration, which is measured:

| Protocol | Grade | Speed | Load | Duration | Strength loss | CK peak | Source |
|---|---|---|---|---|---|---|---|
| Treadmill descent | −28% | 5.0 km/h | 10% BM | 40 min | −19.2 ± 6.9% | 636 ± 306 U/L | Maeo 2017 |
| Treadmill descent | −28% | 5.0 km/h | 10% BM | 40 min | −14 ± 10% at 48 h | — | Maeo 2015 |
| Treadmill descent | −28% | 5.0 km/h | 10% BM | 5 min | none significant | none significant | Maeo 2017 |
| Treadmill descent | −25% | 6.4 km/h | 5% BM | 40 min | MVC down, significant | — | Ahmadi 2008 |
| Treadmill descent | −25% | 6.44 km/h | unloaded | 29–40 min to collapse | sustained 96 h | raised | Sargeant 1987 |
| Treadmill descent | −15% | 50% HRR | unloaded | 30 min | — | CK/LDH up immediately, still up at 2 h | Cho 2016 |
| Treadmill descent | −5% | 6.0 km/h | unloaded | 30 min | — | **no significant rise** | Nakayama 2019 |

**[estimated]** per-hour damage rate, anchored on "the model's 40-minute descent at 5 km/h on a
25–28% grade should produce a peak strength deficit of about 15–20%". If the model's damage term is
expressed in the same points-per-hour currency as strength:

| Grade | Strength-loss points per hour of descent | Confidence |
|---|---|---|
| **−5%** | **~2–4** | **[extrapolated]** — Nakayama measured soreness with no significant CK rise at 30 min; this is a small-number guess consistent with "mild damage" and nothing more |
| **−15%** | **~8–12** | **[extrapolated]** — bracketed by Nakayama (−5%, negligible) and Maeo/Ahmadi (−25/−28%, 15–20% in 40 min ≈ 22–30 points/h). No direct measurement |
| **−25%** | **~22–30** | **[estimated]** — arithmetic on Maeo's −19.2% in 40 min and Ahmadi's protocol; the underlying measurement is solid, the per-hour conversion assumes damage accrues linearly in time, which no study tests |

**Three caveats I would not drop.** (a) The per-hour conversion assumes linear accrual; every
damaging protocol used a single bout and none varied duration systematically at fixed grade, so
linearity is assumed. Maeo 2016's ramp-up (10→30→50→70 min over 4 weeks) produced *no* measurable
damage at any session, which is evidence against a simple linear accumulation once adaptation is in
play. (b) Peak CK ranged 95–30,200 IU/L for the same eccentric bout across 30 subjects (Sherwood
1996) — a between-subject spread of over two orders of magnitude. Any single damage constant is a
population mean being applied to one individual. (c) The repeated-bout protection is large (47–64%)
and lasts over 4 weeks (Maeo 2015, 2017). If the model's repeated-bout damping does not reproduce a
protection window of that length, it will overstate damage on every descent after the first.

**On the 32 h tau.** Defensible for a moderate bout, too fast for a severe one and too fast by
2–3× if it is meant to track soreness rather than strength. Measured anchors: force deficit
recovered in 24 h after a 20-min step test (Newham 1983, *Clin Sci*); still present at 96 h after
29–40 min at −25% (Sargeant 1987); −14% at 48 h after 40 min at −28% (Maeo 2015); CK peaking at
4–7 days (Newham 1986). Confidence: **[estimated]**.

---

## Sources

- Ahmadi S, Sinclair PJ, Davis GM (2008). Muscle oxygenation after downhill walking-induced muscle
  damage. *Clin Physiol Funct Imaging* 28(1):55–63.
  https://doi.org/10.1111/j.1475-097X.2007.00777.x
- Burden A (2010). How should we normalize electromyograms obtained from healthy participants? *J Electromyogr Kinesiol* 20(6):1023-1035.
- Farina D, Merletti R, Enoka RM (2004). The extraction of neural strategies from the surface EMG. *J Appl Physiol* 96(4):1486-1495.
- Holmes SC, Boyer KA (2022). Knee extensor functional demand during walking. *Gait Posture* 96:265-270.- Camillo CA, Burtin C, Hornikx M, et al. (2015). Physiological responses during downhill walking.
  *Chron Respir Dis* 12(2):155–164. https://doi.org/10.1177/1479972315575717
- Cho SY, Roh HT (2016). Trekking poles reduce downhill walking-induced muscle and cartilage damage
  in obese women. *J Phys Ther Sci* 28(5):1574–1576. https://doi.org/10.1589/jpts.28.1574
- Clarkson PM, Nosaka K, Braun B (1992). Muscle function after exercise-induced muscle damage and
  rapid adaptation. *Med Sci Sports Exerc* 24(5):512–520.
- Coratella G, Varesco G, Rozand V, Cuinet B, Sansoni V, Lombardi G, Vernillo G, Mourot L (2024).
  Neuromuscular and muscle damage responses to downhill running. *Eur J Appl Physiol*
  124(6):1875–1883. https://doi.org/10.1007/s00421-023-05412-z
- Davies CT, White MJ (1982). Muscle weakness following dynamic exercise in humans. *J Appl Physiol
  Respir Environ Exerc Physiol* 53(1):236–241. https://doi.org/10.1152/jappl.1982.53.1.236
- Davies CT, White MJ (1983). Effects of dynamic exercise on muscle function in elderly men, aged 70
  years. *Gerontology* 29(1):26–31. https://doi.org/10.1159/000213091
- Ericson MO, Nisell R, Ekholm J (1986). Quantified electromyography of lower-limb muscles during
  level walking. *Scand J Rehabil Med* 18(4):159–163. https://pubmed.ncbi.nlm.nih.gov/3810082/
- Eston RG, Lemmey AB, McHugh P, Byrne C, Walsh SE (2000). Effect of stride length on symptoms of
  exercise-induced muscle damage during a downhill run. *Scand J Med Sci Sports* 10(4):199–204.
- Franz JR, Kram R (2012). The effects of grade and speed on leg muscle activations during walking.
  *Gait Posture* 35(1):143–147. https://doi.org/10.1016/j.gaitpost.2011.08.025
  (open: https://pmc.ncbi.nlm.nih.gov/articles/PMC3262943/)
- Franz JR, Kram R (2013). How does age affect leg muscle activity/coactivity during uphill and
  downhill walking? *Gait Posture* 37(3):378–384.
  https://doi.org/10.1016/j.gaitpost.2012.08.004 (open: .../PMC3538118/)
- Franz JR, Kram R (2013). Advanced age affects the individual leg mechanics of level, uphill, and
  downhill walking. *J Biomech* 46(3):535–540. https://doi.org/10.1016/j.jbiomech.2012.09.032
- Franz JR, Kram R (2014). Advanced age and the mechanics of uphill walking. *Gait Posture*
  39(1):135–140. https://doi.org/10.1016/j.gaitpost.2013.06.012 (open: .../PMC3842369/)
- Franz JR, Lyddon NE, Kram R (2012). Mechanical work performed by the individual legs during
  uphill and downhill walking. *J Biomech* 45(2):257–262.
  https://doi.org/10.1016/j.jbiomech.2011.10.034 (open: .../PMC3246037/)
- Frey Law LA, Avin KG (2010). Endurance time is joint-specific: a modelling and meta-analysis
  investigation. *Ergonomics* 53(1):109–129. https://doi.org/10.1080/00140130903389068
- Garnier YM, et al. (2018). Neuromuscular and peripheral fatigue after level, uphill and downhill
  running. *Eur J Appl Physiol* 118(10):2039–2053.
- Givoni B, Goldman RF (1971). Predicting metabolic energy cost. *J Appl Physiol* 30(3):429-433.- Hill MW, Hosseini EA, McLellan A, Price MJ, Lord SR, Kay AD (2020). Delayed impairment of
  neuromuscular and functional performance after a prolonged period of downhill walking in older
  adults. *Front Physiol* 11:544559. https://doi.org/10.3389/fphys.2020.544559
- Howell JN, Chleboun G, Conatser T (1993). Muscle stiffness, strength loss, swelling and soreness
  following exercise-induced injury in humans. *J Physiol* 464:183–196.
- Jarstad E, Mamen A (2026). Physiological responses during a 46-day Antarctic ski trek.
  *Appl Physiol Nutr Metab* 51:1–14.
- Jones DA, Newham DJ, Round JM, Tolfree SE (1986). Experimental human muscle damage: morphological changes in relation to other indices of damage. *J Physiol* 375:435-448.
  https://pmc.ncbi.nlm.nih.gov/articles/PMC1182768/
- Jones DA, Newham DJ, Clarkson PM (1987). Skeletal muscle stiffness and pain following eccentric
  exercise of the elbow flexors. *Pain* 30(2):233–242.
- Kim et al. (2015). *J Clin Hypertens* 17(11):868–873.
- Lay AN, Hass CJ, Nichols TR, Gregor RJ (2007). The effects of sloped surfaces on locomotion: an
  electromyographic analysis. *J Biomech* 40(6):1276–1285.
  https://doi.org/10.1016/j.jbiomech.2006.05.023
- Krieger T, Sato M, Gidley L, Ortega J, Lankford DE (2025). *Int J Exerc Sci* 18(7):995-1009.
- Johnson AT, Benjamin MB, Silverman N (2002). Oxygen consumption and hip moments during uphill and downhill walking. *Appl Ergon* 33(5):485-491.
- Jessup LN, Kelly LA, Cresswell AG, Lichtwark GA (2023). *J Appl Physiol* 135(6):1263-1267.- Lay AN. Neuromuscular Coordination during Slope Walking. PhD dissertation, Georgia Institute of Technology.
  https://repository.gatech.edu/handle/1853/7507
- Lay AN, Hass CJ, Gregor RJ (2006). The effects of sloped surfaces on locomotion: a kinematic and kinetic analysis. *J Biomech* 39(9):1621-1628.- Lichtwark GA, Wilson AM (2006). Interactions between the human gastrocnemius muscle and the
  Achilles tendon during incline, level and decline locomotion. *J Exp Biol* 209:4379–4388.
  https://doi.org/10.1242/jeb.02434
- Maeo S, Ochi Y, Yamamoto M, Kanehisa H, Nosaka K (2015). Effect of a prior bout of preconditioning
  exercise on muscle damage from downhill walking. *Appl Physiol Nutr Metab* 40(3):274–279.
  https://doi.org/10.1139/apnm-2014-0390
- Maeo S, Yamamoto M, Kanehisa H (2016). Downhill walking training with and without
  exercise-induced muscle damage similarly increase knee extensor strength. *J Sports Sci*
  34(21):2018–2026. https://doi.org/10.1080/02640414.2016.1149607
- Maeo S, Yamamoto M, Kanehisa H, Nosaka K (2017). Prevention of downhill walking-induced muscle
  damage by non-damaging downhill walking. *PLoS ONE* 12(3):e0173909.
  https://doi.org/10.1371/journal.pone.0173909
- Looney DP, Santee WR, Hansen EO, Bonventre PJ, Chalmers CR, Potter AW (2019). Estimating energy expenditure during level, uphill, and downhill walking. *Med Sci Sports Exerc* 51(9):1954-1960.- Looney DP, et al. (2018). *Mil Med* 183(9-10):e357-e362.- Margaria R (1968). Positive and negative work performances and their efficiencies in human
  locomotion. *Int Z Angew Physiol* 25(4):339–351. https://doi.org/10.1007/BF00699624
- Martínez-Navarro I, et al. (2020). *PLoS One* 15(9):e0238846.
- Martínez-Navarro I, et al. (2026). Downhill-specific training history and muscle damage in trail
  runners. *Sports (Basel)* 14(1):12.
- Malm C, Sjödin B, Sjöberg B, Lenkei R, Renström P, Lundberg IE, Ekblom B (2004). Leukocytes,
  cytokines, growth factors and hormones in human skeletal muscle and blood after uphill or
  downhill running. *J Physiol* 556(Pt 3):983–1000. https://doi.org/10.1113/jphysiol.2003.056598
- Minetti AE, Ardigò LP, Saibene F (1993). Mechanical determinants of gradient walking energetics in man. *J Physiol* 472:725-735.
  https://pmc.ncbi.nlm.nih.gov/articles/PMC1160509/
- Minetti AE, Ardigò LP, Saibene F (1994). *J Exp Biol* 195:211-225.
- Minetti AE (1995). Optimum gradient of mountain paths. *J Appl Physiol* 79(5):1698-1703.- Minetti AE, Moia C, Roi GS, Susta D, Ferretti G (2002). Energy cost of walking and running at
  extreme uphill and downhill slopes. *J Appl Physiol* 93(3):1039–1046.
  https://doi.org/10.1152/japplphysiol.01177.2001
- Muanjai P, et al. (2019). *J Musculoskelet Neuronal Interact* 19(2):207–214.
- Nakayama A, Aoi W, Takami M, Hirano N, Ogaya Y, Wada S, Higashi A (2019). Effect of downhill
  walking on next-day muscle damage and glucose metabolism in healthy young subjects. *J Physiol
  Sci* 69(1):31–38. https://doi.org/10.1007/s12576-018-0614-8
- Newham DJ, Jones DA, Edwards RHT (1983). Large delayed plasma creatine kinase changes after
  stepping exercise. *Muscle Nerve* 6(5):380–385. https://doi.org/10.1002/mus.880060507
- Newham DJ, Mills KR, Quigley BM, Edwards RH (1983). Pain and fatigue after concentric and
  eccentric muscle contractions. *Clin Sci (Lond)* 64(1):55–62.
  https://doi.org/10.1042/cs0640055
- Newham DJ, McPhail G, Mills KR, Edwards RH (1983). Ultrastructural changes after concentric and
  eccentric contractions of human muscle. *J Neurol Sci* 61(1):109–122.
- Newham DJ, Jones DA, Tolfree SE, Edwards RH (1986). Skeletal muscle damage: a study of isotope
  uptake, enzyme efflux and pain after stepping. *Eur J Appl Physiol* 55(1):106–112.
- Newham DJ, Jones DA, Edwards RHT (1986). Plasma creatine kinase changes after eccentric and
  concentric contractions. *Muscle Nerve* 9(1):59–63. https://doi.org/10.1002/mus.880090109
- Nagle FJ, Webb P, Wanta DM (1990). *Med Sci Sports Exerc* 22(4):540-544.- Pandolf KB, Givoni B, Goldman RF (1977). Predicting energy expenditure with loads while standing or walking very slowly. *J Appl Physiol Respir Environ Exerc Physiol* 43(4):577-581. PMID 908672.
- Pimental NA, Pandolf KB (1979). *Ergonomics* 22(8):963-973.- Paulsen G, et al. (2010). *Med Sci Sports Exerc* 42(1):75-85.
- Qu et al. (2020). *J Athl Train* 55(4):329-335.
- Looney DP, Santee WR, Hansen EO, Bonventre PJ, Chalmers CR, Potter AW (2019). Estimating energy expenditure during level, uphill, and downhill walking. *Med Sci Sports Exerc* 51(9):1954-1960.- Looney DP, et al. (2018). *Mil Med* 183(9-10):e357-e362.- Margaria R (1968). Positive and negative work performances and their efficiencies in human locomotion. *Int Z Angew Physiol* 25(4):339-351. doi:10.1007/BF00699624 -- WARNING: this record has NO abstract in PubMed or Europe PMC and the full text is paywalled; the widely quoted 25%/120% efficiencies could not be verified from it.- Rodio A, Fattorini L (2014). Downhill walking to improve lower limb strength in healthy young
  adults. *Eur J Sport Sci* 14(8):806–812. https://doi.org/10.1080/17461391.2014.908958
- Sargeant AJ, Dolan P (1987). Human muscle function following prolonged eccentric exercise.
  *Eur J Appl Physiol* 56(6):704–711. https://doi.org/10.1007/BF00424814
- Saugy J, et al. (2013). *PLoS One* 8(12):e82806.
- Schenk K, et al. (2021). Muscle damage and neuromuscular fatigue after ultramarathons of different distance. *Front Physiol*.
- Richmond PW, Potter AW, Santee WR (2015). Terrain factors for predicting walking energy expenditure. *J Sport Hum Perf* 3(3).
- Soule RG, Goldman RF (1972). Terrain coefficients for energy cost prediction. *J Appl Physiol* 32(5):706-708.- Sherwood RA, Lambert A, Newham DJ, Wassif WS, Peters TJ (1996). The effect of eccentric exercise
  on serum creatine kinase activity in different ethnic groups. *Ann Clin Biochem* 33(Pt 4):324–329.
- Santee WR, Allison WF, Blanchard LA, Small MG (2001). A proposed model for load carriage on sloped terrain. *Aviat Space Environ Med* 72(6):562-566.
- Moore CC, Aguiar EJ, Ducharme SW, Tudor-Locke C (2021). *Med Sci Sports Exerc* 53(1):165-173.- Soylu et al. (2025). *BMC Sports Sci Med Rehabil* 17:278.
- Spinoso DH, et al. (2019). Functional demand of walking in young and older women. *J Aging Phys Act* 27(2):242-251.- Sturdy JT, Rizeq HN, Whittier TT, et al. (2025). Joint moments and muscle excitations increase
  with body-mass normalized backpacks across walking slopes. *Gait Posture* 120:234–241.
  https://doi.org/10.1016/j.gaitpost.2025.04.007
- Tommasini G, Karlsberg RP, et al. (1983). Creatine kinase disappearance rate. *Am Heart J* 105(3):402-407.
- van der Krogt MM, Delp SL, Schwartz MH (2012). How robust is human gait to muscle weakness? *Gait Posture* 36(1):113-119.
  https://pmc.ncbi.nlm.nih.gov/articles/PMC4890623/- Viribay A, et al. (2020). *Nutrients* 12(5):1367.
- Wall-Scheffler CM, Chumanov E, Steudel-Numbers K, Heiderscheit B (2010). Electromyography
  activity across gait and incline. *Am J Phys Anthropol* 143(4):601–611.
  https://doi.org/10.1002/ajpa.21356
- Yang JF, Winter DA (1984). Electromyographic amplitude normalization methods: improving their sensitivity as diagnostic tools in gait analysis. *Arch Phys Med Rehabil* 65(9):517-521.
- Wanta DM, Nagle FJ, Webb P (1993). Metabolic response to graded downhill walking. *Med Sci Sports Exerc* 25(1):159-162.
- Weyand PG, Ludlow LW, Nollkamper JJ, Buller MJ (2021). Real-world walking economy. *J Appl Physiol* 131(4):1272-1285.
  https://pmc.ncbi.nlm.nih.gov/articles/PMC8560389/
- Zai CZ, Grabowski AM (2020). *J Biomech* 103:109667.- Young K, Davies CT (1984). Effect of diet on human muscle weakness following prolonged exercise.
  *Eur J Appl Physiol Occup Physiol* 53(1):81–85. https://doi.org/10.1007/BF00964695
