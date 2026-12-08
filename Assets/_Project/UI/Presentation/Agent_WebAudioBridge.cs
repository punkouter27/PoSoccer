using System.Runtime.InteropServices;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 12: WebGL AudioWorklet / Web Audio API DSP & Stadium Acoustics Bridge.
    ///
    /// Bridges procedural modal impact synthesis, granular turf friction, stadium
    /// convolution reverb (Open-Air / Roofed Stadium / Goal-Box acoustics), and
    /// Web Speech announcements to browser Web Audio on WebGL where Unity's
    /// OnAudioFilterRead does not execute.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_WebAudioBridge : MonoBehaviour
    {
        public enum AcousticPreset
        {
            OpenAir = 0,
            RoofedStadium = 1,
            StreetCage = 2,
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int PoAudio_Init();
        [DllImport("__Internal")] static extern void PoAudio_PlayModalStrike(int surfaceId, float loudness, float pan, float pitchScale);
        [DllImport("__Internal")] static extern int PoAudio_PlayAnimalCall(int speciesId, int moodId, float intensity, float pan, float pitchBias);
        [DllImport("__Internal")] static extern void PoAudio_UpdateGranular(float excitation, float timeStretch, int weatherMode, int muted);
        [DllImport("__Internal")] static extern void PoAudio_UpdateBallAero(float speedNorm, float spinNorm, float pan, int muted);
        [DllImport("__Internal")] static extern void PoAudio_SetAcousticProfile(float wetMix);
        [DllImport("__Internal")] static extern int PoAudio_SpeakAnnouncement(string text, float rate, float pitch);
#endif

        static bool _initialized;

        /// <summary>Active stadium acoustic reverb profile.</summary>
        public static AcousticPreset CurrentPreset { get; private set; } = AcousticPreset.OpenAir;

        /// <summary>Returns the reverb wet-mix scalar (0..0.6) for a given acoustic preset.</summary>
        public static float WetMixForPreset(AcousticPreset preset)
        {
            return preset switch
            {
                AcousticPreset.RoofedStadium => 0.36f,
                AcousticPreset.StreetCage => 0.14f,
                _ => 0.22f,
            };
        }

        Agent_EnvController _env;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            EnsureInit();
            SetAcousticPreset(PresetForArena(Agent_ArenaPCG.CurrentTheme));
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
        }

        public static AcousticPreset PresetForArena(Agent_ArenaPCG.ArenaTheme theme)
        {
            return theme switch
            {
                Agent_ArenaPCG.ArenaTheme.RooftopNeon => AcousticPreset.StreetCage,
                Agent_ArenaPCG.ArenaTheme.ClassicStadium => AcousticPreset.RoofedStadium,
                _ => AcousticPreset.OpenAir,
            };
        }

        public static void EnsureInit()
        {
            if (_initialized) return;
            _initialized = true;
#if UNITY_WEBGL && !UNITY_EDITOR
            PoAudio_Init();
#endif
        }

        public static void SetAcousticPreset(AcousticPreset preset)
        {
            CurrentPreset = preset;
            float wet = WetMixForPreset(preset);
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            PoAudio_SetAcousticProfile(wet);
#else
            _ = wet;
#endif
        }

        public static void PlayModalStrike(Agent_ImpactSynth.Surface surface, float loudness, float pan, float pitchScale)
        {
            if (Agent_Audio.Muted) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            PoAudio_PlayModalStrike((int)surface, loudness, pan, pitchScale);
#else
            _ = surface;
            _ = loudness;
            _ = pan;
            _ = pitchScale;
#endif
        }

        public static void UpdateGranular(float excitation, float timeStretch, int weatherMode)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            PoAudio_UpdateGranular(excitation, timeStretch, weatherMode, Agent_Audio.Muted ? 1 : 0);
#else
            _ = excitation;
            _ = timeStretch;
            _ = weatherMode;
#endif
        }

        public static bool PlayAnimalCall(Agent_AnimalVoiceSynth.AnimalSpecies species, Agent_VoiceMood mood,
            float intensity, float pan, float pitchBias)
        {
            if (Agent_Audio.Muted) return false;
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            return PoAudio_PlayAnimalCall((int)species, (int)mood, intensity, pan, pitchBias) != 0;
#else
            _ = species; _ = mood; _ = intensity; _ = pan; _ = pitchBias;
            return false;
#endif
        }

        public static void UpdateBallAero(float speedNorm, float spinNorm, float pan)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            PoAudio_UpdateBallAero(speedNorm, spinNorm, pan, Agent_Audio.Muted ? 1 : 0);
#else
            _ = speedNorm; _ = spinNorm; _ = pan;
#endif
        }

        public static bool SpeakAnnouncement(string text, float rate = 1.05f, float pitch = 1.0f)
        {
            if (string.IsNullOrWhiteSpace(text) || Agent_Audio.Muted) return false;
#if UNITY_WEBGL && !UNITY_EDITOR
            EnsureInit();
            return PoAudio_SpeakAnnouncement(text, rate, pitch) != 0;
#else
            _ = rate;
            _ = pitch;
            return false;
#endif
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null || _env == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 1.2f) return;
            Vector2 point = col.contactCount > 0 ? col.GetContact(0).point : (Vector2)transform.position;
            float halfW = Mathf.Max(1f, _env.PitchHalfExtents.x);
            float pan = Mathf.Clamp((point.x - transform.position.x) / halfW, -1f, 1f);
            float loudness = Mathf.Clamp01(speed / 13f);
            float pitch = Mathf.Lerp(0.88f, 1.18f, loudness);

            bool isWall = col.gameObject.GetComponent<Agent_Soccer>() == null;
            Agent_ImpactSynth.Surface surface = isWall
                ? (Mathf.Abs(point.x - transform.position.x) <= _env.CurrentGoalWidth * 0.65f
                    ? Agent_ImpactSynth.Surface.Post
                    : Agent_ImpactSynth.Surface.Boards)
                : Agent_ImpactSynth.Surface.Leather;

            PlayModalStrike(surface, loudness, pan, pitch);
        }
    }
}
