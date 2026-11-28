using System;
using GTA;
using GTA.Math;

namespace TacticalPursuit
{
    // Link with Living Interiors (same AppDomain, no hard dependency): the police state is published,
    // the crowd around you and witness tips from inside buildings are read back.
    public sealed partial class PursuitScript
    {
        private bool interiorTips = true, crowdCover = true;
        private double lastTipStamp;

        private void LoadShareConfig(ScriptSettings c)
        {
            interiorTips = c.GetValue("Interiors", "WitnessTips", true);
            crowdCover = c.GetValue("Interiors", "CrowdCover", true);
        }

        private void Share(int now)
        {
            try
            {
                AppDomain.CurrentDomain.SetData("TacticalPursuit.Phase", (int)phase);
                AppDomain.CurrentDomain.SetData("TacticalPursuit.Lkp", new float[] { lkp.X, lkp.Y, lkp.Z });
            }
            catch { }
            double[] tip = Get("LivingInteriors.Tip") as double[];
            if (tip == null || tip.Length < 4 || tip[3] == lastTipStamp) return;
            lastTipStamp = tip[3];
            // A witness only matters while the police are looking for you, and only if it is fresh.
            if (!interiorTips || (phase != Phase.Lost && phase != Phase.Search) || now - tip[3] > 15000 || tip[3] > now) return;
            lkp = new Vector3((float)tip[0], (float)tip[1], (float)tip[2]);
            searchBonusMs += 15000;
            RefocusUnits(now);
            Radio("A witness reports the suspect inside a building near " + Street(lkp) + ".");
            Log("TIP from Living Interiors at " + Street(lkp));
        }

        // 0..1, measured by Living Interiors around the player (0 when the mod is absent or the value is stale).
        private float SharedCrowd(int now)
        {
            if (!crowdCover) return 0f;
            double[] c = Get("LivingInteriors.Crowd") as double[];
            return c != null && c.Length >= 2 && now - c[1] < 1500 ? (float)c[0] : 0f;
        }

        private static object Get(string key)
        {
            try { return AppDomain.CurrentDomain.GetData(key); } catch { return null; }
        }
    }
}
