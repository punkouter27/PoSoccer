using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Decoupled match lifecycle event bus (<c>OnMatchStart</c>, <c>OnRoundEnd</c>,
    /// <c>OnMatchComplete</c>) with zero dependencies on rendering, UI, or audio playback.
    ///
    /// Subscribers receive immutable event snapshots and are invoked inside exception guards
    /// so a failing presentation/audio/telemetry listener can never stall match simulation.
    /// </summary>
    public static class Agent_MatchLifecycle
    {
        public readonly struct MatchStartEvent
        {
            public readonly string MatchId;
            public readonly string Format;
            public readonly string[] BlueLineup;
            public readonly string[] RedLineup;
            public readonly int TargetGoals;
            public readonly string TimestampUtc;

            public MatchStartEvent(string matchId, string format, string[] blueLineup, string[] redLineup, int targetGoals)
            {
                MatchId = matchId ?? "";
                Format = string.IsNullOrEmpty(format) ? "Exhibition" : format;
                BlueLineup = CloneArray(blueLineup);
                RedLineup = CloneArray(redLineup);
                TargetGoals = Math.Max(1, targetGoals);
                TimestampUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            }
        }

        public readonly struct RoundEndEvent
        {
            public readonly string MatchId;
            public readonly int RoundNumber;
            public readonly Agent_Soccer.Team? ScoringTeam;
            public readonly int BlueScore;
            public readonly int RedScore;
            public readonly float ElapsedSimSeconds;

            public bool IsGoal => ScoringTeam.HasValue;

            public RoundEndEvent(string matchId, int roundNumber, Agent_Soccer.Team? scoringTeam, int blueScore, int redScore, float elapsedSimSeconds)
            {
                MatchId = matchId ?? "";
                RoundNumber = Math.Max(1, roundNumber);
                ScoringTeam = scoringTeam;
                BlueScore = Math.Max(0, blueScore);
                RedScore = Math.Max(0, redScore);
                ElapsedSimSeconds = Math.Max(0f, elapsedSimSeconds);
            }
        }

        public readonly struct MatchCompleteEvent
        {
            public readonly string MatchId;
            public readonly string Format;
            public readonly Agent_Soccer.Team? Winner;
            public readonly int BlueScore;
            public readonly int RedScore;
            public readonly int TotalRounds;
            public readonly float ElapsedSimSeconds;
            public readonly string[] BlueLineup;
            public readonly string[] RedLineup;

            public int ScoreDelta => BlueScore - RedScore;

            public MatchCompleteEvent(string matchId, string format, Agent_Soccer.Team? winner, int blueScore, int redScore,
                int totalRounds, float elapsedSimSeconds, string[] blueLineup, string[] redLineup)
            {
                MatchId = matchId ?? "";
                Format = string.IsNullOrEmpty(format) ? "Exhibition" : format;
                Winner = winner;
                BlueScore = Math.Max(0, blueScore);
                RedScore = Math.Max(0, redScore);
                TotalRounds = Math.Max(0, totalRounds);
                ElapsedSimSeconds = Math.Max(0f, elapsedSimSeconds);
                BlueLineup = CloneArray(blueLineup);
                RedLineup = CloneArray(redLineup);
            }
        }

        static readonly List<Action<MatchStartEvent>> StartListeners = new();
        static readonly List<Action<RoundEndEvent>> RoundEndListeners = new();
        static readonly List<Action<MatchCompleteEvent>> CompleteListeners = new();

        public static event Action<MatchStartEvent> OnMatchStart
        {
            add { if (value != null && !StartListeners.Contains(value)) StartListeners.Add(value); }
            remove { StartListeners.Remove(value); }
        }

        public static event Action<RoundEndEvent> OnRoundEnd
        {
            add { if (value != null && !RoundEndListeners.Contains(value)) RoundEndListeners.Add(value); }
            remove { RoundEndListeners.Remove(value); }
        }

        public static event Action<MatchCompleteEvent> OnMatchComplete
        {
            add { if (value != null && !CompleteListeners.Contains(value)) CompleteListeners.Add(value); }
            remove { CompleteListeners.Remove(value); }
        }

        public static string ActiveMatchId { get; private set; }
        public static int CompletedRounds { get; private set; }
        public static bool IsMatchActive { get; private set; }

        public static MatchStartEvent EmitMatchStart(string matchId, string format, string[] blueLineup, string[] redLineup, int targetGoals)
        {
            ActiveMatchId = string.IsNullOrEmpty(matchId) ? Guid.NewGuid().ToString("N").Substring(0, 12) : matchId;
            CompletedRounds = 0;
            IsMatchActive = true;
            var evt = new MatchStartEvent(ActiveMatchId, format, blueLineup, redLineup, targetGoals);
            Dispatch(StartListeners, evt);
            return evt;
        }

        public static RoundEndEvent EmitRoundEnd(Agent_Soccer.Team? scoringTeam, int blueScore, int redScore, float elapsedSimSeconds)
        {
            CompletedRounds++;
            var evt = new RoundEndEvent(ActiveMatchId, CompletedRounds, scoringTeam, blueScore, redScore, elapsedSimSeconds);
            Dispatch(RoundEndListeners, evt);
            return evt;
        }

        public static MatchCompleteEvent EmitMatchComplete(string format, Agent_Soccer.Team? winner, int blueScore, int redScore,
            float elapsedSimSeconds, string[] blueLineup, string[] redLineup)
        {
            IsMatchActive = false;
            var evt = new MatchCompleteEvent(ActiveMatchId, format, winner, blueScore, redScore,
                CompletedRounds, elapsedSimSeconds, blueLineup, redLineup);
            Dispatch(CompleteListeners, evt);
            return evt;
        }

        /// <summary>Clears all subscribers and active match state (for isolated unit tests).</summary>
        public static void ClearForTests()
        {
            StartListeners.Clear();
            RoundEndListeners.Clear();
            CompleteListeners.Clear();
            ActiveMatchId = null;
            CompletedRounds = 0;
            IsMatchActive = false;
        }

        static void Dispatch<T>(List<Action<T>> listeners, T payload)
        {
            if (listeners.Count == 0) return;
            var snapshot = listeners.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i]?.Invoke(payload);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Agent_MatchLifecycle: subscriber error in {typeof(T).Name}: {ex.Message}");
                }
            }
        }

        static string[] CloneArray(string[] source)
        {
            if (source == null || source.Length == 0) return Array.Empty<string>();
            var copy = new string[source.Length];
            Array.Copy(source, copy, source.Length);
            return copy;
        }
    }
}
