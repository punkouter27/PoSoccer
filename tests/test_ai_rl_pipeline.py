"""Tests for PoSoccer AI/Autonomy/RL background pipeline tools (Items 17–20)."""

from __future__ import annotations

import os
import time

import curriculum_early_stop
import distill_policy
import generate_training_configs
import train_threaded_ab


def test_distill_policy_computes_student_savings(root):
    plans = distill_policy.audit_all_brains(root, student_hidden=128)
    assert len(plans) >= 1
    first = plans[0]
    assert first.student_params < first.teacher_params
    assert first.flop_reduction_pct > 50.0
    assert first.size_reduction_pct > 50.0


def test_train_threaded_ab_payload_savings_and_yaml():
    comp = train_threaded_ab.compute_grpc_payload_savings(num_envs=4)
    assert comp.v2_floats_per_step < comp.current_floats_per_step
    assert comp.payload_reduction_pct > 55.0

    yml = train_threaded_ab.render_threaded_ab_yaml("MATT", threaded=True, hidden_units=128)
    assert "threaded: true" in yml
    assert "hidden_units: 128" in yml
    assert "keep_checkpoints: 4" in yml


def test_curriculum_early_stop_gates_and_safe_prune(tmp_path):
    promote = curriculum_early_stop.evaluate_graduation_gate(0.76, 0.12, 300, bot_strength=0.5)
    assert promote.decision == "PROMOTE_LESSON"

    grad = curriculum_early_stop.evaluate_graduation_gate(0.84, 0.07, 1000, bot_strength=1.0)
    assert grad.decision == "EARLY_STOP_GRADUATED"

    cont = curriculum_early_stop.evaluate_graduation_gate(0.75, 0.14, 1000, bot_strength=1.0)
    assert cont.decision == "CONTINUE"

    now = time.time()
    # Create 6 old checkpoints + 1 fresh checkpoint; keep=4 must protect newest 4 and fresh ones.
    for i in range(6):
        ckpt = tmp_path / f"model_{i}.pt"
        ckpt.write_bytes(b"ckpt")
        old_time = now - (48 * 3600) - (i * 60)
        os.utime(ckpt, (old_time, old_time))

    prunable = curriculum_early_stop.plan_checkpoint_prune(tmp_path, keep=4, now_epoch=now, apply=False)
    assert len(prunable) == 2


def test_generate_training_configs_and_azure_spot_preference(root):
    base = (root / "Training" / "base_ppo.yaml").read_text(encoding="utf-8")
    rendered = generate_training_configs.render_character_yaml(base, "JOSH", hidden_units=128, max_steps=5_000_000)
    assert "JOSH:" in rendered
    assert "threaded: true" in rendered
    assert "hidden_units: 128" in rendered
    assert "max_steps: 5000000" in rendered

    az = generate_training_configs.build_spot_burst_spec(["JOSH", "MAYA"])
    assert az["provider"] == "azure"
    assert az["priority"] == "LowPriority"
    assert len(az["jobs"]) == 2
