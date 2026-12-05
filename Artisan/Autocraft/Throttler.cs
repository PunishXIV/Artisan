using System;

namespace Artisan.Autocraft
{
    internal static class Throttler
    {
        static long NextCommandAt = 0;
        internal static bool Throttle(int ms)
        {
            if(Environment.TickCount64 > NextCommandAt)
            {
                if (ms > 0)
                {
                    NextCommandAt = Environment.TickCount64 + ms;
                }
                return true;
            }
            return false;
        }
    }
}
