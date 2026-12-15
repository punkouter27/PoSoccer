using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace PoSoccer
{
    /// <summary>
    /// Opening menu (UI Toolkit, mobile portrait, safe-area).
    ///
    /// 2026-12-14 (owner request): THE GAME IS 4v4 ONLY. Two buttons:
    ///
    ///   PLAY 4v4    the human (bright blue, Blue slot 0) plus 3 AI against 4 AI.
    ///   WATCH 4v4   8 AI players.
    ///
    /// Each press draws a fresh random lineup from the match pool and kicks off.
    /// Every player is drawn as a plain red or blue box (Agent_MatchSetup.PlainKits),
    /// so the menu no longer shows characters. Removed the same day: the 1v1 mode,
    /// the 1v1 and 4v4 cups, the character grid and seats, ELO, CARDS and GALLERY.
    ///
    /// The match pool is the best-graded characters with a usable brain (highest
    /// evalWinRate4v4 first, then the 1v1 evalWinRate), at most <see cref="Agent_RosterManifest.MAX_ROSTER"/>.
    ///
    /// Structure lives in Resources/Menu.uxml and appearance in
    /// Resources/PoSoccerTheme.uss; this class binds them.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class Agent_MainMenu : MonoBehaviour
    {
        [Header("Roster (profile assets)")]
        [Tooltip("The reference brain. Benched from play (2026-11-08); the no-brain fallback.")]
        public Reward_Settings standard;
        public Reward_Settings matt;
        public Reward_Settings kim;
        public Reward_Settings nick;
        [Tooltip("The rule-based benchmark opponent (Reward_BOT). Never in the match pool.")]
        public Reward_Settings ruleBot;
        [Tooltip("Every character, trained or not (Editor_CreateCharacters wires this).")]
        public Reward_Settings[] characters;

        [Header("Flow")]
        public string matchScene = "SCN_Exhibition";

        /// <summary>Players per side. The game is 4v4 only (2026-12-14).</summary>
        public const int TEAM_SIZE = 4;

        const string TEMPLATE_RESOURCE = "Menu";
        const string HUMAN_MODE_KEY = "posoccer_menu_1p";

        // Keys written by the menu before 2026-12-14; ForgetLineup still clears them.
        static readonly string[] LegacyKeys = { "posoccer_lineup_blue", "posoccer_lineup_red", "posoccer_menu_mode" };

        /// <summary>Who plays: the best-graded characters with a usable brain.</summary>
        Reward_Settings[] _pool = System.Array.Empty<Reward_Settings>();
        bool _anyUsableBrain;
        bool _humanMode;

        VisualElement _root;
        Label _pitchNote, _backHint;
        Button _play, _watch, _soundButton;
        System.Action _openSettingsAction;
        float _backArmedUntil;

        /// <summary>True when the last match started was PLAY (the human in Blue slot 0).</summary>
        public bool HumanMode => _humanMode;

        void OnEnable()
        {
            // Android defaults to 30 fps unless something asks for more; this is the
            // first scene loaded and has no Agent_Bootstrap (2026-08-29).
            Application.targetFrameRate = 60;
            if (!Application.isBatchMode) Agent_Surfaces.WarmupPresentationShaders();

            // Reaching the menu means no lineup is chosen: statics outlive a scene
            // load in a player build, so every flag set by the last launch is
            // cleared here and owned by the launcher that sets it.
            Agent_MatchSetup.Clear();

            // Scene entries own the clock (Agent_TimeFreeze.ReleaseAll).
            Agent_TimeFreeze.ReleaseAll();

            // The chrome (MENU / SETTINGS / DEBUG) is guaranteed here; this scene has
            // no Agent_Bootstrap to do it.
            Agent_Presentation.EnsureChrome();

            // The health panel answers on the menu too, on its OWN GameObject:
            // Agent_Telemetry takes the UIDocument of whatever it sits on.
            if (FindAnyObjectByType<Agent_Telemetry>() == null)
            {
                new GameObject("Telemetry").AddComponent<Agent_Telemetry>();
            }

            var doc = GetComponent<UIDocument>();
            var root = doc.rootVisualElement;
            if (doc.panelSettings == null || root == null)
            {
                Debug.LogWarning("Agent_MainMenu: UIDocument needs a PanelSettings asset.");
                return;
            }

            LoadPool();
            _humanMode = PlayerPrefs.GetInt(HUMAN_MODE_KEY, 0) == 1;
            _root = root;
            Build();
        }

        void OnDisable()
        {
            if (_openSettingsAction != null)
            {
                Agent_SettingsSheet.ClearHost(_openSettingsAction);
            }
        }

        void Update()
        {
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null || !keyboard.escapeKey.wasPressedThisFrame)
            {
                return;
            }

            if (Agent_SettingsSheet.IsOpen)
            {
                Agent_SettingsSheet.Close();
                return;
            }

            if (Time.unscaledTime < _backArmedUntil)
            {
                Application.Quit();
                return;
            }

            _backArmedUntil = Time.unscaledTime + 2f;
            if (_backHint == null)
            {
                return;
            }
            Agent_UIStyle.SetShown(_backHint, true);
            _backHint.schedule.Execute(() => Agent_UIStyle.SetShown(_backHint, false)).ExecuteLater(2000);
        }

        /// <summary>
        /// Forgets the remembered PLAY/WATCH choice (and the pre-2026-12-14 lineup keys).
        /// For tests: PlayerPrefs are shared with every play session on the machine.
        /// </summary>
        public static void ForgetLineup()
        {
            PlayerPrefs.DeleteKey(HUMAN_MODE_KEY);
            for (int keyIndex = 0; keyIndex < LegacyKeys.Length; keyIndex++)
            {
                PlayerPrefs.DeleteKey(LegacyKeys[keyIndex]);
            }
        }

        // -- Pool -------------------------------------------------------------------

        /// <summary>
        /// The match pool: characters whose brain this runtime can run, best graded
        /// first (evalWinRate4v4, then evalWinRate; both stamped by evaluate.ps1), capped at MAX_ROSTER. With no
        /// usable brain at all every character is offered (fielding the scripted bot)
        /// under the brain note, so the game can still be started.
        /// </summary>
        void LoadPool()
        {
            var all = Compact(characters);
            if (all.Length == 0)
            {
                all = Compact(matt, kim, nick);
            }

            var usable = new List<Reward_Settings>(all.Length);
            for (int index = 0; index < all.Length; index++)
            {
                if (IsUsable(all[index]))
                {
                    usable.Add(all[index]);
                }
            }
            _anyUsableBrain = usable.Count > 0;
            var ranked = _anyUsableBrain ? usable : new List<Reward_Settings>(all);

            // Stable sort, best first: a brain with a 4v4 grade outranks one without (the game
            // is 4v4), 4v4-graded brains by that grade, the rest by the 1v1 benchmark; equal
            // grades keep the authored order.
            var order = new List<int>(ranked.Count);
            for (int index = 0; index < ranked.Count; index++)
            {
                order.Add(index);
            }
            order.Sort((left, right) =>
            {
                bool leftHas4v4 = ranked[left].evalWinRate4v4 >= 0f;
                bool rightHas4v4 = ranked[right].evalWinRate4v4 >= 0f;
                if (leftHas4v4 != rightHas4v4)
                {
                    return leftHas4v4 ? -1 : 1;
                }
                int byGrade = leftHas4v4
                    ? ranked[right].evalWinRate4v4.CompareTo(ranked[left].evalWinRate4v4)
                    : ranked[right].evalWinRate.CompareTo(ranked[left].evalWinRate);
                return byGrade != 0 ? byGrade : left.CompareTo(right);
            });

            int count = Mathf.Min(ranked.Count, Agent_RosterManifest.MAX_ROSTER);
            _pool = new Reward_Settings[count];
            for (int index = 0; index < count; index++)
            {
                _pool[index] = ranked[order[index]];
            }
            Agent_DemoMode.Pool = (Reward_Settings[])_pool.Clone();
        }

        /// <summary>
        /// A brain is USABLE when the profile carries one and it fits this runtime's
        /// observation contract: a model trained on an older contract is refused at
        /// Awake and the body is driven by the scripted bot, so `brainModel != null`
        /// alone would promise a brain the match will not field.
        /// </summary>
        static bool IsUsable(Reward_Settings profile)
        {
            if (profile == null || profile.brainModel == null)
            {
                return false;
            }
            try
            {
                return Agent_Soccer.ModelFitsContract(profile.brainModel);
            }
            catch (System.Exception)
            {
                // An LFS pointer stub or a corrupt asset throws on load; the menu must
                // not be what dies on a bad binary.
                return false;
            }
        }

        static Reward_Settings[] Compact(params Reward_Settings[] entries)
        {
            var list = new List<Reward_Settings>(entries == null ? 0 : entries.Length);
            if (entries == null)
            {
                return list.ToArray();
            }
            for (int entryIndex = 0; entryIndex < entries.Length; entryIndex++)
            {
                if (entries[entryIndex] != null && !list.Contains(entries[entryIndex]))
                {
                    list.Add(entries[entryIndex]);
                }
            }
            return list.ToArray();
        }

        // -- Build ------------------------------------------------------------------

        /// <summary>
        /// Instantiates Resources/Menu.uxml and binds it. Separate from OnEnable
        /// because a settings change can rebuild the screen.
        /// </summary>
        void Build()
        {
            _root.Clear();
            Agent_UIStyle.ApplyTheme(_root);

            var template = Resources.Load<VisualTreeAsset>(TEMPLATE_RESOURCE);
            if (template == null)
            {
                // The menu IS the screen - this is an error, not a warning.
                Debug.LogError($"Agent_MainMenu: '{TEMPLATE_RESOURCE}' not found in Resources; the menu cannot be built.");
                return;
            }
            template.CloneTree(_root);

            var safe = _root.Q<VisualElement>("safe");
            var header = _root.Q<VisualElement>("header");
            var footer = _root.Q<VisualElement>("footer");
            var options = _root.Q<VisualElement>("options");
            var brainNote = _root.Q<Label>("brain-note");
            _pitchNote = _root.Q<Label>("pitch-note");
            _backHint = _root.Q<Label>("back-hint");
            _play = _root.Q<Button>("play");
            _watch = _root.Q<Button>("watch");

            if (safe == null || _play == null || _watch == null || options == null || _pitchNote == null)
            {
                Debug.LogError($"Agent_MainMenu: '{TEMPLATE_RESOURCE}' is missing a bound element. " +
                               "Agent_EditMode_Theme pins the full name list.");
                return;
            }

            // Safe area stays in code: a device measurement, not a design token. Reserve
            // the top chrome buttons and the subtle lower-right build stamp.
            Agent_UIStyle.BindSafeArea(safe, Agent_Chrome.BAR_HEIGHT, Agent_Chrome.BOTTOM_BAR_HEIGHT);
            Agent_ResponsiveUI.Bind(_root);

            _play.clicked += () => QuickStart(true);
            Agent_UIStyle.WireTapFeedback(_play, 1.15f);
            _watch.clicked += () => QuickStart(false);
            Agent_UIStyle.WireTapFeedback(_watch, 1.08f);

            _soundButton = Agent_UIStyle.SoundToggleButton();
            options.Add(_soundButton);

            // SETTINGS is the chrome's top-right button (2026-11-07); the menu
            // registers as the sheet's host so it opens over this panel.
            _openSettingsAction = OpenSettings;
            Agent_SettingsSheet.SetHost(_openSettingsAction);

            if (brainNote != null)
            {
                Agent_UIStyle.SetShown(brainNote, !_anyUsableBrain);
            }

            int playNeeds = TEAM_SIZE * 2 - 1;
            int watchNeeds = TEAM_SIZE * 2;
            _play.SetEnabled(_pool.Length >= playNeeds);
            _watch.SetEnabled(_pool.Length >= watchNeeds);
            _pitchNote.text = _pool.Length < playNeeds
                ? $"4v4 needs {playNeeds} trained players · {_pool.Length} ready"
                : "PLAY: you are the bright blue player  ·  WASD/Arrows move  ·  Shift sprint  ·  Space kick";

            StageEntrance(header, 0);
            StageEntrance(footer, 90);
        }

        static void StageEntrance(VisualElement element, long delayMs)
        {
            if (element == null)
            {
                return;
            }
            element.AddToClassList("enter-from");
            element.schedule.Execute(() => element.RemoveFromClassList("enter-from")).ExecuteLater(delayMs + 16);
        }

        // -- Start a match ----------------------------------------------------------

        /// <summary>
        /// PLAY or WATCH: a fresh random 4v4 lineup from the pool, with the human in
        /// Blue slot 0 when <paramref name="human"/>, then kickoff.
        /// </summary>
        void QuickStart(bool human)
        {
            int aiNeeded = human ? TEAM_SIZE * 2 - 1 : TEAM_SIZE * 2;
            if (_pool.Length < aiNeeded)
            {
                return;
            }

            _humanMode = human;
            PlayerPrefs.SetInt(HUMAN_MODE_KEY, human ? 1 : 0);
            PlayerPrefs.Save();

            var shuffled = (Reward_Settings[])_pool.Clone();
            for (int index = shuffled.Length - 1; index > 0; index--)
            {
                int swap = Random.Range(0, index + 1);
                (shuffled[index], shuffled[swap]) = (shuffled[swap], shuffled[index]);
            }

            var blue = new Reward_Settings[TEAM_SIZE];
            var red = new Reward_Settings[TEAM_SIZE];
            int next = 0;
            for (int slot = 0; slot < TEAM_SIZE; slot++)
            {
                blue[slot] = human && slot == 0 ? Agent_HumanController.GetOrCreateProfile() : shuffled[next++];
            }
            for (int slot = 0; slot < TEAM_SIZE; slot++)
            {
                red[slot] = shuffled[next++];
            }

            // Statics outlive a scene load in a player build: clear before setting.
            Agent_MatchSetup.Clear();
            Agent_MatchSetup.Applied = true;
            Agent_MatchSetup.HumanControl = human;
            Agent_MatchSetup.BlueSquad = blue;
            Agent_MatchSetup.RedSquad = red;
            SceneManager.LoadScene(matchScene);
        }

        // -- Settings ---------------------------------------------------------------

        void OpenSettings()
        {
            if (_root == null)
            {
                return;
            }
            Agent_SettingsSheet.Open(_root, OnSettingsChanged);
        }

        /// <summary>Team colours come from USS classes, so only the mirrored sound label needs updating.</summary>
        void OnSettingsChanged()
        {
            if (_soundButton != null)
            {
                _soundButton.text = Agent_Audio.Muted ? "SND OFF" : "SND ON";
            }
        }
    }
}
