using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 8: 2D Position-Based Dynamics (PBD) Cloth Mesh System (Unreal Cloth equivalent).
    ///
    /// Simulates true 2D deformable Verlet cloth meshes for:
    ///   - Both goal nets (9x4 cloth grid pinned along posts & crossbar, dynamically pocketing
    ///     around the live ball on shots and goal impacts);
    ///   - Four corner flags (5-node cloth ribbons fluttering with Agent_WeatherVFX.WindVelocity).
    ///
    /// Strictly presentation-only (reads ball position/velocity, never writes physics forces)
    /// so every trained .onnx brain sees bit-identical simulation dynamics. Rendered in one
    /// batched Agent_Lines mesh draw call.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_Cloth2D : MonoBehaviour
    {
        public const int NET_COLS = 9;
        public const int NET_ROWS = 4;
        public const int FLAG_NODES = 5;

        [SerializeField] private int _sortingOrder = 5;
        [SerializeField] private int _constraintIterations = 3;
        [SerializeField] private float _netDepth = 1.15f;
        [SerializeField] private bool _enableCloth = true;

        /// <summary>Global visibility toggle shared with Agent_Overlays.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>Pure 2D PBD cloth grid state (testable in EditMode without scenes).</summary>
        public sealed class ClothGrid
        {
            public readonly int Cols;
            public readonly int Rows;
            public readonly Vector2[] Pos;
            public readonly Vector2[] Prev;
            public readonly bool[] Pinned;
            public readonly float RestX;
            public readonly float RestY;

            public ClothGrid(int cols, int rows, Vector2 origin, float width, float depth, float depthSign)
            {
                Cols = cols;
                Rows = rows;
                int n = cols * rows;
                Pos = new Vector2[n];
                Prev = new Vector2[n];
                Pinned = new bool[n];
                RestX = width / Mathf.Max(1, cols - 1);
                RestY = depth / Mathf.Max(1, rows - 1);

                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int idx = r * cols + c;
                        float x = origin.x + (c - (cols - 1) * 0.5f) * RestX;
                        float y = origin.y + r * RestY * depthSign;
                        Pos[idx] = new Vector2(x, y);
                        Prev[idx] = Pos[idx];
                        // Pin mouth row (r == 0) and outer back corners so the net holds its frame.
                        Pinned[idx] = r == 0 || (r == rows - 1 && (c == 0 || c == cols - 1));
                    }
                }
            }

            public void Step(float dt, Vector2 wind, Vector2 ballPos, float ballRadius, int iterations)
            {
                float dtSq = dt * dt;
                float damping = 0.94f;
                int n = Pos.Length;

                for (int i = 0; i < n; i++)
                {
                    if (Pinned[i]) continue;
                    Vector2 vel = (Pos[i] - Prev[i]) * damping;
                    Prev[i] = Pos[i];
                    Pos[i] += vel + wind * dtSq;
                }

                // Distance constraints + ball sphere push-out (PBD).
                float hitRad = ballRadius + 0.16f;
                float hitRadSq = hitRad * hitRad;

                for (int iter = 0; iter < iterations; iter++)
                {
                    // Horizontal links
                    for (int r = 0; r < Rows; r++)
                    {
                        for (int c = 0; c < Cols - 1; c++)
                        {
                            SolveLink(r * Cols + c, r * Cols + c + 1, RestX);
                        }
                    }
                    // Vertical links
                    for (int r = 0; r < Rows - 1; r++)
                    {
                        for (int c = 0; c < Cols; c++)
                        {
                            SolveLink(r * Cols + c, (r + 1) * Cols + c, RestY);
                        }
                    }
                    // Ball collision projection
                    for (int i = 0; i < n; i++)
                    {
                        if (Pinned[i]) continue;
                        Vector2 delta = Pos[i] - ballPos;
                        float dSq = delta.sqrMagnitude;
                        if (dSq < hitRadSq && dSq > 1e-6f)
                        {
                            float d = Mathf.Sqrt(dSq);
                            Pos[i] = ballPos + (delta / d) * hitRad;
                        }
                    }
                }
            }

            void SolveLink(int a, int b, float rest)
            {
                Vector2 diff = Pos[b] - Pos[a];
                float len = diff.magnitude;
                if (len < 1e-5f) return;
                float err = (len - rest) / len;
                Vector2 corr = diff * (err * 0.5f);
                bool pinA = Pinned[a];
                bool pinB = Pinned[b];
                if (!pinA && !pinB)
                {
                    Pos[a] += corr;
                    Pos[b] -= corr;
                }
                else if (!pinA) Pos[a] += corr * 2f;
                else if (!pinB) Pos[b] -= corr * 2f;
            }
        }

        /// <summary>Burst helper for computing corner flag flutter forces.</summary>
        [BurstCompile]
        public static void ComputeWindFlutter(float time, float phase, in float2 wind, out float2 force)
        {
            float gust = math.sin(time * 5.2f + phase) * 0.45f + math.cos(time * 8.7f + phase * 1.7f) * 0.25f;
            float2 perp = new float2(-wind.y, wind.x);
            force = wind * 4.5f + perp * (gust * 3.2f);
        }

        Agent_EnvController _env;
        Agent_Lines _lines;
        ClothGrid _blueNet;
        ClothGrid _redNet;
        ClothGrid[] _flags;
        float _builtGoalWidth = -1f;
        Vector2 _builtExtents;

        /// <summary>Exposes the blue cloth net grid for tests/telemetry.</summary>
        public ClothGrid BlueNet => _blueNet;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableCloth || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            _lines = new Agent_Lines("Cloth2D_Batch", _sortingOrder, vertexCapacity: 1024);
            RebuildCloth();
            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
        }

        void OnDestroy()
        {
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            if (_lines != null) _lines.Dispose();
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env != null && changed == _env.transform) RebuildCloth();
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue) return;
            // Give the scored-on net a crisp billowing impulse.
            ClothGrid target = winner.Value == Agent_Soccer.Team.Blue ? _redNet : _blueNet;
            float sign = winner.Value == Agent_Soccer.Team.Blue ? 1f : -1f;
            if (target != null)
            {
                for (int i = 0; i < target.Pos.Length; i++)
                {
                    if (!target.Pinned[i]) target.Pos[i] += new Vector2(0f, sign * 0.35f);
                }
            }
        }

        void RebuildCloth()
        {
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            float goalW = _env != null ? _env.CurrentGoalWidth : 4.8f;
            _builtExtents = ext;
            _builtGoalWidth = goalW;

            _blueNet = new ClothGrid(NET_COLS, NET_ROWS, new Vector2(0f, -ext.y), goalW, _netDepth, -1f);
            _redNet = new ClothGrid(NET_COLS, NET_ROWS, new Vector2(0f, ext.y), goalW, _netDepth, 1f);

            _flags = new[]
            {
                new ClothGrid(FLAG_NODES, 1, new Vector2(-ext.x, -ext.y), 0.75f, 0.1f, 1f),
                new ClothGrid(FLAG_NODES, 1, new Vector2(ext.x, -ext.y), 0.75f, 0.1f, 1f),
                new ClothGrid(FLAG_NODES, 1, new Vector2(-ext.x, ext.y), 0.75f, 0.1f, 1f),
                new ClothGrid(FLAG_NODES, 1, new Vector2(ext.x, ext.y), 0.75f, 0.1f, 1f),
            };
            // Pin only node 0 (flagpole) on each corner flag ribbon.
            for (int f = 0; f < _flags.Length; f++)
            {
                for (int i = 0; i < _flags[f].Pinned.Length; i++) _flags[f].Pinned[i] = (i == 0);
            }
        }

        void LateUpdate()
        {
            if (_lines == null || _env == null) return;
            if (!Enabled)
            {
                _lines.Begin();
                _lines.Commit();
                return;
            }

            Vector2 ext = _env.PitchHalfExtents;
            if ((ext - _builtExtents).sqrMagnitude > 0.01f || Mathf.Abs(_env.CurrentGoalWidth - _builtGoalWidth) > 0.05f)
            {
                RebuildCloth();
            }

            float dt = Mathf.Min(0.025f, Time.deltaTime);
            if (dt <= 0f) return;

            Vector2 origin = transform.position;
            Vector2 ballLocal = _env.Ball != null ? _env.Ball.position - origin : new Vector2(999f, 999f);
            Vector2 wind = Agent_WeatherVFX.WindVelocity;

            _blueNet.Step(dt, wind * 0.35f, ballLocal, 0.14f, _constraintIterations);
            _redNet.Step(dt, wind * 0.35f, ballLocal, 0.14f, _constraintIterations);

            float t = Time.time;
            for (int f = 0; f < _flags.Length; f++)
            {
                ComputeWindFlutter(t, f * 1.3f, new float2(wind.x, wind.y), out float2 fWind);
                _flags[f].Step(dt, new Vector2(fWind.x, fWind.y), new Vector2(999f, 999f), 0f, 2);
            }

            _lines.Begin();
            DrawGrid(_blueNet, Color.Lerp(Color.white, Agent_Palette.Blue, 0.35f), origin, 0.045f);
            DrawGrid(_redNet, Color.Lerp(Color.white, Agent_Palette.Red, 0.35f), origin, 0.045f);
            Color flagCol = new Color(0.98f, 0.84f, 0.20f, 0.95f);
            for (int f = 0; f < _flags.Length; f++) DrawRibbon(_flags[f], flagCol, origin, 0.085f);
            _lines.Commit();
        }

        void DrawGrid(ClothGrid g, Color col, Vector2 origin, float width)
        {
            col.a = 0.72f;
            for (int r = 0; r < g.Rows; r++)
            {
                for (int c = 0; c < g.Cols - 1; c++)
                {
                    _lines.AddSegment(origin + g.Pos[r * g.Cols + c], origin + g.Pos[r * g.Cols + c + 1], width, col);
                }
            }
            for (int r = 0; r < g.Rows - 1; r++)
            {
                for (int c = 0; c < g.Cols; c++)
                {
                    _lines.AddSegment(origin + g.Pos[r * g.Cols + c], origin + g.Pos[(r + 1) * g.Cols + c], width, col);
                }
            }
        }

        void DrawRibbon(ClothGrid g, Color col, Vector2 origin, float width)
        {
            for (int c = 0; c < g.Cols - 1; c++)
            {
                float taper = Mathf.Lerp(width, width * 0.35f, (float)c / (g.Cols - 1));
                _lines.AddSegment(origin + g.Pos[c], origin + g.Pos[c + 1], taper, col);
            }
        }
    }
}
