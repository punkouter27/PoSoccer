using System.Threading;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 20: Continuous Pressure-, Stamina- &amp; Volatility-Driven Reactive Foley Bus.
    ///
    /// Continuously synthesizes two low-latency subtle bio-reactive audio cues scaled smoothly
    /// by live simulation state (no step-clicks, zero GC):
    ///   - Exertion Heartbeat Pulse: soft sub-bass double-thump cadence when an active player's
    ///     stamina drops below 35% (rate scales from 1.2 Hz to 2.2 Hz with fatigue &amp; wear);
    ///   - Match Tension Shimmer: continuous harmonic tension bed modulated by Sentis
    ///     Agent_AnalyticsSentis.LiveBlueWinProb closeness and live match pressure.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_ReactiveAudioBus : MonoBehaviour
    {
        [Range(0f, 0.25f)] [SerializeField] private float _busGain = 0.085f;
        [SerializeField] private bool _enableReactiveBus = true;

        /// <summary>Live normalized exertion intensity (0..1) from lowest active player stamina.</summary>
        public float ExertionLevel => _exertionLevel;

        /// <summary>Live normalized match tension intensity (0..1) from win-probability closeness.</summary>
        public float TensionLevel => _tensionLevel;

        sealed class ReactiveDspCarrier : MonoBehaviour
        {
            public Agent_ReactiveAudioBus Owner;
            void OnAudioFilterRead(float[] data, int channels)
            {
                if (Owner != null) Owner.ProcessReactiveBlock(data, channels);
            }
        }

        Agent_EnvController _env;
        Agent_AnalyticsSentis _sentis;
        GameObject _carrierGo;
        AudioSource _source;
        float _exertionLevel;
        float _tensionLevel;
        int _muted;
        int _sampleRate = 48000;
        float _beatPhase;
        float _dronePhase;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableReactiveBus || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _sentis = GetComponent<Agent_AnalyticsSentis>();
            _sampleRate = Mathf.Max(22050, AudioSettings.outputSampleRate);

            _carrierGo = new GameObject("Audio_ReactiveBusCarrier");
            _carrierGo.transform.SetParent(transform, false);
            _source = _carrierGo.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0f;
            _source.clip = AudioClip.Create("PoSoccer_ReactiveCarrier", 1024, 1, _sampleRate, false);
            var dsp = _carrierGo.AddComponent<ReactiveDspCarrier>();
            dsp.Owner = this;
            _source.Play();
        }

        void OnDestroy()
        {
            if (_source != null && _source.clip != null) Destroy(_source.clip);
            if (_carrierGo != null) Destroy(_carrierGo);
        }

        /// <summary>Pure continuous parameter mapper (EditMode testable).</summary>
        public static void ComputeReactiveParams(float minStaminaRatio, float avgWear, float blueWinProb,
            out float exertion, out float tension)
        {
            // Exertion kicks in smoothly below 35% stamina or elevated cumulative wear.
            float lowStam = Mathf.Clamp01((0.35f - Mathf.Clamp01(minStaminaRatio)) / 0.35f);
            exertion = Mathf.Clamp01(lowStam * 0.85f + Mathf.Clamp01(avgWear) * 0.35f);

            // Tension peaks when the match is razor-close (winProb near 0.5).
            float closeness = 1f - Mathf.Clamp01(Mathf.Abs(blueWinProb - 0.5f) * 2f);
            tension = closeness * closeness;
        }

        void Update()
        {
            if (_env == null) return;
            Volatile.Write(ref _muted, Agent_Audio.Muted ? 1 : 0);

            float minStamina = 1f;
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var a = _env.agents[i];
                if (a != null && a.Stamina != null && a.Stamina.Ratio < minStamina) minStamina = a.Stamina.Ratio;
            }

            float wp = _sentis != null ? _sentis.LiveBlueWinProb : 0.5f;
            ComputeReactiveParams(minStamina, Agent_BiomechanicsIK.AverageTeamWear, wp,
                out float targetExertion, out float targetTension);

            _exertionLevel = Mathf.MoveTowards(_exertionLevel, targetExertion, Time.unscaledDeltaTime * 2.5f);
            _tensionLevel = Mathf.MoveTowards(_tensionLevel, targetTension, Time.unscaledDeltaTime * 1.5f);
        }

        void ProcessReactiveBlock(float[] data, int channels)
        {
            if (Volatile.Read(ref _muted) != 0 || channels < 1) return;
            float ex = _exertionLevel;
            float ten = _tensionLevel;
            if (ex < 0.02f && ten < 0.1f) return;

            int frames = data.Length / channels;
            float beatHz = Mathf.Lerp(1.2f, 2.15f, ex);
            float beatStep = beatHz / _sampleRate;
            float droneStep = 2f * Mathf.PI * Mathf.Lerp(62f, 74f, ten) / _sampleRate;

            for (int i = 0; i < frames; i++)
            {
                _beatPhase += beatStep;
                if (_beatPhase >= 1f) _beatPhase -= 1f;

                // Lub-dub double heartbeat pulse envelope
                float lub = Mathf.Exp(-Mathf.Pow((_beatPhase - 0.08f) * 28f, 2f));
                float dub = 0.65f * Mathf.Exp(-Mathf.Pow((_beatPhase - 0.24f) * 32f, 2f));
                float heart = (lub + dub) * Mathf.Sin(2f * Mathf.PI * 52f * _beatPhase) * ex;

                _dronePhase += droneStep;
                if (_dronePhase > 6.2831853f) _dronePhase -= 6.2831853f;
                float drone = (Mathf.Sin(_dronePhase) * 0.6f + Mathf.Sin(_dronePhase * 1.5f) * 0.25f) * ten * 0.28f;

                float sample = (heart + drone) * _busGain;
                int idx = i * channels;
                data[idx] += sample;
                if (channels > 1) data[idx + 1] += sample;
            }
        }
    }
}
