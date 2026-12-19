using System.Collections.Generic;

namespace MikeSurvival.Godot;

/// <summary>Title and plain-English explanation for one physiological or environmental stat.</summary>
public sealed record StatInfo(string Title, string Explanation);

/// <summary>Plain-English catalog of all live variables shown in the HUD and All-Stats Inspector.</summary>
public static class StatCatalog
{
    private static readonly Dictionary<string, StatInfo> Entries = new()
    {
        // --- Cardio & Vitals
        ["hr"] = new("Heart Rate (bpm)",
            "Beats per minute (60 resting awake, 52 asleep, 190 max). Rises over ~30 s of effort and recovers in two phases: a quick ~85 s drop followed by a 7-minute post-exercise oxygen-debt tail (+52 bpm cap) tied to anaerobic reserve debt. Climbs +4.7 bpm per °F of core heating, +5.5 bpm per % water deficit, +0.5 bpm per hour walked, and up to +15 bpm from cold skin (<86.9 °F), while slowing −5.6 bpm per °F below 94.1 °F core."),
        ["breath"] = new("Breathing Rate (breaths/min)",
            "Breaths per minute (14 at rest, 12 asleep, 56 max). Rises steadily to ~30/min around 65% of your aerobic power and climbs steeply toward 56/min near maximum effort. Boosted by thin high-altitude air above 4,920 ft (<84.5 kPa), overheating (>100.4 °F core), and cold-skin shock, and slowed in deep hypothermia (<92.3 °F core)."),
        ["tunnel"] = new("Tunnel Vision (%)",
            "Darkening around the edges of vision when the body approaches its limits: working above 88% of your aerobic ceiling once leg reserve drops below 35%, core temp above 102.2 °F, water deficit past 5%, or blood sodium outside 132–150 mmol/L."),
        ["vo2"] = new("Max Aerobic Power (W)",
            "Peak oxygen-powered output (baseline ~1,170 W for a 176 lb adult). Scales with lean body mass and drops when overheated (>100.8 °F), hypothermic (<95.9 °F), dehydrated (>2% body weight), low on blood sodium (<134 mmol/L), or in high-altitude low-oxygen air above 4,920 ft (1,500 m)."),
        ["plasma"] = new("Blood Volume (%)",
            "Circulating blood fluid relative to normal (100%). Shrinks about 2.5× faster than whole-body water loss while sweating, reducing heart output per beat and pushing heart rate higher at the same walking speed."),
        ["vital"] = new("Vital Status",
            "Overall danger level (Normal, Strained, Critical, Collapsed) checked against core temperature (<95.0 °F cold or >101.3 °F heat), water deficit (3% strained, 6% critical, 10% collapse), blood sodium (<134 / <128 / <122 or >148 / >155 mmol/L), and severe lean-mass starvation (<123 / <110 / <101 lb)."),

        // --- Thermoregulation & Environment
        ["core"] = new("Core Temperature (°F)",
            "Deep torso and organ temperature (normal 98.6 °F ± 0.5 °F daily rhythm). Below 95.0 °F is mild hypothermia, <92.3 °F moderate, <89.6 °F severe (shivering fails). Above 100.8 °F heat strain slows pace and cuts aerobic power; >104.4 °F is heatstroke."),
        ["skin"] = new("Skin Temperature (°F)",
            "Outer skin temperature (normal ~92.3 °F). Reacts quickly to cold air, wind, sun, and wet clothing. Cold skin narrows surface blood vessels first, triggers shivering below 83.8 °F awake, and below 75.2 °F stiffens hands and cuts carrying grip."),
        ["air"] = new("Air Temperature (°F)",
            "Outside air temperature driven by weather, elevation, time-of-day swing, and your [ / ] offset. Controls dry heat loss and cold-air breathing loss."),
        ["wind"] = new("Wind Speed (mph)",
            "Local wind speed, direction, and gustiness after ridge speedup, lee shelter, upslope/downslope mountain breezes, and tree cover. Combines with walking speed to strip warm air from your clothing."),
        ["rh"] = new("Relative Humidity (%)",
            "How saturated the air is with water vapor. High humidity limits how fast sweat can evaporate, making hot humid weather far more dangerous than dry heat."),
        ["solar"] = new("Sunlight (W/m²)",
            "Direct and diffuse solar energy warming your outer layer (peaks midday in clear sun, drops under overcast or at night)."),
        ["elev_asl"] = new("Elevation Above Sea Level (ft / m)",
            "Altitude in the Colorado Front Range. Higher altitude cools the air, deepens snowpack, and lowers available oxygen above 4,920 ft (1,500 m)."),
        ["pressure"] = new("Air Pressure (kPa / inHg)",
            "Local barometric pressure at your altitude (101.3 kPa at sea level; ~70 kPa at 9,840 ft), shifting with approaching weather fronts. Below 84.5 kPa (>4,920 ft) thinner air raises breathing rate."),
        ["qmet"] = new("Body Heat Produced (W)",
            "Internal heat produced by resting metabolism, walking and carrying, shivering, and digesting food, minus mechanical climb work on uphill grades."),
        ["qdry"] = new("Dry Heat Loss (W)",
            "Heat flowing from your skin through clothing into the air by wind and radiation. Negative values in hot sun mean the environment is warming you instead of cooling you."),
        ["qevap"] = new("Sweat & Skin Cooling (W)",
            "Heat carried away by steady skin moisture loss and evaporating sweat. Limited by humidity, wind, and how breathable your gear is; sweat that drips off cools nothing."),
        ["qresp"] = new("Breathing Heat Loss (W)",
            "Heat spent warming and humidifying every breath. Grows with breathing rate and cold, dry air, and also steadily drains body water."),
        ["shiver"] = new("Shivering Heat (W)",
            "Involuntary muscle heat triggered when cold skin drops below 83.8 °F awake (82.0 °F asleep) with a cooling core, plus deep core-skin cold drive below setpoint − 1.0 °F. Peaks at 430 W, burns muscle glycogen, drops to 55% when out of fuel, is suppressed by hard exercise (>220 W), wakes you from sleep above 80 W, and fails as core falls from 90.5 °F to 86.9 °F."),
        ["sweat"] = new("Sweat Rate (fl oz/h)",
            "Cooling sweat output driven by rising core and skin temperature (up to 51 fl oz/h). Loses both water and salt (~40 mmol/L sodium) and tapers off past 3% water deficit."),

        // --- Clothing & Gear
        ["clo_dry"] = new("Dry Gear Warmth (clo)",
            "Dry insulation rating of your outfit (0.55 = light summer clothes, 0.95 = trail kit, 2.2 = winter shell, 3.4 = heavy parka). Press G to cycle."),
        ["clo_eff"] = new("Effective Warmth (clo)",
            "Actual insulation working right now after wind penetration, walking air pumping (up to −50% on permeable fabrics), and moisture soak (up to −65% when drenched)."),
        ["wetness"] = new("Clothing Wetness (%)",
            "Water soaked into your gear from rain, wet snow, or trapped sweat. Wet gear loses up to 65% of its warmth and dries slowly in dry air and wind."),
        ["windproof"] = new("Wind Blocking (%)",
            "How well your outer shell blocks wind and walking bellows heat loss."),
        ["waterproof"] = new("Rain Blocking (%)",
            "How well your outer layer sheds rain and wet snow. Higher waterproofing keeps rain out but traps more sweat vapor on hard climbs."),

        // --- Hydration & Sodium
        ["tbw"] = new("Total Body Water (qt)",
            "Total water in the body (50.7 qt normal = 60% of a 176 lb adult). Lost through sweat, breathing, skin evaporation, and urine; replaced by drinking (up to 33.8 fl oz/h absorbed) and food."),
        ["dehy"] = new("Water Deficit (% Body Weight)",
            "Body water lost below normal as a percent of body weight. Above 1.5% brings thirst; 2%+ trims aerobic power; 3%+ cuts sweat cooling; 6% is critical; 10% deficit causes collapse."),
        ["sodium"] = new("Blood Sodium (mmol/L)",
            "Salt balance in the bloodstream (normal 140 mmol/L). Rises (>144) when sweating without drinking. Drops (<134, low blood sodium) when replacing heavy salty sweat with plain water alone — press Shift+Q for salted water."),
        ["gut_water"] = new("Stomach Water (fl oz)",
            "Fluid waiting in your stomach to absorb into the bloodstream (absorbs up to 33.8 fl oz/h; drinking stops if your stomach would exceed 40.6 fl oz)."),

        // --- Nutrition & Body Mass
        ["mass"] = new("Body Weight (lb)",
            "Live total weight (starts 176.4 lb): body fat, lean tissue, water balance, stored glycogen and bound water, plus stomach food and water. Heavier weight raises walking effort."),
        ["fat"] = new("Body Fat (lb)",
            "Stored fat energy (starts 26.5 lb = 15% of body weight; essential floor 7.1 lb). Supplies most fuel at easy-to-moderate walking paces."),
        ["lean"] = new("Lean Mass (lb)",
            "Muscle, organs, bone, and baseline structural water (starts 149.9 lb). Prolonged starvation burns an increasing share of lean tissue as fat runs low; severe loss causes collapse."),
        ["glycogen"] = new("Muscle Glycogen (%)",
            "Ready carbohydrate fuel stored in working muscles (800 kcal full). Burns faster at hard effort. Below 35% pace tapers; at 20% you run out of fuel and pace drops sharply. Refills only at rest or sleep when food is on board."),
        ["ceiling"] = new("Legs Reserve Cap (%)",
            "Highest percent your leg short-term reserve can refill to right now. Drops with low muscle glycogen and downhill muscle damage."),
        ["liver"] = new("Liver Glycogen (%)",
            "Glucose stored in the liver (400 kcal full) keeping blood sugar and the brain fed. Empties over ~24 hours of fasting and triggers hunger before muscles run empty."),
        ["stomach"] = new("Stomach Food (kcal)",
            "Eaten calories waiting to digest (carbs / fat / protein). Carbs clear fastest (~240 kcal/h), protein medium (~180), fat slowest (~135), slowed up to 40% during hard effort. Eating stops past 2,500 kcal."),
        ["kcal_bal"] = new("Food Absorbed / Energy Burned (kcal)",
            "Total digested food energy compared with total energy burned (resting, walking, shivering, and digestion heat) since the start of the walk."),

        // --- Musculature & Strain
        ["legs"] = new("Legs Reserve, Strength & Effort",
            "Legs take 85% of walking effort against a ~696 W fresh sustainable limit. Pushing above that limit drains the 44.2 kJ short-term anaerobic reserve; hitting 2% forces pace down until it recovers. Leg strength fades over long hours, heavy packs, and steep climbs."),
        ["arms"] = new("Arms Reserve, Strength & Effort",
            "Arms take 20% of effort during one-hand carries against a 130 W fresh limit (20 kJ short-term reserve). Fatigue lowers your maximum one-hand carry weight."),
        ["back"] = new("Back Reserve, Strength & Effort",
            "Back stabilizers take 10% of walking effort (25% in hand carries) against a 160 W fresh limit (8 kJ short-term reserve) and fatigue steadily under packs 22 lb or heavier."),
        ["eimd"] = new("Downhill Muscle Damage (%)",
            "Microscopic muscle soreness from downhill braking (grows with downhill speed, steepness, and pack load; heals slowly over ~32 hours). Lowers your leg reserve cap, sustainable power, and walking efficiency."),
        ["carry_max"] = new("Max One-Hand Carry (lb)",
            "Heaviest weight you can carry in one hand while walking (57 lb fresh). Drops with arm fatigue and cold-stiffened hands (<75.2 °F skin or <95.0 °F core)."),
        ["walked_h"] = new("Hours Walked Since Sleep (h)",
            "Moving hours accumulated since your last sleep. Builds end-of-day leg weariness and clears at 2 walked hours per hour of sleep."),
        ["load"] = new("Carried Load (Pack & Water Can)",
            "Backpack weight (0 / 11 / 35 / 55 lb via P; packs 22+ lb drain back strength) and 44 lb one-hand water can (via C). Added weight raises walking energy cost."),
    };

    public static StatInfo Get(string key) =>
        Entries.TryGetValue(key, out StatInfo? info)
            ? info
            : new StatInfo(key, "Modeled physiological variable.");
}
