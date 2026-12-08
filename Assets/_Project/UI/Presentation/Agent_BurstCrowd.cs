using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 7: Burst + C# Job System Crowd & Analytics Vectorizer.
    ///
    /// Uses Unity.Burst, Unity.Jobs and Unity.Collections (previously unused in the
    /// project) to animate hundreds of stadium spectators in parallel SIMD jobs:
    /// fans face the live ball, jump in excitement on goals and high-xG shots, and
    /// run a travelling stadium wave around all four grandstands in a single draw call.
    ///
    /// Presentation only. Self-disables in headless, training and eval runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_BurstCrowd : MonoBehaviour
    {
        [SerializeField] private int _spectatorCount = 220;
        [SerializeField] private int _sortingOrder = -14;
        [SerializeField] private bool _enableBurstCrowd = true;

        /// <summary>Total simulated spectators managed by the Burst job.</summary>
        public int SpectatorCount => _count;

        /// <summary>Current stadium excitement intensity (0..1).</summary>
        public float Excitement => _excitement;

        [BurstCompile]
        struct CrowdAnimateJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float2> BasePositions;
            [ReadOnly] public NativeArray<float4> BaseColors;
            [ReadOnly] public NativeArray<float> Phases;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<Vector3> Vertices;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<Color32> Colors;

            public float2 BallPos;
            public float TimeSec;
            public float Excitement;
            public float HalfSize;

            public void Execute(int index)
            {
                float2 basePos = BasePositions[index];
                float phase = Phases[index];

                // Travelling stadium wave + goal jump impulse.
                float angle = math.atan2(basePos.y, basePos.x);
                float wave = math.max(0f, math.sin(angle * 2.0f - TimeSec * 2.6f));
                float jump = (wave * 0.16f + math.abs(math.sin(TimeSec * 9.0f + phase)) * 0.30f * Excitement);

                // Orient spectator slightly toward the live ball.
                float2 toBall = BallPos - basePos;
                float2 dir = math.normalizesafe(toBall, new float2(0f, 1f));
                float2 right = new float2(-dir.y, dir.x);

                float2 center = basePos + new float2(0f, jump);
                float sz = HalfSize * (1f + 0.22f * Excitement * wave);
                float2 hf = dir * sz;
                float2 hr = right * sz;

                int vi = index * 4;
                Vertices[vi + 0] = new Vector3(center.x - hf.x - hr.x, center.y - hf.y - hr.y, 0f);
                Vertices[vi + 1] = new Vector3(center.x + hf.x - hr.x, center.y + hf.y - hr.y, 0f);
                Vertices[vi + 2] = new Vector3(center.x + hf.x + hr.x, center.y + hf.y + hr.y, 0f);
                Vertices[vi + 3] = new Vector3(center.x - hf.x + hr.x, center.y - hf.y + hr.y, 0f);

                float4 c = BaseColors[index];
                float boost = 1f + 0.35f * Excitement + 0.18f * wave;
                byte r = (byte)math.clamp(c.x * boost * 255f, 0f, 255f);
                byte g = (byte)math.clamp(c.y * boost * 255f, 0f, 255f);
                byte b = (byte)math.clamp(c.z * boost * 255f, 0f, 255f);
                var col = new Color32(r, g, b, 240);
                Colors[vi + 0] = col;
                Colors[vi + 1] = col;
                Colors[vi + 2] = col;
                Colors[vi + 3] = col;
            }
        }

        /// <summary>Burst-vectorized threat-field batch evaluator usable by analytics & tests.</summary>
        [BurstCompile]
        public struct ThreatGridBurstJob : IJobParallelFor
        {
            public int Columns;
            public int Rows;
            public float2 PitchHalfExtents;
            public float GoalWidth;
            public float TargetGoalY;
            [WriteOnly] public NativeArray<float> OutXg;

            public void Execute(int cellIndex)
            {
                int row = cellIndex / Columns;
                int col = cellIndex - row * Columns;
                float u = (col + 0.5f) / Columns;
                float v = (row + 0.5f) / Rows;
                float2 pos = new float2((u * 2f - 1f) * PitchHalfExtents.x, (v * 2f - 1f) * PitchHalfExtents.y);

                float halfGoal = GoalWidth * 0.5f;
                float2 leftPost = new float2(-halfGoal, TargetGoalY);
                float2 rightPost = new float2(halfGoal, TargetGoalY);
                float2 toL = math.normalizesafe(leftPost - pos, new float2(0f, 1f));
                float2 toR = math.normalizesafe(rightPost - pos, new float2(0f, 1f));
                float angle = math.acos(math.clamp(math.dot(toL, toR), -1f, 1f));
                float dist = math.length(new float2(0f, TargetGoalY) - pos);
                float logit = -2.2f + 2.4f * angle - 0.06f * dist;
                OutXg[cellIndex] = 1f / (1f + math.exp(-logit));
            }
        }

        /// <summary>Evaluates a full pitch threat grid using Burst SIMD jobs.</summary>
        public static float[] EvaluateThreatGridBurst(int columns, int rows, Vector2 pitchHalfExtents, float goalWidth, float targetGoalY)
        {
            int total = columns * rows;
            var outNative = new NativeArray<float>(total, Allocator.TempJob);
            try
            {
                var job = new ThreatGridBurstJob
                {
                    Columns = columns,
                    Rows = rows,
                    PitchHalfExtents = new float2(pitchHalfExtents.x, pitchHalfExtents.y),
                    GoalWidth = goalWidth,
                    TargetGoalY = targetGoalY,
                    OutXg = outNative,
                };
                job.Schedule(total, 32).Complete();
                return outNative.ToArray();
            }
            finally
            {
                outNative.Dispose();
            }
        }

        Agent_EnvController _env;
        Mesh _mesh;
        Material _material;
        NativeArray<float2> _basePositions;
        NativeArray<float4> _baseColors;
        NativeArray<float> _phases;
        NativeArray<Vector3> _verts;
        NativeArray<Color32> _colors;
        int _count;
        float _excitement;
        bool _allocated;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableBurstCrowd || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            BuildCrowd();
            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
            DisposeNative();
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }

        void DisposeNative()
        {
            if (!_allocated) return;
            _allocated = false;
            if (_basePositions.IsCreated) _basePositions.Dispose();
            if (_baseColors.IsCreated) _baseColors.Dispose();
            if (_phases.IsCreated) _phases.Dispose();
            if (_verts.IsCreated) _verts.Dispose();
            if (_colors.IsCreated) _colors.Dispose();
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (winner.HasValue) _excitement = 1f;
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed > 7f) _excitement = Mathf.Max(_excitement, Mathf.Clamp01((speed - 6f) / 10f) * 0.7f);
        }

        void BuildCrowd()
        {
            _count = Mathf.Clamp(_spectatorCount, 32, 600);
            _basePositions = new NativeArray<float2>(_count, Allocator.Persistent);
            _baseColors = new NativeArray<float4>(_count, Allocator.Persistent);
            _phases = new NativeArray<float>(_count, Allocator.Persistent);
            _verts = new NativeArray<Vector3>(_count * 4, Allocator.Persistent);
            _colors = new NativeArray<Color32>(_count * 4, Allocator.Persistent);
            _allocated = true;

            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            float innerX = ext.x + 1.45f;
            float innerY = ext.y + 1.45f;
            Color blue = Agent_Palette.Blue;
            Color red = Agent_Palette.Red;
            var rng = new Unity.Mathematics.Random(20261207u);

            for (int i = 0; i < _count; i++)
            {
                int side = i & 3;
                float u = rng.NextFloat(-1f, 1f);
                float rowDepth = rng.NextFloat(0.15f, 1.35f);
                float2 pos;
                if (side == 0) pos = new float2(u * (innerX + 0.8f), -innerY - rowDepth);       // South (Blue end)
                else if (side == 1) pos = new float2(u * (innerX + 0.8f), innerY + rowDepth);   // North (Red end)
                else if (side == 2) pos = new float2(-innerX - rowDepth, u * (innerY + 0.8f));  // West
                else pos = new float2(innerX + rowDepth, u * (innerY + 0.8f));                  // East

                _basePositions[i] = pos;
                _phases[i] = rng.NextFloat(0f, math.PI * 2f);

                bool blueFan = side == 0 || (side >= 2 && pos.y < 0f);
                Color baseCol = Color.Lerp(new Color(0.28f, 0.32f, 0.38f), blueFan ? blue : red, rng.NextFloat(0.35f, 0.85f));
                _baseColors[i] = new float4(baseCol.r, baseCol.g, baseCol.b, 1f);
            }

            var go = new GameObject("Stadium_BurstCrowd");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sortingOrder = _sortingOrder;
            var shader = Shader.Find("Sprites/Default");
            _material = new Material(shader) { name = "PoSoccer_BurstCrowd_Mat" };
            mr.sharedMaterial = _material;

            _mesh = new Mesh { name = "PoSoccer_BurstCrowd_Mesh" };
            _mesh.MarkDynamic();

            var tris = new int[_count * 6];
            for (int i = 0; i < _count; i++)
            {
                int vi = i * 4;
                int ti = i * 6;
                tris[ti + 0] = vi + 0;
                tris[ti + 1] = vi + 2;
                tris[ti + 2] = vi + 1;
                tris[ti + 3] = vi + 0;
                tris[ti + 4] = vi + 3;
                tris[ti + 5] = vi + 2;
            }
            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(tris, 0, true);
            mf.sharedMesh = _mesh;
        }

        void LateUpdate()
        {
            if (!_allocated || _mesh == null || _env == null) return;
            _excitement = Mathf.Max(0f, _excitement - Time.unscaledDeltaTime * 0.55f);

            Vector2 bp = _env.Ball != null ? _env.Ball.position : Vector2.zero;
            var job = new CrowdAnimateJob
            {
                BasePositions = _basePositions,
                BaseColors = _baseColors,
                Phases = _phases,
                Vertices = _verts,
                Colors = _colors,
                BallPos = new float2(bp.x, bp.y),
                TimeSec = Time.time,
                Excitement = _excitement,
                HalfSize = 0.21f,
            };
            job.Schedule(_count, 32).Complete();

            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.RecalculateBounds();
        }
    }
}
