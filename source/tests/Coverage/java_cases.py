"""Exercise the real Java helper through stdin. No network and no files from a profile."""

import base64
import hashlib
import os
import subprocess as sp
import sys
from pathlib import Path

out = Path(sys.argv[1])
tools = Path(os.environ["MTDL_JACOCO"])
for name, sha in [
    ("agent", "47e700ccb0fdb9e27c5241353f8161938f4e53c3561dd35e063c5fe88dc3349b"),
    ("cli", "8f748683833d4dc4d72cea5d6b43f49344687b831e0582c97bcb9b984e3de0a3"),
]:
    assert hashlib.sha256((tools / (name + ".jar")).read_bytes()).hexdigest() == sha
classes = out / "java"
classes.mkdir()
sp.run(
    [
        "java",
        "-m",
        "jdk.compiler/com.sun.tools.javac.Main",
        "-g",
        "-d",
        classes,
        "../../src/Core/BiglyBtRegex.java",
    ],
    check=True,
)


def encode(value):
    return base64.b64encode(value.encode()).decode()


def invoke(*args):
    cmd = [
        "java",
        f"-javaagent:{tools}/agent.jar=destfile={out}/java.exec,append=true",
        "-cp",
        str(classes),
        "BiglyBtRegex",
    ]
    return sp.run(
        cmd,
        input="\n".join(args) + "\n",
        text=True,
        capture_output=True,
        timeout=15,
        check=True,
    ).stdout.splitlines()


assert invoke("2", encode("a"), encode("(b)(c)")) == ["ok", "0", "2"]
assert invoke("1", encode("["))[0].startswith("pattern:1:")
for index in ("0", "2"):
    assert invoke("0", encode("(a)"), index, encode("a")) == ["group"]
assert invoke("0", encode("(ü)(b)?"), "1,2", encode("ü")) == [
    "ok",
    ":" + encode("ü") + ",:",
]
assert invoke("0", encode("(x+)"), "1", encode("x" * 4097)) == ["ok"]
assert (
    invoke("0", encode("(x)"), "1", encode("x" * 110))
    == ["ok"] + [":" + encode("x")] * 100
)
sp.run(
    [
        "java",
        "-jar",
        tools / "cli.jar",
        "report",
        out / "java.exec",
        "--classfiles",
        classes,
        "--xml",
        out / "java.xml",
    ],
    check=True,
)
print("PASS 7 Java regex helper checks")
