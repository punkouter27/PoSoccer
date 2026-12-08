using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSoccer.Tests
{
    /// <summary>
    /// Verification suite for all 20 UI/UX, Shader/VFX, and Procedural/Bio-Acoustic Audio
    /// polish items:
    ///   - Zero layout-thrashing CSS/USS transitions (`width`/`height`/`top`/`left`/`margin`/`padding`);
    ///   - Zero `.style.width` writes inside Agent_HUD's per-frame/live meter updates;
    ///   - Responsive Portrait (450x800) &amp; Landscape (1600x900) classification &amp; symmetry;
    ///   - All 6 glass/refraction/fluid/sheen/volumetric/smoke shaders compile within single-pass budgets;
    ///   - All 8 procedural bio-acoustic animal archetypes + ball aero + reactive audio bus render cleanly.
    /// </summary>
    public sealed class Agent_EditMode_PolishAudit
    {
        const string THEME_PATH = "Assets/_Project/Data/Resources/PoSoccerTheme.uss";
        const string HUD_SCRIPT_PATH = "Assets/_Project/UI/Presentation/Agent_HUD.cs";

        [Test]
        public void Stylesheet_UsesOnlyGpuCompositedTransitions_NeverLayoutProperties()
        {
            string uss = File.ReadAllText(THEME_PATH);
            // Strip block comments before scanning.
            uss = Regex.Replace(uss, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

            // Forbid layout-thrashing property names (full tokens: width, height, top, left,
            // right, bottom, margin*, padding*), while allowing color tokens like border-top-color.
            var forbidden = new Regex(@"(?<![-\w])(width|height|top|left|right|bottom|margin(?:-[a-z]+)?|padding(?:-[a-z]+)?)(?![-\w])");
            foreach (Match m in Regex.Matches(uss, @"transition-property\s*:\s*([^;]+);"))
            {
                string props = m.Groups[1].Value;
                Assert.IsFalse(forbidden.IsMatch(props),
                    $"Layout-thrashing transition-property detected in {THEME_PATH}: `{props}`. " +
                    "Use GPU-composited `scale`, `translate`, or `opacity` instead.");
            }
        }

        [Test]
        public void HudMeters_UseGpuCompositedScale_NeverLayoutThrashingWidth()
        {
            string src = File.ReadAllText(HUD_SCRIPT_PATH);
            Assert.IsFalse(src.Contains("_winProbBlue.style.width"),
                "Agent_HUD still mutates _winProbBlue.style.width instead of GPU-composited scale.");
            Assert.IsFalse(src.Contains("_ballControlBlue.style.width"),
                "Agent_HUD still mutates _ballControlBlue.style.width instead of GPU-composited scale.");
            StringAssert.Contains("Agent_ResponsiveUI.SetBarScaleX(_winProbBlue", src);
            StringAssert.Contains("Agent_ResponsiveUI.SetBarScaleX(_ballControlBlue", src);
        }

        [Test]
        public void ResponsiveOrientation_AndSymmetryHelpers_HandlePortraitAndLandscape()
        {
            Assert.AreEqual(Agent_ResponsiveUI.OrientationMode.Portrait,
                Agent_ResponsiveUI.ClassifyOrientation(450f, 800f));
            Assert.AreEqual(Agent_ResponsiveUI.OrientationMode.Landscape,
                Agent_ResponsiveUI.ClassifyOrientation(1600f, 900f));

            var root = new VisualElement();
            Agent_ResponsiveUI.ApplyOrientation(root, 1600f, 900f);
            Assert.IsTrue(root.ClassListContains(Agent_ResponsiveUI.CLASS_LANDSCAPE));
            Assert.IsFalse(root.ClassListContains(Agent_ResponsiveUI.CLASS_PORTRAIT));

            Agent_ResponsiveUI.ApplyOrientation(root, 450f, 800f);
            Assert.IsTrue(root.ClassListContains(Agent_ResponsiveUI.CLASS_PORTRAIT));
            Assert.IsFalse(root.ClassListContains(Agent_ResponsiveUI.CLASS_LANDSCAPE));

            float err = Agent_ResponsiveUI.ComputeHorizontalSymmetryError(
                new Rect(0f, 0f, 1600f, 900f),
                new Rect(500f, 20f, 600f, 100f));
            Assert.AreEqual(0f, err, 0.01f, "Symmetrically centered element reported non-zero error.");
        }

        [Test]
        public void PolishShaders_CompileAndStaySinglePassBounded()
        {
            string[] shaderNames =
            {
                "PoSoccer/FrostedGlass",
                "PoSoccer/RefractionLens",
                "PoSoccer/FluidAdvect",
                "PoSoccer/TurfFluidSheen",
                "PoSoccer/VolumetricBeam",
                "PoSoccer/SmokePuff",
            };

            foreach (string shaderName in shaderNames)
            {
                Shader shader = Shader.Find(shaderName);
                Assert.IsNotNull(shader, $"Polish shader `{shaderName}` failed to resolve.");
                Assert.IsTrue(shader.isSupported, $"Polish shader `{shaderName}` failed to compile.");
                Assert.AreEqual(1, shader.passCount, $"Polish shader `{shaderName}` exceeded 1-pass budget.");
            }
        }

        [Test]
        public void BioAcousticAnimalSynth_CoversAllSpeciesAndCharacters()
        {
            string[] roster =
            {
                "STANDARD", "MATT", "KIM", "NICK", "ALAN", "BAILY", "BRENDAN", "DECOY",
                "DUPEE", "JH", "JOSH", "MANZI", "MAYA", "PORTO", "SOKOL", "TONG", "VELEZ",
            };
            foreach (string character in roster)
            {
                var species = Agent_AnimalVoiceSynth.SpeciesForCharacter(character);
                Assert.IsTrue(System.Enum.IsDefined(typeof(Agent_AnimalVoiceSynth.AnimalSpecies), species),
                    $"Unmapped species for {character}");
            }

            foreach (Agent_AnimalVoiceSynth.AnimalSpecies species in System.Enum.GetValues(typeof(Agent_AnimalVoiceSynth.AnimalSpecies)))
            {
                float[] pcm = Agent_AnimalVoiceSynth.RenderAnimalCall(species, Agent_VoiceMood.Celebrate, 0.85f, 0.7f, 1.0f);
                Assert.Greater(pcm.Length, 1000, $"{species} clip too short.");
                float peak = 0f;
                for (int i = 0; i < pcm.Length; i++)
                {
                    float a = Mathf.Abs(pcm[i]);
                    Assert.LessOrEqual(a, 1.0f, $"{species} sample clipped > 1.0.");
                    if (a > peak) peak = a;
                }
                Assert.Greater(peak, 0.08f, $"{species} rendered near-silent output.");
            }
        }

        [Test]
        public void BallAeroAndReactiveAudioBus_ScaleContinuouslyWithSimulationState()
        {
            var stereo = new float[512];
            float lowRms = Agent_BallAeroAudio.RenderAeroBlock(stereo, 0.15f, 0.1f, 48000);
            float highRms = Agent_BallAeroAudio.RenderAeroBlock(stereo, 0.95f, 0.85f, 48000);
            Assert.Greater(highRms, lowRms, "Ball aero DSP did not scale upward with speed and spin.");

            Agent_ReactiveAudioBus.ComputeReactiveParams(0.95f, 0f, 0.95f, out float calmEx, out float calmTen);
            Agent_ReactiveAudioBus.ComputeReactiveParams(0.10f, 0.25f, 0.50f, out float intenseEx, out float intenseTen);
            Assert.Greater(intenseEx, calmEx, "Reactive exertion did not increase at low stamina.");
            Assert.Greater(intenseTen, calmTen, "Reactive tension did not peak when win probability is close.");
        }

        [Test]
        public void RepoHygiene_NoBuildCacheDirsInsideAssets_AndManifestIsStrictJson()
        {
            foreach (string dir in Directory.EnumerateDirectories("Assets", "*", SearchOption.AllDirectories))
            {
                string leaf = Path.GetFileName(dir);
                Assert.AreNotEqual("__pycache__", leaf, $"Python cache leaked into Assets/: {dir}");
                Assert.AreNotEqual("obj", leaf, $"C# obj/ folder leaked into Assets/: {dir}");
                Assert.AreNotEqual("bin", leaf, $"C# bin/ folder leaked into Assets/: {dir}");
            }

            string manifest = File.ReadAllText("Packages/manifest.json");
            Assert.IsFalse(Regex.IsMatch(manifest, @",\s*[}\]]"),
                "Packages/manifest.json contains a trailing comma (triggers UPM 500 FormatException flood).");

            // Every runtime PoSoccer_*.shader loaded via Shader.Find must be pinned in Always Included Shaders
            // so WebGL / Android player builds never strip it.
            string gfx = File.ReadAllText("ProjectSettings/GraphicsSettings.asset");
            foreach (string metaPath in Directory.EnumerateFiles("Assets/_Project/Environments/Shaders", "PoSoccer_*.shader.meta"))
            {
                var m = Regex.Match(File.ReadAllText(metaPath), @"^guid:\s*([0-9a-f]{32})", RegexOptions.Multiline);
                Assert.IsTrue(m.Success, $"Could not read GUID from {metaPath}");
                string guid = m.Groups[1].Value;
                Assert.IsTrue(gfx.Contains(guid),
                    $"{Path.GetFileNameWithoutExtension(metaPath)} (guid {guid}) is missing from " +
                    "ProjectSettings/GraphicsSettings.asset m_AlwaysIncludedShaders and will be stripped in WebGL builds.");
            }
        }
    }
}
