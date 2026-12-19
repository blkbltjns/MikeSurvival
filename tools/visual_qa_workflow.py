"""
Automated Colorado wilderness visual QA workflow for MikeSurvival.

Executes inside Antigravity's `run_workflow` host (which supplies `WORKSPACES`,
`args`, `log`, `phase`, `agent`, `parallel`, and supports top-level `await`).

Captures a fixed 6-biome set of live Godot Forward+ screenshots into a temporary
directory with isolated per-shot cache directories, fans out 6 parallel `flash`
visual-judge agents that compare each render side-by-side against the real
Colorado reference photographs under `references/colorado/` and the written
calibration sheets (`analysis_*.md`), aggregates prioritized discrepancies, and
removes all temporary screenshots.
"""

import concurrent.futures
import glob
import os
import shutil
import subprocess
import tempfile

DEFAULT_GODOT_EXE = r"E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
WORKFLOW_ARGS = args if isinstance(args, dict) else {}
REPO_ROOT = WORKSPACES[0] if WORKSPACES else os.getcwd()
GODOT_EXE = WORKFLOW_ARGS.get("godot_exe") or os.environ.get("MIKESURVIVAL_GODOT_EXE") or shutil.which("godot") or DEFAULT_GODOT_EXE
GODOT_PROJ = os.path.join(REPO_ROOT, "godot")
REF_ROOT = os.path.join(REPO_ROOT, "references", "colorado")

SHOTS = [
    {
        "id": "01_alpine_peaks_scree",
        "title": "Alpine Peaks, Far Impostors & Scree Ridge",
        "cli": ["--start-x", "800", "--start-z", "-375", "--yaw", "-75", "--hour", "15"],
        "ref_dirs": ["01_alpine_peaks_scree", "02_granite_outcrops_lichen"],
        "analysis_files": ["analysis_01_geology.md"],
        "focus": (
            "Compare distant mountain peaks (steep diagonal/vertical granite fractures & couloir snow vs horizontal stripes), "
            "far tree impostors (grounded flush vs floating, natural forest breakup vs circular wall), "
            "and foreground granite rock + scree color unity and crustose lichen."
        ),
    },
    {
        "id": "02_rock_gravel_outcrops",
        "title": "Rock/Gravel Border, Granite Outcrops & Spall",
        "cli": ["--start-x", "7.2", "--start-z", "0.7", "--yaw", "-110", "--hour", "8"],
        "ref_dirs": ["02_granite_outcrops_lichen", "01_alpine_peaks_scree"],
        "analysis_files": ["analysis_01_geology.md"],
        "focus": (
            "Compare rock-to-gravel-to-dirt transitions (stepped jagged granite shelf + spilled talus apron vs flat paint seam), "
            "rock vs gravel color/value matching (unified weathered granite family vs black rocks on pale gravel), "
            "angular outcrop fractures + broken spall rubble, and crustose lichen."
        ),
    },
    {
        "id": "03_conifer_interior_roots",
        "title": "Conifer Forest Interior, Bark, Snags & Exposed Roots",
        "cli": ["--start-x", "-246", "--start-z", "722", "--yaw", "35", "--hour", "15"],
        "ref_dirs": ["04_conifer_forest_floor_roots", "07_forest_interiors"],
        "analysis_files": ["analysis_02_forests.md"],
        "focus": (
            "Compare standing inside a Colorado conifer forest: trunk straightness, furrowed pine/fir bark (zero smooth bamboo poles), "
            "lower branches/dead stubs, weathered broken-limb snags, exposed roots (trunk-matched bark, micro-relief, upward-facing moss, zero floating), "
            "and bumpy non-repetitive pine-needle duff floor (zero chunk seams or mowed-grass look)."
        ),
    },
    {
        "id": "04_aspen_grove_meadow",
        "title": "Colorado Aspen Grove & Grassy Meadow Floor",
        "cli": ["--start-x", "870.0", "--start-z", "-158.0", "--yaw", "-165", "--hour", "10"],
        "ref_dirs": ["03_aspen_groves", "07_forest_interiors"],
        "analysis_files": ["analysis_02_forests.md"],
        "focus": (
            "Compare aspen trunk slenderness, straightness, chalk-white bark with dark basal bark & horizontal eye scars, "
            "tight colonnade grove packing, airy crown leaves, and dense lush green grass growing right between the aspen trunks "
            "(zero arid sand or chunk-border seams)."
        ),
    },
    {
        "id": "05_understory_deadwood",
        "title": "Close-Up Mountain Understory, Trail & Weathered Deadwood",
        "cli": ["--start-x", "256", "--start-z", "992", "--yaw", "-15", "--hour", "10"],
        "ref_dirs": ["05_understory_plants_deadwood", "07_forest_interiors"],
        "analysis_files": ["analysis_03_plants_water.md"],
        "focus": (
            "Compare close-up understory plants (clean crisp alpha, natural low mountain shrubs/sorrel/grass, zero Voronoi striped cards or oversized weeds), "
            "weathered silver-gray mossy fallen branches settled into duff, groundcover scale in context with trunks/trails, and non-repeating ground textures."
        ),
    },
    {
        "id": "06_water_seep_valley",
        "title": "Mountain Water Seep, Wet Rim & Valley Floor",
        "cli": ["--start-x", "-302.2", "--start-z", "-180.6", "--yaw", "-120", "--hour", "8"],
        "ref_dirs": ["06_water_seeps_creeks_mud", "03_aspen_groves"],
        "analysis_files": ["analysis_03_plants_water.md"],
        "focus": (
            "Compare valley floor realism (lush grassy valley meadow vs barren desert sand, non-repeating ground textures, zero fake circular impostor wall in distance), "
            "and any visible water seep/pool (recessed inside a natural bowl, clear-to-olive/amber reflective water, darkened wet mud rim, shoreline stones/sedge, never elevated blue plastic)."
        ),
    },
]

JUDGE_SCHEMA = {
    "type": "object",
    "properties": {
        "shot_id": {"type": "string"},
        "realism_score_1_to_10": {"type": "integer"},
        "passed_checks": {"type": "array", "items": {"type": "string"}},
        "discrepancies": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {
                    "severity": {"type": "string", "enum": ["high", "medium", "low"]},
                    "feature": {"type": "string"},
                    "observed_in_render": {"type": "string"},
                    "expected_from_refs": {"type": "string"},
                    "likely_cause": {"type": "string"},
                },
                "required": ["severity", "feature", "observed_in_render", "expected_from_refs", "likely_cause"],
            },
        },
    },
    "required": ["shot_id", "realism_score_1_to_10", "passed_checks", "discrepancies"],
}


def pick_ref_images(ref_dirs, max_total=6):
    buckets = []
    for d in ref_dirs:
        full_dir = os.path.join(REF_ROOT, d)
        if os.path.isdir(full_dir):
            imgs = sorted(glob.glob(os.path.join(full_dir, "*.jpg")))
            if imgs:
                buckets.append(imgs)
    picked = []
    idx = 0
    while len(picked) < max_total:
        added = False
        for b in buckets:
            if idx < len(b) and len(picked) < max_total:
                picked.append(b[idx])
                added = True
        if not added:
            break
        idx += 1
    return picked


def capture_one(shot, out_dir, shot_frames, shot_timeout_s):
    jpg = os.path.join(out_dir, shot["id"] + ".jpg")
    if os.path.exists(jpg):
        os.remove(jpg)
    # Isolate watershed and startup caches per worker so concurrent renders do not race on disk.
    cache_dir = os.path.join(out_dir, f"cache_{shot['id']}")
    os.makedirs(cache_dir, exist_ok=True)
    cmd = [
        GODOT_EXE, "--path", GODOT_PROJ, "--resolution", "1280x720", "--",
        "--profile-cache-dir", cache_dir, "--shot", jpg, "--shot-frames", str(shot_frames),
    ] + shot["cli"]
    res = subprocess.run(cmd, capture_output=True, text=True, check=False, timeout=shot_timeout_s)
    if res.returncode != 0 or not os.path.exists(jpg) or os.path.getsize(jpg) == 0:
        detail = res.stderr.strip() or res.stdout.strip()
        raise RuntimeError(
            f"Capture failed for {shot['id']} (exit {res.returncode}, "
            f"exists={os.path.exists(jpg)}, size={os.path.getsize(jpg) if os.path.exists(jpg) else 0}): {detail}"
        )
    return shot["id"], res.returncode


def capture_shots(out_dir, shot_frames, max_workers=3, shot_timeout_s=300):
    with concurrent.futures.ThreadPoolExecutor(max_workers=max_workers) as pool:
        futs = [pool.submit(capture_one, s, out_dir, shot_frames, shot_timeout_s) for s in SHOTS]
        for fut in concurrent.futures.as_completed(futs):
            shot_id, rc = fut.result()
            log(f"CAPTURED {shot_id} exit={rc}")


shot_frames = int(WORKFLOW_ARGS.get("shot_frames", 80))
capture_workers = int(WORKFLOW_ARGS.get("capture_workers", 3))
shot_timeout_s = int(WORKFLOW_ARGS.get("shot_timeout_s", 300))
tmp_dir = tempfile.mkdtemp(prefix="mikesurvival_vqa_")

try:
    phase("Capture 6 Colorado Biome Renders")
    log(
        f"Capturing {len(SHOTS)} Forward+ renders ({shot_frames} frames, "
        f"{capture_workers} concurrent, timeout={shot_timeout_s}s) into {tmp_dir}"
    )
    capture_shots(tmp_dir, shot_frames, max_workers=capture_workers, shot_timeout_s=shot_timeout_s)

    phase("Parallel Flash Photo-vs-Render Visual QA")

    def build_judge(shot):
        render_jpg = os.path.join(tmp_dir, shot["id"] + ".jpg")
        ref_imgs = pick_ref_images(shot["ref_dirs"], max_total=6)
        analysis_paths = [
            os.path.join(REF_ROOT, af)
            for af in shot["analysis_files"]
            if os.path.isfile(os.path.join(REF_ROOT, af))
        ]
        ref_list = "\n".join(f"- `{p}`" for p in ref_imgs)
        analysis_list = "\n".join(f"- `{p}`" for p in analysis_paths)
        prompt = f"""You are a ruthless Visual QA Judge for MikeSurvival (Colorado Rocky Mountain 3D survival simulator).
Do NOT edit any files. Inspect the rendered game screenshot side-by-side against the real Colorado reference photos and written calibration sheet, then report ONLY concrete, directly visible visual discrepancies and verified checks.

1. Read the rendered game screenshot:
- `{render_jpg}`

2. Read the real Colorado reference photographs (in parallel):
{ref_list}

3. Read the written calibration target sheet(s):
{analysis_list}

4. Specific evaluation focus for `{shot["id"]}` ({shot["title"]}):
{shot["focus"]}

Rules:
- Be brutally honest and concrete. Do NOT flatter or hedge.
- For every discrepancy, cite exact visible evidence in the render (location in frame, color/value mismatch, floating geometry, seam, silhouette, texture tiling, alpha artifacts) and contrast it directly against the reference photos / calibration text.
- Severity: `high` = immediately breaks realism or obvious glitch; `medium` = noticeable unnatural color/shape/density mismatch; `low` = subtle polish item.
- Return your result via the `finish` tool matching the required JSON schema."""
        return agent(
            prompt=prompt,
            schema=JUDGE_SCHEMA,
            role=f"Visual QA: {shot['id']}",
            type_name="self",
            model="flash",
        )

    results = await parallel(SHOTS, build_judge)

    phase("Aggregate Discrepancies")
    all_issues = []
    for r in results:
        sid = r["shot_id"]
        score = r["realism_score_1_to_10"]
        log(f"[{sid}] score={score}/10 | passed={len(r['passed_checks'])} | discrepancies={len(r['discrepancies'])}")
        for d in r["discrepancies"]:
            all_issues.append((d["severity"], sid, d))

    sev_rank = {"high": 0, "medium": 1, "low": 2}
    all_issues.sort(key=lambda x: (sev_rank.get(x[0], 3), x[1]))

    print("\n=== VISUAL QA SUMMARY ===")
    for r in results:
        print(f"- {r['shot_id']}: {r['realism_score_1_to_10']}/10 ({len(r['discrepancies'])} discrepancies)")
    print("\n=== DISCREPANCIES (SORTED BY SEVERITY) ===")
    for sev, sid, d in all_issues:
        print(f"[{sev.upper()}] ({sid}) {d['feature']}")
        print(f"  Render:   {d['observed_in_render']}")
        print(f"  Expected: {d['expected_from_refs']}")
        print(f"  Cause:    {d['likely_cause']}")
finally:
    shutil.rmtree(tmp_dir, ignore_errors=True)
    log("Cleaned up temporary QA renders.")
