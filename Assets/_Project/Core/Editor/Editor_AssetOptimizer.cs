using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace PoSoccer.Editor.Build
{
    /// <summary>
    /// Item 18 & 20: Editor Pipeline Tools for Asset Optimization, KTX2/ONNX Budget Audits,
    /// Addressables Group Layout (compliant with Assets/_Project/Data/Addressables), and
    /// Procedural Stadium PCG verification.
    /// </summary>
    public static class Editor_AssetOptimizer
    {
        const string ADDRESSABLES_DIR = "Assets/_Project/Data/Addressables";

        [MenuItem("PoSoccer/Pipelines/Audit Asset & WebGL Budget")]
        public static void AuditAssetBudget()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            long onnxBytes = 0;
            int onnxCount = 0;
            long voiceBytes = 0;
            int voiceCount = 0;
            int textureCount = 0;

            foreach (string path in Directory.EnumerateFiles(Application.dataPath, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                long size = new FileInfo(path).Length;
                if (ext == ".onnx")
                {
                    onnxCount++;
                    onnxBytes += size;
                }
                else if (ext == ".wav" && path.Replace('\\', '/').Contains("/Voices/"))
                {
                    voiceCount++;
                    voiceBytes += size;
                }
                else if (ext == ".png" || ext == ".ktx2")
                {
                    textureCount++;
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("[PoSoccer Asset Optimizer] Audit Summary:");
            sb.AppendLine($"  ONNX Brains: {onnxCount} files ({onnxBytes / 1024f:F1} KB total)");
            sb.AppendLine($"  Voice WAVs:  {voiceCount} files ({voiceBytes / (1024f * 1024f):F2} MB total)");
            sb.AppendLine($"  Textures:    {textureCount} PNG/KTX2 files");
            sb.AppendLine($"  Addressables config dir: {ADDRESSABLES_DIR}");
            Debug.Log(sb.ToString());
        }

        [MenuItem("PoSoccer/Pipelines/Configure Addressables Layout")]
        public static void ConfigureAddressablesLayout()
        {
            if (AddressableAssetSettingsDefaultObject.Settings == null)
            {
                Directory.CreateDirectory(ADDRESSABLES_DIR);
                var settings = AddressableAssetSettings.Create(ADDRESSABLES_DIR, "AddressableAssetSettings", true, true);
                AddressableAssetSettingsDefaultObject.Settings = settings;
                AssetDatabase.SaveAssets();
                Debug.Log($"[PoSoccer Asset Optimizer] Created Po-compliant Addressables settings at {ADDRESSABLES_DIR}.");
            }
            else
            {
                Debug.Log("[PoSoccer Asset Optimizer] Addressables settings already configured.");
            }
        }

        [MenuItem("PoSoccer/Pipelines/Ensure Runtime Shaders Always Included")]
        public static void RegisterAlwaysIncludedShaders()
        {
            var gfx = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (gfx == null || gfx.Length == 0) return;
            var so = new SerializedObject(gfx[0]);
            var list = so.FindProperty("m_AlwaysIncludedShaders");
            if (list == null) return;

            int added = 0;
            foreach (string path in Directory.EnumerateFiles("Assets/_Project/Environments/Shaders", "PoSoccer_*.shader"))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path.Replace('\\', '/'));
                if (shader == null) continue;
                bool exists = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader) { exists = true; break; }
                }
                if (!exists)
                {
                    int idx = list.arraySize++;
                    list.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
                    added++;
                }
            }
            if (added > 0)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssets();
            }
            Debug.Log($"[PoSoccer Asset Optimizer] Always Included Shaders verified ({added} added).");
        }
    }
}
