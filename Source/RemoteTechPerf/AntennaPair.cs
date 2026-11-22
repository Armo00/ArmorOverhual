using System;
using System.Collections.Generic;
using RemoteTech;
using RemoteTech.SimpleTypes;

namespace ArmorOverhaul.RemoteTechPerf
{
    internal static class AntennaPair
    {
        private struct Antenna
        {
            internal IAntenna Source;
            internal float Omni, Dish;
        }
        private sealed class Side
        {
            internal readonly List<Antenna> Omnis = new List<Antenna>();
            internal readonly List<Antenna> Dishes = new List<Antenna>();
            internal double MaxOmni, MaxDish, SumOmni, Bonus;
        }

        private static Side Capture(ISatellite satellite, ISatellite target,
            Func<IAntenna, ISatellite, ISatellite, bool> sees, double multiplier)
        {
            var side = new Side();
            // Enumerate the antenna provider once, preserving provider order. An
            // antenna may appear in both lists, as in RT's original concatenation.
            foreach (IAntenna source in satellite.Antennas)
            {
                var antenna = new Antenna { Source = source, Omni = source.Omni, Dish = source.Dish };
                if (antenna.Omni > 0)
                {
                    side.Omnis.Add(antenna); side.MaxOmni = Math.Max(side.MaxOmni, antenna.Omni);
                    side.SumOmni += antenna.Omni;
                }
                if (antenna.Dish > 0 && sees(source, target, satellite))
                {
                    side.Dishes.Add(antenna); side.MaxDish = Math.Max(side.MaxDish, antenna.Dish);
                }
            }
            // Enumerable.Sum(float) accumulates in double and returns float. Keep
            // that final rounding before applying RT's multiple-antenna bonus.
            side.Bonus = multiplier > 0 ? ((double)(float)side.SumOmni - side.MaxOmni) * multiplier : 0;
            return side;
        }

        private static double Range(Func<double, double, double> formula, double a, double aClamp, double b, double bClamp)
        {
            return Math.Min(Math.Min(formula(a, b), a * aClamp), b * bClamp);
        }

        private static void Filter(Side source, Side target, double distance,
            Func<double, double, double> formula, double omniClamp, double dishClamp)
        {
            for (int i = source.Omnis.Count - 1; i >= 0; i--)
            {
                double range = (double)source.Omnis[i].Omni + source.Bonus;
                if (!(Range(formula, range, omniClamp, target.MaxOmni + target.Bonus, omniClamp) >= distance
                    || Range(formula, range, omniClamp, target.MaxDish, dishClamp) >= distance)) source.Omnis.RemoveAt(i);
            }
            for (int i = source.Dishes.Count - 1; i >= 0; i--)
            {
                double range = source.Dishes[i].Dish;
                if (!(Range(formula, range, dishClamp, target.MaxOmni + target.Bonus, omniClamp) >= distance
                    || Range(formula, range, dishClamp, target.MaxDish, dishClamp) >= distance)) source.Dishes.RemoveAt(i);
            }
        }

        private static IAntenna Best(Side side)
        {
            IAntenna best = null; double score = 0;
            for (int phase = 0; phase < 2; phase++)
            {
                List<Antenna> list = phase == 0 ? side.Omnis : side.Dishes;
                for (int i = 0; i < list.Count; i++)
                {
                    Antenna antenna = list[i]; double value = Math.Max(antenna.Omni, antenna.Dish);
                    // CompareTo has the same NaN ordering as OrderByDescending;
                    // strictly greater preserves its stable first-in-list ties.
                    if (best == null || value.CompareTo(score) > 0) { best = antenna.Source; score = value; }
                }
            }
            return best;
        }

        private static bool ContainsDish(Side side, IAntenna selected)
        {
            for (int i = 0; i < side.Dishes.Count; i++)
                if (EqualityComparer<IAntenna>.Default.Equals(side.Dishes[i].Source, selected)) return true;
            return false;
        }

        internal static NetworkLink<ISatellite> Build(ISatellite a, ISatellite b, Func<double, double, double> formula,
            double omniClamp, double dishClamp, double multiplier,
            Func<IAntenna, ISatellite, ISatellite, bool> sees, double distance)
        {
            Side left = Capture(a, b, sees, multiplier), right = Capture(b, a, sees, multiplier);
            Filter(left, right, distance, formula, omniClamp, dishClamp);
            Filter(right, left, distance, formula, omniClamp, dishClamp);
            IAntenna bestA = Best(left), bestB = Best(right);
            if (bestA == null || bestB == null) return null;
            var interfaces = new List<IAntenna>(left.Omnis.Count + left.Dishes.Count);
            for (int i = 0; i < left.Omnis.Count; i++) interfaces.Add(left.Omnis[i].Source);
            for (int i = 0; i < left.Dishes.Count; i++) interfaces.Add(left.Dishes[i].Source);
            LinkType port = ContainsDish(left, bestA) || ContainsDish(right, bestB) ? LinkType.Dish : LinkType.Omni;
            return new NetworkLink<ISatellite>(b, interfaces, port);
        }
    }
}
