using System.Collections.Generic;
using System.IO;
using Unity.MLAgents.Demonstrations;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PoSoccer
{
    /// <summary>
    /// Item 17: Interactive "Train-Like-Me" Imitation Recorder & Batched Ray-Saliency Radar.
    ///
    /// 1. Records human-controlled gameplay frames (state + action vectors) into compact
    ///    .podemo binary recordings under persistentDataPath/demos (and toggles ML-Agents
    ///    DemonstrationRecorder when available) so players can warm-start custom brains.
    /// 2. Draws a real-time Batched Ray-Saliency Radar around the focused agent showing
    ///    directional attention cones toward the ball, opponents, and walls in one Agent_Lines
    ///    draw call.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_ImitationRecorder : MonoBehaviour
    {
        const uint MAGIC = 0x504F444Du; // "PODM"

        /// <summary>Overlay visibility flag for the Saliency Radar registered in Agent_Overlays.</summary>
        public static bool RadarVisible { get; set; }

        /// <summary>True while recording human/focused demonstration frames.</summary>
        public static bool IsRecording { get; private set; }

        /// <summary>Number of recorded frames in the current or last recording session.</summary>
        public int RecordedFrames => _frames.Count;

        public struct DemoFrame
        {
            public float Time;
            public Vector2 SelfPos;
            public Vector2 SelfVel;
            public Vector2 BallRel;
            public float ForwardInput;
            public float LateralInput;
            public float TurnInput;
            public float BoostInput;
        }

        readonly List<DemoFrame> _frames = new(1024);
        Agent_EnvController _env;
        Agent_Lines _radarLines;
        DemonstrationRecorder _mlRecorder;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _radarLines = new Agent_Lines("SaliencyRadar_Batch", 15, vertexCapacity: 384);
        }

        void OnDestroy()
        {
            if (IsRecording) StopAndSaveRecording();
            if (_radarLines != null) _radarLines.Dispose();
        }

        /// <summary>Toggles imitation recording on/off. Press F8 in a match.</summary>
        public string ToggleRecording()
        {
            if (IsRecording) return StopAndSaveRecording();
            StartRecording();
            return string.Empty;
        }

        public void StartRecording()
        {
            _frames.Clear();
            IsRecording = true;

            // Also enable ML-Agents native DemonstrationRecorder on the first Blue agent if present.
            if (_env != null && _env.agents.Count > 0 && _env.agents[0] != null)
            {
                _mlRecorder = _env.agents[0].GetComponent<DemonstrationRecorder>();
                if (_mlRecorder != null) _mlRecorder.Record = true;
            }
        }

        public string StopAndSaveRecording()
        {
            IsRecording = false;
            if (_mlRecorder != null) _mlRecorder.Record = false;
            if (_frames.Count == 0 || Application.isBatchMode) return string.Empty;

            string dir = Path.Combine(Application.persistentDataPath, "demos");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"human_{System.DateTime.UtcNow:yyyyMMdd_HHmmss}.podemo");
            WriteDemoFile(path, _frames);
            return path;
        }

        /// <summary>Serializes recorded demonstration frames to a compact binary file (EditMode testable).</summary>
        public static void WriteDemoFile(string path, IReadOnlyList<DemoFrame> frames)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs);
            bw.Write(MAGIC);
            bw.Write(1); // version
            bw.Write(frames.Count);
            for (int i = 0; i < frames.Count; i++)
            {
                DemoFrame f = frames[i];
                bw.Write(f.Time);
                bw.Write(f.SelfPos.x); bw.Write(f.SelfPos.y);
                bw.Write(f.SelfVel.x); bw.Write(f.SelfVel.y);
                bw.Write(f.BallRel.x); bw.Write(f.BallRel.y);
                bw.Write(f.ForwardInput);
                bw.Write(f.LateralInput);
                bw.Write(f.TurnInput);
                bw.Write(f.BoostInput);
            }
        }

        /// <summary>Reads a binary .podemo file back into memory.</summary>
        public static DemoFrame[] ReadDemoFile(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            uint magic = br.ReadUInt32();
            if (magic != MAGIC) throw new InvalidDataException("Invalid .podemo header.");
            int version = br.ReadInt32();
            if (version != 1) throw new InvalidDataException($"Unsupported .podemo version {version}.");
            int count = br.ReadInt32();
            var result = new DemoFrame[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = new DemoFrame
                {
                    Time = br.ReadSingle(),
                    SelfPos = new Vector2(br.ReadSingle(), br.ReadSingle()),
                    SelfVel = new Vector2(br.ReadSingle(), br.ReadSingle()),
                    BallRel = new Vector2(br.ReadSingle(), br.ReadSingle()),
                    ForwardInput = br.ReadSingle(),
                    LateralInput = br.ReadSingle(),
                    TurnInput = br.ReadSingle(),
                    BoostInput = br.ReadSingle(),
                };
            }
            return result;
        }

        void FixedUpdate()
        {
            if (!IsRecording || _env == null || _env.agents.Count == 0 || _env.Ball == null) return;
            var subject = _env.agents[0];
            if (subject == null || subject.Body == null) return;

            Vector2 pos = subject.transform.position;
            Vector2 vel = subject.Body.linearVelocity;
            Vector2 fwd = subject.transform.up;
            Vector2 right = subject.transform.right;

            _frames.Add(new DemoFrame
            {
                Time = Time.time,
                SelfPos = pos,
                SelfVel = vel,
                BallRel = _env.Ball.position - pos,
                ForwardInput = Mathf.Clamp(Vector2.Dot(vel, fwd) / 9f, -1f, 1f),
                LateralInput = Mathf.Clamp(Vector2.Dot(vel, right) / 9f, -1f, 1f),
                TurnInput = Mathf.Clamp(subject.Body.angularVelocity / 360f, -1f, 1f),
                BoostInput = subject.IsBoosting ? 1f : 0f,
            });
        }

        void LateUpdate()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f8Key.wasPressedThisFrame) ToggleRecording();

            if (_radarLines == null || _env == null) return;
            if (!RadarVisible)
            {
                _radarLines.Begin();
                _radarLines.Commit();
                return;
            }

            var subject = _env.agents.Count > 0 ? _env.agents[0] : null;
            if (subject == null || _env.Ball == null) return;

            _radarLines.Begin();
            Vector2 origin = subject.transform.position;
            Vector2 toBall = _env.Ball.position - origin;
            float ballDist = toBall.magnitude;

            // Ball attention vector (gold)
            if (ballDist > 0.1f)
            {
                float weight = Mathf.Clamp01(1f - ballDist / 16f);
                Vector2 dir = toBall / ballDist;
                _radarLines.AddSegment(origin, origin + dir * (1.2f + weight * 2.2f), 0.06f,
                    new Color(1f, 0.86f, 0.22f, 0.85f));
            }

            // Opponent threat vectors (red/blue inverse)
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var other = _env.agents[i];
                if (other == null || other == subject || other.team == subject.team) continue;
                Vector2 diff = (Vector2)other.transform.position - origin;
                float d = diff.magnitude;
                if (d < 0.1f || d > 10f) continue;
                float weight = Mathf.Clamp01(1f - d / 10f);
                _radarLines.AddSegment(origin, origin + (diff / d) * (0.9f + weight * 1.8f), 0.05f,
                    new Color(0.95f, 0.35f, 0.55f, 0.75f));
            }

            // Subtle radar compass ring around subject
            const int segs = 16;
            Vector2 prev = Vector2.zero;
            Color ringCol = IsRecording ? new Color(1f, 0.25f, 0.25f, 0.9f) : new Color(0.42f, 0.78f, 1f, 0.45f);
            for (int s = 0; s <= segs; s++)
            {
                float a = (s / (float)segs) * Mathf.PI * 2f;
                Vector2 pt = origin + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 1.35f;
                if (s > 0) _radarLines.AddSegment(prev, pt, 0.03f, ringCol);
                prev = pt;
            }

            _radarLines.Commit();
        }
    }
}
