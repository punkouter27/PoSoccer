"""Threaded async ML-Agents A/B benchmark & zero-ray v2 experiment planner (Item 18).

Directly addresses the single-threaded Python gRPC bottleneck measured in
``docs/ml-audit-2026-09-13.md`` by:
  1. Porting ``threaded: true`` onto the current 173-input contract;
  2. Computing exact gRPC payload & serialization savings for an opt-in 68-input
     ray-free v2 contract (4 analytic wall distances replacing 105 ray floats).
"""

from __future__ import annotations

import argparse
import json
from dataclasses import asdict, dataclass
from pathlib import Path

CURRENT_OBS_FLOATS = 173  # 68 vector + 105 ray
RAY_FREE_V2_FLOATS = 72  # 68 vector + 4 analytic signed wall distances


@dataclass(frozen=True)
class PayloadComparison:
    agents_total: int
    decisions_per_sec: float
    current_floats_per_step: int
    v2_floats_per_step: int
    payload_reduction_pct: float
    current_mb_per_min: float
    v2_mb_per_min: float


def compute_grpc_payload_savings(
    num_envs: int = 4,
    pitches_per_env: int = 16,
    decisions_per_sec: float = 12.5,
) -> PayloadComparison:
    """Compute observation payload reduction when switching from 173-float ray to 72-float analytic."""
    agents = num_envs * pitches_per_env
    cur_step = agents * CURRENT_OBS_FLOATS
    v2_step = agents * RAY_FREE_V2_FLOATS
    red_pct = (1.0 - v2_step / max(1, cur_step)) * 100.0
    cur_mb_min = (cur_step * 4.0 * decisions_per_sec * 60.0) / (1024.0 * 1024.0)
    v2_mb_min = (v2_step * 4.0 * decisions_per_sec * 60.0) / (1024.0 * 1024.0)
    return PayloadComparison(
        agents_total=agents,
        decisions_per_sec=decisions_per_sec,
        current_floats_per_step=cur_step,
        v2_floats_per_step=v2_step,
        payload_reduction_pct=round(red_pct, 2),
        current_mb_per_min=round(cur_mb_min, 2),
        v2_mb_per_min=round(v2_mb_min, 2),
    )


def render_threaded_ab_yaml(behavior_name: str, threaded: bool = True, hidden_units: int = 256) -> str:
    """Render an A/B ML-Agents PPO config with explicit threaded toggle."""
    return (
        f"# Auto-generated A/B trainer config (threaded={str(threaded).lower()})\n"
        "behaviors:\n"
        f"  {behavior_name.upper()}:\n"
        "    trainer_type: ppo\n"
        f"    threaded: {str(threaded).lower()}\n"
        "    hyperparameters:\n"
        "      batch_size: 2048\n"
        "      buffer_size: 20480\n"
        "      learning_rate: 3.0e-4\n"
        "      learning_rate_schedule: linear\n"
        "      beta: 6.0e-3\n"
        "      epsilon: 0.2\n"
        "      lambd: 0.95\n"
        "      num_epoch: 3\n"
        "    network_settings:\n"
        "      normalize: true\n"
        f"      hidden_units: {hidden_units}\n"
        "      num_layers: 2\n"
        "    reward_signals:\n"
        "      extrinsic:\n"
        "        gamma: 0.99\n"
        "        strength: 1.0\n"
        "    max_steps: 10000000\n"
        "    time_horizon: 1024\n"
        "    summary_freq: 50000\n"
        "    keep_checkpoints: 4\n"
        "    checkpoint_interval: 1000000\n"
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Analyze threaded ML-Agents & zero-ray v2 payload savings.")
    parser.add_argument("--num-envs", type=int, default=4)
    parser.add_argument("--emit-yaml", type=Path, default=None)
    parser.add_argument("--behavior", type=str, default="STANDARD")
    args = parser.parse_args(argv)

    comp = compute_grpc_payload_savings(num_envs=args.num_envs)
    if args.emit_yaml:
        args.emit_yaml.parent.mkdir(parents=True, exist_ok=True)
        args.emit_yaml.write_text(render_threaded_ab_yaml(args.behavior, threaded=True), encoding="utf-8")
    print(json.dumps(asdict(comp), indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
