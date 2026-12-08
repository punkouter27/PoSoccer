using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Items 1–4: Atomic Rule-Based Logic Guards (zero allocation, sub-microsecond CPU).
    ///
    ///   1. RoleHysteresisGuard: locks role transitions behind dwell timers + distance deadbands.
    ///   2. ActionSafetyShield: enforces traction circle, turn cap, and stamina floor reserves.
    ///   3. AnalyticWallReflex: branchless 4-float signed wall distances + corner-pin escape.
    ///   4. DecisionLodGate: spectator/exhibition-only decision-period LOD throttle (8 -> 16
    ///      for distant off-ball agents; locked to 8 in training &amp; eval for benchmark parity).
    /// </summary>
    public static class Agent_RuleGuards
    {
        // -- Item 1: Deterministic Hysteresis Role-Handoff Guard ---------------

        public struct RoleHysteresisGuard
        {
            public Agent_TeamRoles.Role CurrentRole;
            public float LockedUntilTime;

            public Agent_TeamRoles.Role Evaluate(
                Agent_TeamRoles.Role proposed,
                float nowSec,
                float distToBall,
                float rivalDistToBall,
                float minDwellSec = 0.45f)
            {
                if (proposed == CurrentRole) return CurrentRole;
                // Goalie stays sticky for the episode once assigned.
                if (CurrentRole == Agent_TeamRoles.Role.Goalie) return CurrentRole;
                if (nowSec < LockedUntilTime) return CurrentRole;

                // Presser handoff requires clear distance advantage beyond PRESS_HANDOFF_MARGIN.
                if (CurrentRole == Agent_TeamRoles.Role.Attacker &&
                    proposed == Agent_TeamRoles.Role.Defender &&
                    distToBall - rivalDistToBall < Agent_TeamRoles.PRESS_HANDOFF_MARGIN)
                {
                    return CurrentRole;
                }

                CurrentRole = proposed;
                LockedUntilTime = nowSec + Mathf.Max(0.1f, minDwellSec);
                return CurrentRole;
            }
        }

        // -- Item 2: Hard Kinematic & Traction Safety Shield -------------------

        public struct ActuationCommand
        {
            public float Forward;
            public float Lateral;
            public float Turn;
            public float Boost;
        }

        /// <summary>
        /// Clamps raw policy/bot actions to the physical traction circle and protects
        /// against wasteful micro-boost chatter below the stamina floor reserve.
        /// </summary>
        public static ActuationCommand ApplySafetyShield(
            ActuationCommand raw,
            float staminaRatio,
            float tractionMultiplier = 1f,
            float staminaReserveFloor = 0.08f)
        {
            float fwd = Mathf.Clamp(raw.Forward, -1f, 1f);
            float lat = Mathf.Clamp(raw.Lateral, -1f, 1f);

            // Project linear drive onto the traction-scaled unit friction circle.
            float maxDrive = Mathf.Clamp(tractionMultiplier, 0.5f, 1f);
            float magSq = fwd * fwd + lat * lat;
            if (magSq > maxDrive * maxDrive)
            {
                float inv = maxDrive / Mathf.Sqrt(magSq);
                fwd *= inv;
                lat *= inv;
            }

            float turn = Mathf.Clamp(raw.Turn, -1f, 1f);
            float boost = Mathf.Clamp01(raw.Boost);
            if (staminaRatio < staminaReserveFloor) boost = 0f;

            return new ActuationCommand
            {
                Forward = fwd,
                Lateral = lat,
                Turn = turn,
                Boost = boost,
            };
        }

        // -- Item 3: Zero-Ray Analytic Wall & Corner-Escape Reflex -------------

        /// <summary>
        /// Branchless signed distances to the 4 regulation walls:
        /// (westDist, eastDist, southDist, northDist), zero Physics2D raycasts.
        /// </summary>
        public static float4 SignedWallDistances(Vector2 localPos, Vector2 pitchHalfExtents)
        {
            return new float4(
                pitchHalfExtents.x + localPos.x,
                pitchHalfExtents.x - localPos.x,
                pitchHalfExtents.y + localPos.y,
                pitchHalfExtents.y - localPos.y);
        }

        /// <summary>
        /// Detects a corner or touchline pin (agent + slow ball within 0.55 m of a wall)
        /// and returns an analytic inward escape direction.
        /// </summary>
        public static bool TryCornerEscape(
            Vector2 agentLocalPos,
            Vector2 ballLocalPos,
            Vector2 ballVel,
            Vector2 pitchHalfExtents,
            out Vector2 escapeDir)
        {
            float4 wd = SignedWallDistances(ballLocalPos, pitchHalfExtents);
            float minWall = math.min(math.min(wd.x, wd.y), math.min(wd.z, wd.w));
            bool pinned = minWall < 0.55f
                && ballVel.sqrMagnitude < 0.35f
                && (agentLocalPos - ballLocalPos).sqrMagnitude < 1.35f;

            if (!pinned)
            {
                escapeDir = Vector2.zero;
                return false;
            }

            Vector2 toCenter = -ballLocalPos;
            escapeDir = toCenter.sqrMagnitude > 1e-4f ? toCenter.normalized : Vector2.up;
            return true;
        }

        // -- Item 4: Tiered Sensor & Decision-Frequency LOD Gate ---------------

        /// <summary>
        /// Computes the safe decision period for an agent. Locked strictly to
        /// <paramref name="basePeriod"/> (8) during training/evaluation; relaxes off-ball
        /// distant agents in exhibition/spectator matches to cut Sentis CPU load.
        /// </summary>
        public static int ComputeDecisionPeriod(
            int basePeriod,
            float distanceToBall,
            bool isBoundedTrainingOrEval,
            bool isHumanControlled)
        {
            if (isBoundedTrainingOrEval || isHumanControlled) return basePeriod;
            if (distanceToBall > 14f) return basePeriod * 2;
            return basePeriod;
        }
    }
}
