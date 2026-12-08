using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Dynamic 8-player roster configuration manifest (up to 4v4).
    ///
    /// Populates fixed-geometry roster slots from validated <see cref="Reward_Settings"/>
    /// agent configurations and produces explicit, accessible slot states
    /// (<see cref="RosterSlotState.Occupied"/>, <see cref="RosterSlotState.Unassigned"/>,
    /// <see cref="RosterSlotState.Locked"/>, <see cref="RosterSlotState.Loading"/>)
    /// plus compact live metadata (Elo rating, tactical archetype, and brain validation state)
    /// so UI grids render with zero layout shift during population.
    /// </summary>
    public enum RosterSlotState
    {
        Occupied = 0,
        Unassigned = 1,
        Locked = 2,
        Loading = 3,
    }

    public enum AgentValidationState
    {
        Valid = 0,
        FallbackBot = 1,
        InvalidContract = 2,
        MissingBrain = 3,
    }

    public static class Agent_RosterManifest
    {
        /// <summary>Hard roster cap: 8 active players total (supports up to 4v4).</summary>
        public const int MAX_ROSTER = 8;

        /// <summary>Maximum players per side (4v4).</summary>
        public const int MAX_TEAM_SIZE = 4;

        public sealed class SlotDescriptor
        {
            public int SlotIndex;
            public RosterSlotState State;
            public Reward_Settings Profile;
            public string EntityId;
            public string DisplayName;
            public float EloRating;
            public string Archetype;
            public AgentValidationState Validation;
            public string AccessibleLabel;

            public bool IsInteractive => State == RosterSlotState.Occupied;
        }

        /// <summary>
        /// Selects up to <paramref name="maxSlots"/> (default 8) distinct profiles, prioritizing
        /// contract-validated trained brains first so 4v4 and 8-player cups always field ready agents.
        /// </summary>
        public static Reward_Settings[] SelectActiveRoster(
            IList<Reward_Settings> candidates,
            Func<Reward_Settings, AgentValidationState> validator = null,
            int maxSlots = MAX_ROSTER)
        {
            int cap = Mathf.Clamp(maxSlots, 1, MAX_ROSTER);
            if (candidates == null || candidates.Count == 0) return Array.Empty<Reward_Settings>();

            var check = validator ?? ValidateProfile;
            var ready = new List<Reward_Settings>(cap);
            var locked = new List<Reward_Settings>(cap);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                var p = candidates[i];
                if (p == null) continue;
                string key = string.IsNullOrEmpty(p.playerName) ? p.name : p.playerName;
                if (!seen.Add(key)) continue;

                if (check(p) == AgentValidationState.Valid) ready.Add(p);
                else locked.Add(p);
            }

            var selected = new List<Reward_Settings>(cap);
            for (int i = 0; i < ready.Count && selected.Count < cap; i++) selected.Add(ready[i]);
            for (int i = 0; i < locked.Count && selected.Count < cap; i++) selected.Add(locked[i]);
            return selected.ToArray();
        }

        /// <summary>
        /// Builds a fixed-length manifest of <paramref name="maxSlots"/> slots (default 8) from the
        /// validated candidate profiles. Unfilled trailing slots become <see cref="RosterSlotState.Unassigned"/>
        /// (or <see cref="RosterSlotState.Loading"/> when <paramref name="isLoading"/> is true).
        /// </summary>
        public static SlotDescriptor[] BuildSlots(
            IList<Reward_Settings> candidates,
            Func<string, float> ratingOf = null,
            Func<Reward_Settings, AgentValidationState> validator = null,
            int maxSlots = MAX_ROSTER,
            bool isLoading = false)
        {
            int count = Mathf.Clamp(maxSlots, 1, MAX_ROSTER);
            var slots = new SlotDescriptor[count];
            var getElo = ratingOf ?? Agent_Elo.RatingOf;
            var check = validator ?? ValidateProfile;

            if (isLoading)
            {
                for (int i = 0; i < count; i++)
                {
                    slots[i] = new SlotDescriptor
                    {
                        SlotIndex = i,
                        State = RosterSlotState.Loading,
                        DisplayName = "LOADING",
                        EntityId = "",
                        EloRating = Agent_Elo.START_RATING,
                        Archetype = "SYNC",
                        Validation = AgentValidationState.MissingBrain,
                        AccessibleLabel = $"Slot {i + 1}: Loading agent manifest",
                    };
                }
                return slots;
            }

            var active = SelectActiveRoster(candidates, check, count);
            bool anyValid = false;
            for (int i = 0; i < active.Length; i++)
            {
                if (check(active[i]) == AgentValidationState.Valid) { anyValid = true; break; }
            }

            for (int i = 0; i < count; i++)
            {
                if (i >= active.Length || active[i] == null)
                {
                    slots[i] = new SlotDescriptor
                    {
                        SlotIndex = i,
                        State = RosterSlotState.Unassigned,
                        DisplayName = "OPEN SLOT",
                        EntityId = "",
                        EloRating = Agent_Elo.START_RATING,
                        Archetype = "EMPTY",
                        Validation = AgentValidationState.MissingBrain,
                        AccessibleLabel = $"Slot {i + 1}: Unassigned roster slot",
                    };
                    continue;
                }

                var profile = active[i];
                var validation = check(profile);
                bool pickable = validation == AgentValidationState.Valid || !anyValid;
                string displayName = string.IsNullOrEmpty(profile.playerName) ? $"AGENT {i + 1}" : profile.playerName;
                string entityId = ToUpperCamelCase(displayName);
                float elo = getElo(displayName);
                string arch = DeriveArchetype(profile);

                slots[i] = new SlotDescriptor
                {
                    SlotIndex = i,
                    State = pickable ? RosterSlotState.Occupied : RosterSlotState.Locked,
                    Profile = profile,
                    EntityId = entityId,
                    DisplayName = displayName,
                    EloRating = elo,
                    Archetype = arch,
                    Validation = pickable && validation != AgentValidationState.Valid
                        ? AgentValidationState.FallbackBot
                        : validation,
                    AccessibleLabel = pickable
                        ? $"Slot {i + 1}: {displayName}, {arch}, Elo {elo:0}, {ValidationLabel(validation)}"
                        : $"Slot {i + 1}: {displayName}, Locked ({ValidationLabel(validation)})",
                };
            }

            return slots;
        }

        /// <summary>Validates a profile's ONNX model against the runtime observation/action contract.</summary>
        public static AgentValidationState ValidateProfile(Reward_Settings profile)
        {
            if (profile == null || profile.brainModel == null) return AgentValidationState.MissingBrain;
            try
            {
                return Agent_Soccer.ModelFitsContract(profile.brainModel)
                    ? AgentValidationState.Valid
                    : AgentValidationState.InvalidContract;
            }
            catch
            {
                return AgentValidationState.InvalidContract;
            }
        }

        /// <summary>Derives a concise, deterministic tactical archetype badge from a profile's reward weights.</summary>
        public static string DeriveArchetype(Reward_Settings profile)
        {
            if (profile == null) return "ROOKIE";
            if (profile.defensivePositionScale >= 0.0003f || Mathf.Abs(profile.goalConceded) >= 1.15f)
                return "WALL";
            if (profile.goalScorer >= 1.25f)
                return "FINISHER";
            if (profile.assist >= 0.35f || profile.possessionScale >= 0.001f)
                return "PLAYMAKER";
            if (profile.ballProximityScale >= 0.025f)
                return "PRESSER";
            return "ALL-ROUND";
        }

        /// <summary>Short validation badge string for tooltips and status labels.</summary>
        public static string ValidationLabel(AgentValidationState state)
        {
            return state switch
            {
                AgentValidationState.Valid => "ONNX OK",
                AgentValidationState.FallbackBot => "BOT",
                AgentValidationState.InvalidContract => "CONTRACT",
                AgentValidationState.MissingBrain => "LOCKED",
                _ => "LOCKED",
            };
        }

        /// <summary>Converts raw character names (e.g. "MATT", "goal_post") into strict UpperCamelCase.</summary>
        public static string ToUpperCamelCase(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Entity";
            var chars = new char[raw.Length];
            int length = 0;
            bool capitalizeNext = true;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!char.IsLetterOrDigit(c))
                {
                    capitalizeNext = true;
                    continue;
                }
                if (capitalizeNext)
                {
                    chars[length++] = char.ToUpperInvariant(c);
                    capitalizeNext = false;
                }
                else
                {
                    chars[length++] = char.ToLowerInvariant(c);
                }
            }
            if (length == 0) return "Entity";
            if (!char.IsLetter(chars[0])) return "E" + new string(chars, 0, length);
            return new string(chars, 0, length);
        }
    }
}
