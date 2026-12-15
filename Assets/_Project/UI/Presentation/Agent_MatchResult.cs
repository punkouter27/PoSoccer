using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSoccer
{
    /// <summary>
    /// The Elo recorder for every completed AI match: WATCH matches and demo (attract)
    /// matches (2026-11-22 demo Elo spec). Was Agent_TournamentMatch; the cup half went
    /// with the cups on 2026-12-14.
    ///
    /// At full time the end panel builds its SUMMARY tab, which calls the card
    /// builder registered here exactly once: that is the moment the result is final
    /// (the replay and whistle are over), so it is where the result is recorded into
    /// Agent_Elo (<see cref="Agent_Elo.PendingMatch"/>: recorded once; a match left
    /// early, e.g. input ending a demo, never reaches full time and records nothing).
    /// The winners celebrate (Agent_Voices). A PLAY match (human on Blue) records
    /// nothing.
    ///
    /// Match-only and code-installed; off in training and evaluation.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Agent_MatchResult : MonoBehaviour
    {
        Agent_HUD _hud;
        bool _recorded;
        Agent_Elo.PendingMatch _exhibition;

        void Start()
        {
            _hud = FindAnyObjectByType<Agent_HUD>();
            if (!Agent_Presentation.IsMatchScene(_hud))
            {
                enabled = false;
                return;
            }

            bool exhibition = Agent_MatchSetup.Applied && !Agent_MatchSetup.HumanControl
                              && !Agent_MatchSetup.TestbedMode && !Agent_MatchSetup.GalleryMode
                              && Agent_MatchSetup.BlueSize > 0 && Agent_MatchSetup.RedSize > 0;
            if (!exhibition)
            {
                enabled = false;
                return;
            }
            _exhibition = new Agent_Elo.PendingMatch(SquadNames(Agent_Soccer.Team.Blue), SquadNames(Agent_Soccer.Team.Red));
            _hud.AddEndPanelSection(BuildResultCard, Agent_HUD.EndTab.Summary);
        }

        void OnDestroy()
        {
            if (_exhibition != null)
            {
                _exhibition.Abort();   // left before full time: nothing is recorded
            }
            if (_hud != null)
            {
                _hud.RemoveEndPanelSection(BuildResultCard);
            }
        }

        static List<string> SquadNames(Agent_Soccer.Team team)
        {
            int size = team == Agent_Soccer.Team.Blue ? Agent_MatchSetup.BlueSize : Agent_MatchSetup.RedSize;
            var names = new List<string>(size);
            for (int slot = 0; slot < size; slot++)
            {
                var profile = Agent_MatchSetup.Get(team, slot);
                if (profile != null && !string.IsNullOrEmpty(profile.playerName))
                {
                    names.Add(profile.playerName);
                }
            }
            return names;
        }

        VisualElement BuildResultCard()
        {
            if (_hud == null)
            {
                return null;
            }

            string line = "";
            if (!_recorded)
            {
                _recorded = true;
                int blue = _hud.BlueScore, red = _hud.RedScore;
                line = RecordExhibition(blue, red);

                Agent_Soccer.Team? winner = blue > red ? Agent_Soccer.Team.Blue : blue < red ? Agent_Soccer.Team.Red : null;
                if (winner != null)
                {
                    var voices = FindAnyObjectByType<Agent_Voices>();
                    if (voices != null && voices.isActiveAndEnabled)
                    {
                        voices.CelebrateResult(winner.Value, false);
                    }
                }
            }

            var card = new VisualElement { name = "match-result" };
            card.style.alignItems = Align.Center;
            card.style.backgroundColor = Agent_UIStyle.PanelBg;
            card.style.marginBottom = Agent_UIStyle.Pad;
            Agent_UIStyle.Round(card, Agent_UIStyle.RadiusM);
            Agent_UIStyle.PadAll(card, Agent_UIStyle.Pad);

            var heading = new Label("ELO");
            heading.style.fontSize = Agent_UIStyle.FontS;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.color = Agent_UIStyle.TextMuted;
            card.Add(heading);

            var result = new Label(line) { name = "match-result-line" };
            result.style.fontSize = Agent_UIStyle.FontM;
            result.style.unityFontStyleAndWeight = FontStyle.Bold;
            result.style.color = Agent_UIStyle.TextPrimary;
            result.style.whiteSpace = WhiteSpace.Normal;
            result.style.unityTextAlign = TextAnchor.MiddleCenter;
            card.Add(result);
            return card;
        }

        /// <summary>Records a completed exhibition or demo match (once) and describes every rating change.</summary>
        string RecordExhibition(int blue, int red)
        {
            var deltas = _exhibition != null ? _exhibition.Complete(blue, red) : null;
            if (deltas == null || deltas.Count == 0)
            {
                return "";
            }
            var parts = new List<string>(deltas.Count);
            var sides = new[] { _exhibition.Blue, _exhibition.Red };
            for (int sideIndex = 0; sideIndex < sides.Length; sideIndex++)
            {
                var named = new List<string>();
                foreach (string name in sides[sideIndex])
                {
                    if (!deltas.TryGetValue(name, out float delta) || named.Contains(name))
                    {
                        continue;
                    }
                    named.Add(name);
                    parts.Add($"{name} {Agent_Elo.RatingOf(name):0} ({delta:+0;-0})");
                }
            }
            return string.Join("   ", parts);
        }
    }
}
