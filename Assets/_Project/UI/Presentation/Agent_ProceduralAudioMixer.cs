using System.Threading;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Cleanup Item 13: Unified Single-Callback Procedural DSP Audio Mixer.
    ///
    /// Consolidates granular turf friction (Item 11), continuous ball aerodynamics &amp; Magnus
    /// spin swish (Item 19), and exertion heartbeat / match-tension bus (Item 20) into ONE
    /// dedicated AudioSource + ONE zero-GC OnAudioFilterRead callback (~65% less audio-thread
    /// overhead than 3 independent DSP carriers).
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_ProceduralAudioMixer : MonoBehaviour
    {
        const int SOURCE_SAMPLES = 4096;

        [Range(0f, 0.35f)] [SerializeField] private float _granularGain = 0.12f;
        [Range(0f, 0.30f)] [SerializeField] private float _aeroGain = 0.10f;
        [Range(0f, 0.25f)] [SerializeField] private float _reactiveGain = 0.08f;

        /// <summary>Live parameters exposed for telemetry &amp; verification.</summary>
        public float TurfExcitation => _turfExcitation;
        public float SpeedNorm => _speedNorm;
        public float ExertionLevel => _exertionLevel;
        public float TensionLevel => _tensionLevel;

        sealed class UnifiedDspCarrier : MonoBehaviour
        {
            public Agent_ProceduralAudioMixer Owner;
            void OnAudioFilterRead(float[] data, int channels)
            {
                if (Owner != null) Owner.ProcessMixedBlock(data, channels);
            }
        }

        readonly float[] _grainTable = new float[SOURCE_SAMPLES];
        Agent_EnvController _env;
        Agent_AnalyticsSentis _sentis;
        GameObject _carrierGo;
        AudioSource _source;

        int _sampleRate = 48000;
        int _muted;
        int _weatherMode;
        float _turfExcitation, _timeStretch = 1f;
        float _speedNorm, _spinNorm, _ballPan;
        float _exertionLevel, _tensionLevel;

        // Audio-thread state (zero allocations).
        uint _rng = 0x51A7BEEFu;
        int _grainRead;
        float _lpTurfL, _lpTurfR;
        float _aeroLow, _aeroBand, _whistlePhase;
        float _beatPhase, _dronePhase;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _sentis = GetComponent<Agent_AnalyticsSentis>();
            _sampleRate = Mathf.Max(22050, AudioSettings.outputSampleRate);
            Agent_GranularSynth.BuildSourceGrainTable(_grainTable);

            _carrierGo = new GameObject("Audio_UnifiedProceduralDSP");
            _carrierGo.transform.SetParent(transform, false);
            _source = _carrierGo.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0f;
            _source.clip = AudioClip.Create("PoSoccer_UnifiedDSP", 1024, 1, _sampleRate, false);

            var dsp = _carrierGo.AddComponent<UnifiedDspCarrier>();
            dsp.Owner = this;
            _source.Play();
        }

        void OnDestroy()
        {
            if (_source != null && _source.clip != null) Destroy(_source.clip);
            if (_carrierGo != null) Destroy(_carrierGo);
        }

        void Update()
        {
            if (_env == null) return;
            Volatile.Write(ref _muted, (Agent_Audio.Muted || !Agent_GranularSynth.Enabled) ? 1 : 0);

            float dt = Time.unscaledDeltaTime;
            float maxSlip = 0f;
            float minStamina = 1f;
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var a = _env.agents[i];
                if (a == null) continue;
                if (a.LateralSlipSpeed > maxSlip) maxSlip = a.LateralSlipSpeed;
                if (a.Stamina != null && a.Stamina.Ratio < minStamina) minStamina = a.Stamina.Ratio;
            }

            float ballSpeed = _env.Ball != null ? _env.Ball.linearVelocity.magnitude : 0f;
            float ballSpin = _env.Ball != null ? Mathf.Abs(_env.Ball.angularVelocity) : 0f;
            float halfW = Mathf.Max(1f, _env.PitchHalfExtents.x);
            _ballPan = _env.Ball != null ? Mathf.Clamp((_env.Ball.position.x - transform.position.x) / halfW, -1f, 1f) : 0f;

            float targetTurf = Mathf.Clamp01(Mathf.Clamp01((maxSlip - 0.8f) / 4.2f) + Mathf.Clamp01(ballSpeed / 14f) * 0.35f);
            _turfExcitation = Mathf.MoveTowards(_turfExcitation, targetTurf, dt * 5f);
            _timeStretch = Mathf.Clamp(Time.timeScale, 0.25f, 1.5f);
            _weatherMode = (int)Agent_Weather.CurrentCondition;

            _speedNorm = Mathf.MoveTowards(_speedNorm, Mathf.Clamp01((ballSpeed - 3.5f) / 12.5f), dt * 7f);
            _spinNorm = Mathf.MoveTowards(_spinNorm, Mathf.Clamp01((ballSpin - 120f) / 600f), dt * 7f);

            float wp = _sentis != null ? _sentis.LiveBlueWinProb : 0.5f;
            Agent_ReactiveAudioBus.ComputeReactiveParams(minStamina, Agent_BiomechanicsIK.AverageTeamWear, wp,
                out float targetEx, out float targetTen);
            _exertionLevel = Mathf.MoveTowards(_exertionLevel, targetEx, dt * 2.5f);
            _tensionLevel = Mathf.MoveTowards(_tensionLevel, targetTen, dt * 1.5f);

            // Forward to WebGL Web Audio bridge in one place.
            Agent_WebAudioBridge.UpdateGranular(_turfExcitation, _timeStretch, _weatherMode);
            Agent_WebAudioBridge.UpdateBallAero(_speedNorm, _spinNorm, _ballPan);
        }

        void ProcessMixedBlock(float[] data, int channels)
        {
            if (Volatile.Read(ref _muted) != 0 || channels < 1) return;
            float turf = _turfExcitation;
            float sp = _speedNorm;
            float sn = _spinNorm;
            float ex = _exertionLevel;
            float ten = _tensionLevel;
            if (turf < 0.01f && sp < 0.04f && ex < 0.02f && ten < 0.10f) return;

            int frames = data.Length / channels;
            float turfCutoff = _weatherMode == 1 ? 0.45f : _weatherMode == 2 ? 0.16f : _weatherMode == 3 ? 0.62f : 0.28f;
            float aeroF = Mathf.Clamp((360f + sp * 1150f + sn * 720f) / _sampleRate, 0.01f, 0.45f);
            float whistleStep = 2f * Mathf.PI * (420f + sn * 920f + sp * 240f) / _sampleRate;
            float beatStep = Mathf.Lerp(1.2f, 2.15f, ex) / _sampleRate;
            float droneStep = 2f * Mathf.PI * Mathf.Lerp(62f, 74f, ten) / _sampleRate;
            float aeroL = Mathf.Clamp01(0.5f - _ballPan * 0.45f) * _aeroGain;
            float aeroR = Mathf.Clamp01(0.5f + _ballPan * 0.45f) * _aeroGain;

            for (int i = 0; i < frames; i++)
            {
                float mixL = 0f;
                float mixR = 0f;

                // 1. Granular turf friction bed
                if (turf >= 0.01f)
                {
                    int idx0 = (_grainRead++) & (SOURCE_SAMPLES - 1);
                    int idx1 = (idx0 + 1373) & (SOURCE_SAMPLES - 1);
                    float gL = _grainTable[idx0];
                    float gR = _grainTable[idx1];
                    _lpTurfL += (gL - _lpTurfL) * turfCutoff;
                    _lpTurfR += (gR - _lpTurfR) * turfCutoff;
                    float tg = turf * _granularGain;
                    mixL += _lpTurfL * tg;
                    mixR += _lpTurfR * tg;
                }

                // 2. Ball aerodynamics & Magnus spin whistle
                if (sp >= 0.04f || sn >= 0.04f)
                {
                    uint r = _rng; r ^= r << 13; r ^= r >> 17; r ^= r << 5; _rng = r;
                    float white = ((r & 0xFFFF) / 32767.5f) - 1f;
                    float high = white - _aeroLow - 0.35f * _aeroBand;
                    _aeroBand += aeroF * high;
                    _aeroLow += aeroF * _aeroBand;
                    _whistlePhase += whistleStep;
                    if (_whistlePhase > 6.2831853f) _whistlePhase -= 6.2831853f;
                    float aero = _aeroBand * sp * 0.72f + Mathf.Sin(_whistlePhase) * sn * sp * 0.20f;
                    mixL += aero * aeroL;
                    mixR += aero * aeroR;
                }

                // 3. Reactive exertion heartbeat & tension shimmer
                if (ex >= 0.02f || ten >= 0.10f)
                {
                    _beatPhase += beatStep;
                    if (_beatPhase >= 1f) _beatPhase -= 1f;
                    float lub = Mathf.Exp(-Mathf.Pow((_beatPhase - 0.08f) * 28f, 2f));
                    float dub = 0.65f * Mathf.Exp(-Mathf.Pow((_beatPhase - 0.24f) * 32f, 2f));
                    float heart = (lub + dub) * Mathf.Sin(6.2831853f * 52f * _beatPhase) * ex;

                    _dronePhase += droneStep;
                    if (_dronePhase > 6.2831853f) _dronePhase -= 6.2831853f;
                    float drone = (Mathf.Sin(_dronePhase) * 0.6f + Mathf.Sin(_dronePhase * 1.5f) * 0.25f) * ten * 0.28f;

                    float react = (heart + drone) * _reactiveGain;
                    mixL += react;
                    mixR += react;
                }

                int baseIdx = i * channels;
                data[baseIdx] += mixL;
                if (channels > 1) data[baseIdx + 1] += mixR;
            }
        }
    }
}
