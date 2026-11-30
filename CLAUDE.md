Read AGENTS.md.

- **All new portable training uses the UNITE framework** (`PoPunkouterSoftware/docs/unite/RULES.md`). This repo is a Unity ML-Agents **consumer only** for UNITE: ML-Agents ONNX exports bake normalisation into the graph (R9) and must stay marked `legacy`; portable brains come from a MuJoCo UNITE trainer (`unite_train.py`) and load via the contract-driven loader (`emit_contract.py --emit-cs`).
