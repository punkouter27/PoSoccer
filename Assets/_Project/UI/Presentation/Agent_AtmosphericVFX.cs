using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Items 11–16: Bounded Real-Time Shader &amp; Atmospheric VFX Controller.
    ///
    /// Wires all six polish shaders directly into live exhibition matches with zero
    /// Renderer2D full-screen features and automatic Agent_Quality tier shedding:
    ///   - Item 11: Frosted Broadcast Glass canopies over both West-touchline team dugouts;
    ///   - Item 12: Physical Goal-Shockwave &amp; Rocket-Shot Refraction Lens (disabled idle);
    ///   - Item 13: 2D Semi-Lagrangian Fluid Advection &amp; Puddle Wake surface in Wet/Muddy play;
    ///   - Item 14: Animated Turf Dew, Rain Runoff &amp; Frost Micro-Glint sheen;
    ///   - Item 15: Volumetric Floodlight Mist Cones across the 4 stadium corners (1 mesh);
    ///   - Item 16: Bounded Soft-Smoke Pyrotechnic Flares (goals) &amp; Cold-Breath Plumes (Snowy).
    ///
    /// Presentation only. Self-disables in headless, training and eval scenes.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_AtmosphericVFX : MonoBehaviour
    {
        const int FLUID_W = 96;
        const int FLUID_H = 144;
        const int MAX_WAKES = 10;
        const int MAX_SMOKE_QUADS = 96;

        static readonly int ProgressId = Shader.PropertyToID("_Progress");
        static readonly int RingColorId = Shader.PropertyToID("_RingColor");
        static readonly int WeatherModeId = Shader.PropertyToID("_WeatherMode");
        static readonly int WindDirId = Shader.PropertyToID("_WindDir");
        static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        static readonly int DensityId = Shader.PropertyToID("_Density");
        static readonly int BeamColorId = Shader.PropertyToID("_BeamColor");
        static readonly int StampCountId = Shader.PropertyToID("_StampCount");
        static readonly int WakePosVelId = Shader.PropertyToID("_WakePosVel");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        [SerializeField] private bool _enableAtmosphericVfx = true;

        /// <summary>Quality gate for continuous fluid/sheen (shed at Tier 1).</summary>
        public bool FluidAllowed { get; set; } = true;

        /// <summary>Quality gate for volumetric floodlight cones (shed at Tier 2).</summary>
        public bool BeamsAllowed { get; set; } = true;

        Agent_EnvController _env;

        // Item 11: Frosted Glass Dugout Canopies
        Mesh _glassMesh;
        Material _glassMat;
        MeshRenderer _glassRenderer;

        // Item 12: Refraction Lens Ring
        Mesh _lensMesh;
        Material _lensMat;
        MeshRenderer _lensRenderer;
        Transform _lensTransform;
        float _lensTimer = -1f;
        float _lensDuration = 0.68f;

        // Item 13: Semi-Lagrangian Fluid Advection
        RenderTexture _fluidA, _fluidB;
        Material _fluidAdvectMat, _fluidDisplayMat;
        Mesh _fluidMesh;
        MeshRenderer _fluidRenderer;
        readonly Vector4[] _wakes = new Vector4[MAX_WAKES];
        float _nextFluidStep;

        // Item 14: Turf Fluid Sheen
        Material _sheenMat;
        MeshRenderer _sheenRenderer;

        // Item 15: Volumetric Floodlight Mist Cones
        Mesh _beamMesh;
        Material _beamMat;
        MeshRenderer _beamRenderer;
        float _beamGoalPulse;
        Color _beamGoalColor = Color.white;

        // Item 16: Bounded Soft-Smoke Particle System (max 96 quads)
        ParticleSystem _smokePs;
        Material _smokeMat;
        float _breathAccum;

        Vector2 _builtExtents;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableAtmosphericVfx || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            _builtExtents = ext;

            BuildFrostedGlassCanopies(ext);
            BuildRefractionLens();
            BuildFluidAdvection(ext);
            BuildTurfSheen(ext);
            BuildVolumetricBeams(ext);
            BuildSmokeParticles();

            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
            Agent_EnvController.PitchReconfigured += OnPitchReconfigured;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
            Agent_EnvController.PitchReconfigured -= OnPitchReconfigured;

            ReleaseRT(ref _fluidA);
            ReleaseRT(ref _fluidB);
            DestroySafe(_glassMesh); DestroySafe(_glassMat);
            DestroySafe(_lensMesh); DestroySafe(_lensMat);
            DestroySafe(_fluidMesh); DestroySafe(_fluidAdvectMat); DestroySafe(_fluidDisplayMat);
            DestroySafe(_sheenMat);
            DestroySafe(_beamMesh); DestroySafe(_beamMat);
            DestroySafe(_smokeMat);
        }

        static void DestroySafe(Object obj)
        {
            if (obj != null) Destroy(obj);
        }

        static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
            rt = null;
        }

        void OnPitchReconfigured(Transform changed)
        {
            if (_env == null || changed != _env.transform) return;
            _builtExtents = _env.PitchHalfExtents;
            Agent_MeshUtil.UpdatePitchQuad(_fluidMesh, _builtExtents);
            RebuildGlassMesh(_builtExtents);
            RebuildBeamMesh(_builtExtents);
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue || _env == null) return;
            Color teamCol = winner.Value == Agent_Soccer.Team.Blue ? Agent_Palette.Blue : Agent_Palette.Red;
            Vector2 goalPos = _env.GetGoalPosition(winner.Value == Agent_Soccer.Team.Blue
                ? Agent_Soccer.Team.Red
                : Agent_Soccer.Team.Blue);

            TriggerRefractionLens(goalPos, teamCol, 7.5f, 0.72f);
            _beamGoalPulse = 1f;
            _beamGoalColor = teamCol;
            EmitGoalPyroSmoke(winner.Value, teamCol);
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 11.5f) return;
            Vector2 pt = col.contactCount > 0 ? col.GetContact(0).point : (Vector2)transform.position;
            TriggerRefractionLens(pt, new Color(1f, 0.94f, 0.76f, 1f), 3.4f, 0.36f);
        }

        public void TriggerRefractionLens(Vector2 worldPos, Color tint, float radius, float duration)
        {
            if (_lensRenderer == null || _lensTransform == null || _lensMat == null) return;
            _lensTransform.position = new Vector3(worldPos.x, worldPos.y, 0f);
            _lensTransform.localScale = new Vector3(radius * 2f, radius * 2f, 1f);
            _lensMat.SetColor(RingColorId, tint);
            _lensMat.SetFloat(ProgressId, 0f);
            _lensDuration = Mathf.Max(0.15f, duration);
            _lensTimer = 0f;
            _lensRenderer.enabled = true;
        }

        void EmitGoalPyroSmoke(Agent_Soccer.Team winner, Color teamCol)
        {
            if (_smokePs == null || _env == null) return;
            Vector2 ext = _env.PitchHalfExtents;
            Vector2 origin = transform.position;
            float yEdge = winner == Agent_Soccer.Team.Blue ? -ext.y - 1.6f : ext.y + 1.6f;
            Vector2 wind = Agent_WeatherVFX.WindVelocity;

            for (int i = 0; i < 18; i++)
            {
                float xOff = Mathf.Lerp(-ext.x * 0.75f, ext.x * 0.75f, i / 17f);
                var ep = new ParticleSystem.EmitParams
                {
                    position = new Vector3(origin.x + xOff, origin.y + yEdge, 0f),
                    velocity = new Vector3(wind.x * 0.55f + (i % 3 - 1) * 0.4f, (winner == Agent_Soccer.Team.Blue ? 1.4f : -1.4f), 0f),
                    startColor = new Color(teamCol.r, teamCol.g, teamCol.b, 0.46f),
                    startSize = 1.65f + (i % 4) * 0.35f,
                    startLifetime = 2.6f,
                };
                _smokePs.Emit(ep, 1);
            }
        }

        void BuildFrostedGlassCanopies(Vector2 ext)
        {
            var shader = Shader.Find("PoSoccer/FrostedGlass");
            if (shader == null) return;
            var go = new GameObject("VFX_FrostedGlassCanopies");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _glassRenderer = go.AddComponent<MeshRenderer>();
            _glassRenderer.sortingOrder = -13;
            _glassMat = new Material(shader) { name = "PoSoccer_FrostedGlass_Mat" };
            _glassRenderer.sharedMaterial = _glassMat;
            _glassMesh = new Mesh { name = "PoSoccer_FrostedGlass_Mesh" };
            mf.sharedMesh = _glassMesh;
            RebuildGlassMesh(ext);
        }

        void RebuildGlassMesh(Vector2 ext)
        {
            if (_glassMesh == null) return;
            float dx = -ext.x - 1.05f;
            float w = 0.62f;
            float h = 2.35f;
            float yBlue = -ext.y * 0.35f;
            float yRed = ext.y * 0.35f;

            var verts = new Vector3[8];
            var uvs = new Vector2[8];
            var tris = new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };

            Agent_MeshUtil.WriteRect(verts, uvs, 0, dx, yBlue, w, h);
            Agent_MeshUtil.WriteRect(verts, uvs, 4, dx, yRed, w, h);

            _glassMesh.Clear();
            _glassMesh.vertices = verts;
            _glassMesh.uv = uvs;
            _glassMesh.triangles = tris;
            _glassMesh.RecalculateBounds();
        }

        void BuildRefractionLens()
        {
            var shader = Shader.Find("PoSoccer/RefractionLens");
            if (shader == null) return;
            var go = new GameObject("VFX_RefractionLens");
            go.transform.SetParent(transform, false);
            _lensTransform = go.transform;
            var mf = go.AddComponent<MeshFilter>();
            _lensRenderer = go.AddComponent<MeshRenderer>();
            _lensRenderer.sortingOrder = 21;
            _lensRenderer.enabled = false; // Zero draw calls when idle.
            _lensMat = new Material(shader) { name = "PoSoccer_RefractionLens_Mat" };
            _lensRenderer.sharedMaterial = _lensMat;
            _lensMesh = Agent_MeshUtil.BuildUnitQuad("PoSoccer_RefractionLens_Mesh");
            mf.sharedMesh = _lensMesh;
        }

        void BuildFluidAdvection(Vector2 ext)
        {
            var advShader = Shader.Find("PoSoccer/FluidAdvect");
            var dispShader = Shader.Find("Sprites/Default");
            if (advShader == null || dispShader == null) return;

            _fluidA = new RenderTexture(FLUID_W, FLUID_H, 0, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            _fluidB = new RenderTexture(FLUID_W, FLUID_H, 0, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            _fluidA.Create();
            _fluidB.Create();
            ClearFluid();

            _fluidAdvectMat = new Material(advShader) { name = "PoSoccer_FluidAdvect_Step" };
            _fluidDisplayMat = new Material(dispShader) { name = "PoSoccer_FluidAdvect_Display" };
            _fluidDisplayMat.color = new Color(0.65f, 0.86f, 1f, 0.65f);
            _fluidDisplayMat.SetTexture(MainTexId, _fluidA);

            var go = new GameObject("VFX_FluidAdvectSurface");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _fluidRenderer = go.AddComponent<MeshRenderer>();
            _fluidRenderer.sortingOrder = -1;
            _fluidRenderer.sharedMaterial = _fluidDisplayMat;
            _fluidMesh = new Mesh { name = "PoSoccer_FluidAdvect_Mesh" };
            mf.sharedMesh = _fluidMesh;
            Agent_MeshUtil.UpdatePitchQuad(_fluidMesh, ext);
        }

        void ClearFluid()
        {
            var prev = RenderTexture.active;
            Color neutral = new Color(0.5f, 0.5f, 0f, 0f);
            RenderTexture.active = _fluidA; GL.Clear(false, true, neutral);
            RenderTexture.active = _fluidB; GL.Clear(false, true, neutral);
            RenderTexture.active = prev;
        }

        void BuildTurfSheen(Vector2 ext)
        {
            var shader = Shader.Find("PoSoccer/TurfFluidSheen");
            if (shader == null || _fluidMesh == null) return;
            var go = new GameObject("VFX_TurfFluidSheen");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _sheenRenderer = go.AddComponent<MeshRenderer>();
            _sheenRenderer.sortingOrder = 0;
            _sheenMat = new Material(shader) { name = "PoSoccer_TurfFluidSheen_Mat" };
            _sheenRenderer.sharedMaterial = _sheenMat;
            mf.sharedMesh = _fluidMesh;
        }

        void BuildVolumetricBeams(Vector2 ext)
        {
            var shader = Shader.Find("PoSoccer/VolumetricBeam");
            if (shader == null) return;
            var go = new GameObject("VFX_VolumetricBeams");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _beamRenderer = go.AddComponent<MeshRenderer>();
            _beamRenderer.sortingOrder = 19;
            _beamMat = new Material(shader) { name = "PoSoccer_VolumetricBeam_Mat" };
            _beamRenderer.sharedMaterial = _beamMat;
            _beamMesh = new Mesh { name = "PoSoccer_VolumetricBeam_Mesh" };
            mf.sharedMesh = _beamMesh;
            RebuildBeamMesh(ext);
        }

        void RebuildBeamMesh(Vector2 ext)
        {
            if (_beamMesh == null) return;
            Vector2[] corners =
            {
                new Vector2(-ext.x - 1.8f, -ext.y - 1.8f),
                new Vector2(ext.x + 1.8f, -ext.y - 1.8f),
                new Vector2(-ext.x - 1.8f, ext.y + 1.8f),
                new Vector2(ext.x + 1.8f, ext.y + 1.8f),
            };

            var verts = new Vector3[16];
            var uvs = new Vector2[16];
            var cols = new Color[16];
            var tris = new int[24];
            float beamLen = Mathf.Max(ext.x, ext.y) * 0.95f;

            for (int i = 0; i < 4; i++)
            {
                Vector2 c = corners[i];
                Vector2 dir = (-c).normalized;
                Vector2 right = new Vector2(-dir.y, dir.x);
                Vector2 tip = c + dir * beamLen;

                int vi = i * 4;
                verts[vi + 0] = c - right * 0.65f;
                verts[vi + 1] = c + right * 0.65f;
                verts[vi + 2] = tip + right * 5.2f;
                verts[vi + 3] = tip - right * 5.2f;

                uvs[vi + 0] = new Vector2(0f, 0f);
                uvs[vi + 1] = new Vector2(1f, 0f);
                uvs[vi + 2] = new Vector2(1f, 1f);
                uvs[vi + 3] = new Vector2(0f, 1f);

                cols[vi + 0] = cols[vi + 1] = cols[vi + 2] = cols[vi + 3] = Color.white;

                int ti = i * 6;
                tris[ti + 0] = vi + 0; tris[ti + 1] = vi + 2; tris[ti + 2] = vi + 1;
                tris[ti + 3] = vi + 0; tris[ti + 4] = vi + 3; tris[ti + 5] = vi + 2;
            }

            _beamMesh.Clear();
            _beamMesh.vertices = verts;
            _beamMesh.uv = uvs;
            _beamMesh.colors = cols;
            _beamMesh.triangles = tris;
            _beamMesh.RecalculateBounds();
        }

        void BuildSmokeParticles()
        {
            var shader = Shader.Find("PoSoccer/SmokePuff");
            if (shader == null) return;
            var go = new GameObject("VFX_SmokePlumes");
            go.transform.SetParent(transform, false);
            _smokePs = go.AddComponent<ParticleSystem>();
            _smokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = _smokePs.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = MAX_SMOKE_QUADS;

            var emission = _smokePs.emission;
            emission.enabled = false;

            var sol = _smokePs.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.45f), new Keyframe(1f, 1.85f)));

            var col = _smokePs.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.85f, 0.18f), new GradientAlphaKey(0f, 1f) });
            col.color = grad;

            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.sortingOrder = 20;
            _smokeMat = new Material(shader) { name = "PoSoccer_SmokePuff_Mat" };
            rend.sharedMaterial = _smokeMat;
        }

        void LateUpdate()
        {
            if (_env == null) return;
            Agent_Weather.Condition cond = Agent_Weather.CurrentCondition;

            // 1. Refraction Lens pulse (Item 12)
            if (_lensTimer >= 0f && _lensRenderer != null && _lensMat != null)
            {
                _lensTimer += Time.unscaledDeltaTime;
                float p = _lensTimer / _lensDuration;
                if (p >= 1f)
                {
                    _lensTimer = -1f;
                    _lensRenderer.enabled = false;
                }
                else
                {
                    _lensMat.SetFloat(ProgressId, p);
                }
            }

            // 2. Semi-Lagrangian Fluid Advection (Item 13) — active in Wet & Muddy conditions.
            bool fluidActive = FluidAllowed && (cond == Agent_Weather.Condition.Wet || cond == Agent_Weather.Condition.Muddy);
            if (_fluidRenderer != null) _fluidRenderer.enabled = fluidActive;
            if (fluidActive && Time.time >= _nextFluidStep && _fluidAdvectMat != null && _fluidA != null && _fluidB != null)
            {
                _nextFluidStep = Time.time + (1f / 30f);
                StepFluidSimulation();
            }

            // 3. Turf Dew / Frost Sheen (Item 14)
            bool sheenActive = FluidAllowed && cond != Agent_Weather.Condition.Dry;
            if (_sheenRenderer != null) _sheenRenderer.enabled = sheenActive;
            if (sheenActive && _sheenMat != null)
            {
                Vector2 wind = Agent_WeatherVFX.WindVelocity;
                _sheenMat.SetFloat(WeatherModeId, (float)cond);
                _sheenMat.SetVector(WindDirId, new Vector4(wind.x, wind.y, 0f, 0f));
                _sheenMat.SetFloat(IntensityId, cond == Agent_Weather.Condition.Snowy ? 0.55f : 0.38f);
            }

            // 4. Volumetric Floodlight Mist Cones (Item 15)
            if (_beamRenderer != null) _beamRenderer.enabled = BeamsAllowed;
            if (BeamsAllowed && _beamMat != null)
            {
                if (_beamGoalPulse > 0f) _beamGoalPulse = Mathf.Max(0f, _beamGoalPulse - Time.unscaledDeltaTime * 0.9f);
                float baseDensity = cond == Agent_Weather.Condition.Wet ? 0.28f
                    : cond == Agent_Weather.Condition.Snowy ? 0.30f : 0.14f;
                _beamMat.SetFloat(DensityId, baseDensity + _beamGoalPulse * 0.22f);
                _beamMat.SetColor(BeamColorId, Color.Lerp(new Color(0.86f, 0.94f, 1f, 1f), _beamGoalColor, _beamGoalPulse * 0.7f));
            }

            // 5. Cold-breath vapor plumes in Snowy weather (Item 16)
            if (cond == Agent_Weather.Condition.Snowy && _smokePs != null && FluidAllowed)
            {
                _breathAccum += Time.deltaTime;
                if (_breathAccum >= 0.45f)
                {
                    _breathAccum = 0f;
                    for (int i = 0; i < _env.agents.Count; i++)
                    {
                        var agent = _env.agents[i];
                        if (agent == null || !agent.IsBoosting) continue;
                        Vector3 p = agent.transform.position + agent.transform.up * 0.42f;
                        var ep = new ParticleSystem.EmitParams
                        {
                            position = p,
                            velocity = agent.transform.up * 0.8f + (Vector3)Agent_WeatherVFX.WindVelocity * 0.25f,
                            startColor = new Color(0.92f, 0.96f, 1f, 0.32f),
                            startSize = 0.32f,
                            startLifetime = 0.85f,
                        };
                        _smokePs.Emit(ep, 1);
                    }
                }
            }
        }

        void StepFluidSimulation()
        {
            Vector2 ext = _env.PitchHalfExtents;
            Vector2 origin = transform.position;
            float invW = 0.5f / Mathf.Max(1f, ext.x);
            float invH = 0.5f / Mathf.Max(1f, ext.y);
            int count = 0;

            if (_env.Ball != null && _env.Ball.linearVelocity.sqrMagnitude > 1f)
            {
                Vector2 bp = _env.Ball.position - origin;
                Vector2 bv = Vector2.ClampMagnitude(_env.Ball.linearVelocity / 12f, 1f);
                _wakes[count++] = new Vector4(bp.x * invW + 0.5f, bp.y * invH + 0.5f, bv.x, bv.y);
            }

            for (int i = 0; i < _env.agents.Count && count < MAX_WAKES; i++)
            {
                var a = _env.agents[i];
                if (a == null || a.Body == null || a.Body.linearVelocity.sqrMagnitude < 1.5f) continue;
                Vector2 ap = (Vector2)a.transform.position - origin;
                Vector2 av = Vector2.ClampMagnitude(a.Body.linearVelocity / 9f, 1f);
                _wakes[count++] = new Vector4(ap.x * invW + 0.5f, ap.y * invH + 0.5f, av.x, av.y);
            }

            _fluidAdvectMat.SetFloat(StampCountId, count);
            _fluidAdvectMat.SetVectorArray(WakePosVelId, _wakes);
            Graphics.Blit(_fluidA, _fluidB, _fluidAdvectMat);
            var tmp = _fluidA;
            _fluidA = _fluidB;
            _fluidB = tmp;
            _fluidDisplayMat.SetTexture(MainTexId, _fluidA);
        }
    }
}
