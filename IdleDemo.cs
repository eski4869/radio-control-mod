using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using EntityComponent;
using HarmonyLib;
using JumpKing;
using JumpKing.Controller;
using JumpKing.Player;
using JumpKing.Util;
using Microsoft.Xna.Framework;

namespace RadioControlMod
{
    /// <summary>
    /// Plays a TAS movie while nobody is driving the king: after a stretch with
    /// no radio command, the king is put at the level's start and the movie's
    /// keys are fed to him one frame at a time, from the start again just
    /// before the babe, until a radio command arrives. Ordinary chat does not
    /// stop it; only a command the radio accepts does. A menu command (restart,
    /// space, esc...) stops it at once and then takes effect; a radio program
    /// stops it, then waits until the king is on the ground to start, so its
    /// jump is not spent in the air.
    ///
    /// Experimental, on its own branch. The Japan Tour movie is built into this DLL (demo/japan-tour.movie.txt),
    /// so on Japan Tour it needs nothing placed. The file eski4869.RadioControlMod.IdleDemo.txt changes it; it
    /// is looked for in the game's Content/JKMods (where a Workshop update leaves it alone), then next to this
    /// DLL. Every key is optional; the defaults are these:
    ///
    ///   demo=on                        (off: no demo at all)
    ///   movie=                         (a file in tools/tas's format, "keys count" a line; empty: the built-in one)
    ///   level=Japan Tour               (the level's title; the demo runs only there)
    ///   start=32 302 0 1               (where a new game of that level puts the king)
    ///   loop=16028                     (the movie frame to start over at, before the win)
    ///   idle_minutes=15
    ///   resume=stay                    (stay: where the demo left him; restore: back to where he was)
    ///   tas_users=                     (who may send "tas": names, comma separated; empty: anyone)
    ///
    /// A movie of another level comes with its own level, start and loop.
    ///
    /// The command "tas" (a leading "!" is fine) starts the demo now, or stops it if it plays; "tas on" and
    /// "tas off" say which. A start waits until the king stands still, as the idle start does.
    ///
    /// The movie is exact from a new game's state. The king is only taken while
    /// he stands still with nothing queued, so the tree and body carry nothing
    /// from before; the attempt's clock is not reset, which only screens with a
    /// swinging wind would notice.
    /// </summary>
    internal static class IdleDemo
    {
        private const string FileName = "eski4869.RadioControlMod.IdleDemo.txt";
        private const string BuiltInMovie = "RadioControlMod.JapanTour.movie.txt";

        private static bool _loaded;
        private static bool _off;
        private static readonly List<byte> Movie = new List<byte>();
        // The built-in movie's level: Japan Tour's title, where its new game puts the king, and the frame two
        // before the game's win check holds (16030), to start over at.
        private static string _level = "Japan Tour";
        private static Vector2 _startPosition = new Vector2(32f, 302f), _startVelocity = new Vector2(0f, 1f);
        private static int _loop = 16028;
        private static double _idleMinutes = 15;
        private static bool _restore = false;                 // the owner's choice (2026-12-04): he stays where the demo left him

        private static DateTime _lastCommand = DateTime.UtcNow;
        private static bool _startRequested;
        private static readonly HashSet<string> TasUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The "tas" command. Returns false when the text is not one, so the radio reads it as usual; true when
        /// it was (handled, or refused for a user not allowed).
        /// </summary>
        public static bool TryCommand(string command, string user)
        {
            string text = (command ?? string.Empty).Trim().ToLowerInvariant();
            if (text.StartsWith("!")) text = text.Substring(1).Trim();
            if (text != "tas" && text != "tas on" && text != "tas off") return false;
            Load();
            if (TasUsers.Count > 0 && (user == null || !TasUsers.Contains(user.Trim()))) return true;
            if (Movie.Count == 0) { EskiUiClient.Notify(_off ? "TAS demo: off in its settings" : "TAS demo: no movie", 4000); return true; }
            bool on = text == "tas on" || (text == "tas" && !_active && !_startRequested);
            if (on) { _startRequested = true; EskiUiClient.Notify("TAS demo: starting", 3000); }
            else
            {
                _startRequested = false;
                _lastCommand = DateTime.UtcNow;
                if (_active) { Stop(false); EskiUiClient.Notify("TAS demo: off", 3000); }
            }
            return true;
        }
        private static bool _active;
        private static int _frame = -1;
        private static Vector2 _savedPosition, _savedVelocity;
        private static Harmony _harmony;
        private static readonly FieldInfo GroundField = AccessTools.Field(typeof(BodyComp), "_is_on_ground");

        public static bool IsActive => _active;

        /// <summary>
        /// Whether a command can take the king now. Not while the demo's king charges on the ground: letting go
        /// of jump there would fire a jump of whatever charge he has. A command that comes then waits for the
        /// charge's own release (at most 36 frames, 72 in water).
        /// </summary>
        public static bool HandOverReady
        {
            get
            {
                if (!_active || _frame < 0) return true;
                PlayerEntity player = EntityManager.instance?.Find<PlayerEntity>();
                return player == null || !player.m_body.IsOnGround || (Pad(_frame) & 4) == 0;
            }
        }

        /// <summary>A command came while the demo charges: keep the idle clock from running out meanwhile.</summary>
        public static void Touch() => _lastCommand = DateTime.UtcNow;

        private static readonly FieldInfo SplatField = AccessTools.Field(typeof(PlayerEntity), "m_fail_state");
        private static readonly FieldInfo SplatWaitDoneField = AccessTools.Field(typeof(FailState), "m_wait_done");

        /// <summary>
        /// Whether the king can use a radio program now: on the ground (sand counts, as the game's own ground
        /// check counts it), and not in the half second of a splat that ignores every key. After that half second
        /// a key gets him up, as it does for a player.
        /// </summary>
        public static bool CanTakeProgram(PlayerEntity player)
        {
            if (player == null) return true;
            BodyComp body = player.m_body;
            if (!body.IsOnGround && !body.IsOnBlock(typeof(JumpKing.Level.SandBlock))) return false;
            FailState splat = SplatField?.GetValue(player) as FailState;
            if (splat == null || !splat.IsRunning()) return true;
            return !(SplatWaitDoneField?.GetValue(splat) is bool done) || done;
        }

        /// <summary>Called for every command the radio accepts: stop the demo, and restart the idle clock.</summary>
        public static void OnCommand()
        {
            _lastCommand = DateTime.UtcNow;
            if (_active) Stop(true);
        }

        /// <summary>Game1.Update prefix, after the radio has taken this frame's command.</summary>
        public static void BeginFrame()
        {
            Load();
            if (Movie.Count == 0) return;
            if (!ModEntry.IsEnabled) { if (_active) Stop(false); return; }        // Radio Control turned off: so is its demo
            if (RadioGameState.IsPaused()) return;
            PlayerEntity player = EntityManager.instance?.Find<PlayerEntity>();
            if (player == null) { if (_active) Stop(false); return; }

            if (_active)
            {
                if (_frame >= _loop || _frame >= Movie.Count - 1) Place(player);       // from the start again
                return;
            }

            if (RadioControlRuntime.IsRunning) { _lastCommand = DateTime.UtcNow; return; }
            if (!_startRequested && (DateTime.UtcNow - _lastCommand).TotalMinutes < _idleMinutes) return;
            if (!LevelMatches()) return;
            BodyComp body = player.m_body;
            if (!body.IsOnGround || body.Velocity.X != 0f) return;                    // only while he stands still,
            if (body.IsOnBlock(typeof(JumpKing.Level.WaterBlock))) return;            // and not in water (its charge rate is remembered a frame)

            _savedPosition = body.Position;
            _savedVelocity = body.Velocity;
            Patch();
            Place(player);
            _active = true;
            _startRequested = false;
            EskiUiClient.Notify("TAS demo: send a radio command to take over", 6000);
        }

        private static void Place(PlayerEntity player)
        {
            BodyComp body = player.m_body;
            body.Position = _startPosition;
            body.Velocity = _startVelocity;
            GroundField?.SetValue(body, true);
            Camera.UpdateCamera(body.GetHitbox().Center);
            _frame = -1;
        }

        private static void Stop(bool byCommand)
        {
            _active = false;
            _frame = -1;
            PlayerEntity player = EntityManager.instance?.Find<PlayerEntity>();
            if (player == null || !_restore) return;
            BodyComp body = player.m_body;
            body.Position = _savedPosition;
            body.Velocity = _savedVelocity;
            GroundField?.SetValue(body, true);
            Camera.UpdateCamera(body.GetHitbox().Center);
        }

        /// <summary>BodyComp.Update prefix: the player's body starts frame f of the movie.</summary>
        public static void BodyUpdate(BodyComp __instance)
        {
            if (!_active) return;
            PlayerEntity player = EntityManager.instance?.Find<PlayerEntity>();
            if (player == null || player.m_body != __instance) return;
            _frame++;
        }

        private static byte Pad(int f) => f >= 0 && f < Movie.Count ? Movie[f] : (byte)0;

        public static void ApplyHeld(ref PadState state)
        {
            if (!_active || _frame < 0) return;
            byte p = Pad(_frame);
            state = new PadState { left = (p & 1) != 0, right = (p & 2) != 0, jump = (p & 4) != 0 };
        }

        public static void ApplyPressed(ref PadState state)
        {
            if (!_active || _frame < 0) return;
            byte p = Pad(_frame), q = _frame > 0 ? Pad(_frame - 1) : (byte)0;
            state = new PadState { left = (p & 1) != 0 && (q & 1) == 0, right = (p & 2) != 0 && (q & 2) == 0, jump = (p & 4) != 0 && (q & 4) == 0 };
        }

        public static void ApplyHeld(ref InputComponent.State state)
        {
            if (!_active || _frame < 0) return;
            byte p = Pad(_frame);
            state = new InputComponent.State { left = (p & 1) != 0, right = (p & 2) != 0, jump = (p & 4) != 0 };
        }

        public static void ApplyPressed(ref InputComponent.State state)
        {
            if (!_active || _frame < 0) return;
            byte p = Pad(_frame), q = _frame > 0 ? Pad(_frame - 1) : (byte)0;
            state = new InputComponent.State { left = (p & 1) != 0 && (q & 1) == 0, right = (p & 2) != 0 && (q & 2) == 0, jump = (p & 4) != 0 && (q & 4) == 0 };
        }

        public static void Draw(Microsoft.Xna.Framework.Graphics.SpriteFont font)
        {
            if (!_active || font == null) return;
            TextHelper.DrawString(font, "TAS demo", new Vector2(10f, 322f), Color.Gold, Vector2.Zero, true);
        }

        private static void Patch()
        {
            if (_harmony != null) return;
            _harmony = new Harmony("eski4869.RadioControlMod.IdleDemo");
            _harmony.Patch(AccessTools.Method(typeof(BodyComp), "Update"), prefix: new HarmonyMethod(typeof(IdleDemo), nameof(BodyUpdate)));
        }

        private static bool LevelMatches()
        {
            if (string.IsNullOrEmpty(_level)) return true;
            try
            {
                string root = Game1.instance?.contentManager?.root;
                if (string.IsNullOrEmpty(root)) return false;
                string path = Path.Combine(root, "level_settings.xml");
                if (!File.Exists(path)) return false;
                string text = File.ReadAllText(path);
                int a = text.IndexOf("<title>", StringComparison.Ordinal), b = text.IndexOf("</title>", StringComparison.Ordinal);
                return a >= 0 && b > a && text.Substring(a + 7, b - a - 7).Trim() == _level;
            }
            catch { return false; }
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                // The game's own Content/JKMods first (a Workshop update leaves it alone), then beside this DLL.
                string path = Path.Combine(Path.GetDirectoryName(typeof(Game1).Assembly.Location), "Content", "JKMods", FileName);
                if (!File.Exists(path)) path = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), FileName);
                var inv = CultureInfo.InvariantCulture;
                string moviePath = null;
                foreach (var raw in File.Exists(path) ? File.ReadAllLines(path) : new string[0])
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    var parts = value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    switch (key)
                    {
                        case "demo": _off = value.Equals("off", StringComparison.OrdinalIgnoreCase); break;
                        case "movie": moviePath = value.Length > 0 ? value : null; break;
                        case "level": _level = value; break;
                        case "start":
                            _startPosition = new Vector2(float.Parse(parts[0], inv), float.Parse(parts[1], inv));
                            if (parts.Length >= 4) _startVelocity = new Vector2(float.Parse(parts[2], inv), float.Parse(parts[3], inv));
                            break;
                        case "loop": _loop = int.Parse(value, inv); break;
                        case "idle_minutes": _idleMinutes = double.Parse(value, inv); break;
                        case "resume": _restore = value == "restore"; break;
                        case "tas_users":
                            foreach (var name in value.Split(',')) if (name.Trim().Length > 0) TasUsers.Add(name.Trim());
                            break;
                    }
                }
                if (_off) return;
                string[] lines;
                if (moviePath != null) lines = File.ReadAllLines(moviePath);
                else
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BuiltInMovie))
                    using (var reader = new StreamReader(stream))
                        lines = reader.ReadToEnd().Split('\n');
                }
                foreach (var raw in lines)
                {
                    string line = raw;
                    int hash = line.IndexOf('#');
                    if (hash >= 0) line = line.Substring(0, hash);
                    var p = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length == 0) continue;
                    string keys = p[0].ToUpperInvariant();
                    byte pad = (byte)((keys.Contains("L") ? 1 : 0) | (keys.Contains("R") ? 2 : 0) | (keys.Contains("J") ? 4 : 0));
                    int count = p.Length > 1 ? int.Parse(p[1], inv) : 1;
                    for (int i = 0; i < count; i++) Movie.Add(pad);
                }
            }
            catch (Exception ex)
            {
                Movie.Clear();
                EskiUiClient.Notify("TAS demo settings: " + ex.Message, 6000);
            }
        }
    }
}
