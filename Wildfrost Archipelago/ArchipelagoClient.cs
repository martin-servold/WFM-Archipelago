using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.BounceFeatures.DeathLink;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Models;
using Deadpan.Enums.Engine.Components.Modding;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WildfrostArchipelago
{
    /// <summary>
    /// The connection settings, held in the mod's [ConfigItem] fields (ArchipelagoMod) so they live in
    /// the game's own per-mod config.cfg. The game reads that file at mod load, but only ever writes
    /// it with the defaults (when it is missing), so Save writes it in the same format itself.
    /// A copy is kept in the game's save folder (SaveFolder), since a Workshop update can replace the
    /// mod folder and config.cfg with it (the user's call, 2026-10-31). A config.cfg holding only the
    /// defaults then takes the saved copy; any other config.cfg (edited by hand) wins.
    /// </summary>
    internal class ConnectionConfig
    {
        public const string Game = "Wildfrost Zoomlin";
        /// <summary>The game name in seeds from before 0.5.1 (renamed: another Wildfrost apworld uses this name).</summary>
        public const string OldGame = "Wildfrost";
        // archipelago.gg rooms get a new port each time, so the default leaves it for the player to fill
        // in (the user's choice, 2026-10-31); nothing connects until they do.
        public const string DefaultServer = "archipelago.gg:<port>";
        private const string FileName = "config.cfg";
        private const string OldFileName = "connection.txt";
        private const string SavedFileName = "connection.txt";

        /// <summary>This mod's files that must outlive the mod folder: the settings copy and the offline queue.</summary>
        public static string SaveFolder => Path.Combine(Application.persistentDataPath, "Archipelago");

        public string Server;
        public string Slot;
        public string Password;

        public ConnectionConfig Copy() => (ConnectionConfig)MemberwiseClone();

        public static ConnectionConfig Load(ArchipelagoMod mod)
        {
            FillDefaults(mod);
            MigrateConnectionTxt(mod);
            if (IsDefault(mod) && ReadKeyValues(Path.Combine(SaveFolder, SavedFileName), mod))
                WriteConfigFile(mod);
            else
                WriteSavedCopy(mod);
            return new ConnectionConfig { Server = mod.server, Slot = mod.slot, Password = mod.password ?? "" };
        }

        public void Save(ArchipelagoMod mod)
        {
            mod.server = Server;
            mod.slot = Slot;
            mod.password = Password;
            WriteConfigFile(mod);
            WriteSavedCopy(mod);
        }

        private static bool IsDefault(ArchipelagoMod mod)
        {
            foreach (var field in typeof(ArchipelagoMod).GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                var item = field.GetCustomAttribute<WildfrostMod.ConfigItemAttribute>();
                if (item != null && field.FieldType == typeof(string) && !Equals(field.GetValue(mod) ?? "", item.defaultValue ?? ""))
                    return false;
            }
            return true;
        }

        private static void WriteSavedCopy(ArchipelagoMod mod)
        {
            try
            {
                Directory.CreateDirectory(SaveFolder);
                File.WriteAllLines(Path.Combine(SaveFolder, SavedFileName),
                    new[] { "server=" + mod.server, "slot=" + mod.slot, "password=" + mod.password });
            }
            catch (Exception e)
            {
                Debug.LogWarning(ArchipelagoMod.LogPrefix + "Saving the settings copy failed: " + e.Message);
            }
        }

        // key=value lines (server, slot, password) into the fields. False when there is no file.
        private static bool ReadKeyValues(string path, ArchipelagoMod mod)
        {
            if (!File.Exists(path)) return false;
            foreach (string line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string value = line.Substring(eq + 1).Trim();
                switch (line.Substring(0, eq).Trim().ToLowerInvariant())
                {
                    case "server": mod.server = value; break;
                    case "slot": mod.slot = value; break;
                    case "password": mod.password = value; break;
                }
            }
            return true;
        }

        // Each [ConfigItem] as the game writes it: "//comment", then "<field type> : <title> = <value>".
        public static void WriteConfigFile(ArchipelagoMod mod)
        {
            var text = new StringBuilder();
            foreach (var field in typeof(ArchipelagoMod).GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                var item = field.GetCustomAttribute<WildfrostMod.ConfigItemAttribute>();
                if (item == null) continue;
                text.AppendLine("//" + item.comment);
                text.AppendLine($"{field.FieldType.FullName} : {item.forceTitle ?? field.Name} = {field.GetValue(mod)}");
            }
            File.WriteAllText(Path.Combine(mod.ModDirectory, FileName), text.ToString());
        }

        // The game fills the fields from config.cfg, or writes the defaults when the file is missing. A
        // file without some setting (an older or hand-edited one) leaves that field null.
        private static void FillDefaults(ArchipelagoMod mod)
        {
            bool missing = false;
            foreach (var field in typeof(ArchipelagoMod).GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                var item = field.GetCustomAttribute<WildfrostMod.ConfigItemAttribute>();
                if (item == null || field.GetValue(mod) != null) continue;
                field.SetValue(mod, item.defaultValue);
                missing = true;
            }
            if (missing) WriteConfigFile(mod);
        }

        // Before config.cfg, the settings were key=value lines in connection.txt. Moved over once;
        // the old file is kept as connection.txt.old.
        private static void MigrateConnectionTxt(ArchipelagoMod mod)
        {
            string path = Path.Combine(mod.ModDirectory, OldFileName);
            if (!ReadKeyValues(path, mod)) return;
            WriteConfigFile(mod);
            File.Copy(path, path + ".old", true);
            File.Delete(path);
            Debug.Log(ArchipelagoMod.LogPrefix + "Moved connection.txt settings into config.cfg");
        }
    }

    /// <summary>
    /// Owns the Archipelago session. MultiClient.Net raises its events on socket threads, and Unity
    /// APIs may only be touched from the main thread, so every callback here only enqueues; the
    /// overlay's Update drains the queue on the main thread.
    /// </summary>
    internal class ArchipelagoClient
    {
        private const int MaxLines = 300;

        // Replaced by Configure; a connect attempt works on its own copy.
        private ConnectionConfig config;
        private readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        private readonly List<string> lines = new List<string>();
        private ArchipelagoSession session;

        // From slot_data. Game events are matched by key ("battle:<area>:<BattleData>:<ClassData>",
        // "challenge:<ChallengeData>"), so the client never rebuilds the apworld's display names.
        // Written once on the login thread before session is published, then only read.
        private volatile Dictionary<string, long> locationIds;
        private volatile Dictionary<long, string> itemKeys;
        private volatile Dictionary<string, string> cardKinds;
        private volatile Dictionary<string, List<string>> packs;
        private volatile string seed;
        private volatile int goal;
        private volatile int clansRequired = 3;
        private volatile List<BellKit> bellKits;
        private volatile Dictionary<string, JToken> locationRules;
        private volatile Dictionary<string, string> locationNames;
        private volatile HashSet<string> seedLocations; // the location keys in this seed, from the server at login
        private volatile Dictionary<string, string> itemNames;
        private volatile int forceStormPoints;
        private volatile bool forceOvercrank;
        private volatile bool reverseBells;
        private volatile int stormBellLevels = 7;
        private volatile bool gameSpeedUp;
        private volatile bool leaderReroll;
        private volatile bool noPossessedFinalBoss;
        private volatile int trueFinalPoints = 10;
        private volatile List<SeedExtension> seedExtensions = new List<SeedExtension>();
        private volatile List<SeedTribe> seedTribes;
        private volatile List<string> leftOutTribes = new List<string>();
        private volatile bool newChallenges;
        private volatile int deathLinkDamagePercent = 100;
        private volatile bool snowdwellersIsItem;
        private volatile bool deathLinkOn;
        private DeathLinkService deathLink;
        // DeathLinks arrive on the socket thread; handled in Drain.
        private readonly ConcurrentQueue<DeathLink> deaths = new ConcurrentQueue<DeathLink>();

        // Items arrive on the socket thread, often before login has returned and slot_data is read,
        // so they're queued raw and only mapped to keys on the main thread once loginHandled is set.
        private readonly ConcurrentQueue<ItemInfo> receivedItems = new ConcurrentQueue<ItemInfo>();
        private bool loginHandled;

        private class ItemInfo
        {
            public long Id;
            public int Index;
            public string Name, Sender, Location;
            public ItemFlags Flags;
            public bool FromServer;
        }

        // Main thread only. Checks made while disconnected; sent once logged in. Saved to
        // pendingPath (one file per AP profile) so they survive a game restart while offline.
        private readonly HashSet<string> queuedLocations = new HashSet<string>();
        private bool goalQueued;
        // Sent this game session. A send into a connection that has died without the library noticing
        // yet is lost, so every login sends these again; the server already has most of them, and
        // those are skipped.
        private readonly HashSet<string> sentLocations = new HashSet<string>();
        private bool goalSent;
        private string pendingPath;
        private const string GoalLine = "goal";

        public string Status { get; private set; } = "Disconnected";
        public IReadOnlyList<string> Lines => lines;
        /// <summary>Lines logged since the client was made (Lines keeps only the last MaxLines).</summary>
        public int LinesAdded { get; private set; }
        // Set while an item from an earlier session is handled again: its lines don't count as new.
        private bool replaying;

        /// <summary>A hint row for the hint panel, with names already looked up.</summary>
        public class HintRow
        {
            public bool Mine;      // an item of this slot; otherwise one this slot holds for someone
            public bool Found;
            public string Item, Player, Location;
            public string Key;     // the hint's identity (finding player and location), for "seen"
        }

        // Replaced whole by the socket thread's TrackHints callback; read on the main thread.
        private volatile List<HintRow> hints = new List<HintRow>();

        // Reconnecting by itself after a lost connection (an Archipelago client requirement): only
        // once these settings have logged in, retried with a growing delay until it connects again or
        // the player disconnects or changes the settings. Checks made meanwhile wait in the offline
        // queue. Each session's socket callbacks carry its generation, so a closed old session (or
        // one closed on purpose) doesn't count as lost.
        private static readonly float[] RetryDelays = { 2f, 5f, 10f, 30f, 60f };
        private volatile int generation;
        private bool reconnect;
        private float retryAt = -1;
        private int retries;
        public IReadOnlyList<HintRow> Hints => hints;

        // Toasts from socket threads (sent checks), shown on the main thread.
        // Check toasts: one per check sent. The server's item message for a check (if it sends one)
        // arrives after the check, so a check waits briefly for it: another player's item is named in
        // the toast, our own item already gets a received toast, and otherwise the location is shown.
        private readonly ConcurrentQueue<string> checksSent = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<ItemSend> itemSends = new ConcurrentQueue<ItemSend>();
        private readonly List<KeyValuePair<string, float>> checksWaiting = new List<KeyValuePair<string, float>>();
        private readonly HashSet<string> checksToasted = new HashSet<string>();
        private const float CheckToastWait = 2f;

        private struct ItemSend
        {
            public string Location, Item, Receiver;
            public ItemFlags Flags;
            public bool ToUs;
        }
        public Dictionary<string, string> CardKinds => cardKinds;

        /// <summary>Every item key in the seed (slot_data "item_keys").</summary>
        public IEnumerable<string> ItemKeyValues => itemKeys?.Values ?? Enumerable.Empty<string>();
        public Dictionary<string, List<string>> Packs => packs;
        /// <summary>slot_data "goal": 0 Final Boss, 1 True Final Boss, 2 Overcranked True Final Boss (each clans_required clan).</summary>
        public int Goal => goal;
        /// <summary>slot_data "clans_required": how many clans need a qualifying win (3 in older seeds).</summary>
        public int ClansRequired => clansRequired;

        /// <summary>
        /// slot_data "bell_kits": the most bell levels each kit of packs carries, for forced bells. Null in
        /// older seeds, which force every bell received.
        /// </summary>
        public List<BellKit> BellKits => bellKits;

        /// <summary>slot_data "location_rules": what each location needs (rules.rule_json); none in older seeds.</summary>
        public Dictionary<string, JToken> LocationRules => locationRules;

        /// <summary>
        /// The rules come as one JSON string from 0.4.1 on: Archipelago 0.6.8's Python clients (Universal
        /// Tracker) drop any message nested over 16 deep, and the rules nest up to 15 (found 2026-11-13).
        /// Older seeds send them as an object. Newer ones gzip and base64 that string behind "gz:" (an
        /// extension's tribes made the JSON 830 KB; 18 KB gzipped).
        /// </summary>
        private static Dictionary<string, JToken> ReadLocationRules(object value)
        {
            JObject rules = value as JObject;
            if (rules == null && (value as string ?? (value as JValue)?.Value as string) is string text)
            {
                try
                {
                    if (text.StartsWith("gz:")) text = Gunzip(text.Substring(3));
                    rules = JObject.Parse(text);
                }
                catch (Exception e) when (e is Newtonsoft.Json.JsonException || e is FormatException || e is InvalidDataException)
                {
                    Debug.LogError(ArchipelagoMod.LogPrefix + "location_rules unreadable, the trackers show every check as in logic: " + e.Message);
                    rules = null; // unreadable: no rules, so every open check shows as in logic
                }
            }
            return rules?.Properties().ToDictionary(p => p.Name, p => p.Value) ?? new Dictionary<string, JToken>();
        }

        /// <summary>The most Gunzip unpacks (the user's call, 2026-11-24): a seed with several Terraria-sized
        /// extensions is a few MB, so this only stops a gzip bomb from freezing the game.</summary>
        private const int MaxUnpackedChars = 64 * 1024 * 1024;

        private static string Gunzip(string base64)
        {
            using (var input = new MemoryStream(Convert.FromBase64String(base64)))
            using (var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip, Encoding.UTF8))
            {
                var text = new StringBuilder();
                var buffer = new char[81920];
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (text.Length + read > MaxUnpackedChars)
                        throw new InvalidDataException("over " + MaxUnpackedChars / (1024 * 1024) + " MB unpacked");
                    text.Append(buffer, 0, read);
                }
                return text.ToString();
            }
        }

        /// <summary>Every location's display name by key, looked up at login.</summary>
        public Dictionary<string, string> LocationNames => locationNames;

        /// <summary>Every item's display name by key ("pack:General:Item:3" is "General Item Pack 3"), looked up at login.</summary>
        public Dictionary<string, string> ItemNames => itemNames;

        /// <summary>Every location key in this seed, in location ID order (the apworld numbers them by area).</summary>
        /// slot_data's location_ids lists every key the apworld knows, so this keeps the ones in this seed
        /// (the server's location list): a seed leaves some out (the charm challenges' "#2" with New
        /// Challenges, True Final Boss checks in Final Boss seeds), and those have no rule, so the Checks
        /// tab showed them as in logic (found by the user 2026-11-08).
        /// <summary>
        /// Whether a key is one of this seed's locations. location_ids lists every key the apworld knows, so a check
        /// the seed left out (a large tribe pool's regular battles, dropped "#2"s) showed on the map as not sent yet
        /// (the user's Another Snowfall run, 2026-11-27). True until the server's list arrives.
        /// </summary>
        public bool InSeed(string key) => seedLocations == null || seedLocations.Contains(key);

        public IEnumerable<string> LocationKeys => locationIds?.Where(p => seedLocations == null || seedLocations.Contains(p.Key))
            .OrderBy(p => p.Value).Select(p => p.Key) ?? Enumerable.Empty<string>();

        public class BellKit
        {
            public int MaxBells;
            // Each alternative: "Companion" and "Item" packs, "Charm" charms, and the forced "extra" (each one
            // more companion or item pack, or "charms_per_pack" charms). Older seeds: "Charm" packs and a "total".
            public List<Dictionary<string, int>> Alternatives;
        }

        /// <summary>
        /// slot_data "force_storm_bells_up_to": the most storm points runs must start with (the limit
        /// or this, whichever is lower), 0 for none; 22 also forces Overcrank. Seeds from before it had
        /// two toggles, "force_storm_bells" (the full limit) and "force_overcrank", read as 20 and the flag.
        /// </summary>
        public int ForceStormPoints => forceStormPoints;

        /// <summary>With every bell level, runs must start Overcranked (force_storm_bells_up_to 22, or older seeds' force_overcrank).</summary>
        public bool ForceOvercrank => forceOvercrank;

        /// <summary>slot_data "progression_direction" 1 ("storm_bells" in seeds before 0.3.0): Reverse Storm Bells, from Overcranked down to no bells.</summary>
        public bool ReverseBells => reverseBells;

        /// <summary>
        /// slot_data "storm_bell_levels": Progressive Storm Bell levels in the seed. Older seeds don't
        /// send it and have 7 (5 storm points, up to 10, Overcrank).
        /// </summary>
        public int StormBellLevels => stormBellLevels;

        /// <summary>slot_data "game_speed_up": F6 may speed the game up.</summary>
        public bool GameSpeedUp => gameSpeedUp;

        /// <summary>slot_data "leader_reroll": unlimited leader rerolls (off in older seeds).</summary>
        public bool LeaderReroll => leaderReroll;

        /// <summary>slot_data "disable_possessed_final_boss": the Final Boss keeps its default deck (off in older seeds).</summary>
        public bool NoPossessedFinalBoss => noPossessedFinalBoss;
        /// <summary>slot_data "true_final_points": the True Final Boss's storm point threshold, below vanilla's 10
        /// when the seed's mod extensions remove too many storm bells (PLAN.md §10); 10 in older seeds.</summary>
        public int TrueFinalPoints => trueFinalPoints;
        /// <summary>slot_data "extensions": the mod extension files the seed was made with (PLAN.md §10); none in older seeds.</summary>
        public List<SeedExtension> SeedExtensions => seedExtensions;

        /// <summary>slot_data "tribes": the seed's tribes, the vanilla three and its extensions' (the user's calls,
        /// 2026-11-16); null in older seeds, which have the vanilla three.</summary>
        public List<SeedTribe> SeedTribes => seedTribes;

        /// <summary>slot_data "left_out_tribes": tribes of the seed's mods that its Tribes option left out, which
        /// stay locked (the user's call, 2026-11-25); empty in older seeds.</summary>
        public List<string> LeftOutTribes => leftOutTribes;

        /// <summary>slot_data "reuses": per extension clan, the other clans' cards (CardData names) its pools hold.</summary>
        public Dictionary<string, HashSet<string>> Reuses => reuses;

        private volatile Dictionary<string, HashSet<string>> reuses = new Dictionary<string, HashSet<string>>();

        public class SeedTribe
        {
            // ClassData name, its tribe item's name, and for an extension's tribe the vanilla clan whose pools it shares.
            public string Class, Name;
            public List<string> Shares = new List<string>();   // the clans whose pools it also draws (vanilla or a mod's)
            public bool General = true;                        // whether it draws General's pools
        }

        public class SeedExtension
        {
            // The extension's name (the Mod Content option), its mod's GUID, and the extension file's own version.
            public string Mod, Guid, Version;
        }
        /// <summary>slot_data "new_challenges": the challenges made for Archipelago are checks (off in older seeds).</summary>
        public bool NewChallenges => newChallenges;

        /// <summary>slot_data "death_link_damage_percent": a received death's hit on the leader, % of max health (100 in older seeds).</summary>
        public int DeathLinkDamagePercent => deathLinkDamagePercent;

        /// <summary>
        /// Whether Snowdwellers is a tribe item too (slot_data "starting_tribe"; seeds from before that
        /// option always have them).
        /// </summary>
        public bool SnowdwellersIsItem => snowdwellersIsItem;

        public ConnectionConfig Config => config.Copy();

        public ArchipelagoClient(ConnectionConfig config)
        {
            this.config = config.Copy();
        }

        private volatile bool otherApworldSlot, loginFailed;

        /// <summary>The last login attempt failed or was refused, so Status is an error (red in the popup).</summary>
        public bool LoginFailed => loginFailed;

        /// <summary>The last login was refused because the slot is from another Wildfrost apworld (the popup offers
        /// its mod: OtherMod).</summary>
        public bool OtherApworldSlot => otherApworldSlot;

        public bool Connected => session != null && session.Socket.Connected;

        public void Connect()
        {
            retries = 0;
            Open();
        }

        private void Open()
        {
            CloseSession();
            retryAt = -1;
            loginHandled = false;
            otherApworldSlot = loginFailed = false;
            // Items the old session sent that weren't handled yet. A login to the same seed gets them
            // all again; one to another seed must not apply them.
            while (receivedItems.TryDequeue(out _)) { }
            var config = this.config.Copy();
            if (config.Server.Contains("<port>"))
            {
                Status = "Enter your room's port in the server address";
                loginFailed = true;
                return;
            }
            string connecting = $"Connecting to {config.Server} as {config.Slot}...";
            if (retries == 0)
            {
                Status = connecting;
                Log(Status);
            }
            else
            {
                // An automatic retry keeps the lost status (the pill stays Offline) until the attempt
                // succeeds or fails, rather than flashing Connecting on every try (the user's call, 2026-11-02).
                Status = "Connection lost; retrying now...";
                Debug.Log(ArchipelagoMod.LogPrefix + connecting);
            }
            int current = generation;
            // A retry's failures only go to Player.log; the overlay already said the connection was lost.
            bool quiet = retries > 0;

            // TryConnectAndLogin blocks on the network, so keep it off the main thread.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    LogIn(config, current, quiet);
                }
                catch (Exception e)
                {
                    // LogIn has its own catch; this one is for LogIn not compiling at all (a wrong library
                    // loaded), which left the popup on "Connecting" for good (found 2026-12-31).
                    PostError("The mod couldn't start connecting", e, "The mod hit an error and can't connect. The details are in Player.log.");
                    if (current == generation) loginFailed = true;
                }
            });
        }

        // Its own method, not inlined, so a failure to compile it is thrown inside the caller's try.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void LogIn(ConnectionConfig config, int current, bool quiet)
        {
            try
            {
                ArchipelagoSession newSession = null;
                // Set once the login is settled: a refused first try closes its socket, which isn't a lost connection.
                bool settled = false;
                LoginResult Login(string gameName)
                {
                    var trying = ArchipelagoSessionFactory.CreateSession(config.Server);
                    newSession = trying;
                    trying.Items.ItemReceived += OnItemReceived;
                    trying.MessageLog.OnMessageReceived += OnMessage;
                    trying.Socket.SocketClosed += reason =>
                    {
                        if (current != generation || !settled || trying != newSession) return;
                        if (quiet) Debug.Log(ArchipelagoMod.LogPrefix + "Socket closed: " + reason);
                        else Post($"Socket closed: {reason}", "Disconnected");
                        pending.Enqueue(LostMarker);
                    };
                    trying.Socket.ErrorReceived += (e, message) =>
                    {
                        if (current != generation || trying != newSession) return;
                        if (quiet) Debug.LogWarning(ArchipelagoMod.LogPrefix + $"Can't reach {config.Server}: " + e);
                        else PostError($"Can't reach {config.Server}", e);
                        // A lost server only raises this, never SocketClosed (found testing 2026-10-31).
                        pending.Enqueue(LostMarker);
                    };
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    LoginResult login = trying.TryConnectAndLogin(
                        gameName, config.Slot, ItemsHandlingFlags.AllItems,
                        password: string.IsNullOrEmpty(config.Password) ? null : config.Password);
                    Debug.Log(ArchipelagoMod.LogPrefix + $"Connect and login as {gameName} took {timer.ElapsedMilliseconds} ms; " + SocketDiagnostics(trying));
                    return login;
                }

                string game = ConnectionConfig.Game;
                LoginResult result = Login(game);
                // Seeds from before the rename (0.5.1) have the slot under the old game name.
                if (result is LoginFailure refused && refused.ErrorCodes.Contains(ConnectionRefusedError.InvalidGame))
                {
                    var first = newSession;
                    first.Items.ItemReceived -= OnItemReceived;
                    first.MessageLog.OnMessageReceived -= OnMessage;
                    game = ConnectionConfig.OldGame;
                    result = Login(game);
                    first.Socket.DisconnectAsync();
                }
                settled = true;

                if (result is LoginSuccessful success)
                {
                    seed = newSession.RoomState.Seed;
                    if (!ReadSlotData(success.SlotData))
                    {
                        const string wrong = "This slot is from another Wildfrost apworld, not Wildfrost Zoomlin.";
                        if (current == generation)
                        {
                            otherApworldSlot = game == ConnectionConfig.OldGame;
                            loginFailed = true;
                        }
                        Post(wrong, wrong);
                        // Hanging up ourselves: no longer the current session, so its close doesn't
                        // replace the reason with "Disconnected".
                        var refusedSlot = newSession;
                        newSession = null;
                        refusedSlot.Items.ItemReceived -= OnItemReceived;
                        refusedSlot.MessageLog.OnMessageReceived -= OnMessage;
                        refusedSlot.Socket.DisconnectAsync();
                        return;
                    }
                    var inSeed = new HashSet<long>(newSession.Locations.AllLocations);
                    seedLocations = new HashSet<string>(locationIds.Where(p => inSeed.Contains(p.Value)).Select(p => p.Key));
                    locationNames = locationIds.ToDictionary(p => p.Key,
                        p => newSession.Locations.GetLocationNameFromId(p.Value, game) ?? p.Key);
                    itemNames = itemKeys.GroupBy(p => p.Value).ToDictionary(g => g.Key,
                        g => newSession.Items.GetItemName(g.First().Key, game) ?? g.Key);
                    session = newSession;
                    newSession.Hints.TrackHints(found => OnHints(newSession, found));
                    if (deathLinkOn)
                    {
                        var service = newSession.CreateDeathLinkService();
                        service.OnDeathLinkReceived += OnDeathLink;
                        service.EnableDeathLink();
                        deathLink = service;
                        Post("DeathLink on");
                    }
                    int missing = newSession.Locations.AllMissingLocations.Count;
                    Post($"Connected as slot {success.Slot}. Missing locations: {missing}", $"Connected ({config.Slot})");
                    pending.Enqueue(FlushMarker);
                }
                else
                {
                    var failure = (LoginFailure)result;
                    string why = "Login failed: " + string.Join("; ", failure.Errors.Concat(failure.ErrorCodes.Select(c => c.ToString())));
                    if (quiet) Debug.Log(ArchipelagoMod.LogPrefix + why);
                    else Post(why, FailureReason(failure, config));
                    if (current == generation) loginFailed = true;
                    if (current == generation) pending.Enqueue(LostMarker);
                }
            }
            catch (Exception e)
            {
                // Surfaces assembly binding (Newtonsoft) and TLS failures.
                if (quiet) Debug.LogWarning(ArchipelagoMod.LogPrefix + $"Can't connect to {config.Server}: " + e);
                else PostError($"Can't connect to {config.Server}", e, $"Can't connect to {config.Server}. Check the server address and port.");
                if (current == generation) loginFailed = true;
                if (current == generation) pending.Enqueue(LostMarker);
            }
        }

        /// <summary>Why a login failed, in words for the popup (the user's call, 2026-12-31); the log has the raw errors.</summary>
        private static string FailureReason(LoginFailure failure, ConnectionConfig config)
        {
            var codes = failure.ErrorCodes;
            if (codes.Contains(ConnectionRefusedError.InvalidSlot))
                return $"There's no slot named \"{config.Slot}\" in this room. Check the slot name, case sensitive.";
            if (codes.Contains(ConnectionRefusedError.InvalidGame))
                return $"The slot \"{config.Slot}\" is for a different game.";
            if (codes.Contains(ConnectionRefusedError.InvalidPassword))
                return "Room password rejected";
            if (codes.Contains(ConnectionRefusedError.IncompatibleVersion))
                return "This room's Archipelago version doesn't work with this mod. Check for a mod update.";
            return codes.Length == 0
                ? $"Can't connect to {config.Server}. Check the server address and port."
                : "Login failed: " + string.Join("; ", failure.Errors);
        }

        /// <summary>Main thread only. New settings for the next Connect.</summary>
        public void Configure(ConnectionConfig newConfig)
        {
            config = newConfig.Copy();
            reconnect = false;
        }

        /// <summary>
        /// Main thread only. Chat to the room; the server runs "!" commands (!help, !hint ...) itself
        /// and answers with messages, which the overlay shows.
        /// </summary>
        public void Say(string text)
        {
            var current = session;
            if (current == null)
            {
                Log("Not connected");
                return;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    current.Say(text);
                }
                catch (Exception e)
                {
                    PostError("Sending chat failed", e);
                }
            });
        }

        /// <summary>Main thread only. On purpose: no reconnecting until the next Connect logs in.</summary>
        public void Disconnect()
        {
            reconnect = false;
            retryAt = -1;
            CloseSession();
            Status = "Disconnected";
        }

        private void CloseSession()
        {
            generation++;
            var old = session;
            session = null;
            var oldDeathLink = deathLink;
            deathLink = null;
            if (old == null) return;
            try
            {
                old.Items.ItemReceived -= OnItemReceived;
                if (oldDeathLink != null) oldDeathLink.OnDeathLinkReceived -= OnDeathLink;
                old.MessageLog.OnMessageReceived -= OnMessage;
                old.Socket.DisconnectAsync();
            }
            catch (Exception e)
            {
                Debug.LogWarning(ArchipelagoMod.LogPrefix + "Disconnect threw: " + e);
            }
        }

        private bool ReadSlotData(Dictionary<string, object> slotData)
        {
            if (slotData == null
                || !slotData.TryGetValue("location_ids", out object locs) || !(locs is JObject locObject)
                || !slotData.TryGetValue("item_keys", out object items) || !(items is JObject itemObject)
                || !slotData.TryGetValue("card_kinds", out object kinds) || !(kinds is JObject kindObject)
                || !slotData.TryGetValue("packs", out object packData) || !(packData is JObject packObject))
            {
                return false;
            }
            itemKeys = itemObject.Properties().ToDictionary(p => long.Parse(p.Name), p => (string)p.Value);
            cardKinds = kindObject.ToObject<Dictionary<string, string>>();
            packs = packObject.ToObject<Dictionary<string, List<string>>>();
            locationIds = locObject.ToObject<Dictionary<string, long>>();
            // Seeds from before the goal option had one win as the goal; 0 is the closest.
            goal = slotData.TryGetValue("goal", out object goalValue) ? Convert.ToInt32(goalValue) : 0;
            clansRequired = slotData.TryGetValue("clans_required", out object clans) ? Convert.ToInt32(clans) : 3;
            bellKits = slotData.TryGetValue("bell_kits", out object kits) && kits is JArray kitArray
                ? kitArray.Select(k => new BellKit
                {
                    MaxBells = (int)k[0],
                    Alternatives = k[1].ToObject<List<Dictionary<string, int>>>(),
                }).ToList()
                : null;
            locationRules = ReadLocationRules(slotData.TryGetValue("location_rules", out object rules) ? rules : null);
            if (slotData.TryGetValue("force_storm_bells_up_to", out object upTo))
            {
                int points = Convert.ToInt32(upTo);
                forceStormPoints = Math.Min(points, 20);
                forceOvercrank = points >= 22;
            }
            else
            {
                forceStormPoints = slotData.TryGetValue("force_storm_bells", out object force) && Convert.ToBoolean(force) ? 20 : 0;
                forceOvercrank = slotData.TryGetValue("force_overcrank", out object overcrank) && Convert.ToBoolean(overcrank);
            }
            reverseBells = (slotData.TryGetValue("progression_direction", out object direction) || slotData.TryGetValue("storm_bells", out direction))
                           && Convert.ToInt32(direction) == 1;
            stormBellLevels = slotData.TryGetValue("storm_bell_levels", out object levels) ? Convert.ToInt32(levels) : 7;
            gameSpeedUp = slotData.TryGetValue("game_speed_up", out object speedUp) && Convert.ToBoolean(speedUp);
            leaderReroll = slotData.TryGetValue("leader_reroll", out object reroll) && Convert.ToBoolean(reroll);
            noPossessedFinalBoss = slotData.TryGetValue("disable_possessed_final_boss", out object possessed) && Convert.ToBoolean(possessed);
            trueFinalPoints = slotData.TryGetValue("true_final_points", out object finalPoints) ? Convert.ToInt32(finalPoints) : 10;
            seedExtensions = slotData.TryGetValue("extensions", out object exts) && exts is JArray extArray
                ? extArray.OfType<JObject>().Select(e => new SeedExtension
                {
                    Mod = (string)e["mod"], Guid = (string)e["guid"], Version = (string)e["version"],
                }).ToList()
                : new List<SeedExtension>();
            leftOutTribes = slotData.TryGetValue("left_out_tribes", out object leftOut) && leftOut is JArray leftOutArray
                ? leftOutArray.Select(t => (string)t).Where(t => t != null).ToList()
                : new List<string>();
            seedTribes = slotData.TryGetValue("tribes", out object tribeData) && tribeData is JArray tribeArray
                ? tribeArray.OfType<JObject>().Select(t => new SeedTribe
                {
                    Class = (string)t["class"], Name = (string)t["name"],
                    // One clan as a name in seeds before 2026-11-27, a list after.
                    Shares = t["shares"] is JArray list ? list.Select(c => (string)c).Where(c => c != null).ToList()
                        : (string)t["shares"] is string one ? new List<string> { one } : new List<string>(),
                    General = (bool?)t["general"] ?? true,
                }).ToList()
                : null;
            // Cards of other clans an extension clan's pools also hold (slot_data "reuses", 2026-11-27), by clan.
            reuses = slotData.TryGetValue("reuses", out object reuseData) && reuseData is JObject reuseObject
                ? reuseObject.Properties().Where(p => p.Value is JArray)
                    .ToDictionary(p => p.Name, p => new HashSet<string>(((JArray)p.Value).Select(c => (string)c).Where(c => c != null)))
                : new Dictionary<string, HashSet<string>>();
            newChallenges = slotData.TryGetValue("new_challenges", out object challenges) && Convert.ToBoolean(challenges);
            snowdwellersIsItem = slotData.ContainsKey("starting_tribe");
            deathLinkOn = slotData.TryGetValue("death_link", out object death) && Convert.ToBoolean(death);
            deathLinkDamagePercent = slotData.TryGetValue("death_link_damage_percent", out object damage) ? Convert.ToInt32(damage) : 100;
            return true;
        }

        /// <summary>
        /// Main thread only. Leaving one seed for another: what this session sent or queued belongs to the
        /// old seed. Its queue is already in its own file (SavePending), which the next login to it loads.
        /// </summary>
        public void ForgetSeed()
        {
            queuedLocations.Clear();
            sentLocations.Clear();
            goalQueued = goalSent = false;
            pendingPath = null;
            checksToasted.Clear();
            checksWaiting.Clear();
        }

        /// <summary>Main thread only. Loads the offline queue saved for an AP profile and keeps saving to it.</summary>
        public void UsePendingFile(string path)
        {
            pendingPath = path;
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                if (line == GoalLine) goalQueued = true;
                else if (line.Length > 0) queuedLocations.Add(line);
            }
            Log($"Loaded {queuedLocations.Count} offline checks{(goalQueued ? " and the goal" : "")}");
            if (session != null) FlushQueued();
        }

        private void SavePending()
        {
            if (pendingPath == null) return;
            try
            {
                if (queuedLocations.Count == 0 && !goalQueued)
                {
                    if (File.Exists(pendingPath)) File.Delete(pendingPath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(pendingPath));
                var lines = queuedLocations.ToList();
                if (goalQueued) lines.Add(GoalLine);
                File.WriteAllLines(pendingPath, lines);
            }
            catch (Exception e)
            {
                Log("Saving offline checks failed: " + e.Message);
            }
        }

        /// <summary>Whether a game event is a location in this seed (false before slot data arrives).</summary>
        public bool IsLocation(string key) => locationIds?.ContainsKey(key) == true;

        /// <summary>
        /// Main thread only. Whether a game event's check was sent (or is queued to be): null while
        /// that isn't known (not connected yet) or the event isn't a location.
        /// </summary>
        public bool? CheckSent(string key)
        {
            // Offline only the first of two checks is queued; the "#2" goes out with it.
            if (queuedLocations.Contains(key)) return true;
            if (key.EndsWith(SecondSuffix, StringComparison.Ordinal)
                && queuedLocations.Contains(key.Substring(0, key.Length - SecondSuffix.Length))) return true;
            var current = session;
            var ids = locationIds;
            if (current == null || ids == null || !ids.TryGetValue(key, out long id) || !InSeed(key)) return null;
            try
            {
                return current.Locations.AllLocationsChecked.Contains(id);
            }
            catch (InvalidOperationException)
            {
                return null; // the socket thread changed the list mid-read; asked again next time
            }
        }

        /// <summary>
        /// Main thread only. Sends the check for a game event, or queues it while offline. quiet skips
        /// the log line for keys that aren't locations (for catch-up over everything in the save).
        /// </summary>
        public void SendLocation(string key, bool quiet = false)
        {
            var current = session;
            var ids = locationIds;
            // A lost connection keeps its session until the loss is noticed, so check the socket too.
            if (current == null || ids == null || !current.Socket.Connected)
            {
                if (queuedLocations.Add(key))
                {
                    Log($"Offline; queued check {key}");
                    SavePending();
                }
                return;
            }
            if (!ids.ContainsKey(key) || !InSeed(key))
            {
                // Not every game event is a location (tutorial battles, excluded challenges).
                if (!quiet) Log($"No location for {key}");
                return;
            }
            Send(current, key);
            // The hard moments give two checks (bosses and some challenges; apworld gen_data): the
            // second is "<key>#2", sent with the first. Offline only the first is queued, and this
            // sends both once it goes out.
            if (ids.ContainsKey(key + SecondSuffix) && InSeed(key + SecondSuffix)) Send(current, key + SecondSuffix);
        }

        private const string SecondSuffix = "#2";

        private void Send(ArchipelagoSession current, string key)
        {
            long id = locationIds[key];
            bool done;
            try
            {
                // location_ids lists every key the apworld knows; a seed may leave some out (the charm
                // challenges' "#2" with New Challenges, True Final Boss checks in Final Boss seeds).
                if (!current.Locations.AllLocations.Contains(id)) return;
                done = current.Locations.AllLocationsChecked.Contains(id);
            }
            catch (InvalidOperationException)
            {
                // The socket thread changed the list mid-read. Sending again is harmless, and
                // skipping it would lose a check FlushQueued has already taken off the queue.
                done = false;
            }
            if (done) return;
            sentLocations.Add(key);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    current.Locations.CompleteLocationChecks(id);
                    string name = current.Locations.GetLocationNameFromId(id) ?? key;
                    checksSent.Enqueue(name);
                    Debug.Log($"{ArchipelagoMod.LogPrefix}Sent check '{name}'");
                }
                catch (Exception e)
                {
                    // Queued again, so the next connection sends it.
                    PostError($"Sending check {key} failed", e);
                    pending.Enqueue(QueueMarker + key);
                }
            });
        }

        /// <summary>Main thread only.</summary>
        public void SendGoal(bool quiet = false)
        {
            var current = session;
            if (current == null || !current.Socket.Connected)
            {
                goalQueued = true;
                Log("Offline; goal queued");
                SavePending();
                return;
            }
            goalSent = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    current.SetGoalAchieved();
                    if (!quiet) Post("Goal complete!");
                }
                catch (Exception e)
                {
                    PostError("Sending the goal failed", e);
                    pending.Enqueue(GoalQueueMarker);
                }
            });
        }

        private void FlushQueued()
        {
            var keys = queuedLocations.Union(sentLocations).ToList();
            bool goal = goalQueued || goalSent;
            // Only a queued goal is news; one sent before is sent again quietly.
            bool announce = goalQueued;
            queuedLocations.Clear();
            goalQueued = false;
            SavePending();
            foreach (string key in keys) SendLocation(key);
            if (goal) SendGoal(quiet: !announce);
        }

        public void SendNextMissingCheck(string reason)
        {
            var current = session;
            if (current == null)
            {
                Log($"Not connected; dropped check from {reason}");
                return;
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    long id = current.Locations.AllMissingLocations.FirstOrDefault();
                    if (id == 0)
                    {
                        Post("No missing locations left");
                        return;
                    }
                    string name = current.Locations.GetLocationNameFromId(id) ?? id.ToString();
                    current.Locations.CompleteLocationChecks(id);
                    checksSent.Enqueue(name);
                    Debug.Log($"{ArchipelagoMod.LogPrefix}Sent check '{name}' ({reason})");
                }
                catch (Exception e)
                {
                    PostError("Sending the check failed", e);
                }
            });
        }

        /// <summary>Main thread only. Logs immediately and adds the line to the overlay.</summary>
        /// <param name="fileMessage">A fuller version for Player.log, when the overlay shows a short one.</param>
        public void Log(string message, string fileMessage = null)
        {
            Debug.Log(ArchipelagoMod.LogPrefix + (fileMessage ?? LogText.Strip(message)));
            lines.Add(message);
            if (!replaying) LinesAdded++;
            if (lines.Count > MaxLines) lines.RemoveAt(0);
        }

        /// <summary>Main thread only. Player.log always; the overlay only with debug=true.</summary>
        public void LogDebug(string message)
        {
            if (ArchipelagoMod.DebugMode) Log(message);
            else Debug.Log(ArchipelagoMod.LogPrefix + LogText.Strip(message));
        }

        /// <summary>
        /// Main thread only. A detail of the entry just logged (what an item unlocks), shown dimmed
        /// beneath it as part of the same entry.
        /// </summary>
        public void LogDetail(string text)
        {
            if (lines.Count == 0)
            {
                Log(text);
                return;
            }
            Debug.Log(ArchipelagoMod.LogPrefix + "  " + text);
            lines[lines.Count - 1] += "\n" + LogText.Color(LogText.Detail, "    " + text);
        }

        /// <summary>Main thread only. Called from the overlay's Update.</summary>
        public void Drain()
        {
            while (pending.TryDequeue(out string message))
            {
                if (message == FlushMarker)
                {
                    // Logged in: ApMode picks (or switches to) this seed's profile, which loads its
                    // saved offline queue, then everything queued this session is sent. A seed this
                    // session can't switch to is left at once (the settings stay saved for a restart).
                    if (!ApMode.OnConnected(this, seed, config.Slot))
                    {
                        Disconnect();
                        continue;
                    }
                    loginHandled = true;
                    reconnect = true;
                    retries = 0;
                    FlushQueued();
                }
                else if (message.StartsWith(QueueMarker, StringComparison.Ordinal))
                {
                    if (queuedLocations.Add(message.Substring(QueueMarker.Length))) SavePending();
                }
                else if (message == GoalQueueMarker)
                {
                    goalQueued = true;
                    SavePending();
                }
                else if (message == LostMarker)
                {
                    if (!reconnect || retryAt >= 0) continue;
                    // Checks made from now on wait in the offline queue.
                    CloseSession();
                    float delay = RetryDelays[Math.Min(retries, RetryDelays.Length - 1)];
                    if (retries == 0) Log("Connection lost; reconnecting by itself (F9 to try now)");
                    // Once the quick retries (2, 5, 10, 30 s) have failed and it's down to once a minute,
                    // the player hears about it in the game too (the user's call, 2026-11-02).
                    if (retries == RetryDelays.Length - 1) ArchipelagoOverlay.NotifyOffline(lost: true);
                    retries++;
                    retryAt = Time.unscaledTime + delay;
                    Status = $"Connection lost; retrying in {delay:0}s";
                }
                else if (message.StartsWith(StatusMarker, StringComparison.Ordinal))
                {
                    Status = message.Substring(StatusMarker.Length);
                }
                else
                {
                    Log(message);
                }
            }
            if (retryAt >= 0 && Time.unscaledTime >= retryAt) Open();
            while (loginHandled && receivedItems.TryDequeue(out ItemInfo item)) HandleItem(item);
            AnnounceChecks();
            while (loginHandled && deaths.TryDequeue(out DeathLink death)) DeathLinkHandler.Received(death.Source, death.Cause);
        }

        // Main thread. A toast and a log entry per check. Either message can come first, so a location
        // announced once isn't announced again. A check that found our own item is the received entry.
        private void AnnounceChecks()
        {
            while (itemSends.TryDequeue(out ItemSend send))
            {
                checksWaiting.RemoveAll(c => c.Key == send.Location);
                if (send.Location == null || !checksToasted.Add(send.Location) || send.ToUs) continue;
                ApUi.ShowToast("Check sent", $"{send.Item} for {send.Receiver}", send.Location, ApUi.SentColor);
                Log(LogText.Color(LogText.Check, "<b>Sent</b> ") + LogText.Item(send.Item, send.Flags)
                    + LogText.Color(LogText.Dim, $" to {send.Receiver}") + "\n" + LogText.Color(LogText.Dim, "    " + send.Location));
            }
            while (checksSent.TryDequeue(out string name))
            {
                if (!checksToasted.Contains(name)) checksWaiting.Add(new KeyValuePair<string, float>(name, Time.unscaledTime + CheckToastWait));
            }
            for (int i = checksWaiting.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime < checksWaiting[i].Value) continue;
                string name = checksWaiting[i].Key;
                checksWaiting.RemoveAt(i);
                if (!checksToasted.Add(name)) continue;
                ApUi.ShowToast("Check sent", name, null, ApUi.SentColor);
                Log(LogText.Color(LogText.Check, "<b>Checked</b>") + "\n" + LogText.Color(LogText.Dim, "    " + name));
            }
        }

        private const string StatusMarker = "\u0001status:";
        private const string FlushMarker = "\u0001flush";
        private const string LostMarker = "\u0001lost";
        private const string QueueMarker = "\u0001queue:";
        private const string GoalQueueMarker = "\u0001goal";

        // The overlay gets one line with the innermost cause ("Connection refused"); the full
        // exception goes to Player.log. Debug.Log is safe from socket threads.
        private void PostError(string what, Exception e, string status = null)
        {
            Debug.LogWarning(ArchipelagoMod.LogPrefix + what + ": " + e);
            var cause = e;
            while (cause.InnerException != null) cause = cause.InnerException;
            Post($"{what}: {cause.Message}", status);
        }

        private void Post(string message, string status = null)
        {
            pending.Enqueue(message);
            if (status != null) pending.Enqueue(StatusMarker + status);
        }

        private void OnItemReceived(ReceivedItemsHelper helper)
        {
            var item = helper.DequeueItem();
            receivedItems.Enqueue(new ItemInfo
            {
                Id = item.ItemId,
                Index = helper.Index,
                Name = item.ItemName,
                Sender = item.Player.Name,
                Location = item.LocationName,
                Flags = item.Flags,
                // Starting inventory: from the server (slot 0) at location -2, resent on every connect.
                // Items a host sends from the server console come from location -1 and are announced.
                FromServer = item.Player.Slot == 0 && item.LocationId == -2,
            });
        }

        private void HandleItem(ItemInfo item)
        {
            string key = null;
            itemKeys?.TryGetValue(item.Id, out key);
            // The item key is for debugging; the overlay shows it only with the debug setting on.
            string line = $"Received #{item.Index} {item.Name} [{key}] from {item.Sender} ({item.Location})";
            replaying = ApUi.AlreadyShown(item.Index);
            string detail;
            try
            {
                // The item first and bold, coloured by importance; where it came from dimmed on the next
                // line (it nearly always wrapped). What it unlocks is added beneath by ApMode (LogDetail).
                string source = item.Sender == config.Slot ? item.Location : $"from {item.Sender}  ·  {item.Location}";
                string entry = LogText.Item(item.Name, item.Flags) + "\n" + LogText.Color(LogText.Dim, "    " + source)
                               + (ArchipelagoMod.DebugMode ? LogText.Color(LogText.Dim, $"  [{key}]") : "");
                if (item.FromServer) Debug.Log(ArchipelagoMod.LogPrefix + line);
                else Log(entry, line);
                detail = key != null ? ApMode.OnItemReceived(key, !item.FromServer, item.Index) : null;
            }
            finally
            {
                replaying = false;
            }
            if (item.FromServer) return;
            string from = item.Sender == config.Slot ? $"Found at {item.Location}" : $"From {item.Sender} ({item.Location})";
            ApUi.QueueReceived(item.Index, item.Name, detail == null ? from : from + "\n" + detail);
        }

        private void OnDeathLink(DeathLink death)
        {
            // The server bounces a death to its sender too.
            if (death.Source != config.Slot) deaths.Enqueue(death);
        }

        /// <summary>Main thread only. Sends a DeathLink if this slot has it on. Lost while offline.</summary>
        public void SendDeath(string cause)
        {
            var service = deathLink;
            if (service == null) return;
            string text = $"{config.Slot}'s run ended." + (cause == null ? "" : " " + cause);
            Log("DeathLink sent: " + text);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    service.SendDeathLink(new DeathLink(config.Slot, text));
                }
                catch (Exception e)
                {
                    PostError("Sending the DeathLink failed", e);
                }
            });
        }

        private void OnMessage(LogMessage message)
        {
            // What a check of ours found: announced once, as the check (AnnounceChecks) or the item
            // received, so the server's own line only goes to Player.log.
            if (message is ItemSendLogMessage send && !(message is HintItemSendLogMessage) && send.IsSenderTheActivePlayer)
            {
                Debug.Log(ArchipelagoMod.LogPrefix + "[AP] " + message);
                itemSends.Enqueue(new ItemSend
                {
                    Location = send.Item.LocationName,
                    Item = send.Item.ItemName,
                    Receiver = send.Receiver.Alias ?? send.Receiver.Name,
                    Flags = send.Item.Flags,
                    ToUs = send.IsReceiverTheActivePlayer,
                });
                return;
            }
            // Connection housekeeping only goes to Player.log (the user's call, 2026-10-31).
            if (message is TagsChangedLogMessage || message is TutorialLogMessage
                || message.ToString().StartsWith("Warning: your client does not support compressed websocket", StringComparison.Ordinal))
            {
                Debug.Log(ArchipelagoMod.LogPrefix + "[AP] " + message);
                return;
            }
            // Chat reads as normal text; the server's notices and other players' finds are dimmed.
            Post(message is ChatLogMessage ? message.ToString() : LogText.Color(LogText.Dim, message.ToString()));
        }

        /// <summary>
        /// Which websocket the client library uses and, for websocket-sharp, the extensions the server agreed to
        /// ("permessage-deflate; ..." when the connection is compressed). For Player.log, to check websocket compression
        /// (MultiClient.Net PR #147, tested 2026-11-25); read by reflection, so it works with any library build.
        /// </summary>
        private static string SocketDiagnostics(ArchipelagoSession s)
        {
            try
            {
                object helper = s.Socket;
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                            | System.Reflection.BindingFlags.NonPublic;
                for (var type = helper.GetType(); type != null; type = type.BaseType)
                    foreach (var field in type.GetFields(flags))
                    {
                        object socket = field.GetValue(helper);
                        if (socket == null) continue;
                        string name = socket.GetType().FullName;
                        if (name == "WebSocketSharp.WebSocket")
                        {
                            object Prop(string p) => socket.GetType().GetProperty(p)?.GetValue(socket, null);
                            string extensions = Prop("Extensions") as string;
                            return $"socket: websocket-sharp {socket.GetType().Assembly.GetName().Version}, compression {Prop("Compression")}, " +
                                   $"extensions agreed: {(string.IsNullOrEmpty(extensions) ? "none" : extensions)}";
                        }
                        if (name == "System.Net.WebSockets.ClientWebSocket")
                            return "socket: System.Net.WebSockets.ClientWebSocket (no compression)";
                    }
                return "socket: " + helper.GetType().FullName;
            }
            catch (Exception e)
            {
                return "socket: unknown (" + e.GetType().Name + ")";
            }
        }

        // Socket thread. Names are looked up here, so the panel only reads strings.
        private void OnHints(ArchipelagoSession current, Hint[] all)
        {
            int me = current.ConnectionInfo.Slot;
            var rows = new List<HintRow>();
            foreach (var hint in all ?? new Hint[0])
            {
                bool mine = hint.ReceivingPlayer == me;
                if (!mine && hint.FindingPlayer != me) continue;
                var receiver = current.Players.GetPlayerInfo(hint.ReceivingPlayer);
                var finder = current.Players.GetPlayerInfo(hint.FindingPlayer);
                rows.Add(new HintRow
                {
                    Mine = mine,
                    Found = hint.Found,
                    Key = $"{hint.FindingPlayer}:{hint.LocationId}",
                    Item = current.Items.GetItemName(hint.ItemId, receiver?.Game) ?? hint.ItemId.ToString(),
                    // Null for an item of ours in our own world.
                    Player = mine && hint.FindingPlayer == me ? null : (mine ? finder : receiver)?.Alias ?? "?",
                    Location = current.Locations.GetLocationNameFromId(hint.LocationId, finder?.Game) ?? hint.LocationId.ToString(),
                });
            }
            hints = rows;
        }
    }
}
