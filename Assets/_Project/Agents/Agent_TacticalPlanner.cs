using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Items 9–12: Atomic Path &amp; Goal Planning Primitives (analytic, zero NavMesh/A*).
    ///
    ///   9. SolveIntercept: closed-form quadratic lead-pursuit intercept with turf drag.
    ///  10. PlanBankShot: O(1) mirrored wall-reflection bank-shot &amp; passing planner.
    ///  11. ComputePotentialSteering: smooth goal attraction + opponent/wall repulsion.
    ///  12. KickoffHtnRunner: flat 2-step zero-alloc HTN kickoff playbook.
    /// </summary>
    public static class Agent_TacticalPlanner
    {
        // -- Item 9: Analytic Lead-Pursuit & Intercept Time Solver -------------

        public struct InterceptSolution
        {
            public bool Reachable;
            public float TimeSeconds;
            public Vector2 Point;
        }

        /// <summary>
        /// Solves lead-pursuit intercept time accounting for linear turf damping
        /// (dry/wet/muddy/snowy) using a closed-form quadratic + 1 drag refinement step.
        /// </summary>
        public static InterceptSolution SolveIntercept(
            Vector2 pursuerPos,
            float pursuerSpeed,
            Vector2 ballPos,
            Vector2 ballVel,
            float ballDragPerSec = 0.55f,
            float maxHorizonSec = 2.5f)
        {
            float v = Mathf.Max(0.5f, pursuerSpeed);
            Vector2 rel = ballPos - pursuerPos;
            float a = Vector2.Dot(ballVel, ballVel) - v * v;
            float b = 2f * Vector2.Dot(rel, ballVel);
            float c = Vector2.Dot(rel, rel);

            float t;
            if (Mathf.Abs(a) < 1e-4f)
            {
                t = Mathf.Abs(b) > 1e-4f ? -c / b : rel.magnitude / v;
            }
            else
            {
                float disc = b * b - 4f * a * c;
                if (disc < 0f)
                {
                    t = rel.magnitude / v;
                }
                else
                {
                    float sqrtD = Mathf.Sqrt(disc);
                    float t1 = (-b - sqrtD) / (2f * a);
                    float t2 = (-b + sqrtD) / (2f * a);
                    t = (t1 > 0f && (t2 <= 0f || t1 < t2)) ? t1 : t2;
                }
            }

            t = Mathf.Clamp(t, 0f, maxHorizonSec);
            // Apply exponential turf drag attenuation to predicted ball displacement.
            float dragFactor = ballDragPerSec > 0.01f
                ? (1f - Mathf.Exp(-ballDragPerSec * t)) / ballDragPerSec
                : t;
            Vector2 predicted = ballPos + ballVel * dragFactor;

            return new InterceptSolution
            {
                Reachable = t < maxHorizonSec - 0.01f,
                TimeSeconds = t,
                Point = predicted,
            };
        }

        // -- Item 10: Single-Bounce Bank-Shot & Passing-Corridor Planner -------

        public struct BankShotPlan
        {
            public bool Valid;
            public Vector2 WallBouncePoint;
            public Vector2 AimDirection;
            public float TotalDistance;
        }

        /// <summary>
        /// Reflects <paramref name="targetPos"/> across the West or East touchline wall
        /// to compute an exact 1-bounce bank-shot aim vector in O(1) time.
        /// </summary>
        public static BankShotPlan PlanBankShot(
            Vector2 originLocal,
            Vector2 targetLocal,
            float pitchHalfWidth,
            bool useEastWall)
        {
            float wallX = useEastWall ? pitchHalfWidth : -pitchHalfWidth;
            float mirroredTargetX = 2f * wallX - targetLocal.x;
            Vector2 mirrored = new Vector2(mirroredTargetX, targetLocal.y);
            Vector2 delta = mirrored - originLocal;
            float dx = delta.x;

            if (Mathf.Abs(dx) < 1e-4f) return default;
            float frac = (wallX - originLocal.x) / dx;
            if (frac <= 0.02f || frac >= 0.98f) return default;

            Vector2 bounce = originLocal + delta * frac;
            return new BankShotPlan
            {
                Valid = true,
                WallBouncePoint = bounce,
                AimDirection = delta.normalized,
                TotalDistance = delta.magnitude,
            };
        }

        // -- Item 11: Lightweight Potential-Field Obstacle-Avoidance Steering --

        /// <summary>
        /// Computes a smooth normalized steering vector combining goal attraction with
        /// inverse-square opponent repulsion and touchline margin pushback (zero allocations).
        /// </summary>
        public static Vector2 ComputePotentialSteering(
            Vector2 selfLocal,
            Vector2 targetLocal,
            Vector2[] opponentLocals,
            int opponentCount,
            Vector2 pitchHalfExtents,
            float avoidRadius = 2.4f)
        {
            Vector2 toTarget = targetLocal - selfLocal;
            Vector2 force = toTarget.sqrMagnitude > 1e-4f ? toTarget.normalized * 1.4f : Vector2.zero;

            float radSq = avoidRadius * avoidRadius;
            if (opponentLocals != null)
            {
                int n = Mathf.Min(opponentCount, opponentLocals.Length);
                for (int i = 0; i < n; i++)
                {
                    Vector2 away = selfLocal - opponentLocals[i];
                    float dSq = away.sqrMagnitude;
                    if (dSq > 1e-4f && dSq < radSq)
                    {
                        float d = Mathf.Sqrt(dSq);
                        float weight = (1f - d / avoidRadius) * 1.6f;
                        force += (away / d) * weight;
                    }
                }
            }

            // Gentle inward push near touchlines so support runners don't scrape the boards.
            float margin = 1.2f;
            if (pitchHalfExtents.x - Mathf.Abs(selfLocal.x) < margin)
                force.x -= Mathf.Sign(selfLocal.x) * 0.85f;
            if (pitchHalfExtents.y - Mathf.Abs(selfLocal.y) < margin)
                force.y -= Mathf.Sign(selfLocal.y) * 0.85f;

            return force.sqrMagnitude > 1e-4f ? force.normalized : Vector2.up;
        }

        // -- Item 12: 2-Step Mini-HTN Set-Piece & Kickoff Playbook -------------

        public enum KickoffPlay
        {
            DirectDriveShot = 0,
            FakePressWallBank = 1,
            SupportOverlapCutback = 2,
        }

        public struct KickoffHtnState
        {
            public KickoffPlay ActivePlay;
            public int StepIndex; // 0 = setup step, 1 = execution step, 2 = complete
            public float ElapsedSec;

            public void Reset(KickoffPlay play)
            {
                ActivePlay = play;
                StepIndex = 0;
                ElapsedSec = 0f;
            }

            public Vector2 EvaluateTarget(float dt, Vector2 ballLocal, Vector2 pitchHalfExtents, float attackSignY)
            {
                ElapsedSec += dt;
                if (StepIndex == 0 && ElapsedSec >= 0.65f) StepIndex = 1;
                if (StepIndex == 1 && ElapsedSec >= 1.85f) StepIndex = 2;

                if (StepIndex >= 2) return ballLocal;

                switch (ActivePlay)
                {
                    case KickoffPlay.FakePressWallBank:
                        return StepIndex == 0
                            ? ballLocal + new Vector2(pitchHalfExtents.x * 0.35f, -attackSignY * 1.2f)
                            : new Vector2(pitchHalfExtents.x * 0.85f, attackSignY * pitchHalfExtents.y * 0.45f);

                    case KickoffPlay.SupportOverlapCutback:
                        return StepIndex == 0
                            ? ballLocal + new Vector2(-pitchHalfExtents.x * 0.42f, attackSignY * 2.5f)
                            : new Vector2(0f, attackSignY * (pitchHalfExtents.y - 2.4f));

                    default:
                        return StepIndex == 0
                            ? ballLocal - new Vector2(0f, attackSignY * 0.85f)
                            : new Vector2(0f, attackSignY * pitchHalfExtents.y);
                }
            }
        }
    }
}
