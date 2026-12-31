"""Clean the deployed mod folder for a Steam Workshop upload.

The Mods screen's Workshop button uploads the mod's folder as it is, so this removes what only
development and local play leave there: the survey log, the content dump, the old connection.txt
copy, config.cfg with the player's own server and settings, and an empty offline check queue folder.
The mod ships with the default settings (the user's call, 2026-10-31), so the settings copy in the
save folder goes too: the mod would otherwise put it back into config.cfg the next time the game
loads it. The game then writes config.cfg with the defaults. The local settings aren't put back
afterwards (the user's call, 2026-11-10: a new seed needs entering anyway); they're printed before
removal so they can be re-entered. What stays: the mod DLL, the client library, the icon,
wildfrost_zoomlin.apworld, NOTICE.md with the licenses folder and the Source mirror (all put there by
PostBuild), and the Mod Uploader's tags.txt if there is one.

It also writes desc.txt from "Steam Workshop Page.txt": the Mod Uploader mod uses that file as the Workshop page's
text. Without it (or with the game's own publish button) each upload replaces the page with the mod's one-line Description.

Run after building, close the game first if you want the folder to stay clean until you publish:
    python3 -I tools/prepare_release.py
"""

import sys
from pathlib import Path

MOD_DIR = Path.home() / ".local/share/Steam/steamapps/common/Wildfrost/Modded/Wildfrost_Data/StreamingAssets/Mods/archipelago"
# The game's save folder under Proton; the mod keeps a copy of the connection settings there.
SAVE_DIR = (Path.home() / ".local/share/Steam/steamapps/compatdata/1811990/pfx/drive_c/users/steamuser/AppData/LocalLow"
            / "Deadpan Games/Wildfrost/Archipelago")
SETTINGS = SAVE_DIR / "connection.txt"
REMOVE = ["survey.log", "content_dump.txt", "connection.txt.old", "connection.txt", "config.cfg"]
EXPECTED = {"WildfrostArchipelago.dll", "WildfrostZoomlin.MultiClient.Net.dll", "icon.png", "wildfrost_zoomlin.apworld", "Source",
            "NOTICE.md", "licenses", "desc.txt"}
# The Workshop page's text, and the most Steam takes (k_cchPublishedDocumentDescriptionMax, with its closing null).
PAGE = Path(__file__).resolve().parent.parent / "Steam Workshop Page.txt"
PAGE_LIMIT = 8000
# Written by the Mod Uploader mod: the Workshop tags, one per line.
OPTIONAL = {"tags.txt"}


def main() -> int:
    if not MOD_DIR.is_dir():
        sys.exit(f"No mod folder at {MOD_DIR}")
    # Checked before anything is removed.
    page = PAGE.read_text(encoding="utf-8").encode("utf-8")
    if len(page) >= PAGE_LIMIT:
        sys.exit(f"{PAGE.name} is {len(page)} bytes; Steam takes under {PAGE_LIMIT}")

    config = MOD_DIR / "config.cfg"
    if config.exists():
        print("config.cfg had (shown so it can be re-entered; the game rewrites the defaults):")
        for line in config.read_text(encoding="utf-8").splitlines():
            if not line.startswith("//") and line.strip():
                print("   ", line.split(" : ", 1)[-1])

    if SETTINGS.exists():
        SETTINGS.unlink()
        print(f"removed the settings copy ({SETTINGS.name} in the save folder)")

    for name in REMOVE:
        path = MOD_DIR / name
        if path.exists():
            path.unlink()
            print("removed", name)

    (MOD_DIR / "desc.txt").write_bytes(page)
    print(f"wrote desc.txt, the Workshop page's text ({len(page)} of {PAGE_LIMIT} bytes)")

    # The offline check queue (one file per AP profile). Empty once everything was sent.
    pending = MOD_DIR / "pending"
    if pending.is_dir() and not any(pending.iterdir()):
        pending.rmdir()
        print("removed pending (empty)")

    present = {p.name for p in MOD_DIR.iterdir()}
    missing, extra = EXPECTED - present, present - EXPECTED - OPTIONAL
    for name in sorted(missing):
        print("MISSING", name, "(build the mod, and put the apworld in dist/ first)")
    for name in sorted(extra):
        print("unexpected", name, "(would be uploaded too)")
    print("ready to publish" if not missing and not extra else "not ready")
    return 1 if missing or extra else 0


if __name__ == "__main__":
    sys.exit(main())
