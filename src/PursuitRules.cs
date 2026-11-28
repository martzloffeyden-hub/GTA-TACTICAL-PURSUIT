using System;

namespace TacticalPursuit
{
    public enum Phase { Idle, Contact, Lost, Search }

    public enum Noise { Gunshot, SilencedShot, Alarm, Crash, Sprint }

    // What an officer could see right now.
    public struct SightInput
    {
        public bool Night, Fog, Rain, InVehicle, Headlights, Stealth, Flashlight, Heli, ParkedDark;
    }

    // Pure rules (no GTA types) so they can be unit tested outside the game.
    public static class PursuitRules
    {
        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

        // ------------------------------------------------------------------ perception
        // Metres at which an officer can make out the suspect. Night hides you unless your headlights
        // give you away; a flashlight extends the officer's reach; a helicopter FLIR sees through the night.
        public static float SightRange(SightInput s)
        {
            if (s.Heli) return s.Fog ? 140f : 250f;
            float r = s.InVehicle ? 110f : 85f;
            if (s.Night) r = s.InVehicle ? (s.Headlights ? 110f : 40f) : 30f;
            if (s.Night && s.Flashlight) r *= 1.5f;
            if (s.Stealth && !s.InVehicle) r *= .6f;
            if (s.ParkedDark) r *= .45f;
            if (s.Fog) r *= .5f;
            else if (s.Rain) r *= .75f;
            return r;
        }

        // Inside a lit building the street's night, fog and rain do not apply.
        public static SightInput Indoors(SightInput s)
        {
            s.Night = false; s.Fog = false; s.Rain = false; s.ParkedDark = false;
            return s;
        }

        // A crowd hides who you are (Living Interiors measures it, 0..1): up to -55 % sight range.
        public static float CrowdFactor(float cover) { return 1f - .55f * Clamp(cover, 0f, 1f); }

        // Half-angle of the field of view in degrees. Officers on alert scan wider.
        public static float HalfCone(bool heli, bool alert) { return heli ? 180f : (alert ? 80f : 55f); }

        // Suspicion gained this tick (1 = identified as "someone there"). Close and centred = almost instant,
        // far at the edge of vision = several seconds. Movement draws the eye, sprinting even more.
        public static float Gain(float dist, float range, float angleDeg, float halfCone, bool moving, bool sprinting, float dtSec)
        {
            if (range <= 0f || dist > range || angleDeg > halfCone) return 0f;
            float prox = 1f - dist / range;
            float central = 1f - .5f * angleDeg / halfCone;
            float rate = (.35f + 2.2f * prox * prox) * central * (moving ? 1.3f : .8f) * (sprinting ? 1.3f : 1f);
            return rate * dtSec;
        }

        public const float DecayPerSec = .3f;

        // How far each sound carries to an officer's ears.
        public static float NoiseRadius(Noise n)
        {
            switch (n)
            {
                case Noise.Gunshot: return 140f;
                case Noise.SilencedShot: return 25f;
                case Noise.Alarm: return 60f;
                case Noise.Crash: return 70f;
                default: return 9f;
            }
        }

        // ------------------------------------------------------------------ search
        public const int LoseContactMs = 6000;   // nobody sees you for 6 s = contact lost
        public const int LostToSearchMs = 8000;  // then units converge on the last known position before setting up

        // A suspect can only be so far from where he was last seen: the search area grows with time.
        public static float SearchRadius(float secondsSinceLost, float suspectSpeed)
        {
            return Clamp(60f + suspectSpeed * Math.Max(0f, secondsSinceLost) * .7f, 60f, 650f);
        }

        public static float EstimatedSpeed(bool inVehicle, float lastSpeed)
        {
            return inVehicle ? Clamp(lastSpeed, 8f, 22f) : 2.5f;
        }

        private static readonly int[] PatrolTable = { 0, 1, 2, 3, 4, 4 };
        private static readonly int[] RoadblockTable = { 0, 0, 1, 2, 3, 4 };
        private static readonly int[] SecondsTable = { 0, 90, 150, 210, 300, 420 };

        private static int Star(int stars) { return stars < 0 ? 0 : (stars > 5 ? 5 : stars); }

        public static int Patrols(int stars) { return PatrolTable[Star(stars)]; }

        public static int Roadblocks(int stars) { return RoadblockTable[Star(stars)]; }

        // K9 teams are sent when the suspect fled on foot.
        public static int Dogs(int stars, bool fledOnFoot) { return fledOnFoot && stars >= 2 ? (stars >= 5 ? 2 : 1) : 0; }

        public static bool SpikeStrips(int stars) { return stars >= 3; }

        // How long the manhunt lasts without any new lead before it is called off.
        public static int SearchSeconds(int stars) { return SecondsTable[Star(stars)]; }

        // Ring where roadblocks go: beyond where the suspect could have reached when they set up.
        public static float PerimeterRadius(float suspectSpeed)
        {
            return Clamp(SearchRadius(30f, suspectSpeed) + 120f, 200f, 600f);
        }

        // Point to search: 70 % of the time ahead along the escape direction (±70°), otherwise anywhere.
        // Uniform over the area (sqrt) so the centre is not over-searched.
        public static void SectorPoint(float lx, float ly, float dx, float dy, float radius, double r1, double r2, double r3, out float x, out float y)
        {
            double baseAngle = Math.Atan2(dy, dx);
            bool hasDir = dx * dx + dy * dy > .01f;
            double a = hasDir && r1 < .7 ? baseAngle + (r2 - .5) * 2.0 * (70.0 * Math.PI / 180.0) : r2 * 2.0 * Math.PI;
            double d = radius * Math.Sqrt(Clamp((float)r3, 0f, 1f));
            x = lx + (float)(Math.Cos(a) * d);
            y = ly + (float)(Math.Sin(a) * d);
        }

        // ------------------------------------------------------------------ identity
        // GTA paint index (0-160) to the colour a witness would say.
        public static int ColorGroup(int c)
        {
            if (c < 0) return 0;
            if (c <= 2 || c == 11 || c == 12 || c == 15 || c == 16 || c == 21 || c == 22 || c == 118 || (c >= 141 && c <= 143) || c == 147) return 1; // black
            if (c <= 26 || c == 117 || c == 119 || c == 120 || c == 156) return 2;                                                              // grey/silver
            if ((c >= 27 && c <= 35) || c == 39 || c == 40 || (c >= 43 && c <= 48) || c == 150) return 3;                                       // red
            if (c == 36 || c == 38 || c == 41 || c == 104 || c == 123 || c == 124 || c == 130 || c == 138) return 4;                            // orange
            if (c == 37 || c == 42 || c == 88 || c == 89 || c == 91 || c == 126 || c >= 158 && c <= 160) return 5;                              // yellow/gold
            if ((c >= 49 && c <= 60) || c == 92 || c == 125 || c == 128 || c == 133 || c == 139 || c == 144 || c == 151 || c == 152 || c == 155) return 6; // green
            if ((c >= 61 && c <= 87) || c == 127 || c == 140 || c == 146 || c == 157) return 7;                                                // blue
            if (c == 90 || (c >= 93 && c <= 103) || (c >= 105 && c <= 110) || (c >= 113 && c <= 116) || c == 129 || c == 153 || c == 154) return 8; // brown/beige
            if (c == 111 || c == 112 || c == 121 || c == 122 || c == 131 || c == 132 || c == 134) return 9;                                     // white
            if (c == 135 || c == 136 || c == 137 || c == 145 || c == 148 || c == 149) return 10;                                                // pink/purple
            return 0;
        }

        private static readonly string[] ColorNames = { "unknown colour", "black", "grey", "red", "orange", "yellow", "green", "blue", "beige", "white", "purple" };

        public static string ColorName(int group) { return group >= 0 && group < ColorNames.Length ? ColorNames[group] : ColorNames[0]; }

        // How sure an officer is that this car is the one in the description.
        public static float VehicleMatch(int boloModel, int boloColor, int boloClass, string boloPlate, bool plateKnown, int model, int color, int cls, string plate)
        {
            float s = 0f;
            if (model == boloModel) s += .55f;
            else if (cls == boloClass) s += .1f;
            if (color == boloColor && color != 0) s += .3f;
            if (plateKnown && !string.IsNullOrEmpty(boloPlate) && boloPlate == plate) s += .45f;
            return Clamp(s, 0f, 1f);
        }

        // Same model and colour: spotted at 70 m. Resprayed but same model: only up close.
        public static bool RecognizeVehicle(float score, float dist)
        {
            return (dist <= 25f && score >= .55f) || (dist <= 70f && score >= .8f);
        }

        // Share of the 7 clothing slots (mask, torso, legs, shoes, undershirt, jacket, hat) still worn.
        public static float OutfitMatch(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return 0f;
            int same = 0;
            for (int i = 0; i < a.Length; i++) if (a[i] == b[i]) same++;
            return same / (float)a.Length;
        }

        public static bool RecognizeOnFoot(float outfit, float dist, bool night, bool masked, bool faceKnown)
        {
            if (outfit >= .7f && dist <= (night ? 15f : 30f)) return true;
            return !masked && faceKnown && dist <= 7f;
        }

        // ------------------------------------------------------------------ informants
        // Chance per second that a passer-by who recognises you picks up the phone.
        public static float WitnessCallChance(bool matchesDescription, bool armed, bool masked)
        {
            float c = 0f;
            if (matchesDescription) c += .08f;
            if (armed) c += .15f;
            if (masked) c += .05f;
            return Clamp(c, 0f, .3f);
        }

        public static int WitnessDelayMs(double roll) { return 12000 + (int)(13000 * roll); }

        // A driver dragged out of his car calls at once; a parked car is missed later, and not always.
        public static bool TheftReported(bool jacked, double roll) { return jacked || roll < .35; }

        public static int TheftReportDelayMs(bool jacked, double roll)
        {
            return jacked ? 20000 + (int)(25000 * roll) : 120000 + (int)(120000 * roll);
        }

        // ------------------------------------------------------------------ K9
        public const float ScentRange = 22f;

        // Rain washes the scent away faster.
        public static int TrailLifetimeMs(bool rain) { return rain ? 120000 : 300000; }

        public static bool DogSmells(float dist, bool suspectOnFoot, int trailAgeMs, bool rain)
        {
            if (!suspectOnFoot) return dist <= 4f;
            return dist <= ScentRange && trailAgeMs <= TrailLifetimeMs(rain);
        }

        public const int BoloMinutes = 8;

        // After the search is called off, the description keeps working: spotted again = back to stars.
        public static int StarsOnRecognition(int previousStars) { return previousStars >= 3 ? 2 : 1; }

        public static string Cardinal(float dx, float dy)
        {
            if (dx * dx + dy * dy < .01f) return "unknown";
            double a = Math.Atan2(dx, dy) * 180.0 / Math.PI; // 0 = north (+Y), 90 = east (+X)
            if (a < 0) a += 360.0;
            string[] names = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
            return names[(int)((a + 22.5) / 45.0) % 8];
        }
    }
}
