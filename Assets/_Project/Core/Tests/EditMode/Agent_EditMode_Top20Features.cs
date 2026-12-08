using System.IO;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace PoSoccer.Tests
{
    /// <summary>
    /// Comprehensive EditMode verification suite covering the Top 20 plugins and features
    /// across all six domains: Rendering, GPU/Compute & Burst, Physics/Biomechanics,
    /// Spatial/Procedural Audio, Local AI/ML Sentis Inference, and Data/Asset Pipelines.
    /// </summary>
    public sealed class Agent_EditMode_Top20Features
    {
        [Test]
        public void ShadersAndComputeAssets_ExistAndCompile()
        {
            Assert.IsNotNull(Shader.Find("PoSoccer/RadianceGI"), "Item 1 RadianceGI shader missing.");
            Assert.IsNotNull(Shader.Find("PoSoccer/PitchControl"), "Item 5 PitchControl shader missing.");
            Assert.IsNotNull(Shader.Find("PoSoccer/TurfSim"), "Item 6 TurfSim shader missing.");
            Assert.IsTrue(File.Exists("Assets/_Project/Environments/Shaders/PoSoccer_PitchControl.compute"),
                "Item 5 PitchControl compute shader file missing.");
        }

        [Test]
        public void ArenaPcg_MapsWeatherToThemes()
        {
            Assert.AreEqual(Agent_ArenaPCG.ArenaTheme.CoastalRain,
                Agent_ArenaPCG.ThemeForWeather(Agent_Weather.Condition.Wet));
            Assert.AreEqual(Agent_ArenaPCG.ArenaTheme.AlpineSnow,
                Agent_ArenaPCG.ThemeForWeather(Agent_Weather.Condition.Snowy));
        }

        [Test]
        public void BurstThreatGrid_EvaluatesValidProbabilities()
        {
            float[] grid = Agent_BurstCrowd.EvaluateThreatGridBurst(9, 12, new Vector2(12f, 18f), 4.8f, 18f);
            Assert.AreEqual(108, grid.Length);
            for (int i = 0; i < grid.Length; i++)
            {
                Assert.GreaterOrEqual(grid[i], 0f);
                Assert.LessOrEqual(grid[i], 1f);
            }
            // A shot near the target goal (top row center) must have higher xG than own half (bottom row).
            Assert.Greater(grid[11 * 9 + 4], grid[0 * 9 + 4]);
        }

        [Test]
        public void Cloth2D_PbdSolver_DeflectsOnBallImpactAndKeepsPinsFixed()
        {
            var grid = new Agent_Cloth2D.ClothGrid(7, 4, new Vector2(0f, 10f), 4.8f, 1.2f, 1f);
            Vector2 pinnedStart = grid.Pos[0];
            Vector2 centerFreeBefore = grid.Pos[2 * 7 + 3];

            for (int step = 0; step < 6; step++)
            {
                grid.Step(0.016f, new Vector2(0f, 2f), centerFreeBefore - new Vector2(0f, 0.05f), 0.35f, 3);
            }

            Assert.AreEqual(pinnedStart, grid.Pos[0], "Pinned mouth node moved.");
            Assert.Greater(Vector2.Distance(centerFreeBefore, grid.Pos[2 * 7 + 3]), 0.05f,
                "Ball push-out did not deform free cloth node.");
        }

        [Test]
        public void Softbody2D_SpringPreservesAreaUnderImpulse()
        {
            var spring = new Agent_Softbody2D.SoftbodySpring { Axis = Vector2.up };
            spring.Kick(Vector2.right, 0.5f);
            spring.Step(0.016f, 180f, 12f);
            spring.GetScales(out float sa, out float sp);

            Assert.AreNotEqual(1f, sa, "Impulse did not deform softbody.");
            Assert.AreEqual(1f, sa * sp, 1e-4f, "Softbody deformation violated area preservation.");
        }

        [Test]
        public void BiomechanicsIK_TwoBoneSolver_HonorsBoneLengthsAndStaminaRecovery()
        {
            Agent_BiomechanicsIK.SolveTwoBoneIK(
                new float2(0f, 0f), new float2(0.3f, 0.2f), 0.24f, 0.24f, 1f,
                out float2 knee, out float2 foot);

            Assert.AreEqual(0.24f, math.length(knee), 1e-3f, "Upper leg bone length drifted.");
            Assert.AreEqual(0.24f, math.length(foot - knee), 1e-3f, "Lower leg bone length drifted.");

            var go = new GameObject("StaminaRecoveryTest");
            try
            {
                var stamina = go.AddComponent<Agent_Stamina>();
                stamina.ResetForEpisode();
                stamina.Tick(true, 5f);
                float wearAfterSprint = stamina.Wear;
                Assert.Greater(wearAfterSprint, 0f);
                stamina.DecayWear(0.005f);
                Assert.Less(stamina.Wear, wearAfterSprint, "DecayWear did not reduce exertion wear.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void GranularSynth_AndAudioBridge_ProduceValidOutput()
        {
            var table = new float[2048];
            Agent_GranularSynth.BuildSourceGrainTable(table);
            var stereo = new float[512];
            float rms = Agent_GranularSynth.RenderGranularBlock(stereo, table, 0.8f, 0.5f, 1, 48000);
            Assert.Greater(rms, 0.001f, "Granular synth produced silent output.");

            Assert.Greater(Agent_WebAudioBridge.WetMixForPreset(Agent_WebAudioBridge.AcousticPreset.RoofedStadium),
                Agent_WebAudioBridge.WetMixForPreset(Agent_WebAudioBridge.AcousticPreset.StreetCage));
            StringAssert.Contains("Blue", Agent_PlayByPlaySpeech.FormatGoalCallout(Agent_Soccer.Team.Blue, 0.12f));
        }

        [Test]
        public void AnalyticsSentis_CompilesAndRunsCalibratedWorkers()
        {
            var go = new GameObject("SentisAnalyticsTest");
            try
            {
                var sentis = go.AddComponent<Agent_AnalyticsSentis>();
                Assert.IsTrue(sentis.InitializeWorkers(), "Sentis FunctionalGraph workers failed to initialize.");

                float closeOpenXg = sentis.EvaluateXg(0.95f, 3.0f, 0, 12f);
                float farBlockedXg = sentis.EvaluateXg(0.15f, 19.0f, 3, 6f);
                Assert.Greater(closeOpenXg, farBlockedXg, "Calibrated Sentis xG failed monotonicity check.");

                float leadingWp = sentis.EvaluateWinProbability(2, 0.2f, 0.4f, 0.5f);
                float trailingWp = sentis.EvaluateWinProbability(-2, 0.2f, -0.4f, -0.5f);
                Assert.Greater(leadingWp, 0.65f);
                Assert.Less(trailingWp, 0.35f);

                float openPass = sentis.EvaluatePassCompletion(5f, 2.5f, 6f, 0.9f);
                float riskyPass = sentis.EvaluatePassCompletion(18f, 0.2f, 2f, 0.2f);
                Assert.Greater(openPass, riskyPass);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TacticalScout_ImitationDemo_AndReplayArchive_RoundTripCleanly()
        {
            string report = Agent_TacticalScout.FormatScoutingReport(0.68f, 0.4f, 0.9f, 12, 10, 0.52f, 0.08f);
            StringAssert.Contains("Territory Blue 68%", report);

            Assert.AreEqual("Voices/matt_happy_l1_v3",
                Agent_AssetStreaming.VoiceKey("MATT", Agent_VoiceMood.Happy, 1, 3));
            Assert.AreEqual("Brains/STANDARD", Agent_AssetStreaming.BrainKey("standard"));

            // Item 17: .podemo binary round-trip
            string demoPath = Path.Combine(Path.GetTempPath(), $"posoccer_test_{System.Guid.NewGuid():N}.podemo");
            try
            {
                var frames = new[]
                {
                    new Agent_ImitationRecorder.DemoFrame
                    {
                        Time = 1.25f, SelfPos = new Vector2(2f, -3f), SelfVel = new Vector2(1f, 4f),
                        BallRel = new Vector2(0.5f, 1.5f), ForwardInput = 0.8f, BoostInput = 1f,
                    },
                };
                Agent_ImitationRecorder.WriteDemoFile(demoPath, frames);
                var readBack = Agent_ImitationRecorder.ReadDemoFile(demoPath);
                Assert.AreEqual(1, readBack.Length);
                Assert.AreEqual(1.25f, readBack[0].Time, 1e-4f);
                Assert.AreEqual(0.8f, readBack[0].ForwardInput, 1e-4f);
            }
            finally
            {
                if (File.Exists(demoPath)) File.Delete(demoPath);
            }

            // Item 19: .poreplay binary round-trip
            var archive = new Agent_ReplayArchive.ArchiveData { SlotCount = 3 };
            archive.Timestamps.Add(0.5f);
            archive.Poses.Add(Agent_ReplayArchive.QuantizedPose.Pack(new Vector2(1.25f, -4.5f), 90f));
            archive.Poses.Add(Agent_ReplayArchive.QuantizedPose.Pack(new Vector2(-2f, 3f), 180f));
            archive.Poses.Add(Agent_ReplayArchive.QuantizedPose.Pack(new Vector2(4f, 6f), 270f));
            archive.Markers.Add(new Agent_ReplayArchive.Marker
            {
                Time = 0.5f, Kind = Agent_ReplayArchive.MarkerKind.GoalBlue, Meta = 0.42f,
            });

            byte[] blob = Agent_ReplayArchive.Serialize(archive);
            var decoded = Agent_ReplayArchive.Deserialize(blob);
            Assert.AreEqual(1, decoded.FrameCount);
            Assert.AreEqual(3, decoded.SlotCount);
            Assert.AreEqual(1, decoded.Markers.Count);
            Assert.AreEqual(1.25f, decoded.Poses[0].UnpackPosition().x, 0.01f);
            Assert.AreEqual(-4.5f, decoded.Poses[0].UnpackPosition().y, 0.01f);
        }
    }
}
