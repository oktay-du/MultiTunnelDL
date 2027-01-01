import io
import runpy
import tempfile
from pathlib import Path
from zipfile import ZipFile, ZipInfo

extract = runpy.run_path(
    str(Path(__file__).resolve().parents[2] / "tools/package_desktops.py")
)["extract_checked"]
for member in (
    "../escape",
    "/absolute",
    "C:/file",
    "dir\\escape",
    "nul",
    "x:stream",
    "DOC/a",
    "link",
    "ok",
):
    with tempfile.TemporaryDirectory() as tmp, ZipFile(io.BytesIO(), "w") as archive:
        root = Path(tmp) / "tree"
        archive.writestr("doc/a", b"first")
        info = ZipInfo(member)
        if member == "link":
            info.external_attr = 0o120777 << 16
        archive.writestr(info, b"example")
        try:
            extract(archive, root)
        except ValueError:
            if member == "ok" or root.exists():
                raise
        else:
            if member != "ok" or (root / "ok").read_bytes() != b"example":
                raise RuntimeError("Bad extraction")
print("PASS 9 archive tests")
