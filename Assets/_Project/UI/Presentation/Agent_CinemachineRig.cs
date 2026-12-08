using Unity.Cinemachine;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 3: Broadcast Camera Director & Virtual Impulse Rig (com.unity.cinemachine 6.x).
    ///
    /// Maintains a live CinemachineTargetGroup covering the ball and contesting players,
    /// and drives damped physical camera impulses on high-speed shots, post ricochets,
    /// and goals. Works cooperatively with Agent_CameraFollow so all HUD-clear-band
    /// framing and portrait/landscape aspect tests remain intact.
    ///
    /// Presentation only; match scene only.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    [DefaultExecutionOrder(-45)]
    public sealed class Agent_CinemachineRig : MonoBehaviour
    {
        [Range(0f, 1f)] [SerializeField] private float _impulseScale = 0.28f;
        [SerializeField] private float _impulseDecay = 7.5f;
        [SerializeField] private bool _enableRig = true;

        /// <summary>Latest dynamic group centroid computed by CinemachineTargetGroup.</summary>
        public Vector3 GroupCentroid => _targetGroup != null ? _targetGroup.transform.position : transform.position;

        /// <summary>Current damped camera impulse offset in world metres.</summary>
        public Vector2 ImpulseOffset => _impulseOffset;

        /// <summary>Active CinemachineTargetGroup managed by this rig.</summary>
        public CinemachineTargetGroup TargetGroup => _targetGroup;

        Agent_EnvController _env;
        CinemachineTargetGroup _targetGroup;
        Camera _cam;
        Vector2 _impulseOffset;
        Vector2 _impulseVel;
        float _impulsePhase;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableRig || Agent_Presentation.IsHeadless || !Agent_Presentation.IsMatchScene(hud))
            {
                enabled = false;
                return;
            }

            _cam = Camera.main;
            BuildTargetGroup();

            if (_env != null) _env.EpisodeEnded += OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit += OnBallHit;
        }

        void OnDestroy()
        {
            if (_env != null) _env.EpisodeEnded -= OnEpisodeEnded;
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
        }

        void BuildTargetGroup()
        {
            var go = new GameObject("Broadcast_TargetGroup");
            go.transform.SetParent(transform, false);
            _targetGroup = go.AddComponent<CinemachineTargetGroup>();
            _targetGroup.UpdateMethod = CinemachineTargetGroup.UpdateMethods.LateUpdate;

            if (_env != null && _env.Ball != null)
            {
                _targetGroup.AddMember(_env.Ball.transform, 2.2f, 1.8f);
            }
            if (_env != null)
            {
                for (int i = 0; i < _env.agents.Count; i++)
                {
                    var agent = _env.agents[i];
                    if (agent != null) _targetGroup.AddMember(agent.transform, 0.75f, 1.1f);
                }
            }
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 5.5f) return;
            float mag = Mathf.Clamp01((speed - 5.5f) / 10f) * _impulseScale;
            if (col.gameObject.GetComponent<Agent_Soccer>() == null) mag *= 0.85f;
            TriggerImpulse(mag);
        }

        void OnEpisodeEnded(Agent_Soccer.Team? winner)
        {
            if (winner.HasValue)
            {
                TriggerImpulse(_impulseScale * 1.45f);
            }
        }

        /// <summary>Injects a damped broadcast camera shake impulse.</summary>
        public void TriggerImpulse(float magnitude)
        {
            _impulsePhase += 2.39996f; // golden angle so repeated hits never stack along one axis
            _impulseVel += new Vector2(Mathf.Cos(_impulsePhase), Mathf.Sin(_impulsePhase)) * (magnitude * 18f);
        }

        void LateUpdate()
        {
            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            if (_impulseOffset.sqrMagnitude < 1e-6f && _impulseVel.sqrMagnitude < 1e-6f)
            {
                _impulseOffset = Vector2.zero;
                _impulseVel = Vector2.zero;
                return;
            }

            // Critically-damped spring toward zero.
            float k = _impulseDecay * _impulseDecay;
            float c = 2f * _impulseDecay;
            Vector2 acc = -k * _impulseOffset - c * _impulseVel;
            _impulseVel += acc * dt;
            _impulseOffset += _impulseVel * dt;

            if (_cam == null) _cam = Camera.main;
            if (_cam != null && !Agent_TimeFreeze.IsFrozen)
            {
                Vector3 pos = _cam.transform.position;
                pos.x += _impulseOffset.x * dt * 8f;
                pos.y += _impulseOffset.y * dt * 8f;
                _cam.transform.position = pos;
            }
        }
    }
}
