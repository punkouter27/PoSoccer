using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.SceneManagement;

namespace PoSoccer
{
    /// <summary>
    /// Demo (attract) mode, Po Game Standard C13. After <see cref="Agent_DemoModeSettings.idleSeconds"/>
    /// with no keyboard, mouse, touch or gamepad input:
    ///
    ///   - in a WATCH match (every slot already on its brain) it hides the HUD's control
    ///     band and the corner chrome and cycles the showcase cameras in place;
    ///   - on the menu, or in a 1-player / testbed match, it starts an all-AI exhibition
    ///     (two random characters from the pickable roster, every slot on its trained policy,
    ///     inference only) and runs it the same way, back to back.
    ///
    /// Any input leaves: an in-place demo restores the HUD, chrome and camera; a demo
    /// exhibition returns to the menu. A demo match that reaches full time updates Elo like
    /// any exhibition (Agent_MatchResult, 2026-11-22); one left early records nothing.
    ///
    /// Installed once per process from code (DontDestroyOnLoad), never in a scene, and not at
    /// all in batch mode, on a Null graphics device (training, eval, the headless test runners)
    /// or while a trainer is connected - an unattended run must never wander off to a demo.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [DisallowMultipleComponent]
    public sealed class Agent_DemoMode : MonoBehaviour
    {
        /// <summary>Master switch (tests and tools may turn it off).</summary>
        public static bool Enabled = true;

        /// <summary>True while demo mode is showing.</summary>
        public static bool Active { get; private set; }

        /// <summary>True for a match that demo mode itself started (input returns to the menu).</summary>
        public static bool DemoMatch { get; private set; }

        /// <summary>Characters a demo exhibition may field. Agent_MainMenu fills it from its roster.</summary>
        public static Reward_Settings[] Pool;

        Agent_DemoModeSettings _settings;
        System.IDisposable _anyButton;
        bool _buttonPressed;
        float _idleSeconds;

        /// <summary>
        /// Longest single frame the demo clocks (idle wait and camera dwell) count. A longer frame
        /// is skipped entirely: the WebGL player's first frame arrives after a ~70 s shader warm-up,
        /// and a background tab or a stall delivers one multi-second frame. Counting those as idle
        /// started the demo the moment the page became playable, and a stall cut a camera shot short.
        /// </summary>
        public const float MAX_IDLE_STEP = 0.25f;

        /// <summary>A demo clock after one frame of <paramref name="frameSeconds"/>: frames longer than
        /// <see cref="MAX_IDLE_STEP"/> (or negative) add nothing (pure, for tests).</summary>
        public static float AdvanceClock(float clockSeconds, float frameSeconds) =>
            frameSeconds > 0f && frameSeconds <= MAX_IDLE_STEP ? clockSeconds + frameSeconds : clockSeconds;

        /// <summary>Idle time after one frame of <paramref name="frameSeconds"/> (pure, for tests).</summary>
        public static float AccumulateIdle(float idleSeconds, float frameSeconds) =>
            AdvanceClock(idleSeconds, frameSeconds);

        /// <summary>Advances the camera-dwell clock by one frame; true (and the clock restarts) when the
        /// shot has been on screen for <paramref name="dwellSeconds"/> (pure, for tests).</summary>
        public static bool ShotDue(ref float shotSeconds, float frameSeconds, float dwellSeconds)
        {
            shotSeconds = AdvanceClock(shotSeconds, frameSeconds);
            if (shotSeconds < dwellSeconds) return false;
            shotSeconds = 0f;
            return true;
        }
        float _shotSeconds;
        int _shotIndex;
        float _matchOverSince = -1f;
        Agent_HUD _hud;
        Agent_CameraFollow _camera;
        Agent_CameraFollow.CameraMode _savedMode;

        /// <summary>The settings in use (the shipped asset, or defaults).</summary>
        public Agent_DemoModeSettings Settings => _settings;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            Active = false;
            DemoMatch = false;
            Pool = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (Application.isBatchMode || Agent_Presentation.IsHeadless) return;
            if (FindAnyObjectByType<Agent_DemoMode>() != null) return;
            var host = new GameObject("DemoMode");
            DontDestroyOnLoad(host);
            host.AddComponent<Agent_DemoMode>();
        }

        /// <summary>True when an idle time has reached the threshold (pure, for tests).</summary>
        public static bool ShouldStart(float idleSeconds, float threshold) => idleSeconds >= threshold;

        void Awake()
        {
            _settings = Agent_DemoModeSettings.Load();
            _idleSeconds = 0f;
        }

        void OnEnable()
        {
            _anyButton = InputSystem.onAnyButtonPress.Call(_ => _buttonPressed = true);
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        void OnDisable()
        {
            _anyButton?.Dispose();
            _anyButton = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        bool InputThisFrame()
        {
            if (_buttonPressed)
            {
                _buttonPressed = false;
                return true;
            }
            var mouse = Mouse.current;
            if (mouse != null && (mouse.delta.ReadValue().sqrMagnitude > 4f || mouse.scroll.ReadValue().sqrMagnitude > 0f))
                return true;
            var touch = Touchscreen.current;
            if (touch != null && touch.primaryTouch.press.isPressed) return true;
            return false;
        }

        void Update()
        {
            float now = Time.unscaledTime;
            if (InputThisFrame())
            {
                _idleSeconds = 0f;
                if (Active) Exit();
                return;
            }
            if (!Active)
            {
                _idleSeconds = AccumulateIdle(_idleSeconds, Time.unscaledDeltaTime);
                if (Enabled && !TrainerConnected() && ShouldStart(_idleSeconds, _settings.idleSeconds)) Enter();
                return;
            }
            Tick(now, Time.unscaledDeltaTime);
        }

        static bool TrainerConnected() =>
            Unity.MLAgents.Academy.IsInitialized && Unity.MLAgents.Academy.Instance.IsCommunicatorOn;

        void Enter()
        {
            _idleSeconds = 0f;   // a failed start waits a full period before retrying
            var hud = FindAnyObjectByType<Agent_HUD>();
            bool match = hud != null && Agent_Presentation.IsMatchScene(hud);
            if (match && !Agent_MatchSetup.HumanControl && !Agent_MatchSetup.TestbedMode)
            {
                Begin(hud);
                return;
            }
            bool menu = SceneManager.GetActiveScene().name == _settings.menuScene;
            if ((menu || match) && _settings.startExhibitionFromMenu) StartExhibition();
        }

        /// <summary>Loads an all-AI exhibition of two random pool characters. False when the pool is too small.</summary>
        bool StartExhibition()
        {
            var pool = Pool;
            if (pool == null || pool.Length < 2) return false;
            // 4v4 (2026-12-14: the game is 4v4 only); smaller a side when the pool is
            // short, since a character never plays itself.
            int squad = Mathf.Min(Agent_MainMenu.TEAM_SIZE, pool.Length / 2);
            var shuffled = (Reward_Settings[])pool.Clone();
            for (int index = shuffled.Length - 1; index > 0; index--)
            {
                int swap = Random.Range(0, index + 1);
                (shuffled[index], shuffled[swap]) = (shuffled[swap], shuffled[index]);
            }
            var blueSquad = new Reward_Settings[squad];
            var redSquad = new Reward_Settings[squad];
            System.Array.Copy(shuffled, 0, blueSquad, 0, squad);
            System.Array.Copy(shuffled, squad, redSquad, 0, squad);
            Agent_TimeFreeze.ReleaseAll();
            Agent_MatchSetup.Clear();
            Agent_MatchSetup.Applied = true;
            Agent_MatchSetup.BlueSquad = blueSquad;
            Agent_MatchSetup.RedSquad = redSquad;
            DemoMatch = true;
            Active = true;
            _hud = null;
            SceneManager.LoadScene(_settings.matchScene);
            return true;
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Active && DemoMatch) StartCoroutine(BeginWhenHudReady());
        }

        IEnumerator BeginWhenHudReady()
        {
            for (int frame = 0; frame < 120 && Active; frame++)
            {
                yield return null;
                var hud = FindAnyObjectByType<Agent_HUD>();
                if (hud != null && hud.OverlayRoot != null)
                {
                    Begin(hud);
                    yield break;
                }
            }
        }

        void Begin(Agent_HUD hud)
        {
            Active = true;
            _hud = hud;
            _hud.SetDemoMode(true);
            Agent_Chrome.SetDemoHidden(true);
            var cam = Camera.main;
            _camera = cam != null ? cam.GetComponent<Agent_CameraFollow>() : null;
            if (_camera != null) _savedMode = _camera.Mode;
            _shotIndex = 0;
            _matchOverSince = -1f;
            NextShot();
        }

        void Tick(float now, float frameSeconds)
        {
            if (_hud == null) return;   // waiting for a demo exhibition's scene
            if (ShotDue(ref _shotSeconds, frameSeconds, _settings.cameraDwellSeconds)) NextShot();

            if (!_hud.MatchOver)
            {
                _matchOverSince = -1f;
                return;
            }
            if (_matchOverSince < 0f) _matchOverSince = now;
            else if (now - _matchOverSince >= _settings.nextMatchAfterSeconds && !StartExhibition())
            {
                // No roster to draw from (the match scene was opened directly): stay on the result.
                _matchOverSince = float.PositiveInfinity;
            }
        }

        void NextShot()
        {
            _shotSeconds = 0f;
            if (_camera == null) return;
            var shot = _settings.ShotAt(_shotIndex++);
            _camera.ClearFocus();
            switch (shot)
            {
                case Agent_DemoModeSettings.Shot.FollowBall:
                    _camera.SetCameraMode(Agent_CameraFollow.CameraMode.Follow);
                    break;
                case Agent_DemoModeSettings.Shot.Orbit:
                    _camera.SetCameraMode(Agent_CameraFollow.CameraMode.Orbit);
                    break;
                case Agent_DemoModeSettings.Shot.FocusPlayer:
                    _camera.SetCameraMode(Agent_CameraFollow.CameraMode.Broadcast);
                    var env = FindAnyObjectByType<Agent_EnvController>();
                    if (env != null && env.agents.Count > 0)
                    {
                        var agent = env.agents[Random.Range(0, env.agents.Count)];
                        if (agent != null) _camera.SetFocus(agent.transform);
                    }
                    break;
                default:
                    _camera.SetCameraMode(Agent_CameraFollow.CameraMode.Broadcast);
                    break;
            }
        }

        void Exit()
        {
            Active = false;
            if (DemoMatch)
            {
                DemoMatch = false;
                _hud = null;
                Agent_TimeFreeze.ReleaseAll();
                Agent_MatchSetup.Clear();
                SceneManager.LoadScene(_settings.menuScene);
                return;
            }
            if (_hud != null) _hud.SetDemoMode(false);
            Agent_Chrome.SetDemoHidden(false);
            if (_camera != null)
            {
                _camera.ClearFocus();
                _camera.SetCameraMode(_savedMode);
            }
            _hud = null;
        }
    }
}
