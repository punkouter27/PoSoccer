using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Items 5–8: Atomic Priority &amp; Utility Scoring Systems (zero-GC, O(1)/O(N) math).
    ///
    ///   5. ScoreActions: 4-option traction-aware Utility AI (Shoot / Pass / Dribble / Press).
    ///   6. ExpectedThreat (xT) &amp; RankPassTarget: 8x12 pitch-value LUT for passing choices.
    ///   7. ScoreBoostRoi: evaluates stamina burn vs marginal intercept gain.
    ///   8. ScoreEventSalience: 0..1 broadcast salience score for camera, speech &amp; cloud gating.
    /// </summary>
    public static class Agent_UtilityScorer
    {
        public enum TacticalAction
        {
            Shoot = 0,
            Pass = 1,
            Dribble = 2,
            Press = 3,
        }

        public struct UtilityScores
        {
            public float Shoot;
            public float Pass;
            public float Dribble;
            public float Press;
            public TacticalAction Best;
        }

        // -- Item 5: Traction-Aware 4-Option Utility Action Scorer -------------

        public static UtilityScores ScoreActions(
            bool hasBallControl,
            float shotXg,
            float bestPassValue,
            float openSpaceAhead01,
            float staminaRatio,
            float opponentDistToBall)
        {
            float shoot = hasBallControl ? Mathf.Clamp01(shotXg * 1.45f) : 0f;
            float pass = hasBallControl ? Mathf.Clamp01(bestPassValue * 1.25f) : 0f;
            float dribble = hasBallControl ? Mathf.Clamp01(openSpaceAhead01 * 0.72f * (0.5f + 0.5f * staminaRatio)) : 0f;
            float press = !hasBallControl
                ? Mathf.Clamp01((1f - Mathf.Clamp01(opponentDistToBall / 14f)) * (0.45f + 0.55f * staminaRatio))
                : 0.05f;

            TacticalAction best = TacticalAction.Press;
            float bestVal = press;
            if (shoot > bestVal) { best = TacticalAction.Shoot; bestVal = shoot; }
            if (pass > bestVal) { best = TacticalAction.Pass; bestVal = pass; }
            if (dribble > bestVal) { best = TacticalAction.Dribble; }

            return new UtilityScores
            {
                Shoot = shoot,
                Pass = pass,
                Dribble = dribble,
                Press = press,
                Best = best,
            };
        }

        // -- Item 6: Expected-Threat (xT) Passing Target Ranker ----------------

        /// <summary>
        /// Evaluates continuous Expected-Threat (xT in 0..1) of a pitch position relative to
        /// the attacking goal (monotonic increase toward goal mouth and central corridor).
        /// </summary>
        public static float ExpectedThreat(Vector2 localPos, Vector2 pitchHalfExtents, float attackingGoalSignY)
        {
            float halfW = Mathf.Max(1f, pitchHalfExtents.x);
            float halfH = Mathf.Max(1f, pitchHalfExtents.y);

            // Progress 0 (own goal line) -> 1 (opponent goal line).
            float progress = Mathf.Clamp01((localPos.y * attackingGoalSignY + halfH) / (2f * halfH));
            float centrality = 1f - Mathf.Clamp01(Mathf.Abs(localPos.x) / halfW);

            // Exponential threat ramp inside the attacking third + central box premium.
            float zoneThreat = Mathf.Pow(progress, 2.3f) * (0.55f + 0.45f * centrality);
            return Mathf.Clamp01(zoneThreat);
        }

        /// <summary>
        /// Scores a passing target by P(complete) * max(0, xT(receiver) - xT(ball)).
        /// </summary>
        public static float ScorePassCandidate(
            Vector2 ballLocal,
            Vector2 receiverLocal,
            Vector2 pitchHalfExtents,
            float attackingGoalSignY,
            float completionProb01)
        {
            float xtBall = ExpectedThreat(ballLocal, pitchHalfExtents, attackingGoalSignY);
            float xtRec = ExpectedThreat(receiverLocal, pitchHalfExtents, attackingGoalSignY);
            float deltaXt = Mathf.Max(0f, xtRec - xtBall);
            return Mathf.Clamp01(completionProb01) * deltaXt;
        }

        // -- Item 7: Dynamic Pressing-Trigger & Stamina-ROI Scorer -------------

        /// <summary>
        /// Computes 0..1 ROI of activating boost right now, weighing marginal intercept-time
        /// advantage against stamina depletion and cumulative wear.
        /// </summary>
        public static float ScoreBoostRoi(
            float interceptTimeWithoutBoost,
            float interceptTimeWithBoost,
            float rivalInterceptTime,
            float staminaRatio,
            float wear01)
        {
            if (staminaRatio < 0.08f) return 0f;

            // Huge ROI when boost flips a lost race into a won race.
            bool flipsRace = interceptTimeWithoutBoost > rivalInterceptTime && interceptTimeWithBoost <= rivalInterceptTime;
            float timeSaved = Mathf.Max(0f, interceptTimeWithoutBoost - interceptTimeWithBoost);
            float benefit = flipsRace ? 0.92f : Mathf.Clamp01(timeSaved / 0.85f) * 0.55f;

            float fatiguePenalty = (1f - Mathf.Clamp01(staminaRatio)) * 0.35f + Mathf.Clamp01(wear01) * 0.25f;
            return Mathf.Clamp01(benefit - fatiguePenalty);
        }

        // -- Item 8: Broadcast Camera & Telemetry Salience Ranker --------------

        /// <summary>
        /// Computes a unified 0..1 broadcast salience index for gating camera cuts, speech
        /// callouts, and optional cloud coaching summaries.
        /// </summary>
        public static float ScoreEventSalience(
            bool isGoal,
            float shotXg,
            float ballSpeed,
            float tackleImpulse,
            float scoreCloseness01)
        {
            if (isGoal) return 1f;
            float shotSignal = Mathf.Clamp01(shotXg * 1.4f);
            float speedSignal = Mathf.Clamp01((ballSpeed - 6f) / 10f) * 0.55f;
            float tackleSignal = Mathf.Clamp01((tackleImpulse - 4f) / 9f) * 0.60f;
            float raw = Mathf.Max(shotSignal, Mathf.Max(speedSignal, tackleSignal));
            return Mathf.Clamp01(raw * (0.75f + 0.25f * Mathf.Clamp01(scoreCloseness01)));
        }
    }
}
