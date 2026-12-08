using System;
using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Configurable simulation speed controller supporting <c>0.5x</c>, <c>1x</c>, <c>2x</c>,
    /// <c>4x</c>, and <c>HeadlessFastForward</c> without breaking fixed-timestep physics
    /// (<see cref="FIXED_TIMESTEP"/> = 0.01s) or AI decision determinism
    /// (<see cref="AI_DECISION_PERIOD"/> = 8 fixed ticks).
    ///
    /// Routes every time-scale change through <see cref="Agent_TimeFreeze"/> so there remains
    /// a single match-facing writer of <see cref="Time.timeScale"/>.
    /// </summary>
    public enum SimSpeedPreset
    {
        Half = 0,
        Normal = 1,
        Double = 2,
        Quad = 3,
        HeadlessFastForward = 4,
    }

    public static class Agent_SimSpeed
    {
        /// <summary>Project physics contract (ProjectSettings/TimeManager.asset): 100 Hz fixed step.</summary>
        public const float FIXED_TIMESTEP = 0.01f;

        /// <summary>ML-Agents DecisionRequester period: 1 decision per 8 fixed ticks (12.5 Hz).</summary>
        public const int AI_DECISION_PERIOD = 8;

        /// <summary>Headless fast-forward timeScale multiplier inside Agent_TimeFreeze.BenchmarkScale.</summary>
        public const float HEADLESS_SCALE = 32f;

        static SimSpeedPreset _current = SimSpeedPreset.Normal;
        static int _fixedTickCounter;

        public static event Action<SimSpeedPreset> PresetChanged;

        public static SimSpeedPreset Current => _current;

        public static bool IsHeadlessFastForward => _current == SimSpeedPreset.HeadlessFastForward;

        public static int FixedTickCounter => _fixedTickCounter;

        /// <summary>Numeric multiplier represented by a speed preset.</summary>
        public static float MultiplierOf(SimSpeedPreset preset)
        {
            return preset switch
            {
                SimSpeedPreset.Half => 0.5f,
                SimSpeedPreset.Normal => 1f,
                SimSpeedPreset.Double => 2f,
                SimSpeedPreset.Quad => 4f,
                SimSpeedPreset.HeadlessFastForward => HEADLESS_SCALE,
                _ => 1f,
            };
        }

        /// <summary>Short UI badge text for a speed preset.</summary>
        public static string LabelOf(SimSpeedPreset preset)
        {
            return preset switch
            {
                SimSpeedPreset.Half => "0.5x",
                SimSpeedPreset.Normal => "1x",
                SimSpeedPreset.Double => "2x",
                SimSpeedPreset.Quad => "4x",
                SimSpeedPreset.HeadlessFastForward => "FF",
                _ => "1x",
            };
        }

        /// <summary>
        /// Applies a speed preset while keeping <see cref="Time.fixedDeltaTime"/> locked at
        /// <see cref="FIXED_TIMESTEP"/> so physics integration and AI decision cadences remain
        /// identical across every playback rate.
        /// </summary>
        public static void SetPreset(SimSpeedPreset preset)
        {
            _current = preset;
            EnforceDeterministicFixedTimestep();

            if (preset == SimSpeedPreset.HeadlessFastForward)
            {
                Agent_TimeFreeze.SpectatorSpeed = 1f;
                Agent_TimeFreeze.BenchmarkScale = HEADLESS_SCALE;
            }
            else
            {
                Agent_TimeFreeze.BenchmarkScale = 1f;
                Agent_TimeFreeze.SpectatorSpeed = MultiplierOf(preset);
            }

            PresetChanged?.Invoke(_current);
        }

        /// <summary>Cycles through the interactive presets (0.5x -> 1x -> 2x -> 4x -> 0.5x).</summary>
        public static SimSpeedPreset CycleInteractive(bool includeHeadless = false)
        {
            SimSpeedPreset next = _current switch
            {
                SimSpeedPreset.Half => SimSpeedPreset.Normal,
                SimSpeedPreset.Normal => SimSpeedPreset.Double,
                SimSpeedPreset.Double => SimSpeedPreset.Quad,
                SimSpeedPreset.Quad => includeHeadless ? SimSpeedPreset.HeadlessFastForward : SimSpeedPreset.Half,
                SimSpeedPreset.HeadlessFastForward => SimSpeedPreset.Half,
                _ => SimSpeedPreset.Normal,
            };
            SetPreset(next);
            return next;
        }

        /// <summary>Resets to 1x normal speed and zeros the deterministic headless tick counter.</summary>
        public static void Reset()
        {
            _fixedTickCounter = 0;
            SetPreset(SimSpeedPreset.Normal);
        }

        /// <summary>Locks Unity's fixedDeltaTime to the 100 Hz contract without scaling it by playback speed.</summary>
        public static void EnforceDeterministicFixedTimestep()
        {
            if (Mathf.Abs(Time.fixedDeltaTime - FIXED_TIMESTEP) > 1e-6f)
            {
                Time.fixedDeltaTime = FIXED_TIMESTEP;
            }
        }

        /// <summary>True on fixed ticks where an AI agent should request a new decision (every 8 ticks).</summary>
        public static bool IsAiDecisionTick(int tickIndex, int decisionPeriod = AI_DECISION_PERIOD)
        {
            int period = Math.Max(1, decisionPeriod);
            return tickIndex >= 0 && (tickIndex % period) == 0;
        }

        /// <summary>
        /// Deterministic headless fast-forward stepper: advances exactly <paramref name="fixedTicks"/>
        /// iterations at constant <see cref="FIXED_TIMESTEP"/>, invoking <paramref name="onFixedTick"/>
        /// with <c>(tickIndex, FIXED_TIMESTEP, isAiDecisionTick)</c> regardless of wall-clock frame rate.
        /// Returns total simulated seconds advanced.
        /// </summary>
        public static float StepHeadless(int fixedTicks, Action<int, float, bool> onFixedTick, int decisionPeriod = AI_DECISION_PERIOD)
        {
            if (fixedTicks <= 0) return 0f;
            int executed = 0;
            for (int i = 0; i < fixedTicks; i++)
            {
                int tick = _fixedTickCounter++;
                bool decide = IsAiDecisionTick(tick, decisionPeriod);
                onFixedTick?.Invoke(tick, FIXED_TIMESTEP, decide);
                executed++;
            }
            return executed * FIXED_TIMESTEP;
        }
    }
}
