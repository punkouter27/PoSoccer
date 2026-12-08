using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 6: Interactive GPU Turf-Wear, Puddle & Snow-Track Heightfield.
    ///
    /// Runs a ping-pong RenderTexture simulation on the GPU with zero CPU pixel uploads
    /// or readbacks: carves snow trenches in Snowy weather, expanding puddle rings in
    /// Wet weather, and persistent muddy boot tracks in Dry/Muddy matches.
    ///
    /// Sheds gracefully at Agent_Quality Tier 1 alongside ground wear.
    /// Presentation only. Self-disables in headless, training and eval runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_TurfSimGPU : MonoBehaviour
    {
        const int SIM_W = 128;
        const int SIM_H = 192;
        const int MAX_STAMPS = 10;

        static readonly int DecayId = Shader.PropertyToID("_Decay");
        static readonly int StampCountId = Shader.PropertyToID("_StampCount");
        static readonly int WeatherModeId = Shader.PropertyToID("_WeatherMode");
        static readonly int StampsId = Shader.PropertyToID("_Stamps");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        [SerializeField] private int _sortingOrder = -2;
        [SerializeField] private float _simHz = 30f;
        [SerializeField] private bool _enableTurfSim = true;

        /// <summary>Quality gate controlled by Agent_Quality (shed at Tier 1).</summary>
        public bool Allowed { get; set; } = true;

        /// <summary>Active GPU ping-pong RenderTexture (for tests/inspection).</summary>
        public RenderTexture ActiveBuffer => _front;

        Agent_EnvController _env;
        RenderTexture _front, _back;
        Material _simMat, _displayMat;
        Mesh _mesh;
        MeshRenderer _renderer;
        readonly Vector4[] _stamps = new Vector4[MAX_STAMPS];
        float _nextStepAt;
        Vector2 _builtExtents;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableTurfSim || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            var simShader = Shader.Find("PoSoccer/TurfSim");
            var displayShader = Shader.Find("Sprites/Default");
            if (simShader == null || displayShader == null)
            {
                enabled = false;
                return;
            }

            _front = CreateBuffer("PoSoccer_TurfSimA");
            _back = CreateBuffer("PoSoccer_TurfSimB");
            ClearBuffers();

            _simMat = new Material(simShader) { name = "PoSoccer_TurfSim_Step" };
            _displayMat = new Material(displayShader) { name = "PoSoccer_TurfSim_Display" };
            _displayMat.SetTexture(MainTexId, _front);

            var go = new GameObject("Pitch_TurfSimGPU");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sortingOrder = _sortingOrder;
            _renderer.sharedMaterial = _displayMat;
            _mesh = new Mesh { name = "PoSoccer_TurfSim_Mesh" };
            mf.sharedMesh = _mesh;
            UpdateQuadSize();

            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
        }

        void OnDestroy()
        {
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;
            ReleaseRT(ref _front);
            ReleaseRT(ref _back);
            if (_simMat != null) Destroy(_simMat);
            if (_displayMat != null) Destroy(_displayMat);
            if (_mesh != null) Destroy(_mesh);
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env != null && changed == _env.transform && _mesh != null) UpdateQuadSize();
        }

        static RenderTexture CreateBuffer(string rtName)
        {
            var rt = new RenderTexture(SIM_W, SIM_H, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = rtName,
            };
            rt.Create();
            return rt;
        }

        static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
            rt = null;
        }

        void ClearBuffers()
        {
            var prev = RenderTexture.active;
            RenderTexture.active = _front;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = _back;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
        }

        void UpdateQuadSize()
        {
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            _builtExtents = ext;
            Agent_MeshUtil.UpdatePitchQuad(_mesh, ext);
        }

        void LateUpdate()
        {
            if (_renderer == null || _simMat == null || _env == null || _front == null || _back == null) return;
            if (_renderer.enabled != Allowed) _renderer.enabled = Allowed;
            if (!Allowed) return;

            if (Time.time < _nextStepAt) return;
            _nextStepAt = Time.time + (1f / Mathf.Max(5f, _simHz));

            Vector2 ext = _env.PitchHalfExtents;
            if ((ext - _builtExtents).sqrMagnitude > 0.01f) UpdateQuadSize();

            Vector2 origin = transform.position;
            float invW = 0.5f / Mathf.Max(1f, ext.x);
            float invH = 0.5f / Mathf.Max(1f, ext.y);
            int count = 0;

            if (_env.Ball != null && _env.Ball.linearVelocity.sqrMagnitude > 1.5f)
            {
                Vector2 bp = _env.Ball.position - origin;
                float u = bp.x * invW + 0.5f;
                float v = bp.y * invH + 0.5f;
                float intensity = Mathf.Clamp01(_env.Ball.linearVelocity.magnitude / 14f) * 0.55f;
                _stamps[count++] = new Vector4(u, v, 0.018f, intensity);
            }

            for (int i = 0; i < _env.agents.Count && count < MAX_STAMPS; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                float activity = Mathf.Clamp01(agent.LateralSlipSpeed / 3.5f + (agent.IsBoosting ? 0.45f : 0.15f));
                if (activity < 0.18f) continue;

                Vector2 ap = (Vector2)agent.transform.position - origin;
                float u = ap.x * invW + 0.5f;
                float v = ap.y * invH + 0.5f;
                _stamps[count++] = new Vector4(u, v, 0.032f, activity);
            }

            Agent_Weather.Condition cond = Agent_Weather.CurrentCondition;
            _simMat.SetFloat(DecayId, cond == Agent_Weather.Condition.Snowy ? 0.999f : 0.9965f);
            _simMat.SetFloat(StampCountId, count);
            _simMat.SetFloat(WeatherModeId, (float)cond);
            _simMat.SetVectorArray(StampsId, _stamps);

            Graphics.Blit(_front, _back, _simMat);
            var tmp = _front;
            _front = _back;
            _back = tmp;

            Color tint = cond switch
            {
                Agent_Weather.Condition.Wet => new Color(0.55f, 0.78f, 0.98f, 0.85f),
                Agent_Weather.Condition.Muddy => new Color(0.32f, 0.23f, 0.14f, 0.90f),
                Agent_Weather.Condition.Snowy => new Color(0.70f, 0.82f, 0.94f, 0.88f),
                _ => new Color(0.28f, 0.24f, 0.15f, 0.75f),
            };
            _displayMat.SetColor(ColorId, tint);
            _displayMat.SetTexture(MainTexId, _front);
        }
    }
}
