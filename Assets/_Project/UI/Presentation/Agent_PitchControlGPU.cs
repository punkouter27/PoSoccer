using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 5: GPU Pitch-Control & Voronoi Space Dominance Field.
    ///
    /// Computes traction-weighted Spearman Pitch Control and Voronoi pressing borders
    /// directly on the GPU: uses PoSoccer_PitchControl.compute when ComputeShaders are
    /// supported (Desktop/Vulkan) and transparently runs the matching WebGL2 fragment
    /// shader (PoSoccer/PitchControl) on WebGL/mobile GPUs.
    ///
    /// Registers a single-key overlay toggle ("pitchctrl") in Agent_Overlays.
    /// Presentation only. Self-disables in headless, training and eval runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_PitchControlGPU : MonoBehaviour
    {
        const int MAX_AGENTS = 16;
        const int TEX_W = 96;
        const int TEX_H = 144;

        static readonly int AgentCountId = Shader.PropertyToID("_AgentCount");
        static readonly int AgentPosVelId = Shader.PropertyToID("_AgentPosVel");
        static readonly int AgentMetaId = Shader.PropertyToID("_AgentMeta");
        static readonly int BlueColorId = Shader.PropertyToID("_BlueColor");
        static readonly int RedColorId = Shader.PropertyToID("_RedColor");
        static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        static readonly int PitchBoundsId = Shader.PropertyToID("_PitchBounds");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        [Range(0.1f, 0.8f)] [SerializeField] private float _opacity = 0.36f;
        [SerializeField] private int _sortingOrder = 12;
        [SerializeField] private ComputeShader _computeShader;

        /// <summary>Overlay visibility flag controlled by Agent_Overlays.</summary>
        public static bool Visible { get; set; }

        /// <summary>True when actively dispatching the HLSL ComputeShader path.</summary>
        public bool UsingComputePath => _useCompute;

        Agent_EnvController _env;
        Mesh _mesh;
        MeshRenderer _renderer;
        Material _material;
        RenderTexture _computeTex;
        int _kernel = -1;
        bool _useCompute;
        Vector2 _builtExtents;

        readonly Vector4[] _posVel = new Vector4[MAX_AGENTS];
        readonly Vector4[] _meta = new Vector4[MAX_AGENTS];

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _useCompute = _computeShader != null
                && SystemInfo.supportsComputeShaders
                && Application.platform != RuntimePlatform.WebGLPlayer;

            if (_useCompute)
            {
                _kernel = _computeShader.FindKernel("CSMain");
                _computeTex = new RenderTexture(TEX_W, TEX_H, 0, RenderTextureFormat.ARGB32)
                {
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "PoSoccer_PitchControlRT",
                };
                _computeTex.Create();
            }

            BuildOverlayQuad();
            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
        }

        void OnDestroy()
        {
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;
            if (_computeTex != null)
            {
                _computeTex.Release();
                Destroy(_computeTex);
            }
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env != null && changed == _env.transform && _mesh != null) UpdateQuadSize();
        }

        void BuildOverlayQuad()
        {
            var go = new GameObject("Overlay_PitchControlGPU");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sortingOrder = _sortingOrder;

            Shader shader = _useCompute
                ? Shader.Find("Sprites/Default")
                : Shader.Find("PoSoccer/PitchControl");
            if (shader == null)
            {
                enabled = false;
                return;
            }

            _material = new Material(shader) { name = "PoSoccer_PitchControl_Mat" };
            if (_useCompute) _material.SetTexture(MainTexId, _computeTex);
            _renderer.sharedMaterial = _material;
            _renderer.enabled = Visible;

            _mesh = new Mesh { name = "PoSoccer_PitchControl_Mesh" };
            mf.sharedMesh = _mesh;
            UpdateQuadSize();
        }

        void UpdateQuadSize()
        {
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            _builtExtents = ext;
            Agent_MeshUtil.UpdatePitchQuad(_mesh, ext);
        }

        void LateUpdate()
        {
            if (_renderer == null || _material == null || _env == null) return;
            if (_renderer.enabled != Visible) _renderer.enabled = Visible;
            if (!Visible) return;

            Vector2 ext = _env.PitchHalfExtents;
            if ((ext - _builtExtents).sqrMagnitude > 0.01f) UpdateQuadSize();

            int count = 0;
            for (int i = 0; i < _env.agents.Count && count < MAX_AGENTS; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                Vector2 pos = agent.transform.position;
                Vector2 vel = agent.Body != null ? agent.Body.linearVelocity : Vector2.zero;
                float stam = agent.Stamina != null ? agent.Stamina.Ratio : 1f;
                float teamSign = agent.team == Agent_Soccer.Team.Blue ? 1f : -1f;

                _posVel[count] = new Vector4(pos.x, pos.y, vel.x, vel.y);
                _meta[count] = new Vector4(teamSign, 8.5f, stam, 0f);
                count++;
            }

            if (_useCompute && _computeShader != null && _computeTex != null)
            {
                Vector3 origin = transform.position;
                _computeShader.SetTexture(_kernel, "_Result", _computeTex);
                _computeShader.SetVector(PitchBoundsId, new Vector4(origin.x, origin.y, ext.x, ext.y));
                _computeShader.SetVector(BlueColorId, Agent_Palette.Blue);
                _computeShader.SetVector(RedColorId, Agent_Palette.Red);
                _computeShader.SetInt(AgentCountId, count);
                _computeShader.SetVectorArray(AgentPosVelId, _posVel);
                _computeShader.SetVectorArray(AgentMetaId, _meta);
                _computeShader.SetFloat(OpacityId, _opacity);
                _computeShader.SetInt("_TexWidth", TEX_W);
                _computeShader.SetInt("_TexHeight", TEX_H);
                _computeShader.Dispatch(_kernel, (TEX_W + 7) / 8, (TEX_H + 7) / 8, 1);
            }
            else
            {
                _material.SetFloat(AgentCountId, count);
                _material.SetVectorArray(AgentPosVelId, _posVel);
                _material.SetVectorArray(AgentMetaId, _meta);
                _material.SetColor(BlueColorId, Agent_Palette.Blue);
                _material.SetColor(RedColorId, Agent_Palette.Red);
                _material.SetFloat(OpacityId, _opacity);
            }
        }
    }
}
