"""Unified parameterized ML-Agents config generator & Azure Spot burst job builder (Item 20).

Replaces hand-copied per-character Training/TRAIN_*.yaml edits with a single
``Training/base_ppo.yaml`` template and builds cost-optimized **Azure ML /
Azure Container Apps Spot** batch training specs (preferring Azure; Google Cloud
Run / Vertex Spot available only via explicit ``--cloud google``).
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path


def render_character_yaml(
    base_template: str,
    character_name: str,
    *,
    hidden_units: int = 256,
    max_steps: int = 10_000_000,
) -> str:
    """Render a deterministic character ML-Agents YAML from Training/base_ppo.yaml."""
    return (
        base_template.replace("__BEHAVIOR_NAME__", character_name.upper())
        .replace("__HIDDEN_UNITS__", str(hidden_units))
        .replace("__MAX_STEPS__", str(max_steps))
    )


def build_spot_burst_spec(
    characters: list[str],
    *,
    cloud: str = "azure",
    resource_group: str = "PoSoccer",
    max_steps: int = 10_000_000,
) -> dict[str, object]:
    """Generate a cloud Spot batch training job spec preferring Azure."""
    clean_chars = [c.strip().upper() for c in characters if c.strip()]
    if cloud.lower() == "google":
        return {
            "provider": "google",
            "service": "Vertex AI CustomJob (Spot)",
            "machineType": "n2-standard-8",
            "scheduling": {"strategy": "SPOT"},
            "jobs": [
                {
                    "character": c,
                    "runId": f"soccer_spot_{c.lower()}",
                    "maxSteps": max_steps,
                    "command": f"mlagents-learn Training/generated_{c}.yaml --run-id=soccer_spot_{c.lower()} --no-graphics",
                }
                for c in clean_chars
            ],
        }

    # Default & preferred: Azure Container Apps Job / Azure ML Low-Priority Spot
    return {
        "provider": "azure",
        "service": "Azure Machine Learning (LowPriority Spot)",
        "resourceGroup": resource_group,
        "computeSku": "Standard_D8s_v5",
        "priority": "LowPriority",
        "artifactStore": "Azure Blob / Static Web App CDN",
        "jobs": [
            {
                "character": c,
                "runId": f"soccer_az_{c.lower()}",
                "maxSteps": max_steps,
                "command": f"mlagents-learn Training/generated_{c}.yaml --run-id=soccer_az_{c.lower()} --no-graphics",
            }
            for c in clean_chars
        ],
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Generate unified PoSoccer ML-Agents YAML and Azure Spot specs.")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--character", type=str, default="MATT")
    parser.add_argument("--hidden-units", type=int, default=256)
    parser.add_argument("--max-steps", type=int, default=10_000_000)
    parser.add_argument("--out-yaml", type=Path, default=None)
    parser.add_argument("--spot-chars", type=str, default="JOSH,MANZI,MAYA,PORTO,SOKOL,TONG,VELEZ")
    parser.add_argument("--cloud", choices=("azure", "google"), default="azure")
    parser.add_argument("--spot-out", type=Path, default=None)
    args = parser.parse_args(argv)

    base_path = args.repo_root / "Training" / "base_ppo.yaml"
    rendered = render_character_yaml(
        base_path.read_text(encoding="utf-8"),
        args.character,
        hidden_units=args.hidden_units,
        max_steps=args.max_steps,
    )
    if args.out_yaml:
        args.out_yaml.parent.mkdir(parents=True, exist_ok=True)
        args.out_yaml.write_text(rendered, encoding="utf-8")

    spec = build_spot_burst_spec(args.spot_chars.split(","), cloud=args.cloud, max_steps=args.max_steps)
    if args.spot_out:
        args.spot_out.parent.mkdir(parents=True, exist_ok=True)
        args.spot_out.write_text(json.dumps(spec, indent=2) + "\n", encoding="utf-8")

    print(
        json.dumps(
            {"character": args.character.upper(), "cloud": spec["provider"], "spotJobs": len(spec["jobs"])}, indent=2
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
