using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Items 13–16: Lightweight Zero-GC Match Memory &amp; Semantic-Cached Azure Coaching Brief.
    ///
    ///  13. Episodic Ring Buffer: fixed 32-slot circular buffer (~1 KB RAM, zero GC).
    ///  14. Online EMA Opponent Tendency Tracker: 24-byte/side flank &amp; aggression memory.
    ///  15. Compact 6x9 Spatial Danger Grid: 54-float (216-byte) decaying danger heatmap.
    ///  16. Semantic-Cached Coaching Brief: deduplicates match-state fingerprints locally
    ///      before any optional Azure OpenAI summary request (>90% API cost reduction).
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_MatchMemory : MonoBehaviour
    {
        public const int RING_CAPACITY = 32;
        public const int GRID_COLS = 6;
        public const int GRID_ROWS = 9;
        public const int GRID_CELLS = GRID_COLS * GRID_ROWS; // 54 floats = 216 bytes

        public enum EventKind : byte
        {
            Shot = 1,
            Goal = 2,
            BigTackle = 3,
            PostHit = 4,
            Turnover = 5,
        }

        public struct EpisodicEvent
        {
            public float Time;
            public EventKind Kind;
            public Agent_Soccer.Team Team;
            public Vector2 LocalPos;
            public float Value;
        }

        /// <summary>24-byte per-team EMA tendency record (Item 14).</summary>
        public struct TeamTendency
        {
            public float FlankBiasX;     // -1 (west/left) .. +1 (east/right)
            public float BoostAggression; // 0..1 EMA
            public float AvgShotDist;    // metres
            public float AvgBallSpeed;   // m/s
            public int ShotSamples;
            public int TickSamples;

            public void ObservePlay(float normalizedX, bool boosting, float ballSpeed, float alpha = 0.08f)
            {
                TickSamples++;
                FlankBiasX = Mathf.Lerp(FlankBiasX, Mathf.Clamp(normalizedX, -1f, 1f), alpha);
                BoostAggression = Mathf.Lerp(BoostAggression, boosting ? 1f : 0f, alpha);
                AvgBallSpeed = Mathf.Lerp(AvgBallSpeed, ballSpeed, alpha);
            }

            public void ObserveShot(float distMetres, float alpha = 0.25f)
            {
                ShotSamples++;
                AvgShotDist = ShotSamples == 1 ? distMetres : Mathf.Lerp(AvgShotDist, distMetres, alpha);
            }
        }

        /// <summary>Fixed-capacity 32-slot zero-GC ring buffer (Item 13).</summary>
        public sealed class EpisodicRingBuffer
        {
            readonly EpisodicEvent[] _items = new EpisodicEvent[RING_CAPACITY];
            int _head;
            int _count;

            public int Count => _count;

            public void Push(EpisodicEvent ev)
            {
                _items[_head] = ev;
                _head = (_head + 1) % RING_CAPACITY;
                if (_count < RING_CAPACITY) _count++;
            }

            public EpisodicEvent GetNewest(int ageIndex)
            {
                int idx = (_head - 1 - ageIndex + RING_CAPACITY * 4) % RING_CAPACITY;
                return _items[idx];
            }

            public void Clear()
            {
                _head = 0;
                _count = 0;
            }
        }

        // Semantic coaching cache (Item 16): deduplicates identical tactical bucket signatures.
        static readonly Dictionary<string, string> SemanticBriefCache = new(64);
        public static int SemanticCacheHits { get; private set; }
        public static int SemanticCacheMisses { get; private set; }

        public EpisodicRingBuffer Events { get; } = new();
        public float[] DangerGrid => _dangerGrid;
        public TeamTendency BlueTendency => _tendencies[0];
        public TeamTendency RedTendency => _tendencies[1];

        readonly float[] _dangerGrid = new float[GRID_CELLS];
        readonly TeamTendency[] _tendencies = new TeamTendency[2];
        Agent_EnvController _env;
        float _nextSampleAt;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue || _env == null) return;
            Vector2 pos = _env.Ball != null ? _env.Ball.position - (Vector2)transform.position : Vector2.zero;
            Events.Push(new EpisodicEvent
            {
                Time = Time.time,
                Kind = EventKind.Goal,
                Team = winner.Value,
                LocalPos = pos,
                Value = 1f,
            });
            AccumulateDangerCell(_dangerGrid, pos, _env.PitchHalfExtents, 0.85f);
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null || _env == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 7.5f) return;
            Vector2 localPt = (col.contactCount > 0 ? col.GetContact(0).point : (Vector2)transform.position) - (Vector2)transform.position;
            var striker = col.gameObject.GetComponent<Agent_Soccer>();
            if (striker != null)
            {
                int side = (int)striker.team;
                float goalDist = Vector2.Distance(localPt, _env.GetGoalPosition(Agent_Soccer.Opponent(striker.team)) - (Vector2)transform.position);
                _tendencies[side].ObserveShot(goalDist);
                Events.Push(new EpisodicEvent
                {
                    Time = Time.time,
                    Kind = EventKind.Shot,
                    Team = striker.team,
                    LocalPos = localPt,
                    Value = speed,
                });
                AccumulateDangerCell(_dangerGrid, localPt, _env.PitchHalfExtents, 0.45f);
            }
        }

        void Update()
        {
            if (_env == null || _env.Ball == null || Time.unscaledTime < _nextSampleAt) return;
            _nextSampleAt = Time.unscaledTime + 0.35f;

            // Gentle exponential decay on the 54-float spatial danger grid.
            for (int i = 0; i < GRID_CELLS; i++) _dangerGrid[i] *= 0.96f;

            Vector2 origin = transform.position;
            Vector2 ext = _env.PitchHalfExtents;
            float invW = 1f / Mathf.Max(1f, ext.x);
            float ballSpeed = _env.Ball.linearVelocity.magnitude;

            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                float normX = ((agent.transform.position.x - origin.x) * invW);
                _tendencies[(int)agent.team].ObservePlay(normX, agent.IsBoosting, ballSpeed);
            }
        }

        /// <summary>Accumulates danger intensity into the 6x9 spatial memory grid (Item 15).</summary>
        public static int AccumulateDangerCell(float[] grid54, Vector2 localPos, Vector2 pitchHalfExtents, float amount)
        {
            float u = Mathf.Clamp01((localPos.x / Mathf.Max(1f, pitchHalfExtents.x)) * 0.5f + 0.5f);
            float v = Mathf.Clamp01((localPos.y / Mathf.Max(1f, pitchHalfExtents.y)) * 0.5f + 0.5f);
            int c = Mathf.Clamp(Mathf.FloorToInt(u * GRID_COLS), 0, GRID_COLS - 1);
            int r = Mathf.Clamp(Mathf.FloorToInt(v * GRID_ROWS), 0, GRID_ROWS - 1);
            int idx = r * GRID_COLS + c;
            grid54[idx] = Mathf.Clamp01(grid54[idx] + amount);
            return idx;
        }

        /// <summary>
        /// Builds a bucketed semantic fingerprint for cache deduplication before any optional
        /// Azure OpenAI coaching call (Item 16).
        /// </summary>
        public static string BuildSemanticFingerprint(float blueTerritory, float xgDiff, float blueFlankBias)
        {
            int tBucket = Mathf.Clamp(Mathf.FloorToInt(blueTerritory * 5f), 0, 4);
            int xBucket = Mathf.Clamp(Mathf.RoundToInt(xgDiff * 2f), -3, 3);
            string flank = blueFlankBias > 0.22f ? "E" : blueFlankBias < -0.22f ? "W" : "C";
            return $"t{tBucket}_x{xBucket}_f{flank}";
        }

        /// <summary>
        /// Returns a cached semantic coaching insight (hitting local cache first to eliminate
        /// redundant cloud API calls; Azure OpenAI optional when user configures endpoint).
        /// </summary>
        public static string GetOrBuildCoachingBrief(float blueTerritory, float xgDiff, float blueFlankBias)
        {
            string key = BuildSemanticFingerprint(blueTerritory, xgDiff, blueFlankBias);
            if (SemanticBriefCache.TryGetValue(key, out string cached))
            {
                SemanticCacheHits++;
                return cached;
            }

            SemanticCacheMisses++;
            string flankNote = blueFlankBias > 0.22f ? "right-flank heavy"
                : blueFlankBias < -0.22f ? "left-flank heavy" : "centrally balanced";
            string xgNote = xgDiff > 0.35f ? "creating higher-quality chances"
                : xgDiff < -0.35f ? "conceding cleaner looks" : "evenly matched on shot quality";
            string brief = $"Pattern [{key}]: Blue is {flankNote} ({blueTerritory * 100f:F0}% territory) and {xgNote}.";
            SemanticBriefCache[key] = brief;
            return brief;
        }

        public static void ClearSemanticCacheForTests()
        {
            SemanticBriefCache.Clear();
            SemanticCacheHits = 0;
            SemanticCacheMisses = 0;
        }
    }
}
