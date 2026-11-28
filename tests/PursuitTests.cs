using System;
using TacticalPursuit;

internal static class PursuitTests
{
    private static int passed, failed;

    private static void Check(bool ok, string name)
    {
        if (ok) passed++;
        else { failed++; Console.WriteLine("FAIL " + name); }
    }

    private static SightInput S(bool night, bool veh)
    {
        SightInput s = new SightInput(); s.Night = night; s.InVehicle = veh; return s;
    }

    private static int Main()
    {
        // ---- sight
        SightInput day = S(false, false), night = S(true, false);
        Check(PursuitRules.SightRange(night) < PursuitRules.SightRange(day) / 2f, "night hides a man on foot");
        SightInput lights = S(true, true); lights.Headlights = true;
        SightInput dark = S(true, true);
        Check(PursuitRules.SightRange(lights) > PursuitRules.SightRange(dark) * 2f, "headlights give you away at night");
        SightInput torch = S(true, false); torch.Flashlight = true;
        Check(PursuitRules.SightRange(torch) > PursuitRules.SightRange(night), "flashlight extends reach");
        SightInput sneak = S(false, false); sneak.Stealth = true;
        Check(PursuitRules.SightRange(sneak) < PursuitRules.SightRange(day), "crouching helps");
        SightInput parked = S(true, true); parked.ParkedDark = true;
        Check(PursuitRules.SightRange(parked) < PursuitRules.SightRange(dark), "dark parked car hides you");
        SightInput fog = S(false, false); fog.Fog = true;
        SightInput rain = S(false, false); rain.Rain = true;
        Check(PursuitRules.SightRange(fog) < PursuitRules.SightRange(rain) && PursuitRules.SightRange(rain) < PursuitRules.SightRange(day), "fog < rain < clear");
        SightInput heli = S(true, false); heli.Heli = true;
        Check(PursuitRules.SightRange(heli) >= 200f, "helicopter FLIR at night");
        SightInput inNight = S(true, false); inNight.Fog = true;
        Check(PursuitRules.SightRange(PursuitRules.Indoors(inNight)) == PursuitRules.SightRange(day), "indoors the lights are on: no night or fog");
        Check(PursuitRules.CrowdFactor(0f) == 1f, "no crowd, full sight");
        Check(Math.Abs(PursuitRules.CrowdFactor(.8f) - .56f) < .001f, "dense crowd: sight down to 56 %");
        Check(PursuitRules.CrowdFactor(5f) >= .45f, "crowd factor bounded");
        Check(PursuitRules.HalfCone(true, false) == 180f, "helicopter sees all around");
        Check(PursuitRules.HalfCone(false, true) > PursuitRules.HalfCone(false, false), "alert officers scan wider");

        // ---- suspicion
        Check(PursuitRules.Gain(10f, 85f, 0f, 55f, true, false, .2f) > PursuitRules.Gain(70f, 85f, 0f, 55f, true, false, .2f), "closer = faster");
        Check(PursuitRules.Gain(10f, 85f, 60f, 55f, true, false, .2f) == 0f, "outside the cone = unseen");
        Check(PursuitRules.Gain(90f, 85f, 0f, 55f, true, false, .2f) == 0f, "beyond range = unseen");
        Check(PursuitRules.Gain(30f, 85f, 0f, 55f, true, true, .2f) > PursuitRules.Gain(30f, 85f, 0f, 55f, true, false, .2f), "sprinting draws the eye");
        Check(PursuitRules.Gain(30f, 85f, 0f, 55f, false, false, .2f) < PursuitRules.Gain(30f, 85f, 0f, 55f, true, false, .2f), "standing still is safer");
        float t = 0f, s = 0f;
        while (s < 1f && t < 30f) { s += PursuitRules.Gain(3f, 85f, 0f, 55f, true, false, .2f); t += .2f; }
        Check(t <= .6f, "face to face: spotted in under a second (" + t.ToString("0.0") + " s)");
        t = 0f; s = 0f;
        while (s < 1f && t < 30f) { s += PursuitRules.Gain(80f, 85f, 40f, 55f, false, false, .2f); t += .2f; }
        Check(t >= 3f, "far at the edge of vision: several seconds (" + t.ToString("0.0") + " s)");
        Check(PursuitRules.NoiseRadius(Noise.SilencedShot) < PursuitRules.NoiseRadius(Noise.Gunshot) / 4f, "suppressor matters");

        // ---- search
        Check(PursuitRules.SearchRadius(0f, 2.5f) == 60f, "search starts tight");
        Check(PursuitRules.SearchRadius(120f, 2.5f) > PursuitRules.SearchRadius(30f, 2.5f), "area grows with time");
        Check(PursuitRules.SearchRadius(120f, 22f) > PursuitRules.SearchRadius(120f, 2.5f), "a car gets further than a man on foot");
        Check(PursuitRules.SearchRadius(10000f, 22f) == 650f, "area capped");
        Check(PursuitRules.EstimatedSpeed(false, 40f) == 2.5f, "on foot = jogging speed");
        Check(PursuitRules.EstimatedSpeed(true, 60f) == 22f && PursuitRules.EstimatedSpeed(true, 2f) == 8f, "vehicle speed bounded");
        Check(PursuitRules.Patrols(1) == 1 && PursuitRules.Patrols(5) == 4, "patrols by stars");
        Check(PursuitRules.Roadblocks(1) == 0 && PursuitRules.Roadblocks(4) == 3, "roadblocks by stars");
        Check(PursuitRules.Dogs(3, true) == 1 && PursuitRules.Dogs(3, false) == 0 && PursuitRules.Dogs(1, true) == 0, "K9 only for foot suspects");
        Check(PursuitRules.SpikeStrips(3) && !PursuitRules.SpikeStrips(2), "spikes from 3 stars");
        Check(PursuitRules.SearchSeconds(5) > PursuitRules.SearchSeconds(1), "bigger crime, longer hunt");
        Check(PursuitRules.Patrols(-3) == 0 && PursuitRules.Patrols(9) == 4, "star bounds");
        float p = PursuitRules.PerimeterRadius(22f);
        Check(p >= 200f && p <= 600f, "perimeter bounds");

        Random r = new Random(5);
        int ahead = 0, inside = 0;
        for (int i = 0; i < 4000; i++)
        {
            float x, y;
            PursuitRules.SectorPoint(100f, 100f, 1f, 0f, 200f, r.NextDouble(), r.NextDouble(), r.NextDouble(), out x, out y);
            float dx = x - 100f, dy = y - 100f;
            if (dx * dx + dy * dy <= 200.01f * 200.01f) inside++;
            if (dx > 0f) ahead++;
        }
        Check(inside == 4000, "sector points stay inside the area");
        Check(ahead > 2900, "search leans toward the escape direction (" + ahead + "/4000)");

        // ---- identity
        Check(PursuitRules.ColorGroup(0) == 1 && PursuitRules.ColorGroup(4) == 2 && PursuitRules.ColorGroup(28) == 3, "black, silver, red");
        Check(PursuitRules.ColorGroup(64) == 7 && PursuitRules.ColorGroup(111) == 9 && PursuitRules.ColorGroup(53) == 6, "blue, white, green");
        Check(PursuitRules.ColorGroup(88) == 5 && PursuitRules.ColorGroup(96) == 8 && PursuitRules.ColorGroup(145) == 10, "yellow, brown, purple");
        Check(PursuitRules.ColorGroup(-1) == 0 && PursuitRules.ColorName(99) == "unknown colour", "colour bounds");
        for (int c = 0; c <= 160; c++)
            if (PursuitRules.ColorGroup(c) == 0 && c != 156) { Check(false, "every paint has a colour (" + c + ")"); break; }

        float same = PursuitRules.VehicleMatch(1, 7, 6, "46EEK572", true, 1, 7, 6, "46EEK572");
        float resprayed = PursuitRules.VehicleMatch(1, 7, 6, "46EEK572", false, 1, 3, 6, "46EEK572");
        float other = PursuitRules.VehicleMatch(1, 7, 6, "46EEK572", true, 2, 7, 6, "11AAA111");
        Check(same == 1f, "same car = certain");
        Check(PursuitRules.RecognizeVehicle(PursuitRules.VehicleMatch(1, 7, 6, "", false, 1, 7, 6, ""), 65f), "same model and colour seen at 65 m");
        Check(!PursuitRules.RecognizeVehicle(resprayed, 60f) && PursuitRules.RecognizeVehicle(resprayed, 20f), "resprayed car only recognised up close");
        Check(!PursuitRules.RecognizeVehicle(other, 10f), "another car of the same colour passes");

        int[] outfit = { 0, 5, 3, 2, 1, 7, -1 };
        int[] changed = { 0, 9, 8, 2, 4, 3, -1 };
        Check(PursuitRules.OutfitMatch(outfit, outfit) == 1f, "same clothes");
        Check(PursuitRules.OutfitMatch(outfit, changed) < .5f, "changed clothes");
        Check(PursuitRules.OutfitMatch(null, outfit) == 0f, "unknown outfit");
        Check(PursuitRules.RecognizeOnFoot(1f, 25f, false, false, false) && !PursuitRules.RecognizeOnFoot(1f, 25f, true, false, false), "night shortens recognition");
        Check(!PursuitRules.RecognizeOnFoot(.3f, 20f, false, false, false), "new clothes fool them");
        Check(PursuitRules.RecognizeOnFoot(.3f, 5f, false, false, true), "known face up close");
        Check(!PursuitRules.RecognizeOnFoot(.3f, 5f, false, true, true), "mask hides the face");

        // ---- informants and K9
        Check(PursuitRules.WitnessCallChance(false, false, false) == 0f, "nobody calls about a stranger");
        Check(PursuitRules.WitnessCallChance(true, true, true) <= .3f, "call chance capped");
        Check(PursuitRules.WitnessCallChance(false, true, false) > PursuitRules.WitnessCallChance(true, false, false), "a gun scares more than a description");
        Check(PursuitRules.WitnessDelayMs(0) == 12000 && PursuitRules.WitnessDelayMs(1) == 25000, "witness delay");
        Check(PursuitRules.TheftReported(true, .99), "carjacking always reported");
        Check(!PursuitRules.TheftReported(false, .9) && PursuitRules.TheftReported(false, .1), "parked theft sometimes reported");
        Check(PursuitRules.TheftReportDelayMs(false, 0) > PursuitRules.TheftReportDelayMs(true, 1), "parked theft noticed later");
        Check(PursuitRules.DogSmells(15f, true, 60000, false), "fresh trail smelled");
        Check(!PursuitRules.DogSmells(15f, true, 200000, true), "rain washed the trail");
        Check(!PursuitRules.DogSmells(10f, false, 1000, false), "suspect in a car leaves no trail");
        Check(PursuitRules.StarsOnRecognition(5) == 2 && PursuitRules.StarsOnRecognition(1) == 1, "stars when recognised later");
        Check(PursuitRules.Cardinal(0f, 1f) == "north" && PursuitRules.Cardinal(1f, 0f) == "east" && PursuitRules.Cardinal(-1f, -1f) == "south-west", "cardinal directions");

        Console.WriteLine("passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
