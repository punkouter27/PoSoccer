using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Modular tournament bracket scheduler supporting three deterministic formats:
    ///   - <see cref="BracketFormat.SingleElimination"/> (seeded knockout with bye auto-advance)
    ///   - <see cref="BracketFormat.DoubleElimination"/> (winners bracket, losers bracket, grand final + optional bracket reset)
    ///   - <see cref="BracketFormat.FreeForAll"/> (deterministic round-robin schedule + points/goal-diff standings)
    ///
    /// Pure C# (no Unity scene or UI dependencies), fully deterministic, and JSON serializable.
    /// Defaults to the 8-player roster cap (<see cref="DEFAULT_MAX_ENTRANTS"/> = 8).
    /// </summary>
    public enum BracketFormat
    {
        SingleElimination = 0,
        DoubleElimination = 1,
        FreeForAll = 2,
    }

    public enum BracketLane
    {
        Winners = 0,
        Losers = 1,
        GrandFinal = 2,
        FreeForAll = 3,
    }

    [Serializable]
    public sealed class Agent_BracketScheduler
    {
        public const int DEFAULT_MAX_ENTRANTS = 8;
        public const string BYE = "";
        public const string BYE_LABEL = "BYE";

        [Serializable]
        public sealed class MatchNode
        {
            public string matchId;
            public BracketLane lane;
            public int round;
            public int slot;
            public string blue;
            public string red;
            public string winner;
            public string loser;
            public int blueScore;
            public int redScore;
            public string scoreLabel;
            public bool completed;
            public bool isBye;
            public bool active = true;

            public bool IsReady => active && !completed && !string.IsNullOrEmpty(blue) && !string.IsNullOrEmpty(red);
        }

        [Serializable]
        public sealed class StandingEntry
        {
            public string name;
            public int seed;
            public int played;
            public int wins;
            public int draws;
            public int losses;
            public int points;
            public int goalsFor;
            public int goalsAgainst;

            public int GoalDifference => goalsFor - goalsAgainst;
        }

        public BracketFormat format;
        public int bracketSize;
        public int entrantCount;
        public List<string> seeds = new();
        public List<MatchNode> matches = new();
        public List<StandingEntry> standings = new();
        public string champion;
        public bool finished;

        /// <summary>
        /// Builds a deterministic schedule for the requested format and entrants.
        /// Entrants are ordered by seed (index 0 = #1 seed). Pass <paramref name="ratingOf"/> to sort
        /// deterministically by descending rating with ordinal name tiebreaker before seeding.
        /// </summary>
        public static Agent_BracketScheduler Create(
            BracketFormat format,
            IList<string> entrants,
            Func<string, float> ratingOf = null,
            int maxEntrants = DEFAULT_MAX_ENTRANTS)
        {
            var cleaned = DeduplicateAndSeed(entrants, ratingOf, Math.Max(2, maxEntrants));
            var scheduler = new Agent_BracketScheduler
            {
                format = format,
                entrantCount = cleaned.Count,
                seeds = cleaned,
            };

            if (cleaned.Count == 0)
            {
                scheduler.bracketSize = 0;
                scheduler.finished = true;
                scheduler.champion = BYE;
                return scheduler;
            }

            if (cleaned.Count == 1)
            {
                scheduler.bracketSize = 2;
                scheduler.finished = true;
                scheduler.champion = cleaned[0];
                scheduler.standings.Add(new StandingEntry { name = cleaned[0], seed = 1 });
                return scheduler;
            }

            switch (format)
            {
                case BracketFormat.SingleElimination:
                    scheduler.BuildSingleElimination(cleaned);
                    break;
                case BracketFormat.DoubleElimination:
                    scheduler.BuildDoubleElimination(cleaned);
                    break;
                case BracketFormat.FreeForAll:
                    scheduler.BuildFreeForAll(cleaned);
                    break;
                default:
                    scheduler.BuildSingleElimination(cleaned);
                    break;
            }

            return scheduler;
        }

        /// <summary>Deterministic seeding: deduplicated, sorted by rating descending then ordinal name.</summary>
        public static List<string> DeduplicateAndSeed(
            IList<string> entrants,
            Func<string, float> ratingOf = null,
            int maxEntrants = DEFAULT_MAX_ENTRANTS)
        {
            var result = new List<string>();
            if (entrants == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entrants.Count; i++)
            {
                string name = entrants[i];
                if (string.IsNullOrWhiteSpace(name)) continue;
                string trimmed = name.Trim();
                if (seen.Add(trimmed)) result.Add(trimmed);
            }

            if (ratingOf != null)
            {
                result.Sort((a, b) =>
                {
                    int cmp = ratingOf(b).CompareTo(ratingOf(a));
                    return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
                });
            }

            if (result.Count > maxEntrants) result.RemoveRange(maxEntrants, result.Count - maxEntrants);
            return result;
        }

        /// <summary>Smallest power of two >= <paramref name="count"/>, minimum 2.</summary>
        public static int NextPowerOfTwo(int count)
        {
            int size = 2;
            while (size < count) size <<= 1;
            return size;
        }

        /// <summary>Standard top-seed pairing order (e.g. for 8: 0,7,3,4,1,6,2,5 so #1 and #2 meet only in the final).</summary>
        public static int[] StandardSeedOrder(int size)
        {
            var order = new List<int> { 0, 1 };
            while (order.Count < size)
            {
                int nextSize = order.Count * 2;
                var expanded = new List<int>(nextSize);
                for (int i = 0; i < order.Count; i++)
                {
                    int s = order[i];
                    expanded.Add(s);
                    expanded.Add(nextSize - 1 - s);
                }
                order = expanded;
            }
            return order.ToArray();
        }

        /// <summary>Returns the next playable match in deterministic schedule order.</summary>
        public bool TryNextMatch(out MatchNode next)
        {
            next = null;
            if (finished) return false;
            for (int i = 0; i < matches.Count; i++)
            {
                if (matches[i].IsReady)
                {
                    next = matches[i];
                    return true;
                }
            }
            return false;
        }

        /// <summary>Finds a match by its unique <see cref="MatchNode.matchId"/>.</summary>
        public MatchNode FindMatch(string matchId)
        {
            if (string.IsNullOrEmpty(matchId)) return null;
            for (int i = 0; i < matches.Count; i++)
            {
                if (string.Equals(matches[i].matchId, matchId, StringComparison.Ordinal)) return matches[i];
            }
            return null;
        }

        /// <summary>
        /// Records the result of a scheduled match and propagates winners/losers/standings.
        /// In knockout formats, tied scores advance the higher seed deterministically unless
        /// <paramref name="explicitWinner"/> is supplied.
        /// </summary>
        public bool RecordResult(string matchId, int blueScore, int redScore, string explicitWinner = null)
        {
            var node = FindMatch(matchId);
            if (node == null || !node.IsReady) return false;

            node.blueScore = Math.Max(0, blueScore);
            node.redScore = Math.Max(0, redScore);
            node.scoreLabel = $"{node.blueScore}-{node.redScore}";
            node.completed = true;

            if (format == BracketFormat.FreeForAll)
            {
                ApplyFreeForAllResult(node);
                return true;
            }

            string winner;
            if (!string.IsNullOrEmpty(explicitWinner) &&
                (string.Equals(explicitWinner, node.blue, StringComparison.Ordinal) ||
                 string.Equals(explicitWinner, node.red, StringComparison.Ordinal)))
            {
                winner = explicitWinner;
            }
            else if (node.blueScore > node.redScore)
            {
                winner = node.blue;
            }
            else if (node.redScore > node.blueScore)
            {
                winner = node.red;
            }
            else
            {
                winner = HigherSeed(node.blue, node.red);
            }

            node.winner = winner;
            node.loser = string.Equals(winner, node.blue, StringComparison.Ordinal) ? node.red : node.blue;

            if (format == BracketFormat.SingleElimination)
            {
                PropagateSingleElimination(node);
            }
            else if (format == BracketFormat.DoubleElimination)
            {
                PropagateDoubleElimination(node);
            }

            return true;
        }

        /// <summary>Returns whichever entrant has the better (lower index) seed.</summary>
        public string HigherSeed(string a, string b)
        {
            int seedA = SeedIndexOf(a);
            int seedB = SeedIndexOf(b);
            if (seedA < 0) return b;
            if (seedB < 0) return a;
            return seedA <= seedB ? a : b;
        }

        public int SeedIndexOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            for (int i = 0; i < seeds.Count; i++)
            {
                if (string.Equals(seeds[i], name, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        public string ToJson() => JsonUtility.ToJson(this, true);

        public static Agent_BracketScheduler FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonUtility.FromJson<Agent_BracketScheduler>(json);
            }
            catch
            {
                return null;
            }
        }

        // -- Single Elimination ---------------------------------------------------

        void BuildSingleElimination(List<string> seeded)
        {
            bracketSize = NextPowerOfTwo(seeded.Count);
            int rounds = Log2(bracketSize);
            int[] order = StandardSeedOrder(bracketSize);

            for (int round = 0; round < rounds; round++)
            {
                int matchCount = bracketSize >> (round + 1);
                for (int slot = 0; slot < matchCount; slot++)
                {
                    var node = new MatchNode
                    {
                        matchId = $"SE-R{round}-M{slot}",
                        lane = BracketLane.Winners,
                        round = round,
                        slot = slot,
                        blue = BYE,
                        red = BYE,
                        active = true,
                    };
                    if (round == 0)
                    {
                        int seedA = order[slot * 2];
                        int seedB = order[slot * 2 + 1];
                        node.blue = seedA < seeded.Count ? seeded[seedA] : BYE;
                        node.red = seedB < seeded.Count ? seeded[seedB] : BYE;
                    }
                    matches.Add(node);
                }
            }

            ResolveAllByes();
        }

        void PropagateSingleElimination(MatchNode completedNode)
        {
            int rounds = Log2(bracketSize);
            if (completedNode.round + 1 >= rounds)
            {
                champion = completedNode.winner;
                finished = true;
                return;
            }

            var next = FindMatch($"SE-R{completedNode.round + 1}-M{completedNode.slot / 2}");
            if (next == null) return;
            if ((completedNode.slot & 1) == 0) next.blue = completedNode.winner;
            else next.red = completedNode.winner;
            ResolveAllByes();
        }

        // -- Double Elimination ---------------------------------------------------

        void BuildDoubleElimination(List<string> seeded)
        {
            bracketSize = NextPowerOfTwo(seeded.Count);
            int wbRounds = Log2(bracketSize);
            int[] order = StandardSeedOrder(bracketSize);

            // Winners bracket
            for (int round = 0; round < wbRounds; round++)
            {
                int count = bracketSize >> (round + 1);
                for (int slot = 0; slot < count; slot++)
                {
                    var node = new MatchNode
                    {
                        matchId = $"WB-R{round}-M{slot}",
                        lane = BracketLane.Winners,
                        round = round,
                        slot = slot,
                        blue = BYE,
                        red = BYE,
                        active = true,
                    };
                    if (round == 0)
                    {
                        int seedA = order[slot * 2];
                        int seedB = order[slot * 2 + 1];
                        node.blue = seedA < seeded.Count ? seeded[seedA] : BYE;
                        node.red = seedB < seeded.Count ? seeded[seedB] : BYE;
                    }
                    matches.Add(node);
                }
            }

            // Losers bracket: 2 * (wbRounds - 1) rounds when bracketSize >= 4.
            int lbRounds = Math.Max(0, 2 * (wbRounds - 1));
            for (int lbRound = 0; lbRound < lbRounds; lbRound++)
            {
                int matchCount = bracketSize >> (2 + (lbRound / 2));
                for (int slot = 0; slot < matchCount; slot++)
                {
                    matches.Add(new MatchNode
                    {
                        matchId = $"LB-R{lbRound}-M{slot}",
                        lane = BracketLane.Losers,
                        round = lbRound,
                        slot = slot,
                        blue = BYE,
                        red = BYE,
                        active = true,
                    });
                }
            }

            // Grand Final + conditional Reset match (active only if Losers champion wins GF-1).
            matches.Add(new MatchNode
            {
                matchId = "GF-1",
                lane = BracketLane.GrandFinal,
                round = 0,
                slot = 0,
                blue = BYE,
                red = BYE,
                active = true,
            });
            matches.Add(new MatchNode
            {
                matchId = "GF-RESET",
                lane = BracketLane.GrandFinal,
                round = 1,
                slot = 0,
                blue = BYE,
                red = BYE,
                active = false,
            });

            ResolveAllByes();
        }

        void PropagateDoubleElimination(MatchNode node)
        {
            int wbRounds = Log2(bracketSize);
            int lbRounds = Math.Max(0, 2 * (wbRounds - 1));

            if (node.lane == BracketLane.Winners)
            {
                // Advance winner in Winners bracket or into Grand Final.
                if (node.round + 1 < wbRounds)
                {
                    var nextWb = FindMatch($"WB-R{node.round + 1}-M{node.slot / 2}");
                    if (nextWb != null)
                    {
                        if ((node.slot & 1) == 0) nextWb.blue = node.winner;
                        else nextWb.red = node.winner;
                    }
                }
                else
                {
                    var gf1 = FindMatch("GF-1");
                    if (gf1 != null) gf1.blue = node.winner;
                }

                // Drop loser into Losers bracket (or directly into GF-1 red for 2-player DE).
                if (lbRounds == 0)
                {
                    var gf1 = FindMatch("GF-1");
                    if (gf1 != null) gf1.red = node.loser;
                }
                else if (node.round == 0)
                {
                    var lb0 = FindMatch($"LB-R0-M{node.slot / 2}");
                    if (lb0 != null)
                    {
                        if ((node.slot & 1) == 0) lb0.blue = node.loser;
                        else lb0.red = node.loser;
                    }
                }
                else
                {
                    int targetLbRound = 2 * node.round - 1;
                    int lbMatchCount = bracketSize >> (2 + (targetLbRound / 2));
                    // Reverse-slot cross-seeding avoids immediate rematches from Winners bracket.
                    int targetSlot = Math.Max(0, Math.Min(lbMatchCount - 1, lbMatchCount - 1 - node.slot));
                    var lbDrop = FindMatch($"LB-R{targetLbRound}-M{targetSlot}");
                    if (lbDrop != null) lbDrop.red = node.loser;
                }
            }
            else if (node.lane == BracketLane.Losers)
            {
                if (node.round + 1 >= lbRounds)
                {
                    var gf1 = FindMatch("GF-1");
                    if (gf1 != null) gf1.red = node.winner;
                }
                else if ((node.round & 1) == 0)
                {
                    // Even LB round -> Odd LB round (1:1 slot, waiting for WB drop in red).
                    var nextLb = FindMatch($"LB-R{node.round + 1}-M{node.slot}");
                    if (nextLb != null) nextLb.blue = node.winner;
                }
                else
                {
                    // Odd LB round -> Even LB round (halving pairs).
                    var nextLb = FindMatch($"LB-R{node.round + 1}-M{node.slot / 2}");
                    if (nextLb != null)
                    {
                        if ((node.slot & 1) == 0) nextLb.blue = node.winner;
                        else nextLb.red = node.winner;
                    }
                }
            }
            else if (node.lane == BracketLane.GrandFinal)
            {
                if (node.matchId == "GF-1")
                {
                    if (string.Equals(node.winner, node.blue, StringComparison.Ordinal))
                    {
                        champion = node.winner;
                        finished = true;
                    }
                    else
                    {
                        // Losers champion handed Winners champion their first loss -> bracket reset!
                        var reset = FindMatch("GF-RESET");
                        if (reset != null)
                        {
                            reset.active = true;
                            reset.blue = node.blue;
                            reset.red = node.red;
                        }
                    }
                }
                else
                {
                    champion = node.winner;
                    finished = true;
                }
            }

            ResolveAllByes();
        }

        // -- Free-For-All (Deterministic Round-Robin) -----------------------------

        void BuildFreeForAll(List<string> seeded)
        {
            bracketSize = seeded.Count;
            standings.Clear();
            for (int i = 0; i < seeded.Count; i++)
            {
                standings.Add(new StandingEntry { name = seeded[i], seed = i + 1 });
            }

            // Circle-method round-robin: deterministic pairing, BYE sentinel for odd counts.
            var ring = new List<string>(seeded);
            if ((ring.Count & 1) == 1) ring.Add(BYE);
            int n = ring.Count;
            int totalRounds = n - 1;
            int half = n / 2;

            for (int round = 0; round < totalRounds; round++)
            {
                int slot = 0;
                for (int pair = 0; pair < half; pair++)
                {
                    string a = ring[pair];
                    string b = ring[n - 1 - pair];
                    bool hasBye = string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b);
                    var node = new MatchNode
                    {
                        matchId = $"FFA-R{round}-M{slot}",
                        lane = BracketLane.FreeForAll,
                        round = round,
                        slot = slot,
                        blue = a,
                        red = b,
                        isBye = hasBye,
                        completed = hasBye,
                        winner = hasBye ? (string.IsNullOrEmpty(a) ? b : a) : BYE,
                        scoreLabel = hasBye ? BYE_LABEL : "",
                        active = true,
                    };
                    matches.Add(node);
                    slot++;
                }

                // Rotate ring keeping index 0 fixed.
                string last = ring[n - 1];
                for (int idx = n - 1; idx >= 2; idx--) ring[idx] = ring[idx - 1];
                ring[1] = last;
            }
        }

        void ApplyFreeForAllResult(MatchNode node)
        {
            var blueEntry = FindStanding(node.blue);
            var redEntry = FindStanding(node.red);
            if (blueEntry != null)
            {
                blueEntry.played++;
                blueEntry.goalsFor += node.blueScore;
                blueEntry.goalsAgainst += node.redScore;
            }
            if (redEntry != null)
            {
                redEntry.played++;
                redEntry.goalsFor += node.redScore;
                redEntry.goalsAgainst += node.blueScore;
            }

            if (node.blueScore > node.redScore)
            {
                node.winner = node.blue;
                node.loser = node.red;
                if (blueEntry != null) { blueEntry.wins++; blueEntry.points += 3; }
                if (redEntry != null) redEntry.losses++;
            }
            else if (node.redScore > node.blueScore)
            {
                node.winner = node.red;
                node.loser = node.blue;
                if (redEntry != null) { redEntry.wins++; redEntry.points += 3; }
                if (blueEntry != null) blueEntry.losses++;
            }
            else
            {
                node.winner = BYE;
                node.loser = BYE;
                if (blueEntry != null) { blueEntry.draws++; blueEntry.points += 1; }
                if (redEntry != null) { redEntry.draws++; redEntry.points += 1; }
            }

            SortStandings();

            bool anyRemaining = false;
            for (int i = 0; i < matches.Count; i++)
            {
                if (!matches[i].completed) { anyRemaining = true; break; }
            }

            if (!anyRemaining)
            {
                finished = true;
                champion = standings.Count > 0 ? standings[0].name : BYE;
            }
        }

        StandingEntry FindStanding(string name)
        {
            for (int i = 0; i < standings.Count; i++)
            {
                if (string.Equals(standings[i].name, name, StringComparison.Ordinal)) return standings[i];
            }
            return null;
        }

        void SortStandings()
        {
            standings.Sort((a, b) =>
            {
                int cmp = b.points.CompareTo(a.points);
                if (cmp != 0) return cmp;
                cmp = b.GoalDifference.CompareTo(a.GoalDifference);
                if (cmp != 0) return cmp;
                cmp = b.goalsFor.CompareTo(a.goalsFor);
                if (cmp != 0) return cmp;
                return a.seed.CompareTo(b.seed);
            });
        }

        // -- Bye Resolution -------------------------------------------------------

        /// <summary>
        /// Automatically resolves matches where one or both feeds are confirmed BYEs
        /// so entrants advance without playing phantom games.
        /// </summary>
        void ResolveAllByes()
        {
            if (format == BracketFormat.FreeForAll || finished) return;

            bool progress = true;
            int guard = 0;
            while (progress && !finished && guard++ < 64)
            {
                progress = false;
                for (int i = 0; i < matches.Count; i++)
                {
                    var node = matches[i];
                    if (!node.active || node.completed) continue;
                    if (!BothFeedsResolved(node)) continue;

                    bool hasBlue = !string.IsNullOrEmpty(node.blue);
                    bool hasRed = !string.IsNullOrEmpty(node.red);
                    if (hasBlue && hasRed) continue;

                    node.completed = true;
                    node.isBye = true;
                    node.scoreLabel = BYE_LABEL;
                    node.winner = hasBlue ? node.blue : hasRed ? node.red : BYE;
                    node.loser = BYE;
                    progress = true;

                    if (format == BracketFormat.SingleElimination) PropagateSingleElimination(node);
                    else if (format == BracketFormat.DoubleElimination) PropagateDoubleElimination(node);
                    break;
                }
            }
        }

        bool BothFeedsResolved(MatchNode node)
        {
            if (format == BracketFormat.SingleElimination)
            {
                if (node.round == 0) return true;
                var feedA = FindMatch($"SE-R{node.round - 1}-M{node.slot * 2}");
                var feedB = FindMatch($"SE-R{node.round - 1}-M{node.slot * 2 + 1}");
                return (feedA == null || feedA.completed) && (feedB == null || feedB.completed);
            }

            if (format == BracketFormat.DoubleElimination)
            {
                int wbRounds = Log2(bracketSize);
                int lbRounds = Math.Max(0, 2 * (wbRounds - 1));
                if (node.lane == BracketLane.Winners)
                {
                    if (node.round == 0) return true;
                    var feedA = FindMatch($"WB-R{node.round - 1}-M{node.slot * 2}");
                    var feedB = FindMatch($"WB-R{node.round - 1}-M{node.slot * 2 + 1}");
                    return (feedA == null || feedA.completed) && (feedB == null || feedB.completed);
                }
                if (node.lane == BracketLane.Losers)
                {
                    if (node.round == 0)
                    {
                        var feedA = FindMatch($"WB-R0-M{node.slot * 2}");
                        var feedB = FindMatch($"WB-R0-M{node.slot * 2 + 1}");
                        return (feedA == null || feedA.completed) && (feedB == null || feedB.completed);
                    }
                    if ((node.round & 1) == 1)
                    {
                        var lbPrev = FindMatch($"LB-R{node.round - 1}-M{node.slot}");
                        int wbRound = (node.round + 1) / 2;
                        int lbMatchCount = bracketSize >> (2 + (node.round / 2));
                        int wbSlot = Math.Max(0, lbMatchCount - 1 - node.slot);
                        var wbDrop = FindMatch($"WB-R{wbRound}-M{wbSlot}");
                        return (lbPrev == null || lbPrev.completed) && (wbDrop == null || wbDrop.completed);
                    }
                    else
                    {
                        var feedA = FindMatch($"LB-R{node.round - 1}-M{node.slot * 2}");
                        var feedB = FindMatch($"LB-R{node.round - 1}-M{node.slot * 2 + 1}");
                        return (feedA == null || feedA.completed) && (feedB == null || feedB.completed);
                    }
                }
                if (node.lane == BracketLane.GrandFinal && node.matchId == "GF-1")
                {
                    var wbFinal = FindMatch($"WB-R{wbRounds - 1}-M0");
                    var lbFinal = lbRounds > 0 ? FindMatch($"LB-R{lbRounds - 1}-M0") : wbFinal;
                    return (wbFinal == null || wbFinal.completed) && (lbFinal == null || lbFinal.completed);
                }
            }

            return true;
        }

        static int Log2(int powerOfTwo)
        {
            int r = 0;
            int v = powerOfTwo;
            while (v > 1) { v >>= 1; r++; }
            return r;
        }
    }
}
