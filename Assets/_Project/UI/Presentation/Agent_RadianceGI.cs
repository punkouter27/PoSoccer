using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 1: 2D Radiance Cascades / Multi-Light Stadium GI (Lumen Lite / MegaLights
    /// equivalent for Unity 6 2D URP).
    ///
    /// Computes soft multi-bounce 2D irradiance from up to 16 simultaneous emitters
    /// (4 floodlight towers with animated cookie shafts, 2 goal-mouth bounce emitters,
    /// ball emissive highlight, and up to 9 active players) in a single additive mesh
    /// pass without using ShadowCaster2D or broken 2D full-screen renderer features.
    ///
    /// Presentation only. Self-disables in headless/training/eval runs and integrates
    /// with Agent_Quality and Agent_Overlays.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    [DefaultExecutionOrder(-30)]
    public sealed class Agent_RadianceGI : MonoBehaviour
    {
        const int MAX_LIGHTS = 16;
        const string SHADER_NAME = "PoSoccer/RadianceGI";

        static readonly int LightCountId = Shader.PropertyToID("_LightCount");
        static readonly int LightPosRadId = Shader.PropertyToID("_LightPosRad");
        static readonly int LightColorIntId = Shader.PropertyToID("_LightColorInt");
        static readonly int PitchBoundsId = Shader.PropertyToID("_PitchBounds");
        static readonly int IntensityId = Shader.PropertyToID("_Intensity");

        [Range(0f, 1.5f)] [SerializeField] private float _intensity = 0.52f;
        [SerializeField] private int _sortingOrder = 1;
        [SerializeField] private bool _enableRadianceGI = true;

        /// <summary>Global toggle shared with Agent_Overlays.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>Quality gate written by Agent_Quality (shed at tier 2 with bloom/follow spot).</summary>
        public bool Allowed { get; set; } = true;

        /// <summary>Number of active emitters uploaded on the most recent frame (for tests/telemetry).</summary>
        public int ActiveLightCount { get; private set; }

        Agent_EnvController _env;
        Mesh _mesh;
        Material _material;
        MeshRenderer _renderer;
        readonly Vector4[] _posRad = new Vector4[MAX_LIGHTS];
        readonly Vector4[] _colorInt = new Vector4[MAX_LIGHTS];
        float _goalPulse;
        Color _goalPulseColor = Color.white;
        Vector2 _builtExtents;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableRadianceGI || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            var shader = Shader.Find(SHADER_NAME);
            if (shader == null)
            {
                enabled = false;
                return;
            }

            BuildQuad(shader);
            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env != null && changed == _env.transform && _mesh != null) UpdateQuadSize();
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue) return;
            _goalPulse = 1f;
            _goalPulseColor = winner.Value == Agent_Soccer.Team.Blue ? Agent_Palette.Blue : Agent_Palette.Red;
        }

        void BuildQuad(Shader shader)
        {
            var go = new GameObject("Stadium_RadianceGI");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sortingOrder = _sortingOrder;
            _material = new Material(shader) { name = "PoSoccer_RadianceGI_Mat" };
            _renderer.sharedMaterial = _material;
            _mesh = new Mesh { name = "PoSoccer_RadianceGI_Mesh" };
            mf.sharedMesh = _mesh;
            UpdateQuadSize();
        }

        void UpdateQuadSize()
        {
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            _builtExtents = ext;
            Agent_MeshUtil.UpdatePitchQuad(_mesh, ext, 3.5f);
        }

        void LateUpdate()
        {
            if (_renderer == null || _material == null || _env == null) return;

            bool active = Enabled && Allowed;
            if (_renderer.enabled != active) _renderer.enabled = active;
            if (!active) return;

            Vector2 ext = _env.PitchHalfExtents;
            if ((ext - _builtExtents).sqrMagnitude > 0.01f) UpdateQuadSize();

            if (_goalPulse > 0f) _goalPulse = Mathf.Max(0f, _goalPulse - Time.unscaledDeltaTime * 1.15f);

            int idx = 0;
            Vector3 origin = transform.position;

            // 0..3: Four corner floodlight towers with soft cookie shaft modulation.
            Color floodCol = Color.Lerp(new Color(0.95f, 0.97f, 1f), _goalPulseColor, _goalPulse * 0.55f);
            float floodInt = 0.24f + _goalPulse * 0.22f;
            float floodRad = Mathf.Max(ext.x, ext.y) * 1.25f;
            PushLight(ref idx, origin.x - ext.x - 1.2f, origin.y - ext.y - 1.2f, floodRad, 0.25f, floodCol, floodInt);
            PushLight(ref idx, origin.x + ext.x + 1.2f, origin.y - ext.y - 1.2f, floodRad, 0.25f, floodCol, floodInt);
            PushLight(ref idx, origin.x - ext.x - 1.2f, origin.y + ext.y + 1.2f, floodRad, 0.25f, floodCol, floodInt);
            PushLight(ref idx, origin.x + ext.x + 1.2f, origin.y + ext.y + 1.2f, floodRad, 0.25f, floodCol, floodInt);

            // 4..5: Blue & Red goal-mouth indirect bounce lights.
            float goalRad = Mathf.Max(4.5f, _env.CurrentGoalWidth * 1.35f);
            PushLight(ref idx, origin.x, origin.y - ext.y, goalRad, 0.45f, Agent_Palette.Blue, 0.34f);
            PushLight(ref idx, origin.x, origin.y + ext.y, goalRad, 0.45f, Agent_Palette.Red, 0.34f);

            // 6: Ball emissive spotlight + speed halo.
            if (_env.Ball != null)
            {
                Vector2 bp = _env.Ball.position;
                float speedBoost = Mathf.Clamp01(_env.Ball.linearVelocity.magnitude / 14f);
                PushLight(ref idx, bp.x, bp.y, 2.8f + speedBoost * 1.8f, 0.7f,
                    new Color(1f, 0.96f, 0.82f), 0.32f + speedBoost * 0.28f);
            }

            // 7..15: Active player rim bounce emitters.
            for (int i = 0; i < _env.agents.Count && idx < MAX_LIGHTS; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                Vector3 ap = agent.transform.position;
                Color teamCol = agent.team == Agent_Soccer.Team.Blue ? Agent_Palette.Blue : Agent_Palette.Red;
                float boost = agent.IsBoosting ? 0.26f : 0.14f;
                PushLight(ref idx, ap.x, ap.y, 2.2f, 0.55f, teamCol, boost);
            }

            ActiveLightCount = idx;
            _material.SetFloat(LightCountId, idx);
            _material.SetVectorArray(LightPosRadId, _posRad);
            _material.SetVectorArray(LightColorIntId, _colorInt);
            _material.SetVector(PitchBoundsId, new Vector4(ext.x, ext.y, Time.time, _goalPulse));
            _material.SetFloat(IntensityId, _intensity);
        }

        void PushLight(ref int idx, float x, float y, float radius, float sharpness, Color color, float intensity)
        {
            if (idx >= MAX_LIGHTS) return;
            _posRad[idx] = new Vector4(x, y, radius, sharpness);
            _colorInt[idx] = new Vector4(color.r, color.g, color.b, intensity);
            idx++;
        }
    }
}
