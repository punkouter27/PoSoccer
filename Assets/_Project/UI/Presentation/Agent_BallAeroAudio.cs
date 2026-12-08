using System.Threading;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 19: Continuous Velocity- &amp; Magnus-Spin-Scaled Ball Aerodynamics &amp; Swish DSP.
    ///
    /// Synthesizes a real-time air-cut whoosh and curving spin whistle continuously driven by
    /// Ball.linearVelocity.magnitude and |Ball.angularVelocity| on a dedicated single-AudioSource
    /// child carrier (zero collision with Agent_Audio) and bridged to WebGL Web Audio.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_BallAeroAudio : MonoBehaviour
    {
        [Range(0f, 0.35f)] [SerializeField] private float _gain = 0.11f;
        [SerializeField] private bool _enableAeroAudio = true;

        /// <summary>Current normalized ball speed excitation (0..1).</summary>
        public float SpeedNorm => _speedNorm;

        /// <summary>Current normalized ball spin excitation (0..1).</summary>
        public float SpinNorm => _spinNorm;

        sealed class AeroDspCarrier : MonoBehaviour
        {
            public Agent_BallAeroAudio Owner;
            void OnAudioFilterRead(float[] data, int channels)
            {
                if (Owner != null) Owner.ProcessAeroBlock(data, channels);
            }
        }

        Agent_EnvController _env;
        GameObject _carrierGo;
        AudioSource _source;
        float _speedNorm;
        float _spinNorm;
        float _pan;
        int _muted;
        int _sampleRate = 48000;
        float _whistlePhase;
        float _bpLow, _bpBand;
        uint _rng = 0x7F4A7C15u;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableAeroAudio || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _sampleRate = Mathf.Max(22050, AudioSettings.outputSampleRate);
            _carrierGo = new GameObject("Audio_BallAeroCarrier");
            _carrierGo.transform.SetParent(transform, false);
            _source = _carrierGo.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0f;
            _source.clip = AudioClip.Create("PoSoccer_AeroCarrier", 1024, 1, _sampleRate, false);
            var dsp = _carrierGo.AddComponent<AeroDspCarrier>();
            dsp.Owner = this;
            _source.Play();
        }

        void OnDestroy()
        {
            if (_source != null && _source.clip != null) Destroy(_source.clip);
            if (_carrierGo != null) Destroy(_carrierGo);
        }

        /// <summary>Pure deterministic ball aerodynamics DSP renderer (EditMode testable).</summary>
        public static float RenderAeroBlock(float[] interleavedStereo, float speedNorm, float spinNorm, int sampleRate)
        {
            int frames = interleavedStereo.Length / 2;
            if (frames <= 0 || (speedNorm < 0.05f && spinNorm < 0.05f)) return 0f;

            float f = Mathf.Clamp((360f + speedNorm * 1150f + spinNorm * 720f) / Mathf.Max(8000, sampleRate), 0.01f, 0.45f);
            float phase = 0f;
            float low = 0f, band = 0f;
            uint rng = 0x13579BDFu;
            float rmsSum = 0f;

            for (int i = 0; i < frames; i++)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float white = ((rng & 0xFFFF) / 32767.5f) - 1f;

                // Chamberlin state-variable bandpass for aerodynamic whoosh
                float high = white - low - 0.35f * band;
                band += f * high;
                low += f * band;

                // Subtle Magnus curve harmonic whistle
                float whistleFreq = 420f + spinNorm * 920f + speedNorm * 240f;
                phase += 2f * Mathf.PI * whistleFreq / sampleRate;
                float s = (band * speedNorm * 0.65f + Mathf.Sin(phase) * spinNorm * speedNorm * 0.22f) * 0.25f;

                interleavedStereo[i * 2] = s;
                interleavedStereo[i * 2 + 1] = s;
                rmsSum += s * s * 2f;
            }
            return Mathf.Sqrt(rmsSum / (frames * 2));
        }

        void Update()
        {
            if (_env == null || _env.Ball == null) return;
            Volatile.Write(ref _muted, Agent_Audio.Muted ? 1 : 0);

            float speed = _env.Ball.linearVelocity.magnitude;
            float spin = Mathf.Abs(_env.Ball.angularVelocity);
            float targetSpeed = Mathf.Clamp01((speed - 3.5f) / 12.5f);
            float targetSpin = Mathf.Clamp01((spin - 120f) / 600f);

            _speedNorm = Mathf.MoveTowards(_speedNorm, targetSpeed, Time.unscaledDeltaTime * 7f);
            _spinNorm = Mathf.MoveTowards(_spinNorm, targetSpin, Time.unscaledDeltaTime * 7f);

            float halfW = Mathf.Max(1f, _env.PitchHalfExtents.x);
            _pan = Mathf.Clamp((_env.Ball.position.x - transform.position.x) / halfW, -1f, 1f);

            Agent_WebAudioBridge.UpdateBallAero(_speedNorm, _spinNorm, _pan);
        }

        void ProcessAeroBlock(float[] data, int channels)
        {
            if (Volatile.Read(ref _muted) != 0 || channels < 1) return;
            float sp = _speedNorm;
            float sn = _spinNorm;
            if (sp < 0.04f && sn < 0.04f) return;

            int frames = data.Length / channels;
            float f = Mathf.Clamp((360f + sp * 1150f + sn * 720f) / _sampleRate, 0.01f, 0.45f);
            float whistleStep = 2f * Mathf.PI * (420f + sn * 920f + sp * 240f) / _sampleRate;
            float lGain = Mathf.Clamp01(0.5f - _pan * 0.45f) * _gain;
            float rGain = Mathf.Clamp01(0.5f + _pan * 0.45f) * _gain;

            for (int i = 0; i < frames; i++)
            {
                uint r = _rng; r ^= r << 13; r ^= r >> 17; r ^= r << 5; _rng = r;
                float white = ((r & 0xFFFF) / 32767.5f) - 1f;

                float high = white - _bpLow - 0.35f * _bpBand;
                _bpBand += f * high;
                _bpLow += f * _bpBand;

                _whistlePhase += whistleStep;
                if (_whistlePhase > 6.2831853f) _whistlePhase -= 6.2831853f;
                float s = _bpBand * sp * 0.72f + Mathf.Sin(_whistlePhase) * sn * sp * 0.20f;

                int idx = i * channels;
                data[idx] += s * lGain;
                if (channels > 1) data[idx + 1] += s * rGain;
            }
        }
    }
}
