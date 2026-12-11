r"""Downloads LibreHardwareMonitorLib and the packages it needs from nuget.org into lib\.

The app is built with the .NET Framework compiler that ships with Windows (no SDK), so the
NuGet packages are unpacked by hand: for each package, the best .NET Framework build of its
DLLs is copied into lib\, and its dependencies for .NET Framework 4.7.2 are followed.
Run it once (build.ps1 runs it when lib\ is missing). Only the standard library is used.
"""
import io
import json
import os
import re
import sys
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LIB = os.path.join(ROOT, "lib")
FEED = "https://api.nuget.org/v3-flatcontainer"
TOP = [("LibreHardwareMonitorLib", "0.9.6")]
# Frameworks we can load, best first. net472 can load netstandard2.0 too.
FRAMEWORKS = ["net472", "net471", "net47", "net462", "net461", "net46", "net45",
              "netstandard2.0", "netstandard1.3"]
# Packages the .NET Framework itself provides (their net4x lib folders are empty or facades).
SKIP = {"netstandard.library", "microsoft.netcore.platforms"}


def get(url):
    with urllib.request.urlopen(url, timeout=60) as r:
        return r.read()


def vkey(version):
    return [int(x) if x.isdigit() else 0 for x in re.split(r"[.-]", version)]


def framework_of(group):
    tf = (group.get("targetFramework") or "").lower()
    m = re.match(r"\.netframework(\d)\.(\d)(?:\.(\d))?", tf)
    if m:
        return "net" + "".join(x for x in m.groups() if x)
    m = re.match(r"\.netstandard(\d\.\d)", tf)
    if m:
        return "netstandard" + m.group(1)
    return tf


def main():
    os.makedirs(LIB, exist_ok=True)
    seen = {}
    todo = list(TOP)
    while todo:
        pid, ver = todo.pop()
        key = pid.lower()
        # Like NuGet: when two packages ask for different versions, the highest one wins.
        if key in SKIP or (key in seen and vkey(seen[key]) >= vkey(ver)):
            continue
        seen[key] = ver
        print(f"{pid} {ver}")
        data = get(f"{FEED}/{key}/{ver}/{key}.{ver}.nupkg")
        z = zipfile.ZipFile(io.BytesIO(data))
        names = z.namelist()
        for fw in FRAMEWORKS:
            # x64 runtime builds win over the plain ones (LibreHardwareMonitorLib ships only those).
            prefixes = (f"runtimes/win-x64/lib/{fw}/", f"lib/{fw}/")
            marker = [n for n in names if n.lower().startswith(prefixes)]
            rt = [n for n in marker if n.lower().startswith(prefixes[0])]
            dlls = [n for n in (rt or marker) if n.lower().endswith(".dll")]
            if dlls or marker:
                for n in dlls:
                    with open(os.path.join(LIB, os.path.basename(n)), "wb") as f:
                        f.write(z.read(n))
                break
        spec = next(n for n in names if n.lower().endswith(".nuspec"))
        root = ET.fromstring(z.read(spec))
        ns = {"n": root.tag.split("}")[0].strip("{")}
        groups = root.findall(".//n:dependencies/n:group", ns)
        chosen = None
        for fw in FRAMEWORKS:
            chosen = next((g for g in groups if framework_of(g) == fw), None)
            if chosen is not None:
                break
        deps = chosen.findall("n:dependency", ns) if chosen is not None else root.findall(".//n:dependencies/n:dependency", ns)
        for d in deps:
            v = d.get("version").strip("[]()").split(",")[0]
            todo.append((d.get("id"), v))
    with open(os.path.join(LIB, "packages.json"), "w") as f:
        json.dump(seen, f, indent=1, sort_keys=True)


if __name__ == "__main__":
    sys.exit(main())
