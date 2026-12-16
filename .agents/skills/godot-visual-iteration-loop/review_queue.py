"""Private queue for independent reviews of original Godot JPEGs."""
import argparse
import hashlib
import json
import sqlite3
import tempfile
from contextlib import closing
from pathlib import Path


def read_image(path, expected=None):
    data = path.read_bytes()
    if not data.startswith(b"\xff\xd8") or not data.endswith(b"\xff\xd9"):
        raise ValueError(f"Expected a complete JPEG at {path}")
    digest = hashlib.sha256(data).hexdigest()
    if expected is not None and digest != expected:
        raise ValueError(f"SHA-256 mismatch for {path}")
    return data, digest


def originals(args):
    if args.images:
        for path in args.images:
            yield path.resolve(), None
        return
    root = args.result.resolve().parent
    result = json.loads(args.result.read_text(encoding="utf-8-sig"))
    if result["schema"] != 1 or not result["captures"]:
        raise ValueError("Expected a completed schema 1 replay batch")
    for shot in result["captures"]:
        name = Path(shot["path"])
        path = (root / name).resolve()
        if name.anchor or root not in path.parents or not shot["sha256"]:
            raise ValueError(f"Invalid capture entry for {name}")
        yield path, shot["sha256"]


def dispatch(db, limit):
    if limit < 1:
        raise ValueError("Limit must be positive")
    rows = db.execute("SELECT hash, source FROM images WHERE neutral IS NULL ORDER BY rowid LIMIT ?",
                      (limit,)).fetchall()
    paths = []
    for digest, source in rows:
        data, _ = read_image(Path(source), digest)
        # A sibling file or a meaningful directory name could reveal the experiment.
        photo = Path(tempfile.mkdtemp(prefix="")) / "image.jpg"
        photo.write_bytes(data)
        read_image(photo, digest)
        db.execute("UPDATE images SET neutral=? WHERE hash=?", (str(photo), digest))
        paths.append(str(photo))
    return paths


def index(db, root):
    lines = ["# Private image reviews", ""]
    for digest, source, neutral, reviewer, reply in db.execute("SELECT * FROM images ORDER BY rowid"):
        lines.append(f"## [{Path(source).name}]({Path(source).as_uri()})")
        lines.append(f"\n`{digest}`\n")
        if neutral:
            lines.append(f"[Copy]({Path(neutral).as_uri()}) · " + (reviewer or "Dispatched"))
        else:
            lines.append("Queued")
        if reply:
            lines.append("")
            lines.extend("    " + s for s in reply.splitlines())
        lines.append("")
    (root / "index.md").write_text("\n".join(lines), encoding="utf-8")


def run(args, db):
    db.execute("BEGIN IMMEDIATE")
    db.execute("""CREATE TABLE IF NOT EXISTS images(
        hash TEXT PRIMARY KEY, source TEXT NOT NULL, neutral TEXT UNIQUE,
        reviewer TEXT UNIQUE, reply TEXT)""")
    if args.action == "add":
        for source, expected in originals(args):
            _, digest = read_image(source, expected)
            db.execute("INSERT OR IGNORE INTO images(hash,source) VALUES (?,?)", (digest, str(source)))
    elif args.action == "next":
        return dispatch(db, args.limit)
    elif args.action in ("record", "retry"):
        photo = args.image.resolve()
        row = db.execute("SELECT hash FROM images WHERE neutral=? AND reviewer IS NULL",
                         (str(photo),)).fetchone()
        if not row:
            raise ValueError("Expected a dispatched, unreviewed copy")
        if args.action == "retry":
            db.execute("UPDATE images SET neutral=NULL WHERE hash=?", row)
        else:
            read_image(photo, row[0])
            reply = args.response_file.read_bytes().decode("utf-8-sig") if args.response_file else args.response
            if not args.reviewer.strip() or not reply.strip():
                raise ValueError("Provide a fresh reviewer ID and the full response")
            db.execute("UPDATE images SET reviewer=?,reply=? WHERE hash=?", (args.reviewer, reply, row[0]))
    return [str(args.queue / "index.md")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--queue", required=True, type=Path, help="Private task directory outside the checkout")
    add = commands.add_parser("add", parents=[common]).add_mutually_exclusive_group(required=True)
    add.add_argument("--images", nargs="+", type=Path)
    add.add_argument("--result", type=Path)
    commands.add_parser("next", parents=[common]).add_argument("--limit", type=int, default=1)
    for name in ("retry", "record"):
        command = commands.add_parser(name, parents=[common])
        command.add_argument("--image", required=True, type=Path, help="Dispatched neutral path")
    command.add_argument("--reviewer", required=True, help="Unique reviewer ID")
    reply = command.add_mutually_exclusive_group(required=True)
    reply.add_argument("--response-file", type=Path, help="Verbatim UTF-8 reviewer response")
    reply.add_argument("--response")
    commands.add_parser("index", parents=[common])
    args = parser.parse_args()
    try:
        args.queue = args.queue.resolve()
        if args.action == "add":
            args.queue.mkdir(parents=True, exist_ok=True)
        elif not (args.queue / "reviews.sqlite").is_file():
            raise ValueError("No existing queue at this path")
        with closing(sqlite3.connect(args.queue / "reviews.sqlite")) as db, db:
            output = run(args, db)
            index(db, args.queue)
    except (OSError, ValueError, KeyError, TypeError, sqlite3.Error) as error:
        parser.error(str(error))
    for line in output:
        print(line)


if __name__ == "__main__":
    main()
