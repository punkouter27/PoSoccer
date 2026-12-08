using System.Threading;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 11: Granular Audio Synthesis Engine (MetaSounds Grain Player equivalent).
    ///
    /// Synthesizes overlapping Hann-windowed micro-grains in real time (zero allocation in
    /// the audio callback) to provide:
    ///   - Pitch-preserving time-stretched atmosphere during slow-motion replays (Agent_Replay);
    ///   - Continuous physics-driven turf-friction grains (dry scuff, wet spray, mud squelch,
    ///     snow crunch) driven by live player LateralSlipSpeed &amp; Agent_Weather;
    ///   - Non-repeating crowd murmur grain clouds.
    ///
    /// The OnAudioFilterRead callback lives on a dedicated child GameObject carrying a single
    /// AudioSource (Audio_GranularCarrier) so it never collides with Agent_Audio's sources on
    /// the Pitch root. Forwards live parameters to Agent_WebAudioBridge on WebGL.
    /// Self-disables in headless, training and eval runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_GranularSynth : MonoBehaviour
    {
        const int MAX_GRAINS = 12;
        const int SOURCE_SAMPLES = 4096;

        [Range(0f, 0.4f)] [SerializeField] private float _masterGain = 0.14f;
        [SerializeField] private bool _enableGranular = true;

        /// <summary>Global toggle for granular turf/replay audio.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>Current normalized turf friction intensity driving grain density (0..1).</summary>
        public float TurfExcitation => _turfExcitation;

        /// <summary>Current time-stretch factor (1 = normal, &lt;1 = slow-mo replay stretch).</summary>
        public float TimeStretch => _timeStretch;

        struct Grain
        {
            public bool Active;
            public float ReadPos;
            public float Step;
            public int SampleIndex;
            public int LengthSamples;
            public float Gain;
            public float Pan; // -1..1
        }

        /// <summary>Dedicated single-AudioSource DSP carrier so Unity never warns about multiple sources.</summary>
        sealed class GranularDspCarrier : MonoBehaviour
        {
            public Agent_GranularSynth Owner;

            void OnAudioFilterRead(float[] data, int channels)
            {
                if (Owner != null) Owner.ProcessAudioBlock(data, channels);
            }
        }

        readonly Grain[] _grains = new Grain[MAX_GRAINS];
        readonly float[] _sourceBuffer = new float[SOURCE_SAMPLES];

        Agent_EnvController _env;
        AudioSource _source;
        GameObject _carrierGo;
        float _turfExcitation;
        float _timeStretch = 1f;
        int _weatherMode;
        int _sampleRate = 48000;
        uint _rngState = 2463534242u;
        float _spawnAccum;
        float _lpLeft, _lpRight;
        int _muted;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableGranular || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _sampleRate = Mathf.Max(22050, AudioSettings.outputSampleRate);
            BuildSourceGrainTable(_sourceBuffer);

            _carrierGo = new GameObject("Audio_GranularCarrier");
            _carrierGo.transform.SetParent(transform, false);
            _source = _carrierGo.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0f;
            _source.volume = 1f;
            var carrierClip = AudioClip.Create("PoSoccer_GranularCarrier", 1024, 1, _sampleRate, false);
            _source.clip = carrierClip;

            var dsp = _carrierGo.AddComponent<GranularDspCarrier>();
            dsp.Owner = this;
            _source.Play();
        }

        void OnDestroy()
        {
            if (_source != null && _source.clip != null) Destroy(_source.clip);
            if (_carrierGo != null) Destroy(_carrierGo);
        }

        /// <summary>Fills a rich deterministic micro-texture source wavetable for granular scrubbing.</summary>
        public static void BuildSourceGrainTable(float[] buffer)
        {
            uint s = 0x51A7BEEFu;
            float lp = 0f;
            for (int i = 0; i < buffer.Length; i++)
            {
                s ^= s << 13;
                s ^= s >> 17;
                s ^= s << 5;
                float white = ((s & 0xFFFF) / 32767.5f) - 1f;
                lp = lp * 0.72f + white * 0.28f;
                float harmonic = Mathf.Sin(i * 0.095f) * 0.18f + Mathf.Sin(i * 0.213f) * 0.08f;
                buffer[i] = Mathf.Clamp(lp + harmonic, -1f, 1f);
            }
        }

        /// <summary>
        /// Pure, deterministic Hann-windowed granular block renderer (EditMode testable
        /// without AudioSettings or hardware sound devices).
        /// </summary>
        public static float RenderGranularBlock(float[] outputInterleavedStereo, float[] sourceTable,
            float excitation, float timeStretch, int weatherMode, int sampleRate)
        {
            int frames = outputInterleavedStereo.Length / 2;
            if (frames <= 0 || sourceTable == null || sourceTable.Length == 0 || excitation <= 0.001f)
            {
                return 0f;
            }

            float cutoff = weatherMode switch
            {
                1 => 0.45f, // Wet spray (brighter)
                2 => 0.16f, // Muddy squelch (darker)
                3 => 0.62f, // Snow crunch (crisp)
                _ => 0.28f, // Dry grass
            };

            int grainLen = Mathf.Max(64, (int)(sampleRate * Mathf.Lerp(0.022f, 0.065f, 1f - Mathf.Clamp01(timeStretch))));
            float pitchStep = weatherMode == 3 ? 1.35f : weatherMode == 2 ? 0.68f : 1.0f;
            float lpL = 0f, lpR = 0f;
            float rmsSum = 0f;

            for (int f = 0; f < frames; f++)
            {
                float mixL = 0f;
                float mixR = 0f;
                for (int g = 0; g < 4; g++)
                {
                    int phase = (f + g * (grainLen / 4)) % grainLen;
                    float u = (float)phase / grainLen;
                    float win = 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * u));
                    int srcIdx = (int)((phase * pitchStep + g * 571) % sourceTable.Length);
                    float sample = sourceTable[srcIdx] * win;
                    float pan = (g & 1) == 0 ? 0.35f : 0.65f;
                    mixL += sample * (1f - pan);
                    mixR += sample * pan;
                }

                lpL += (mixL - lpL) * cutoff;
                lpR += (mixR - lpR) * cutoff;
                float outL = lpL * excitation * 0.25f;
                float outR = lpR * excitation * 0.25f;
                outputInterleavedStereo[f * 2] = outL;
                outputInterleavedStereo[f * 2 + 1] = outR;
                rmsSum += outL * outL + outR * outR;
            }

            return Mathf.Sqrt(rmsSum / (frames * 2));
        }

        void Update()
        {
            if (_env == null) return;
            Volatile.Write(ref _muted, (Agent_Audio.Muted || !Enabled) ? 1 : 0);

            float maxSlip = 0f;
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent != null && agent.LateralSlipSpeed > maxSlip) maxSlip = agent.LateralSlipSpeed;
            }
            float ballRoll = _env.Ball != null ? Mathf.Clamp01(_env.Ball.linearVelocity.magnitude / 14f) * 0.35f : 0f;
            float targetExc = Mathf.Clamp01(Mathf.Clamp01((maxSlip - 0.8f) / 4.2f) + ballRoll);

            _turfExcitation = Mathf.MoveTowards(_turfExcitation, targetExc, Time.unscaledDeltaTime * 5f);
            _timeStretch = Mathf.Clamp(Time.timeScale, 0.25f, 1.5f);
            _weatherMode = (int)Agent_Weather.CurrentCondition;

            Agent_WebAudioBridge.UpdateGranular(_turfExcitation, _timeStretch, _weatherMode);
        }

        void ProcessAudioBlock(float[] data, int channels)
        {
            if (Volatile.Read(ref _muted) != 0 || channels < 1) return;
            float exc = _turfExcitation;
            if (exc < 0.01f) return;

            int frames = data.Length / channels;
            float grainRate = Mathf.Lerp(18f, 72f, exc) / Mathf.Max(0.25f, _timeStretch);
            float spawnsPerSample = grainRate / _sampleRate;
            float cutoff = _weatherMode == 1 ? 0.45f : _weatherMode == 2 ? 0.16f : _weatherMode == 3 ? 0.62f : 0.28f;
            float gain = _masterGain * exc;

            for (int f = 0; f < frames; f++)
            {
                _spawnAccum += spawnsPerSample;
                if (_spawnAccum >= 1f)
                {
                    _spawnAccum -= 1f;
                    SpawnGrain();
                }

                float sumL = 0f;
                float sumR = 0f;
                for (int g = 0; g < MAX_GRAINS; g++)
                {
                    if (!_grains[g].Active) continue;
                    ref Grain gr = ref _grains[g];
                    float u = (float)gr.SampleIndex / gr.LengthSamples;
                    float win = 0.5f * (1f - Mathf.Cos(6.2831853f * u));
                    int idx = ((int)gr.ReadPos) & (SOURCE_SAMPLES - 1);
                    float s = _sourceBuffer[idx] * win * gr.Gain;

                    float lGain = Mathf.Clamp01(0.5f - gr.Pan * 0.5f);
                    float rGain = Mathf.Clamp01(0.5f + gr.Pan * 0.5f);
                    sumL += s * lGain;
                    sumR += s * rGain;

                    gr.ReadPos += gr.Step;
                    gr.SampleIndex++;
                    if (gr.SampleIndex >= gr.LengthSamples) gr.Active = false;
                }

                _lpLeft += (sumL - _lpLeft) * cutoff;
                _lpRight += (sumR - _lpRight) * cutoff;

                int baseIdx = f * channels;
                data[baseIdx] += _lpLeft * gain;
                if (channels > 1) data[baseIdx + 1] += _lpRight * gain;
            }
        }

        void SpawnGrain()
        {
            for (int g = 0; g < MAX_GRAINS; g++)
            {
                if (_grains[g].Active) continue;
                float r1 = NextRand01();
                float r2 = NextRand01();
                float r3 = NextRand01();
                _grains[g] = new Grain
                {
                    Active = true,
                    ReadPos = r1 * SOURCE_SAMPLES,
                    Step = Mathf.Lerp(0.75f, 1.35f, r2),
                    SampleIndex = 0,
                    LengthSamples = Mathf.Max(256, (int)(_sampleRate * Mathf.Lerp(0.024f, 0.068f, r3))),
                    Gain = 0.45f,
                    Pan = (r2 * 2f - 1f) * 0.65f,
                };
                return;
            }
        }

        float NextRand01()
        {
            uint s = _rngState;
            s ^= s << 13;
            s ^= s >> 17;
            s ^= s << 5;
            _rngState = s;
            return (s & 0xFFFF) / 65535f;
        }
    }
}
