"""Tests for PoSoccer Python automation & ML pipeline tools (Items 13, 14, 16, 20)."""

from __future__ import annotations

import json
import wave

import auto_train_roster
import bake_voices
import fit_analytics_models
import optimize_assets


def test_bake_voices_audit_and_synth(root, tmp_path):
    report = bake_voices.audit_voice_coverage(root)
    assert report["totalSlots"] > 0
    assert len(report["characters"]) >= 8
    assert report["sampleRate"] == 48000
    assert report["targetLufs"] == -16.0
    assert report["truePeakCeilingDbtp"] == -1.0

    slot = bake_voices.VoiceSlot("MATT", "CELEBRATE", 1, 5)
    assert slot.canonical_name == "VOX_Matt_Celebrate_05"
    assert bake_voices.is_valid_canonical_name(slot.canonical_name)
    assert not bake_voices.is_valid_canonical_name("BAD_matt_Celebrate_06")

    samples = bake_voices.synthesize_formant_samples(slot)
    assert len(samples) > 4000
    floats = [s / 32767.0 for s in samples]
    lufs, peak_dbtp = bake_voices.measure_lufs_and_peak(floats, bake_voices.SAMPLE_RATE)
    assert -17.5 <= lufs <= -14.5
    assert peak_dbtp <= -0.95

    wav_path = tmp_path / slot.filename
    bake_voices.write_wav_pcm16(wav_path, samples)
    with wave.open(str(wav_path), "rb") as wf:
        assert wf.getnchannels() == 1
        assert wf.getsampwidth() == 2
        assert wf.getframerate() == 48000


def test_fit_analytics_models_produces_calibrated_brier(tmp_path):
    payload = fit_analytics_models.build_analytics_payload(None)
    assert payload["schemaVersion"] == 1
    xg = payload["xg"]
    assert len(xg["weights"]) == 4
    # A calibrated xG model must easily beat coin-flip Brier (0.25).
    assert xg["brierScore"] < 0.20

    out = tmp_path / "AnalyticsModelWeights.json"
    rc = fit_analytics_models.main(["--out", str(out)])
    assert rc == 0
    loaded = json.loads(out.read_text(encoding="utf-8"))
    assert loaded["xg"]["bias"] == xg["bias"]


def test_auto_train_roster_discovers_profiles_and_renders_html(root):
    profiles = auto_train_roster.scan_roster(root)
    names = {p.name for p in profiles}
    assert "STANDARD" in names
    assert "MATT" in names
    queue = auto_train_roster.build_training_queue(profiles, tag="p40")
    assert len(queue) >= 1
    html_text = auto_train_roster.render_roster_html(profiles, queue)
    assert "PoSoccer RL Roster Status" in html_text
    assert "STANDARD" in html_text


def test_optimize_assets_passes_lfs_and_budget(root):
    report = optimize_assets.audit_assets(root, webgl_budget_mb=200.0)
    assert report.lfs_checked > 0
    assert report.lfs_stubs == []
    assert report.onnx_count >= 1
    assert report.budget_passed is True
