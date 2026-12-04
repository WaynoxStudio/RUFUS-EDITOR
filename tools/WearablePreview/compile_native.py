#!/usr/bin/env python3
"""Rebuild the packaged AVM1 action for developers; the editor never runs this compiler.

Default: compile in RAM and compare against the existing action without writing it.
Use --write explicitly to replace only assets/NativeWearablePreview.action.
Run with python -B. Optional FFDEC_JAR and JAVA/JAVA_HOME configure developer tools.
"""
from __future__ import annotations
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCES = (HERE / "native_transport.as", HERE / "native_character_preview.as")
OUTPUT = HERE / "assets" / "NativeWearablePreview.action"

def digest(raw: bytes) -> str:
    return hashlib.sha256(raw).hexdigest()

def resolve_jshell(requested: str | None) -> Path:
    choices: list[Path] = []
    for value in (requested, os.environ.get("JAVA"), os.environ.get("JAVA_HOME"), os.environ.get("JDK_HOME")):
        if not value:
            continue
        found = shutil.which(value)
        path = Path(found or value).expanduser()
        if path.is_dir():
            choices.extend((path / "bin" / "jshell.exe", path / "bin" / "jshell"))
        elif path.name.lower() in ("java", "java.exe"):
            choices.append(path.with_name("jshell.exe" if path.suffix.lower() == ".exe" else "jshell"))
        else:
            choices.append(path)
        if requested:
            break
    if not requested:
        found = shutil.which("jshell")
        if found:
            choices.append(Path(found))
        choices.extend((
            ROOT.parent / "RUFUS - Trabajo unificado" / "01 Entorno local" / "Runtime" / "java" / "bin" / "jshell.exe",
            Path.home() / "Desktop" / "RUFUS - Trabajo unificado" / "01 Entorno local" / "Runtime" / "java" / "bin" / "jshell.exe",
        ))
        tools = ROOT / "tools" / "_jre"
        if tools.is_dir():
            choices.extend(sorted(tools.rglob("jshell.exe")))
    for path in choices:
        if path.is_file():
            return path.resolve()
    raise RuntimeError("JDK JShell not found. Set JAVA/JAVA_HOME or pass --java /path/to/jshell.")

def resolve_jar(requested: str | None) -> Path:
    explicit = requested or os.environ.get("FFDEC_JAR")
    if explicit:
        path = Path(explicit).expanduser()
        if path.is_file():
            return path.resolve()
        raise RuntimeError("Configured FFDEC_JAR is not a file.")
    choices = [ROOT / "tools" / "_ffdec" / "ffdec.jar",
               Path(os.environ.get("ProgramFiles(x86)", "C:/Program Files (x86)")) / "FFDec" / "ffdec.jar"]
    tool = ROOT / "tools" / "_ffdec"
    if tool.is_dir():
        choices.extend(sorted(tool.rglob("ffdec.jar")))
    for path in choices:
        if path.is_file():
            return path.resolve()
    raise RuntimeError("FFDec JAR not found. Set FFDEC_JAR or pass --ffdec-jar.")

def compile_action(source: str, jshell: Path, jar: Path) -> bytes:
    # Base64 is data passed over stdin; no shell, temporary movie, class or source file.
    encoded = base64.b64encode(source.encode("utf-8")).decode("ascii")
    lines = ["var sourceData = new StringBuilder();"]
    lines.extend('{sourceData.append("' + encoded[i:i+1000] + '");}' for i in range(0, len(encoded), 1000))
    lines.extend([
        "var movie = new com.jpexs.decompiler.flash.SWF();",
        "movie.version = 8;",
        "var actionTag = new com.jpexs.decompiler.flash.tags.DoActionTag(movie);",
        "var parser = new com.jpexs.decompiler.flash.action.parser.script.ActionScript2Parser(movie, actionTag);",
        'var actions = parser.actionsFromString(new String(java.util.Base64.getDecoder().decode(sourceData.toString()), java.nio.charset.StandardCharsets.UTF_8), "UTF-8");',
        'System.out.println("RUFUS_ACTION " + java.util.Base64.getEncoder().encodeToString(com.jpexs.decompiler.flash.action.Action.actionsToBytes(actions, true, 8)));',
        "/exit",
    ])
    result = subprocess.run([str(jshell), "--class-path", str(jar), "--feedback", "silent"],
                            input="\n".join(lines) + "\n", capture_output=True, text=True,
                            encoding="utf-8", errors="replace", timeout=90)
    match = re.search(r"RUFUS_ACTION ([A-Za-z0-9+/=]+)", result.stdout)
    if result.returncode or not match:
        diagnostics = [line for line in (result.stdout + "\n" + result.stderr).splitlines()
                       if any(word in line for word in ("Exception", "Error", "error", "expected", "line "))]
        raise RuntimeError("AVM1 compilation failed: " + "\n".join(diagnostics)[-1800:])
    return base64.b64decode(match.group(1), validate=True)

def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--java", help="JShell executable, Java executable with a sibling JShell, or JDK directory")
    parser.add_argument("--ffdec-jar")
    parser.add_argument("--write", action="store_true", help="Explicitly replace the packaged action after compilation/CAS checks")
    args = parser.parse_args()
    before = [path.read_bytes() for path in SOURCES]
    # Preserve the build contract: transport defines previewEvent before engine initialization.
    source = SOURCES[0].read_text(encoding="utf-8-sig") + "\n" + SOURCES[1].read_text(encoding="utf-8-sig")
    previous = OUTPUT.read_bytes() if OUTPUT.exists() else None
    jshell, jar = resolve_jshell(args.java), resolve_jar(args.ffdec_jar)
    jar_sha = digest(jar.read_bytes())
    action = compile_action(source, jshell, jar)
    if [path.read_bytes() for path in SOURCES] != before or digest(jar.read_bytes()) != jar_sha:
        raise RuntimeError("Compiler sources/dependency changed during the build; nothing written.")
    matches = previous == action
    if args.write:
        current = OUTPUT.read_bytes() if OUTPUT.exists() else None
        if current != previous:
            raise RuntimeError("Packaged action changed concurrently; nothing written.")
        OUTPUT.parent.mkdir(exist_ok=True)
        if not matches:
            OUTPUT.write_bytes(action)
    print(json.dumps({"sourceOrder": [p.name for p in SOURCES], "sourceSHA256": digest(source.encode("utf-8")),
                      "sourceFilesSHA256": {p.name: digest(raw) for p, raw in zip(SOURCES, before)},
                      "actionSHA256": digest(action), "actionBytes": len(action),
                      "matchesExistingAction": matches, "written": args.write and not matches,
                      "jshell": str(jshell), "ffdecJar": str(jar), "ffdecJarSHA256": jar_sha,
                      "playerStarted": False, "runtimeRequiresJava": False}, ensure_ascii=False, indent=2))
    return 0 if matches or args.write else 2

if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, RuntimeError, subprocess.SubprocessError) as error:
        print(str(error), file=sys.stderr)
        raise SystemExit(1)
