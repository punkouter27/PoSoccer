using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSoccer
{
    /// <summary>
    /// Item 15: Automated Post-Match Tactical Scout & Live Coach.
    ///
    /// Aggregates territorial dominance, stamina fatigue, Sentis xG / win-probability
    /// momentum, and high-press activity into a live and full-time broadcast scouting
    /// card explaining WHY a brain won or lost and suggesting counter-lineup adjustments.
    ///
    /// Runs 100% locally offline by default. An optional user-configured external LLM
    /// summary URL may be supplied via PlayerPrefs (never hardcoded so /diag and
    /// zero-permission Android policies remain spotless).
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_TacticalScout : MonoBehaviour
    {
        const string ENDPOINT_PREF_KEY = "posoccer_scout_endpoint";

        /// <summary>Overlay visibility flag registered in Agent_Overlays ("scout").</summary>
        public static bool Visible { get; set; }

        /// <summary>Optional user-configured LLM endpoint URL (empty = local deterministic coach).</summary>
        public static string OptionalEndpointUrl
        {
            get => PlayerPrefs.GetString(ENDPOINT_PREF_KEY, string.Empty);
            set => PlayerPrefs.SetString(ENDPOINT_PREF_KEY, value ?? string.Empty);
        }

        /// <summary>Most recent generated tactical scouting report.</summary>
        public string LatestReport { get; private set; } = string.Empty;

        /// <summary>Share of ticks the ball spent in Red's defensive half (0..1).</summary>
        public float BlueTerritoryShare => _totalSamples > 0 ? (float)_blueHalfSamples / _totalSamples : 0.5f;

        Agent_EnvController _env;
        Agent_ExpectedGoals _xg;
        Agent_AnalyticsSentis _sentis;
        int _blueHalfSamples;
        int _totalSamples;
        int _bluePressTicks;
        int _redPressTicks;
        float _nextSampleAt;
        readonly StringBuilder _sb = new(256);
        VisualElement _card;
        Label _cardBody;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _xg = GetComponent<Agent_ExpectedGoals>();
            _sentis = GetComponent<Agent_AnalyticsSentis>();
            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            BuildOverlayCard(hud);
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            if (_card != null && _card.parent != null) _card.RemoveFromHierarchy();
        }

        void BuildOverlayCard(Agent_HUD hud)
        {
            if (hud == null) return;
            var doc = hud.GetComponent<UIDocument>();
            if (doc == null || doc.rootVisualElement == null) return;

            _card = new VisualElement { name = "scout-card" };
            _card.AddToClassList("scout-card");
            _card.pickingMode = PickingMode.Ignore;

            var title = new Label("TACTICAL SCOUT · LOCAL");
            title.AddToClassList("scout-card__title");
            _card.Add(title);

            _cardBody = new Label("Collecting live match telemetry...");
            _cardBody.AddToClassList("scout-card__body");
            _card.Add(_cardBody);

            _card.EnableInClassList("is-shown", Visible);
            doc.rootVisualElement.Add(_card);
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            LatestReport = BuildSummaryText();
            if (_cardBody != null) _cardBody.text = LatestReport;
        }

        void Update()
        {
            if (_card != null)
            {
                _card.EnableInClassList("is-shown", Visible);
            }

            if (_env == null || _env.Ball == null || Time.unscaledTime < _nextSampleAt) return;
            _nextSampleAt = Time.unscaledTime + 0.25f;

            _totalSamples++;
            Vector2 ballPos = _env.Ball.position;
            if (ballPos.y >= transform.position.y) _blueHalfSamples++;

            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                float distBall = Vector2.Distance(agent.transform.position, ballPos);
                if (distBall < 2.2f && agent.IsBoosting)
                {
                    if (agent.team == Agent_Soccer.Team.Blue) _bluePressTicks++;
                    else _redPressTicks++;
                }
            }

            if (Visible)
            {
                LatestReport = BuildSummaryText();
                if (_cardBody != null) _cardBody.text = LatestReport;
            }
        }

        /// <summary>Generates a deterministic scouting summary from live telemetry.</summary>
        public string BuildSummaryText()
        {
            float blueTerr = BlueTerritoryShare;
            float blueXg = _xg != null ? _xg.TotalFor(Agent_Soccer.Team.Blue) : 0f;
            float redXg = _xg != null ? _xg.TotalFor(Agent_Soccer.Team.Red) : 0f;
            float wp = _sentis != null ? _sentis.LiveBlueWinProb : 0.5f;
            return FormatScoutingReport(blueTerr, blueXg, redXg, _bluePressTicks, _redPressTicks, wp, Agent_BiomechanicsIK.AverageTeamWear);
        }

        /// <summary>Pure report formatter (EditMode testable).</summary>
        public static string FormatScoutingReport(
            float blueTerritory,
            float blueXg,
            float redXg,
            int bluePress,
            int redPress,
            float blueWinProb,
            float avgWear)
        {
            var sb = new StringBuilder(180);
            sb.Append($"Territory Blue {blueTerritory * 100f:F0}% | Sentis WinProb {blueWinProb * 100f:F0}%\n");
            sb.Append($"xG Blue {blueXg:F2} vs Red {redXg:F2} | Press {bluePress}:{redPress}\n");

            if (blueTerritory > 0.60f && blueXg < redXg)
                sb.Append("Advice: High territory without shots — tighten finishing angle or field NICK.");
            else if (avgWear > 0.18f)
                sb.Append("Advice: Heavy stamina wear detected — conserve boost on counter-press.");
            else if (bluePress < redPress && blueWinProb < 0.45f)
                sb.Append("Advice: Out-pressed in midfield — counter with high-tempo KIM or STANDARD.");
            else
                sb.Append("Advice: Balanced shape — exploit wide passing lanes and curved shots.");
            return sb.ToString();
        }
    }
}
