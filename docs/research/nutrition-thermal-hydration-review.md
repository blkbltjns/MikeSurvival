# Nutrition, Thermoregulation, Hydration, and Cardiovascular Readouts — Literature Review

Literature review backing `NutritionStore`, `EnvironmentState`, `ClothingState`, `ThermalState`,
`HydrationState`, and `CardioState` in `src/MikeSurvival.Model`.

Every quantitative claim is tagged:
- **[measured]** — printed directly in the cited primary source or standard.
- **[estimated]** — derived by unit conversion or arithmetic on measured inputs.
- **[design choice]** — model shaping value where physiology supplies direction or a band but not a single point constant.

---

## 1. Nutrition, Gastric Emptying, and Multi-Day Energy Balance

### 1.1 Tissue energy densities and fat/lean partitioning

**Hall KD (2008). What is the required energy deficit per unit weight loss? *International Journal of Obesity* 32(3):573–576. PMID: 17848938.**
- Body fat mass energy density: **$\rho_F = 39.5\text{ MJ/kg}$** ($\approx 9{,}440\text{ kcal/kg}$) **[measured / published model constant]**.
- Fat-free (lean) mass energy density: **$\rho_L = 7.6\text{ MJ/kg}$** ($\approx 1{,}815\text{ kcal/kg}$, accounting for tissue protein, glycogen, and associated intracellular water) **[measured / published model constant]**.
- Forbes partitioning relationship: $\frac{d\text{FFM}}{d\text{FM}} = \frac{C}{\text{FM}}$ with **$C = 10.4\text{ kg}$** **[measured / published model constant]**. Converting to energy shares of a caloric deficit gives the lean energy fraction $p_{\text{lean}} = \frac{C\rho_L}{C\rho_L + \text{FM}\cdot\rho_F}$ **[estimated]** — roughly 14% of energy deficit from lean mass at 12 kg body fat, rising smoothly toward 29% at 5 kg body fat.

### 1.2 Acute fasting fat oxidation vs. protein breakdown and fat mobilization ceiling

**Cahill GF Jr (2006), *Annu Rev Nutr* 26:1–22; Owen OE et al. (1967), *J Clin Invest* 46(10):1589–1595; Venables MC, Achten J, Jeukendrup AE (2005), *J Appl Physiol* 98(1):160–167 (PMID: 15333616).**
- On Day 2 of total fasting in a standard 70 kg adult at rest (~1,800 kcal/day), adipose tissue supplies **~130–160 g/day of fat** while protein breakdown runs **~70–75 g/day**, rising to **~200–250 g/day of fat** with daily walking **[measured]**.
- In 300 overnight-fasted healthy adults performing treadmill exercise, maximal fat oxidation (`Fatmax`) averaged **$7.8 \pm 0.13\text{ mg/kg FFM/min}$** (~**0.53 g/min** = **31.8 g/h** = **~300 kcal/h** for 68 kg FFM) **[measured]** (Venables et al. 2005, PMID 15333616). The model applies Forbes–Hall partitioning capped by `Fatmax` ($7.8\text{ mg/kg FFM/min}$ scaled down smoothly as body fat falls from 12 kg toward the 3.2 kg essential floor) **[measured ceiling, design taper]**, so normal-fat fasted walking oxidizes lipid cleanly without forcing artificial protein catabolism while severely depleted body fat forces steep lean loss.

### 1.3 Hepatic glycogen, brain glucose, and ketotic sparing

**Rothman DL, Magnusson I, Katz LD, Shulman RG, Shulman GI (1991). Quantitation of hepatic glycogenolysis and gluconeogenesis in fasting humans with $^{13}\text{C}$ NMR. *Science* 254(5031):573–576.**
- Fed adult liver glycogen stores run roughly **80–110 g** **[measured]**; the model sets capacity at **100 g** (400 kcal) **[estimated]**.
- During total fasting, hepatic glycogenolysis supplies most endogenous glucose over the first ~22 hours and hepatic glycogen is virtually exhausted by **24–48 hours** **[measured]**.

**Cahill GF Jr (2006). Fuel metabolism in starvation. *Annual Review of Nutrition* 26:1–22.**
- Postabsorptive brain glucose oxidation runs **100–120 g/day** ($\approx 5.0\text{ g/h}$) **[measured]**.
- During prolonged starvation, ketone bodies ($\beta$-hydroxybutyrate, acetoacetate) replace 50–70% of brain fuel, reducing net brain glucose use toward **~40 g/day** ($\approx 1.7\text{ g/h}$) **[measured]**. The model interpolates brain glucose demand linearly between 5.0 g/h (full liver) and 1.7 g/h (depleted liver) **[design choice]**.

### 1.4 Gastric emptying and exercise slowdown

**Hunt JN, Stubbs DF (1975). The volume and energy content of meals as determinants of gastric emptying. *Journal of Physiology* 245(1):209–225. PMID: 1127608.**
- Gastric emptying is regulated primarily by nutritive energy density so duodenal caloric delivery stays near **2–4 kcal/min** (**120–240 kcal/h**) **[measured]**.
- Model macro emptying rates: carbohydrate **240 kcal/h** **[measured band]**, protein **180 kcal/h** **[design choice]**, fat **135 kcal/h** **[design choice]**, combined via harmonic mean by stomach macro share (~190 kcal/h for a 50/30/20 mixed meal).

**Leiper JB, Prentice AS, Wrightson C, Maughan RJ (2001). Gastric emptying of a carbohydrate-electrolyte drink during a soccer match / high-intensity exercise.**
- Exercise below ~60–70% $\text{VO}_2\text{max}$ has minimal effect on gastric emptying, whereas intensity at or above **70% $\text{VO}_2\text{max}$** slows emptying via splanchnic vasoconstriction **[measured]**. The model reduces emptying up to **40%** linearly from 70% to 100% $\text{VO}_2\text{max}$ **[design choice]**.

### 1.5 Glycogen-bound water and metabolic water

- **Olsson KE, Saltin B (1970). Variation in total body water with muscle glycogen changes in man. *Acta Physiol Scand* 80(1):11–18.** Each gram of stored glycogen binds **~3 g of water** **[measured]**.
- **Sawka MN, Cheuvront SN, Carter R III (2005). Human water needs. *Nutrition Reviews* 63(6 Pt 2):S30–S39. PMID: 16028570.** Metabolic water production runs **250–350 mL/day** at rest (~**0.12 mL/kcal** oxidized) **[measured / estimated]**.
- Reference body composition for an 80 kg fit adult male: **12.0 kg** fat (15% BF), **68.0 kg** lean mass, **3.2 kg** essential fat floor (~4%; Friedl et al. 1994), **45.0 kg** survival lean floor (~33% lean loss; Henry 1990), awake quiet resting metabolic rate **105 W** (~1.20× 88 W supine BMR; ~53 W/m² seated/standing 1.0 MET, ASHRAE 55 / Ainsworth Compendium) and sleep metabolic rate **75 W** (~0.85× BMR) **[measured bands]**. BMR scales across body-composition changes with 97% lean / 3% adipose weighting (Wang et al. 2010, *Am J Clin Nutr* 92:1369–1377) **[measured]**. Concurrent exogenous carbohydrate oxidation spares up to 20% of working muscle glycogen during prolonged exercise (Coyle et al. 1986, *J Appl Physiol* 61:165–172) **[measured]**. Stomach solid capacity ceiling **2,500 kcal** **[design choice]**.

---

## 2. Thermoregulation, Clothing, and Environment

### 2.1 Gagge two-node core/skin thermal balance

**Gagge AP, Stolwijk JAJ, Nishi Y (1971). An effective temperature scale based on a simple model of human physiological regulatory response. *ASHRAE Transactions* 77(1):247–262; ASHRAE Standard 55.**
- Mean tissue specific heat: **$c_b = 3.47\text{ kJ/(kg}\cdot\text{K)}$** ($3{,}470\text{ J/(kg}\cdot\text{K)}$) **[measured]**.
- Blood volumetric heat capacity: **$1.163\text{ W}\cdot\text{h/(L}\cdot\text{K)}$** **[measured]**.
- Reference DuBois body surface area (80 kg, 1.78 m): **$A_d = 1.98\text{ m}^2$** **[estimated from DuBois & DuBois 1916]**.
- Passive core-to-skin tissue conductance: **$K_{\min} = 5.28\text{ W/(m}^2\cdot\text{K)}$** **[measured]**.
- Skin blood flow regulation:
  $$\text{SKBF} = \frac{6.3 + \text{CDIL}\cdot\Delta T_{cr,\text{warm}}}{1 + \text{CSTR}\cdot\Delta T_{sk,\text{cold}}}$$
  with basal **$\text{SKBF}_0 = 6.3\text{ L/(m}^2\cdot\text{h)}$**, **$\text{CSTR} = 0.5\text{ K}^{-1}$**, **$\text{CDIL} = 120\text{ L/(m}^2\cdot\text{h}\cdot\text{K)}$** (published 75–200 range across Gagge 1971 and ASHRAE Standard 55), and upper cap **$\text{SKBF}_{\max} = 90\text{ L/(m}^2\cdot\text{h)}$** **[measured / standard constants]**.
- Regulatory sweating:
  $$\text{REGSW} = \text{CSW}\cdot\Delta T_b\cdot\exp\!\left(\frac{T_{sk} - T_{sk,\text{set}}}{10.7}\right)$$
  with **$\text{CSW} = 380\text{ g/(m}^2\cdot\text{h}\cdot\text{K)}$** (Nadel et al. 1971 / Gagge 1986 exercise band ~350–600) **[measured band]**, capped at **$1.5\text{ L/h}$** sustained maximum (within the 0.5–2.0 L/h range in Baker 2017 / Sawka 2007) **[measured band]**.
- Latent heat of vaporization of sweat: **$2{,}426\text{ kJ/L}$**; ice sublimation heat **$2{,}834\text{ kJ/kg}$**; Lewis relation constant: **$16.5\text{ K/kPa}$**; clothing unit **$1\text{ clo} = 0.155\text{ m}^2\cdot\text{K/W}$** (Gagge 1941); clothing area factor $f_{cl} = 1 + 0.31\cdot\text{clo}$ (ISO 9920); saturated multi-layer garment water capacity **$1.8\text{ L}$** (Havenith et al. 1999 / ISO 9920) **[measured / standard constants]**.
- Gagge (1971) enthalpy-conserving dynamic two-node shell mass fraction: $\alpha = 0.0418 + 0.745 / (\text{SKBF} + 0.585)$ clamped to $[0.10,\,0.35]$ **[measured / standard Gagge equation]** — vasoconstriction expands the chilled peripheral shell up to 35% of body mass, conserving total tissue enthalpy across shifts in $\alpha$.
- Sleeping posture + light bedding adds **$+1.15\text{ clo}$** (~2.10 clo total, thermoneutral at 20 °C per Lin & Deng 2008, *Building and Environment*) **[measured band]**.
- **Giesbrecht GG et al. (1997). Inhibition of shivering increases core temperature afterdrop and attenuates rewarming in hypothermic humans. *Journal of Applied Physiology* 83(5):1630–1634. PMID: 9375331.** Spontaneous shivering core rewarming runs **1.2–1.9 °C/h** (attenuated by peripheral shell inertia and afterdrop) **[measured]**. Splitting shivering heat 65% core / 35% peripheral shell muscles **[design choice]** with Gagge's dynamic $\alpha$ keeps passive rewarming inside this published band.

### 2.2 Respiratory heat and water loss

**Fanger PO (1970). *Thermal Comfort*; Gagge et al. (1971).**
- Convective respiratory heat loss: $C_{\text{res}} = 0.0014 \cdot M \cdot (34 - T_a)$ **[measured]**.
- Latent respiratory heat loss: $E_{\text{res}} = 0.0173 \cdot M \cdot (5.87 - P_a)$ ($P_a$ in kPa) **[measured]**.
- Respiratory water loss equals $E_{\text{res}} \cdot \Delta t / 2{,}426{,}000\text{ L}$ **[estimated]**.

### 2.3 Shivering thermogenesis and hypothermia

**Gagge et al. (1971) / ASHRAE Standard 55:**
- Multiplicative shivering drive:
  $$M_{\text{shiv}} = A_d \cdot 19.4 \cdot \max(0,\, (T_{cr,\text{set}} - 0.55) - T_{cr}) \cdot \max(0,\, 34.1 - T_{sk})$$
  with **$19.4\text{ W/(m}^2\cdot\text{K}^2)$** **[standard model constant]**.

**Eyolfson DA, Tikuisis P, Xu X, Weseen G, Giesbrecht GG (2001). Measurement and prediction of peak shivering intensity in humans. *European Journal of Applied Physiology* 84:100–106.**
- Peak shivering reaches **$\sim 4.9 \pm 0.8 \times \text{RMR}$** ($\approx 430\text{ W}$ at 88 W RMR, ~42% $\text{VO}_2\text{max}$) near $T_{cr} \approx 35^\circ\text{C}$ and $T_{sk} \approx 22^\circ\text{C}$ **[measured]**.
- Shivering diminishes and ceases between **$32^\circ\text{C}$ and $30^\circ\text{C}$** core temperature due to CNS depression **[measured]**.
- Shivering muscle perfusion adds shell conductance ($0.032\text{ W/K}$ per W of shivering) reflecting Tikuisis/Wissler compartmental cold models where superficial limb/trunk muscles generate heat closer to the shell than motionless vasoconstricted deep organs **[design choice]**.

### 2.4 Clothing wind pumping, wetness, and hyperthermia performance

- **Havenith G, Holmér I, den Hartog EA, Parsons KC (1999). Clothing evaporative heat resistance — proposal for improved representation in standards and models; ISO 7933.**
  - Combined wind and walking movement ("bellows effect") degrades permeable clothing insulation by up to **50–60%** **[measured]**; the model computes relative air velocity $v_{\text{rel}} = v_{\text{wind}} + 0.75\,v_{\text{walk}}$ and cuts non-windproof clo up to **50%** **[estimated]**.
  - Water displacing trapped air in wet clothing degrades effective insulation sharply; the model cuts effective clo up to **65%** at full saturation **[design choice within measured range]**. Outer garment drying computes psychrometric wet-bulb-bounded ISO 7933 Lewis-relation evaporative flux across mid-garment plus boundary-air resistance divided by **1.8 L** garment water capacity (and $2{,}834\text{ kJ/kg}$ ice sublimation with 0.25× frozen-matrix diffusivity below 0 °C) **[estimated from ISO 7933]**.

**Nybo L, Rasmussen P, Sawka MN (2014). Performance in the heat — physiological factors of importance for hyperthermia-induced fatigue. *Comprehensive Physiology* 4(2):657–689.**
- Elevated core and skin temperatures compromise $\text{VO}_2\text{max}$ via cardiovascular competition between skin and working muscle and central motor-drive fatigue **[measured]**.
- Model thresholds: mild hypothermia **35.0 °C**, moderate **33.5 °C**, severe **32.0 °C**, heat strain start **38.2 °C**, heatstroke collapse **40.2 °C** **[measured clinical thresholds]**; aerobic performance slope above 38.2 °C ($-22\%/^\circ\text{C}$) and below 35.5 °C ($-20\%/^\circ\text{C}$) **[design choice]**.

---

## 3. Hydration and Sodium Balance

### 3.1 Total body water, sweat sodium, and fluid absorption

- **Sawka MN et al. (2005), PMID: 16028570; Sawka MN et al. (2007), ACSM Position Stand: Exercise and Fluid Replacement, *Med Sci Sports Exerc* 39(2):377–390:**
  - Baseline total body water for an 80 kg adult male: **~60% body mass = 48.0 L** **[measured]**.
  - Obligatory minimum urine flow: **~0.5 L/day** ($\approx 0.021\text{ L/h}$); euhydrated baseline ~1.3 L/day ($0.055\text{ L/h}$) **[measured]**.
  - Peak gastric emptying / intestinal water absorption: **0.8–1.2 L/h**; model uses **1.0 L/h** **[measured band]** with a **1.2 L** stomach fluid capacity refusal **[design choice]**.
  - Plain water without sodium lowers plasma osmolality and triggers diuresis; replacing sodium preserves extracellular volume **[measured]**.
- **Baker LB (2017). Sweating rate and sweat sodium concentration in athletes. *Sports Medicine* 47(Suppl 1):111–128.**
  - Sweat $[\text{Na}^+]$ spans **10–90 mmol/L** across individuals; model uses mid-band **40 mmol/L** **[measured band]**.
- **Edelman IS, Leibman J, O'Meara MP, Birkenfeld LW (1958). *J Clin Invest* 37(9):1236–1256. PMID: 13575523.**
  - Serum $[\text{Na}^+] \approx (\text{Na}_e + \text{K}_e) / \text{TBW}$ **[measured]**. Normal plasma $[\text{Na}^+] = 140\text{ mmol/L}$ ($6{,}720\text{ mmol}$ effective osmotic pool in 48.0 L) **[estimated]**. Hyponatremia begins below **135 mmol/L**, symptomatic below **132 mmol/L**, severe below **125 mmol/L**; hypernatremia begins above **148 mmol/L**, critical at **155 mmol/L**, severe/collapse at **162 mmol/L** **[measured clinical thresholds]**. Hypovolemic AVP overrides osmotic diuresis during dehydration (Hew-Butler et al. 2015, *Clin J Sport Med*) while aldosterone conserves urinary $[\text{Na}^+]$ down to **2 mmol/L** **[measured]**.

### 3.2 Dehydration performance and plasma volume

- **Cheuvront SN, Kenefick RW (2014). Dehydration: physiology, assessment, and performance effects. *Comprehensive Physiology* 4(1):257–285. PMID: 24692140.**
  - Endurance/aerobic performance declines consistently past **$\ge 2\%$ body mass loss** **[measured]**; model scales aerobic ceiling down by **$-4\%$ per % body mass lost** above 2% **[design choice]**.
- **Costill DL, Fink WJ (1974). Plasma volume changes following exercise and thermal dehydration. *Journal of Applied Physiology* 37(4):521–525.**
  - Thermal and exercise dehydration contracts intravascular plasma volume disproportionately relative to TBW loss; model scales plasma volume change at **$2.5\times$** fractional TBW loss **[estimated]**.
- **Figaro MK, Mack GW (1997). Regulation of fluid intake in dehydrated humans: role of oropharyngeal stimulation. *American Journal of Physiology* 272(6 Pt 2):R1740–R1746. PMID: 9176371.**
  - Drinking triggers rapid pre-absorptive suppression of thirst via oropharyngeal metering and gastric distension before systemic plasma osmolality normalizes **[measured]**; model tracks `ThirstReliefFrac` rising on `Drink` and decaying exponentially ($\tau = 1.25\text{ h}$) **[design choice]** so recent drinking eases thirst while fluid deficit continues to clear.

---

## 4. Heart Rate, Breathing Rate, and Tunnel Vision

### 4.1 Heart rate ceiling, thermal drift, and dehydration drift

- **Tanaka H, Monahan KD, Seals DR (2001). Age-predicted maximal heart rate revisited. *J Am Coll Cardiol* 37(1):153–156.** $\text{HR}_{\max} = 208 - 0.7 \times \text{age}$ **[measured]** $\rightarrow$ **190 bpm** for a ~26-year-old adult reference **[estimated]**. Awake resting HR **60 bpm** **[design choice]**, sleeping HR **52 bpm** (~8 bpm nocturnal vagal drop) **[measured band]**.
- **Karjalainen J, Viitasalo M (1986). Fever and cardiac rhythm. *Archives of Internal Medicine* 146(6):1169–1171. PMID: 2424378.** Core temperature elevation raises heart rate by an average of **$+8.5\text{ bpm}$ per $+1^\circ\text{C}$** **[measured]**.
- **Montain SJ, Coyle EF (1992). Influence of graded dehydration on hyperthermia and cardiovascular drift during exercise. *Journal of Applied Physiology* 73(4):1340–1350.** Graded dehydration elevates heart rate by roughly **$+7\text{ to }8\text{ bpm}$ per 1% body mass lost** alongside **$+0.3^\circ\text{C}$** core rise **[measured]**. In the model, hypovolemic drift contributes **$+5.5\text{ bpm}$ per % mass lost** **[estimated]**, which combines with the $+8.5\text{ bpm}/^\circ\text{C} \times 0.3^\circ\text{C} \approx +2.55\text{ bpm}$ thermal contribution for **~8.0 bpm/%** total drift.
- **Imai K et al. (1994), *J Am Coll Cardiol* 24(6):1529–1535 (PMID: 7930286); Cole CR et al. (1999), *N Engl J Med* 341:1351–1357; Pierpont GL & Voth EJ (2004), *J Appl Physiol* 97(1):31–38; Peçanha T et al. (2014), *Am J Physiol Heart Circ Physiol* 306(6):H855–H863 (PMID: 24494748).**
  - Post-exercise heart rate recovery is **bi-exponential** **[measured]**: a fast vagal reactivation drop over the first minute (~25–38 bpm passive HRR60 in a baseline healthy adult, modeled with **$\tau_{\text{rise}} = 30\text{ s}$**, **$\tau_{\text{fall}} = 85\text{ s}$**) **[measured band]** layered over a slow sympathetic withdrawal / circulating catecholamine / EPOC elevation coupled to both exertion and depleted $W'$ anaerobic debt (`SympatheticHrBpm`, up to **+52 bpm** above resting, building with **$\tau_{\text{on}} = 45\text{ s}$** and clearing with **$\tau_{\text{off}} = 420\text{ s}$**) **[measured mechanism, design time constants]**.

### 4.2 Breathing frequency and tunnel vision

- **Nicolò A, Massaroni C, Passfield L (2017/2020), *Frontiers in Physiology* / *Sports Medicine*; Short KR & Sedlock DA (1997), *J Appl Physiol* 82(4):1166–1171.**
  - Resting breathing frequency: **12–16 breaths/min** (model: **14/min** awake, **12/min** asleep) **[measured]**.
  - Respiratory frequency rises rapidly with workload (**$\tau_{\text{rise}} = 18\text{ s}$**), roughly linearly up to the ventilatory threshold (~**65% $\text{VO}_2\text{max}$**, **30 breaths/min**) and steeply above it toward **56 breaths/min** at $\text{VO}_2\text{max}$ **[measured shape, design endpoints]**. On stopping heavy exertion, post-exercise $\text{CO}_2$ buffering and PCr resynthesis (EPOC + $W'$ leg-tank debt) hold breathing elevated across the first several minutes (**$\tau_{\text{fall}} = 50\text{ s}$** onto a continuous EPOC + $W'$ recovery floor) rather than dropping immediately to resting **[measured mechanism, design constants]**.
- **Tunnel vision (`TunnelVisionFrac`, 0–1):** Composite intensity-ceiling and vital-strain narrowing near $>85\%$ aerobic intensity (amplified when the legs tank is low), core temp $>39^\circ\text{C}$, dehydration $>5\%$, or plasma $[\text{Na}^+] < 132$ or $> 150\text{ mmol/L}$ **[design choice]**.
