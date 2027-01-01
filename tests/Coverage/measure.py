"""Keep denominators by language and target. Missing source files never count as covered."""

import csv
import json
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

from coverage import Coverage

root = Path(__file__).resolve().parents[2]
work, out = map(Path, sys.argv[1:3])
out.mkdir(parents=True, exist_ok=True)
inventory = set()
nonproduct = []
types = {
    ".py",
    ".js",
    ".cs",
    ".go",
    ".c",
    ".cpp",
    ".h",
    ".inc",
    ".ps1",
    ".sh",
    ".cmd",
    ".patch",
    ".hlsl",
    ".java",
    ".csproj",
    ".props",
    ".yml",
    ".html",
    ".css",
    ".cjs",
}
for path in sorted(root.rglob("*")):
    relative = path.relative_to(root)
    parts = relative.parts
    if not path.is_file() or set(parts) & {
        "obj",
        "bin",
        "dist",
        ".git",
        "__pycache__",
        "reports",
        ".venv",
        "node_modules",
    }:
        continue
    name = relative.as_posix()
    if not (
        path.suffix in types
        or name in ("src/LinuxDesktop/FullDesktop", "src/LinuxDesktop/MultiTunnelDL")
    ):
        continue
    if (
        parts[0] == "tests"
        or path.name.startswith(("test_", "Test-"))
        or name
        in {
            "tools/gpu-tests/Program.cs",
            "tools/gpu-tests/GpuTests.csproj",
            "tools/WindowsUpdate/Check.cs",
            "tools/control_smoke.py",
            "tools/linux_desktop_smoke.py",
            "tools/desktop_transfer_smoke.py",
        }
    ):
        nonproduct.append(name)
    else:
        inventory.add(name)

(out / "test-sources.txt").write_text("\n".join(nonproduct) + "\n")
(out / "product-sources.txt").write_text("\n".join(sorted(inventory)) + "\n")
measured: set[str] = set()
stats: dict[str, list[int]] = defaultdict(lambda: [0, 0, 0, 0, 0])
fields = ["target", "file", "hit", "total", "branch_hit", "branch_total", "reason"]
with (out / "modules.tsv").open("w") as table, (out / "missing.tsv").open("w") as gaps:
    tab = csv.writer(table, delimiter="\t")
    tab.writerow(fields)
    gaps.write("target\tfile\tkind\tpoints\n")

    def emit(key, name, values, reason):
        stat = stats[key]
        tab.writerow([key, name, *values, reason])
        for i, n in enumerate([1, *values]):
            stat[i] += n
        if not key.startswith(("before", "compiler", "unmeasured")):
            measured.add(name)

    def missing(key, name, kind, points):
        if points and not key.startswith("before"):
            gaps.write(f"{key}\t{name}\t{kind}\t" + ",".join(points) + "\n")

    def net(report_path, label):
        data = json.loads(report_path.read_bytes())
        for module, docs in data.items():
            for filename, classes in docs.items():
                name = (
                    Path(filename).relative_to(root).as_posix()
                    if Path(filename).is_relative_to(root)
                    else "external/" + Path(filename).name
                )
                key = label + "/" + module
                if "/obj/" in name or name.startswith("external/"):
                    key = "compiler/" + key
                lines = []
                branches = []
                missed = []
                edges = []
                for index, method in enumerate(
                    v for c in classes.values() for v in c.values()
                ):
                    for line, hits in method["Lines"].items():
                        lines.append(hits > 0)
                        if not hits:
                            missed.append(f"{line}@{index}")
                    for b in method["Branches"]:
                        branches.append(b["Hits"] > 0)
                        if not b["Hits"]:
                            edges.append(
                                f"{b['Line']}@{index}:{b['Offset']}>{b['EndOffset']}/{b['Path']}#{b['Ordinal']}"
                            )
                if not label.startswith("before"):
                    missing(key, name, "line@method", missed)
                    missing(key, name, "edge", edges)
                emit(
                    key,
                    name,
                    [sum(lines), len(lines), sum(branches), len(branches)],
                    "winforms"
                    if module == "MultiTunnelDL.dll"
                    else "windows-ai"
                    if "VideoScale" in module
                    else "managed",
                )

    if len(sys.argv) > 3:
        net(Path(sys.argv[3]) / "before.json", "before")
    net(work / "dotnet.json", "managed")
    net(work / "windows.json", "wine")
    net(work / "native.json", "gtk")

    def python_totals(label, data_path, gtk=False):
        cov = Coverage(data_file=str(data_path), branch=True, config_file=False)
        cov.load()
        for name in sorted(inventory):
            if (
                not name.endswith(".py")
                or (name == "src/LinuxDesktop/desktop.py") != gtk
            ):
                continue
            path = root / name
            if gtk:
                path = work / "gtk/desktop.py"
                assert path.read_bytes() == (root / name).read_bytes()
            result = cov._analyze(str(path))
            n = result.numbers
            assert n.n_excluded == 0
            emit(
                label,
                name,
                [
                    n.n_statements - n.n_missing,
                    n.n_statements,
                    n.n_branches - n.n_missing_branches,
                    n.n_branches,
                ],
                "python",
            )
            missing(label, name, "statement", [str(x) for x in sorted(result.missing)])
            missing(
                label,
                name,
                "arc",
                [
                    f"{x}>{y}"
                    for x, v in result.missing_branch_arcs().items()
                    for y in v
                ],
            )

    if len(sys.argv) > 3:
        python_totals("before/py", Path(sys.argv[3]) / "python-before/pycov")
    python_totals("py", work / "python/pycov")
    python_totals("gtk-py", work / "gtk.data", True)

    def javascript(label, path):
        for name, data in json.loads(path.read_bytes()).items():
            points = data["s"]
            branches = [n for v in data["b"].values() for n in v]
            emit(
                label,
                name,
                [
                    sum(n > 0 for n in points.values()),
                    len(points),
                    sum(n > 0 for n in branches),
                    len(branches),
                ],
                "js",
            )
            missing(
                label,
                name,
                "statement",
                [
                    str(data["statementMap"][k]["start"]["line"]) + "#" + k
                    for k, n in points.items()
                    if not n
                ],
            )
            missing(
                label,
                name,
                "branch",
                [
                    str(data["branchMap"][k]["line"]) + "#" + k + "/" + str(i)
                    for k, arr in data["b"].items()
                    for i, n in enumerate(arr)
                    if not n
                ],
            )

    if len(sys.argv) > 3:
        javascript("before/js", Path(sys.argv[3]) / "js-before.json")
    javascript("js", work / "js.json")
    hit = total = 0
    blocks = []
    for line in (work / "go.out").read_text().splitlines()[1:]:
        pos, s, h = line.split()
        total += int(s)
        if int(h) > 0:
            hit += int(s)
        else:
            blocks.append(pos.split(":")[1])
    name = "src/JuicityUnderlay/main.go"
    emit("go", name, [hit, total, 0, 0], "go-no-branch-data")
    missing("go", name, "block", blocks)
    xml = ET.parse(work / "java.xml")
    jname = "src/Core/BiglyBtRegex.java"
    counters = {
        item.get("type"): (int(item.attrib["covered"]), int(item.attrib["missed"]))
        for item in xml.findall("counter")
    }
    java_counts = []
    for key in ("INSTRUCTION", "BRANCH"):
        hits, misses = counters[key]
        java_counts.extend([hits, hits + misses])
    emit("java-bytecode", jname, java_counts, "java")
    missing(
        "java-bytecode",
        jname,
        "instruction",
        [
            x.attrib["nr"] + "x" + x.attrib["mi"]
            for x in xml.findall(".//sourcefile/line")
            if int(x.attrib["mi"])
        ],
    )
    missing(
        "java-bytecode",
        jname,
        "branch",
        [
            x.attrib["nr"] + "x" + x.attrib["mb"]
            for x in xml.findall(".//sourcefile/line")
            if int(x.attrib["mb"])
        ],
    )
    assert measured <= inventory, measured - inventory
    for name in sorted(inventory - measured):
        ext = Path(name).suffix
        reason = (
            "no-sequence-point"
            if ext == ".cs"
            else "native-code"
            if ext in {".c", ".cpp", ".h", ".hlsl", ".inc", ".java", ".patch"}
            else "build-host"
        )
        tab.writerow(["unmeasured", name, "", "", "", "", reason])
        missing(
            "unmeasured",
            name,
            "no-probe",
            ["1-" + str(len((root / name).read_bytes().splitlines()))],
        )
unmeasured = sorted(inventory - measured)
(out / "unmeasured.txt").write_text("\n".join(unmeasured) + "\n")
summary = {
    "targets": dict(sorted(stats.items())),
    "product": len(inventory),
    "observed": len(measured),
    "unmeasured": len(unmeasured),
    "complete": not unmeasured
    and all(
        v[1] == v[2] and v[3] == v[4]
        for k, v in stats.items()
        if not k.startswith("before")
    )
    and "go" not in stats,
}
(out / "metrics.json").write_text(json.dumps(summary, indent=2) + "\n")
print(json.dumps(summary))
