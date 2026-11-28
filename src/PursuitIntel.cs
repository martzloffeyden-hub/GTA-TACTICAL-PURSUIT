using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace TacticalPursuit
{
    // What the police know: the description, the scent trail, stolen-car reports and 911 calls.
    public sealed partial class PursuitScript
    {
        private sealed class Description
        {
            public bool HasVehicle, PlateKnown, FaceKnown, Masked;
            public int Model, Color, Class, Handle;
            public string Plate = "", VName = "";
            public int[] Outfit;
        }

        private sealed class Crumb
        {
            public Vector3 Pos;
            public int At;
            public bool InVehicle, Swim, Blood;
        }

        private sealed class HotCar
        {
            public int Handle, Model, Color, ReportAt, Expires;
            public string Plate, Name;
            public bool Reported, Jacked;
            public Vector3 Where;
        }

        private sealed class Report
        {
            public Ped Witness;
            public Vector3 Pos;
            public int At;
        }

        private Description bolo = new Description();
        private int boloUntil;
        private readonly List<Crumb> trail = new List<Crumb>();
        private int trailMark = -1, nextCrumb;
        private readonly Dictionary<int, HotCar> hot = new Dictionary<int, HotCar>();
        private int lastVehHandle;
        private bool sawJacking, vehInit;
        private Report pending;
        private int witnessCooldown;
        private readonly Dictionary<int, float> civLook = new Dictionary<int, float>();

        private bool BoloActive(int now) { return boloUntil > now && (bolo.HasVehicle || bolo.Outfit != null); }

        // =================================================================== description
        private void Describe(Ped me, Vehicle pv, float dist)
        {
            bool night = IsNight();
            if (pv != null)
            {
                if (dist > 70f) return;
                int model = pv.Model.Hash, color = PursuitRules.ColorGroup((int)pv.Mods.PrimaryColor);
                bool changed = !bolo.HasVehicle || bolo.Model != model || bolo.Color != color;
                if (changed) { bolo.PlateKnown = false; bolo.Plate = ""; }
                bolo.HasVehicle = true;
                bolo.Model = model; bolo.Color = color; bolo.Class = (int)pv.ClassType; bolo.VName = pv.LocalizedName; bolo.Handle = pv.Handle;
                if (dist <= 25f)
                {
                    string plate = pv.Mods.LicensePlate;
                    if (!bolo.PlateKnown || bolo.Plate != plate) changed = true;
                    bolo.Plate = plate; bolo.PlateKnown = true;
                }
                if (changed) { stBolo++; Radio("Suspect vehicle: " + VehicleText() + "."); }
                return;
            }
            bool masked = Masked(me);
            if (dist <= (night ? 20f : 40f))
            {
                int[] o = Outfit(me);
                if (bolo.Outfit == null || PursuitRules.OutfitMatch(bolo.Outfit, o) < 1f)
                {
                    bolo.Outfit = o;
                    stBolo++;
                    Radio("Suspect on foot, outfit noted" + (masked ? ", face masked." : "."));
                }
                bolo.Masked = masked;
            }
            if (dist <= 15f && !masked && !bolo.FaceKnown) { bolo.FaceKnown = true; Radio("An officer saw the suspect's face."); }
        }

        private void SetBoloVehicle(Vehicle pv, bool plateKnown)
        {
            bolo.HasVehicle = true;
            bolo.Handle = pv.Handle;
            bolo.Model = pv.Model.Hash;
            bolo.Color = PursuitRules.ColorGroup((int)pv.Mods.PrimaryColor);
            bolo.Class = (int)pv.ClassType;
            bolo.VName = pv.LocalizedName;
            bolo.PlateKnown = plateKnown;
            bolo.Plate = plateKnown ? pv.Mods.LicensePlate : "";
            stBolo++;
        }

        private string VehicleText()
        {
            if (!bolo.HasVehicle) return "unknown vehicle";
            return PursuitRules.ColorName(bolo.Color) + " " + bolo.VName + (bolo.PlateKnown ? ", plate " + bolo.Plate.Trim() : ", plate not read");
        }

        // Does this person or car fit what the police are looking for?
        private bool Identify(Ped me, Vehicle pv, float dist)
        {
            bool night = IsNight();
            if (pv != null)
            {
                if (bolo.HasVehicle)
                {
                    float score = PursuitRules.VehicleMatch(bolo.Model, bolo.Color, bolo.Class, bolo.Plate, bolo.PlateKnown,
                        pv.Model.Hash, PursuitRules.ColorGroup((int)pv.Mods.PrimaryColor), (int)pv.ClassType, pv.Mods.LicensePlate);
                    if (PursuitRules.RecognizeVehicle(score, dist)) return true;
                }
                if (bolo.FaceKnown && !Masked(me) && dist <= 6f) return true; // face through the window at a checkpoint
                if (InReportedStolenCar(pv) && dist <= 40f) return true;
                return me.IsAiming && dist <= 40f;
            }
            bool masked = Masked(me);
            float om = bolo.Outfit != null ? PursuitRules.OutfitMatch(bolo.Outfit, Outfit(me)) : 0f;
            if (PursuitRules.RecognizeOnFoot(om, dist, night, masked, bolo.FaceKnown)) return true;
            if (masked && dist <= 30f) return true;          // a masked man near a manhunt
            if (ArmedVisible(me) && dist <= 40f) return true; // gun in hand
            // No description at all: only someone acting strangely close to an officer gets stopped.
            return !bolo.HasVehicle && bolo.Outfit == null && dist <= 10f && (me.IsSprinting || me.IsInStealthMode);
        }

        // Mask, torso, legs, shoes, undershirt, jacket, hat.
        private static int[] Outfit(Ped p)
        {
            int[] comps = { 1, 3, 4, 6, 8, 11 };
            int[] o = new int[7];
            for (int i = 0; i < comps.Length; i++)
                o[i] = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, p, comps[i]) * 64 + Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, p, comps[i]);
            o[6] = Function.Call<int>(Hash.GET_PED_PROP_INDEX, p, 0);
            return o;
        }

        private static bool Masked(Ped p) { return Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, p, 1) > 0; }

        private static bool ArmedVisible(Ped p)
        {
            if (p.IsAiming) return true;
            Weapon w = p.Weapons.Current;
            return p.IsOnFoot && w != null && w.Hash != WeaponHash.Unarmed;
        }

        // =================================================================== scent trail
        private void TrailTick(Ped me, int now)
        {
            if (phase == Phase.Idle || now < nextCrumb || trail.Count >= 900) return;
            nextCrumb = now + 1500;
            Vector3 p = me.Position;
            bool inV = me.IsInVehicle();
            if (trail.Count > 0)
            {
                Crumb last = trail[trail.Count - 1];
                if (last.Pos.DistanceTo(p) < 2f && last.InVehicle == inV) return;
            }
            Crumb c = new Crumb();
            c.Pos = p; c.At = now; c.InVehicle = inV; c.Swim = me.IsSwimming;
            // Wounded on foot: drops of blood on the ground, for the officers and the dog.
            c.Blood = bloodOn && !inV && Bleeding(me);
            if (c.Blood) BloodDecal(p);
            trail.Add(c);
        }

        // The dog starts where the suspect was last seen.
        private void MarkTrail()
        {
            if (trail.Count == 0)
            {
                Crumb c = new Crumb();
                c.Pos = lkp; c.At = lastSeenAt; c.InVehicle = lastSeenInVeh;
                trail.Add(c);
            }
            trailMark = 0;
            for (int i = trail.Count - 1; i >= 0; i--)
                if (trail[i].At <= lastSeenAt) { trailMark = i; break; }
        }

        private Vector3 TrailStart() { return trailMark >= 0 && trailMark < trail.Count ? trail[trailMark].Pos : lkp; }

        // =================================================================== intel loop
        private void Intel(Ped me, int now)
        {
            VehicleEntries(me, now);
            HotReports(now);
            Witnesses(me, now);
            Surveillance(me, now);
        }

        private void VehicleEntries(Ped me, int now)
        {
            Vehicle pv = me.CurrentVehicle;
            if (!vehInit)
            {
                // The car you sit in when the script loads is yours.
                vehInit = true;
                lastVehHandle = pv != null && pv.Exists() ? pv.Handle : 0;
                return;
            }
            if (me.IsEnteringVehicle && me.IsJacking) sawJacking = true;
            // Only taking the wheel counts: a taxi ride is not a theft.
            if (pv == null || !pv.Exists() || pv.Handle == lastVehHandle || pv.Driver != me) return;
            lastVehHandle = pv.Handle;
            bool jacked = sawJacking;
            sawJacking = false;

            // An officer half-saw you switch cars during the hunt.
            if ((phase == Phase.Lost || phase == Phase.Search) && maxSuspicion >= .6f)
            {
                SetBoloVehicle(pv, false);
                Radio("An officer saw the suspect get into this vehicle: " + VehicleText() + ".");
            }
            if (!theftReports || pv.IsPersistent || hot.ContainsKey(pv.Handle)) return;
            bool police = pv.ClassType == VehicleClass.Emergency;
            if (!PursuitRules.TheftReported(jacked || police, rng.NextDouble())) return;
            HotCar h = new HotCar();
            h.Handle = pv.Handle; h.Model = pv.Model.Hash; h.Color = PursuitRules.ColorGroup((int)pv.Mods.PrimaryColor);
            h.Plate = pv.Mods.LicensePlate; h.Name = pv.LocalizedName; h.Jacked = jacked || police; h.Where = pv.Position;
            h.ReportAt = now + (police ? 5000 : PursuitRules.TheftReportDelayMs(h.Jacked, rng.NextDouble()));
            h.Expires = h.ReportAt + 900000;
            hot[pv.Handle] = h;
            Log("THEFT " + h.Name + " jacked=" + h.Jacked + " reportIn=" + (h.ReportAt - now) / 1000 + "s");
        }

        private void HotReports(int now)
        {
            List<int> drop = null;
            foreach (KeyValuePair<int, HotCar> kv in hot)
            {
                HotCar h = kv.Value;
                if (now > h.Expires) { if (drop == null) drop = new List<int>(); drop.Add(kv.Key); continue; }
                if (h.Reported || now < h.ReportAt) continue;
                h.Reported = true;
                Radio("Vehicle theft reported: " + PursuitRules.ColorName(h.Color) + " " + h.Name + ", plate " + h.Plate.Trim() + ".");
                if (phase == Phase.Lost || phase == Phase.Search)
                {
                    // A car stolen inside the search area is the best lead they have.
                    Vehicle pv = Game.Player.Character.CurrentVehicle;
                    if (pv != null && pv.Handle == h.Handle) SetBoloVehicle(pv, true);
                    lkp = Blur(h.Where, 20f);
                    searchBonusMs += 30000;
                    RefocusUnits(now);
                }
            }
            if (drop != null) foreach (int k in drop) hot.Remove(k);
        }

        private bool InReportedStolenCar(Vehicle pv)
        {
            HotCar h;
            return pv != null && hot.TryGetValue(pv.Handle, out h) && h.Reported;
        }

        // Passers-by who recognise you (or see a gun, or a mask) may call 911. They give an area, not a GPS fix,
        // and a witness who gets hurt before the call never calls.
        private void Witnesses(Ped me, int now)
        {
            if (!witnessesOn || (phase != Phase.Lost && phase != Phase.Search)) { pending = null; return; }
            if (pending != null)
            {
                if (!Alive(pending.Witness)) { pending = null; Log("WITNESS silenced"); return; }
                if (now >= pending.At)
                {
                    stWitness++;
                    lkp = Blur(pending.Pos, 30f);
                    searchBonusMs += 30000;
                    RefocusUnits(now);
                    Radio("911 call: a witness reports the suspect near " + Street(pending.Pos) + ".");
                    pending = null;
                    witnessCooldown = now + 25000;
                }
                return;
            }
            if (now < witnessCooldown) return;

            Vehicle pv = me.CurrentVehicle;
            Entity target = pv != null ? (Entity)pv : me;
            float range = IsNight() ? 18f : 35f;
            bool armed = ArmedVisible(me), masked = pv == null && Masked(me);
            int n = 0;
            foreach (Ped c in World.GetNearbyPeds(me, range))
            {
                if (n >= 12) break;
                if (c == null || !c.Exists() || c.IsDead || !c.IsHuman || c.IsPlayer || IsCop(c) || ourPeds.Contains(c.Handle) || c.IsInCombat) continue;
                n++;
                float d = c.Position.DistanceTo(target.Position);
                if (AngleDeg(c.ForwardVector, target.Position - c.Position) > 70f) continue;
                if (!Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, c, target, 17)) continue;
                float chance = PursuitRules.WitnessCallChance(Identify(me, pv, d), armed, masked);
                if (chance <= 0f) continue;
                float look;
                civLook.TryGetValue(c.Handle, out look);
                look += .5f;
                civLook[c.Handle] = look;
                if (look < 2f) continue;
                civLook[c.Handle] = 0f;
                if (rng.NextDouble() < chance * 2f)
                {
                    pending = new Report();
                    pending.Witness = c; pending.Pos = me.Position; pending.At = now + PursuitRules.WitnessDelayMs(rng.NextDouble());
                    c.Task.UseMobilePhone(10000);
                    Log("WITNESS calling in " + (pending.At - now) / 1000 + "s");
                    break;
                }
            }
            if (civLook.Count > 200) civLook.Clear();
        }
    }
}
