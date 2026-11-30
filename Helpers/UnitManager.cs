using System;

namespace ClashManager.Helpers
{
    public static class UnitManager
    {
        private const double inchToMm = 25.4;
        private const double footToMm = 12 * inchToMm;
        private const double footToMeter = footToMm * 0.001;
        private const double sqfToSqm = footToMeter * footToMeter;
        private const double cubicFootToCubicMeter = footToMeter * sqfToSqm;
        public static readonly double Epsilon = Math.Round(double.Epsilon, 5, MidpointRounding.AwayFromZero);


        public static double FootToMm(double length)
        {
            return length * footToMm;
        }


        public static double MmToFoot(double length)
        {
            return length / footToMm;
        }


        public static double CubicFootToCubicMeter(double volume)
        {
            return volume * cubicFootToCubicMeter;
        }

    }
}
