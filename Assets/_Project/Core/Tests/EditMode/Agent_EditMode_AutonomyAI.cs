using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer.Tests
{
    /// <summary>
    /// Verification suite for Items 1–16 of the AI, Autonomy &amp; RL Systems batch:
    /// Rule-Based Logic Guards, Priority/Utility Scoring, Path/Goal Planning, and
    /// Lightweight Zero-GC Match Memory + Semantic Coaching Cache.
    /// </summary>
    public sealed class Agent_EditMode_AutonomyAI
    {
        [Test]
        public void RuleGuards_HysteresisShieldWallReflexAndLodWorkCleanly()
        {
            var guard = new Agent_RuleGuards.RoleHysteresisGuard
            {
                CurrentRole = Agent_TeamRoles.Role.Attacker,
                LockedUntilTime = 1.0f,
            };
            // Locked until t=1.0 -> refuses swap.
            Assert.AreEqual(Agent_TeamRoles.Role.Attacker,
                guard.Evaluate(Agent_TeamRoles.Role.Defender, 0.5f, 3f, 1f));
            // Past lock with clear margin -> accepts swap.
            Assert.AreEqual(Agent_TeamRoles.Role.Defender,
                guard.Evaluate(Agent_TeamRoles.Role.Defender, 1.2f, 4f, 2f));

            // Safety shield clamps magnitude to traction circle and suppresses boost below stamina reserve.
            var clamped = Agent_RuleGuards.ApplySafetyShield(
                new Agent_RuleGuards.ActuationCommand { Forward = 1f, Lateral = 1f, Turn = 2f, Boost = 1f },
                staminaRatio: 0.04f,
                tractionMultiplier: 0.8f);
            Assert.LessOrEqual(Mathf.Sqrt(clamped.Forward * clamped.Forward + clamped.Lateral * clamped.Lateral), 0.801f);
            Assert.AreEqual(0f, clamped.Boost);
            Assert.AreEqual(1f, clamped.Turn);

            // Analytic signed wall distances & corner escape.
            float4 wd = Agent_RuleGuards.SignedWallDistances(new Vector2(11.8f, 0f), new Vector2(12f, 18f));
            Assert.AreEqual(0.2f, wd.y, 1e-3f);
            bool pinned = Agent_RuleGuards.TryCornerEscape(
                new Vector2(11.3f, 0.1f), new Vector2(11.8f, 0f), Vector2.zero, new Vector2(12f, 18f), out Vector2 esc);
            Assert.IsTrue(pinned);
            Assert.Less(esc.x, -0.5f, "Corner escape must point inward from East wall.");

            // Decision LOD locked to 8 in training/eval, relaxes to 16 for far off-ball exhibition agents.
            Assert.AreEqual(8, Agent_RuleGuards.ComputeDecisionPeriod(8, 20f, isBoundedTrainingOrEval: true, isHumanControlled: false));
            Assert.AreEqual(16, Agent_RuleGuards.ComputeDecisionPeriod(8, 20f, isBoundedTrainingOrEval: false, isHumanControlled: false));
        }

        [Test]
        public void UtilityScorer_ExpectedThreatBoostRoiAndSalienceAreMonotonic()
        {
            var scores = Agent_UtilityScorer.ScoreActions(true, 0.72f, 0.15f, 0.3f, 0.8f, 3f);
            Assert.AreEqual(Agent_UtilityScorer.TacticalAction.Shoot, scores.Best);

            float xtOwnBox = Agent_UtilityScorer.ExpectedThreat(new Vector2(0f, -15f), new Vector2(12f, 18f), 1f);
            float xtOppBox = Agent_UtilityScorer.ExpectedThreat(new Vector2(0f, 16f), new Vector2(12f, 18f), 1f);
            Assert.Greater(xtOppBox, xtOwnBox);

            float passVal = Agent_UtilityScorer.ScorePassCandidate(
                new Vector2(0f, -4f), new Vector2(0f, 14f), new Vector2(12f, 18f), 1f, 0.85f);
            Assert.Greater(passVal, 0.25f);

            float flipRoi = Agent_UtilityScorer.ScoreBoostRoi(1.2f, 0.8f, 1.0f, 0.9f, 0.05f);
            float tiredRoi = Agent_UtilityScorer.ScoreBoostRoi(1.2f, 1.15f, 0.6f, 0.05f, 0.35f);
            Assert.Greater(flipRoi, tiredRoi);

            Assert.AreEqual(1f, Agent_UtilityScorer.ScoreEventSalience(true, 0.1f, 5f, 0f, 0.5f));
            Assert.Greater(
                Agent_UtilityScorer.ScoreEventSalience(false, 0.65f, 12f, 0f, 0.9f),
                Agent_UtilityScorer.ScoreEventSalience(false, 0.05f, 4f, 0f, 0.2f));
        }

        [Test]
        public void TacticalPlanner_InterceptBankShotSteeringAndKickoffHtnWork()
        {
            var sol = Agent_TacticalPlanner.SolveIntercept(Vector2.zero, 8f, new Vector2(0f, 6f), new Vector2(4f, 0f));
            Assert.IsTrue(sol.Reachable);
            Assert.Greater(sol.Point.x, 0.5f, "Lead-pursuit must aim ahead of moving ball.");

            var bank = Agent_TacticalPlanner.PlanBankShot(new Vector2(4f, 6f), new Vector2(0f, 18f), 12f, useEastWall: true);
            Assert.IsTrue(bank.Valid);
            Assert.AreEqual(12f, bank.WallBouncePoint.x, 1e-3f);

            Vector2 steer = Agent_TacticalPlanner.ComputePotentialSteering(
                Vector2.zero, new Vector2(0f, 10f), new[] { new Vector2(0.1f, 1.2f) }, 1, new Vector2(12f, 18f));
            Assert.AreEqual(1f, steer.magnitude, 1e-3f);

            var htn = new Agent_TacticalPlanner.KickoffHtnState();
            htn.Reset(Agent_TacticalPlanner.KickoffPlay.FakePressWallBank);
            Vector2 p0 = htn.EvaluateTarget(0.2f, Vector2.zero, new Vector2(12f, 18f), 1f);
            Vector2 p1 = htn.EvaluateTarget(0.8f, Vector2.zero, new Vector2(12f, 18f), 1f);
            Assert.AreNotEqual(p0, p1);
            Assert.AreEqual(1, htn.StepIndex);
        }

        [Test]
        public void MatchMemory_RingBufferTendenciesSpatialGridAndSemanticCacheWork()
        {
            var ring = new Agent_MatchMemory.EpisodicRingBuffer();
            for (int i = 0; i < 40; i++)
            {
                ring.Push(new Agent_MatchMemory.EpisodicEvent { Time = i, Kind = Agent_MatchMemory.EventKind.Shot });
            }
            Assert.AreEqual(Agent_MatchMemory.RING_CAPACITY, ring.Count);
            Assert.AreEqual(39f, ring.GetNewest(0).Time);

            var tend = new Agent_MatchMemory.TeamTendency();
            for (int i = 0; i < 20; i++) tend.ObservePlay(0.8f, true, 10f);
            Assert.Greater(tend.FlankBiasX, 0.5f);
            Assert.Greater(tend.BoostAggression, 0.5f);

            var grid = new float[Agent_MatchMemory.GRID_CELLS];
            int cell = Agent_MatchMemory.AccumulateDangerCell(grid, new Vector2(0f, 15f), new Vector2(12f, 18f), 0.7f);
            Assert.AreEqual(0.7f, grid[cell], 1e-4f);

            Agent_MatchMemory.ClearSemanticCacheForTests();
            string first = Agent_MatchMemory.GetOrBuildCoachingBrief(0.65f, 0.5f, 0.4f);
            string second = Agent_MatchMemory.GetOrBuildCoachingBrief(0.66f, 0.52f, 0.45f);
            Assert.AreEqual(first, second, "Identical semantic buckets must hit local cache.");
            Assert.AreEqual(1, Agent_MatchMemory.SemanticCacheMisses);
            Assert.AreEqual(1, Agent_MatchMemory.SemanticCacheHits);
        }
    }
}
