using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace PoSoccer
{
    /// <summary>
    /// Item 18: On-Demand Brain & Voice Pack Streaming (com.unity.addressables 2.11.2).
    ///
    /// Lazily resolves character voice AudioClips and ONNX ModelAssets through Unity
    /// Addressables when an Addressables catalog is present, falling back seamlessly to
    /// Resources.Load so local builds, EditMode and PlayMode tests work out of the box.
    /// Releases match-scoped Addressable handles cleanly on scene unload.
    /// </summary>
    public static class Agent_AssetStreaming
    {
        static readonly Dictionary<string, AsyncOperationHandle> ActiveHandles = new();

        /// <summary>Number of currently pinned Addressable asset handles.</summary>
        public static int PinnedHandleCount => ActiveHandles.Count;

        /// <summary>Canonical Addressables key for a character's voice clip.</summary>
        public static string VoiceKey(string character, Agent_VoiceMood mood, int line, int level) =>
            $"Voices/{character.ToLowerInvariant()}_{mood.ToString().ToLowerInvariant()}_l{line}_v{level}";

        /// <summary>Canonical Addressables key for a character's ONNX brain model.</summary>
        public static string BrainKey(string character) =>
            $"Brains/{character.ToUpperInvariant()}";

        /// <summary>
        /// Loads a voice clip via Addressables (if registered in the active catalog),
        /// otherwise falls back to Resources.Load&lt;AudioClip&gt;.
        /// </summary>
        public static async UniTask<AudioClip> LoadVoiceClipAsync(string character, Agent_VoiceMood mood, int line, int level)
        {
            string key = VoiceKey(character, mood, line, level);
            AudioClip clip = await TryLoadAddressableAsync<AudioClip>(key);
            if (clip != null) return clip;
            return Resources.Load<AudioClip>(key);
        }

        /// <summary>
        /// Loads an ONNX ModelAsset via Addressables (if present in the active catalog),
        /// returning null cleanly when not cataloged so the caller falls back to the profile reference.
        /// </summary>
        public static async UniTask<ModelAsset> LoadBrainModelAsync(string character)
        {
            return await TryLoadAddressableAsync<ModelAsset>(BrainKey(character));
        }

        static async UniTask<T> TryLoadAddressableAsync<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (ActiveHandles.TryGetValue(key, out AsyncOperationHandle existing) && existing.IsValid())
            {
                return existing.Status == AsyncOperationStatus.Succeeded ? existing.Result as T : null;
            }

            try
            {
                var locHandle = Addressables.LoadResourceLocationsAsync(key, typeof(T));
                await locHandle.Task;
                bool hasLocation = locHandle.Status == AsyncOperationStatus.Succeeded
                    && locHandle.Result != null && locHandle.Result.Count > 0;
                Addressables.Release(locHandle);
                if (!hasLocation) return null;

                var handle = Addressables.LoadAssetAsync<T>(key);
                await handle.Task;
                if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
                {
                    ActiveHandles[key] = handle;
                    return handle.Result;
                }
                Addressables.Release(handle);
            }
            catch
            {
                // Addressables catalog not built yet in local dev/test environment: fall back cleanly.
            }
            return null;
        }

        /// <summary>Releases all match-scoped Addressable handles to reclaim WebGL/mobile heap memory.</summary>
        public static void ReleaseAll()
        {
            foreach (var kv in ActiveHandles)
            {
                if (kv.Value.IsValid()) Addressables.Release(kv.Value);
            }
            ActiveHandles.Clear();
        }
    }
}
