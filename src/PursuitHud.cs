using System;
using System.Drawing;
using GTA;
using GTA.UI;

namespace TacticalPursuit
{
    // Small status block under the wanted stars (top right), away from the other mods' top-centre panels.
    public sealed partial class PursuitScript
    {
        private TextElement hudTitle, hudDesc, hudUnits, hudMeter;

        private void InitHud()
        {
            hudTitle = Line(92f, .40f);
            hudDesc = Line(112f, .30f);
            hudUnits = Line(127f, .30f);
            hudMeter = Line(142f, .34f);
        }

        private static TextElement Line(float y, float scale)
        {
            return new TextElement("", new PointF(1266f, y), scale, Color.FromArgb(235, 240, 240, 240), GTA.UI.Font.ChaletLondon, Alignment.Right, true, true);
        }

        private void DrawHud(Ped me, int now)
        {
            if (!hud) return;
            bool boloLive = BoloActive(now), hotLive = InReportedStolenCar(me.CurrentVehicle);
            string title = null, units = null;
            switch (phase)
            {
                case Phase.Contact: title = "~r~PURSUIT~s~  visual contact"; break;
                case Phase.Lost: title = "~o~CONTACT LOST~s~  " + Clock((now - lostAt) / 1000); break;
                case Phase.Search:
                    int left = Math.Max(0, (SearchLimitMs() - (now - searchStart)) / 1000);
                    int radius = (int)PursuitRules.SearchRadius((now - lostAt) / 1000f, SuspectSpeed());
                    title = "~y~SEARCH~s~  zone " + radius + " m  -  " + Clock(left);
                    units = UnitsLine();
                    break;
                default:
                    if (hotLive) title = "~r~VEHICLE REPORTED STOLEN~s~";
                    else if (boloLive) title = "~b~DESCRIPTION ACTIVE~s~  " + Clock((boloUntil - now) / 1000);
                    break;
            }
            // Only meaningful while hiding, or while a description / stolen car can still betray you.
            bool meter = maxSuspicion > .05f && (phase == Phase.Lost || phase == Phase.Search || (phase == Phase.Idle && (boloLive || hotLive)));
            if (title == null && !meter && !cameraSeeing) return;

            if (title != null) { hudTitle.Caption = title; hudTitle.Draw(); }
            if (phase != Phase.Idle || boloLive) { hudDesc.Caption = DescLine(); hudDesc.Draw(); }
            if (units != null) { hudUnits.Caption = units; hudUnits.Draw(); }
            if (cameraSeeing && !meter)
            {
                hudMeter.Caption = "~r~Security camera~s~";
                hudMeter.Draw();
            }
            if (meter)
            {
                int pct = (int)(Math.Min(1f, maxSuspicion) * 100f);
                hudMeter.Caption = (pct >= 70 ? "~r~" : (pct >= 35 ? "~o~" : "~y~")) + "Spotted " + pct + " %" + (cameraSeeing ? "  -  ~r~camera~s~" : "");
                hudMeter.Draw();
            }
        }

        private string DescLine()
        {
            string s = bolo.HasVehicle ? VehicleText() : "";
            if (bolo.Outfit != null) s += (s.Length > 0 ? "  |  " : "") + "outfit noted";
            if (bolo.FaceKnown) s += (s.Length > 0 ? "  |  " : "") + "face known";
            if (bolo.Masked) s += (s.Length > 0 ? "  |  " : "") + "masque";
            return s.Length > 0 ? s : "no precise description";
        }

        private string UnitsLine()
        {
            int p = 0, r = 0, k = 0;
            foreach (Unit u in units)
            {
                if (u.State == UnitState.Withdrawing) continue;
                if (u.Kind == UnitKind.Patrol) p++;
                else if (u.Kind == UnitKind.Roadblock) r++;
                else k++;
            }
            string s = p + " patrol" + (p > 1 ? "s" : "") + "  -  " + r + " roadblock" + (r > 1 ? "s" : "");
            if (k > 0) s += "  -  K9";
            if (pending != null) s += "  -  911 call";
            return s;
        }

        private static string Clock(int seconds)
        {
            if (seconds < 0) seconds = 0;
            return (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }
    }
}
