using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Structured persistence and deterministic Elo rating ledger kept across sessions
    /// in <c>persistentDataPath/elo.json</c> via <see cref="Agent_AtomicStore"/> (atomic
    /// write-and-swap with <c>.bak</c> rotation and fallback recovery).
    ///
    /// Standard Elo (Section 5 spec):
    ///   - Base rating: <see cref="START_RATING"/> = 1200
    ///   - K-factor:    <see cref="K_FACTOR"/> = 32
    ///   - Explicit <c>schema_version</c> field (<see cref="SCHEMA_VERSION"/> = 2) with
    ///     deterministic v1 -&gt; v2 migration (<see cref="MigrateBookJson"/>).
    ///   - Persists per-agent statistics (wins, losses, draws, current/best streaks,
    ///     goals for/against, score deltas) and structured match history.
    /// </summary>
    public static class Agent_Elo
    {
        /// <summary>Section 5 standard base Elo rating (1200).</summary>
        public const float START_RATING = 1200f;

        /// <summary>Legacy v1 base rating migrated cleanly by <see cref="MigrateBookJson"/>.</summary>
        public const float LEGACY_V1_START_RATING = 1000f;

        public const float K_FACTOR = 32f;
        public const int SCHEMA_VERSION = 2;
        public const int MAX_HISTORY = 500;
        public const float MIN_RATING = 100f;
        public const float MAX_RATING = 4000f;

        const string FILE_NAME = "elo.json";

        [Serializable]
        public sealed class Entry
        {
            public string name;
            public float rating = START_RATING;
            public int games;
            public int wins;
            public int losses;
            public int draws;
            public int currentStreak;
            public int bestWinStreak;
            public int goalsFor;
            public int goalsAgainst;
            public int scoreDelta;
            public float lastRatingDelta;
        }

        [Serializable]
        public sealed class MatchRecord
        {
            public string matchId;
            public string timestampUtc;
            public string format;
            public string[] blueLineup;
            public string[] redLineup;
            public int blueScore;
            public int redScore;
            public int scoreDelta;
            public float ratingDeltaBlue;
            public float ratingDeltaRed;
        }

        [Serializable]
        public sealed class Book
        {
            public int schema_version = SCHEMA_VERSION;
            public List<Entry> entries = new();
            public List<MatchRecord> history = new();
        }

        static Book _book;
        static string _overridePath;
        static Agent_AtomicStore.RecoveryStatus _lastRecoveryStatus;

        public static Agent_AtomicStore.RecoveryStatus LastRecoveryStatus => _lastRecoveryStatus;

        /// <summary>Redirects Elo storage to an isolated file path (for deterministic unit tests).</summary>
        public static void SetStoragePathForTests(string path)
        {
            _overridePath = path;
            _book = null;
        }

        /// <summary>Restores default <c>persistentDataPath/elo.json</c> storage and clears cache.</summary>
        public static void ResetStoragePath()
        {
            _overridePath = null;
            _book = null;
        }

        /// <summary>
        /// Deterministic logistic expected score in [0, 1] for <paramref name="rating"/> vs
        /// <paramref name="opponent"/>. Boundary-safe against NaN, Infinity, and extreme gaps.
        /// </summary>
        public static float Expected(float rating, float opponent)
        {
            if (float.IsNaN(rating) || float.IsInfinity(rating)) rating = START_RATING;
            if (float.IsNaN(opponent) || float.IsInfinity(opponent)) opponent = START_RATING;
            float diff = Mathf.Clamp((opponent - rating) / 400f, -20f, 20f);
            return 1f / (1f + Mathf.Pow(10f, diff));
        }

        /// <summary>
        /// New ratings after one game. <paramref name="scoreA"/> is clamped to [0, 1]
        /// (1 win, 0.5 draw, 0 loss for A). Rating sum is conserved.
        /// </summary>
        public static (float a, float b) Rate(float ratingA, float ratingB, float scoreA, float k = K_FACTOR)
        {
            if (float.IsNaN(ratingA) || float.IsInfinity(ratingA)) ratingA = START_RATING;
            if (float.IsNaN(ratingB) || float.IsInfinity(ratingB)) ratingB = START_RATING;
            float safeScore = float.IsNaN(scoreA) ? 0.5f : Mathf.Clamp01(scoreA);
            float safeK = float.IsNaN(k) || float.IsInfinity(k) ? K_FACTOR : Mathf.Max(0f, k);

            float expectedA = Expected(ratingA, ratingB);
            float delta = safeK * (safeScore - expectedA);
            return (ratingA + delta, ratingB - delta);
        }

        /// <summary>A character's current rating (<see cref="START_RATING"/> = 1200 if never rated).</summary>
        public static float RatingOf(string name) => Find(name, create: false)?.rating ?? START_RATING;

        /// <summary>A character's full stat entry, or null if they have never played.</summary>
        public static Entry Get(string name) => Find(name, create: false);

        /// <summary>Returns a copy of persisted match history, oldest to newest.</summary>
        public static List<MatchRecord> History()
        {
            Load();
            return _book.history != null ? new List<MatchRecord>(_book.history) : new List<MatchRecord>();
        }

        /// <summary>Current schema version of the in-memory ledger.</summary>
        public static int CurrentSchemaVersion
        {
            get
            {
                Load();
                return _book.schema_version;
            }
        }

        /// <summary>Every rated character, highest Elo first (ordinal tiebreak).</summary>
        public static List<Entry> Table()
        {
            Load();
            var table = new List<Entry>(_book.entries.Count);
            for (int i = 0; i < _book.entries.Count; i++)
            {
                var entry = _book.entries[i];
                if (entry == null || string.Equals(entry.name, Agent_HumanController.HUMAN_PLAYER_NAME, StringComparison.OrdinalIgnoreCase))
                    continue;
                table.Add(entry);
            }
            table.Sort((x, y) =>
            {
                int cmp = y.rating.CompareTo(x.rating);
                return cmp != 0 ? cmp : string.CompareOrdinal(x.name, y.name);
            });
            return table;
        }

        /// <summary>Records one 1v1 game and saves atomically. Returns the rating change for A.</summary>
        public static float Record(string nameA, string nameB, float scoreA)
            => Record(nameA, nameB, scoreA, scoreA > 0.75f ? 1 : 0, scoreA < 0.25f ? 1 : 0, "1v1");

        /// <summary>Records one 1v1 game with explicit goals/score delta and persists to match history.</summary>
        public static float Record(string nameA, string nameB, float scoreA, int goalsA, int goalsB, string format)
        {
            if (string.IsNullOrEmpty(nameA) || string.IsNullOrEmpty(nameB)
                || string.Equals(nameA, nameB, StringComparison.OrdinalIgnoreCase))
                return 0f;
            if (IsHuman(nameA) || IsHuman(nameB)) return 0f;

            var a = Find(nameA, create: true);
            var b = Find(nameB, create: true);
            float beforeA = a.rating;
            float beforeB = b.rating;
            (a.rating, b.rating) = Rate(a.rating, b.rating, scoreA);
            float deltaA = a.rating - beforeA;
            float deltaB = b.rating - beforeB;

            ApplyResultStats(a, scoreA, goalsA, goalsB, deltaA);
            ApplyResultStats(b, 1f - scoreA, goalsB, goalsA, deltaB);

            AppendHistory(new MatchRecord
            {
                matchId = Guid.NewGuid().ToString("N").Substring(0, 12),
                timestampUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                format = string.IsNullOrEmpty(format) ? "1v1" : format,
                blueLineup = new[] { nameA },
                redLineup = new[] { nameB },
                blueScore = Math.Max(0, goalsA),
                redScore = Math.Max(0, goalsB),
                scoreDelta = goalsA - goalsB,
                ratingDeltaBlue = deltaA,
                ratingDeltaRed = deltaB,
            });

            Save();
            return deltaA;
        }

        // -- Exhibition and demo matches, 1 v 1 and team (pairwise Elo) -----------

        static bool IsHuman(string name)
            => string.Equals(name, Agent_HumanController.HUMAN_PLAYER_NAME, StringComparison.OrdinalIgnoreCase);

        /// <summary>A side's rated characters: named, not the human, each once (copies aggregate into one entry).</summary>
        public static List<string> RatedSide(IList<string> side, Func<string, bool> isHuman = null)
        {
            var names = new List<string>();
            if (side == null) return names;
            for (int index = 0; index < side.Count; index++)
            {
                string name = side[index];
                if (string.IsNullOrEmpty(name) || (isHuman ?? IsHuman)(name)) continue;
                bool seen = false;
                for (int other = 0; other < names.Count; other++)
                {
                    if (string.Equals(names[other], name, StringComparison.OrdinalIgnoreCase)) seen = true;
                }
                if (!seen) names.Add(name);
            }
            return names;
        }

        /// <summary>
        /// Rating change of every player in one match (pure). Pairwise across opposing teams
        /// with K divided by the number of distinct opponents faced, conserving total rating
        /// on equal-sized teams and reducing to standard Elo for 1v1.
        /// </summary>
        public static Dictionary<string, float> TeamDeltas(IList<string> blue, IList<string> red, float blueScore,
            Func<string, float> ratingOf, float k = K_FACTOR, Func<string, bool> isHuman = null)
        {
            var blueSide = RatedSide(blue, isHuman);
            var redSide = RatedSide(red, isHuman);
            var deltas = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var opponents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in blueSide) { deltas[name] = 0f; opponents[name] = 0; }
            foreach (string name in redSide) { deltas[name] = 0f; opponents[name] = 0; }
            foreach (string a in blueSide)
            {
                foreach (string b in redSide)
                {
                    if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) continue;
                    opponents[a]++;
                    opponents[b]++;
                }
            }
            float safeScore = float.IsNaN(blueScore) ? 0.5f : Mathf.Clamp01(blueScore);
            float safeK = float.IsNaN(k) || float.IsInfinity(k) ? K_FACTOR : Mathf.Max(0f, k);
            foreach (string a in blueSide)
            {
                foreach (string b in redSide)
                {
                    if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) continue;
                    float surprise = safeScore - Expected(ratingOf(a), ratingOf(b));
                    deltas[a] += safeK / opponents[a] * surprise;
                    deltas[b] -= safeK / opponents[b] * surprise;
                }
            }
            return deltas;
        }

        /// <summary>Records one finished match (1v1 or team) using normalized score and saves atomically.</summary>
        public static Dictionary<string, float> RecordMatch(IList<string> blue, IList<string> red, float blueScore)
        {
            int bGoals = blueScore > 0.75f ? 1 : 0;
            int rGoals = blueScore < 0.25f ? 1 : 0;
            return RecordMatchWithScores(blue, red, bGoals, rGoals, "Exhibition", blueScore);
        }

        /// <summary>
        /// Records one finished match with explicit goals/score deltas, updates win/loss streaks,
        /// appends a structured <see cref="MatchRecord"/> to history, and saves atomically.
        /// </summary>
        public static Dictionary<string, float> RecordMatchWithScores(
            IList<string> blue,
            IList<string> red,
            int blueGoals,
            int redGoals,
            string format = "Exhibition",
            float? explicitBlueScore = null)
        {
            float blueScore = explicitBlueScore ?? (blueGoals > redGoals ? 1f : blueGoals < redGoals ? 0f : 0.5f);
            var deltas = TeamDeltas(blue, red, blueScore, RatingOf);
            var blueSide = RatedSide(blue);
            var redSide = RatedSide(red);
            bool any = false;
            float sumBlueDelta = 0f, sumRedDelta = 0f;
            int countBlue = 0, countRed = 0;

            foreach (var pair in deltas)
            {
                bool onBlue = blueSide.Exists(name => string.Equals(name, pair.Key, StringComparison.OrdinalIgnoreCase));
                bool onRed = redSide.Exists(name => string.Equals(name, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (onBlue && onRed) continue;
                float score = onBlue ? blueScore : 1f - blueScore;
                var entry = Find(pair.Key, create: true);
                entry.rating += pair.Value;
                int gf = onBlue ? blueGoals : redGoals;
                int ga = onBlue ? redGoals : blueGoals;
                ApplyResultStats(entry, score, gf, ga, pair.Value);
                if (onBlue) { sumBlueDelta += pair.Value; countBlue++; }
                else { sumRedDelta += pair.Value; countRed++; }
                any = true;
            }

            if (any)
            {
                AppendHistory(new MatchRecord
                {
                    matchId = Guid.NewGuid().ToString("N").Substring(0, 12),
                    timestampUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    format = string.IsNullOrEmpty(format) ? $"{blueSide.Count}v{redSide.Count}" : format,
                    blueLineup = blueSide.ToArray(),
                    redLineup = redSide.ToArray(),
                    blueScore = Math.Max(0, blueGoals),
                    redScore = Math.Max(0, redGoals),
                    scoreDelta = blueGoals - redGoals,
                    ratingDeltaBlue = countBlue > 0 ? sumBlueDelta / countBlue : 0f,
                    ratingDeltaRed = countRed > 0 ? sumRedDelta / countRed : 0f,
                });
                Save();
            }
            return deltas;
        }

        /// <summary>
        /// One exhibition or demo match from kickoff to result. <see cref="Complete"/> records
        /// it exactly once; an aborted match never completes and records nothing.
        /// </summary>
        public sealed class PendingMatch
        {
            readonly string[] _blue, _red;
            readonly Func<IList<string>, IList<string>, float, Dictionary<string, float>> _record;
            readonly bool _usesDefaultRecorder;
            bool _closed;

            public PendingMatch(IList<string> blue, IList<string> red,
                Func<IList<string>, IList<string>, float, Dictionary<string, float>> record = null)
            {
                _blue = blue == null ? Array.Empty<string>() : new List<string>(blue).ToArray();
                _red = red == null ? Array.Empty<string>() : new List<string>(red).ToArray();
                _usesDefaultRecorder = record == null;
                _record = record ?? RecordMatch;
            }

            public IReadOnlyList<string> Blue => _blue;
            public IReadOnlyList<string> Red => _red;
            public bool Closed => _closed;

            public Dictionary<string, float> Complete(int blueGoals, int redGoals)
            {
                if (_closed) return null;
                _closed = true;
                float blueScore = blueGoals > redGoals ? 1f : blueGoals < redGoals ? 0f : 0.5f;
                if (_usesDefaultRecorder)
                {
                    return RecordMatchWithScores(_blue, _red, blueGoals, redGoals, $"{_blue.Length}v{_red.Length}", blueScore);
                }
                return _record(_blue, _red, blueScore);
            }

            public void Abort() => _closed = true;
        }

        /// <summary>
        /// Deterministic JSON migration utility: upgrades legacy v0/v1 Elo saves (no <c>schema_version</c>,
        /// base 1000) cleanly to <see cref="SCHEMA_VERSION"/> (base 1200, streak/scoreDelta fields, history list).
        /// Returns null when <paramref name="rawJson"/> is corrupt or unparseable.
        /// </summary>
        public static Book MigrateBookJson(string rawJson, out int migratedFromVersion)
        {
            migratedFromVersion = 0;
            if (string.IsNullOrWhiteSpace(rawJson)) return null;

            string trimmed = rawJson.Trim();
            if (!trimmed.StartsWith("{", StringComparison.Ordinal) || !trimmed.EndsWith("}", StringComparison.Ordinal))
                return null;

            Book parsed;
            try
            {
                parsed = JsonUtility.FromJson<Book>(trimmed);
            }
            catch
            {
                return null;
            }

            if (parsed == null) return null;

            // Validate that the JSON actually resembles a Book (contains entries or schema_version).
            bool hasSchemaField = trimmed.IndexOf("\"schema_version\"", StringComparison.Ordinal) >= 0;
            bool hasKnownField = hasSchemaField
                || trimmed.IndexOf("\"entries\"", StringComparison.Ordinal) >= 0
                || trimmed.IndexOf("\"history\"", StringComparison.Ordinal) >= 0;
            if (!hasKnownField) return null;

            // Unity JsonUtility applies C# field initializers (schema_version = 2) when the field is absent
            // in legacy v0/v1 JSON, so explicitly detect omission before migrating.
            if (!hasSchemaField) parsed.schema_version = 0;
            migratedFromVersion = parsed.schema_version;

            parsed.entries ??= new List<Entry>();
            parsed.history ??= new List<MatchRecord>();

            if (parsed.schema_version < SCHEMA_VERSION)
            {
                float ratingShift = parsed.schema_version <= 1 ? (START_RATING - LEGACY_V1_START_RATING) : 0f;
                for (int i = 0; i < parsed.entries.Count; i++)
                {
                    var e = parsed.entries[i];
                    if (e == null) continue;
                    if (float.IsNaN(e.rating) || float.IsInfinity(e.rating) || e.rating <= 0f)
                        e.rating = START_RATING;
                    else
                        e.rating += ratingShift;
                    e.scoreDelta = e.goalsFor - e.goalsAgainst;
                    if (e.bestWinStreak < 0) e.bestWinStreak = 0;
                }
                parsed.schema_version = SCHEMA_VERSION;
            }

            return parsed;
        }

        /// <summary>
        /// Exports the current versioned ledger as a deterministic SQLite-compatible DDL + UPSERT
        /// script (useful for external analytics ingestion or SQLite mirroring).
        /// </summary>
        public static string ExportSqliteScript()
        {
            Load();
            var sb = new StringBuilder();
            sb.AppendLine($"-- PoSoccer Elo & Match History (schema_version={_book.schema_version})");
            sb.AppendLine("CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
            sb.AppendLine($"INSERT OR REPLACE INTO meta(key, value) VALUES ('schema_version', '{_book.schema_version}');");
            sb.AppendLine("CREATE TABLE IF NOT EXISTS agent_stats (name TEXT PRIMARY KEY, rating REAL, games INTEGER, wins INTEGER, losses INTEGER, draws INTEGER, current_streak INTEGER, best_win_streak INTEGER, goals_for INTEGER, goals_against INTEGER, score_delta INTEGER);");
            sb.AppendLine("CREATE TABLE IF NOT EXISTS match_history (match_id TEXT PRIMARY KEY, timestamp_utc TEXT, format TEXT, blue_score INTEGER, red_score INTEGER, score_delta INTEGER, rating_delta_blue REAL, rating_delta_red REAL);");
            for (int i = 0; i < _book.entries.Count; i++)
            {
                var e = _book.entries[i];
                if (e == null || string.IsNullOrEmpty(e.name)) continue;
                string safeName = e.name.Replace("'", "''");
                sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "INSERT OR REPLACE INTO agent_stats VALUES ('{0}', {1:0.00}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9}, {10});",
                    safeName, e.rating, e.games, e.wins, e.losses, e.draws, e.currentStreak, e.bestWinStreak, e.goalsFor, e.goalsAgainst, e.scoreDelta));
            }
            for (int i = 0; i < _book.history.Count; i++)
            {
                var h = _book.history[i];
                if (h == null || string.IsNullOrEmpty(h.matchId)) continue;
                string safeId = h.matchId.Replace("'", "''");
                string safeTs = (h.timestampUtc ?? "").Replace("'", "''");
                string safeFmt = (h.format ?? "").Replace("'", "''");
                sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "INSERT OR REPLACE INTO match_history VALUES ('{0}', '{1}', '{2}', {3}, {4}, {5}, {6:0.00}, {7:0.00});",
                    safeId, safeTs, safeFmt, h.blueScore, h.redScore, h.scoreDelta, h.ratingDeltaBlue, h.ratingDeltaRed));
            }
            return sb.ToString();
        }

        /// <summary>Forgets every rating and match history entry (tests, or a fresh league).</summary>
        public static void ResetAll()
        {
            _book = new Book { schema_version = SCHEMA_VERSION };
            Save();
        }

        /// <summary>Forces a fresh disk reload on next access (primarily for recovery/persistence tests).</summary>
        public static void ReloadFromDisk()
        {
            _book = null;
            Load();
        }

        static void ApplyResultStats(Entry entry, float score, int goalsFor, int goalsAgainst, float ratingDelta)
        {
            entry.games++;
            entry.goalsFor += Math.Max(0, goalsFor);
            entry.goalsAgainst += Math.Max(0, goalsAgainst);
            entry.scoreDelta = entry.goalsFor - entry.goalsAgainst;
            entry.lastRatingDelta = ratingDelta;

            if (score > 0.75f)
            {
                entry.wins++;
                entry.currentStreak = entry.currentStreak > 0 ? entry.currentStreak + 1 : 1;
                if (entry.currentStreak > entry.bestWinStreak) entry.bestWinStreak = entry.currentStreak;
            }
            else if (score < 0.25f)
            {
                entry.losses++;
                entry.currentStreak = entry.currentStreak < 0 ? entry.currentStreak - 1 : -1;
            }
            else
            {
                entry.draws++;
                entry.currentStreak = 0;
            }
        }

        static void AppendHistory(MatchRecord record)
        {
            Load();
            _book.history ??= new List<MatchRecord>();
            _book.history.Add(record);
            if (_book.history.Count > MAX_HISTORY)
            {
                _book.history.RemoveRange(0, _book.history.Count - MAX_HISTORY);
            }
        }

        static Entry Find(string name, bool create)
        {
            Load();
            if (string.IsNullOrEmpty(name)) return null;
            for (int entryIndex = 0; entryIndex < _book.entries.Count; entryIndex++)
            {
                if (string.Equals(_book.entries[entryIndex].name, name, StringComparison.OrdinalIgnoreCase))
                    return _book.entries[entryIndex];
            }
            if (!create) return null;
            var entry = new Entry { name = name, rating = START_RATING };
            _book.entries.Add(entry);
            return entry;
        }

        static string SavePath => string.IsNullOrEmpty(_overridePath)
            ? Path.Combine(Application.persistentDataPath, FILE_NAME)
            : _overridePath;

        static void Load()
        {
            if (_book != null) return;
            bool migrated = false;
            _book = Agent_AtomicStore.ReadWithRecovery(
                SavePath,
                raw =>
                {
                    var book = MigrateBookJson(raw, out int fromVersion);
                    if (book != null && fromVersion < SCHEMA_VERSION) migrated = true;
                    return book;
                },
                () => new Book { schema_version = SCHEMA_VERSION },
                out _lastRecoveryStatus);

            if (migrated) Save();
        }

        static void Save()
        {
            if (_book == null) return;
            _book.schema_version = SCHEMA_VERSION;
            Agent_AtomicStore.WriteAtomic(SavePath, JsonUtility.ToJson(_book, true));
        }
    }
}
