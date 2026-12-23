#!/usr/bin/env python3
"""Generate the pre-recorded UAM assistant voice bank.

Run this once, offline, on the machine that holds the user's RVC voice model:

    <voiceFolder>/.uam-runtime/venv/bin/python \
        scripts/generate-assistant-voice-bank.py \
        --voice-folder "<voiceFolder>"

The script reads the shared manifest (src/UAM.Desktop.ViewModels/Assistant/
voice-lines.json), synthesizes each fixed line with the local Piper base voice
and converts it to the user's RVC model on the CPU at pitch -4. It writes
<voiceFolder>/lines/<id>.wav and <voiceFolder>/lines/bank.json.

The desktop app never runs this path. It only reads and plays the WAV files.
Use --dry-run to check the manifest without loading any model.
"""

import argparse
import datetime
import hashlib
import io
import json
import os
import sys
import time
import wave
from pathlib import Path

BANK_VERSION = 2
PITCH = -4
SAMPLE_RATE = 48000
INDEX_INFLUENCE = 0.66
PITCH_ALGORITHM = "rmvpe"
TAG = "uam_assistant"

DEFAULT_MANIFEST = (
    Path(__file__).resolve().parent.parent
    / "src"
    / "UAM.Desktop.ViewModels"
    / "Assistant"
    / "voice-lines.json"
)

TIP_CONDITIONS = {
    "always",
    "sessions",
    "observations",
    "recommendation",
    "profile",
    "capture",
    "transformation",
    "first-step",
}
COMPLIMENT_CONDITIONS = {"sessions", "games", "profile", "first-step"}
COMMENT_CONDITIONS = {
    "capture-incomplete",
    "capture-auto-fire",
    "capture-no-pulls",
    "comparison-higher",
    "comparison-lower",
    "comparison-same",
    "capture-rate",
    "capture-rate-hidden",
    "transformation",
    "sessions",
    "no-data",
}


def load_manifest(path):
    with open(path, "r", encoding="utf-8") as handle:
        manifest = json.load(handle)

    if manifest.get("bankVersion") != BANK_VERSION:
        raise ValueError("The manifest bankVersion must be " + str(BANK_VERSION) + ".")
    if manifest.get("pitch") != PITCH:
        raise ValueError("The manifest pitch must be " + str(PITCH) + ".")
    if manifest.get("sampleRate") != SAMPLE_RATE:
        raise ValueError("The manifest sampleRate must be " + str(SAMPLE_RATE) + ".")

    lines = manifest.get("lines")
    if not isinstance(lines, list) or not lines:
        raise ValueError("The manifest has no lines.")

    seen = set()
    for line in lines:
        line_id = str(line.get("id", "")).strip()
        kind = str(line.get("kind", "")).strip()
        condition = str(line.get("condition", "")).strip()
        text = str(line.get("text", "")).strip()
        file_name = str(line.get("file", "")).strip()

        if not line_id or line_id in seen:
            raise ValueError("Line id is missing or repeated: '" + line_id + "'.")
        seen.add(line_id)

        if kind not in ("Tip", "GameComment", "Compliment"):
            raise ValueError("Line '" + line_id + "' has unknown kind '" + kind + "'.")
        if kind == "Tip" and condition not in TIP_CONDITIONS:
            raise ValueError("Line '" + line_id + "' has unknown tip condition.")
        if kind == "GameComment" and condition not in COMMENT_CONDITIONS:
            raise ValueError("Line '" + line_id + "' has unknown comment branch.")
        if kind == "Compliment" and condition not in COMPLIMENT_CONDITIONS:
            raise ValueError("Line '" + line_id + "' has unknown compliment condition.")
        if not text:
            raise ValueError("Line '" + line_id + "' has no text.")
        if any(character.isdigit() for character in text):
            raise ValueError("Line '" + line_id + "' has a digit in its text.")
        if file_name != line_id + ".wav":
            raise ValueError("Line '" + line_id + "' must use file '" + line_id + ".wav'.")

    return manifest


def dry_run(manifest):
    lines = manifest["lines"]
    summary = {
        "bankVersion": BANK_VERSION,
        "pitch": PITCH,
        "sampleRate": SAMPLE_RATE,
        "lines": len(lines),
        "files": [line["file"] for line in lines],
    }
    print(json.dumps(summary))
    return 0


def find_voice_files(folder):
    models = []
    indices = []

    try:
        names = sorted(os.listdir(folder))
    except OSError:
        names = []

    for name in names:
        if name.startswith("."):
            continue
        path = os.path.join(folder, name)
        if not os.path.isfile(path):
            continue
        lower = name.lower()
        if lower.endswith(".pth"):
            models.append(path)
        elif lower.endswith(".index"):
            indices.append(path)

    if not models:
        raise FileNotFoundError("No RVC voice model (.pth) was found in " + folder + ".")

    return models[0], (indices[0] if indices else "")


def find_piper_model(runtime):
    piper_dir = os.path.join(runtime, "models", "piper")
    try:
        names = sorted(os.listdir(piper_dir))
    except OSError:
        names = []

    for name in names:
        if name.lower().endswith(".onnx"):
            return os.path.join(piper_dir, name)

    raise FileNotFoundError("The base Piper voice model is missing from " + piper_dir + ".")


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


class Synthesizer:
    def __init__(self, voice_folder, runtime):
        import numpy as np
        import soundfile as sf
        from piper import PiperVoice
        from infer_rvc_python import BaseLoader

        self._np = np
        self._sf = sf

        model, index = find_voice_files(voice_folder)
        piper_model = find_piper_model(runtime)
        hubert = os.path.join(runtime, "models", "hubert_base")
        rmvpe = os.path.join(runtime, "models", "rmvpe.pt")

        if not os.path.isdir(hubert):
            raise FileNotFoundError("The HuBERT helper model is missing from " + hubert + ".")
        if not os.path.isfile(rmvpe):
            raise FileNotFoundError("The RMVPE helper model is missing from " + rmvpe + ".")

        self.model = model
        self.piper = PiperVoice.load(piper_model)
        self.loader = BaseLoader(only_cpu=True, hubert_path=hubert, rmvpe_path=rmvpe)
        self.loader.apply_conf(
            tag=TAG,
            file_model=model,
            pitch_algo=PITCH_ALGORITHM,
            pitch_lvl=PITCH,
            file_index=index,
            index_influence=INDEX_INFLUENCE,
            resample_sr=SAMPLE_RATE,
        )

    def synthesize(self, text, output):
        buffer = io.BytesIO()
        with wave.open(buffer, "wb") as handle:
            self.piper.synthesize_wav(text, handle)
        buffer.seek(0)

        audio, sample_rate = self._sf.read(buffer, dtype="float32")

        if audio.size == 0:
            raise ValueError("The base voice produced no audio for this text.")

        result = self.loader.generate_from_cache(
            audio_data=(self._np.asarray(audio, dtype=self._np.float32), sample_rate),
            tag=TAG,
        )
        converted, output_rate = result

        if getattr(converted, "ndim", 1) > 1:
            converted = converted[:, 0]

        self._sf.write(output, converted, output_rate, subtype="PCM_16")

        return {
            "sampleRate": int(output_rate),
            "seconds": round(float(len(converted)) / float(output_rate), 2),
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--voice-folder", default="", help="Folder that holds the RVC .pth model and .index file.")
    parser.add_argument("--runtime", default="", help="Voice runtime folder (default: <voice-folder>/.uam-runtime).")
    parser.add_argument("--manifest", default=str(DEFAULT_MANIFEST), help="Path to the shared voice line manifest.")
    parser.add_argument("--pitch", type=int, default=PITCH, help="Pitch level; must be -4.")
    parser.add_argument("--dry-run", action="store_true", help="Validate the manifest and print a summary only.")
    args = parser.parse_args()

    if args.pitch != PITCH:
        print("This bank must be recorded at pitch " + str(PITCH) + ".", file=sys.stderr)
        return 2

    manifest = load_manifest(args.manifest)

    if args.dry_run:
        return dry_run(manifest)

    if not args.voice_folder:
        print("--voice-folder is required to record the bank.", file=sys.stderr)
        return 2

    voice_folder = os.path.abspath(args.voice_folder)
    if not os.path.isdir(voice_folder):
        print("Voice folder not found: " + voice_folder, file=sys.stderr)
        return 2

    runtime = os.path.abspath(args.runtime) if args.runtime else os.path.join(voice_folder, ".uam-runtime")

    # Keep everything local and on the CPU.
    os.environ["CUDA_VISIBLE_DEVICES"] = ""
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"

    started = time.time()
    synth = Synthesizer(voice_folder, runtime)
    print("Model: " + os.path.basename(synth.model) + " | pitch: " + str(PITCH) + " | lines: " + str(len(manifest["lines"])), file=sys.stderr)

    lines_folder = os.path.join(voice_folder, "lines")
    os.makedirs(lines_folder, exist_ok=True)

    recorded = []
    for line in manifest["lines"]:
        line_started = time.time()
        output = os.path.join(lines_folder, line["file"])
        info = synth.synthesize(line["text"], output)
        recorded.append({
            "id": line["id"],
            "file": line["file"],
            "seconds": info["seconds"],
        })
        print(
            "[" + str(len(recorded)) + "/" + str(len(manifest["lines"])) + "] "
            + line["id"] + " (" + str(info["seconds"]) + " s, "
            + str(round(time.time() - line_started, 1)) + " s render)",
            file=sys.stderr,
        )

    bank = {
        "bankVersion": BANK_VERSION,
        "pitch": PITCH,
        "sampleRate": SAMPLE_RATE,
        "model": os.path.basename(synth.model),
        "modelSha256": sha256_file(synth.model),
        "generatedAtUtc": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "lines": recorded,
    }

    bank_path = os.path.join(lines_folder, "bank.json")
    temporary_path = bank_path + ".tmp"
    with open(temporary_path, "w", encoding="utf-8") as handle:
        json.dump(bank, handle, indent=2)
        handle.write("\n")
    os.replace(temporary_path, bank_path)

    print("Voice bank written to " + lines_folder + " in " + str(round(time.time() - started, 1)) + " s.", file=sys.stderr)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (BrokenPipeError, KeyboardInterrupt):
        raise SystemExit(130)
