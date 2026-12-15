using UnityEngine;

namespace PoSoccer
{
    /// <summary>
    /// Builds the purely cosmetic parts of a soccer agent: the personality body
    /// colour, the team-coloured eye, the team frame outline and the identity
    /// letter. Split out of <see cref="Agent_Soccer"/> so the agent file carries
    /// observations, actions, locomotion and rewards only.
    ///
    /// Deliberately a static helper rather than a MonoBehaviour: the frame tuning
    /// values are [SerializeField] on Agent_Soccer and already serialized into
    /// SCN_Training and SCN_Exhibition. A component would have to be added to
    /// every agent GameObject in both scenes, and any miss would silently drop a
    /// player's outline and letter. A static call keeps the scenes untouched.
    /// </summary>
    public static class Agent_SoccerView
    {
        /// <summary>
        /// Team tint used by the eye and the frame outline.
        ///
        /// The two colours used to live here as static readonly fields. They now
        /// come from Agent_Palette, which is also what the HUD and the stylesheet
        /// read, so the colour-vision modes change the pitch and the UI together
        /// instead of only the half that happened to be wired.
        /// </summary>
        public static Color TeamColor(Agent_Soccer.Team team) => Agent_Palette.Team(team);

        /// <summary>
        /// Applies every cosmetic element to <paramref name="root"/>. Returns the
        /// identity-letter transform when this call created it, otherwise null —
        /// the caller keeps it upright in Update.
        ///
        /// 2026-08-11: added <paramref name="showPlayerLabel"/> so the user-facing
        /// scene can opt out of the "S/M/K/N" letter on each agent without editing
        /// the scene. The team frame, body tint and team eye still draw; only the
        /// TextMesh letter is skipped when false. Defaults to true so existing
        /// callers stay visually identical.
        /// </summary>
        public static Transform Build(Transform root, Reward_Settings rewards,
            Agent_Soccer.Team team, float frameInset, float frameThickness, float frameZ,
            bool showPlayerLabel = true)
        {
            if (root == null || rewards == null)
            {
                return null;
            }

            // Body wears the personality color; the eye shows the team.
            SpriteRenderer body = root.GetComponent<SpriteRenderer>();
            if (body != null && rewards.playerColor.a > 0f)
            {
                body.color = rewards.playerColor;
            }

            Color teamColor = TeamColor(team);

            Transform eye = root.Find("Eye");
            if (eye != null && eye.TryGetComponent(out SpriteRenderer eyeRenderer))
            {
                eyeRenderer.color = teamColor;
            }

            // Thick team-colored frame around the body: a 4-line LineRenderer
            // drawn just outside the body sprite so the team reads at a glance,
            // even on the small portrait phone view. We use a LineRenderer per
            // border instead of a 1.3x halo so the outline always looks line-shaped
            // and stays solid even when the sprite shape is non-square.
            if (body != null && body.sprite != null && root.Find("TeamFrame_Top") == null)
            {
                BuildTeamFrame(root, body, teamColor, frameInset, frameThickness, -frameZ);
            }

            // Identity: the player's NAME under the body (2026-11-08; it used to be a
            // single letter drawn ON the body, which sat over the face photo). The
            // tag stays upright and below the square however the body turns
            // (Agent_NameTag). Skipped when showPlayerLabel = false (clean-pitch option).
            // Also skipped under plain kits (2026-12-14): players are just red and blue.
            if (showPlayerLabel && !Agent_MatchSetup.PlainKits &&
                !string.IsNullOrEmpty(rewards.playerName) && root.Find("Label") == null)
            {
                var labelGo = new GameObject("Label");
                labelGo.transform.SetParent(root, false);

                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                // Dark copy one pixel down-right, so the name reads on grass and lines alike.
                AddNameText(labelGo.transform, "Shadow", rewards.playerName, font,
                    new Color(0f, 0f, 0f, 0.85f), new Vector3(0.012f, -0.012f, 0.001f), 5);
                AddNameText(labelGo.transform, "Name", rewards.playerName, font,
                    Color.white, Vector3.zero, 6);

                float below = 0.62f;
                if (body != null && body.sprite != null)
                {
                    below = body.sprite.bounds.extents.y * Mathf.Abs(root.lossyScale.y) + 0.16f;
                }
                labelGo.AddComponent<Agent_NameTag>().Bind(root, below);
                return labelGo.transform;
            }

            return null;
        }

        private static void AddNameText(Transform parent, string name, string text, Font font,
            Color color, Vector3 offset, int sortingOrder)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = offset;

            var mesh = go.AddComponent<TextMesh>();
            mesh.text = text;
            mesh.font = font;
            mesh.fontSize = 64;
            mesh.characterSize = 0.045f;
            mesh.anchor = TextAnchor.UpperCenter;
            mesh.alignment = TextAlignment.Center;
            mesh.fontStyle = FontStyle.Bold;
            mesh.color = color;

            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = font.material;
            renderer.sortingOrder = sortingOrder;
        }

        private static void BuildTeamFrame(Transform parent, SpriteRenderer body, Color color,
            float inset, float thickness, float zOffset)
        {
            // Read the sprite's local bounds. SpriteRenderer.bounds is world-space;
            // we want the half-extents in the body's LOCAL space so the frame
            // follows rotation and scale exactly.
            Bounds b = body.sprite.bounds;
            // body-local size = (bounds * 2) * transform.localScale (per axis).
            Vector3 bodyScale = body.transform.localScale;
            float halfW = b.extents.x * Mathf.Abs(bodyScale.x) + inset;
            float halfH = b.extents.y * Mathf.Abs(bodyScale.y) + inset;

            BuildTeamFrameEdge(parent, "TeamFrame_Top",
                new Vector3(-halfW, halfH, zOffset),
                new Vector3(halfW, halfH, zOffset),
                color, thickness, body.sortingLayerName, body.sortingOrder - 2);
            BuildTeamFrameEdge(parent, "TeamFrame_Bottom",
                new Vector3(-halfW, -halfH, zOffset),
                new Vector3(halfW, -halfH, zOffset),
                color, thickness, body.sortingLayerName, body.sortingOrder - 2);
            BuildTeamFrameEdge(parent, "TeamFrame_Left",
                new Vector3(-halfW, -halfH, zOffset),
                new Vector3(-halfW, halfH, zOffset),
                color, thickness, body.sortingLayerName, body.sortingOrder - 2);
            BuildTeamFrameEdge(parent, "TeamFrame_Right",
                new Vector3(halfW, -halfH, zOffset),
                new Vector3(halfW, halfH, zOffset),
                color, thickness, body.sortingLayerName, body.sortingOrder - 2);
        }

        private static void BuildTeamFrameEdge(Transform parent, string name, Vector3 localA,
            Vector3 localB, Color color, float thickness, string sortingLayerName,
            int sortingOrder)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.positionCount = 2;
            lr.SetPosition(0, localA);
            lr.SetPosition(1, localB);
            lr.startWidth = thickness;
            lr.endWidth = thickness;
            lr.numCornerVertices = 0;
            lr.numCapVertices = 0;
            lr.alignment = LineAlignment.View;
            lr.startColor = color;
            lr.endColor = color;
            // Use the URP unlit sprite material so the team color stays bright even
            // under the GoalGlow point lights; fall back to Sprites/Default if the
            // project doesn't ship the URP 2D unlit shader.
            var mat = new Material(Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default")
                ?? Shader.Find("Sprites/Default"));
            mat.color = color;
            lr.sharedMaterial = mat;
            lr.sortingLayerName = sortingLayerName;
            lr.sortingOrder = sortingOrder;
        }
    }
}
