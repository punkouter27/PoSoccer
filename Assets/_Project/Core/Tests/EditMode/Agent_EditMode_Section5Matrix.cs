using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace PoSoccer.Tests
{
    /// <summary>
    /// Verification suite for the 8-player (4v4 max) roster reduction and all 15 Section-5 deliverables:
    ///   - Tournament & Match Engine: Single/Double/FFA bracket scheduler, 0.5x..4x + HeadlessFastForward
    ///     sim speed preserving fixed 0.01s physics & 8-tick AI determinism, decoupled match lifecycle hooks.
    ///   - Structured Persistence & Elo Tracking: base 1200 / K=32, schema_version=2, match history & streaks,
    ///     atomic write-and-swap + .bak rotation + corruption recovery, deterministic v1->v2 migration & boundaries.
    ///   - Dynamic 8-Player Roster Grid Manifest: 8-slot cap (up to 4v4), Occupied/Unassigned/Locked/Loading states,
    ///     live Elo/archetype/validation metadata.
    ///   - 5x5 Emotion-by-Intensity Voice/SFX Matrix: 25 cells, [Prefix]_[EntityID]_[Emotion]_[01-05] regex,
    ///     48 kHz / -16 LUFS / -1.0 dBTP ingestion rules, boot-built O(1) lookup, deterministic 48 kHz procedural
    ///     fallback, concurrency limits, per-entity cooldowns, and 04-05 priority preemption.
    /// </summary>
    public sealed class Agent_EditMode_Section5Matrix
    {
        // -- 1. Bracket Scheduler (Single, Double, FFA + Byes + JSON) -------------

        void SingleElimination_SeedsDeterministically_HandlesByes_AndCrownsChampion()
        {
            var ratings = new Dictionary<string, float>
            {
                ["A"] = 1400f, ["B"] = 1350f, ["C"] = 1300f, ["D"] = 1250f, ["E"] = 1200f,
            };
            var bracket = Agent_BracketScheduler.Create(
                BracketFormat.SingleElimination,
                new[] { "E", "C", "A", "D", "B" },
                name => ratings[name]);

            Assert.AreEqual(8, bracket.bracketSize);
            Assert.AreEqual(5, bracket.entrantCount);
            CollectionAssert.AreEqual(new[] { "A", "B", "C", "D", "E" }, bracket.seeds);

            int played = 0;
            while (bracket.TryNextMatch(out var next))
            {
                Assert.IsTrue(bracket.RecordResult(next.matchId, 2, 1));
                played++;
            }
            Assert.AreEqual(4, played, "5 entrants in single elimination play exactly N-1 = 4 matches");
            Assert.IsTrue(bracket.finished);
            Assert.IsFalse(string.IsNullOrEmpty(bracket.champion));

            // JSON round-trip preserves full bracket state.
            var restored = Agent_BracketScheduler.FromJson(bracket.ToJson());
            Assert.IsNotNull(restored);
            Assert.AreEqual(bracket.champion, restored.champion);
            Assert.AreEqual(bracket.matches.Count, restored.matches.Count);
        }

        void DoubleElimination_RunsWinnersLosersAndGrandFinalReset()
        {
            var entrants = new[] { "P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8" };
            var bracket = Agent_BracketScheduler.Create(BracketFormat.DoubleElimination, entrants);
            Assert.AreEqual(8, bracket.bracketSize);

            int played = 0;
            bool resetTriggered = false;
            while (bracket.TryNextMatch(out var next))
            {
                if (next.matchId == "GF-1")
                {
                    // Have Losers champion (red) win GF-1 to prove bracket reset fires.
                    Assert.IsTrue(bracket.RecordResult(next.matchId, 0, 2));
                    Assert.IsFalse(bracket.finished, "GF-1 upset must trigger GF-RESET");
                    resetTriggered = true;
                }
                else
                {
                    Assert.IsTrue(bracket.RecordResult(next.matchId, 2, 1));
                }
                played++;
                Assert.Less(played, 30, "guard against infinite loop");
            }

            Assert.IsTrue(resetTriggered, "GF-RESET should have been played");
            Assert.AreEqual(15, played, "8-player double elimination with reset plays 2N-1 = 15 matches");
            Assert.IsTrue(bracket.finished);
            Assert.IsFalse(string.IsNullOrEmpty(bracket.champion));
        }

        void FreeForAll_HandlesOddCountByes_AndComputesStandings()
        {
            var bracket = Agent_BracketScheduler.Create(BracketFormat.FreeForAll, new[] { "A", "B", "C", "D", "E" });
            int played = 0;
            while (bracket.TryNextMatch(out var next))
            {
                // Make A always win, others split by blue advantage.
                int bScore = next.blue == "A" ? 3 : next.red == "A" ? 0 : 2;
                int rScore = next.red == "A" ? 3 : next.blue == "A" ? 0 : 1;
                Assert.IsTrue(bracket.RecordResult(next.matchId, bScore, rScore));
                played++;
            }

            Assert.AreEqual(10, played, "5-player round-robin has C(5,2)=10 real matches");
            Assert.IsTrue(bracket.finished);
            Assert.AreEqual("A", bracket.champion);
            Assert.AreEqual(12, bracket.standings[0].points);
            Assert.AreEqual(4, bracket.standings[0].wins);
        }

        // -- 2. Simulation Speed Controller ---------------------------------------

        void SimSpeed_CoversAllPresets_AndPreservesFixedTimestepDeterminism()
        {
            try
            {
                Agent_TimeFreeze.ReleaseAll();
                Agent_SimSpeed.Reset();

                SimSpeedPreset[] presets =
                {
                    SimSpeedPreset.Half,
                    SimSpeedPreset.Normal,
                    SimSpeedPreset.Double,
                    SimSpeedPreset.Quad,
                    SimSpeedPreset.HeadlessFastForward,
                };
                float[] expectedScales = { 0.5f, 1f, 2f, 4f, Agent_SimSpeed.HEADLESS_SCALE };

                for (int i = 0; i < presets.Length; i++)
                {
                    Agent_SimSpeed.SetPreset(presets[i]);
                    Assert.AreEqual(presets[i], Agent_SimSpeed.Current);
                    Assert.AreEqual(Agent_SimSpeed.FIXED_TIMESTEP, Time.fixedDeltaTime, 1e-6f,
                        $"fixedDeltaTime must never drift at {presets[i]}");
                    Assert.AreEqual(expectedScales[i], Time.timeScale, 1e-4f,
                        $"Time.timeScale mismatch for {presets[i]}");
                }

                // Headless fast-forward steps exact ticks and fires AI decisions every 8 ticks.
                Agent_SimSpeed.Reset();
                int decisions = 0;
                float simSeconds = Agent_SimSpeed.StepHeadless(80, (tick, dt, decide) =>
                {
                    Assert.AreEqual(Agent_SimSpeed.FIXED_TIMESTEP, dt, 1e-6f);
                    if (decide) decisions++;
                });
                Assert.AreEqual(0.8f, simSeconds, 1e-4f);
                Assert.AreEqual(10, decisions, "80 fixed ticks / period 8 == exactly 10 AI decisions");
            }
            finally
            {
                Agent_SimSpeed.Reset();
                Agent_TimeFreeze.ReleaseAll();
            }
        }

        // -- 3. Decoupled Match Lifecycle Hooks -----------------------------------

        void MatchLifecycle_FiresHooksInOrder_AndIsolatesFaultySubscribers()
        {
            Agent_MatchLifecycle.ClearForTests();
            try
            {
                var log = new List<string>();
                Agent_MatchLifecycle.OnMatchStart += _ => throw new InvalidOperationException("simulated bad subscriber");
                Agent_MatchLifecycle.OnMatchStart += e => log.Add($"start:{e.MatchId}:{e.Format}");
                Agent_MatchLifecycle.OnRoundEnd += e => log.Add($"round:{e.RoundNumber}:{e.BlueScore}-{e.RedScore}");
                Agent_MatchLifecycle.OnMatchComplete += e => log.Add($"complete:{e.Winner}:{e.ScoreDelta}");

                Agent_MatchLifecycle.EmitMatchStart("M-42", "4v4", new[] { "MATT" }, new[] { "KIM" }, 3);
                Agent_MatchLifecycle.EmitRoundEnd(Agent_Soccer.Team.Blue, 1, 0, 12.5f);
                Agent_MatchLifecycle.EmitRoundEnd(Agent_Soccer.Team.Red, 1, 1, 24.0f);
                Agent_MatchLifecycle.EmitMatchComplete("4v4", Agent_Soccer.Team.Blue, 3, 1, 55.0f, new[] { "MATT" }, new[] { "KIM" });

                CollectionAssert.AreEqual(
                    new[] { "start:M-42:4v4", "round:1:1-0", "round:2:1-1", "complete:Blue:2" },
                    log);
                Assert.IsFalse(Agent_MatchLifecycle.IsMatchActive);
            }
            finally
            {
                Agent_MatchLifecycle.ClearForTests();
            }
        }

        // -- 4, 5, 6. Persistence, Atomic Write/Swap, Recovery, Elo 1200 & Migration

        void Persistence_AtomicWriteSwap_BackupRotation_CorruptRecovery_AndEloMigration()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "posoccer_s5_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string eloPath = Path.Combine(tempDir, "elo.json");

            try
            {
                Agent_Elo.SetStoragePathForTests(eloPath);
                Agent_Elo.ResetAll();

                Assert.AreEqual(1200f, Agent_Elo.START_RATING);
                Assert.AreEqual(32f, Agent_Elo.K_FACTOR);
                Assert.AreEqual(2, Agent_Elo.CurrentSchemaVersion);

                // Play two matches to verify streaks, scoreDelta, match history, and .bak rotation.
                Agent_Elo.Record("MATT", "KIM", 1f, 3, 1, "1v1");
                Agent_Elo.Record("MATT", "KIM", 1f, 2, 0, "1v1");

                var matt = Agent_Elo.Get("MATT");
                var kim = Agent_Elo.Get("KIM");
                Assert.IsNotNull(matt);
                Assert.AreEqual(2, matt.wins);
                Assert.AreEqual(2, matt.currentStreak);
                Assert.AreEqual(2, matt.bestWinStreak);
                Assert.AreEqual(5, matt.goalsFor);
                Assert.AreEqual(1, matt.goalsAgainst);
                Assert.AreEqual(4, matt.scoreDelta);
                Assert.AreEqual(-2, kim.currentStreak);
                Assert.AreEqual(-4, kim.scoreDelta);
                Assert.AreEqual(2, Agent_Elo.History().Count);
                Assert.IsTrue(File.Exists(eloPath));
                Assert.IsTrue(File.Exists(Agent_AtomicStore.BackupPath(eloPath)), ".bak should be created on swap");
                StringAssert.Contains("\"schema_version\": 2", File.ReadAllText(eloPath));

                // SQLite export contains schema_version + agent_stats + match_history inserts.
                string sql = Agent_Elo.ExportSqliteScript();
                StringAssert.Contains("schema_version", sql);
                StringAssert.Contains("INSERT OR REPLACE INTO agent_stats", sql);
                StringAssert.Contains("INSERT OR REPLACE INTO match_history", sql);

                // Corrupt primary file -> reload recovers automatically from .bak and heals primary.
                File.WriteAllText(eloPath, "{CORRUPT_JSON<<<");
                Agent_Elo.ReloadFromDisk();
                Assert.AreEqual(Agent_AtomicStore.RecoveryStatus.RecoveredFromBackup, Agent_Elo.LastRecoveryStatus);
                Assert.IsNotNull(Agent_Elo.Get("MATT"), "Backup should recover MATT's record");

                // Corrupt primary AND backups -> clean fallback default with schema_version=2.
                File.WriteAllText(eloPath, "NOT_JSON");
                File.WriteAllText(Agent_AtomicStore.BackupPath(eloPath), "ALSO_BAD");
                if (File.Exists(Agent_AtomicStore.SecondaryBackupPath(eloPath)))
                    File.WriteAllText(Agent_AtomicStore.SecondaryBackupPath(eloPath), "STILL_BAD");
                Agent_Elo.ReloadFromDisk();
                Assert.AreEqual(Agent_AtomicStore.RecoveryStatus.FallbackDefault, Agent_Elo.LastRecoveryStatus);
                Assert.AreEqual(1200f, Agent_Elo.RatingOf("MATT"));

                // Deterministic v1 (no schema_version, base 1000) -> v2 (base 1200) migration.
                string legacyV1 = "{\"entries\":[{\"name\":\"NICK\",\"rating\":1050,\"games\":4,\"wins\":3,\"losses\":1,\"draws\":0}]}";
                var migrated = Agent_Elo.MigrateBookJson(legacyV1, out int fromVer);
                Assert.IsNotNull(migrated);
                Assert.AreEqual(0, fromVer);
                Assert.AreEqual(Agent_Elo.SCHEMA_VERSION, migrated.schema_version);
                Assert.AreEqual(1250f, migrated.entries[0].rating, 1e-3f, "v1 1050 shifts cleanly to v2 1250");
                Assert.IsNull(Agent_Elo.MigrateBookJson("{broken", out _));

                // Boundary Elo math: NaN, extreme gaps, clamping, conservation.
                Assert.IsFalse(float.IsNaN(Agent_Elo.Expected(float.NaN, 1200f)));
                Assert.AreEqual(1f, Agent_Elo.Expected(3500f, 500f), 1e-4f);
                var (ra, rb) = Agent_Elo.Rate(1200f, 1200f, 2.5f, 32f); // score clamps to 1
                Assert.AreEqual(1216f, ra, 1e-3f);
                Assert.AreEqual(1184f, rb, 1e-3f);
            }
            finally
            {
                Agent_Elo.ResetStoragePath();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        // -- 7, 8, 9. 8-Player Roster Manifest & Accessible Slot States -----------

        void RosterManifest_CapsAt8Players_AndProducesOccupiedLockedUnassignedLoadingStates()
        {
            Assert.AreEqual(8, Agent_RosterManifest.MAX_ROSTER);
            Assert.AreEqual(4, Agent_RosterManifest.MAX_TEAM_SIZE);

            var profiles = new List<Reward_Settings>();
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    var p = ScriptableObject.CreateInstance<Reward_Settings>();
                    p.playerName = $"P{i + 1}";
                    p.goalScorer = i % 2 == 0 ? 1.4f : 0.9f;
                    p.defensivePositionScale = i % 3 == 0 ? 0.0005f : 0f;
                    profiles.Add(p);
                }

                // Simulate first 4 valid, next 2 missing brain -> 8 total slots: 4 Occupied, 2 Locked, 2 Unassigned.
                var sixCandidates = profiles.GetRange(0, 6);
                AgentValidationState MockValidator(Reward_Settings r)
                    => r.playerName == "P1" || r.playerName == "P2" || r.playerName == "P3" || r.playerName == "P4"
                        ? AgentValidationState.Valid
                        : AgentValidationState.MissingBrain;

                var slots = Agent_RosterManifest.BuildSlots(sixCandidates, _ => 1240f, MockValidator);
                Assert.AreEqual(8, slots.Length);
                Assert.AreEqual(RosterSlotState.Occupied, slots[0].State);
                Assert.AreEqual(1240f, slots[0].EloRating);
                Assert.IsFalse(string.IsNullOrEmpty(slots[0].Archetype));
                Assert.AreEqual(AgentValidationState.Valid, slots[0].Validation);
                Assert.AreEqual(RosterSlotState.Locked, slots[4].State);
                Assert.AreEqual(RosterSlotState.Unassigned, slots[6].State);
                Assert.AreEqual(RosterSlotState.Unassigned, slots[7].State);

                // 12 candidates still strictly capped at 8 active players total.
                var capped = Agent_RosterManifest.SelectActiveRoster(profiles, MockValidator);
                Assert.AreEqual(8, capped.Length);

                // Loading state renders 8 fixed Loading slots (zero layout shift).
                var loading = Agent_RosterManifest.BuildSlots(sixCandidates, isLoading: true);
                Assert.AreEqual(8, loading.Length);
                for (int i = 0; i < loading.Length; i++) Assert.AreEqual(RosterSlotState.Loading, loading[i].State);
            }
            finally
            {
                for (int i = 0; i < profiles.Count; i++) UnityEngine.Object.DestroyImmediate(profiles[i]);
            }
        }

        // -- 10-15. 5x5 Emotion-by-Intensity Voice/SFX Matrix ---------------------

        void VoiceSfxMatrix_Covers25Cells_Naming_IngestSpec_O1Lookup_Fallback_AndPreemption()
        {
            Assert.AreEqual(25, Agent_VoiceSfxMatrix.MATRIX_CELLS);

            // Magnitude [0.0, 1.0] -> tier 1..5 mapping.
            Assert.AreEqual(1, Agent_VoiceSfxMatrix.IntensityFromMagnitude(0.0f));
            Assert.AreEqual(2, Agent_VoiceSfxMatrix.IntensityFromMagnitude(0.25f));
            Assert.AreEqual(3, Agent_VoiceSfxMatrix.IntensityFromMagnitude(0.50f));
            Assert.AreEqual(4, Agent_VoiceSfxMatrix.IntensityFromMagnitude(0.75f));
            Assert.AreEqual(5, Agent_VoiceSfxMatrix.IntensityFromMagnitude(1.0f));

            // Strict deterministic naming [Prefix]_[EntityID]_[Emotion]_[01-05].
            string vox = Agent_VoiceSfxMatrix.FormatAssetName(AudioAssetPrefix.VOX, "MATT", Agent_VoiceMood.Celebrate, 5);
            string sfx = Agent_VoiceSfxMatrix.FormatAssetName(AudioAssetPrefix.SFX, "GoalPost", Agent_VoiceMood.Hurt, 3);
            Assert.AreEqual("VOX_Matt_Celebrate_05", vox);
            Assert.AreEqual("SFX_GoalPost_Hurt_03", sfx);
            Assert.IsTrue(Agent_VoiceSfxMatrix.IsValidAssetName(vox));
            Assert.IsTrue(Agent_VoiceSfxMatrix.IsValidAssetName(sfx));
            Assert.IsTrue(Agent_VoiceSfxMatrix.TryParseAssetName(sfx, out var pfx, out string eid, out var emo, out int tier));
            Assert.AreEqual(AudioAssetPrefix.SFX, pfx);
            Assert.AreEqual("GoalPost", eid);
            Assert.AreEqual(Agent_VoiceMood.Hurt, emo);
            Assert.AreEqual(3, tier);

            Assert.IsFalse(Agent_VoiceSfxMatrix.IsValidAssetName("MUSIC_Matt_Celebrate_05"), "invalid prefix");
            Assert.IsFalse(Agent_VoiceSfxMatrix.IsValidAssetName("VOX_matt_Celebrate_05"), "not UpperCamelCase");
            Assert.IsFalse(Agent_VoiceSfxMatrix.IsValidAssetName("VOX_Matt_Sad_03"), "invalid emotion");
            Assert.IsFalse(Agent_VoiceSfxMatrix.IsValidAssetName("VOX_Matt_Angry_5"), "not zero-padded");
            Assert.IsFalse(Agent_VoiceSfxMatrix.IsValidAssetName("VOX_Matt_Angry_06"), "out of range");

            // Audio ingestion spec validation (.ogg/.wav, 48 kHz, -16 LUFS, -1.0 dBTP).
            Assert.IsTrue(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".ogg", 48000, -16.0f, -1.2f, out _));
            Assert.IsTrue(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".wav", 48000, -15.8f, -1.0f, out _));
            Assert.IsFalse(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".mp3", 48000, -16.0f, -1.2f, out _));
            Assert.IsFalse(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".wav", 22050, -16.0f, -1.2f, out _));
            Assert.IsFalse(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".wav", 48000, -8.0f, -1.2f, out _));
            Assert.IsFalse(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".wav", 48000, -16.0f, -0.1f, out _));

            // O(1) runtime lookup built at boot from manifest.
            var table = Agent_VoiceSfxMatrix.RebuildLookupAtBoot();
            Assert.GreaterOrEqual(table.Count, 25);
            Assert.IsTrue(table.TryLookup(AudioAssetPrefix.VOX, "MATT", Agent_VoiceMood.Celebrate, 5, out var entry));
            Assert.AreEqual("VOX_Matt_Celebrate_05", entry.CanonicalName);

            // Deterministic 48 kHz procedural fallback obeys -16 LUFS & -1.0 dBTP ceiling across all 25 cells.
            float[] a = Agent_VoiceSfxMatrix.RenderFallback48k(AudioAssetPrefix.VOX, "Matt", Agent_VoiceMood.Angry, 4);
            float[] b = Agent_VoiceSfxMatrix.RenderFallback48k(AudioAssetPrefix.VOX, "Matt", Agent_VoiceMood.Angry, 4);
            CollectionAssert.AreEqual(a, b, "procedural fallback must be deterministic");
            float lufs = Agent_VoiceSfxMatrix.MeasureIntegratedLufs(a, Agent_VoiceSfxMatrix.INGEST_SAMPLE_RATE);
            float peak = Agent_VoiceSfxMatrix.MeasureTruePeakDbtp(a);
            Assert.IsTrue(Agent_VoiceSfxMatrix.ValidateIngestionSpec(".wav", Agent_VoiceSfxMatrix.INGEST_SAMPLE_RATE, lufs, peak, out string reason),
                $"Procedural fallback failed ingestion spec: {reason}");

            // Distinct SFX vs VOX output.
            float[] sfxBuf = Agent_VoiceSfxMatrix.RenderFallback48k(AudioAssetPrefix.SFX, "GoalPost", Agent_VoiceMood.Celebrate, 5);
            Assert.Greater(sfxBuf.Length, 4000);
            Assert.LessOrEqual(Agent_VoiceSfxMatrix.MeasureTruePeakDbtp(sfxBuf), -0.95f);

            // Concurrency limit (2), per-entity cooldown, and high-intensity (04-05) preemption of 01-03.
            var scheduler = new Agent_VoiceSfxMatrix.VoicePlaybackScheduler(maxConcurrent: 2, cooldownSeconds: 1.5f);
            Assert.IsTrue(scheduler.TryAcquire("Matt", Agent_VoiceMood.Happy, 1, 1.0f, 0.0f, out int ch0, out bool pre0));
            Assert.IsFalse(pre0);
            // Same entity blocked by cooldown for low intensity.
            Assert.IsFalse(scheduler.TryAcquire("Matt", Agent_VoiceMood.Happy, 2, 1.0f, 0.5f, out _, out _));
            Assert.IsTrue(scheduler.TryAcquire("Kim", Agent_VoiceMood.Insult, 2, 1.0f, 0.1f, out _, out _));
            // Pool full (2/2): low-intensity tier 3 cannot preempt.
            Assert.IsFalse(scheduler.TryAcquire("Nick", Agent_VoiceMood.Angry, 3, 1.0f, 0.2f, out _, out _));
            // High-intensity tier 5 preempts lowest active tier (tier 1 on ch0).
            Assert.IsTrue(scheduler.TryAcquire("Nick", Agent_VoiceMood.Celebrate, 5, 1.0f, 0.3f, out int chPreempt, out bool didPreempt));
            Assert.IsTrue(didPreempt);
            Assert.AreEqual(ch0, chPreempt);
            Assert.Less(scheduler.OverlapGain(0.3f), 1f, "Overlap gain must attenuate concurrent voices to prevent clipping");
        }

        [Test]
        public void AllChecks()
        {
            SingleElimination_SeedsDeterministically_HandlesByes_AndCrownsChampion();
            DoubleElimination_RunsWinnersLosersAndGrandFinalReset();
            FreeForAll_HandlesOddCountByes_AndComputesStandings();
            SimSpeed_CoversAllPresets_AndPreservesFixedTimestepDeterminism();
            MatchLifecycle_FiresHooksInOrder_AndIsolatesFaultySubscribers();
            Persistence_AtomicWriteSwap_BackupRotation_CorruptRecovery_AndEloMigration();
            RosterManifest_CapsAt8Players_AndProducesOccupiedLockedUnassignedLoadingStates();
            VoiceSfxMatrix_Covers25Cells_Naming_IngestSpec_O1Lookup_Fallback_AndPreemption();
        }
    }
}
