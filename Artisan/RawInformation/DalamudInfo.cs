using ECommons;
using ECommons.DalamudServices;
using System;

namespace Artisan.RawInformation
{
    internal static class DalamudInfo
    {
        public static bool StagingChecked = false;
        public static bool IsStaging = false;
        public static bool IsOnStaging()
        {
            if (StagingChecked)
            {
                return IsStaging;
            }

            try
            {
                var v = Svc.PluginInterface.GetDalamudVersion();
                if (v.BetaTrack.Equals("release", StringComparison.CurrentCultureIgnoreCase))
                {
                    StagingChecked = true;
                    IsStaging = false;
                    return false;
                }
                else
                {
                    StagingChecked = false;
                    IsStaging = true;
                    return true;
                }
            }
            catch(Exception ex)
            {
                ex.Log("Probably CN or something");
                StagingChecked = true;
                IsStaging = false;
                return false;
            }
        }
    }
}
