using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace PoSoccer
{
    /// <summary>
    /// Item 4: Procedural Stadium & Arena PCG Builder (com.unity.splines — Unreal PCG
    /// equivalent for Unity 6 2D URP).
    ///
    /// Builds a parametric closed Spline perimeter around the regulation pitch and
    /// procedurally scatters floodlight towers, dugouts, perimeter ad-board panels,
    /// and themed corner architectural accents according to the active ArenaTheme.
    /// Automatically adapts theme to Agent_Weather.CurrentCondition when AutoBiome is on.
    ///
    /// Presentation only. Self-disables in headless, training and evaluation runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_ArenaPCG : MonoBehaviour
    {
        public enum ArenaTheme
        {
            ClassicStadium = 0,
            CoastalRain = 1,
            AlpineSnow = 2,
            RooftopNeon = 3,
        }

        [SerializeField] private bool _enableArenaPcg = true;
        [SerializeField] private bool _autoBiomeFromWeather = true;
        [SerializeField] private int _stanchionsPerSide = 3;
        [SerializeField] private int _sortingOrder = -15;

        /// <summary>Active procedural arena theme.</summary>
        public static ArenaTheme CurrentTheme { get; set; } = ArenaTheme.ClassicStadium;

        /// <summary>Generated closed perimeter spline container (for tools & tests).</summary>
        public SplineContainer PerimeterSpline => _splineContainer;

        /// <summary>Count of procedurally generated architectural props in the active arena.</summary>
        public int PropCount { get; private set; }

        Agent_EnvController _env;
        SplineContainer _splineContainer;
        Transform _arenaRoot;
        Mesh _propsMesh;
        Material _propsMaterial;
        Agent_Weather.Condition _lastWeather = (Agent_Weather.Condition)(-1);
        ArenaTheme _builtTheme = (ArenaTheme)(-1);

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableArenaPcg || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
            SyncThemeAndBuild();
        }

        void OnDestroy()
        {
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;
            if (_propsMesh != null) Destroy(_propsMesh);
            if (_propsMaterial != null) Destroy(_propsMaterial);
        }

        void Update()
        {
            if (!_autoBiomeFromWeather) return;
            Agent_Weather.Condition w = Agent_Weather.CurrentCondition;
            if (w == _lastWeather) return;
            _lastWeather = w;
            CurrentTheme = ThemeForWeather(w);
            if (CurrentTheme != _builtTheme) SyncThemeAndBuild();
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env != null && changed == _env.transform) SyncThemeAndBuild();
        }

        /// <summary>Maps live weather to an arena theme.</summary>
        public static ArenaTheme ThemeForWeather(Agent_Weather.Condition weather)
        {
            return weather switch
            {
                Agent_Weather.Condition.Wet => ArenaTheme.CoastalRain,
                Agent_Weather.Condition.Snowy => ArenaTheme.AlpineSnow,
                Agent_Weather.Condition.Muddy => ArenaTheme.ClassicStadium,
                _ => CurrentTheme == ArenaTheme.RooftopNeon ? ArenaTheme.RooftopNeon : ArenaTheme.ClassicStadium,
            };
        }

        /// <summary>Cycles to the next procedural arena theme and rebuilds the spline-scattered ring.</summary>
        public void CycleTheme()
        {
            _autoBiomeFromWeather = false;
            CurrentTheme = (ArenaTheme)(((int)CurrentTheme + 1) % 4);
            SyncThemeAndBuild();
        }

        /// <summary>Rebuilds the closed perimeter Unity Spline and scatters arena props in one batched mesh.</summary>
        public void SyncThemeAndBuild()
        {
            if (_env == null) _env = GetComponent<Agent_EnvController>();
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            _builtTheme = CurrentTheme;
            _lastWeather = Agent_Weather.CurrentCondition;

            if (_arenaRoot == null)
            {
                var go = new GameObject("Arena_PCG");
                go.transform.SetParent(transform, false);
                _arenaRoot = go.transform;
                _splineContainer = go.AddComponent<SplineContainer>();
                var mf = go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sortingOrder = _sortingOrder;
                var shader = Shader.Find("Sprites/Default");
                _propsMaterial = new Material(shader) { name = "PoSoccer_ArenaPCG_Mat" };
                mr.sharedMaterial = _propsMaterial;
                _propsMesh = new Mesh { name = "PoSoccer_ArenaPCG_Mesh" };
                mf.sharedMesh = _propsMesh;
            }

            BuildPerimeterSpline(ext + new Vector2(1.45f, 1.45f));
            BuildBatchedProps(ext, CurrentTheme);
        }

        void BuildPerimeterSpline(Vector2 ring)
        {
            Spline spline = _splineContainer.Spline;
            spline.Clear();
            spline.Closed = true;

            float rx = ring.x;
            float ry = ring.y;
            float c = 0.65f;
            spline.Add(new BezierKnot(new float3(-rx, -ry + c, 0f)));
            spline.Add(new BezierKnot(new float3(-rx + c, -ry, 0f)));
            spline.Add(new BezierKnot(new float3(rx - c, -ry, 0f)));
            spline.Add(new BezierKnot(new float3(rx, -ry + c, 0f)));
            spline.Add(new BezierKnot(new float3(rx, ry - c, 0f)));
            spline.Add(new BezierKnot(new float3(rx - c, ry, 0f)));
            spline.Add(new BezierKnot(new float3(-rx + c, ry, 0f)));
            spline.Add(new BezierKnot(new float3(-rx, ry - c, 0f)));
        }

        void BuildBatchedProps(Vector2 ext, ArenaTheme theme)
        {
            Color accent = theme switch
            {
                ArenaTheme.CoastalRain => new Color(0.24f, 0.52f, 0.68f, 0.92f),
                ArenaTheme.AlpineSnow => new Color(0.76f, 0.86f, 0.96f, 0.92f),
                ArenaTheme.RooftopNeon => new Color(0.55f, 0.25f, 0.95f, 0.95f),
                _ => new Color(0.22f, 0.28f, 0.36f, 0.90f),
            };
            Color dugoutCol = Color.Lerp(accent, new Color(0.12f, 0.15f, 0.20f, 1f), 0.55f);

            int sampleCount = Mathf.Max(8, _stanchionsPerSide * 4);
            // sampleCount stanchions + 2 team dugouts + 4 corner broadcast booths.
            int quadCount = sampleCount + 6;
            PropCount = quadCount;

            var verts = new Vector3[quadCount * 4];
            var cols = new Color[quadCount * 4];
            var tris = new int[quadCount * 6];
            int q = 0;

            Spline spline = _splineContainer.Spline;
            for (int i = 0; i < sampleCount; i++)
            {
                float t = (float)i / sampleCount;
                float3 pos = spline.EvaluatePosition(t);
                float3 tan = math.normalizesafe(spline.EvaluateTangent(t), new float3(1f, 0f, 0f));
                Vector2 dir = new Vector2(tan.x, tan.y);
                Vector2 right = new Vector2(-dir.y, dir.x);
                AddQuad(verts, cols, tris, ref q, new Vector2(pos.x, pos.y), dir, right, 0.42f, 0.26f, accent);
            }

            // Two dugouts along the West touchline (Blue south half, Red north half).
            float dugoutX = -ext.x - 1.05f;
            AddQuad(verts, cols, tris, ref q, new Vector2(dugoutX, -ext.y * 0.35f), Vector2.up, Vector2.right, 2.2f, 0.55f,
                Color.Lerp(dugoutCol, Agent_Palette.Blue, 0.35f));
            AddQuad(verts, cols, tris, ref q, new Vector2(dugoutX, ext.y * 0.35f), Vector2.up, Vector2.right, 2.2f, 0.55f,
                Color.Lerp(dugoutCol, Agent_Palette.Red, 0.35f));

            // Four corner floodlight towers outside the spline ring.
            float tx = ext.x + 2.0f;
            float ty = ext.y + 2.0f;
            Color towerCol = theme == ArenaTheme.RooftopNeon
                ? new Color(0.98f, 0.35f, 0.78f, 0.95f)
                : new Color(0.88f, 0.92f, 0.98f, 0.85f);
            AddQuad(verts, cols, tris, ref q, new Vector2(-tx, -ty), Vector2.up, Vector2.right, 0.55f, 0.55f, towerCol);
            AddQuad(verts, cols, tris, ref q, new Vector2(tx, -ty), Vector2.up, Vector2.right, 0.55f, 0.55f, towerCol);
            AddQuad(verts, cols, tris, ref q, new Vector2(-tx, ty), Vector2.up, Vector2.right, 0.55f, 0.55f, towerCol);
            AddQuad(verts, cols, tris, ref q, new Vector2(tx, ty), Vector2.up, Vector2.right, 0.55f, 0.55f, towerCol);

            _propsMesh.Clear();
            _propsMesh.vertices = verts;
            _propsMesh.colors = cols;
            _propsMesh.triangles = tris;
            _propsMesh.RecalculateBounds();
        }

        static void AddQuad(Vector3[] verts, Color[] cols, int[] tris, ref int q,
            Vector2 center, Vector2 fwd, Vector2 right, float length, float width, Color color)
        {
            int vi = q * 4;
            int ti = q * 6;
            Vector2 hf = fwd * (length * 0.5f);
            Vector2 hr = right * (width * 0.5f);

            verts[vi + 0] = center - hf - hr;
            verts[vi + 1] = center + hf - hr;
            verts[vi + 2] = center + hf + hr;
            verts[vi + 3] = center - hf + hr;

            cols[vi + 0] = color;
            cols[vi + 1] = color;
            cols[vi + 2] = color;
            cols[vi + 3] = color;

            tris[ti + 0] = vi + 0;
            tris[ti + 1] = vi + 2;
            tris[ti + 2] = vi + 1;
            tris[ti + 3] = vi + 0;
            tris[ti + 4] = vi + 3;
            tris[ti + 5] = vi + 2;
            q++;
        }
    }
}
