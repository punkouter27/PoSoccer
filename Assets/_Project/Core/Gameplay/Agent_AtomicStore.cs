using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Atomic write-and-swap file persistence with automatic <c>.bak</c> backup rotation
    /// and fallback recovery when a save file is corrupted or missing.
    ///
    /// Write protocol:
    ///   1. Write UTF-8 content into <c>&lt;path&gt;.tmp</c> and flush to disk.
    ///   2. If <c>&lt;path&gt;</c> exists, rotate previous <c>.bak</c> to <c>.bak.1</c> (when present)
    ///      and atomically replace <c>&lt;path&gt;</c> while preserving the previous good copy in <c>.bak</c>.
    ///   3. Clean up any stray temp file on failure without disturbing the live save.
    ///
    /// Read protocol:
    ///   1. Try primary <c>&lt;path&gt;</c>.
    ///   2. If missing, empty, or rejected by <paramref name="parser"/>, automatically fall back to <c>.bak</c>
    ///      and heal the primary file atomically when backup recovery succeeds.
    ///   3. If both primary and backup fail, return <paramref name="fallbackFactory"/> with
    ///      <see cref="RecoveryStatus.FallbackDefault"/>.
    /// </summary>
    public static class Agent_AtomicStore
    {
        public enum RecoveryStatus
        {
            PrimaryLoaded = 0,
            RecoveredFromBackup = 1,
            FallbackDefault = 2,
        }

        public static string BackupPath(string path) => path + ".bak";
        public static string SecondaryBackupPath(string path) => path + ".bak.1";
        public static string TempPath(string path) => path + ".tmp";

        /// <summary>
        /// Writes <paramref name="content"/> atomically to <paramref name="path"/>, rotating the
        /// existing file to <c>.bak</c> (and prior <c>.bak</c> to <c>.bak.1</c>).
        /// </summary>
        public static bool WriteAtomic(string path, string content)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            content ??= "";

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = TempPath(path);
            string bak = BackupPath(path);
            string bak1 = SecondaryBackupPath(path);

            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    // Keep one extra historical backup generation before rotating.
                    if (File.Exists(bak))
                    {
                        try
                        {
                            if (File.Exists(bak1)) File.Delete(bak1);
                            File.Copy(bak, bak1, overwrite: true);
                        }
                        catch
                        {
                            // Best-effort secondary backup; never block primary swap.
                        }
                    }

                    try
                    {
                        File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        FallbackSwap(tmp, path, bak);
                    }
                    catch (IOException)
                    {
                        FallbackSwap(tmp, path, bak);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Agent_AtomicStore: failed to write {path}: {ex.Message}");
                SafeDelete(tmp);
                return false;
            }
        }

        /// <summary>
        /// Loads and validates a saved document from <paramref name="path"/>, falling back to
        /// <c>.bak</c> and <c>.bak.1</c> if the primary is missing or corrupted, and finally to
        /// <paramref name="fallbackFactory"/> if no readable copy exists.
        /// </summary>
        public static T ReadWithRecovery<T>(
            string path,
            Func<string, T> parser,
            Func<T> fallbackFactory,
            out RecoveryStatus status) where T : class
        {
            if (parser == null) throw new ArgumentNullException(nameof(parser));
            if (fallbackFactory == null) throw new ArgumentNullException(nameof(fallbackFactory));

            if (!string.IsNullOrWhiteSpace(path))
            {
                if (TryReadAndParse(path, parser, out T primary, out _))
                {
                    status = RecoveryStatus.PrimaryLoaded;
                    return primary;
                }

                string[] backups = { BackupPath(path), SecondaryBackupPath(path) };
                for (int i = 0; i < backups.Length; i++)
                {
                    if (TryReadAndParse(backups[i], parser, out T recovered, out string rawBackup))
                    {
                        // Heal primary file atomically so subsequent reads succeed immediately.
                        WriteAtomic(path, rawBackup);
                        status = RecoveryStatus.RecoveredFromBackup;
                        return recovered;
                    }
                }
            }

            status = RecoveryStatus.FallbackDefault;
            return fallbackFactory();
        }

        static bool TryReadAndParse<T>(string filePath, Func<string, T> parser, out T value, out string raw) where T : class
        {
            value = null;
            raw = null;
            if (!File.Exists(filePath)) return false;
            try
            {
                raw = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return false;
                value = parser(raw);
                return value != null;
            }
            catch
            {
                value = null;
                raw = null;
                return false;
            }
        }

        static void FallbackSwap(string tmp, string path, string bak)
        {
            if (File.Exists(path))
            {
                File.Copy(path, bak, overwrite: true);
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        static void SafeDelete(string filePath)
        {
            try
            {
                if (File.Exists(filePath)) File.Delete(filePath);
            }
            catch
            {
                // Ignored during cleanup.
            }
        }
    }
}
