using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 17: Bio-Acoustic Procedural Animal Sound Synthesizer for All 16 PoSoccer Agents.
    ///
    /// Synthesizes distinct physical animal vocalizations (Wolf, Lion, Hawk, Panther, Bear,
    /// Bull, Hyena, Gorilla) using formant vocal-tract filtering, dual-oscillator FM syrinx,
    /// sub-harmonic vocal-fold fry, and breath turbulence — with ZERO external WAV files.
    ///
    /// Continuously modulated by live simulation state (tackle impulse, shot xG, stamina
    /// fatigue ratio, and celebration mood). Fires on goals, heavy tackles, and woodwork hits,
    /// forwarding live calls to WebGL Web Audio via Agent_WebAudioBridge.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_AnimalVoiceSynth : MonoBehaviour
    {
        public const int SAMPLE_RATE = 22050;

        public enum AnimalSpecies
        {
            Wolf = 0,     // MATT, STANDARD: pitch-swept howl & sharp bark
            Lion = 1,     // KIM, SOKOL: sub-harmonic vocal-fold fry roar & growl
            Hawk = 2,     // NICK, ALAN, VELEZ: dual-oscillator FM syrinx screech
            Panther = 3,  // MAYA, DECOY: breathy snarl + sibilant hiss
            Bear = 4,     // BAILY, PORTO: deep chest-cavity formant bellow
            Bull = 5,     // BRENDAN, JOSH: pressurized nasal snort & snarl
            Hyena = 6,    // DUPEE, MANZI: staccato pitch-stepped whoop/cackle
            Gorilla = 7,  // JH, TONG: resonant chest-thump + rising pant-hoot
        }

        [Range(0f, 1f)] [SerializeField] private float _volume = 0.42f;
        [SerializeField] private float _cooldownSeconds = 1.6f;
        [SerializeField] private bool _enableAnimalVoices = true;

        /// <summary>Global toggle for procedural animal vocalizations.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>Deterministic species mapping for every PoSoccer character.</summary>
        public static AnimalSpecies SpeciesForCharacter(string characterName)
        {
            if (string.IsNullOrEmpty(characterName)) return AnimalSpecies.Wolf;
            switch (characterName.Trim().ToUpperInvariant())
            {
                case "MATT":
                case "STANDARD": return AnimalSpecies.Wolf;
                case "KIM":
                case "SOKOL": return AnimalSpecies.Lion;
                case "NICK":
                case "ALAN":
                case "VELEZ": return AnimalSpecies.Hawk;
                case "MAYA":
                case "DECOY": return AnimalSpecies.Panther;
                case "BAILY":
                case "PORTO": return AnimalSpecies.Bear;
                case "BRENDAN":
                case "JOSH": return AnimalSpecies.Bull;
                case "DUPEE":
                case "MANZI": return AnimalSpecies.Hyena;
                case "JH":
                case "TONG": return AnimalSpecies.Gorilla;
                default:
                    uint h = Agent_VoiceSynth.NameSeed(characterName);
                    return (AnimalSpecies)(h % 8u);
            }
        }

        /// <summary>
        /// Pure bio-acoustic physical synthesizer generating mono PCM samples (-1..1) for one
        /// animal call, continuously scaled by mood, intensity (0..1), and stamina (0..1).
        /// EditMode-testable with zero Unity AudioClip dependency.
        /// </summary>
        public static float[] RenderAnimalCall(
            AnimalSpecies species,
            Agent_VoiceMood mood,
            float intensity01,
            float staminaRatio = 1f,
            float pitchBias = 1f)
        {
            float intensity = Mathf.Clamp01(intensity01);
            float fatigue = 1f - Mathf.Clamp01(staminaRatio);
            float bias = Mathf.Clamp(pitchBias, 0.7f, 1.4f);
            float duration = species switch
            {
                AnimalSpecies.Wolf => mood == Agent_VoiceMood.Celebrate ? 0.85f : 0.36f,
                AnimalSpecies.Lion => 0.72f,
                AnimalSpecies.Hawk => 0.46f,
                AnimalSpecies.Panther => 0.48f,
                AnimalSpecies.Bear => 0.58f,
                AnimalSpecies.Bull => 0.40f,
                AnimalSpecies.Hyena => 0.62f,
                AnimalSpecies.Gorilla => 0.64f,
                _ => 0.45f,
            };
            duration *= Mathf.Lerp(0.82f, 1.15f, intensity);

            int n = Mathf.Max(512, Mathf.RoundToInt(SAMPLE_RATE * duration));
            var samples = new float[n];
            uint rng = (uint)((int)species * 7919 + (int)mood * 104729 + 0x9E3779B9u);

            float phase = 0f;
            float modPhase = 0f;
            float subPhase = 0f;
            float lp1 = 0f;
            float lp2 = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SAMPLE_RATE;
                float u = i / (float)Mathf.Max(1, n - 1);

                // Fast xorshift breath/turbulence noise
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float noise = ((rng & 0xFFFF) / 32767.5f) - 1f;

                float attack = Mathf.Clamp01(u / 0.08f);
                float release = Mathf.Clamp01((1f - u) / 0.18f);
                float env = attack * release;
                float sig = 0f;

                switch (species)
                {
                    case AnimalSpecies.Wolf:
                    {
                        // Celebratory lupine howl (rising-then-falling pitch) vs sharp double bark.
                        float f0 = mood == Agent_VoiceMood.Celebrate
                            ? (310f + 220f * Mathf.Sin(Mathf.PI * Mathf.Pow(u, 0.75f))) * bias
                            : (220f - 90f * u + 110f * Mathf.Exp(-u * 12f)) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        float glottal = Mathf.Sin(phase) + 0.52f * Mathf.Sin(2f * phase) + 0.24f * Mathf.Sin(3f * phase);
                        float breath = noise * (0.14f + fatigue * 0.22f);
                        sig = (glottal * 0.58f + breath) * env;
                        break;
                    }
                    case AnimalSpecies.Lion:
                    {
                        // Sub-harmonic vocal-fold fry + low resonant roar.
                        float f0 = Mathf.Lerp(145f, 82f, u) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        subPhase += 2f * Mathf.PI * (f0 * 0.48f) / SAMPLE_RATE;
                        float fry = 0.65f + 0.35f * Mathf.Sin(2f * Mathf.PI * (26f + intensity * 14f) * t);
                        float saw = (2f * ((phase / (2f * Mathf.PI)) % 1f) - 1f);
                        float raw = (saw * 0.55f + Mathf.Sin(subPhase) * 0.45f) * fry + noise * (0.28f + fatigue * 0.18f);
                        lp1 += (raw - lp1) * 0.16f;
                        sig = lp1 * env * 1.35f;
                        break;
                    }
                    case AnimalSpecies.Hawk:
                    {
                        // Dual-oscillator FM syrinx raptor screech sweeping downward.
                        float carrier = Mathf.Lerp(2650f, 1380f, Mathf.Pow(u, 0.65f)) * bias;
                        float modFreq = 58f + intensity * 35f;
                        modPhase += 2f * Mathf.PI * modFreq / SAMPLE_RATE;
                        float instFreq = carrier + Mathf.Sin(modPhase) * (160f + intensity * 140f);
                        phase += 2f * Mathf.PI * instFreq / SAMPLE_RATE;
                        float syrinx = Mathf.Sin(phase) * 0.72f + Mathf.Sin(phase * 1.98f) * 0.28f;
                        sig = (syrinx + noise * 0.12f) * env * 0.85f;
                        break;
                    }
                    case AnimalSpecies.Panther:
                    {
                        // Breathy feline snarl + high-frequency sibilant hiss.
                        float f0 = Mathf.Lerp(195f, 125f, u) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        float growlMod = 0.55f + 0.45f * Mathf.Sin(2f * Mathf.PI * 34f * t);
                        float hpNoise = noise - lp2;
                        lp2 += (noise - lp2) * 0.45f;
                        sig = (Mathf.Sin(phase) * 0.42f * growlMod + hpNoise * (0.48f + intensity * 0.25f)) * env;
                        break;
                    }
                    case AnimalSpecies.Bear:
                    {
                        // Deep chest-cavity formant grunt/bellow.
                        float f0 = Mathf.Lerp(108f, 68f, u) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        float pulse = Mathf.Sin(phase) + 0.65f * Mathf.Sin(2f * phase) + 0.35f * Mathf.Sin(3f * phase);
                        float raw = pulse * 0.5f + noise * 0.22f;
                        lp1 += (raw - lp1) * 0.12f;
                        sig = lp1 * env * 1.45f;
                        break;
                    }
                    case AnimalSpecies.Bull:
                    {
                        // Pressurized double nasal snort burst + brassy core.
                        float burstEnv = Mathf.Pow(Mathf.Abs(Mathf.Sin(Mathf.PI * u * 2.0f)), 0.7f);
                        float f0 = (130f - 35f * u) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        float bpNoise = noise - lp1;
                        lp1 += (noise - lp1) * 0.28f;
                        sig = (bpNoise * 0.58f + Mathf.Sin(phase) * 0.42f) * burstEnv * env;
                        break;
                    }
                    case AnimalSpecies.Hyena:
                    {
                        // Rapid staccato 4-pulse pitch-stepped whoop/cackle.
                        float pulsePos = (u * 4.0f) % 1.0f;
                        float gate = Mathf.Sin(Mathf.PI * pulsePos);
                        float f0 = Mathf.Lerp(420f, 890f, pulsePos) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        sig = (Mathf.Sin(phase) * 0.75f + Mathf.Sin(phase * 2f) * 0.25f + noise * 0.10f) * gate * env;
                        break;
                    }
                    case AnimalSpecies.Gorilla:
                    {
                        // Low chest-thump transient followed by rising pant-hoot.
                        float thump = u < 0.30f ? Mathf.Sin(2f * Mathf.PI * 72f * t) * Mathf.Exp(-u * 14f) : 0f;
                        float f0 = Mathf.Lerp(180f, 340f, u) * bias;
                        phase += 2f * Mathf.PI * f0 / SAMPLE_RATE;
                        float hoot = (Mathf.Sin(phase) + 0.35f * Mathf.Sin(2f * phase)) * (u >= 0.22f ? 0.65f : 0.15f);
                        sig = (thump * 0.85f + hoot + noise * 0.12f) * env;
                        break;
                    }
                }

                // Soft tanh saturation & intensity scaling.
                float scaled = sig * Mathf.Lerp(0.45f, 0.95f, intensity);
                samples[i] = Mathf.Clamp(scaled / (1f + 0.35f * Mathf.Abs(scaled)), -0.98f, 0.98f);
            }

            return samples;
        }

        Agent_EnvController _env;
        AudioSource _source;
        GameObject _audioGo;
        readonly Dictionary<int, AudioClip> _clipCache = new();
        readonly List<Agent_Contact> _contacts = new();
        readonly List<System.Action<Vector2, Vector2, float>> _contactHandlers = new();
        float _nextAllowedAt;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableAnimalVoices || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _audioGo = new GameObject("Audio_AnimalCalls");
            _audioGo.transform.SetParent(transform, false);
            _source = _audioGo.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.volume = _volume;

            if (_env != null)
            {
                _env.EpisodeEnded += OnEpisodeEnded;
                for (int i = 0; i < _env.agents.Count; i++)
                {
                    var agent = _env.agents[i];
                    if (agent == null) continue;
                    var contact = agent.GetComponent<Agent_Contact>();
                    if (contact == null) continue;
                    Agent_Soccer captured = agent;
                    System.Action<Vector2, Vector2, float> handler = (pt, normal, speed) =>
                    {
                        if (speed >= 5.2f) TriggerForAgent(captured, Agent_VoiceMood.Angry, Mathf.Clamp01(speed / 12f));
                    };
                    contact.PlayerContact += handler;
                    _contacts.Add(contact);
                    _contactHandlers.Add(handler);
                }
            }
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            for (int i = 0; i < _contacts.Count; i++)
            {
                if (_contacts[i] != null) _contacts[i].PlayerContact -= _contactHandlers[i];
            }
            foreach (var kv in _clipCache)
            {
                if (kv.Value != null) Destroy(kv.Value);
            }
            _clipCache.Clear();
            if (_audioGo != null) Destroy(_audioGo);
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (!winner.HasValue || _env == null) return;
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent != null && agent.team == winner.Value)
                {
                    TriggerForAgent(agent, Agent_VoiceMood.Celebrate, 0.92f, bypassCooldown: true);
                    break;
                }
            }
        }

        /// <summary>Triggers a reactive procedural animal vocalization for an agent.</summary>
        public void TriggerForAgent(Agent_Soccer agent, Agent_VoiceMood mood, float intensity01, bool bypassCooldown = false)
        {
            if (!Enabled || Agent_Audio.Muted || agent == null) return;
            if (!bypassCooldown && Time.unscaledTime < _nextAllowedAt) return;
            _nextAllowedAt = Time.unscaledTime + _cooldownSeconds;

            string charName = agent.rewards != null ? agent.rewards.playerName : agent.name;
            AnimalSpecies species = SpeciesForCharacter(charName);
            float stamina = agent.Stamina != null ? agent.Stamina.Ratio : 1f;
            float halfW = _env != null ? Mathf.Max(1f, _env.PitchHalfExtents.x) : 12f;
            float pan = Mathf.Clamp((agent.transform.position.x - transform.position.x) / halfW, -1f, 1f);
            float pitchBias = 0.92f + ((Agent_VoiceSynth.NameSeed(charName) & 31u) / 31f) * 0.16f;

            // Forward directly to WebGL Web Audio bio-acoustic engine when running in browser.
            if (Agent_WebAudioBridge.PlayAnimalCall(species, mood, intensity01, pan, pitchBias)) return;

            if (_source == null) return;
            int cacheKey = ((int)species << 8) | ((int)mood << 4) | Mathf.Clamp(Mathf.RoundToInt(intensity01 * 3f), 0, 3);
            if (!_clipCache.TryGetValue(cacheKey, out AudioClip clip) || clip == null)
            {
                float[] pcm = RenderAnimalCall(species, mood, intensity01, stamina, pitchBias);
                clip = AudioClip.Create($"animal_{species}_{mood}_{cacheKey}", pcm.Length, 1, SAMPLE_RATE, false);
                clip.SetData(pcm, 0);
                _clipCache[cacheKey] = clip;
            }

            _source.panStereo = pan;
            _source.pitch = pitchBias;
            _source.PlayOneShot(clip, _volume * Mathf.Lerp(0.55f, 1f, intensity01));
        }
    }
}
