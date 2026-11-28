using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace TacticalPursuit
{
    public enum UnitKind { Patrol, Roadblock, K9 }

    public enum UnitState { Driving, Sweeping, Checking, Returning, Holding, Tracking, Engaging, Withdrawing, TrafficStop }

    // Search units the mod spawns and drives itself. The game's own police keep searching around
    // the last known position; these do the methodical work: sectors, alleys, roadblocks, dog.
    public sealed partial class PursuitScript
    {
        private sealed class Unit
        {
            public UnitKind Kind;
            public UnitState State;
            public Vehicle Car;
            public Ped A, B, Dog, CheckOfficer;
            public Prop Spikes;
            public Vector3 Target, Anchor, Facing, SpikePos;
            public readonly List<Vector3> Wps = new List<Vector3>();
            public int IdxA, IdxB, EndA, EndB, GoA = -1, GoB = -1, PauseA, PauseB, LegA, LegB;
            public int Until, StateAt, TrailIdx, IssuedIdx = -1, NextOrder, CheckAt;
            public bool HandlerFollowing, SpikesHit, Cruising;
        }

        private static readonly string[] CityCars = { "police", "police2", "police3" };
        private const GetSafePositionFlags AlleyFlags = (GetSafePositionFlags)12; // not inside, not in water: alleys and yards allowed
        private const FollowNavMeshFlags NavFlags = (FollowNavMeshFlags)0;
        private const float AnyHeading = 40000f;
        private const int FullAuto = unchecked((int)0xC6EE6B4C);

        private readonly List<Unit> units = new List<Unit>();
        private readonly List<UnitKind> spawnQueue = new List<UnitKind>();
        private readonly HashSet<int> ourPeds = new HashSet<int>();
        private readonly Dictionary<int, int> cleared = new Dictionary<int, int>();
        private int nextSpawnAt, spawnFails;

        private static bool Alive(Ped p) { return p != null && p.Exists() && !p.IsDead; }

        private static bool Exists(Entity e) { return e != null && e.Exists(); }

        // =================================================================== planning
        private int Want(UnitKind k)
        {
            switch (k)
            {
                case UnitKind.Patrol: return Math.Min(PursuitRules.Patrols(stars), maxPatrols);
                case UnitKind.Roadblock: return roadblocksOn ? Math.Min(PursuitRules.Roadblocks(stars), maxRoadblocks) : 0;
                default: return dogsOn ? Math.Min(PursuitRules.Dogs(stars, lostOnFoot), maxDogs) : 0;
            }
        }

        private void PlanUnits()
        {
            if (phase != Phase.Search) return;
            foreach (UnitKind k in new[] { UnitKind.Roadblock, UnitKind.Patrol, UnitKind.K9 })
            {
                int have = 0;
                foreach (Unit u in units) if (u.Kind == k && u.State != UnitState.Withdrawing) have++;
                foreach (UnitKind q in spawnQueue) if (q == k) have++;
                for (int n = have; n < Want(k); n++) spawnQueue.Add(k);
            }
        }

        private void UpdateUnits(Ped me, int now)
        {
            if (phase == Phase.Search && spawnQueue.Count > 0 && now >= nextSpawnAt)
            {
                nextSpawnAt = now + 700;
                if (SpawnUnit(spawnQueue[0], me, now)) { spawnQueue.RemoveAt(0); spawnFails = 0; }
                else if (++spawnFails >= 6) { spawnQueue.RemoveAt(0); spawnFails = 0; }
            }
            for (int k = units.Count - 1; k >= 0; k--)
            {
                Unit u = units[k];
                try
                {
                    if (!UpdateUnit(u, me, now)) { ReleaseUnit(u); units.RemoveAt(k); }
                }
                catch (Exception ex) { Log("UNIT_ERROR " + u.Kind + " " + u.State + " " + ex.Message); ReleaseUnit(u); units.RemoveAt(k); }
            }
        }

        // =================================================================== spawning
        private bool SpawnUnit(UnitKind kind, Ped me, int now)
        {
            bool county = lkp.Y > 1000f; // Blaine County is sheriff territory
            Vector3 pos; float h;
            if (kind == UnitKind.Roadblock ? !RoadblockSpot(me, out pos, out h) : !HiddenRoadPoint(me, out pos, out h)) return false;

            string carModel = kind == UnitKind.K9 ? (county ? "sheriff2" : "police3")
                : (county ? (rng.Next(2) == 0 ? "sheriff" : "sheriff2") : CityCars[rng.Next(CityCars.Length)]);
            Model cm = new Model(carModel);
            if (!cm.IsInCdImage || !cm.Request(1000)) return false;
            Vehicle car = Vehicle.Create(cm, pos, kind == UnitKind.Roadblock ? h + 90f : h);
            cm.MarkAsNoLongerNeeded();
            if (car == null) return false;
            car.IsPersistent = true;

            Unit u = new Unit();
            u.Kind = kind; u.Car = car; u.Anchor = pos;
            string ma = county ? "s_m_y_sheriff_01" : "s_m_y_cop_01";
            string mb = rng.NextDouble() < .3 ? (county ? "s_f_y_sheriff_01" : "s_f_y_cop_01") : ma;
            bool heavy = stars >= 4;

            if (kind == UnitKind.Roadblock)
            {
                u.A = Officer(ma, car.GetOffsetPosition(new Vector3(-1.3f, -2.4f, 0f)), h, heavy);
                u.B = Officer(mb, car.GetOffsetPosition(new Vector3(1.3f, -2.4f, 0f)), h, false);
                Function.Call(Hash.SET_VEHICLE_SIREN, car, true);
                Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, car, true);
                Vector3 rf = RoadForward(h);
                if (Vector3.Dot(rf, lkp - pos) < 0f) rf = -rf;
                u.Facing = rf;
                if (spikesOn && PursuitRules.SpikeStrips(stars)) PlaceSpikes(u, pos + rf * 12f, h);
                AimRoadblock(u);
                u.State = UnitState.Holding;
            }
            else
            {
                u.A = SeatOfficer(car, VehicleSeat.Driver, ma, heavy && kind == UnitKind.Patrol);
                if (kind == UnitKind.K9) u.Dog = SeatDog(car);
                else u.B = SeatOfficer(car, VehicleSeat.Passenger, mb, false);
                Drive(u, kind == UnitKind.K9 ? TrailStart() : NewSectorTarget(now), now);
            }
            if (!Alive(u.A)) { ReleaseUnit(u); if (Exists(car)) car.Delete(); return false; }
            units.Add(u);
            Log("UNIT " + kind + " " + carModel + " at " + Street(pos));
            return true;
        }

        private Ped Officer(string model, Vector3 pos, float heading, bool heavy)
        {
            Model m = new Model(model);
            if (!m.IsInCdImage || !m.Request(1000)) return null;
            Ped p = Ped.Create(m, pos, heading);
            m.MarkAsNoLongerNeeded();
            Arm(p, heavy);
            return p;
        }

        private Ped SeatOfficer(Vehicle car, VehicleSeat seat, string model, bool heavy)
        {
            Model m = new Model(model);
            if (!m.IsInCdImage || !m.Request(1000)) return null;
            Ped p = car.CreatePedOnSeat(seat, m);
            m.MarkAsNoLongerNeeded();
            Arm(p, heavy);
            return p;
        }

        private Ped SeatDog(Vehicle car)
        {
            Model m = new Model(PedHash.Shepherd);
            if (!m.Request(1000)) return null;
            Ped d = car.CreatePedOnSeat(VehicleSeat.Passenger, m);
            m.MarkAsNoLongerNeeded();
            Tame(d);
            return d;
        }

        private Ped DogBeside(Vehicle car)
        {
            Model m = new Model(PedHash.Shepherd);
            if (!m.Request(1000)) return null;
            Ped d = Ped.Create(m, car.GetOffsetPosition(new Vector3(-1.6f, -1f, 0f)), car.Heading);
            m.MarkAsNoLongerNeeded();
            Tame(d);
            return d;
        }

        private void Tame(Ped d)
        {
            if (d == null) return;
            d.IsPersistent = true;
            d.BlockPermanentEvents = true;
            d.KeepTaskWhenMarkedAsNoLongerNeeded = true;
            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, d, new Model("COP").Hash);
            ourPeds.Add(d.Handle);
        }

        // Duty pistol with a weapon light (carbine from 4 stars): the beam shows when they sweep at night.
        private void Arm(Ped p, bool heavy)
        {
            if (p == null) return;
            p.IsPersistent = true;
            p.BlockPermanentEvents = true;
            p.KeepTaskWhenMarkedAsNoLongerNeeded = true;
            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, p, new Model("COP").Hash);
            p.Accuracy = 25;
            p.Armor = 40;
            Weapon w = p.Weapons.Give(heavy ? WeaponHash.CarbineRifle : WeaponHash.Pistol, 300, true, true);
            if (w != null)
            {
                WeaponComponent light = w.Components[heavy ? WeaponComponentHash.AtArFlsh : WeaponComponentHash.AtPiFlsh];
                if (light != null) light.Active = true;
            }
            ourPeds.Add(p.Handle);
        }

        private static Vector3 RoadForward(float heading)
        {
            double r = heading * Math.PI / 180.0;
            return new Vector3((float)-Math.Sin(r), (float)Math.Cos(r), 0f);
        }

        private bool Visible(Vector3 p) { return Function.Call<bool>(Hash.IS_SPHERE_VISIBLE, p.X, p.Y, p.Z, 6f); }

        private float SuspectSpeed() { return PursuitRules.EstimatedSpeed(!lostOnFoot, lostSpeed); }

        private bool HiddenRoadPoint(Ped me, out Vector3 pos, out float heading)
        {
            float t = (Game.GameTime - lostAt) / 1000f;
            for (int k = 0; k < 10; k++)
            {
                double a = rng.NextDouble() * Math.PI * 2.0;
                float d = PursuitRules.SearchRadius(t, SuspectSpeed()) + 60f + 80f * (float)rng.NextDouble();
                Vector3 c = lkp + new Vector3((float)Math.Cos(a) * d, (float)Math.Sin(a) * d, 0f);
                float h;
                Vector3 p = World.GetNextPositionOnStreetWithHeading(c, out h, true);
                if (p == Vector3.Zero || p.DistanceTo(me.Position) < 110f || Visible(p)) continue;
                pos = p; heading = h;
                return true;
            }
            pos = Vector3.Zero; heading = 0f;
            return false;
        }

        // Roadblocks go on the perimeter ring, first ahead of the escape direction, then on the flanks.
        private bool RoadblockSpot(Ped me, out Vector3 pos, out float heading)
        {
            int index = 0;
            foreach (Unit u in units) if (u.Kind == UnitKind.Roadblock) index++;
            double[] offsets = { 0, 50, -50, 180, 100, -100 };
            bool hasDir = lostDir.X * lostDir.X + lostDir.Y * lostDir.Y > .01f;
            double baseA = hasDir ? Math.Atan2(lostDir.Y, lostDir.X) : rng.NextDouble() * Math.PI * 2.0;
            float r = PursuitRules.PerimeterRadius(SuspectSpeed());
            for (int k = 0; k < 5; k++)
            {
                double a = baseA + (offsets[index % offsets.Length] + (rng.NextDouble() - .5) * 24.0 * k) * Math.PI / 180.0;
                Vector3 c = lkp + new Vector3((float)Math.Cos(a) * r, (float)Math.Sin(a) * r, 0f);
                float h;
                Vector3 p = World.GetNextPositionOnStreetWithHeading(c, out h, true);
                if (p == Vector3.Zero || p.DistanceTo(c) > 120f || p.DistanceTo(me.Position) < 90f || Visible(p)) continue;
                bool crowded = false;
                foreach (Unit u in units) if (u.Kind == UnitKind.Roadblock && u.Anchor.DistanceTo(p) < 60f) crowded = true;
                if (crowded) continue;
                pos = p; heading = h;
                return true;
            }
            pos = Vector3.Zero; heading = 0f;
            return false;
        }

        private void PlaceSpikes(Unit u, Vector3 p, float roadHeading)
        {
            Model m = new Model("p_ld_stinger_s");
            if (!m.IsInCdImage || !m.Request(1000)) return;
            Prop s = Prop.Create(m, p, false, true);
            m.MarkAsNoLongerNeeded();
            if (s == null) return;
            s.Heading = roadHeading; // long side across the lane
            s.IsPersistent = true;
            u.Spikes = s;
            u.SpikePos = p;
        }

        private void AimRoadblock(Unit u)
        {
            Vector3 aim = u.Anchor + u.Facing * 30f + new Vector3(0f, 0f, .8f);
            foreach (Ped o in new[] { u.A, u.B })
            {
                if (!Alive(o)) continue;
                o.BlockPermanentEvents = true;
                o.Task.AimGunAtPosition(aim, -1, false, false);
            }
        }

        private Vector3 NewSectorTarget(int now)
        {
            float t = Math.Max(0f, (now - lostAt) / 1000f);
            float x, y;
            PursuitRules.SectorPoint(lkp.X, lkp.Y, lostDir.X, lostDir.Y, PursuitRules.SearchRadius(t, SuspectSpeed()),
                rng.NextDouble(), rng.NextDouble(), rng.NextDouble(), out x, out y);
            Vector3 c = new Vector3(x, y, lkp.Z);
            float h;
            Vector3 road = World.GetNextPositionOnStreetWithHeading(c, out h, false);
            return road != Vector3.Zero ? road : c;
        }

        // =================================================================== behaviour
        private bool UpdateUnit(Unit u, Ped me, int now)
        {
            bool aOk = Alive(u.A), bOk = Alive(u.B);
            if (!aOk && !bOk && !Alive(u.Dog)) return false;
            if (u.Spikes != null) SpikeCheck(u, me, now);

            switch (u.State)
            {
                case UnitState.Driving:
                    if (!Exists(u.Car) || !aOk || !u.A.IsInVehicle(u.Car)) { Arrive(u, now); break; }
                    float d = u.Car.Position.DistanceTo(u.Target);
                    if (now - u.StateAt > 60000 && !u.Car.IsOnScreen && u.Car.Position.DistanceTo(me.Position) > 80f)
                    {
                        u.Car.Position = u.Target; // stuck out of sight: rerouted
                        d = 0f;
                    }
                    if (d < 25f || now >= u.Until) Arrive(u, now);
                    else if (u.Kind == UnitKind.Patrol) MaybeStopLookAlike(u, me, now);
                    break;

                case UnitState.TrafficStop:
                    if (stop == null || stop.U != u) Return(u, now);
                    break;

                case UnitState.Sweeping:
                    bool doneA = SweepOfficer(u, u.A, ref u.IdxA, u.EndA, ref u.GoA, ref u.PauseA, ref u.LegA, now);
                    bool doneB = SweepOfficer(u, u.B, ref u.IdxB, u.EndB, ref u.GoB, ref u.PauseB, ref u.LegB, now);
                    if ((doneA && doneB) || now >= u.Until) Return(u, now);
                    break;

                case UnitState.Checking: Check(u, me, now); break;

                case UnitState.Returning:
                    bool inA = !aOk || u.A.IsInVehicle(u.Car), inB = !bOk || u.B.IsInVehicle(u.Car);
                    if (!Exists(u.Car)) return false;
                    if ((inA && inB) || now >= u.Until)
                    {
                        if (aOk && !u.A.IsInVehicle(u.Car)) u.A.Task.WarpIntoVehicle(u.Car, VehicleSeat.Driver);
                        Drive(u, NewSectorTarget(now), now);
                    }
                    break;

                case UnitState.Holding:
                    if (now >= u.NextOrder) { AimRoadblock(u); u.NextOrder = now + 20000; }
                    break;

                case UnitState.Tracking: Track(u, me, now); break;

                case UnitState.Engaging:
                    if (phase != Phase.Contact) Disengage(u, now);
                    break;

                case UnitState.Withdrawing:
                    if (!Exists(u.Car)) return false;
                    float dme = u.Car.Position.DistanceTo(me.Position);
                    if (now >= u.Until || (!u.Car.IsOnScreen && dme > 150f)) return false;
                    if (!u.Cruising && aOk && u.A.IsInVehicle(u.Car) && (!bOk || u.B.IsInVehicle(u.Car)))
                    {
                        Function.Call(Hash.SET_VEHICLE_SIREN, u.Car, false);
                        u.A.Task.CruiseWithVehicle(u.Car, 14f, VehicleDrivingFlags.DrivingModeStopForVehicles);
                        u.Cruising = true;
                    }
                    break;
            }
            return true;
        }

        private void Drive(Unit u, Vector3 target, int now)
        {
            u.Target = target;
            u.State = UnitState.Driving;
            u.StateAt = now;
            u.Until = now + 75000;
            if (Alive(u.A) && Exists(u.Car) && u.A.IsInVehicle(u.Car))
                u.A.Task.DriveTo(u.Car, target, 12f, VehicleDrivingFlags.DrivingModeAvoidVehicles, 16f);
        }

        private void Arrive(Unit u, int now)
        {
            Vector3 center = Exists(u.Car) ? u.Car.Position : u.Target;
            if (u.Kind == UnitKind.K9)
            {
                if (Alive(u.A) && u.A.IsInVehicle()) u.A.Task.LeaveVehicle(u.Car, true);
                if (Alive(u.Dog) && u.Dog.IsInVehicle()) u.Dog.Task.LeaveVehicle(u.Car, false);
                else if (!Alive(u.Dog) && Exists(u.Car)) u.Dog = DogBeside(u.Car);
                u.TrailIdx = Math.Max(0, trailMark);
                u.IssuedIdx = -1;
                u.HandlerFollowing = false;
                u.State = UnitState.Tracking;
                u.StateAt = now;
                u.Until = now + 180000;
                Radio("K9 unit on scene, the dog picks up the trail.");
                return;
            }
            foreach (Ped o in new[] { u.A, u.B })
                if (Alive(o) && o.IsInVehicle()) o.Task.LeaveVehicle(u.Car, true);
            StartSweep(u, center, now);
        }

        private void StartSweep(Unit u, Vector3 center, int now)
        {
            u.Wps.Clear();
            for (int k = 0; k < 4; k++)
            {
                float x, y;
                PursuitRules.SectorPoint(center.X, center.Y, 0f, 0f, 40f, rng.NextDouble(), rng.NextDouble(), rng.NextDouble(), out x, out y);
                Vector3 p = new Vector3(x, y, center.Z), q;
                if (World.GetSafePositionForPed(p, out q, AlleyFlags)) p = q;
                u.Wps.Add(p);
            }
            bool two = Alive(u.B);
            u.IdxA = 0; u.EndA = two ? 2 : 4;
            u.IdxB = 2; u.EndB = two ? 4 : 2;
            u.GoA = u.GoB = -1; u.PauseA = u.PauseB = 0;
            u.State = UnitState.Sweeping;
            u.StateAt = now;
            u.Until = now + 75000;
        }

        // Walk from point to point weapon up (flashlight beam ahead), stop at each and check the corners.
        private bool SweepOfficer(Unit u, Ped o, ref int idx, int end, ref int issued, ref int pause, ref int leg, int now)
        {
            if (!Alive(o)) return true;
            if (o.IsInVehicle())
            {
                if (now - u.StateAt > 6000 && Exists(u.Car)) o.Task.LeaveVehicle(u.Car, true);
                return false;
            }
            if (idx >= end) return true;
            if (now < pause) return false;
            Vector3 wp = u.Wps[idx];
            if (issued != idx) { GoAiming(o, wp); issued = idx; leg = now + 18000; }
            if (o.Position.DistanceTo(wp) < 2.5f || now > leg)
            {
                Vector3 look = wp + new Vector3((float)(rng.NextDouble() - .5) * 16f, (float)(rng.NextDouble() - .5) * 16f, .6f);
                o.Task.AimGunAtPosition(look, 2200, false, false);
                pause = now + 2300;
                idx++;
            }
            return false;
        }

        private static void GoAiming(Ped o, Vector3 wp)
        {
            Vector3 dir = wp - o.Position;
            dir.Z = 0f;
            if (dir.Length() > .1f) dir.Normalize();
            Vector3 aim = wp + dir * 4f + new Vector3(0f, 0f, .6f);
            Function.Call(Hash.TASK_GO_TO_COORD_WHILE_AIMING_AT_COORD, o, wp.X, wp.Y, wp.Z, aim.X, aim.Y, aim.Z, 1f, false, 1.5f, 0f, true, 0, false, FullAuto);
        }

        private void Return(Unit u, int now)
        {
            if (!Exists(u.Car)) { u.State = UnitState.Withdrawing; u.Until = now; return; }
            if (Alive(u.A) && !u.A.IsInVehicle()) u.A.Task.EnterVehicle(u.Car, VehicleSeat.Driver, 20000, 1f, EnterVehicleFlags.None);
            if (Alive(u.B) && !u.B.IsInVehicle()) u.B.Task.EnterVehicle(u.Car, VehicleSeat.Passenger, 20000, 1f, EnterVehicleFlags.None);
            if (Alive(u.Dog) && !u.Dog.IsInVehicle()) u.Dog.Task.EnterVehicle(u.Car, VehicleSeat.LeftRear, 20000, 2f, EnterVehicleFlags.None);
            u.State = UnitState.Returning;
            u.StateAt = now;
            u.Until = now + 22000;
        }

        // An officer who notices someone but cannot tell walks up for a closer look.
        private void ConsiderCheck(Ped cop, Ped me, float dist, int now)
        {
            if (!ourPeds.Contains(cop.Handle) || dist > 25f || !cop.IsOnFoot) return;
            int until;
            if (cleared.TryGetValue(cop.Handle, out until) && until > now) return;
            Unit u = UnitOf(cop);
            if (u == null || u.State != UnitState.Sweeping) return;
            u.State = UnitState.Checking;
            u.CheckOfficer = cop;
            u.CheckAt = now;
            u.NextOrder = 0;
        }

        private void Check(Unit u, Ped me, int now)
        {
            Ped o = u.CheckOfficer;
            if (!Alive(o) || now - u.CheckAt > 25000) { ResumeSweep(u, now); return; }
            Vehicle pv = me.CurrentVehicle;
            Entity target = pv != null ? (Entity)pv : me;
            float d = o.Position.DistanceTo(target.Position);
            if (d <= 6f)
            {
                stChecks++;
                if (Identify(me, pv, d)) { Reacquire(me, "identity check", now); return; }
                cleared[o.Handle] = now + 90000;
                Notification.PostTicker("An officer stares at you... then moves on.", false, false);
                ResumeSweep(u, now);
                return;
            }
            if (now >= u.NextOrder)
            {
                o.Task.FollowNavMeshTo(target.Position, PedMoveBlendRatio.Walk, 20000, 3f, NavFlags, AnyHeading);
                u.NextOrder = now + 3000;
            }
        }

        private void ResumeSweep(Unit u, int now)
        {
            u.State = UnitState.Sweeping;
            u.GoA = u.GoB = -1;
            u.CheckOfficer = null;
            if (u.Until < now + 15000) u.Until = now + 15000;
        }

        private Unit UnitOf(Ped p)
        {
            foreach (Unit u in units)
                if ((u.A != null && u.A.Handle == p.Handle) || (u.B != null && u.B.Handle == p.Handle)) return u;
            return null;
        }

        // =================================================================== K9
        private void Track(Unit u, Ped me, int now)
        {
            Ped dog = u.Dog;
            if (!Alive(dog) || trail.Count == 0) { LoseTrail(u, null, now); return; }
            bool rain = World.RainLevel > .25f;
            Crumb newest = trail[trail.Count - 1];
            float dd = dog.Position.DistanceTo(me.Position);
            if (PursuitRules.DogSmells(dd, !me.IsInVehicle(), now - newest.At, rain))
            {
                stK9Finds++;
                dog.Task.StartScenarioInPlace("WORLD_DOG_BARKING_SHEPHERD", 0, true);
                Reacquire(me, "the dog picked up your scent", now);
                return;
            }
            if (u.TrailIdx >= trail.Count) u.TrailIdx = trail.Count - 1;
            while (u.TrailIdx < trail.Count - 1 && dog.Position.DistanceTo(trail[u.TrailIdx].Pos) < 3f) u.TrailIdx++;
            Crumb c = trail[u.TrailIdx];
            if (now - c.At > PursuitRules.TrailLifetimeMs(rain) * (c.Blood ? 2 : 1)) { LoseTrail(u, "the trail is too old, the dog loses it.", now); return; }
            if (c.InVehicle) { LoseTrail(u, "the dog loses the trail: the suspect got into a vehicle near " + Street(c.Pos) + ".", now); return; }
            if (c.Swim) { LoseTrail(u, "trail lost in the water.", now); return; }
            if (u.IssuedIdx != u.TrailIdx || now >= u.NextOrder)
            {
                dog.Task.FollowNavMeshTo(c.Pos, PedMoveBlendRatio.Run, 20000, 1.5f, NavFlags, AnyHeading);
                u.IssuedIdx = u.TrailIdx;
                u.NextOrder = now + 4000;
            }
            if (Alive(u.A) && !u.HandlerFollowing && !u.A.IsInVehicle())
            {
                u.A.Task.FollowToOffsetFromEntity(dog, new Vector3(0f, -2.5f, 0f), 2.5f, -1, 1.5f, true);
                u.HandlerFollowing = true;
            }
            if (now >= u.Until) LoseTrail(u, null, now);
        }

        private void LoseTrail(Unit u, string msg, int now)
        {
            if (msg != null) Radio(msg);
            if (Alive(u.Dog))
            {
                if (Alive(u.A)) u.Dog.Task.FollowToOffsetFromEntity(u.A, new Vector3(.8f, -1f, 0f), 2f, -1, 1f, true);
                else u.Dog.Task.StartScenarioInPlace("WORLD_DOG_SITTING_SHEPHERD", 0, true);
            }
            Vector3 center = Alive(u.Dog) ? u.Dog.Position : (Alive(u.A) ? u.A.Position : lkp);
            StartSweep(u, center, now);
        }

        // =================================================================== spikes
        private void SpikeCheck(Unit u, Ped me, int now)
        {
            Vehicle pv = me.CurrentVehicle;
            if (pv == null || u.SpikesHit || !Exists(u.Spikes)) return;
            if (pv.Position.DistanceTo2D(u.SpikePos) < 2.6f && pv.Speed > 3f)
            {
                foreach (int w in new[] { 0, 1, 4, 5 }) Function.Call(Hash.SET_VEHICLE_TYRE_BURST, pv, w, false, 1000f);
                u.SpikesHit = true;
                stSpikes++;
                Radio("Spike strip! The suspect's tyres are burst.");
                if (phase != Phase.Contact && phase != Phase.Idle) Reacquire(me, "drove over the spike strip", now);
            }
        }

        // =================================================================== orders from the brain
        private void EngageUnits(Ped me)
        {
            foreach (Unit u in units)
            {
                if (u.State == UnitState.Withdrawing) continue;
                if (u.Kind == UnitKind.Roadblock && u.Anchor.DistanceTo(me.Position) > 120f) continue;
                u.State = UnitState.Engaging;
                foreach (Ped o in new[] { u.A, u.B })
                {
                    if (!Alive(o)) continue;
                    o.BlockPermanentEvents = false;
                    if (o.IsInVehicle() && Exists(u.Car) && u.Car.Driver == o) o.Task.VehicleChase(me);
                    else if (stars <= 1) o.Task.Arrest(me);
                    else o.Task.Combat(me, (TaskCombatFlags)0, (TaskThreatResponseFlags)0);
                }
                if (Alive(u.Dog))
                {
                    if (stars >= 2) { u.Dog.BlockPermanentEvents = false; u.Dog.Task.Combat(me, (TaskCombatFlags)0, (TaskThreatResponseFlags)0); }
                    else if (Alive(u.A)) u.Dog.Task.FollowToOffsetFromEntity(u.A, new Vector3(.8f, -1f, 0f), 2f, -1, 1f, true);
                }
            }
        }

        private void Disengage(Unit u, int now)
        {
            foreach (Ped o in new[] { u.A, u.B, u.Dog }) if (Alive(o)) { o.BlockPermanentEvents = true; o.Task.ClearAll(); }
            switch (u.Kind)
            {
                case UnitKind.Roadblock:
                    AimRoadblock(u);
                    u.State = UnitState.Holding;
                    break;
                case UnitKind.K9:
                    if (lostOnFoot && Alive(u.Dog))
                    {
                        u.TrailIdx = Math.Max(0, trailMark); u.IssuedIdx = -1; u.HandlerFollowing = false;
                        u.State = UnitState.Tracking; u.StateAt = now; u.Until = now + 180000;
                    }
                    else LoseTrail(u, null, now);
                    break;
                default:
                    if (Alive(u.A) && u.A.IsInVehicle()) Drive(u, NewSectorTarget(now), now);
                    else Return(u, now);
                    break;
            }
        }

        private void DisengageUnits(int now)
        {
            foreach (Unit u in units) if (u.State == UnitState.Engaging) Disengage(u, now);
        }

        // New lead (witness, noise): patrols move their search to the new area.
        private void RefocusUnits(int now)
        {
            foreach (Unit u in units)
            {
                if (u.Kind != UnitKind.Patrol) continue;
                if (u.State == UnitState.Driving) Drive(u, NewSectorTarget(now), now);
                else if (u.State == UnitState.Sweeping) Return(u, now);
            }
        }

        private void WithdrawUnits(bool hard)
        {
            spawnQueue.Clear();
            int now = Game.GameTime;
            for (int k = units.Count - 1; k >= 0; k--)
            {
                Unit u = units[k];
                if (hard) { DeleteUnit(u); units.RemoveAt(k); continue; }
                if (u.State == UnitState.Withdrawing) continue;
                if (Exists(u.Spikes)) { u.Spikes.Delete(); u.Spikes = null; }
                u.State = UnitState.Withdrawing;
                u.Until = now + 30000;
                u.Cruising = false;
                if (!Exists(u.Car)) continue;
                if (Alive(u.A)) { u.A.BlockPermanentEvents = true; u.A.Task.ClearAll(); u.A.Task.EnterVehicle(u.Car, VehicleSeat.Driver, 20000, 1f, EnterVehicleFlags.None); }
                if (Alive(u.B)) { u.B.BlockPermanentEvents = true; u.B.Task.ClearAll(); u.B.Task.EnterVehicle(u.Car, VehicleSeat.Passenger, 20000, 1f, EnterVehicleFlags.None); }
                if (Alive(u.Dog)) { u.Dog.Task.ClearAll(); u.Dog.Task.EnterVehicle(u.Car, VehicleSeat.LeftRear, 20000, 2f, EnterVehicleFlags.None); }
            }
        }

        private void ReleaseUnit(Unit u)
        {
            if (Exists(u.Spikes)) u.Spikes.Delete();
            foreach (Ped p in new[] { u.A, u.B, u.Dog })
            {
                if (p == null) continue;
                ourPeds.Remove(p.Handle);
                if (!p.Exists()) continue;
                p.BlockPermanentEvents = false;
                p.KeepTaskWhenMarkedAsNoLongerNeeded = true;
                p.IsPersistent = false;
                p.MarkAsNoLongerNeeded();
            }
            if (Exists(u.Car))
            {
                Function.Call(Hash.SET_VEHICLE_SIREN, u.Car, false);
                u.Car.IsPersistent = false;
                u.Car.MarkAsNoLongerNeeded();
            }
        }

        // Script stopping: remove what nobody is looking at, release the rest.
        private void DeleteUnit(Unit u)
        {
            bool seen = (Exists(u.Car) && u.Car.IsOnScreen) || (Alive(u.A) && u.A.IsOnScreen) || (Alive(u.B) && u.B.IsOnScreen);
            if (seen) { ReleaseUnit(u); return; }
            if (Exists(u.Spikes)) u.Spikes.Delete();
            foreach (Ped p in new[] { u.A, u.B, u.Dog }) if (p != null) { ourPeds.Remove(p.Handle); if (p.Exists()) p.Delete(); }
            if (Exists(u.Car)) u.Car.Delete();
        }
    }
}
