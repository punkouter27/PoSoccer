using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Item 9: 2D Softbody Squash-and-Stretch Impulse Deformation (Unreal Softbody equivalent).
    ///
    /// Renders volume-preserving elastic softbody deformation rings around the ball and
    /// active players whenever high-impulse kicks, wall rebounds, or player tackles occur.
    ///
    /// Strictly visual-only (never mutates Rigidbody2D or collider Transform.localScale)
    /// so every trained .onnx brain sees bit-identical collision geometry.
    /// </summary>
    [RequireComponent(typeof(Agent_EnvController))]
    public sealed class Agent_Softbody2D : MonoBehaviour
    {
        const int RING_SEGMENTS = 14;

        [SerializeField] private int _sortingOrder = 15;
        [SerializeField] private float _springStiffness = 190f;
        [SerializeField] private float _springDamping = 14f;
        [SerializeField] private bool _enableSoftbody = true;

        /// <summary>Pure spring-mass 1D volume-preserving squash state (EditMode testable).</summary>
        public struct SoftbodySpring
        {
            public float Compression;  // 0 = circular, >0 = squashed along Axis
            public float Velocity;
            public Vector2 Axis;

            public void Kick(Vector2 impactNormal, float impulseAmount)
            {
                if (impactNormal.sqrMagnitude > 1e-6f) Axis = impactNormal.normalized;
                else if (Axis.sqrMagnitude < 1e-6f) Axis = Vector2.up;
                Velocity += Mathf.Clamp(impulseAmount, 0f, 0.65f) * 14f;
            }

            public void Step(float dt, float stiffness, float damping)
            {
                float acc = -stiffness * Compression - damping * Velocity;
                Velocity += acc * dt;
                Compression = Mathf.Clamp(Compression + Velocity * dt, -0.35f, 0.45f);
            }

            /// <summary>Returns area-preserving (scaleAlong, scalePerp) where scaleAlong * scalePerp == 1.</summary>
            public void GetScales(out float scaleAlong, out float scalePerp)
            {
                scaleAlong = Mathf.Clamp(1f - Compression, 0.62f, 1.45f);
                scalePerp = 1f / scaleAlong;
            }
        }

        Agent_EnvController _env;
        Agent_Lines _lines;
        SoftbodySpring _ballSpring;
        readonly List<SoftbodySpring> _playerSprings = new();
        readonly List<Agent_Contact> _contacts = new();
        readonly List<System.Action<Vector2, Vector2, float>> _contactHandlers = new();

        /// <summary>Current ball compression value (for tests & diagnostics).</summary>
        public float BallCompression => _ballSpring.Compression;

        void Start()
        {
            _env = GetComponent<Agent_EnvController>();
            var hud = FindAnyObjectByType<Agent_HUD>();
            if (!_enableSoftbody || Agent_Presentation.IsHeadless || !Agent_Presentation.IsVisualScene(hud))
            {
                enabled = false;
                return;
            }

            _lines = new Agent_Lines("Softbody2D_Batch", _sortingOrder, vertexCapacity: 1024);
            _ballSpring.Axis = Vector2.up;

            Agent_MatchFX.BallContact.Hit += OnBallHit;
            if (_env != null)
            {
                for (int i = 0; i < _env.agents.Count; i++)
                {
                    _playerSprings.Add(new SoftbodySpring { Axis = Vector2.up });
                    var agent = _env.agents[i];
                    if (agent == null) continue;
                    var contact = agent.GetComponent<Agent_Contact>();
                    if (contact == null) continue;
                    int captured = i;
                    System.Action<Vector2, Vector2, float> handler = (pt, normal, speed) =>
                    {
                        if (captured < _playerSprings.Count)
                        {
                            var s = _playerSprings[captured];
                            s.Kick(normal, Mathf.Clamp01(speed / 12f) * 0.45f);
                            _playerSprings[captured] = s;
                        }
                    };
                    contact.PlayerContact += handler;
                    _contacts.Add(contact);
                    _contactHandlers.Add(handler);
                }
            }
        }

        void OnDestroy()
        {
            Agent_MatchFX.BallContact.Hit -= OnBallHit;
            for (int i = 0; i < _contacts.Count; i++)
            {
                if (_contacts[i] != null) _contacts[i].PlayerContact -= _contactHandlers[i];
            }
            if (_lines != null) _lines.Dispose();
        }

        void OnBallHit(Collision2D col)
        {
            if (col == null || _env == null || _env.Ball == null) return;
            float speed = col.relativeVelocity.magnitude;
            if (speed < 2.2f) return;
            Vector2 point = col.contactCount > 0 ? col.GetContact(0).point : _env.Ball.position;
            Vector2 dir = _env.Ball.linearVelocity.sqrMagnitude > 0.1f
                ? _env.Ball.linearVelocity.normalized
                : (point - _env.Ball.position).normalized;
            _ballSpring.Kick(dir, Mathf.Clamp01(speed / 13f) * 0.55f);
        }

        void LateUpdate()
        {
            if (_lines == null || _env == null) return;
            float dt = Mathf.Min(0.03f, Time.deltaTime);
            if (dt <= 0f) return;

            _ballSpring.Step(dt, _springStiffness, _springDamping);

            _lines.Begin();

            // Draw elastic softbody contour on the ball when deformed or moving rapidly.
            if (_env.Ball != null)
            {
                float speedStretch = Mathf.Clamp01(_env.Ball.linearVelocity.magnitude / 18f) * 0.12f;
                float mag = Mathf.Abs(_ballSpring.Compression) + speedStretch;
                if (mag > 0.02f)
                {
                    _ballSpring.GetScales(out float sa, out float sp);
                    sa = Mathf.Clamp(sa + speedStretch, 0.65f, 1.45f);
                    sp = 1f / sa;
                    Color c = new Color(1f, 0.96f, 0.85f, Mathf.Clamp01(mag * 2.2f) * 0.72f);
                    DrawDeformedEllipse(_env.Ball.position, 0.16f, _ballSpring.Axis, sa, sp, 0.035f, c);
                }
            }

            // Draw elastic tackle/cut squash contour on players.
            int count = Mathf.Min(_env.agents.Count, _playerSprings.Count);
            for (int i = 0; i < count; i++)
            {
                var s = _playerSprings[i];
                s.Step(dt, _springStiffness * 0.85f, _springDamping);
                _playerSprings[i] = s;

                var agent = _env.agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                float mag = Mathf.Abs(s.Compression);
                if (mag < 0.025f) continue;

                s.GetScales(out float sa, out float sp);
                Color teamCol = agent.team == Agent_Soccer.Team.Blue ? Agent_Palette.Blue : Agent_Palette.Red;
                teamCol.a = Mathf.Clamp01(mag * 2.5f) * 0.65f;
                DrawDeformedEllipse(agent.transform.position, 0.52f, s.Axis, sa, sp, 0.055f, teamCol);
            }

            _lines.Commit();
        }

        void DrawDeformedEllipse(Vector2 center, float radius, Vector2 axis, float scaleAlong, float scalePerp, float lineWidth, Color col)
        {
            Vector2 u = axis.sqrMagnitude > 1e-5f ? axis.normalized : Vector2.up;
            Vector2 v = new Vector2(-u.y, u.x);
            Vector2 prev = Vector2.zero;

            for (int i = 0; i <= RING_SEGMENTS; i++)
            {
                float theta = (i / (float)RING_SEGMENTS) * Mathf.PI * 2f;
                float ca = Mathf.Cos(theta) * radius * scaleAlong;
                float sa = Mathf.Sin(theta) * radius * scalePerp;
                Vector2 pt = center + u * ca + v * sa;
                if (i > 0) _lines.AddSegment(prev, pt, lineWidth, col);
                prev = pt;
            }
        }
    }
}
