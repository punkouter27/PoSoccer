# AGENTS.md — PoSoccer

Unity 6 (`6000.6.9f1`) 2D top-down RL soccer game trained with local Unity ML-Agents (`Training/`), with a WebGL build deployed to Azure Static Web App `posoccer` (Free tier, resource group `PoSoccer`).

## Key Rules

- **No UNITE framework (owner rule 2026-11-30):** Unreal apps use UNITE; Unity apps do **not**. Keep all RL training local in `Training/` (`mlagents-learn`) and ONNX brains in `Assets/_Project/RL_Models/<Name>_v<NN>/`. Do not author or consume UNITE brains, contracts, or sidecars from `PoPunkouterSoftware`.
- **Git:** Work only on `master`; stage explicit paths (avoid committing `ProjectSettings/ProjectSettings.asset` churn). Never edit `.unity` or `.meta` files by hand while Unity is open.
- **Layout & naming:** Code and assets live under `Assets/_Project/` (`Agent_*`, `Sensor_*`, `Reward_*`, `Editor_*`, `SCN_*`, `PM_*`), pinned by `Agent_EditMode_Naming`. WebGL wrapper is `Assets/WebGLTemplates/Po/index.html`; `/diag` probes live dependencies from `scripts/webgl.json`.
- **Hosting:** Never run test suites against live Azure; publish locally via `pwsh -File scripts/publish_webgl.ps1` (deploys through `.github/workflows/webgl.yml`).
- **Agent rules:** Only run tests related to recently changed functionality — never run ALL tests. Always ask 3 follow-up questions on the work just done. Any answer over 100 words must include a simple TL;DR of 20 words or less.

## References

- Full coding standard, reward/demo/UI specs, deviations, and publish flow: `docs/AGENTS_REFERENCE.md`
- Architecture, landmines, and CLI notes: `docs/project-notes.md`
- 2D realism rule exemptions: `docs/rules-exemptions.md`

## Verify

Close the Unity Editor first, then run from repo root:

```powershell
$env:CI = 'true'; $env:UNITY_MCP_KEEP_CONNECTED = 'false'
$U = "C:\Program Files\Unity\Hub\Editor\6000.6.9f1\Editor\Unity.exe"
uvx ruff@0.17.6 format --check .
uvx ruff@0.17.6 check .
uvx --with pytest pytest -q
& $U -batchmode -nographics -projectPath . -runTests -testPlatform EditMode -assemblyNames PoSoccer.EditModeTests -testResults Logs/editmode.xml -logFile Logs/editmode.log
& $U -batchmode -force-d3d11 -projectPath . -runTests -testPlatform PlayMode -assemblyNames PoSoccer.PlayModeTests -testResults Logs/playmode.xml -logFile Logs/playmode.log
```
