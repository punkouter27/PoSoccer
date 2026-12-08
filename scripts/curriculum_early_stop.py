"""Curriculum early-stopper & safe checkpoint pruner for PoSoccer RL runs (Item 19).

Evaluates rolling win-rate and stalemate metrics against PoSoccer's graduation
gate (>= 80% win rate, <= 10% stalemate over >= 1,000 episodes), recommends
``CONTINUE`` / ``PROMOTE_LESSON`` / ``EARLY_STOP_GRADUATED``, and prunes excess
checkpoints beyond ``keep_checkpoints`` while honoring the 24-hour safety window.
"""

from __future__ import annotations

import argparse
import json
import time
from dataclasses import asdict, dataclass
from pathlib import Path

WIN_RATE_TARGET = 0.80
STALEMATE_CAP = 0.10
MIN_GRADUATION_EPISODES = 1000
SAFE_AGE_SECONDS = 24 * 3600


@dataclass(frozen=True)
class GateDecision:
    decision: str  # CONTINUE | PROMOTE_LESSON | EARLY_STOP_GRADUATED
    win_rate: float
    stalemate_rate: float
    episodes: int
    reason: str


def evaluate_graduation_gate(
    win_rate: float,
    stalemate_rate: float,
    episodes: int,
    *,
    bot_strength: float = 1.0,
) -> GateDecision:
    """Decide whether to continue, promote curriculum, or early-stop a converged run."""
    if bot_strength < 0.99 and win_rate >= 0.72 and stalemate_rate <= 0.18 and episodes >= 250:
        return GateDecision(
            decision="PROMOTE_LESSON",
            win_rate=win_rate,
            stalemate_rate=stalemate_rate,
            episodes=episodes,
            reason=f"Cleared sub-max lesson (bot_strength={bot_strength:.2f}); advance curriculum.",
        )

    if (
        bot_strength >= 0.99
        and episodes >= MIN_GRADUATION_EPISODES
        and win_rate >= WIN_RATE_TARGET
        and stalemate_rate <= STALEMATE_CAP
    ):
        return GateDecision(
            decision="EARLY_STOP_GRADUATED",
            win_rate=win_rate,
            stalemate_rate=stalemate_rate,
            episodes=episodes,
            reason="Passed full 1,000-episode benchmark gate; export ONNX and halt early.",
        )

    return GateDecision(
        decision="CONTINUE",
        win_rate=win_rate,
        stalemate_rate=stalemate_rate,
        episodes=episodes,
        reason="Gate not yet satisfied; continue training.",
    )


def plan_checkpoint_prune(
    run_dir: Path,
    *,
    keep: int = 4,
    now_epoch: float | None = None,
    apply: bool = False,
) -> list[str]:
    """Return excess checkpoint files older than 24h beyond newest ``keep``."""
    if not run_dir.exists():
        return []
    now = now_epoch if now_epoch is not None else time.time()
    ckpts = sorted(run_dir.rglob("*.pt"), key=lambda p: p.stat().st_mtime, reverse=True)
    candidates = ckpts[max(1, keep) :]
    to_remove: list[str] = []
    for path in candidates:
        age = now - path.stat().st_mtime
        if age < SAFE_AGE_SECONDS:
            continue
        to_remove.append(path.as_posix())
        if apply:
            path.unlink(missing_ok=True)
    return to_remove


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Evaluate RL graduation gate and prune old checkpoints.")
    parser.add_argument("--win-rate", type=float, default=0.0)
    parser.add_argument("--stalemate-rate", type=float, default=0.0)
    parser.add_argument("--episodes", type=int, default=0)
    parser.add_argument("--bot-strength", type=float, default=1.0)
    parser.add_argument("--run-dir", type=Path, default=None)
    parser.add_argument("--keep", type=int, default=4)
    parser.add_argument("--apply-prune", action="store_true")
    args = parser.parse_args(argv)

    decision = evaluate_graduation_gate(
        args.win_rate,
        args.stalemate_rate,
        args.episodes,
        bot_strength=args.bot_strength,
    )
    pruned = plan_checkpoint_prune(args.run_dir, keep=args.keep, apply=args.apply_prune) if args.run_dir else []
    print(json.dumps({"gate": asdict(decision), "prunableCheckpoints": pruned}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
