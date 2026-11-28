using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace TacticalPursuit
{
    // The city watches too: security cameras, plate readers on patrol cars, a getaway car found abandoned,
    // a blood trail, a helicopter with a searchlight, and officers pulling over cars that look like yours.
    public sealed partial class PursuitScript
    {
        private static readonly string[] CameraModels =
        {
            "prop_cctv_cam_01a", "prop_cctv_cam_01b", "prop_cctv_cam_02a", "prop_cctv_cam_03a", "prop_cctv_cam_04a", "prop_cctv_cam_04b",
            "prop_cctv_cam_04c", "prop_cctv_cam_05a", "prop_cctv_cam_06a", "prop_cctv_cam_07a", "prop_cctv_pole_01a", "prop_cctv_pole_02",
            "prop_cctv_pole_03", "prop_cctv_pole_04", "p_cctv_s", "hei_prop_bank_cctv_01", "hei_prop_bank_cctv_02", "ch_prop_ch_cctv_cam_01a",
            "ch_prop_ch_cctv_cam_02a", "prop_battle_cctv_cam_01a", "prop_battle_cctv_cam_01b", "prop_cs_cctv", "prop_cctv_01_sm",
            "prop_cctv_01_sm_02", "prop_cctv_02_sm"
        };

        private sealed class Footage
        {
            public Vector3 Pos;
            public int At;
            public bool InVehicle, PlateRead;
            public int Model, Color, Class;
            public string Plate, Name;
            public int[] Outfit;
        }

        private sealed class Stop
        {
            public Unit U;
            public Vehicle Car;
            public Ped Driver;
            public int Step, Until;
        }

        private Model[] cameras;
        private bool cctvOn = true, alprOn = true, heliOn = true, stopsOn = true, bloodOn = true;
        private bool cameraSeeing;
        private Footage footage;
        private int nextCctv, cctvCooldown, alprCooldown, bloodCooldown, nextStopScan, abandonedFound;
        private Vehicle heli;
        private Ped heliPilot, heliSpotter;
        private int heliOrderAt;
        private Stop stop;
        private int stStops, stCctv, stAlpr, stBlood, stAbandoned;

        private void LoadSurveillanceConfig(ScriptSettings c)
        {
            cctvOn = c.GetValue("Surveillance", "SecurityCameras", true);
            alprOn = c.GetValue("Surveillance", "PlateReaders", true);
            heliOn = c.GetValue("Surveillance", "SearchHelicopter", true);
            stopsOn = c.GetValue("Surveillance", "LookAlikeStops", true);
            bloodOn = c.GetValue("Surveillance", "BloodTrail", true);
        }

        private void Surveillance(Ped me, int now)
        {
            bool hunt = phase == Phase.Lost || phase == Phase.Search;
            if (cctvOn) Cameras(me, now, hunt);
            if (alprOn) PlateReaders(me, now);
            if (hunt) { AbandonedCar(me, now); BloodLeads(now); }
            Helicopter(me, now);
            if (stop != null) StopUpdate(me, now);
        }

        // =================================================================== CCTV
        private void Cameras(Ped me, int now, bool hunt)
        {
            if (!hunt) { cameraSeeing = false; footage = null; return; }
            if (footage != null && now >= footage.At) DeliverFootage(now);
            if (now < nextCctv) return;
            nextCctv = now + 1000;
            if (cameras == null)
            {
                List<Model> ok = new List<Model>();
                foreach (string n in CameraModels) { Model m = new Model(n); if (m.IsInCdImage) ok.Add(m); }
                cameras = ok.ToArray();
            }
            Vehicle pv = me.CurrentVehicle;
            Entity target = pv != null ? (Entity)pv : me;
            cameraSeeing = false;
            foreach (Prop cam in World.GetNearbyProps(me.Position, 26f, cameras))
            {
                if (cam == null || !cam.Exists() || Function.Call<bool>(Hash.HAS_OBJECT_BEEN_BROKEN, cam, 0)) continue;
                if (!Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, cam, target, 17)) continue;
                cameraSeeing = true;
                if (footage != null || now < cctvCooldown) break;
                // Footage is reviewed later: whatever you look like right now is what they will get.
                footage = new Footage();
                footage.Pos = me.Position;
                footage.At = now + 20000 + rng.Next(20000);
                footage.InVehicle = pv != null;
                if (pv != null)
                {
                    footage.Model = pv.Model.Hash; footage.Color = PursuitRules.ColorGroup((int)pv.Mods.PrimaryColor);
                    footage.Class = (int)pv.ClassType; footage.Name = pv.LocalizedName; footage.Plate = pv.Mods.LicensePlate;
                    footage.PlateRead = cam.Position.DistanceTo(pv.Position) < 15f;
                    bolo.Handle = pv.Handle;
                }
                else footage.Outfit = Outfit(me);
                Log("CCTV recorded the suspect");
                break;
            }
        }

        private void DeliverFootage(int now)
        {
            Footage f = footage;
            footage = null;
            cctvCooldown = now + 30000;
            stCctv++;
            lkp = Blur(f.Pos, 10f);
            searchBonusMs += 30000;
            string what;
            if (f.InVehicle)
            {
                bolo.HasVehicle = true;
                bolo.Model = f.Model; bolo.Color = f.Color; bolo.Class = f.Class; bolo.VName = f.Name;
                if (f.PlateRead) { bolo.Plate = f.Plate; bolo.PlateKnown = true; }
                else if (bolo.Plate != f.Plate) { bolo.Plate = ""; bolo.PlateKnown = false; }
                what = ", vehicle: " + VehicleText();
            }
            else { bolo.Outfit = f.Outfit; what = ", outfit updated"; }
            stBolo++;
            RefocusUnits(now);
            Radio("~r~CCTV~s~: suspect filmed near " + Street(f.Pos) + what + ".");
        }

        // =================================================================== ALPR
        // Patrol cars read every plate around them, no officer attention needed.
        private void PlateReaders(Ped me, int now)
        {
            Vehicle pv = me.CurrentVehicle;
            if (pv == null || now < alprCooldown) return;
            string plate = pv.Mods.LicensePlate;
            bool flagged = InReportedStolenCar(pv) || (bolo.PlateKnown && bolo.Plate == plate && (phase != Phase.Idle || BoloActive(now)));
            if (!flagged || phase == Phase.Contact) return;
            foreach (Vehicle v in World.GetNearbyVehicles(pv.Position, 30f))
            {
                if (v == null || !v.Exists() || v.Handle == pv.Handle || v.ClassType != VehicleClass.Emergency) continue;
                Ped d = v.Driver;
                if (d == null || !d.Exists() || d.IsDead || !IsCop(d) || Ally(d, me)) continue;
                if (!Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, v, pv, 17)) continue;
                alprCooldown = now + 20000;
                stAlpr++;
                Radio("~r~Plate reader~s~: " + plate.Trim() + " flagged, detected by a patrol.");
                if (phase == Phase.Idle) StartFromRecognition(Math.Max(1, PursuitRules.StarsOnRecognition(peakStars)), "flagged plate detected");
                else Reacquire(me, "plate reader", now);
                return;
            }
        }

        // =================================================================== abandoned car
        private void AbandonedCar(Ped me, int now)
        {
            if (bolo.Handle == 0 || bolo.Handle == abandonedFound) return;
            Vehicle car = Entity.FromHandle(bolo.Handle) as Vehicle;
            if (car == null || !car.Exists() || me.IsInVehicle(car)) return;
            bool found = false;
            foreach (Ped c in World.GetNearbyPeds(car.Position, 25f))
            {
                if (c == null || !c.Exists() || c.IsDead || !IsCop(c) || Ally(c, me)) continue;
                if (Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, c, car, 17)) { found = true; break; }
            }
            if (!found) return;
            abandonedFound = bolo.Handle;
            stAbandoned++;
            lkp = car.Position;
            // The trail starts again at the door you got out of: the dog can work from the car.
            for (int i = trail.Count - 1; i > 0; i--)
                if (trail[i - 1].InVehicle && !trail[i].InVehicle && trail[i].Pos.DistanceTo(car.Position) < 20f) { trailMark = i; break; }
            lostOnFoot = true;
            searchBonusMs += 45000;
            PlanUnits();
            RefocusUnits(now);
            Radio("~o~Suspect's vehicle found abandoned~s~ at " + Street(car.Position) + ". Suspect on foot, K9 unit requested.");
        }

        // =================================================================== blood
        private void BloodLeads(int now)
        {
            if (!bloodOn || now < bloodCooldown || trail.Count == 0) return;
            foreach (Unit u in units)
            {
                foreach (Ped o in new[] { u.A, u.B })
                {
                    if (!Alive(o) || o.IsInVehicle()) continue;
                    for (int i = trail.Count - 1; i >= 0; i--)
                    {
                        Crumb c = trail[i];
                        if (!c.Blood || now - c.At > 180000) continue;
                        if (o.Position.DistanceTo(c.Pos) > 18f) continue;
                        // Follow the drops to where they stop.
                        int end = i;
                        while (end + 1 < trail.Count && trail[end + 1].Blood) end++;
                        lkp = trail[end].Pos;
                        bloodCooldown = now + 30000;
                        stBlood++;
                        RefocusUnits(now);
                        Radio("Blood on the ground, officers are following the trail.");
                        return;
                    }
                }
            }
        }

        private static bool Bleeding(Ped me)
        {
            int max = me.MaxHealth;
            if (max <= 100) return false;
            return (me.Health - 100f) / (max - 100f) < .35f;
        }

        private static void BloodDecal(Vector3 p)
        {
            float z;
            if (!World.GetGroundHeight(p, out z, GetGroundHeightMode.Normal)) z = p.Z - 1f;
            Function.Call(Hash.ADD_DECAL, 1010, p.X, p.Y, z, 0f, 0f, -1f, 0f, 1f, 0f, .35f, .35f, .25f, 0f, 0f, 1f, 180f, false, false, false);
        }

        // =================================================================== helicopter
        private void Helicopter(Ped me, int now)
        {
            bool want = heliOn && phase == Phase.Search && stars >= 3 && IsNight();
            if (heli != null && (!heli.Exists() || heli.IsDead || !Alive(heliPilot))) { ReleaseHeli(false); return; }
            if (!want) { if (heli != null) ReleaseHeli(true); return; }
            if (heli == null)
            {
                if (now < heliOrderAt) return;
                heliOrderAt = now + 15000;
                if (OtherPoliceHeli(me)) return;
                SpawnHeli(me);
                return;
            }
            if (now >= heliOrderAt) { CircleLkp(); heliOrderAt = now + 20000; }
        }

        private bool OtherPoliceHeli(Ped me)
        {
            foreach (Vehicle v in World.GetNearbyVehicles(me.Position, 900f))
            {
                if (v == null || !v.Exists() || v.ClassType != VehicleClass.Helicopters || (heli != null && v.Handle == heli.Handle)) continue;
                Ped d = v.Driver;
                if (d != null && d.Exists() && IsCop(d)) return true;
            }
            return false;
        }

        private void SpawnHeli(Ped me)
        {
            Model hm = new Model("polmav"), pm = new Model("s_m_y_cop_01");
            if (!hm.IsInCdImage || !hm.Request(1500) || !pm.Request(1000)) return;
            double a = rng.NextDouble() * Math.PI * 2.0;
            Vector3 pos = lkp + new Vector3((float)Math.Cos(a) * 380f, (float)Math.Sin(a) * 380f, 140f);
            if (pos.DistanceTo(me.Position) < 250f || Visible(pos)) return;
            heli = Vehicle.Create(hm, pos, 0f);
            hm.MarkAsNoLongerNeeded();
            if (heli == null) return;
            heli.IsPersistent = true;
            heli.IsEngineRunning = true;
            heli.HeliBladesSpeed = 1f;
            heliPilot = heli.CreatePedOnSeat(VehicleSeat.Driver, pm);
            heliSpotter = heli.CreatePedOnSeat(VehicleSeat.Passenger, pm);
            pm.MarkAsNoLongerNeeded();
            foreach (Ped p in new[] { heliPilot, heliSpotter })
            {
                if (p == null) continue;
                p.IsPersistent = true;
                p.BlockPermanentEvents = true;
                p.KeepTaskWhenMarkedAsNoLongerNeeded = true;
                ourPeds.Add(p.Handle);
            }
            if (!Alive(heliPilot)) { ReleaseHeli(false); return; }
            Function.Call(Hash.SET_VEHICLE_SEARCHLIGHT, heli, true, true);
            CircleLkp();
            Radio("Air 1 en route, searchlight on the area around " + Street(lkp) + ".");
            Log("HELI spawned");
        }

        private void CircleLkp()
        {
            if (heli == null || !Alive(heliPilot)) return;
            // Mission 9: circle the point; 70 m radius, 55 m above it.
            Function.Call(Hash.TASK_HELI_MISSION, heliPilot, heli, 0, 0, lkp.X, lkp.Y, lkp.Z, 9, 16f, 70f, -1f, 55, 40, -1f, 0);
            Function.Call(Hash.SET_VEHICLE_SEARCHLIGHT, heli, true, true);
        }

        private void ReleaseHeli(bool flyAway)
        {
            if (heli != null && heli.Exists())
            {
                if (flyAway && Alive(heliPilot))
                {
                    Vector3 far = heli.Position + new Vector3(0f, 2500f, 80f);
                    Function.Call(Hash.TASK_HELI_MISSION, heliPilot, heli, 0, 0, far.X, far.Y, far.Z, 4, 30f, 50f, -1f, 120, 80, -1f, 0);
                }
                Function.Call(Hash.SET_VEHICLE_SEARCHLIGHT, heli, false, false);
                heli.IsPersistent = false;
                heli.MarkAsNoLongerNeeded();
            }
            foreach (Ped p in new[] { heliPilot, heliSpotter })
            {
                if (p == null) continue;
                ourPeds.Remove(p.Handle);
                if (p.Exists()) { p.IsPersistent = false; p.MarkAsNoLongerNeeded(); }
            }
            heli = null; heliPilot = null; heliSpotter = null;
        }

        // =================================================================== look-alike stops
        // A patrol sees a car that fits the description (same colour and type) and pulls it over. Usually the wrong one.
        private void MaybeStopLookAlike(Unit u, Ped me, int now)
        {
            if (!stopsOn || stop != null || !bolo.HasVehicle || now < nextStopScan || !Exists(u.Car) || !Alive(u.A)) return;
            nextStopScan = now + 2000;
            Vehicle mine = me.CurrentVehicle;
            foreach (Vehicle v in World.GetNearbyVehicles(u.Car.Position, 35f))
            {
                if (v == null || !v.Exists() || v.Handle == u.Car.Handle || (mine != null && v.Handle == mine.Handle) || v.IsPersistent) continue;
                if (PursuitRules.ColorGroup((int)v.Mods.PrimaryColor) != bolo.Color || (int)v.ClassType != bolo.Class) continue;
                Ped d = v.Driver;
                if (d == null || !d.Exists() || d.IsDead || d.IsPlayer || d.IsPersistent || IsCop(d)) continue;
                stop = new Stop();
                stop.U = u; stop.Car = v; stop.Driver = d; stop.Until = now + 45000;
                v.IsPersistent = true;
                d.IsPersistent = true;
                d.BlockPermanentEvents = true;
                Function.Call(Hash.SET_VEHICLE_SIREN, u.Car, true);
                Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, u.Car, false);
                Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, d, v, 27, 25000);
                u.A.Task.DriveTo(u.Car, v.GetOffsetPosition(new Vector3(0f, -9f, 0f)), 5f, VehicleDrivingFlags.DrivingModeAvoidVehicles, 12f);
                u.State = UnitState.TrafficStop;
                u.StateAt = now;
                stStops++;
                Log("STOP look-alike " + v.LocalizedName);
                return;
            }
        }

        private void StopUpdate(Ped me, int now)
        {
            Stop s = stop;
            Unit u = s.U;
            bool gone = !Exists(s.Car) || !Alive(s.Driver) || !Exists(u.Car) || !Alive(u.A) || u.State != UnitState.TrafficStop;
            if (gone || now >= s.Until || phase == Phase.Contact) { EndStop(now); return; }
            if (s.Step == 0 && u.Car.Position.DistanceTo(s.Car.Position) < 14f && u.Car.Speed < 2f)
            {
                Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, u.Car, true);
                Ped walker = Alive(u.B) ? u.B : u.A;
                walker.Task.LeaveVehicle(u.Car, true);
                s.Step = 1;
                s.Until = now + 30000;
            }
            else if (s.Step == 1)
            {
                Ped walker = Alive(u.B) ? u.B : u.A;
                if (!walker.IsInVehicle())
                {
                    walker.Task.FollowNavMeshTo(s.Car.GetOffsetPosition(new Vector3(-1.4f, .4f, 0f)), PedMoveBlendRatio.Walk, 15000, .8f, NavFlags, AnyHeading);
                    s.Step = 2;
                    s.Until = now + 22000;
                }
            }
            else if (s.Step == 2 && now >= s.Until - 8000)
            {
                Radio("Look-alike vehicle checked: not the suspect.");
                s.Step = 3;
            }
        }

        private void EndStop(int now)
        {
            Stop s = stop;
            stop = null;
            if (Exists(s.Car)) { s.Car.IsPersistent = false; s.Car.MarkAsNoLongerNeeded(); }
            if (Alive(s.Driver))
            {
                s.Driver.BlockPermanentEvents = false;
                s.Driver.Task.CruiseWithVehicle(s.Car, 12f, VehicleDrivingFlags.DrivingModeStopForVehicles);
                s.Driver.KeepTaskWhenMarkedAsNoLongerNeeded = true;
                s.Driver.IsPersistent = false;
                s.Driver.MarkAsNoLongerNeeded();
            }
            Unit u = s.U;
            if (Exists(u.Car)) Function.Call(Hash.SET_VEHICLE_SIREN, u.Car, false);
            if (u.State == UnitState.TrafficStop) Return(u, now);
        }

        private void EndSurveillance()
        {
            footage = null;
            cameraSeeing = false;
            if (stop != null) EndStop(Game.GameTime);
            ReleaseHeli(true);
        }
    }
}
