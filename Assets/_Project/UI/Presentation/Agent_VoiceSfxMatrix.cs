using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// 5x5 Emotion-by-Intensity Voice/SFX Matrix (Section 5, Deliverables 10-15):
    ///   - 25-cell matrix crossing 5 emotions (<c>Angry</c>, <c>Happy</c>, <c>Hurt</c>, <c>Insult</c>, <c>Celebrate</c>)
    ///     by 5 intensity tiers (<c>01</c>-<c>05</c>) mapped from normalized event magnitude <c>[0.0, 1.0]</c>.
    ///   - Strict deterministic asset naming: <c>[Prefix]_[EntityID]_[Emotion]_[01-05]</c>
    ///     where Prefix is <c>VOX</c> or <c>SFX</c>, EntityID is <c>UpperCamelCase</c>,
    ///     Emotion matches the 5-emotion enum, and intensity is zero-padded <c>01</c>-<c>05</c>.
    ///   - Standardized ingestion rules: <c>.ogg</c> (Vorbis) or <c>.wav</c> (PCM), <c>48 kHz</c>,
    ///     integrated loudness normalized to <c>-16.0 LUFS</c> with <c>-1.0 dBTP</c> true-peak ceiling.
    ///   - Boot-built <c>O(1)</c> runtime asset lookup table eliminating runtime filesystem probing.
    ///   - Deterministic procedural synthesizer fallback parameterized by Emotion and 01-05 intensity
    ///     (pitch envelope, formant/filter sweep, amplitude contour).
    ///   - Concurrency limits, per-entity cooldowns, and priority preemption so high-intensity
    ///     (<c>04</c>-<c>05</c>) cues preempt lower-intensity (<c>01</c>-<c>03</c>) chatter cleanly.
    /// </summary>
    public enum AudioAssetPrefix
    {
        VOX = 0,
        SFX = 1,
    }

    public static class Agent_VoiceSfxMatrix
    {
        public const int EMOTION_COUNT = 5;
        public const int INTENSITY_TIERS = 5;
        public const int MATRIX_CELLS = EMOTION_COUNT * INTENSITY_TIERS; // 25

        public const int INGEST_SAMPLE_RATE = 48000;
        public const float TARGET_LUFS = -16.0f;
        public const float LUFS_TOLERANCE = 1.5f;
        public const float TRUE_PEAK_CEILING_DBTP = -1.0f;
        public const float TRUE_PEAK_CEILING_LINEAR = 0.89125094f; // 10^(-1 / 20)

        public const int DEFAULT_MAX_CONCURRENT = 4;
        public const float DEFAULT_ENTITY_COOLDOWN = 1.6f;
        public const int HIGH_PRIORITY_MIN_TIER = 4;

        /// <summary>Canonical 5-emotion names matching <see cref="Agent_VoiceMood"/>.</summary>
        public static readonly string[] EmotionNames = { "Happy", "Angry", "Hurt", "Insult", "Celebrate" };

        static readonly Regex AssetNamePattern = new(
            @"^(VOX|SFX)_([A-Z][a-zA-Z0-9]*)_(Angry|Happy|Hurt|Insult|Celebrate)_(0[1-5])$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static readonly Regex UpperCamelPattern = new(
            @"^[A-Z][a-zA-Z0-9]*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // -- 1. Magnitude -> Intensity Tier (01-05) -------------------------------

        /// <summary>
        /// Maps a normalized event magnitude in <c>[0.0, 1.0]</c> cleanly to an integer
        /// intensity tier in <c>1..5</c> (<c>01</c>-<c>05</c>).
        /// </summary>
        public static int IntensityFromMagnitude(float normalized01)
        {
            if (float.IsNaN(normalized01) || normalized01 <= 0f) return 1;
            if (normalized01 >= 1f) return INTENSITY_TIERS;
            int tier = 1 + Mathf.FloorToInt(normalized01 * INTENSITY_TIERS);
            return Mathf.Clamp(tier, 1, INTENSITY_TIERS);
        }

        public static string FormatTier(int tier)
            => Mathf.Clamp(tier, 1, INTENSITY_TIERS).ToString("00", System.Globalization.CultureInfo.InvariantCulture);

        public static string EmotionName(Agent_VoiceMood emotion)
        {
            int idx = (int)emotion;
            return idx >= 0 && idx < EmotionNames.Length ? EmotionNames[idx] : "Happy";
        }

        public static bool TryParseEmotion(string text, out Agent_VoiceMood emotion)
        {
            emotion = Agent_VoiceMood.Happy;
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < EmotionNames.Length; i++)
            {
                if (string.Equals(EmotionNames[i], text, StringComparison.Ordinal))
                {
                    emotion = (Agent_VoiceMood)i;
                    return true;
                }
            }
            return false;
        }

        // -- 2. Deterministic Asset Naming ----------------------------------------

        /// <summary>
        /// Formats the canonical asset name <c>[Prefix]_[EntityID]_[Emotion]_[01-05]</c>.
        /// Normalizes <paramref name="entityId"/> to strict <c>UpperCamelCase</c>.
        /// </summary>
        public static string FormatAssetName(AudioAssetPrefix prefix, string entityId, Agent_VoiceMood emotion, int tier)
        {
            string pfx = prefix == AudioAssetPrefix.SFX ? "SFX" : "VOX";
            string eid = NormalizeEntityId(entityId);
            string emo = EmotionName(emotion);
            string lvl = FormatTier(tier);
            return $"{pfx}_{eid}_{emo}_{lvl}";
        }

        /// <summary>Validates strict <c>[Prefix]_[EntityID]_[Emotion]_[01-05]</c> compliance.</summary>
        public static bool IsValidAssetName(string assetName)
            => !string.IsNullOrEmpty(assetName) && AssetNamePattern.IsMatch(assetName);

        /// <summary>Parses a canonical asset name into its strongly typed components.</summary>
        public static bool TryParseAssetName(
            string assetName,
            out AudioAssetPrefix prefix,
            out string entityId,
            out Agent_VoiceMood emotion,
            out int tier)
        {
            prefix = AudioAssetPrefix.VOX;
            entityId = "";
            emotion = Agent_VoiceMood.Happy;
            tier = 1;
            if (string.IsNullOrEmpty(assetName)) return false;

            var match = AssetNamePattern.Match(assetName);
            if (!match.Success) return false;

            prefix = match.Groups[1].Value == "SFX" ? AudioAssetPrefix.SFX : AudioAssetPrefix.VOX;
            entityId = match.Groups[2].Value;
            if (!TryParseEmotion(match.Groups[3].Value, out emotion)) return false;
            tier = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        public static string NormalizeEntityId(string raw)
        {
            if (!string.IsNullOrEmpty(raw) && UpperCamelPattern.IsMatch(raw))
            {
                // Preserve intentional UpperCamelCase like "GoalPost", normalize ALL-CAPS like "MATT" -> "Matt".
                bool hasLower = false;
                for (int i = 0; i < raw.Length; i++)
                {
                    if (char.IsLower(raw[i])) { hasLower = true; break; }
                }
                if (hasLower || raw.Length == 1) return raw;
            }
            return Agent_RosterManifest.ToUpperCamelCase(raw);
        }

        // -- 3. Standardized Audio Ingestion Rules --------------------------------

        /// <summary>Validates file extension (.ogg or .wav), 48 kHz sample rate, -16 LUFS loudness, and -1.0 dBTP ceiling.</summary>
        public static bool ValidateIngestionSpec(
            string extension,
            int sampleRate,
            float measuredLufs,
            float measuredTruePeakDbtp,
            out string reason)
        {
            string ext = (extension ?? "").Trim().ToLowerInvariant();
            if (ext != ".ogg" && ext != ".wav")
            {
                reason = $"Unsupported audio format '{extension}'; expected .ogg (Vorbis) or .wav (PCM).";
                return false;
            }
            if (sampleRate != INGEST_SAMPLE_RATE)
            {
                reason = $"Sample rate {sampleRate} Hz does not match required {INGEST_SAMPLE_RATE} Hz (48 kHz).";
                return false;
            }
            if (float.IsNaN(measuredLufs) || float.IsInfinity(measuredLufs)
                || Mathf.Abs(measuredLufs - TARGET_LUFS) > LUFS_TOLERANCE)
            {
                reason = $"Integrated loudness {measuredLufs:0.0} LUFS outside {TARGET_LUFS:0.0} +/- {LUFS_TOLERANCE:0.0} LUFS.";
                return false;
            }
            if (float.IsNaN(measuredTruePeakDbtp) || float.IsInfinity(measuredTruePeakDbtp)
                || measuredTruePeakDbtp > TRUE_PEAK_CEILING_DBTP + 0.05f)
            {
                reason = $"True peak {measuredTruePeakDbtp:0.00} dBTP exceeds {TRUE_PEAK_CEILING_DBTP:0.0} dBTP ceiling.";
                return false;
            }
            reason = "OK";
            return true;
        }

        /// <summary>Estimates integrated loudness in LUFS using BS.1770-style K-weighted energy over active frames.</summary>
        public static float MeasureIntegratedLufs(float[] monoSamples, int sampleRate = INGEST_SAMPLE_RATE)
        {
            if (monoSamples == null || monoSamples.Length == 0) return -120f;
            // Light high-pass pre-emphasis approximating K-weighting shelving/HPF for mono speech & SFX.
            double sumSq = 0.0;
            int activeCount = 0;
            float prev = 0f;
            float hpCoeff = Mathf.Clamp(1f - (2f * Mathf.PI * 60f / Mathf.Max(8000, sampleRate)), 0.85f, 0.998f);
            float yPrev = 0f;

            for (int i = 0; i < monoSamples.Length; i++)
            {
                float x = monoSamples[i];
                float y = hpCoeff * (yPrev + x - prev);
                prev = x;
                yPrev = y;
                double e = (double)y * y;
                if (e > 1e-7) // absolute gate (~-70 dBFS)
                {
                    sumSq += e;
                    activeCount++;
                }
            }

            if (activeCount == 0) return -120f;
            double meanSquare = sumSq / activeCount;
            return (float)(-0.691 + 10.0 * Math.Log10(Math.Max(1e-12, meanSquare)));
        }

        /// <summary>Measures peak amplitude in dBTP (with 2x linear interpolation check for inter-sample peaks).</summary>
        public static float MeasureTruePeakDbtp(float[] monoSamples)
        {
            if (monoSamples == null || monoSamples.Length == 0) return -120f;
            float peak = 0f;
            for (int i = 0; i < monoSamples.Length; i++)
            {
                float a = Mathf.Abs(monoSamples[i]);
                if (a > peak) peak = a;
                if (i + 1 < monoSamples.Length)
                {
                    float mid = Mathf.Abs(0.5f * (monoSamples[i] + monoSamples[i + 1]));
                    if (mid > peak) peak = mid;
                }
            }
            if (peak <= 1e-9f) return -120f;
            return 20f * Mathf.Log10(peak);
        }

        /// <summary>
        /// Normalizes <paramref name="samples"/> in-place to <see cref="TARGET_LUFS"/> (-16 LUFS)
        /// with a smooth true-peak limiter capped strictly at <see cref="TRUE_PEAK_CEILING_DBTP"/> (-1.0 dBTP).
        /// </summary>
        public static void NormalizeToIngestSpec(float[] samples, int sampleRate = INGEST_SAMPLE_RATE)
        {
            if (samples == null || samples.Length == 0) return;
            float currentLufs = MeasureIntegratedLufs(samples, sampleRate);
            if (currentLufs <= -100f) return;

            float gainDb = Mathf.Clamp(TARGET_LUFS - currentLufs, -24f, 30f);
            float gain = Mathf.Pow(10f, gainDb / 20f);
            float ceiling = TRUE_PEAK_CEILING_LINEAR;

            for (int i = 0; i < samples.Length; i++)
            {
                float v = samples[i] * gain;
                // Soft-knee ceiling limiter preserving -1.0 dBTP headroom cleanly.
                if (Mathf.Abs(v) > ceiling * 0.85f)
                {
                    float sign = Mathf.Sign(v);
                    float abs = Mathf.Abs(v);
                    float knee = ceiling * 0.85f;
                    float excess = (abs - knee) / Mathf.Max(1e-5f, ceiling - knee);
                    v = sign * (knee + (ceiling - knee) * (float)Math.Tanh(excess));
                }
                samples[i] = Mathf.Clamp(v, -ceiling, ceiling);
            }
        }

        // -- 4. O(1) Runtime Asset Lookup Table Built at Boot ---------------------

        public sealed class MatrixAssetEntry
        {
            public string CanonicalName;
            public AudioAssetPrefix Prefix;
            public string EntityId;
            public Agent_VoiceMood Emotion;
            public int Tier;
            public string ResourcePath;
            public bool ExistsInManifest;
        }

        public sealed class MatrixLookupTable
        {
            readonly Dictionary<ulong, MatrixAssetEntry> _slots = new();

            public int Count => _slots.Count;

            public static ulong PackKey(AudioAssetPrefix prefix, string entityId, Agent_VoiceMood emotion, int tier)
            {
                string canonicalEntity = NormalizeEntityId(entityId);
                uint hash = Agent_VoiceSynth.NameSeed(canonicalEntity);
                ulong p = (ulong)(prefix == AudioAssetPrefix.SFX ? 1u : 0u) & 0x3UL;
                ulong e = (ulong)((int)emotion & 0x7);
                ulong t = (ulong)(Mathf.Clamp(tier, 1, INTENSITY_TIERS) & 0x7);
                return ((ulong)hash << 16) | (p << 8) | (e << 4) | t;
            }

            public void Register(MatrixAssetEntry entry)
            {
                if (entry == null) return;
                ulong key = PackKey(entry.Prefix, entry.EntityId, entry.Emotion, entry.Tier);
                _slots[key] = entry;
            }

            /// <summary>Strict O(1) dictionary lookup. Never probes the filesystem at runtime.</summary>
            public bool TryLookup(AudioAssetPrefix prefix, string entityId, Agent_VoiceMood emotion, int tier, out MatrixAssetEntry entry)
                => _slots.TryGetValue(PackKey(prefix, entityId, emotion, tier), out entry);

            /// <summary>Builds the entire boot lookup table once from the shipped voice manifest and optional SFX entries.</summary>
            public static MatrixLookupTable BuildFromManifest(
                Agent_VoiceManifest.Manifest manifest,
                IEnumerable<MatrixAssetEntry> extraEntries = null)
            {
                var table = new MatrixLookupTable();
                if (manifest != null && manifest.characters != null)
                {
                    for (int c = 0; c < manifest.characters.Count; c++)
                    {
                        var ch = manifest.characters[c];
                        if (ch == null || string.IsNullOrEmpty(ch.id)) continue;
                        string entityId = NormalizeEntityId(ch.id);

                        foreach (Agent_VoiceMood mood in Enum.GetValues(typeof(Agent_VoiceMood)))
                        {
                            for (int tier = 1; tier <= INTENSITY_TIERS; tier++)
                            {
                                var clip = ch.ClipFor(mood, tier);
                                string resPath = clip != null && !string.IsNullOrEmpty(clip.file)
                                    ? Agent_VoiceManifest.ResourcePathOf(clip.file)
                                    : $"Voices/{FormatAssetName(AudioAssetPrefix.VOX, entityId, mood, tier)}";
                                bool exists = clip != null && clip.exists;
                                table.Register(new MatrixAssetEntry
                                {
                                    CanonicalName = FormatAssetName(AudioAssetPrefix.VOX, entityId, mood, tier),
                                    Prefix = AudioAssetPrefix.VOX,
                                    EntityId = entityId,
                                    Emotion = mood,
                                    Tier = tier,
                                    ResourcePath = resPath,
                                    ExistsInManifest = exists,
                                });
                            }
                        }
                    }
                }

                if (extraEntries != null)
                {
                    foreach (var extra in extraEntries) table.Register(extra);
                }

                return table;
            }
        }

        static MatrixLookupTable _bootTable;

        /// <summary>Returns the boot-built O(1) lookup table (lazily constructed once from manifest).</summary>
        public static MatrixLookupTable RuntimeLookup
            => _bootTable ??= MatrixLookupTable.BuildFromManifest(Agent_VoiceManifest.Loaded);

        /// <summary>Rebuilds the O(1) table explicitly at boot or after manifest reload.</summary>
        public static MatrixLookupTable RebuildLookupAtBoot(
            Agent_VoiceManifest.Manifest manifest = null,
            IEnumerable<MatrixAssetEntry> extraEntries = null)
        {
            _bootTable = MatrixLookupTable.BuildFromManifest(manifest ?? Agent_VoiceManifest.Loaded, extraEntries);
            return _bootTable;
        }

        // -- 5. Deterministic Procedural Fallback Synthesizer (48 kHz) ------------

        /// <summary>
        /// Deterministic procedural audio fallback rendered at <c>48 kHz</c> and normalized to
        /// <c>-16 LUFS</c> / <c>-1.0 dBTP</c>, parameterized by Prefix (<c>VOX</c>/<c>SFX</c>),
        /// <paramref name="entityId"/>, <paramref name="emotion"/>, and intensity tier <c>1..5</c>.
        /// </summary>
        public static float[] RenderFallback48k(
            AudioAssetPrefix prefix,
            string entityId,
            Agent_VoiceMood emotion,
            int tier)
        {
            int lvl = Mathf.Clamp(tier, 1, INTENSITY_TIERS);
            float intensity01 = (lvl - 1f) / (INTENSITY_TIERS - 1f);
            string canonical = FormatAssetName(prefix, entityId, emotion, lvl);
            uint rng = Agent_VoiceSynth.NameSeed(canonical);
            if (rng == 0) rng = 1u;

            float durationSec = prefix == AudioAssetPrefix.SFX
                ? Mathf.Lerp(0.14f, 0.34f, intensity01)
                : Mathf.Lerp(0.20f, 0.48f, intensity01);
            int sampleCount = Mathf.Max(256, Mathf.RoundToInt(durationSec * INGEST_SAMPLE_RATE));
            var samples = new float[sampleCount];

            // Emotion-specific pitch envelope (Hz) and formant/filter sweep endpoints (Hz).
            float entityPitchScale = 0.82f + ((Agent_VoiceSynth.NameSeed(NormalizeEntityId(entityId)) % 100u) / 100f) * 0.42f;
            GetEmotionSynthParams(emotion, intensity01,
                out float f0Start, out float f0End,
                out float filterStartHz, out float filterEndHz,
                out float attackFrac, out float roughness);

            f0Start *= entityPitchScale;
            f0End *= entityPitchScale;

            float dt = 1f / INGEST_SAMPLE_RATE;
            float phase = 0f;
            float lpState = 0f;
            float bpState1 = 0f, bpState2 = 0f;
            float vibFreq = emotion == Agent_VoiceMood.Celebrate ? 6.8f : emotion == Agent_VoiceMood.Angry ? 9.5f : 5.2f;

            for (int i = 0; i < sampleCount; i++)
            {
                float u = i / (float)Mathf.Max(1, sampleCount - 1);
                float t = i * dt;

                // Amplitude contour: snappy attack + shaped decay/sustain per intensity.
                float attack = u < attackFrac ? (u / Mathf.Max(0.001f, attackFrac)) : 1f;
                float release = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Max(0f, u - attackFrac) / Mathf.Max(0.001f, 1f - attackFrac)),
                    Mathf.Lerp(1.6f, 0.85f, intensity01));
                float ampContour = attack * release;

                // Pitch envelope with subtle vibrato & micro-jitter.
                float vib = 1f + (0.015f + 0.025f * intensity01) * Mathf.Sin(2f * Mathf.PI * vibFreq * t);
                float f0 = Mathf.Lerp(f0Start, f0End, u) * vib;
                phase += f0 * dt;
                if (phase >= 1f) phase -= 1f;

                float noise = NextNoise(ref rng);
                float source;
                if (prefix == AudioAssetPrefix.SFX)
                {
                    // Non-vocal SFX: modal sine triad + transient noise burst.
                    float modal = Mathf.Sin(2f * Mathf.PI * phase) * 0.55f
                        + Mathf.Sin(2f * Mathf.PI * phase * 2.41f) * 0.30f
                        + Mathf.Sin(2f * Mathf.PI * phase * 3.77f) * 0.15f;
                    float transient = u < 0.15f ? noise * (1f - u / 0.15f) : noise * 0.08f;
                    source = modal + transient * (0.45f + 0.45f * roughness);
                }
                else
                {
                    // Vocal fallback: glottal sawtooth + breath/grit noise.
                    float glottal = 2f * phase - 1f;
                    lpState += 0.22f * (glottal - lpState);
                    source = lpState * (1f - 0.25f * roughness) + noise * (0.08f + 0.26f * roughness);
                }

                // Time-varying resonant formant/filter sweep (2-pole state-variable band-pass).
                float fc = Mathf.Clamp(Mathf.Lerp(filterStartHz, filterEndHz, u), 180f, 6500f);
                float f = 2f * Mathf.Sin(Mathf.PI * fc * dt);
                float q = Mathf.Lerp(0.45f, 0.20f, intensity01);
                float hp = source - bpState2 - q * bpState1;
                bpState1 += f * hp;
                bpState2 += f * bpState1;

                float filtered = prefix == AudioAssetPrefix.SFX
                    ? (bpState1 * 0.72f + bpState2 * 0.28f)
                    : (bpState1 * 0.85f + source * 0.15f);

                samples[i] = filtered * ampContour;
            }

            NormalizeToIngestSpec(samples, INGEST_SAMPLE_RATE);
            return samples;
        }

        /// <summary>Creates a 48 kHz mono Unity <see cref="AudioClip"/> from <see cref="RenderFallback48k"/>.</summary>
        public static AudioClip RenderFallbackClip(
            AudioAssetPrefix prefix,
            string entityId,
            Agent_VoiceMood emotion,
            int tier)
        {
            float[] pcm = RenderFallback48k(prefix, entityId, emotion, tier);
            string name = FormatAssetName(prefix, entityId, emotion, tier);
            var clip = AudioClip.Create(name, pcm.Length, 1, INGEST_SAMPLE_RATE, false);
            clip.SetData(pcm, 0);
            return clip;
        }

        static void GetEmotionSynthParams(
            Agent_VoiceMood emotion,
            float intensity01,
            out float f0Start, out float f0End,
            out float filterStartHz, out float filterEndHz,
            out float attackFrac, out float roughness)
        {
            switch (emotion)
            {
                case Agent_VoiceMood.Angry:
                    f0Start = Mathf.Lerp(110f, 155f, intensity01);
                    f0End = Mathf.Lerp(85f, 105f, intensity01);
                    filterStartHz = Mathf.Lerp(650f, 1200f, intensity01);
                    filterEndHz = Mathf.Lerp(420f, 760f, intensity01);
                    attackFrac = 0.04f;
                    roughness = Mathf.Lerp(0.35f, 0.85f, intensity01);
                    break;
                case Agent_VoiceMood.Happy:
                    f0Start = Mathf.Lerp(150f, 220f, intensity01);
                    f0End = Mathf.Lerp(195f, 300f, intensity01);
                    filterStartHz = Mathf.Lerp(800f, 1300f, intensity01);
                    filterEndHz = Mathf.Lerp(1300f, 2200f, intensity01);
                    attackFrac = 0.08f;
                    roughness = Mathf.Lerp(0.08f, 0.22f, intensity01);
                    break;
                case Agent_VoiceMood.Hurt:
                    f0Start = Mathf.Lerp(190f, 280f, intensity01);
                    f0End = Mathf.Lerp(105f, 130f, intensity01);
                    filterStartHz = Mathf.Lerp(1100f, 1800f, intensity01);
                    filterEndHz = Mathf.Lerp(480f, 650f, intensity01);
                    attackFrac = 0.02f;
                    roughness = Mathf.Lerp(0.25f, 0.70f, intensity01);
                    break;
                case Agent_VoiceMood.Insult:
                    f0Start = Mathf.Lerp(145f, 185f, intensity01);
                    f0End = Mathf.Lerp(120f, 210f, intensity01);
                    filterStartHz = Mathf.Lerp(950f, 1600f, intensity01);
                    filterEndHz = Mathf.Lerp(1450f, 2400f, intensity01);
                    attackFrac = 0.06f;
                    roughness = Mathf.Lerp(0.22f, 0.55f, intensity01);
                    break;
                case Agent_VoiceMood.Celebrate:
                default:
                    f0Start = Mathf.Lerp(175f, 260f, intensity01);
                    f0End = Mathf.Lerp(260f, 410f, intensity01);
                    filterStartHz = Mathf.Lerp(900f, 1500f, intensity01);
                    filterEndHz = Mathf.Lerp(1800f, 3000f, intensity01);
                    attackFrac = 0.05f;
                    roughness = Mathf.Lerp(0.12f, 0.35f, intensity01);
                    break;
            }
        }

        static float NextNoise(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return ((state & 0x00FFFFFFu) / 16777216f) * 2f - 1f;
        }

        // -- 6. Concurrency Limiter, Cooldowns, and Priority Interruption ---------

        public sealed class VoicePlaybackScheduler
        {
            public sealed class ActiveSlot
            {
                public int ChannelIndex;
                public string EntityId;
                public Agent_VoiceMood Emotion;
                public int Tier;
                public float StartedAt;
                public float EndsAt;
                public bool Active;
            }

            readonly ActiveSlot[] _slots;
            readonly Dictionary<string, float> _entityCooldownUntil = new(StringComparer.OrdinalIgnoreCase);
            readonly float _cooldownSeconds;

            public int MaxConcurrent => _slots.Length;
            public float CooldownSeconds => _cooldownSeconds;

            public VoicePlaybackScheduler(int maxConcurrent = DEFAULT_MAX_CONCURRENT, float cooldownSeconds = DEFAULT_ENTITY_COOLDOWN)
            {
                int count = Mathf.Clamp(maxConcurrent, 1, 16);
                _cooldownSeconds = Mathf.Max(0f, cooldownSeconds);
                _slots = new ActiveSlot[count];
                for (int i = 0; i < count; i++) _slots[i] = new ActiveSlot { ChannelIndex = i };
            }

            /// <summary>Counts active non-expired playback channels at <paramref name="nowSeconds"/>.</summary>
            public int ActiveCount(float nowSeconds)
            {
                PruneExpired(nowSeconds);
                int count = 0;
                for (int i = 0; i < _slots.Length; i++) if (_slots[i].Active) count++;
                return count;
            }

            /// <summary>
            /// Attempts to acquire a playback channel for <paramref name="entityId"/> at <paramref name="tier"/> (1..5).
            /// Enforces per-entity cooldowns and concurrency limits; high-intensity cues (<c>04</c>-<c>05</c>)
            /// preempt the lowest-intensity active lower-priority (<c>01</c>-<c>03</c>) slot cleanly.
            /// </summary>
            public bool TryAcquire(
                string entityId,
                Agent_VoiceMood emotion,
                int tier,
                float durationSeconds,
                float nowSeconds,
                out int channelIndex,
                out bool preempted)
            {
                channelIndex = -1;
                preempted = false;
                string key = NormalizeEntityId(entityId);
                int lvl = Mathf.Clamp(tier, 1, INTENSITY_TIERS);
                bool highPriority = lvl >= HIGH_PRIORITY_MIN_TIER;
                PruneExpired(nowSeconds);

                // Per-entity cooldown guard: high-intensity (04-05) cues can break through a low-tier cooldown,
                // but never spam another 04-05 cue from the exact same entity inside the cooldown window.
                if (_entityCooldownUntil.TryGetValue(key, out float readyAt) && nowSeconds < readyAt)
                {
                    bool sameEntityHighActive = false;
                    for (int i = 0; i < _slots.Length; i++)
                    {
                        if (_slots[i].Active
                            && string.Equals(_slots[i].EntityId, key, StringComparison.OrdinalIgnoreCase)
                            && _slots[i].Tier >= HIGH_PRIORITY_MIN_TIER)
                        {
                            sameEntityHighActive = true;
                            break;
                        }
                    }
                    if (!highPriority || sameEntityHighActive) return false;
                }

                // 1. Prefer an idle channel.
                for (int i = 0; i < _slots.Length; i++)
                {
                    if (!_slots[i].Active)
                    {
                        AssignSlot(i, key, emotion, lvl, durationSeconds, nowSeconds);
                        channelIndex = i;
                        return true;
                    }
                }

                // 2. All channels busy: only high-intensity (04-05) cues may preempt strictly lower-intensity cues.
                if (!highPriority) return false;

                int victim = -1;
                int lowestTier = int.MaxValue;
                float oldestStart = float.MaxValue;
                for (int i = 0; i < _slots.Length; i++)
                {
                    var s = _slots[i];
                    if (s.Tier >= lvl) continue; // never preempt equal or higher intensity
                    if (s.Tier < lowestTier || (s.Tier == lowestTier && s.StartedAt < oldestStart))
                    {
                        lowestTier = s.Tier;
                        oldestStart = s.StartedAt;
                        victim = i;
                    }
                }

                if (victim < 0) return false;

                AssignSlot(victim, key, emotion, lvl, durationSeconds, nowSeconds);
                channelIndex = victim;
                preempted = true;
                return true;
            }

            /// <summary>Headroom gain multiplier preventing bus clipping when multiple voices overlap.</summary>
            public float OverlapGain(float nowSeconds)
            {
                int active = Mathf.Max(1, ActiveCount(nowSeconds));
                return 1f / Mathf.Sqrt(active);
            }

            public ActiveSlot GetSlot(int channelIndex)
                => channelIndex >= 0 && channelIndex < _slots.Length ? _slots[channelIndex] : null;

            public void Reset()
            {
                _entityCooldownUntil.Clear();
                for (int i = 0; i < _slots.Length; i++) _slots[i].Active = false;
            }

            void PruneExpired(float nowSeconds)
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    if (_slots[i].Active && nowSeconds >= _slots[i].EndsAt) _slots[i].Active = false;
                }
            }

            void AssignSlot(int index, string entityId, Agent_VoiceMood emotion, int tier, float durationSeconds, float nowSeconds)
            {
                var slot = _slots[index];
                slot.EntityId = entityId;
                slot.Emotion = emotion;
                slot.Tier = tier;
                slot.StartedAt = nowSeconds;
                slot.EndsAt = nowSeconds + Mathf.Max(0.05f, durationSeconds);
                slot.Active = true;
                _entityCooldownUntil[entityId] = nowSeconds + _cooldownSeconds;
            }
        }
    }
}
