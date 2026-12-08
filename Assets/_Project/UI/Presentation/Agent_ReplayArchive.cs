using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PoSoccer
{
    /// <summary>
    /// Item 19: Compact Binary Full-Match Replay Archive & One-Click Highlight Clip Exporter.
    ///
    /// Captures the full match at 20 Hz using quantized 16-bit fixed-point coordinates and
    /// 8-bit headings (~20-40 bytes/frame), records timeline markers (Goal, BigShot, PostHit),
    /// writes/reads .poreplay binary archives, and triggers WebGL WebM highlight recording via
    /// PoClipExport.jslib (F9 hotkey or public API).
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_ReplayArchive : MonoBehaviour
    {
        const uint MAGIC = 0x504F5250u; // "PORP"
        const float POS_QUANT = 256f;   // 1/256 m (~4 mm) precision across +/-127 m
        const float SAMPLE_INTERVAL = 0.05f; // 20 Hz

        public enum MarkerKind : byte
        {
            GoalBlue = 1,
            GoalRed = 2,
            BigShot = 3,
            PostHit = 4,
        }

        public struct Marker
        {
            public float Time;
            public MarkerKind Kind;
            public float Meta;
        }

        public struct QuantizedPose
        {
            public short X;
            public short Y;
            public byte AngleByte;

            public static QuantizedPose Pack(Vector2 pos, float angleDeg)
            {
                short qx = (short)Mathf.Clamp(Mathf.RoundToInt(pos.x * POS_QUANT), short.MinValue, short.MaxValue);
                short qy = (short)Mathf.Clamp(Mathf.RoundToInt(pos.y * POS_QUANT), short.MinValue, short.MaxValue);
                float norm = Mathf.Repeat(angleDeg, 360f) / 360f;
                return new QuantizedPose { X = qx, Y = qy, AngleByte = (byte)Mathf.Clamp(Mathf.RoundToInt(norm * 255f), 0, 255) };
            }

            public Vector2 UnpackPosition() => new Vector2(X / POS_QUANT, Y / POS_QUANT);
            public float UnpackAngleDeg() => (AngleByte / 255f) * 360f;
        }

        public sealed class ArchiveData
        {
            public int SlotCount;
            public readonly List<float> Timestamps = new();
            public readonly List<QuantizedPose> Poses = new(); // flat: frameIndex * SlotCount + slot
            public readonly List<Marker> Markers = new();

            public int FrameCount => Timestamps.Count;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int PoClip_ToggleRecord(string filename);
#endif

        /// <summary>True while WebGL MediaRecorder highlight capture is active.</summary>
        public static bool IsExportingClip { get; private set; }

        /// <summary>Live full-match archive accumulating frames during the current match.</summary>
        public ArchiveData CurrentArchive => _archive;

        Agent_EnvController _env;
        ArchiveData _archive;
        float _sampleAccum;
        float _matchClock;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            int slots = 1 + (_env != null ? _env.agents.Count : 0);
            _archive = new ArchiveData { SlotCount = slots };

            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (_archive == null || !winner.HasValue) return;
            _archive.Markers.Add(new Marker
            {
                Time = _matchClock,
                Kind = winner.Value == Agent_Soccer.Team.Blue ? MarkerKind.GoalBlue : MarkerKind.GoalRed,
                Meta = 1f,
            });
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null || _archive == null || _env == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 8.5f) return;
            Vector2 point = col.contactCount > 0 ? col.GetContact(0).point : (Vector2)transform.position;
            bool isWall = col.gameObject.GetComponent<Agent_Soccer>() == null;
            if (isWall && Mathf.Abs(point.x - transform.position.x) <= _env.CurrentGoalWidth * 0.65f)
            {
                _archive.Markers.Add(new Marker { Time = _matchClock, Kind = MarkerKind.PostHit, Meta = speed });
            }
            else if (!isWall)
            {
                _archive.Markers.Add(new Marker { Time = _matchClock, Kind = MarkerKind.BigShot, Meta = speed });
            }
        }

        void FixedUpdate()
        {
            if (_archive == null || _env == null || Agent_TimeFreeze.IsFrozen) return;
            _matchClock += Time.fixedDeltaTime;
            _sampleAccum += Time.fixedDeltaTime;
            if (_sampleAccum < SAMPLE_INTERVAL) return;
            _sampleAccum -= SAMPLE_INTERVAL;

            // Cap at 12,000 frames (~10 minutes) so memory stays bounded.
            if (_archive.FrameCount >= 12000) return;

            _archive.Timestamps.Add(_matchClock);
            Vector2 ballPos = _env.Ball != null ? _env.Ball.position : Vector2.zero;
            float ballRot = _env.Ball != null ? _env.Ball.rotation : 0f;
            _archive.Poses.Add(QuantizedPose.Pack(ballPos, ballRot));

            int agentsWanted = _archive.SlotCount - 1;
            for (int i = 0; i < agentsWanted; i++)
            {
                var agent = i < _env.agents.Count ? _env.agents[i] : null;
                if (agent != null)
                {
                    _archive.Poses.Add(QuantizedPose.Pack(agent.transform.position, agent.transform.eulerAngles.z));
                }
                else
                {
                    _archive.Poses.Add(default);
                }
            }
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f9Key.wasPressedThisFrame)
            {
                ToggleWebHighlightClip();
            }
        }

        /// <summary>Starts or stops browser WebM highlight clip recording on WebGL (or saves .poreplay on desktop).</summary>
        public string ToggleWebHighlightClip()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            string name = $"posoccer_{DateTime.UtcNow:yyyyMMdd_HHmmss}.webm";
            int state = PoClip_ToggleRecord(name);
            IsExportingClip = state == 1;
            return name;
#else
            return SaveCurrentArchiveToDisk();
#endif
        }

        public string SaveCurrentArchiveToDisk()
        {
            if (_archive == null || _archive.FrameCount == 0 || Application.isBatchMode) return string.Empty;
            string dir = Path.Combine(Application.persistentDataPath, "replays");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}.poreplay");
            byte[] bytes = Serialize(_archive);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        /// <summary>Serializes a full-match archive into a compact binary byte array (EditMode testable).</summary>
        public static byte[] Serialize(ArchiveData data)
        {
            using var ms = new MemoryStream(Mathf.Max(256, data.FrameCount * data.SlotCount * 5 + 64));
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(MAGIC);
                bw.Write((byte)1); // schema version
                bw.Write((ushort)data.SlotCount);
                bw.Write(data.FrameCount);
                bw.Write(data.Markers.Count);

                for (int f = 0; f < data.FrameCount; f++)
                {
                    bw.Write(data.Timestamps[f]);
                    int baseIdx = f * data.SlotCount;
                    for (int s = 0; s < data.SlotCount; s++)
                    {
                        QuantizedPose p = data.Poses[baseIdx + s];
                        bw.Write(p.X);
                        bw.Write(p.Y);
                        bw.Write(p.AngleByte);
                    }
                }

                for (int m = 0; m < data.Markers.Count; m++)
                {
                    Marker mk = data.Markers[m];
                    bw.Write(mk.Time);
                    bw.Write((byte)mk.Kind);
                    bw.Write(mk.Meta);
                }
            }
            return ms.ToArray();
        }

        /// <summary>Deserializes a binary .poreplay byte array back into an ArchiveData object.</summary>
        public static ArchiveData Deserialize(byte[] bytes)
        {
            using var ms = new MemoryStream(bytes);
            using var br = new BinaryReader(ms);
            uint magic = br.ReadUInt32();
            if (magic != MAGIC) throw new InvalidDataException("Invalid .poreplay magic header.");
            byte version = br.ReadByte();
            if (version != 1) throw new InvalidDataException($"Unsupported .poreplay version {version}.");

            int slots = br.ReadUInt16();
            int frames = br.ReadInt32();
            int markers = br.ReadInt32();

            var data = new ArchiveData { SlotCount = slots };
            for (int f = 0; f < frames; f++)
            {
                data.Timestamps.Add(br.ReadSingle());
                for (int s = 0; s < slots; s++)
                {
                    data.Poses.Add(new QuantizedPose
                    {
                        X = br.ReadInt16(),
                        Y = br.ReadInt16(),
                        AngleByte = br.ReadByte(),
                    });
                }
            }
            for (int m = 0; m < markers; m++)
            {
                data.Markers.Add(new Marker
                {
                    Time = br.ReadSingle(),
                    Kind = (MarkerKind)br.ReadByte(),
                    Meta = br.ReadSingle(),
                });
            }
            return data;
        }
    }
}
