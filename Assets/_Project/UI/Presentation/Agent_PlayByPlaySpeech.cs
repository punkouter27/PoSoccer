using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 13: Automated Dynamic Play-by-Play Speech & Stadium PA Director.
    ///
    /// Converts match events (goals with xG callout, woodwork strikes, weather shifts)
    /// into spoken announcements via Web Speech API on WebGL (Agent_WebAudioBridge) or
    /// procedural formant PA cadences via Agent_VoiceSynth on Desktop/Android, with
    /// automatic cooldown throttling and mute compliance.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_PlayByPlaySpeech : MonoBehaviour
    {
        [SerializeField] private float _minCooldownSeconds = 3.5f;
        [SerializeField] private bool _enableSpeech = true;

        /// <summary>Global toggle for spoken play-by-play announcements.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>Most recent generated announcement line (for telemetry/tests).</summary>
        public string LastAnnouncement { get; private set; } = string.Empty;

        Agent_EnvController _env;
        Agent_ExpectedGoals _xg;
        AudioSource _paSource;
        float _nextAllowedAt;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableSpeech || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _xg = GetComponent<Agent_ExpectedGoals>();
            var go = new GameObject("Audio_StadiumPA");
            go.transform.SetParent(transform, false);
            _paSource = go.AddComponent<AudioSource>();
            _paSource.playOnAwake = false;
            _paSource.spatialBlend = 0f;
            _paSource.volume = 0.42f;

            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
        }

        /// <summary>Formats a concise broadcast goal callout (pure, EditMode testable).</summary>
        public static string FormatGoalCallout(Agent_Soccer.Team winner, float lastXg)
        {
            string side = winner == Agent_Soccer.Team.Blue ? "Blue" : "Red";
            if (lastXg > 0.01f && lastXg < 0.18f)
            {
                return $"Goal for {side}! Unstoppable screamer at {lastXg:F2} expected goals!";
            }
            if (lastXg >= 0.45f)
            {
                return $"Goal for {side}! Clinical finish from a golden chance.";
            }
            return $"Goal for {side}!";
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue) return;
            float xg = _xg != null ? _xg.TotalFor(winner.Value) : 0f;
            Announce(FormatGoalCallout(winner.Value, xg), Agent_VoiceMood.Celebrate, 4);
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null || _env == null) return;
            if (col.gameObject.GetComponent<Agent_Soccer>() != null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 9.5f) return;
            Vector2 point = col.contactCount > 0 ? col.GetContact(0).point : (Vector2)transform.position;
            float distGoalX = Mathf.Abs(point.x - transform.position.x);
            if (distGoalX <= _env.CurrentGoalWidth * 0.65f)
            {
                Announce("Off the woodwork! Inches away!", Agent_VoiceMood.Hurt, 3);
            }
        }

        /// <summary>Speaks or synthesizes a stadium PA line subject to cooldown and mute rules.</summary>
        public void Announce(string line, Agent_VoiceMood mood, int level)
        {
            if (!Enabled || Agent_Audio.Muted || string.IsNullOrWhiteSpace(line)) return;
            if (Time.unscaledTime < _nextAllowedAt) return;

            _nextAllowedAt = Time.unscaledTime + _minCooldownSeconds;
            LastAnnouncement = line;

            if (Agent_WebAudioBridge.SpeakAnnouncement(line)) return;

            // Desktop/Android procedural formant PA fallback (never requires external network).
            if (_paSource != null && !_paSource.isPlaying)
            {
                var clip = Agent_VoiceSynth.ToClip("ANNOUNCER", mood, 1, Mathf.Clamp(level, 1, 5), 0.94f);
                _paSource.PlayOneShot(clip, 0.5f);
                Destroy(clip, clip.length + 0.1f);
            }
        }
    }
}
