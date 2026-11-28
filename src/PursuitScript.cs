using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using GTA;
using GTA.Chrono;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace TacticalPursuit
{
    // Tactical Pursuit: the police stop knowing where you are by magic.
    // Officers must SEE you (cone of vision, distance, night, headlights, flashlights, fog, crouching) or HEAR you.
    // Lose them and they set up on your last known position: perimeter, roadblocks with spike strips,
    // foot sweeps with flashlights, K9 on your scent trail, witnesses calling 911, stolen-car reports,
    // and a description of your car and clothes that outlives the chase.
    public sealed partial class PursuitScript : Script
    {
        private const string IniPath = @"scripts\TacticalPursuit.ini";
        private const string LogPath = @"scripts\TacticalPursuit.log";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly Random rng = new Random();

        // ---- config
        private bool enabled = true, hud = true, radio = true, hideBlips = true;
        private bool roadblocksOn = true, spikesOn = true, dogsOn = true, witnessesOn = true, theftReports = true;
        private float visionMult = 1f, searchMult = 1f;
        private int maxPatrols = 3, maxRoadblocks = 3, maxDogs = 1, boloMinutes = PursuitRules.BoloMinutes;

        // ---- chase state
        private Phase phase = Phase.Idle;
        private int stars, peakStars;
        private Vector3 lkp, lastSeenVel, lostDir;
        private bool lastSeenInVeh, lostOnFoot, ignoring, blipsHidden;
        private int lastSeenAt, lostAt, searchStart, searchBonusMs;
        private float lostSpeed, maxSuspicion;
        private readonly Dictionary<int, float> suspicion = new Dictionary<int, float>();
        private readonly HashSet<int> touched = new HashSet<int>();
        private int nextFast, nextSlow, lastNoiseAt, lastAlarmAt;
        private int stChases, stCaught, stEscaped, stReacquired, stWitness, stK9Finds, stSpikes, stBolo, stChecks;

        public PursuitScript()
        {
            LoadConfig();
            InitHud();
            Tick += OnTick;
            Aborted += (s, e) => { Shutdown("script stopped", false, true); RestoreBlips(); };
            Log("INIT TacticalPursuit 2.0 vision=" + visionMult.ToString(Inv) + " search=" + searchMult.ToString(Inv) +
                " patrols<=" + maxPatrols + " roadblocks<=" + maxRoadblocks + " dogs<=" + maxDogs + " blipsHidden=" + hideBlips);
        }

        // =================================================================== config
        private void LoadConfig()
        {
            try
            {
                ScriptSettings c = ScriptSettings.Load(IniPath);
                enabled = c.GetValue("General", "Enabled", true);
                hud = c.GetValue("General", "Hud", true);
                radio = c.GetValue("General", "RadioMessages", true);
                hideBlips = c.GetValue("General", "HideCopBlips", true);
                visionMult = PursuitRules.Clamp(c.GetValue<float>("Perception", "VisionMultiplier", 1f, Inv), .3f, 3f);
                searchMult = PursuitRules.Clamp(c.GetValue<float>("Search", "DurationMultiplier", 1f, Inv), .2f, 5f);
                maxPatrols = Math.Max(0, Math.Min(6, c.GetValue("Search", "MaxPatrols", 3)));
                maxRoadblocks = Math.Max(0, Math.Min(6, c.GetValue("Search", "MaxRoadblocks", 3)));
                maxDogs = Math.Max(0, Math.Min(2, c.GetValue("Search", "MaxDogTeams", 1)));
                roadblocksOn = c.GetValue("Search", "Roadblocks", true);
                spikesOn = c.GetValue("Search", "SpikeStrips", true);
                dogsOn = c.GetValue("Search", "K9", true);
                witnessesOn = c.GetValue("Intel", "Witnesses", true);
                theftReports = c.GetValue("Intel", "StolenCarReports", true);
                boloMinutes = Math.Max(0, Math.Min(60, c.GetValue("Intel", "DescriptionMinutes", PursuitRules.BoloMinutes)));
                LoadSurveillanceConfig(c);
                LoadShareConfig(c);
            }
            catch (Exception ex) { Log("CONFIG_ERROR " + ex.Message); }
        }

        // =================================================================== loop
        private void OnTick(object sender, EventArgs e)
        {
            if (!enabled) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            int now = Game.GameTime;
            try
            {
                if (Game.IsMissionActive)
                {
                    // Missions script their own police: hand everything back.
                    if (phase != Phase.Idle || units.Count > 0) Shutdown("mission", false, false);
                    RestoreBlips();
                    return;
                }
                if (hideBlips && !blipsHidden) { Function.Call(Hash.SET_POLICE_RADAR_BLIPS, false); blipsHidden = true; }

                Wanted w = Game.Player.Wanted;
                if (phase == Phase.Lost || phase == Phase.Search)
                {
                    // The game searches around what the police actually know, and never gives up on its own.
                    w.SetRadiusCenter(lkp);
                    w.TimeHiddenEvasionStarted = now;
                }
                else if (phase == Phase.Idle && ignoring) SetIgnore(false);

                if (now >= nextFast) { nextFast = now + 200; Perceive(me, now); Noises(me, now); }
                if (now >= nextSlow) { nextSlow = now + 500; Brain(me, now); UpdateUnits(me, now); Intel(me, now); Share(now); }
                DrawHud(me, now);
            }
            catch (Exception ex) { Log("TICK_ERROR " + ex.GetType().Name + " " + ex.Message + " @" + phase); nextSlow = now + 2000; }
        }

        // =================================================================== perception
        private static bool IsCop(Ped p)
        {
            int t = (int)p.PedType;
            return t == 6 || t == 27; // police, SWAT
        }

        // BackupDispatch puts its crews in the player's relationship group: friendly cops do not hunt you.
        private static bool Ally(Ped c, Ped me)
        {
            return Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, c) == Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, me);
        }

        private static bool IsNight()
        {
            int h = GameClock.Hour;
            return h < 6 || h >= 20;
        }

        private static float AngleDeg(Vector3 fwd, Vector3 to)
        {
            float a = (float)Math.Sqrt(fwd.X * fwd.X + fwd.Y * fwd.Y), b = (float)Math.Sqrt(to.X * to.X + to.Y * to.Y);
            if (a < .001f || b < .001f) return 0f;
            float cos = PursuitRules.Clamp((fwd.X * to.X + fwd.Y * to.Y) / (a * b), -1f, 1f);
            return (float)(Math.Acos(cos) * 180.0 / Math.PI);
        }

        private static bool LightsOn(Vehicle v)
        {
            OutputArgument on = new OutputArgument(), high = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_LIGHTS_STATE, v, on, high);
            return on.GetResult<bool>() || high.GetResult<bool>();
        }

        private void Perceive(Ped me, int now)
        {
            bool night = IsNight();
            bool fog = World.Weather == GTA.Weather.Foggy;
            bool rain = World.RainLevel > .25f;
            Vehicle pv = me.CurrentVehicle;
            bool inVeh = pv != null && pv.Exists();
            Entity target = inVeh ? (Entity)pv : me;
            bool lights = inVeh && LightsOn(pv);
            bool stealth = !inVeh && (me.IsInStealthMode || me.IsDucking);
            bool parkedDark = inVeh && night && !lights && pv.Speed < 1f && !pv.IsEngineRunning;
            float speed = inVeh ? pv.Speed : me.Velocity.Length();
            bool moving = speed > .8f, sprinting = inVeh ? speed > 25f : me.IsSprinting;
            bool alert = phase != Phase.Idle;
            const float dt = .2f;
            // In a lit building night and weather stop hiding you; a crowd around you still does.
            bool indoors = !inVeh && Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, me) != 0;
            float crowd = inVeh ? 1f : PursuitRules.CrowdFactor(SharedCrowd(Game.GameTime));

            Ped seer = null; float seerDist = 0f, best = 0f;
            int looked = 0;
            touched.Clear();
            foreach (Ped c in World.GetNearbyPeds(me, 260f))
            {
                if (c == null || !c.Exists() || c.IsDead || !IsCop(c) || Ally(c, me)) continue;
                float d = c.Position.DistanceTo(target.Position);
                SightInput s = new SightInput();
                s.Night = night; s.Fog = fog; s.Rain = rain; s.InVehicle = inVeh; s.Headlights = lights;
                s.Stealth = stealth; s.ParkedDark = parkedDark; s.Heli = c.IsInHeli;
                s.Flashlight = night && c.IsOnFoot && ourPeds.Contains(c.Handle);
                if (indoors && !s.Heli) s = PursuitRules.Indoors(s);
                float range = PursuitRules.SightRange(s) * visionMult * crowd;
                float gain = 0f;
                if (d <= range && looked < 18)
                {
                    Vehicle cv = c.CurrentVehicle;
                    Vector3 fwd = cv != null && cv.Exists() ? cv.ForwardVector : c.ForwardVector;
                    float ang = AngleDeg(fwd, target.Position - c.Position);
                    float half = PursuitRules.HalfCone(s.Heli, alert);
                    if (ang <= half)
                    {
                        looked++;
                        if (Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, c, target, 17))
                            gain = PursuitRules.Gain(d, range, ang, half, moving, sprinting, dt);
                    }
                }
                float cur;
                suspicion.TryGetValue(c.Handle, out cur);
                cur = gain > 0f ? Math.Min(1.5f, cur + gain) : Math.Max(0f, cur - PursuitRules.DecayPerSec * dt);
                suspicion[c.Handle] = cur;
                touched.Add(c.Handle);
                if (cur > best) best = cur;
                if (cur >= 1f && gain > 0f && (seer == null || d < seerDist)) { seer = c; seerDist = d; }

                // Shooting at or hitting an officer always gives you away.
                if (alert && d < 80f && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, c, me, true))
                {
                    Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, c);
                    if (phase != Phase.Contact) Reacquire(me, "an officer was attacked", now);
                }
            }
            if (suspicion.Count > touched.Count)
            {
                List<int> stale = new List<int>();
                foreach (int h in suspicion.Keys) if (!touched.Contains(h)) stale.Add(h);
                foreach (int h in stale) suspicion.Remove(h);
            }
            maxSuspicion = best;
            if (seer != null) OnSeen(me, seer, seerDist, now, pv);
        }

        private void OnSeen(Ped me, Ped cop, float dist, int now, Vehicle pv)
        {
            switch (phase)
            {
                case Phase.Contact:
                    lastSeenAt = now;
                    lkp = me.Position;
                    lastSeenInVeh = pv != null;
                    lastSeenVel = pv != null ? pv.Velocity : me.Velocity;
                    Describe(me, pv, dist);
                    break;
                case Phase.Lost:
                case Phase.Search:
                    if (Identify(me, pv, dist)) Reacquire(me, "an officer recognised you", now);
                    else ConsiderCheck(cop, me, dist, now);
                    break;
                default:
                    if (InReportedStolenCar(pv) && dist <= 40f) StartFromRecognition(1, "stolen vehicle spotted");
                    else if (BoloActive(now) && Identify(me, pv, dist))
                        StartFromRecognition(PursuitRules.StarsOnRecognition(peakStars), "suspect from the description spotted");
                    break;
            }
        }

        private void Noises(Ped me, int now)
        {
            if (phase == Phase.Idle || phase == Phase.Contact) return;
            if (me.IsShooting && now - lastNoiseAt > 1500)
            {
                bool silenced = Function.Call<bool>(Hash.IS_PED_CURRENT_WEAPON_SILENCED, me);
                if (CopWithin(me, me.Position, PursuitRules.NoiseRadius(silenced ? Noise.SilencedShot : Noise.Gunshot)))
                {
                    lastNoiseAt = now;
                    Heard(me, silenced ? 10f : 25f, silenced ? "muffled shot heard" : "gunshots heard", now);
                }
            }
            Vehicle pv = me.CurrentVehicle;
            if (pv != null && now - lastAlarmAt > 10000 && Function.Call<bool>(Hash.IS_VEHICLE_ALARM_ACTIVATED, pv) &&
                CopWithin(me, pv.Position, PursuitRules.NoiseRadius(Noise.Alarm)))
            {
                lastAlarmAt = now;
                Heard(me, 15f, "car alarm", now);
            }
        }

        private bool CopWithin(Ped me, Vector3 pos, float radius)
        {
            foreach (Ped c in World.GetNearbyPeds(pos, radius))
                if (c != null && c.Exists() && !c.IsDead && IsCop(c) && !Ally(c, me)) return true;
            return false;
        }

        // A sound gives the area, not the exact spot.
        private void Heard(Ped me, float error, string what, int now)
        {
            lkp = Blur(me.Position, error);
            searchBonusMs += 20000;
            RefocusUnits(now);
            Radio(what + " near " + Street(lkp) + ".");
        }

        // =================================================================== brain
        private void Brain(Ped me, int now)
        {
            int s = Game.Player.Wanted.WantedLevel;
            bool arrested = Function.Call<bool>(Hash.IS_PLAYER_BEING_ARRESTED, Game.Player, true);
            if (me.IsDead || arrested)
            {
                if (phase != Phase.Idle)
                {
                    stCaught++;
                    Radio(arrested ? "Suspect in custody. Operation over." : "Suspect down.");
                    Shutdown(arrested ? "arrested" : "dead", true, false);
                }
                return;
            }
            stars = s;
            TrailTick(me, now);

            switch (phase)
            {
                case Phase.Idle:
                    if (s > 0) StartWanted(me, now);
                    break;
                case Phase.Contact:
                    if (s == 0) { Shutdown("stars cleared", false, false); break; }
                    if (s > peakStars) peakStars = s;
                    if (now - lastSeenAt > PursuitRules.LoseContactMs) LoseContact(me, now);
                    break;
                case Phase.Lost:
                    if (s == 0) { Shutdown("stars cleared", false, false); break; }
                    if (now - lostAt > PursuitRules.LostToSearchMs) BeginSearch(me, now);
                    break;
                case Phase.Search:
                    if (s == 0) { Shutdown("stars cleared", false, false); break; }
                    if (s > peakStars) peakStars = s;
                    if (now - searchStart > SearchLimitMs()) CallOff(now);
                    else PlanUnits();
                    break;
            }
        }

        private int SearchLimitMs() { return (int)(PursuitRules.SearchSeconds(stars) * 1000 * searchMult) + searchBonusMs; }

        private void StartWanted(Ped me, int now)
        {
            phase = Phase.Contact;
            peakStars = stars;
            stChases++;
            lkp = me.Position;
            lastSeenAt = now;
            lastSeenInVeh = me.IsInVehicle();
            lastSeenVel = lastSeenInVeh ? me.CurrentVehicle.Velocity : me.Velocity;
            SetIgnore(false);
            trail.Clear();
            Radio("Dispatch to all units: crime reported at " + Street(lkp) + ", level " + stars + ".");
            Log("CHASE start stars=" + stars + " at " + Street(lkp));
        }

        private void StartFromRecognition(int newStars, string why)
        {
            Wanted w = Game.Player.Wanted;
            w.SetWantedLevel(Math.Max(1, newStars), false);
            w.ApplyWantedLevelChangeNow(false);
            w.ReportPoliceSpottingPlayer();
            stReacquired++;
            Radio("~r~" + why + "~s~ !");
            Log("RECOGNIZED " + why);
        }

        private void LoseContact(Ped me, int now)
        {
            phase = Phase.Lost;
            lostAt = now;
            lostDir = new Vector3(lastSeenVel.X, lastSeenVel.Y, 0f);
            lostSpeed = lastSeenVel.Length();
            lostOnFoot = !lastSeenInVeh;
            MarkTrail();
            SetIgnore(true);
            string dir = PursuitRules.Cardinal(lostDir.X, lostDir.Y);
            Radio("~o~Contact lost~s~. Last known position " + Street(lkp) + (dir != "unknown" ? ", heading " + dir : "") +
                (lostOnFoot ? ", suspect on foot." : (bolo.HasVehicle ? ", " + VehicleText() + "." : ".")));
            DisengageUnits(now);
            Log("LOST at " + Street(lkp) + " onFoot=" + lostOnFoot + " speed=" + lostSpeed.ToString("0", Inv));
        }

        private void BeginSearch(Ped me, int now)
        {
            phase = Phase.Search;
            searchStart = now;
            searchBonusMs = 0;
            PlanUnits();
            int rb = Want(UnitKind.Roadblock), pt = Want(UnitKind.Patrol), k9 = Want(UnitKind.K9);
            Radio("Perimeter set: " + pt + " patrol" + (pt > 1 ? "s" : "") +
                (rb > 0 ? ", " + rb + " roadblock" + (rb > 1 ? "s" : "") + (spikesOn && PursuitRules.SpikeStrips(stars) ? " with spike strips" : "") : "") +
                (k9 > 0 ? ", K9 unit on the trail" : "") + ".");
            Log("SEARCH patrols=" + pt + " roadblocks=" + rb + " k9=" + k9 + " limit=" + SearchLimitMs() / 1000 + "s");
        }

        private void Reacquire(Ped me, string reason, int now)
        {
            phase = Phase.Contact;
            lastSeenAt = now;
            lkp = me.Position;
            lastSeenInVeh = me.IsInVehicle();
            SetIgnore(false);
            Game.Player.Wanted.ReportPoliceSpottingPlayer();
            stReacquired++;
            EngageUnits(me);
            Radio("~r~Suspect spotted~s~: " + reason + " (" + Street(lkp) + ").");
            Log("REACQUIRED " + reason);
        }

        private void CallOff(int now)
        {
            stEscaped++;
            if (boloMinutes > 0 && (bolo.HasVehicle || bolo.Outfit != null)) boloUntil = now + boloMinutes * 60000;
            Radio("Search suspended." + (boloUntil > now ? " Description kept for " + boloMinutes + " min." : ""));
            Wanted w = Game.Player.Wanted;
            w.SetWantedLevel(0, false);
            w.ApplyWantedLevelChangeNow(false);
            Shutdown("called off", false, false);
        }

        // End of the operation. clearIntel = caught/dead: the description goes with it.
        private void Shutdown(string reason, bool clearIntel, bool hard)
        {
            if (phase != Phase.Idle) Log("END " + reason + " " + Stats());
            phase = Phase.Idle;
            SetIgnore(false);
            WithdrawUnits(hard);
            EndSurveillance();
            suspicion.Clear();
            maxSuspicion = 0f;
            pending = null;
            if (clearIntel) { bolo = new Description(); boloUntil = 0; trail.Clear(); }
        }

        private void SetIgnore(bool on)
        {
            if (on == ignoring) return;
            Game.Player.Wanted.SetPoliceIgnorePlayer(on);
            ignoring = on;
        }

        private void RestoreBlips()
        {
            if (!blipsHidden) return;
            Function.Call(Hash.SET_POLICE_RADAR_BLIPS, true);
            blipsHidden = false;
        }

        // =================================================================== helpers
        private Vector3 Blur(Vector3 p, float error)
        {
            double a = rng.NextDouble() * Math.PI * 2.0;
            float d = error * (float)Math.Sqrt(rng.NextDouble());
            return new Vector3(p.X + (float)Math.Cos(a) * d, p.Y + (float)Math.Sin(a) * d, p.Z);
        }

        private static string Street(Vector3 p)
        {
            string s = World.GetStreetName(p);
            return string.IsNullOrEmpty(s) ? World.GetZoneLocalizedName(p) : s;
        }

        private void Radio(string msg)
        {
            if (radio) Notification.PostTicker("~b~Radio LSPD~s~ : " + msg, false, false);
            Log("RADIO " + msg);
        }

        private string Stats()
        {
            return "chases=" + stChases + " escaped=" + stEscaped + " caught=" + stCaught + " reacquired=" + stReacquired +
                " witness=" + stWitness + " k9=" + stK9Finds + " spikes=" + stSpikes + " bolo=" + stBolo + " checks=" + stChecks +
                " cctv=" + stCctv + " alpr=" + stAlpr + " blood=" + stBlood + " abandoned=" + stAbandoned + " stops=" + stStops;
        }

        private static void Log(string line)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("s", Inv) + " " + line + Environment.NewLine); }
            catch { }
        }
    }
}
