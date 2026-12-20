"""Junta os plugins compilados em dist/ e gera o repo.json lido pelo Dalamud."""
import json
import os
import pathlib
import shutil
import subprocess
import sys

root = pathlib.Path(__file__).resolve().parent.parent
slug = os.environ.get("GITHUB_REPOSITORY", "alionxx/My-Plugins")
base = f"https://raw.githubusercontent.com/{slug}/dist"
dist = root / "dist"
shutil.rmtree(dist, ignore_errors=True)
dist.mkdir()

entries = []
for project in sorted((root / "plugins").glob("*/*.csproj")):
    name = project.stem
    out = project.parent / "bin" / "Release" / name
    package, manifest_file = out / "latest.zip", out / f"{name}.json"
    if not package.exists() or not manifest_file.exists():
        sys.exit(f"Pacote não encontrado para {name} em {out}")

    manifest = json.loads(manifest_file.read_text(encoding="utf-8-sig"))
    zip_name = f"{name}-{manifest['AssemblyVersion']}.zip"
    shutil.copy(package, dist / zip_name)
    updated = subprocess.run(
        ["git", "log", "-1", "--format=%ct", "--", str(project.parent)],
        cwd=root, capture_output=True, text=True, check=True,
    ).stdout.strip()
    url = f"{base}/{zip_name}"
    # ícone opcional: plugins/<Nome>/images/icon.png
    icon = project.parent / "images" / "icon.png"
    if icon.exists():
        icon_name = f"{name}-icon.png"
        shutil.copy(icon, dist / icon_name)
        manifest["IconUrl"] = f"{base}/{icon_name}"
    manifest.update(
        DownloadLinkInstall=url,
        DownloadLinkUpdate=url,
        DownloadLinkTesting=url,
        IsHide=False,
        IsTestingExclusive=False,
        DownloadCount=0,
        LastUpdate=int(updated or 0),
    )
    # Ícone na lista de plugins do Dalamud (antes de instalar).
    icon = project.parent / "images" / "icon.png"
    if icon.exists():
        shutil.copy(icon, dist / f"{name}.png")
        manifest["IconUrl"] = f"{base}/{name}.png"
    entries.append(manifest)

(dist / "repo.json").write_text(json.dumps(entries, indent=2, ensure_ascii=False), encoding="utf-8")
print(f"{len(entries)} plugin(s) em {dist / 'repo.json'}")
