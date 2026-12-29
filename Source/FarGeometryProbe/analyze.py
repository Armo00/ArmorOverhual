"""Summarize AO FarGeometryProbe captures. No third-party dependencies."""
import argparse
import csv
from math import dist, isfinite, prod
from pathlib import Path


def read_table(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE))


def vector(row, field):
    values = tuple(map(float, row[field].split(",")))
    if len(values) != 3 or not all(map(isfinite, values)):
        raise ValueError(f"Invalid {field} for {row['id']} {row['part']}")
    return values


def size_of_union(rows, center="center", size="size"):
    lo = [float("inf")] * 3
    hi = [-float("inf")] * 3
    for r in rows:
        c, s = vector(r, center), vector(r, size)
        for axis in range(3):
            lo[axis] = min(lo[axis], c[axis] - s[axis] / 2)
            hi[axis] = max(hi[axis], c[axis] + s[axis] / 2)
    return tuple(max(0.0, b - a) for a, b in zip(lo, hi))


def cell_area(size, count):
    return (prod(size) / count) ** (2 / 3)


def fmt(size):
    return " x ".join(f"{x:.3f}" for x in size)


def summarize(path, count, top, exclude_subtree=None):
    parts = read_table(path)
    meshes = read_table(path.with_name(path.name.replace("-parts.", "-meshes.")))
    valid = [r for r in parts if r["valid"] == r["ready"] == "True"]
    lookup = {r["id"]: r for r in valid}
    meshes = [r for r in meshes if r["valid"] == "True" and r["id"] in lookup]
    if not meshes:
        raise ValueError(f"No completed FAR mesh data in {path}")
    size = size_of_union(valid)
    print(f"\n{path.name} UT {parts[0]['ut']} | {len(valid)}/{len(parts)} ready and valid, "
          f"{len(meshes)} meshes, {sum(r['shielded']=='True' for r in parts)} shielded")
    print(f"FAR bounds (m) {fmt(size)} | calculated cell area {cell_area(size, count):.6f} m^2")
    for prefix in ("vert", "live"):
        print(f"{prefix} union (m) {fmt(size_of_union(meshes, prefix+'Center', prefix+'Size'))}")

    if exclude_subtree:
        uid, root = exclude_subtree
        kept = [m for m in meshes if not (m["id"] == uid and
                (m["path"] == root or m["path"].startswith(root + "/")))]
        if not kept or len(kept) == len(meshes):
            raise ValueError("The specified subtree matched all meshes or none of them")
        remaining = size_of_union(kept)
        print(f"Offline exclusion #{uid} {root} removed {len(meshes)-len(kept)} meshes, "
              f"leaving {sum(m['id'] == uid for m in kept)} on this part")
        print(f"Remaining bounds (m) {fmt(remaining)} | cell area {cell_area(remaining, count):.6f} m^2")

    def distance(m, key):
        return dist(vector(m, key), vector(lookup[m["id"]], "pos"))

    def reach(m):
        return distance(m, "center") + max(vector(m, "size")) / 2

    print("Largest meshes by offset plus half span (m), with counterfactual cell area")
    for m in sorted(meshes, key=reach, reverse=True)[:top]:
        remaining = size_of_union(r for r in meshes if r is not m)
        print(f"  {m['part']} #{m['id']} {m['path']}\n"
              f"    offset {distance(m,'center'):.3f}, live offset {distance(m,'liveCenter'):.3f}, "
              f"span {max(vector(m,'size')):.3f}, without mesh {cell_area(remaining,count):.6f} m^2")

    print("Smallest remaining cell area after excluding one part's bounds (m^2)")
    candidates = ((cell_area(size_of_union(r for r in valid if r is not p), count),
                   p["part"], p["id"]) for p in valid)
    for area, name, uid in sorted(candidates)[:top]:
        print(f"  {name} #{uid} -> {area:.6f}")

    print("Unshielded parts by FAR projection, areas in m^2, net radiation in kW")
    exposed = (p for p in parts if p["shielded"] == "False")
    for p in sorted(exposed, key=lambda x: float(x["projected"]), reverse=True)[:top]:
        print(f"  {p['part']} #{p['id']} " + " ".join(
            f"{k}={float(p[k]):.3f}" for k in
            ("projected", "radiative", "sunArea", "bodyArea", "radKW", "coreK", "skinK")))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path, help="Capture folder or one *-parts.tsv")
    parser.add_argument("--count", type=int, required=True, help="FAR voxel count for this vessel")
    parser.add_argument("--top", type=int, default=4)
    parser.add_argument("--exclude-subtree", nargs=2, metavar=("FLIGHT_ID", "PATH"),
                        help="Recalculate bounds without this exact transform and its descendants")
    args = parser.parse_args()
    if args.count <= 0 or args.top <= 0:
        parser.error("--count and --top must be positive")
    paths = sorted(args.capture.glob("*-parts.tsv")) if args.capture.is_dir() else [args.capture]
    if not paths:
        parser.error("No capture found")
    for name in paths:
        summarize(name, args.count, args.top, args.exclude_subtree)
