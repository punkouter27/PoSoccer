"""Offline voice-pack auditor and formant/Piper baker for PoSoccer (Section 5 audio spec).

Scans ``Assets/_Project/Data/Resources/Voices/voices.json`` and character profiles
under ``Assets/_Project/RL_Models/*/Reward_*.asset``, reports missing WAV/OGG coverage,
enforces canonical ``[Prefix]_[EntityID]_[Emotion]_[01-05]`` naming across the 5x5 matrix
(Angry, Happy, Hurt, Insult, Celebrate x 01-05), and synthesises standardized 48 kHz mono
16-bit PCM WAV files normalized to -16.0 LUFS with a -1.0 dBTP true-peak ceiling.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import shutil
import struct
import subprocess
import wave
from dataclasses import dataclass
from pathlib import Path

SAMPLE_RATE = 48000
TARGET_LUFS = -16.0
TRUE_PEAK_CEILING_DBTP = -1.0
TRUE_PEAK_CEILING_LINEAR = 10.0 ** (TRUE_PEAK_CEILING_DBTP / 20.0)
ALLOWED_EXTENSIONS = (".ogg", ".wav")
MOODS = ("ANGRY", "HAPPY", "HURT", "INSULT", "CELEBRATE")
EMOTION_TITLES = {
    "ANGRY": "Angry",
    "HAPPY": "Happy",
    "HURT": "Hurt",
    "INSULT": "Insult",
    "CELEBRATE": "Celebrate",
}
LINES = 5
LEVELS = 5

CANONICAL_NAME_RE = re.compile(r"^(VOX|SFX)_([A-Z][a-zA-Z0-9]*)_(Angry|Happy|Hurt|Insult|Celebrate)_(0[1-5])$")

# F1, F2, F3 (Hz) for a, e, i, o, u matching Agent_VoiceSynth.
FORMANTS = (
    (800.0, 1200.0, 2500.0),
    (450.0, 1900.0, 2600.0),
    (300.0, 2300.0, 3000.0),
    (500.0, 900.0, 2400.0),
    (350.0, 800.0, 2300.0),
)


def to_upper_camel_case(raw: str) -> str:
    """Convert raw character/entity names (e.g. 'MATT', 'goal_post') to strict UpperCamelCase."""
    parts = [p for p in re.split(r"[^A-Za-z0-9]+", raw.strip()) if p]
    if not parts:
        return "Entity"
    out = "".join(p[0].upper() + p[1:].lower() for p in parts)
    if not out[0].isalpha():
        out = "E" + out
    return out


def canonical_asset_name(prefix: str, entity_id: str, emotion: str, tier: int) -> str:
    """Format strictly as [Prefix]_[EntityID]_[Emotion]_[01-05]."""
    pfx = prefix.upper()
    if pfx not in ("VOX", "SFX"):
        raise ValueError(f"Invalid prefix {prefix!r}; expected VOX or SFX")
    emo_key = emotion.upper()
    if emo_key not in EMOTION_TITLES:
        raise ValueError(f"Invalid emotion {emotion!r}; expected one of {MOODS}")
    lvl = max(1, min(LEVELS, int(tier)))
    eid = to_upper_camel_case(entity_id)
    return f"{pfx}_{eid}_{EMOTION_TITLES[emo_key]}_{lvl:02d}"


def is_valid_canonical_name(name: str) -> bool:
    """Validate strict [Prefix]_[EntityID]_[Emotion]_[01-05] naming."""
    return bool(CANONICAL_NAME_RE.match(name))


@dataclass(frozen=True)
class VoiceSlot:
    character: str
    mood: str
    line: int
    level: int
    prefix: str = "VOX"

    @property
    def canonical_name(self) -> str:
        return canonical_asset_name(self.prefix, self.character, self.mood, self.level)

    @property
    def filename(self) -> str:
        return f"{self.canonical_name}.wav"


def name_seed(name: str) -> int:
    """Stable FNV-1a 32-bit hash matching Agent_VoiceSynth.NameSeed."""
    h = 2166136261
    for ch in name.upper():
        h = ((h ^ ord(ch)) * 16777619) & 0xFFFFFFFF
    return h


def discover_characters(repo_root: Path) -> list[str]:
    """Return sorted character names from Reward_*.asset files (excluding BOT)."""
    rl_root = repo_root / "Assets" / "_Project" / "RL_Models"
    if not rl_root.exists():
        return []
    chars: list[str] = []
    for asset in sorted(rl_root.glob("*/Reward_*.asset")):
        name = asset.stem.removeprefix("Reward_").upper()
        if name and name != "BOT":
            chars.append(name)
    return chars


def measure_lufs_and_peak(float_samples: list[float], sample_rate: int = SAMPLE_RATE) -> tuple[float, float]:
    """Estimate integrated loudness (LUFS) and true peak (dBTP) for mono samples."""
    if not float_samples:
        return -120.0, -120.0
    hp_coeff = max(0.85, min(0.998, 1.0 - (2.0 * math.pi * 60.0 / max(8000, sample_rate))))
    prev_x = 0.0
    prev_y = 0.0
    sum_sq = 0.0
    active = 0
    peak = 0.0
    n = len(float_samples)
    for i, x in enumerate(float_samples):
        y = hp_coeff * (prev_y + x - prev_x)
        prev_x = x
        prev_y = y
        e = y * y
        if e > 1e-7:
            sum_sq += e
            active += 1
        ax = abs(x)
        if ax > peak:
            peak = ax
        if i + 1 < n:
            mid = abs(0.5 * (x + float_samples[i + 1]))
            if mid > peak:
                peak = mid
    lufs = (-0.691 + 10.0 * math.log10(max(1e-12, sum_sq / active))) if active > 0 else -120.0
    peak_dbtp = (20.0 * math.log10(peak)) if peak > 1e-9 else -120.0
    return lufs, peak_dbtp


def normalize_to_ingest_spec(float_samples: list[float], sample_rate: int = SAMPLE_RATE) -> list[float]:
    """Normalize mono audio to -16.0 LUFS with a -1.0 dBTP true-peak ceiling."""
    lufs, _ = measure_lufs_and_peak(float_samples, sample_rate)
    if lufs <= -100.0:
        return list(float_samples)
    gain_db = max(-24.0, min(30.0, TARGET_LUFS - lufs))
    gain = 10.0 ** (gain_db / 20.0)
    ceiling = TRUE_PEAK_CEILING_LINEAR
    knee = ceiling * 0.85
    out: list[float] = []
    for s in float_samples:
        v = s * gain
        av = abs(v)
        if av > knee:
            sign = 1.0 if v >= 0.0 else -1.0
            excess = (av - knee) / max(1e-5, ceiling - knee)
            v = sign * (knee + (ceiling - knee) * math.tanh(excess))
        out.append(max(-ceiling, min(ceiling, v)))
    return out


def audit_voice_coverage(repo_root: Path) -> dict[str, object]:
    """Audit existing WAV/OGG files against the 5x5 emotion x intensity matrix."""
    voices_dir = repo_root / "Assets" / "_Project" / "Data" / "Resources" / "Voices"
    manifest_path = voices_dir / "voices.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else {}
    characters = discover_characters(repo_root)

    present = 0
    missing: list[VoiceSlot] = []
    for char in characters:
        for mood in MOODS:
            for level in range(1, LEVELS + 1):
                slot = VoiceSlot(char, mood, 1, level)
                found = any(
                    (voices_dir / f"{slot.canonical_name}{ext}").exists()
                    and (voices_dir / f"{slot.canonical_name}{ext}").stat().st_size > 200
                    for ext in ALLOWED_EXTENSIONS
                )
                if found:
                    present += 1
                else:
                    missing.append(slot)

    total = len(characters) * len(MOODS) * LEVELS
    return {
        "characters": characters,
        "manifestEntries": len(manifest) if isinstance(manifest, dict) else 0,
        "totalSlots": total,
        "presentSlots": present,
        "missingSlots": len(missing),
        "coveragePct": round((100.0 * present / total) if total else 0.0, 2),
        "sampleRate": SAMPLE_RATE,
        "targetLufs": TARGET_LUFS,
        "truePeakCeilingDbtp": TRUE_PEAK_CEILING_DBTP,
        "missing": missing,
    }


def synthesize_formant_samples(slot: VoiceSlot, pitch_scale: float = 1.0) -> list[int]:
    """Generate deterministic 48 kHz 16-bit PCM formant prosody samples normalized to -16 LUFS / -1 dBTP."""
    mood_upper = slot.mood.upper()
    seed = (name_seed(slot.character) ^ (MOODS.index(mood_upper) * 7919) ^ (slot.line * 104729)) & 0xFFFFFFFF
    duration = 0.22 + 0.055 * slot.level
    num_samples = int(SAMPLE_RATE * duration)
    base_f0 = (115.0 + (seed % 95)) * max(0.6, min(1.6, pitch_scale))
    mood_bias = {
        "ANGRY": 0.92,
        "HAPPY": 1.15,
        "HURT": 1.05,
        "INSULT": 0.98,
        "CELEBRATE": 1.24,
    }[mood_upper]
    f0_start = base_f0 * mood_bias * (1.0 + 0.06 * (slot.level - 1))

    v1 = FORMANTS[seed % len(FORMANTS)]
    v2 = FORMANTS[(seed // 7 + slot.line) % len(FORMANTS)]
    gain = 0.35 + 0.11 * slot.level

    raw: list[float] = []
    phase = 0.0
    for i in range(num_samples):
        t = i / SAMPLE_RATE
        u = i / max(1, num_samples - 1)
        env = math.sin(math.pi * u) ** 0.7
        vibrato = 1.0 + 0.025 * math.sin(2.0 * math.pi * 5.8 * t)
        slope = 0.18 if mood_upper in ("HAPPY", "CELEBRATE") else -0.12
        contour = 1.0 + slope * u
        freq = f0_start * contour * vibrato
        phase += 2.0 * math.pi * freq / SAMPLE_RATE

        sig = 0.0
        for fi in range(3):
            f_formant = v1[fi] * (1.0 - u) + v2[fi] * u
            harmonic = max(1, round(f_formant / max(60.0, freq)))
            weight = (0.55, 0.30, 0.15)[fi]
            sig += weight * math.sin(harmonic * phase)
        raw.append(sig * env * gain)

    normalized = normalize_to_ingest_spec(raw, SAMPLE_RATE)
    return [int(max(-1.0, min(1.0, s)) * 32767.0) for s in normalized]


def write_wav_pcm16(path: Path, samples: list[int], sample_rate: int = SAMPLE_RATE) -> None:
    """Write mono 16-bit PCM WAV at 48 kHz (default)."""
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sample_rate)
        wf.writeframes(struct.pack(f"<{len(samples)}h", *samples))


def bake_missing_voices(
    repo_root: Path,
    *,
    output_dir: Path | None = None,
    character_filter: str | None = None,
    limit: int = 0,
    piper_model: Path | None = None,
    apply: bool = False,
) -> dict[str, object]:
    """Audit and optionally synthesize missing voice lines."""
    report = audit_voice_coverage(repo_root)
    missing: list[VoiceSlot] = list(report["missing"])  # type: ignore[arg-type]
    if character_filter:
        want = character_filter.upper()
        missing = [s for s in missing if s.character == want]
    if limit > 0:
        missing = missing[:limit]

    target_dir = output_dir or (repo_root / "Assets" / "_Project" / "Data" / "Resources" / "Voices")
    piper_exe = shutil.which("piper") if piper_model and piper_model.exists() else None
    written: list[str] = []

    if apply:
        for slot in missing:
            dest = target_dir / slot.filename
            if piper_exe and piper_model:
                prompt = f"{slot.character} {slot.mood.lower()} callout {slot.level}"
                subprocess.run(
                    [piper_exe, "--model", str(piper_model), "--output_file", str(dest)],
                    input=prompt.encode("utf-8"),
                    check=True,
                )
            else:
                samples = synthesize_formant_samples(slot)
                write_wav_pcm16(dest, samples)
            written.append(dest.name)

    return {
        "characters": report["characters"],
        "totalSlots": report["totalSlots"],
        "presentSlots": report["presentSlots"],
        "missingSlots": report["missingSlots"],
        "coveragePct": report["coveragePct"],
        "selectedToBake": len(missing),
        "writtenCount": len(written),
        "usedPiper": bool(piper_exe and piper_model),
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Audit and bake PoSoccer 5x5 voice packs (48 kHz, -16 LUFS).")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--output-dir", type=Path, default=None)
    parser.add_argument("--character", type=str, default=None)
    parser.add_argument("--limit", type=int, default=0)
    parser.add_argument("--piper-model", type=Path, default=None)
    parser.add_argument("--apply", action="store_true", help="Write WAV files instead of dry-run audit.")
    args = parser.parse_args(argv)

    summary = bake_missing_voices(
        args.repo_root,
        output_dir=args.output_dir,
        character_filter=args.character,
        limit=args.limit,
        piper_model=args.piper_model,
        apply=args.apply,
    )
    print(json.dumps(summary, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
