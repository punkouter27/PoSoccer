# PoSoccer

Top-down 2D physics soccer in Unity 6 whose players are brains trained with Unity ML-Agents, and a
training benchmark (beat the rule-based bot in 80% of eval episodes).

- Play: https://ambitious-plant-09c70a10f.4.azurestaticapps.net/ (status: `/diag`)
- Start here: [AGENTS.md](AGENTS.md) (the Po Game Standard and repo notes), then
  [docs/project-notes.md](docs/project-notes.md).
- Publish the WebGL build: `pwsh -File scripts/publish_webgl.ps1`.
- Python checks: `uvx ruff check .`, `uvx ruff format --check .`, `uvx --with pytest pytest`.
- UI before/after pages: [`SCREENSHOTS/`](SCREENSHOTS/) (one folder per change, `index.html` + one side-by-side
  PNG), made by `scripts/screenshots.py` (AGENTS.md section 3).

## Game (2026-12-14)

4v4 only. The menu has two buttons:

- **PLAY 4v4**: you are the bright blue player (WASD/arrows move, Shift sprint, Space kick; on-screen
  stick and buttons on a phone) with 3 AI teammates against 4 AI.
- **WATCH 4v4**: 8 AI players.

Each press draws a random lineup from the match pool: the best-graded characters with a working
brain (highest `evalWinRate` first, at most 8). Every player is a plain red or blue box with no
face or name tag (`Agent_MatchSetup.PlainKits`); the 1v1 mode and the cups were removed the same day.

- **Elo** starts at 1000 with K = 32, saved to `persistentDataPath/elo.json`. Every completed WATCH
  or demo (attract) match updates it pairwise (each winner vs each loser, K divided by the opposing
  team size); a draw is 0.5 each; a match left early records nothing; a PLAY match records nothing.
- **Voices:** 5 emotions (angry, happy, hurt, insult, celebrate) x 5 levels for every character.
  `Assets/_Project/Data/Resources/Voices/voices.json` lists every character's files and whether
  each exists. To add a WAV, drop it in that folder; the editor rebuilds the manifest on import
  (or run **PoSoccer > Voices > Rebuild voices.json**). A missing file plays an advanced
  procedural imitation of that character's voice ([docs/voices.md](docs/voices.md)).
