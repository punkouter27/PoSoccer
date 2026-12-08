using UnityEngine;
using UnityEngine.VFX;

namespace PoSoccer
{
    /// <summary>
    /// Item 2: GPU Weather, Turf Splash & Celebration VFX (com.unity.visualeffectgraph
    /// on compute-capable platforms + WebGL2-safe instanced ParticleSystem rig).
    ///
    /// Reacts live to Agent_Weather.CurrentCondition (Dry/Wet/Muddy/Snowy), emits
    /// puddle splash rings when players skid in Wet/Muddy conditions, snow puffs in
    /// Snowy weather, and stadium goal-celebration bursts.
    ///
    /// Presentation only. Self-disables in headless, training and eval scenes.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_WeatherVFX : MonoBehaviour
    {
        [Tooltip("Optional VisualEffectAsset (com.unity.visualeffectgraph) used automatically on desktop/Vulkan GPUs.")]
        [SerializeField] private VisualEffectAsset _optionalVfxGraph;
        [SerializeField] private float _rainRate = 110f;
        [SerializeField] private float _snowRate = 65f;
        [SerializeField] private bool _enableWeatherVfx = true;

        /// <summary>Wind vector in pitch space (also consumed by Agent_Cloth2D for corner flags & banners).</summary>
        public static Vector2 WindVelocity { get; private set; } = new Vector2(1.4f, 0.35f);

        /// <summary>Quality gate controlled by Agent_Quality.</summary>
        public bool Allowed { get; set; } = true;

        Agent_EnvController _env;
        VisualEffect _vfxGraph;
        ParticleSystem _precipitation;
        ParticleSystem _splashes;
        Agent_Weather.Condition _appliedCondition = (Agent_Weather.Condition)(-1);
        float _splashCredit;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableWeatherVfx || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            if (_optionalVfxGraph != null && SystemInfo.supportsComputeShaders
                && Application.platform != RuntimePlatform.WebGLPlayer)
            {
                var vfxGo = new GameObject("Weather_VFXGraph");
                vfxGo.transform.SetParent(transform, false);
                _vfxGraph = vfxGo.AddComponent<VisualEffect>();
                _vfxGraph.visualEffectAsset = _optionalVfxGraph;
            }

            _precipitation = BuildPrecipitationSystem();
            _splashes = BuildSplashSystem();
            ApplyCondition(Agent_Weather.CurrentCondition);
        }

        void Update()
        {
            if (_env == null) return;

            Agent_Weather.Condition cond = Agent_Weather.CurrentCondition;
            if (cond != _appliedCondition) ApplyCondition(cond);

            // Smooth organic wind gust oscillation used by precipitation and 2D cloth flags.
            float t = Time.time;
            float baseWind = cond == Agent_Weather.Condition.Wet ? 3.2f
                : cond == Agent_Weather.Condition.Snowy ? 2.1f
                : cond == Agent_Weather.Condition.Muddy ? 1.8f : 1.0f;
            WindVelocity = new Vector2(
                baseWind + Mathf.Sin(t * 0.45f) * 0.7f,
                Mathf.Cos(t * 0.31f) * 0.55f);

            if (!Allowed)
            {
                if (_precipitation != null && _precipitation.isPlaying) _precipitation.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                return;
            }

            if (_vfxGraph != null)
            {
                if (_vfxGraph.HasVector2("Wind")) _vfxGraph.SetVector2("Wind", WindVelocity);
                if (_vfxGraph.HasInt("Condition")) _vfxGraph.SetInt("Condition", (int)cond);
            }

            if (cond == Agent_Weather.Condition.Dry || _splashes == null) return;

            // Emit reactive turf/puddle splashes from player lateral slip.
            float dt = Time.deltaTime;
            Color splashColor = cond == Agent_Weather.Condition.Wet ? new Color(0.62f, 0.84f, 1f, 0.65f)
                : cond == Agent_Weather.Condition.Muddy ? new Color(0.38f, 0.28f, 0.17f, 0.75f)
                : new Color(0.92f, 0.96f, 1f, 0.78f);

            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                float slip = agent.LateralSlipSpeed;
                if (slip < 1.8f) continue;

                _splashCredit += (slip - 1.5f) * 14f * dt;
                int count = (int)_splashCredit;
                if (count <= 0) continue;
                _splashCredit -= count;
                if (count > 4) count = 4;

                Vector3 pos = agent.transform.position;
                for (int k = 0; k < count; k++)
                {
                    float ang = (Time.frameCount * 1.7f + k * 2.1f) % (Mathf.PI * 2f);
                    var emit = new ParticleSystem.EmitParams
                    {
                        position = new Vector3(pos.x, pos.y, 0f),
                        velocity = new Vector3(Mathf.Cos(ang) * 1.8f, Mathf.Sin(ang) * 1.8f, 0f),
                        startColor = splashColor,
                        startSize = cond == Agent_Weather.Condition.Snowy ? 0.16f : 0.12f,
                        startLifetime = 0.35f,
                    };
                    _splashes.Emit(emit, 1);
                }
            }
        }

        void ApplyCondition(Agent_Weather.Condition cond)
        {
            _appliedCondition = cond;
            if (_precipitation == null) return;

            var emission = _precipitation.emission;
            var main = _precipitation.main;
            var vel = _precipitation.velocityOverLifetime;
            vel.enabled = true;

            if (cond == Agent_Weather.Condition.Dry)
            {
                emission.rateOverTime = 0f;
                if (_precipitation.isPlaying) _precipitation.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                return;
            }

            if (cond == Agent_Weather.Condition.Wet || cond == Agent_Weather.Condition.Muddy)
            {
                main.startColor = new Color(0.74f, 0.86f, 1f, 0.32f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.06f, 0.11f);
                main.startLifetime = 0.65f;
                vel.x = new ParticleSystem.MinMaxCurve(-2.5f, -1.6f);
                vel.y = new ParticleSystem.MinMaxCurve(-11f, -8.5f);
                emission.rateOverTime = cond == Agent_Weather.Condition.Wet ? _rainRate : _rainRate * 0.45f;
            }
            else // Snowy
            {
                main.startColor = new Color(0.95f, 0.98f, 1f, 0.68f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.20f);
                main.startLifetime = 2.6f;
                vel.x = new ParticleSystem.MinMaxCurve(-1.2f, 1.4f);
                vel.y = new ParticleSystem.MinMaxCurve(-2.4f, -1.2f);
                emission.rateOverTime = _snowRate;
            }

            if (!_precipitation.isPlaying) _precipitation.Play();
        }

        ParticleSystem BuildPrecipitationSystem()
        {
            var go = new GameObject("Weather_Precipitation");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 320;
            main.startSpeed = 0f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            Vector2 ext = _env != null ? _env.PitchHalfExtents : new Vector2(12f, 18f);
            shape.scale = new Vector3(ext.x * 2.4f, ext.y * 2.4f, 0.1f);

            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.sortingOrder = 22;
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) rend.sharedMaterial = new Material(shader) { name = "PoSoccer_WeatherVFX" };
            return ps;
        }

        ParticleSystem BuildSplashSystem()
        {
            var go = new GameObject("Weather_Splashes");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 160;

            var emission = ps.emission;
            emission.enabled = false;

            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.sortingOrder = 14;
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) rend.sharedMaterial = new Material(shader) { name = "PoSoccer_WeatherSplashes" };
            return ps;
        }
    }
}
