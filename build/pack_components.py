"""
Splits the staged WriteLite tree into download components for the online installer.

    python pack_components.py --staging <dir> --out <dir> --version 1.1.0
                              --base-url https://github.com/<owner>/<repo>/releases/download/v1.1.0/
                              [--previous <payload.json path or URL>]

Writes into --out:
    WriteLite-<version>-<id>.zip   one archive per component that changed
    payload.json                   what the installer downloads (also read by publish-release.ps1)
    components.iss                 [Files]/[InstallDelete]/[INI] entries the installer compiles in

Why components. The program is ~1.4 GB installed, and almost all of it — the language model,
the translator, the dictionaries, the language engine — changes rarely. Each component carries a
content id (a hash of its files' paths and bytes). The installer records the ids it installed in
{app}\\components.ini and downloads only components whose id differs, so an update that touches
the program itself is tens of megabytes, not a gigabyte. With --previous, an unchanged component
is not even re-uploaded: its entry points at the archive of the release that first shipped it.

Archives are ZIP with the LZMA method (7-Zip, which Inno Setup's ArchiveExtraction=full uses,
reads it): close to .7z ratios without requiring 7-Zip on the build machine.
"""
import argparse
import hashlib
import json
import os
import sys
import urllib.request
import zipfile

# Order matters: a file belongs to the first component whose prefix matches.
COMPONENTS = [
    ("engine", "Языковой движок (LanguageTool и Java)", ["ThirdParty/LanguageEngine/", "Runtime/Java/"], True),
    ("lexicon", "Словари и морфология", ["resources/lexical/"], True),
    ("ai", "Локальная языковая модель", ["models/writelight-qwen/"], True),
    ("translate", "Офлайн-переводчик", ["models/writelite-translate/"], True),
    ("models", "Малые модели проверки", ["models/"], True),
    ("library", "Книги и музыка", ["resources/books/", "resources/audio/"], True),
    ("core", "Программа WriteLite", [""], False),
]


# Components the user may leave out at install time: id -> Inno Setup task name.
OPTIONAL = {"ai": "aimodel", "translate": "translator"}


def sha256_file(path, chunk=1 << 20):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        while True:
            block = handle.read(chunk)
            if not block:
                break
            digest.update(block)
    return digest.hexdigest()


def load_previous(source):
    if not source:
        return {}
    try:
        if source.startswith("http"):
            with urllib.request.urlopen(source, timeout=60) as response:
                data = json.load(response)
        else:
            with open(source, encoding="utf-8-sig") as handle:
                data = json.load(handle)
        return {c["id"]: c for c in data.get("components", [])}
    except Exception as error:  # a first release has nothing to reuse
        print(f"    previous payload unavailable ({error}); packing everything")
        return {}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--staging", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--base-url", required=True)
    parser.add_argument("--previous")
    args = parser.parse_args()

    staging = os.path.abspath(args.staging)
    os.makedirs(args.out, exist_ok=True)
    base_url = args.base_url if args.base_url.endswith("/") else args.base_url + "/"
    previous = load_previous(args.previous)

    files = {cid: [] for cid, *_ in COMPONENTS}
    for root, _, names in os.walk(staging):
        for name in names:
            full = os.path.join(root, name)
            rel = os.path.relpath(full, staging).replace("\\", "/")
            if rel.lower() in ("components.ini", "unins000.exe", "unins000.dat"):
                continue
            for cid, _, prefixes, _ in COMPONENTS:
                if any(rel.startswith(prefix) for prefix in prefixes):
                    files[cid].append(rel)
                    break

    payload = {"schemaVersion": 1, "product": "WriteLite", "version": args.version, "components": []}
    iss_files, iss_delete, iss_ini = [], [], []

    for cid, title, prefixes, dedicated in COMPONENTS:
        entries = sorted(files[cid])
        content = hashlib.sha256()
        installed = 0
        for rel in entries:
            full = os.path.join(staging, rel)
            installed += os.path.getsize(full)
            content.update(rel.encode("utf-8") + b"\0" + sha256_file(full).encode("ascii") + b"\n")
        content_id = content.hexdigest()[:32]

        reused = previous.get(cid)
        if reused and reused.get("contentId") == content_id:
            component = dict(reused)
            component["title"] = title
            print(f"    {cid:10} unchanged since {reused.get('release', '?')} — reusing its archive")
        else:
            archive = f"WriteLite-{args.version}-{cid}.zip"
            target = os.path.join(args.out, archive)
            stamp = target + ".contentid"
            # Re-packing a gigabyte of LZMA takes minutes; an archive already built from the
            # same content is reused as it is.
            if not (os.path.exists(target) and os.path.exists(stamp)
                    and open(stamp, encoding="ascii").read().strip() == content_id):
                with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_LZMA) as zf:
                    for rel in entries:
                        zf.write(os.path.join(staging, rel), rel)
                with open(stamp, "w", encoding="ascii") as handle:
                    handle.write(content_id)
            component = {
                "id": cid,
                "title": title,
                "release": args.version,
                "contentId": content_id,
                "file": archive,
                "url": base_url + archive,
                "sha256": sha256_file(target),
                "sizeBytes": os.path.getsize(target),
                "installedBytes": installed,
                "fileCount": len(entries),
            }
            print(f"    {cid:10} {len(entries):5} files  {installed / 1048576:8.1f} MB -> {component['sizeBytes'] / 1048576:8.1f} MB")

        payload["components"].append(component)

        iss_files.append(
            f'Source: "{component["url"]}"; DestName: "{component["file"]}"; DestDir: "{{app}}"; '
            f'ExternalSize: {component["sizeBytes"]}; Hash: "{component["sha256"]}"; '
            f'Flags: external download extractarchive recursesubdirs createallsubdirs ignoreversion; '
            f"Check: NeedsComponent('{cid}', '{content_id}')"
            + (f"; Tasks: {OPTIONAL[cid]}" if cid in OPTIONAL else "")
        )
        if dedicated:
            for prefix in prefixes:
                folder = prefix.rstrip("/").replace("/", "\\")
                # «models» owns only what the dedicated model folders above do not.
                if cid == "models":
                    continue
                iss_delete.append(
                    f'Type: filesandordirs; Name: "{{app}}\\{folder}"; '
                    f"Check: NeedsComponent('{cid}', '{content_id}')"
                    + (f"; Tasks: {OPTIONAL[cid]}" if cid in OPTIONAL else "")
                )
        iss_ini.append(
            f'Filename: "{{app}}\\components.ini"; Section: "components"; Key: "{cid}"; String: "{content_id}"'
            + (f"; Tasks: {OPTIONAL[cid]}" if cid in OPTIONAL else "")
        )

    payload["downloadBytes"] = sum(c["sizeBytes"] for c in payload["components"])
    payload["installedBytes"] = sum(c["installedBytes"] for c in payload["components"])

    with open(os.path.join(args.out, "payload.json"), "w", encoding="utf-8") as handle:
        json.dump(payload, handle, ensure_ascii=False, indent=2)

    with open(os.path.join(args.out, "components.iss"), "w", encoding="utf-8-sig") as handle:
        handle.write("; Generated by build/pack_components.py — do not edit.\n")
        handle.write(f"#define PayloadInstalledBytes {payload['installedBytes']}\n")
        handle.write(f"#define PayloadDownloadMB {round(payload['downloadBytes'] / 1048576)}\n")
        for cid, task in OPTIONAL.items():
            comp = next(c for c in payload["components"] if c["id"] == cid)
            handle.write(f"#define {task}MB {round(comp['sizeBytes'] / 1048576)}\n")
        handle.write("\n")
        handle.write("[Files]\n" + "\n".join(iss_files) + "\n\n")
        handle.write("[InstallDelete]\n" + "\n".join(iss_delete) + "\n\n")
        handle.write("[INI]\n" + "\n".join(iss_ini) + "\n")

    print(f"    download {payload['downloadBytes'] / 1048576:.1f} MB, installed {payload['installedBytes'] / 1048576:.1f} MB")


if __name__ == "__main__":
    sys.exit(main())
