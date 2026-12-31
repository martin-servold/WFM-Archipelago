using System.Linq;
using Deadpan.Enums.Engine.Components.Modding;
using HarmonyLib;
using UnityEngine;

namespace WildfrostArchipelago
{
    /// <summary>
    /// Pressing Play opens this popup instead: server, slot and password (saved to config.cfg),
    /// Connect, or Play without Archipelago. Connecting switches to the seed's profile on the main
    /// menu as usual (ApMode), then carries on with the same Play. It opens on every Play, even when
    /// connected, with Continue as the default (decided by the user 2026-11-02): in a playtest the
    /// lobby re-seeded twice, and the game kept connecting to the old room by itself with no way back
    /// to these settings.
    /// </summary>
    internal class ConnectPopup : MonoBehaviour
    {
        // Still counts as open on the frame it closes: Enter closes it from OnGUI, the game's input
        // comes back on in the same frame, and the menu would read that Enter as another Play.
        public static bool IsOpen => instance != null && (instance.open || instance.closedFrame == Time.frameCount);

        private static ConnectPopup instance;
        // Set while the popup re-runs Play, so the gate lets it through.
        private static bool passThrough;

        private bool open, connecting, switchFailed;
        private int loginsAtConnect, closedFrame = -1;
        private MainMenu menu;
        private string server = "", slot = "", password = "";
        private GUIStyle label, error, field, button;

        private void Awake() => instance = this;

        private void OnDestroy()
        {
            if (open) GameInput.Unblock();
            if (instance == this) instance = null;
        }

        private void Show(MainMenu playButton)
        {
            menu = playButton;
            var config = ArchipelagoMod.Client.Config;
            server = config.Server ?? "";
            slot = config.Slot ?? "";
            password = config.Password ?? "";
            connecting = switchFailed = false;
            open = true;
            GameInput.Block();
        }

        private void Close()
        {
            open = connecting = false;
            closedFrame = Time.frameCount;
            GameInput.Unblock();
        }

        private void Update()
        {
            if (!open) return;
            // Logged in and moved to the seed's profile: carry on into the game.
            if (connecting && ApMode.Active && ApMode.Logins > loginsAtConnect)
            {
                Close();
                Play();
            }
        }

        private void Play()
        {
            if (menu == null) return;
            passThrough = true;
            try
            {
                menu.Play();
            }
            finally
            {
                passThrough = false;
            }
        }

        private void Connect()
        {
            var client = ArchipelagoMod.Client;
            var config = client.Config;
            config.Server = server.Trim();
            config.Slot = slot.Trim();
            config.Password = password;
            config.Save(ArchipelagoMod.Instance);
            client.Configure(config);
            loginsAtConnect = ApMode.Logins;
            client.Connect();
            connecting = true;
        }

        private void PlayWithout()
        {
            ArchipelagoMod.Client.Disconnect();
            // On the AP profile: back to the player's own, which the popup never had to do while it
            // only opened with no slot loaded.
            if (ApMode.Active) ApMode.Exit();
            ApMode.StayOffline();
            ArchipelagoOverlay.HideUntilMainMenu();
            Close();
            Play();
        }

        private void Continue()
        {
            Close();
            Play();
        }

        // Whether the fields still say what the current connection uses.
        private bool Unchanged(ArchipelagoClient client)
        {
            var config = client.Config;
            return server.Trim() == (config.Server ?? "") && slot.Trim() == (config.Slot ?? "") && password == (config.Password ?? "");
        }

        private void OnGUI()
        {
            if (!open || ArchipelagoMod.Client == null) return;
            var client = ArchipelagoMod.Client;
            // Continue (on the slot that's loaded, with the same settings) is the default: Enter. While
            // disconnected, Connect is the default and Continue offline sits beside it, so a run isn't
            // played offline by accident (the user's call, 2026-11-02).
            bool canContinue = ApMode.Active && Unchanged(client) && !connecting && ApMode.BlockedProfile == null
                               && !client.OtherApworldSlot;  // the loaded seed isn't the slot these settings name
            bool offline = canContinue && !client.Connected;
            var e = Event.current;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                e.Use();
                if (canContinue && !offline) Continue();
                else if (!connecting || !client.Connected) Connect();
                return;
            }
            if (label == null)
            {
                label = new GUIStyle(GUI.skin.label) { fontSize = 18, wordWrap = true };
                // White on a red strip: red text was hard to read on the see-through box (the user, 2026-12-31).
                var strip = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                strip.SetPixel(0, 0, new Color32(0xB0, 0x18, 0x18, 0xFF));
                strip.Apply();
                error = new GUIStyle(label)
                {
                    fontStyle = FontStyle.Bold,
                    padding = new RectOffset(8, 8, 5, 5),
                    normal = { textColor = Color.white, background = strip },
                };
                field = new GUIStyle(GUI.skin.textField) { fontSize = 18 };
                button = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            }

            var other = OtherMod.Installed;
            bool offerOther = OtherMod.Switched || client.OtherApworldSlot && !client.Connected;
            bool bothOn = other != null && other.HasLoaded;
            float width = 640, height = 400 + (offerOther ? 120 : 0) + (bothOn ? 60 : 0);
            GUILayout.BeginArea(new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height), GUI.skin.box);
            GUILayout.Label("Connect to Archipelago", label);
            if (bothOn)
                GUILayout.Label($"\"{other.Title}\" is on too. Both mods change rewards and saves, so turn one of them off in the Mods screen.", label);
            GUILayout.Space(8);
            GUILayout.Label("Server (host:port)", label);
            server = GUILayout.TextField(server, field);
            GUILayout.Label("Slot name", label);
            slot = GUILayout.TextField(slot, field);
            GUILayout.Label("Password (if the room has one)", label);
            password = GUILayout.PasswordField(password, '*', field);
            GUILayout.Space(8);

            string status = ApMode.BlockedProfile != null
                ? "That room is another seed. Connect again from the main menu to play it."
                : connecting && client.Connected && !ApMode.Active
                ? "Connected, loading this seed's profile..."
                : offline
                ? "Offline. Playing on keeps your progress on this computer: checks are sent and items arrive when you reconnect."
                : canContinue
                ? $"{client.Status}. Enter or Continue to play; change the settings and Connect for another room."
                : client.Status;
            GUILayout.Label(status, client.LoginFailed && !canContinue ? error : label);
            if (offerOther) OtherModOffer(other);

            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (offline)
            {
                if (GUILayout.Button("Connect", button)) Connect();
                if (GUILayout.Button("Continue offline", button))
                {
                    ArchipelagoOverlay.ShowOfflineNotice();
                    Continue();
                }
            }
            else if (canContinue)
            {
                if (GUILayout.Button("Continue", button)) Continue();
            }
            else
            {
                GUI.enabled = !connecting || !client.Connected;
                if (GUILayout.Button("Connect", button)) Connect();
                GUI.enabled = true;
            }
            if (GUILayout.Button("Play without Archipelago", button)) PlayWithout();
            if (GUILayout.Button("Cancel", button)) Close();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        // A slot of the other Wildfrost apworld: its own mod plays it (the user's call, 2026-12-31).
        private void OtherModOffer(WildfrostMod other)
        {
            if (other == null)
            {
                GUILayout.Label("It needs the other Wildfrost Archipelago mod. If you're trying to connect to a Wildfrost Zoomlin slot, please double check the server and slot name are correct.", label);
                if (GUILayout.Button("Open the other mod's Workshop page", button)) Application.OpenURL(OtherMod.WorkshopPage);
                return;
            }
            if (OtherMod.Switched)
            {
                GUILayout.Label($"Switched to \"{other.Title}\". Close the game and start it again to use it.", label);
                return;
            }
            GUILayout.Label($"It needs \"{other.Title}\", which you have installed. If you're trying to connect to a Wildfrost Zoomlin slot, please double check the server and slot name are correct.", label);
            if (GUILayout.Button($"Switch to {other.Title}", button)) switchFailed = !OtherMod.Switch(other);
            if (switchFailed) GUILayout.Label("Couldn't switch. Use the Mods screen instead, then restart the game.", label);
        }

        [HarmonyPatch(typeof(MainMenu), nameof(MainMenu.Play))]
        private static class PlayGate
        {
            private static bool Prefix(MainMenu __instance)
            {
                if (passThrough || instance == null || ArchipelagoMod.Client == null)
                {
                    // Mods can be switched on and off on the Mods screen, so content is checked as a run starts.
                    if (ApMode.Active) CompatCheck.Run(ArchipelagoMod.Client);
                    return true;
                }
                if (!IsOpen) instance.Show(__instance);
                return false;
            }
        }
    }

    /// <summary>
    /// The other Wildfrost Archipelago mod (MWeinhold1/Wildfrost_Archipelago), whose apworld uses the plain
    /// "Wildfrost" name. Offered when a slot turns out to be its apworld's (the user's idea, 2026-12-31).
    /// </summary>
    internal static class OtherMod
    {
        private const string Guid = "mweinhold.wildfrost.archipelago";
        public const string WorkshopPage = "https://steamcommunity.com/sharedfiles/filedetails/?id=3866574799";

        /// <summary>The mod if the game found it at startup, on or off; null otherwise.</summary>
        public static WildfrostMod Installed => Bootstrap.Mods.FirstOrDefault(m => m != null && m.GUID == Guid);

        /// <summary>
        /// Whether the saved list of enabled mods has the other mod on and this one off, for the next start.
        /// Kept by SetLastMods' patch (LastModsToOwnProfile), so turning any mod on or off in the Mods screen,
        /// which saves the list as loaded now, takes the popup's "Switched" back too.
        /// </summary>
        public static bool Switched { get; private set; }

        public static void ModsSaved(WildfrostMod[] enabled) =>
            Switched = enabled != null && enabled.Any(m => m?.GUID == Guid) && !enabled.Contains(ArchipelagoMod.Instance);

        /// <summary>
        /// Saves the enabled mods with this one off and the other on, which the game loads at the next start.
        /// Not swapped live: the other mod asks for a restart after enabling it. The player closes the game
        /// (the user's call, 2026-12-31: not closed for them).
        /// </summary>
        public static bool Switch(WildfrostMod other)
        {
            try
            {
                var enabled = Bootstrap.Mods.Where(m => m != null && m != ArchipelagoMod.Instance && (m.HasLoaded || m == other)).ToArray();
                // The game's own save of the list; on a seed's profile, LastModsToOwnProfile copies it to the player's.
                AccessTools.Method(typeof(WildfrostMod), "SetLastMods").Invoke(null, new object[] { enabled });
                Debug.Log(ArchipelagoMod.LogPrefix + "Switched to " + other.GUID + "; mods on at the next start: "
                          + string.Join(", ", enabled.Select(m => m.GUID)));
            }
            catch (System.Exception e)
            {
                Debug.LogError(ArchipelagoMod.LogPrefix + "Switching mods failed: " + e);
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Keeps the game from reacting to keys typed into our text fields. The game's InputSystem is a
    /// single on/off flag, so it is only turned back on if it was on before.
    /// </summary>
    internal static class GameInput
    {
        private static int blocks;
        private static bool wasEnabled;

        public static void Block()
        {
            if (blocks++ > 0) return;
            wasEnabled = Traverse.Create(typeof(InputSystem)).Field("enabled").GetValue<bool>();
            InputSystem.Disable();
        }

        public static void Unblock()
        {
            if (blocks == 0 || --blocks > 0) return;
            if (wasEnabled) InputSystem.Enable();
        }
    }
}
