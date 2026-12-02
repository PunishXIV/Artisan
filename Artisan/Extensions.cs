using Artisan.GameInterop.CSExt;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using ECommons.ExcelServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Artisan;
public static class Extensions
{
    extension(Job job)
    {
        public Job Add(uint other)
        {
            return (Job)((uint)job + other);
        }
    }
}