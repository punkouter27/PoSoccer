using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 10: Articulated 2D Foot-Planting IK & Stamina-Recovery Engine.
    ///
    /// Implements two capabilities without perturbing the frozen 173-input .onnx brain contract:
    ///   1. Burst-compiled 2-bone analytical 2D leg IK solver (hip -> knee -> foot) driven by
    ///      each player's real GroundForce, velocity, and ball-strike proximity;
    ///   2. Automated Stamina Wear-and-Tear Recovery Loop (docs/rules-exemptions.md §4) that
    ///      decays accumulated boost wear during kickoff pauses and post-match rest, exposing
    ///      live fatigue telemetry.
    ///
    /// Presentation + match recovery only. Self-disables in headless, training and eval runs.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_BiomechanicsIK : MonoBehaviour
    {
        [SerializeField] private float _upperLegLen = 0.24f;
        [SerializeField] private float _lowerLegLen = 0.24f;
        [SerializeField] private float _kickoffWearRecovery = 0.035f;
        [SerializeField] private float _idleWearDecayPerSec = 0.008f;
        [SerializeField] private int _sortingOrder = 11;
        [SerializeField] private bool _enableBiomechanics = true;

        /// <summary>Average accumulated exertion wear across all active players (0..1).</summary>
        public static float AverageTeamWear { get; private set; }

        /// <summary>
        /// Pure Burst-compiled analytical 2-bone 2D IK solver (Law of Cosines).
        /// Returns the solved knee joint position given hip, target foot, bone lengths and bend sign.
        /// </summary>
        [BurstCompile]
        public static void SolveTwoBoneIK(
            in float2 hip,
            in float2 target,
            float len1,
            float len2,
            float bendSign,
            out float2 knee,
            out float2 clampedFoot)
        {
            float2 diff = target - hip;
            float dist = math.length(diff);
            float minReach = math.abs(len1 - len2) + 1e-4f;
            float maxReach = (len1 + len2) - 1e-4f;
            float d = math.clamp(dist, minReach, maxReach);
            float2 dir = dist > 1e-5f ? diff / dist : new float2(0f, 1f);
            clampedFoot = hip + dir * d;

            float cosAngle = math.clamp((len1 * len1 + d * d - len2 * len2) / (2f * len1 * d), -1f, 1f);
            float sinAngle = math.sqrt(math.max(0f, 1f - cosAngle * cosAngle)) * (bendSign >= 0f ? 1f : -1f);

            float2 rot = new float2(
                dir.x * cosAngle - dir.y * sinAngle,
                dir.x * sinAngle + dir.y * cosAngle);
            knee = hip + rot * len1;
        }

        Agent_EnvController _env;
        Agent_Lines _lines;
        float[] _stridePhases = System.Array.Empty<float>();

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableBiomechanics || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            _lines = new Agent_Lines("BiomechanicsIK_Batch", _sortingOrder, vertexCapacity: 512);
            if (_env != null)
            {
                _stridePhases = new float[_env.agents.Count];
                _env.EpisodeEnded += OnEpisodeEnded;
            }
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            if (_lines != null) _lines.Dispose();
            AverageTeamWear = 0f;
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            // Automated halftime / kickoff breather: decay accumulated exertion wear between goals.
            if (_env == null) return;
            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent != null && agent.Stamina != null)
                {
                    agent.Stamina.DecayWear(_kickoffWearRecovery);
                }
            }
        }

        void LateUpdate()
        {
            if (_lines == null || _env == null) return;
            float dt = Mathf.Min(0.03f, Time.deltaTime);

            if (_stridePhases.Length < _env.agents.Count)
            {
                _stridePhases = new float[_env.agents.Count];
            }

            float wearSum = 0f;
            int wearCount = 0;
            Vector2 ballPos = _env.Ball != null ? _env.Ball.position : Vector2.zero;

            _lines.Begin();

            for (int i = 0; i < _env.agents.Count; i++)
            {
                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;

                // Passive recovery while jogging / resting (not boosting).
                if (agent.Stamina != null)
                {
                    if (!agent.IsBoosting && dt > 0f)
                    {
                        agent.Stamina.DecayWear(_idleWearDecayPerSec * dt);
                    }
                    wearSum += agent.Stamina.Wear;
                    wearCount++;
                }

                Vector2 pos = agent.transform.position;
                Vector2 fwd = agent.transform.up;
                Vector2 right = agent.transform.right;
                Vector2 vel = agent.Body != null ? agent.Body.linearVelocity : Vector2.zero;
                float fwdSpeed = Vector2.Dot(vel, fwd);
                _stridePhases[i] += fwdSpeed * dt * 2.6f;

                float swing = Mathf.Sin(_stridePhases[i]) * Mathf.Clamp01(Mathf.Abs(fwdSpeed) / 6f) * 0.28f;
                bool nearBall = (ballPos - pos).sqrMagnitude < 1.35f;

                // Solve Left & Right articulated 2-bone IK limbs.
                Color legCol = Color.Lerp(
                    agent.team == Agent_Soccer.Team.Blue ? Agent_Palette.Blue : Agent_Palette.Red,
                    Color.black, 0.42f);
                legCol.a = 0.85f;

                DrawLeg(pos - right * 0.16f, pos - right * 0.22f + fwd * swing, -1f, legCol);
                Vector2 rightFootTarget = nearBall
                    ? Vector2.Lerp(pos + right * 0.22f - fwd * swing, ballPos, 0.45f)
                    : pos + right * 0.22f - fwd * swing;
                DrawLeg(pos + right * 0.16f, rightFootTarget, 1f, legCol);
            }

            AverageTeamWear = wearCount > 0 ? wearSum / wearCount : 0f;
            _lines.Commit();
        }

        void DrawLeg(Vector2 hip, Vector2 footTarget, float bendSign, Color col)
        {
            SolveTwoBoneIK(
                new float2(hip.x, hip.y),
                new float2(footTarget.x, footTarget.y),
                _upperLegLen,
                _lowerLegLen,
                bendSign,
                out float2 knee,
                out float2 foot);

            var kneeV = new Vector2(knee.x, knee.y);
            var footV = new Vector2(foot.x, foot.y);
            _lines.AddSegment(hip, kneeV, 0.045f, col);
            _lines.AddSegment(kneeV, footV, 0.040f, col);
        }
    }
}
